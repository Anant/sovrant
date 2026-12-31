using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Data;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Sovrant.Desktop.Views;
using Xunit;

namespace Sovrant.Ui.Tests;

/// <summary>
/// The collapsed rail's flyouts close through <see cref="FlyoutHiding"/> after a row is clicked. The workspace picker lost
/// its pick when it closed inside the click; the same bug could not be reproduced for the rail flyouts in the headless
/// harness, so this is a defensive change. The test clicks a row the way a person does and checks the command still got
/// its value and the flyout closed.
/// </summary>
public sealed class DesktopRailFlyoutTests
{
    private sealed record Row(string Id);

    private static async Task SettleAsync()
    {
        for (var i = 0; i < 25; i++) { Dispatcher.UIThread.RunJobs(); await Task.Delay(10); }
    }

    private static async Task<(string? Received, bool Closed)> ClickRowAsync()
    {
        string? received = null;
        var owner = new Button { Content = "icon", Width = 60, Height = 40 };
        var flyout = new Flyout { ShowMode = FlyoutShowMode.Standard };
        Button? item = null;
        var items = new ItemsControl
        {
            ItemsSource = new[] { new Row("agents") },
            ItemTemplate = new Avalonia.Controls.Templates.FuncDataTemplate<Row>((_, _) =>
            {
                var b = new Button { Content = "Agents", Height = 32, Width = 200 };
                b.Bind(Button.CommandParameterProperty, new Binding());              // CommandParameter="{Binding}"
                b.Command = new TestCommand(p => received = (p as Row)?.Id);
                b.Click += (_, _) => FlyoutHiding.HideAfterClick(flyout);
                item = b;
                return b;
            }),
        };
        flyout.Content = new StackPanel { Children = { items } };
        FlyoutBase.SetAttachedFlyout(owner, flyout);

        var window = new Window { Width = 400, Height = 300, Content = owner };
        window.Show();
        try
        {
            Dispatcher.UIThread.RunJobs();
            FlyoutBase.ShowAttachedFlyout(owner);
            Dispatcher.UIThread.RunJobs();

            var row = item!;
            var at = row.TranslatePoint(new Point(row.Bounds.Width / 2, row.Bounds.Height / 2), window)!.Value;
            window.MouseMove(at);
            window.MouseDown(at, MouseButton.Left);
            window.MouseUp(at, MouseButton.Left);
            await SettleAsync();
            return (received, !flyout.IsOpen);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task A_Flyout_Row_Click_Runs_The_Command_With_Its_Parameter_And_Closes_The_Flyout()
    {
        var (received, closed) = await ClickRowAsync();
        Assert.Equal("agents", received);
        Assert.True(closed);
    }

    private sealed class TestCommand(Action<object?> run) : System.Windows.Input.ICommand
    {
        public event EventHandler? CanExecuteChanged { add { } remove { } }
        public bool CanExecute(object? parameter) => true;
        public void Execute(object? parameter) => run(parameter);
    }
}
