using Avalonia;
using Avalonia.Controls;
using Avalonia.Markup.Xaml;

namespace Sovrant.Desktop.Views;

/// <summary>Phase 149 - model, integrations and agent chips shown at chat and agent level (moved out of the top bar).</summary>
public partial class ContextChipsView : UserControl
{
    /// <summary>True in the chat composer: the chips have no border or fill until hovered.</summary>
    public static readonly StyledProperty<bool> BorderlessProperty =
        AvaloniaProperty.Register<ContextChipsView, bool>(nameof(Borderless));

    public bool Borderless
    {
        get => GetValue(BorderlessProperty);
        set => SetValue(BorderlessProperty, value);
    }

    /// <summary>True in Settings: only the model picker, narrow enough for a settings row.</summary>
    public static readonly StyledProperty<bool> ModelOnlyProperty =
        AvaloniaProperty.Register<ContextChipsView, bool>(nameof(ModelOnly));

    public bool ModelOnly
    {
        get => GetValue(ModelOnlyProperty);
        set => SetValue(ModelOnlyProperty, value);
    }

    /// <summary>True in the chat composer: the integrations chip is the chat's Tools menu, with the tool groups.</summary>
    public static readonly StyledProperty<bool> ChatToolsProperty =
        AvaloniaProperty.Register<ContextChipsView, bool>(nameof(ChatTools));

    public bool ChatTools
    {
        get => GetValue(ChatToolsProperty);
        set => SetValue(ChatToolsProperty, value);
    }

    static ContextChipsView()
    {
        BorderlessProperty.Changed.AddClassHandler<ContextChipsView>((v, e) => v.Classes.Set("borderless", e.NewValue is true));
        ChatToolsProperty.Changed.AddClassHandler<ContextChipsView>((v, e) => v.Classes.Set("chattools", e.NewValue is true));
        ModelOnlyProperty.Changed.AddClassHandler<ContextChipsView>((v, e) => v.Classes.Set("modelonly", e.NewValue is true));
    }

    public ContextChipsView()
    {
        InitializeComponent();
        // Hosts (chat composer, agent run panels) sit under other view models; the chips always bind the app's sidebar VM.
        if (DataContext is null && App.Services is not null)
            DataContext = App.Services.GetService(typeof(Sovrant.Desktop.ViewModels.SidebarViewModel));
    }

    private void InitializeComponent() => AvaloniaXamlLoader.Load(this);
}
