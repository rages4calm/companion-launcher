using Companion.Launcher.Core;

namespace Companion.Launcher.Windows;

/// <summary>Long checks of the player's files in the background (0.21.0, <see cref="IBackgroundCheck"/>), and a smoke render nobody sees.</summary>
public sealed partial class LauncherForm
{
    private BackgroundCheckRunner? checks;

    private void InitializeChecks()
    {
        if (controller.Adapter is not IBackgroundCheck game) return;
        Shown += (_, _) =>
        {
            if (unseen || checks is not null) return;   // a smoke render does not read the player's disc
            checks = new BackgroundCheckRunner(game, action => { if (!IsDisposed && IsHandleCreated) try { BeginInvoke(action); } catch (InvalidOperationException) { } });
            checks.Progressed += ShowCheck;
            checks.Finished += () =>
            {
                if (checks.Error is { } error) Notify(TrF($"The check did not finish: {error}"), true);
                else if (status.ForeColor != palette.Error) Notify(Tr("Check finished."));
                if (currentPage is "play" or "setup") RebuildPage(); else { RefreshAvailability(); RefreshActions(); }
            };
            RefreshActions();
        };
    }

    /// <summary>Starts the check the current settings need, if any, and shows how far it is.</summary>
    private void UpdateChecks()
    {
        if (checks is null || controller.HasChanges) return;
        checks.Update(controller.Profile, controller.Snapshot.Values);
        ShowCheck();
    }

    private void ShowCheck()
    {
        if (checks?.Words is not { } words) return;
        if (readinessLabel is { IsDisposed: false } && currentPage == "play") { readinessLabel.Text = words; readinessLabel.ForeColor = palette.Muted; }
        else if (status.ForeColor != palette.Error) Notify(words);
    }

    /// <summary>Set for a smoke render: the window is drawn far outside every screen, is not in the taskbar and never takes the focus.</summary>
    private bool unseen;
    protected override bool ShowWithoutActivation => unseen;
    protected override CreateParams CreateParams
    {
        get
        {
            var parameters = base.CreateParams;
            if (unseen) parameters.ExStyle |= 0x08000000 | 0x80;   // WS_EX_NOACTIVATE, WS_EX_TOOLWINDOW
            return parameters;
        }
    }

    private void HideFromScreen()
    {
        unseen = true;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        Location = new Point(-32000, -32000);
        if (IsHandleCreated) RecreateHandle();
    }
}
