using Avalonia.Controls;
using Avalonia.Threading;
using Companion.Launcher.Core;

namespace Companion.Launcher.Avalonia;

/// <summary>Long checks of the player's files in the background (0.21.0, <see cref="IBackgroundCheck"/>).</summary>
public sealed partial class CompanionView
{
    BackgroundCheckRunner? checks;
    TextBlock? readinessText;

    void InitializeChecks()
    {
        if (controller.Adapter is not IBackgroundCheck game) return;
        AttachedToVisualTree += (_, _) =>
        {
            if (checks is null)
            {
                checks = new BackgroundCheckRunner(game, action => Dispatcher.UIThread.Post(action));
                checks.Progressed += ShowCheck;
                checks.Finished += () =>
                {
                    if (checks.Error is { } error) Notify(TrF($"The check did not finish: {error}"), true);
                    else if (!ReferenceEquals(status.Foreground, errorBrush)) Notify(Tr("Check finished."));
                    if (current is "play" or "setup") Navigate(current); else { RefreshAvailability(); Refresh(); }
                };
            }
            Refresh();
        };
    }

    /// <summary>Starts the check the current settings need, if any, and shows how far it is.</summary>
    void UpdateChecks()
    {
        if (checks is null || controller.HasChanges) return;
        checks.Update(controller.Profile, controller.Snapshot.Values);
        ShowCheck();
    }

    void ShowCheck()
    {
        if (checks?.Words is not { } words) return;
        if (current == "play" && readinessText is not null) readinessText.Text = words;
        else if (!ReferenceEquals(status.Foreground, errorBrush)) Notify(words);
    }
}
