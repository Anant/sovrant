using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Threading;

namespace Sovrant.Desktop.Views;

public partial class SettingsView : UserControl
{
    public SettingsView()
    {
        InitializeComponent();

        // The typed settings save when you leave the field, or press Enter in it.
        foreach (var box in new[] { DisplayNameBox, MaxTokensBox })
            box.KeyDown += (_, e) =>
            {
                if (e.Key != Key.Enter) return;
                BindingOperations.GetBindingExpressionBase(box, TextBox.TextProperty)?.UpdateSource();
                e.Handled = true;
            };

        PasswordDialog.PropertyChanged += (_, e) =>
        {
            if (e.Property == IsVisibleProperty && PasswordDialog.IsVisible)
                Dispatcher.UIThread.Post(() => CurrentPasswordBox.Focus(), DispatcherPriority.Input);
        };
    }
}
