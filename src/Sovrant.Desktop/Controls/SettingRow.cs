using Avalonia;
using Avalonia.Controls;

namespace Sovrant.Desktop.Controls;

/// <summary>
/// Phase 158 - one setting: its name and what it does on the left, its control on the right (the Desktop twin of the Web
/// <c>SettingRow</c>). The look is in Themes/SovrantPatterns.axaml.
/// </summary>
public sealed class SettingRow : ContentControl
{
    public static readonly StyledProperty<string> LabelProperty =
        AvaloniaProperty.Register<SettingRow, string>(nameof(Label), string.Empty);

    public static readonly StyledProperty<string> HelpProperty =
        AvaloniaProperty.Register<SettingRow, string>(nameof(Help), string.Empty);

    public string Label { get => GetValue(LabelProperty); set => SetValue(LabelProperty, value); }
    public string Help { get => GetValue(HelpProperty); set => SetValue(HelpProperty, value); }
}
