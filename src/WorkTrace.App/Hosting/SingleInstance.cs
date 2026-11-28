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

    private SingleInstance(Mutex mutex, EventWaitHandle activate, bool owned)
    {
        _mutex = mutex;
        _activate = activate;
        _owned = owned;
    }

    public bool IsFirst => _owned;

    public static SingleInstance Acquire(bool demo)
    {
        var scope = UserScope() + (demo ? ".demo" : "");
        var mutex = new Mutex(initiallyOwned: true, $@"Local\WorkTrace.App.{scope}", out var createdNew);
        var activate = new EventWaitHandle(false, EventResetMode.AutoReset, $@"Local\WorkTrace.App.{scope}.activate");
        return new SingleInstance(mutex, activate, createdNew);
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
