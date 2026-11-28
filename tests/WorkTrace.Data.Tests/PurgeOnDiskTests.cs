using System.Text;
using Microsoft.Data.Sqlite;
using WorkTrace.Core.Model;

namespace WorkTrace.Data.Tests;

/// <summary>
/// A privacy purge must remove the content from the files, not only from the tables: SQLite otherwise keeps the
/// bytes of deleted rows in free space of the database file and in older frames of the WAL.
/// </summary>
public sealed class PurgeOnDiskTests : DbTestBase
{
    private const string Marker = "tajemnica-hobby-7391";

    private static NormalizedSignal Tab(string title) => new()
    {
        Identity = new SignalKey(SignalSource.BrowserTab, "chrome", $"{Marker}.example | {title}"),
        DisplayName = title,
        Privacy = PrivacyClass.Unknown,
        Attributes = new Dictionary<string, string> { ["domain"] = $"{Marker}.example" },
    };

    [Fact]
    public async Task Scrub_removes_the_content_from_the_database_file_and_the_wal()
    {
        var signal = await RecordAsync(Tab($"strona {Marker}"));
        var topic = await NewTopic("acme");
        await Labels.CreateAsync(new Label { SignalId = signal.Id, TopicId = topic.Id, Note = $"notatka {Marker}" });
        Assert.True(FilesContain(Marker), "The test is meaningless unless the text is on disk before the scrub.");

        await Tracking.ScrubSignalAsync(signal.Id);

        Assert.False(FilesContain(Marker));
    }

    [Fact]
    public async Task Retention_removes_the_content_from_the_database_file_and_the_wal()
    {
        await RecordAsync(Tab($"stara strona {Marker}"));
        Assert.True(FilesContain(Marker), "The test is meaningless unless the text is on disk before the expiry.");

        var expired = await Tracking.ExpireUnknownAsync(T(3600));

        Assert.Equal(1, expired);
        Assert.False(FilesContain(Marker));
    }

    private async Task<Signal> RecordAsync(NormalizedSignal signal)
    {
        await Apply(T(0), started: [Start(signal, SpanKind.Present, T(0)), Start(signal, SpanKind.Focused, T(0))]);
        await Apply(T(30), stopped: [Stop(signal, SpanKind.Focused, T(30)), Stop(signal, SpanKind.Present, T(30))]);
        return (await Tracking.GetAllSignalsAsync()).Single(s => s.Identity == signal.Identity);
    }

    /// <summary>True when the marker occurs, as UTF-8 or UTF-16, in the database file or any of its side files.</summary>
    private bool FilesContain(string marker)
    {
        SqliteConnection.ClearAllPools();
        var utf8 = Encoding.UTF8.GetBytes(marker);
        var utf16 = Encoding.Unicode.GetBytes(marker);
        var directory = Path.GetDirectoryName(Db.DatabasePath)!;
        foreach (var path in Directory.EnumerateFiles(directory, Path.GetFileName(Db.DatabasePath) + "*"))
        {
            byte[] bytes;
            using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            using (var memory = new MemoryStream())
            {
                stream.CopyTo(memory);
                bytes = memory.ToArray();
            }

            if (bytes.AsSpan().IndexOf(utf8) >= 0 || bytes.AsSpan().IndexOf(utf16) >= 0)
            {
                return true;
            }
        }

        return false;
    }
}
