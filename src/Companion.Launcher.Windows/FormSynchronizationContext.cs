namespace Companion.Launcher.Windows;

/// <summary>
/// Posts continuations back to one form and stays current while they run, so every await in a chain resumes on the UI
/// thread. Application.Run installs WinForms' own context, but it is removed again when any other message loop on the
/// thread ends (DoEvents, a test harness, a host that shows the form itself), leaving the base context, which resumes on
/// the thread pool and then builds controls off the UI thread.
/// </summary>
internal sealed class FormSynchronizationContext : SynchronizationContext
{
    private readonly Control owner;
    public FormSynchronizationContext(Control owner) => this.owner = owner;

    public override void Post(SendOrPostCallback callback, object? state)
    {
        // A continuation that arrives after the form closed has nothing left to update.
        if (owner.IsDisposed || owner.Disposing || !owner.IsHandleCreated) return;
        try { owner.BeginInvoke(() => Run(callback, state)); }
        catch (InvalidOperationException) when (owner.IsDisposed || !owner.IsHandleCreated) { }
    }

    public override void Send(SendOrPostCallback callback, object? state)
    {
        if (owner.InvokeRequired) owner.Invoke(() => Run(callback, state));
        else Run(callback, state);
    }

    public override SynchronizationContext CreateCopy() => this;

    private void Run(SendOrPostCallback callback, object? state)
    {
        var previous = Current;
        SetSynchronizationContext(this);
        try { callback(state); }
        finally { SetSynchronizationContext(previous); }
    }
}
