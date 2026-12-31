using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Sovrant.Desktop.ViewModels;
using Sovrant.Rendering.Forms;

namespace Sovrant.Desktop.Views.Shared;

public partial class FormCardView : UserControl
{
    public FormCardView()
    {
        InitializeComponent();
        SendButton.Content = FormText.Send;
        FootText.Text = FormText.Footnote;
    }

    private FormCardViewModel? Card => DataContext as FormCardViewModel;

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        if (Card is not { } card) return;
        card.Redraw += Draw;
        card.Watch();
        Draw();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        if (Card is { } card)
        {
            card.Redraw -= Draw;
            card.Unwatch();
        }
        base.OnDetachedFromVisualTree(e);
    }

    private void Draw()
    {
        if (Card is not { } card) return;
        var form = card.Form;
        var state = card.State;
        var summary = state == FormState.Sent && !card.IsChanging && !form.AsksForSecrets;

        TitleText.Text = form.Title;
        StateText.Text = form.AsksForSecrets ? string.Empty
            : summary ? FormText.Sent : state == FormState.Passed ? FormText.NotSent : state == FormState.Arriving ? "Writing…" : string.Empty;
        var version = summary ? card.Reply.Answer?.Version : null;
        PreviousButton.IsVisible = VersionLabel.IsVisible = NextButton.IsVisible = version is not null;
        VersionLabel.Text = version is null ? string.Empty : $"{version.Index} of {version.Count}";
        PreviousButton.IsEnabled = version?.PreviousId is not null && card.Reply.CanAnswer;
        NextButton.IsEnabled = version?.NextId is not null && card.Reply.CanAnswer;
        ChangeButton.Content = FormText.Change;
        ChangeButton.IsVisible = summary;
        ChangeButton.IsEnabled = card.Reply.CanAnswer;
        FootBorder.IsVisible = !summary && !form.AsksForSecrets && state != FormState.Passed;
        SendButton.IsEnabled = card.CanSend;
        WordsButton.Content = card.IsChanging ? FormText.Cancel : FormText.InWords;

        Body.Children.Clear();
        if (form.AsksForSecrets)
        {
            Body.Children.Add(Words(FormText.NoSecrets, "TextMuted"));
            return;
        }
        if (summary)
        {
            DrawSummary(form, card.Sent);
            return;
        }
        foreach (var field in form.Fields)
            Body.Children.Add(Field(card, field, state != FormState.Passed));
    }

    private void DrawSummary(ReplyForm form, IReadOnlyDictionary<string, string>? sent)
    {
        var table = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), ColumnSpacing = 16, RowSpacing = 5 };
        for (var row = 0; row < form.Fields.Count; row++)
        {
            table.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
            var label = Words(form.Fields[row].Label, "TextMuted");
            var value = Words(sent?.GetValueOrDefault(form.Fields[row].Name) ?? string.Empty, "TextPrimary");
            Grid.SetRow(label, row);
            Grid.SetRow(value, row);
            Grid.SetColumn(value, 1);
            table.Children.Add(label);
            table.Children.Add(value);
        }
        Body.Children.Add(table);
    }

    private static StackPanel Field(FormCardViewModel card, FormField field, bool enabled)
    {
        var panel = new StackPanel { Spacing = 5 };
        var problem = Words(string.Empty, "StatusFailText");
        void Show()
        {
            problem.Text = card.Problem(field);
            problem.IsVisible = problem.Text is { Length: > 0 };
        }
        void Set(string value)
        {
            card.Set(field, value);
            Show();
        }

        Control input;
        if (field.Kind == FormFieldKind.Check)
        {
            var box = new CheckBox { Content = field.Label, IsChecked = card.Value(field) == ReplyForm.Yes, FontSize = 12.5 };
            box.IsCheckedChanged += (_, _) => Set(box.IsChecked == true ? ReplyForm.Yes : ReplyForm.No);
            input = box;
        }
        else
        {
            panel.Children.Add(Words(field.Label, "TextSecondary"));
            if (field.Kind == FormFieldKind.Choice)
            {
                var list = new ComboBox { ItemsSource = field.Options, SelectedItem = card.Value(field), MinWidth = 240 };
                list.SelectionChanged += (_, _) => Set(list.SelectedItem as string ?? string.Empty);
                input = list;
            }
            else
            {
                var box = new TextBox
                {
                    Text = card.Value(field),
                    PlaceholderText = field.Kind == FormFieldKind.Date ? "2026-03-31" : null,
                };
                box.TextChanged += (_, _) =>
                {
                    // The box raises this once as it appears; only a change is the person's doing.
                    if ((box.Text ?? string.Empty) != card.Value(field)) Set(box.Text ?? string.Empty);
                };
                input = box;
            }
        }
        AutomationProperties.SetName(input, field.Label);
        input.IsEnabled = enabled;
        panel.Children.Add(input);
        panel.Children.Add(problem);
        Show();
        return panel;
    }

    private static TextBlock Words(string text, string brush)
    {
        var words = new TextBlock { Text = text, FontSize = 12.5, TextWrapping = TextWrapping.Wrap };
        words[!TextBlock.ForegroundProperty] = words.GetResourceObservable(brush).ToBinding();
        return words;
    }

    private void OnChange(object? sender, RoutedEventArgs e) => Card?.Change();

    private async void OnPrevious(object? sender, RoutedEventArgs e) => await ShowAsync(Card?.Reply.Answer?.Version?.PreviousId);

    private async void OnNext(object? sender, RoutedEventArgs e) => await ShowAsync(Card?.Reply.Answer?.Version?.NextId);

    private async Task ShowAsync(string? entryId)
    {
        if (Card?.Reply.FormChat is { } chat) await chat.ShowVersionAsync(entryId);
    }

    private async void OnSend(object? sender, RoutedEventArgs e)
    {
        if (Card is { } card) await card.SendAsync();
    }

    private void OnWords(object? sender, RoutedEventArgs e)
    {
        if (Card is not { } card) return;
        if (card.IsChanging) card.Cancel();
        else card.Reply.FormChat?.FocusMessageBox();
    }
}
