using Microsoft.Win32;
using WorkTrace.Capture.Windows.SystemNative;
using WorkTrace.Core.Abstractions;
using WorkTrace.Core.Model;

namespace WorkTrace.Capture.Windows.Presence;

/// <summary>
/// User presence: idle time from the last input event, Locked from session-switch notifications, Suspended from
/// power events. The initial lock state is read from the Terminal Services session flags, so starting the app on
/// an unlocked (or locked) screen is reported correctly. All members are thread-safe.
/// </summary>
public sealed class SessionMonitor : ISessionMonitor
{
    private readonly Func<bool?> _queryLocked;
    private readonly Func<TimeSpan?> _queryIdle;
    private readonly SessionSwitchEventHandler? _sessionSwitchHandler;
    private readonly PowerModeChangedEventHandler? _powerModeHandler;
    private volatile bool _locked;
    private volatile bool _suspended;
    private int _disposed;

    public SessionMonitor()
        : this(SessionNative.QueryLocked, SessionNative.QueryIdleTime, subscribe: true)
    {
    }

    internal SessionMonitor(Func<bool?> queryLocked, Func<TimeSpan?> queryIdle, bool subscribe)
    {
        _queryLocked = queryLocked;
        _queryIdle = queryIdle;
        _locked = queryLocked() ?? false;

        if (subscribe)
        {
            _sessionSwitchHandler = (_, e) => OnSessionSwitch(e.Reason);
            _powerModeHandler = (_, e) => OnPowerModeChanged(e.Mode);
            Subscribe();
        }
    }

    public TimeSpan IdleTime => _queryIdle() ?? TimeSpan.Zero;

    internal bool IsLocked => _locked;

    internal bool IsSuspended => _suspended;

    public SessionState GetState(TimeSpan idleThreshold) =>
        SessionStateResolver.Resolve(_suspended, _locked, IdleTime, idleThreshold);

    internal void OnSessionSwitch(SessionSwitchReason reason)
    {
        switch (reason)
        {
            case SessionSwitchReason.SessionLock:
            case SessionSwitchReason.SessionLogoff:
            case SessionSwitchReason.ConsoleDisconnect:
            case SessionSwitchReason.RemoteDisconnect:
                _locked = true;
                break;
            case SessionSwitchReason.SessionUnlock:
            case SessionSwitchReason.SessionLogon:
                _locked = false;
                break;
            case SessionSwitchReason.ConsoleConnect:
            case SessionSwitchReason.RemoteConnect:
                // A reconnected session may still show the lock screen: ask the session itself.
                _locked = _queryLocked() ?? _locked;
                break;
        }
    }

    internal void OnPowerModeChanged(PowerModes mode)
    {
        switch (mode)
        {
            case PowerModes.Suspend:
                _suspended = true;
                break;
            case PowerModes.Resume:
                _suspended = false;
                _locked = _queryLocked() ?? _locked;
                break;
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0 || _sessionSwitchHandler is null || _powerModeHandler is null)
        {
            return;
        }

        try
        {
            SystemEvents.SessionSwitch -= _sessionSwitchHandler;
            SystemEvents.PowerModeChanged -= _powerModeHandler;
        }
        catch (InvalidOperationException)
        {
            // SystemEvents could not be initialised in this process; nothing to unsubscribe.
        }
    }

    private void Subscribe()
    {
        // SystemEvents binds to the calling thread when it is STA (assuming a message loop there). Subscribing from
        // a thread-pool (MTA) thread makes it create its own hidden window and message-pump thread instead, so the
        // notifications arrive no matter which thread resolved this singleton.
        try
        {
            Task.Run(() =>
            {
                SystemEvents.SessionSwitch += _sessionSwitchHandler;
                SystemEvents.PowerModeChanged += _powerModeHandler;
            }).Wait(TimeSpan.FromSeconds(10));
        }
        catch (AggregateException)
        {
            // No interactive window station (service, test host without desktop): idle time still works,
            // lock state stays at the value read on start.
        }
    }
}
