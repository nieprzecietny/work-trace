using System.Collections.Frozen;
using WorkTrace.Capture.Windows.Uia;
using WorkTrace.Core.Abstractions;
using WorkTrace.Core.Model;

namespace WorkTrace.Capture.Windows.Office;

/// <summary>
/// One <see cref="SignalSource.OfficeDoc"/> signal per open Excel / Word / PowerPoint document. Documents come from
/// the Running Object Table (full path, no Office object model involved) and are tied to the Office window whose
/// title shows their file name, so focus can be attributed; documents without such a window are presence-only
/// (window handle 0). Office windows without a known document fall back to a title-derived file name.
/// </summary>
internal sealed class OfficeCollector : ICollector, IDisposable
{
    private static readonly TimeSpan SafetyMargin = TimeSpan.FromMilliseconds(250);

    private readonly ComWorker<object> _worker = new("office", ApartmentState.STA, () => new object());
    private IReadOnlyList<string> _lastDisplayNames = [];

    public string Name => "office";

    public TimeSpan Interval => TimeSpan.FromSeconds(15);

    public TimeSpan Timeout => TimeSpan.FromSeconds(4);

    public async Task<IReadOnlyList<RawSignal>> CollectAsync(CollectContext context, CancellationToken ct)
    {
        try
        {
            var processes = ProcessTable.Capture();
            var windows = TopLevelWindows.Find(className => OfficeDocuments.AppForWindowClass(className) is not null, processes);
            var officeRunning = windows.Count > 0
                || processes.AnyNamed(OfficeDocuments.Excel)
                || processes.AnyNamed(OfficeDocuments.Word)
                || processes.AnyNamed(OfficeDocuments.PowerPoint);
            if (!officeRunning)
            {
                _lastDisplayNames = [];
                return [];
            }

            var rot = await _worker.RunAsync(_ => RunningObjectTable.GetDisplayNames(), Timeout - SafetyMargin, ct)
                .ConfigureAwait(false);
            if (rot is { Ok: true, Value: { } names })
            {
                _lastDisplayNames = names;
            }

            var documents = _lastDisplayNames
                .Select(name => OfficeDocuments.TryParse(name, out var document) ? document : null)
                .OfType<OfficeDocument>()
                .DistinctBy(document => document.Location, StringComparer.OrdinalIgnoreCase)
                .ToList();

            return BuildSignals(documents, windows);
        }
        catch (Exception)
        {
            return [];
        }
    }

    public void Dispose() => _worker.Dispose();

    internal static IReadOnlyList<RawSignal> BuildSignals(IReadOnlyList<OfficeDocument> documents, IReadOnlyList<TopLevelWindow> windows)
    {
        // Each window goes to the document with the longest file name its title shows (so "a b.xlsx" beats "a.xlsx"),
        // preferring a document that has no window yet when several share a name.
        var windowsByDocument = documents.ToDictionary(document => document, _ => new List<TopLevelWindow>());
        var unmatched = new List<TopLevelWindow>();
        foreach (var window in windows)
        {
            var app = OfficeDocuments.AppForWindowClass(window.ClassName);
            var candidates = documents
                .Where(document => document.App == app && OfficeDocuments.TitleShows(window.Title, document.FileName))
                .OrderByDescending(document => document.FileName.Length)
                .ThenBy(document => windowsByDocument[document].Count)
                .ToList();
            if (candidates.Count == 0)
            {
                unmatched.Add(window);
                continue;
            }

            windowsByDocument[candidates[0]].Add(window);
        }

        var signals = new List<RawSignal>();
        foreach (var document in documents)
        {
            var attributes = DocumentAttributes(document);
            var owners = windowsByDocument[document];
            if (owners.Count == 0)
            {
                signals.Add(Signal(document.App, document.FileName, 0, attributes));
                continue;
            }

            foreach (var window in owners)
            {
                var process = window.ProcessName.Length > 0 ? window.ProcessName : document.App;
                signals.Add(Signal(process, document.FileName, window.Handle, attributes));
            }
        }

        foreach (var window in unmatched)
        {
            var app = OfficeDocuments.AppForWindowClass(window.ClassName)!;
            var fileName = OfficeDocuments.FileNameFromTitle(window.Title);
            if (fileName.Length == 0)
            {
                continue;
            }

            var attributes = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                [AttrKeys.App] = app,
                [AttrKeys.File] = fileName,
                [AttrKeys.WindowClass] = window.ClassName,
            };
            var extension = Path.GetExtension(fileName).TrimStart('.').ToLowerInvariant();
            if (extension.Length > 0 && OfficeDocuments.AppForExtension(extension) is not null)
            {
                attributes[AttrKeys.Ext] = extension;
            }

            var process = window.ProcessName.Length > 0 ? window.ProcessName : app;
            signals.Add(Signal(process, window.Title, window.Handle, attributes.ToFrozenDictionary(StringComparer.Ordinal)));
        }

        return signals;
    }

    private static FrozenDictionary<string, string> DocumentAttributes(OfficeDocument document)
    {
        var attributes = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [AttrKeys.App] = document.App,
            [AttrKeys.File] = document.FileName,
            [AttrKeys.Ext] = document.Extension,
        };
        if (document.IsPath)
        {
            attributes[AttrKeys.Path] = document.Location;
            if (FileUrls.UncRoot(document.Location) is { } share)
            {
                attributes[AttrKeys.Share] = share;
            }
        }
        else
        {
            // Cloud document (SharePoint / OneDrive URL): the normalizer reduces it to the domain.
            attributes[AttrKeys.Url] = document.Location;
        }

        return attributes.ToFrozenDictionary(StringComparer.Ordinal);
    }

    private static RawSignal Signal(string process, string title, nint window, IReadOnlyDictionary<string, string> attributes) => new()
    {
        Source = SignalSource.OfficeDoc,
        Process = process,
        Title = title,
        WindowHandle = window,
        IsActiveInWindow = true,
        Attributes = attributes,
    };
}
