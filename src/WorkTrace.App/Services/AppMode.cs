namespace WorkTrace.App.Services;

/// <summary>How the process was composed.</summary>
/// <param name="IsDemo">Synthetic in-memory data, no capture, nothing written to disk or the registry.</param>
/// <param name="IsWired">Stores and engines are registered; false shows the "not wired yet" page.</param>
public sealed record AppMode(bool IsDemo, bool IsWired);
