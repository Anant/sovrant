using Avalonia.Controls;
using Avalonia.Interactivity;
using Sovrant.Desktop.ViewModels;

namespace Sovrant.Desktop.Views;

public partial class ChatSkillsView : UserControl
{
    public ChatSkillsView() => InitializeComponent();

    /// <summary>"+ → Skill" in the message box. The bar shows itself even when the team has no skill yet, to reach the built-in ones.</summary>
    public void OpenPicker()
    {
        if (DataContext is not ChatSkillsViewModel) return;
        IsVisible = true;
        AddSkill.Flyout?.ShowAt(AddSkill);
    }

    private void OnManageClick(object? sender, RoutedEventArgs e)
    {
        AddSkill.Flyout?.Hide();
        if (TopLevel.GetTopLevel(this)?.DataContext is MainViewModel main)
            main.Sidebar.NavigateCommand.Execute("Skills");
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (DataContext is not ChatSkillsViewModel vm)
        {
            IsVisible = false;
            return;
        }
        // As on Web: nothing above the box until the team has a skill or the chat carries one.
        IsVisible = vm.HasAny;
        vm.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(ChatSkillsViewModel.HasAny))
                IsVisible = vm.HasAny;
        };
    }
}
