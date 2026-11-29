using System.Security.Cryptography;
using System.Text;

namespace WorkTrace.App.Hosting;

/// <summary>
/// One instance per user (and per mode, so a demo run never collides with the real tracker).
/// A second start signals the first instance to open its dashboard and exits.
/// </summary>
public sealed class SingleInstance : IDisposable
{
    private readonly Mutex _mutex;
    private readonly EventWaitHandle _activate;
    private readonly bool _owned;
    private RegisteredWaitHandle? _registration;

    /// <summary>Fixed, user-independent name; must match AppMutex in packaging/installer/WorkTrace.iss.</summary>
    internal const string RunningMutexName = @"Local\WorkTrace.App.Running";

    /// <summary>Lives as long as the process; the handle is closed by Windows on exit.</summary>
    private static Mutex? RunningMarker { get; set; }

    private SingleInstance(Mutex mutex, EventWaitHandle activate, bool owned)
    {
        _mutex = mutex;
        _activate = activate;
        _owned = owned;
    }

    public bool IsFirst => _owned;

    /// <param name="demo">Demo instances never collide with the real tracker.</param>
    /// <param name="demoPort">
    /// Demo only: a fixed port makes the instance unique per port, so several demo runs on different ports can live
    /// side by side. Ignored in real mode (one instance per user).
    /// </param>
    public static SingleInstance Acquire(bool demo, int? demoPort = null)
    {
        // Held only so the classic installer (AppMutex in packaging/installer/WorkTrace.iss) can see that the program
        // runs in this session and ask to close it before replacing or removing its files.
        RunningMarker ??= new Mutex(initiallyOwned: false, RunningMutexName);

        var name = $@"Local\WorkTrace.App.{ScopeOf(demo, demoPort)}";
        var mutex = new Mutex(initiallyOwned: true, name, out var createdNew);
        var activate = new EventWaitHandle(false, EventResetMode.AutoReset, name + ".activate");
        return new SingleInstance(mutex, activate, createdNew);
    }

    internal static string ScopeOf(bool demo, int? demoPort)
    {
        var scope = UserScope();
        if (demo)
        {
            scope += ".demo";
            if (demoPort is { } port)
            {
                scope += "." + port.ToString(System.Globalization.CultureInfo.InvariantCulture);
            }
        }

        return scope;
    }

    /// <summary>Asks the running instance to open its dashboard.</summary>
    public void SignalFirstInstance() => _activate.Set();

    /// <summary>First instance: runs <paramref name="onActivate"/> whenever a later start signals.</summary>
    public void ListenForActivation(Action onActivate)
    {
        _registration = ThreadPool.RegisterWaitForSingleObject(
            _activate, (_, _) => onActivate(), null, Timeout.Infinite, executeOnlyOnce: false);
    }

    public void Dispose()
    {
        _registration?.Unregister(null);
        if (_owned)
        {
            try
            {
                _mutex.ReleaseMutex();
            }
            catch (ApplicationException)
            {
                // Released on another thread already; nothing to do.
            }
        }

        _mutex.Dispose();
        _activate.Dispose();
    }

    private static string UserScope()
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(Environment.UserDomainName + "\\" + Environment.UserName));
        return Convert.ToHexString(hash, 0, 8);
    }
}
