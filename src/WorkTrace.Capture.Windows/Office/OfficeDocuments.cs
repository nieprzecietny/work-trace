using System.Text.RegularExpressions;
using WorkTrace.Capture.Windows.Uia;

namespace WorkTrace.Capture.Windows.Office;

/// <summary>An open Office document. Location is a local / UNC path or a cloud URL. Raw content: in-memory only.</summary>
internal sealed record OfficeDocument(string Location, bool IsPath, string FileName, string Extension, string App);

/// <summary>Pure helpers: which ROT entries are Office documents, and which window shows which document.</summary>
internal static partial class OfficeDocuments
{
    public const string Excel = "excel";
    public const string Word = "winword";
    public const string PowerPoint = "powerpnt";

    private static readonly Dictionary<string, string> AppByExtension = new(StringComparer.OrdinalIgnoreCase)
    {
        // Documents only: templates and add-ins (Normal.dotm, .xlam, .potx ...) are registered while Office runs
        // but are not something the user works on.
        ["xls"] = Excel, ["xlsx"] = Excel, ["xlsm"] = Excel, ["xlsb"] = Excel, ["csv"] = Excel, ["ods"] = Excel,
        ["doc"] = Word, ["docx"] = Word, ["docm"] = Word, ["rtf"] = Word, ["odt"] = Word,
        ["ppt"] = PowerPoint, ["pptx"] = PowerPoint, ["pptm"] = PowerPoint, ["pps"] = PowerPoint, ["ppsx"] = PowerPoint,
        ["ppsm"] = PowerPoint, ["odp"] = PowerPoint,
    };

    private static readonly Dictionary<string, string> AppByWindowClass = new(StringComparer.Ordinal)
    {
        ["XLMAIN"] = Excel,
        ["OpusApp"] = Word,
        ["PPTFrameClass"] = PowerPoint,
    };

    private static readonly Regex[] BrandSuffixes =
    [
        .. new[] { "Microsoft Excel", "Excel", "Microsoft Word", "Word", "Microsoft PowerPoint", "PowerPoint" }
            .Select(brand => new Regex($@"\s+[-–—]\s+{Regex.Escape(brand)}$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)),
    ];

    /// <summary>Office application ("excel", "winword", "powerpnt") for a document extension without the dot; null otherwise.</summary>
    public static string? AppForExtension(string extension) =>
        AppByExtension.TryGetValue(extension.TrimStart('.'), out var app) ? app : null;

    public static string? AppForWindowClass(string className) =>
        AppByWindowClass.TryGetValue(className, out var app) ? app : null;

    /// <summary>
    /// Turns a ROT display name into a document when it names a file with an Office extension: plain paths, file URLs
    /// and http(s) URLs (cloud documents). Item suffixes ("book.xlsx!Sheet1") are dropped.
    /// </summary>
    public static bool TryParse(string displayName, out OfficeDocument document)
    {
        document = null!;
        var text = displayName.Trim();
        if (text.Length == 0)
        {
            return false;
        }

        var bang = text.IndexOf('!', StringComparison.Ordinal);
        if (bang > 0)
        {
            text = text[..bang];
        }

        string location;
        string fileName;
        bool isPath;
        if (FileUrls.TryToPath(text, out var path))
        {
            location = path;
            fileName = Path.GetFileName(path);
            isPath = true;
        }
        else if (Uri.TryCreate(text, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https")
        {
            location = text;
            fileName = Uri.UnescapeDataString(uri.Segments.Length > 0 ? uri.Segments[^1] : "");
            isPath = false;
        }
        else
        {
            return false;
        }

        var extension = Path.GetExtension(fileName).TrimStart('.').ToLowerInvariant();
        if (fileName.Length == 0 || AppForExtension(extension) is not { } app)
        {
            return false;
        }

        document = new OfficeDocument(location, isPath, fileName, extension, app);
        return true;
    }

    /// <summary>
    /// True when an Office window title names the document: "Budget.xlsx - Excel", "Budget - Excel" (extensions
    /// hidden), "Budget.xlsx:2 - Excel", "Report.docx [Compatibility Mode] - Word". Case-insensitive.
    /// </summary>
    public static bool TitleShows(string windowTitle, string fileName)
    {
        var title = windowTitle.Trim();
        var baseName = Path.GetFileNameWithoutExtension(fileName);
        return StartsWithName(title, fileName) || (baseName.Length > 0 && StartsWithName(title, baseName));
    }

    /// <summary>The document name a window title shows, without application and state decorations.</summary>
    public static string FileNameFromTitle(string windowTitle)
    {
        var title = windowTitle.Trim();
        foreach (var brand in BrandSuffixes)
        {
            var match = brand.Match(title);
            if (match.Success)
            {
                title = title[..match.Index];
                break;
            }
        }

        title = DecorationRegex().Replace(title, "");
        var separator = title.IndexOf("  -  ", StringComparison.Ordinal);
        if (separator > 0)
        {
            title = title[..separator];
        }

        return title.Trim().TrimEnd('-', '•', ' ').Trim();
    }

    private static bool StartsWithName(string title, string name)
    {
        if (!title.StartsWith(name, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        return AfterNameRegex().IsMatch(title[name.Length..]);
    }

    /// <summary>What may follow the document name in a title: window number, state brackets, or a separator.</summary>
    [GeneratedRegex(@"^(:\d+)?(\s*[\[(]|\s+[-–—•]|$)", RegexOptions.CultureInvariant)]
    private static partial Regex AfterNameRegex();

    [GeneratedRegex(@"\s*(\[[^\]]*\]|\((Protected View|Widok chroniony|Read-Only|Tylko do odczytu)\))\s*$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex DecorationRegex();
}
