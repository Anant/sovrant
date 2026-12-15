using Avalonia.Controls.Primitives;
using Avalonia.Threading;

namespace Sovrant.Desktop.Views;

/// <summary>
/// Closing a flyout from inside a click on one of its rows. Hiding the popup detaches its rows, which clears each row's
/// bindings (command parameter, tag) before the row's command has run, so the command arrived empty and nothing happened
/// (the workspace picker hit this; the collapsed-rail flyouts used the same pattern). The hide is posted so the click
/// finishes first.
/// </summary>
public static class FlyoutHiding
{
    public static void HideAfterClick(FlyoutBase? flyout)
    {
        if (flyout is null)
            return;
        Dispatcher.UIThread.Post(flyout.Hide, DispatcherPriority.Background);
    }
}
