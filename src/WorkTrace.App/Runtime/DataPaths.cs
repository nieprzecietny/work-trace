using WorkTrace.Core.Abstractions;

namespace WorkTrace.App.Runtime;

/// <summary>Where one installation keeps its files: database, model and logs.</summary>
public sealed record DataPaths(string Directory)
{
    public const string DatabaseFileName = "worktrace.db";

    public string DatabasePath => Path.Combine(Directory, DatabaseFileName);

    public string ModelDirectory => Path.Combine(Directory, "model");

    public string LogDirectory => Path.Combine(Directory, "logs");

    public string LogFile => Path.Combine(LogDirectory, "worktrace.log");

    /// <summary><c>%LOCALAPPDATA%\WorkTrace</c>, or the given override (made absolute).</summary>
    public static DataPaths Resolve(string? overrideDirectory) =>
        new(string.IsNullOrWhiteSpace(overrideDirectory)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WorkTrace")
            : Path.GetFullPath(overrideDirectory));
}

/// <summary>Lets the SQLite stores (which take a <see cref="TimeProvider"/>) and the app (which takes <see cref="IClock"/>) agree on "now".</summary>
public sealed class ClockTimeProvider(IClock clock) : TimeProvider
{
    public override DateTimeOffset GetUtcNow() => clock.UtcNow;
}
