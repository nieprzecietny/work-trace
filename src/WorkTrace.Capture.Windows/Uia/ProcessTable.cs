namespace WorkTrace.Capture.Windows.Uia;

/// <summary>One process from a Toolhelp snapshot: lower-case executable name without extension, and parent id.</summary>
internal readonly record struct ProcessEntry(int ProcessId, int ParentProcessId, string Name);

/// <summary>Point-in-time process table (Toolhelp snapshot). Cheap, needs no process handles.</summary>
internal sealed class ProcessTable
{
    private const uint SnapProcess = 0x2;
    private static readonly nint InvalidHandle = -1;

    private readonly Dictionary<int, ProcessEntry> _entries;

    private ProcessTable(Dictionary<int, ProcessEntry> entries) => _entries = entries;

    public static ProcessTable Empty { get; } = new([]);

    /// <summary>A table built from given entries (tests).</summary>
    internal static ProcessTable From(IEnumerable<ProcessEntry> entries) =>
        new(entries.ToDictionary(entry => entry.ProcessId));

    public int Count => _entries.Count;

    public bool TryGet(int processId, out ProcessEntry entry) => _entries.TryGetValue(processId, out entry);

    public string NameOf(int processId) => _entries.TryGetValue(processId, out var entry) ? entry.Name : "";

    /// <summary>Direct children of a process.</summary>
    public IEnumerable<ProcessEntry> ChildrenOf(int processId) =>
        _entries.Values.Where(entry => entry.ParentProcessId == processId && entry.ProcessId != processId);

    public bool AnyNamed(string name) => _entries.Values.Any(entry => entry.Name.Equals(name, StringComparison.Ordinal));

    public static unsafe ProcessTable Capture()
    {
        var snapshot = UiNative.CreateToolhelp32Snapshot(SnapProcess, 0);
        if (snapshot == 0 || snapshot == InvalidHandle)
        {
            return Empty;
        }

        var entries = new Dictionary<int, ProcessEntry>();
        try
        {
            var native = new UiNative.ProcessEntry32 { Size = (uint)sizeof(UiNative.ProcessEntry32) };
            if (!UiNative.Process32First(snapshot, &native))
            {
                return Empty;
            }

            do
            {
                var name = new string(native.ExeFile);
                entries[(int)native.ProcessId] = new ProcessEntry((int)native.ProcessId, (int)native.ParentProcessId, NormalizeName(name));
            }
            while (UiNative.Process32Next(snapshot, &native));
        }
        finally
        {
            UiNative.CloseHandle(snapshot);
        }

        return new ProcessTable(entries);
    }

    /// <summary>"WINWORD.EXE" -> "winword".</summary>
    internal static string NormalizeName(string executable)
    {
        var name = executable.Trim();
        if (name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
        {
            name = name[..^4];
        }

        return name.ToLowerInvariant();
    }
}
