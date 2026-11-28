using System.Globalization;
using System.Text;

namespace WorkTrace.App.Runtime;

/// <summary>
/// The only log sink of the real app: appends to <c>&lt;data dir&gt;\logs\worktrace.log</c>.
/// </summary>
/// <remarks>
/// Privacy: framework and library messages can quote content (a FileNotFoundException names the path, a format
/// error quotes the input, and an interpolated "template" is content too). So a line holds only the timestamp,
/// level, category and event id, and for an exception the type names of the exception chain and the stack trace.
/// Neither the message (formatted or template) nor <see cref="Exception.Message"/> is ever written. The file is
/// rotated at <see cref="MaxBytes"/>, keeping one old file.
/// </remarks>
public sealed class SafeFileLoggerProvider : ILoggerProvider
{
    public const long DefaultMaxBytes = 1024 * 1024;

    private readonly Lock _sync = new();
    private readonly string _path;
    private readonly LogLevel _minimum;

    public SafeFileLoggerProvider(string path, LogLevel minimum = LogLevel.Information, long maxBytes = DefaultMaxBytes)
    {
        _path = Path.GetFullPath(path);
        _minimum = minimum;
        MaxBytes = maxBytes;
    }

    public long MaxBytes { get; }

    public string FilePath => _path;

    public ILogger CreateLogger(string categoryName) => new SafeFileLogger(this, categoryName);

    public void Dispose()
    {
    }

    internal bool IsEnabled(LogLevel level) => level != LogLevel.None && level >= _minimum;

    internal void Write(string line)
    {
        lock (_sync)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
                var info = new FileInfo(_path);
                if (info.Exists && info.Length + line.Length > MaxBytes)
                {
                    File.Move(_path, _path + ".1", overwrite: true);
                }

                File.AppendAllText(_path, line, Encoding.UTF8);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Logging must never take the app down.
            }
        }
    }

    internal static string Format<TState>(DateTimeOffset at, LogLevel level, string category, EventId eventId, TState state, Exception? exception)
    {
        var sb = new StringBuilder(128);
        sb.Append(at.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture))
            .Append(' ').Append(LevelName(level))
            .Append(' ').Append(category)
            .Append(" [").Append(eventId.Id.ToString(CultureInfo.InvariantCulture));
        if (!string.IsNullOrEmpty(eventId.Name))
        {
            sb.Append(' ').Append(eventId.Name);
        }

        sb.Append(']').Append(Environment.NewLine);
        for (var e = exception; e is not null; e = e.InnerException)
        {
            sb.Append(e == exception ? "  exception: " : "  inner: ").Append(e.GetType().FullName).Append(Environment.NewLine);
            if (e.StackTrace is { } stack)
            {
                sb.Append(stack).Append(Environment.NewLine);
            }
        }

        return sb.ToString();
    }

    private static string LevelName(LogLevel level) => level switch
    {
        LogLevel.Trace => "TRACE",
        LogLevel.Debug => "DEBUG",
        LogLevel.Information => "INFO",
        LogLevel.Warning => "WARN",
        LogLevel.Error => "ERROR",
        LogLevel.Critical => "CRIT",
        _ => "NONE",
    };

    private sealed class SafeFileLogger(SafeFileLoggerProvider provider, string category) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => provider.IsEnabled(logLevel);

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (!IsEnabled(logLevel))
            {
                return;
            }

            // The formatter is deliberately never called: its output may carry content.
            provider.Write(Format(DateTimeOffset.UtcNow, logLevel, category, eventId, state, exception));
        }
    }
}
