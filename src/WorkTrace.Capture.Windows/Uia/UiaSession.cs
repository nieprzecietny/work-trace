using FlaUI.UIA3;

namespace WorkTrace.Capture.Windows.Uia;

/// <summary>
/// Per-thread UI Automation client, created and used only on its <see cref="ComWorker{TState}"/> thread (MTA, as
/// recommended for UIA clients). UIA's own connection and transaction timeouts bound each cross-process call, so
/// most unresponsive providers fail with a timeout error instead of hanging the thread.
/// </summary>
internal sealed class UiaSession : IDisposable
{
    private UiaSession(UIA3Automation automation) => Automation = automation;

    public UIA3Automation Automation { get; }

    public static UiaSession Create()
    {
        var automation = new UIA3Automation
        {
            ConnectionTimeout = TimeSpan.FromMilliseconds(1000),
            TransactionTimeout = TimeSpan.FromMilliseconds(1500),
        };
        return new UiaSession(automation);
    }

    public static ComWorker<UiaSession> CreateWorker(string name) => new(name, ApartmentState.MTA, Create);

    public void Dispose() => Automation.Dispose();
}
