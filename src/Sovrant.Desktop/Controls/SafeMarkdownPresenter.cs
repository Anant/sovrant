using System.Diagnostics;
using System.Globalization;
using System.Windows.Input;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Markdig.Extensions.Mathematics;
using Markdig.Extensions.Tables;
using Markdig.Extensions.TaskLists;
using Markdig.Syntax;
using Markdig.Syntax.Inlines;
using Sovrant.Api.Ui;
using Sovrant.Desktop.ViewModels;
using Sovrant.Desktop.Views.Shared;
using Sovrant.Rendering;
using Sovrant.Rendering.Charts;
using Sovrant.Rendering.FollowUps;
using Sovrant.Rendering.Forms;
using Inline = Markdig.Syntax.Inlines.Inline;

namespace Sovrant.Desktop.Controls;

/// <summary>
/// Draws markdown with native Avalonia controls. The text is read by <see cref="ReplyMarkdown"/>, as on the web.
/// While a reply arrives (<see cref="IsArriving"/>) it is redrawn a few times a second, and blocks that did not
/// change keep their controls. Falls back to plain text if reading fails.
/// </summary>
public class SafeMarkdownPresenter : ContentControl
{
    private static readonly FontFamily s_codeFont = new("Consolas,Menlo,DejaVu Sans Mono,Liberation Mono,monospace");

    private readonly DispatcherTimer _redrawTimer = new() { Interval = ReplyMarkdown.RedrawInterval };
    private readonly StackPanel _panel = new() { Spacing = 6 };
    private readonly List<string> _drawnBlocks = [];
    private SelectableTextBlock? _lastText;
    private bool _changedSinceDraw;
    private bool _drawPlanned;

    public static readonly StyledProperty<string?> MarkdownProperty =
        AvaloniaProperty.Register<SafeMarkdownPresenter, string?>(nameof(Markdown));

    public static readonly StyledProperty<bool> IsArrivingProperty =
        AvaloniaProperty.Register<SafeMarkdownPresenter, bool>(nameof(IsArriving));

    public static readonly StyledProperty<ICommand?> AskForFixCommandProperty =
        AvaloniaProperty.Register<SafeMarkdownPresenter, ICommand?>(nameof(AskForFixCommand));

    public string? Markdown
    {
        get => GetValue(MarkdownProperty);
        set => SetValue(MarkdownProperty, value);
    }

    public static readonly StyledProperty<MessageViewModel?> FormChatProperty =
        AvaloniaProperty.Register<SafeMarkdownPresenter, MessageViewModel?>(nameof(FormChat));

    /// <summary>The reply being shown, when it is in a chat: a form in it can then be answered.</summary>
    public MessageViewModel? FormChat
    {
        get => GetValue(FormChatProperty);
        set => SetValue(FormChatProperty, value);
    }

    /// <summary>True while more text is expected.</summary>
    public bool IsArriving
    {
        get => GetValue(IsArrivingProperty);
        set => SetValue(IsArrivingProperty, value);
    }

    /// <summary>Sends a message about a diagram that couldn't be drawn; leave it out where there is no chat to send it to.</summary>
    public ICommand? AskForFixCommand
    {
        get => GetValue(AskForFixCommandProperty);
        set => SetValue(AskForFixCommandProperty, value);
    }

    static SafeMarkdownPresenter()
    {
        MarkdownProperty.Changed.AddClassHandler<SafeMarkdownPresenter>((presenter, _) => presenter.OnTextChanged());
        IsArrivingProperty.Changed.AddClassHandler<SafeMarkdownPresenter>((presenter, _) => presenter.PlanDraw());
    }

    public SafeMarkdownPresenter()
    {
        _redrawTimer.Tick += (_, _) =>
        {
            _redrawTimer.Stop();
            if (_changedSinceDraw) PlanDraw();
        };
    }

    private void OnTextChanged()
    {
        _changedSinceDraw = true;
        if (!IsArriving || !_redrawTimer.IsEnabled) PlanDraw();
    }

    private void PlanDraw()
    {
        if (_drawPlanned) return;
        _drawPlanned = true;
        Dispatcher.UIThread.Post(() =>
        {
            _drawPlanned = false;
            Draw();
        }, DispatcherPriority.Background);
    }

    private void Draw()
    {
        _changedSinceDraw = false;
        _redrawTimer.Stop();
        var text = Markdown;
        if (string.IsNullOrEmpty(text))
        {
            Clear();
            Content = null;
            return;
        }

        try
        {
            DrawBlocks(text);
            Content = _panel;
        }
        catch (Exception)
        {
            Clear();
            Content = CreateFallback(text);
        }

        if (IsArriving) _redrawTimer.Start();
    }

    private void Clear()
    {
        _panel.Children.Clear();
        _drawnBlocks.Clear();
    }

    private void DrawBlocks(string text)
    {
        var document = ReplyMarkdown.Parse(text, IsArriving, out var source);
        // A link's address can be given further down, which changes blocks whose own text stays the same.
        var addresses = document.OfType<LinkReferenceDefinitionGroup>().Sum(group => group.Count);
        var index = 0;
        foreach (var block in document)
        {
            var last = IsArriving && block == document[^1];
            var start = Math.Clamp(block.Span.Start, 0, source.Length);
            var end = Math.Clamp(block.Span.End + 1, start, source.Length);
            var key = string.Create(CultureInfo.InvariantCulture, $"{block.GetType().Name} {addresses} {last} {source[start..end]}");
            if (index < _drawnBlocks.Count && _drawnBlocks[index] == key)
            {
                index++;
                continue;
            }

            _lastText = null;
            if (RenderBlock(block) is not { } control) continue;
            if (last) AddCaret(_lastText);

            if (index < _drawnBlocks.Count)
            {
                _drawnBlocks[index] = key;
                _panel.Children[index] = control;
            }
            else
            {
                _drawnBlocks.Add(key);
                _panel.Children.Add(control);
            }
            index++;
        }

        _drawnBlocks.RemoveRange(index, _drawnBlocks.Count - index);
        _panel.Children.RemoveRange(index, _panel.Children.Count - index);
    }

    /// <summary>The mark after the last word of a reply that is still arriving.</summary>
    private void AddCaret(SelectableTextBlock? text) =>
        text?.Inlines?.Add(new InlineUIContainer(new Border
        {
            Width = 7,
            Height = 14,
            Margin = new Thickness(2, 0, 0, 0),
            CornerRadius = new CornerRadius(1),
            Background = ThemeBrush("BrandPrimary", "#6D52C6"),
        }) { BaselineAlignment = BaselineAlignment.Center });

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        ActualThemeVariantChanged -= OnThemeChanged;
        ActualThemeVariantChanged += OnThemeChanged;
        if (Content is null && !string.IsNullOrEmpty(Markdown))
            PlanDraw();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        ActualThemeVariantChanged -= OnThemeChanged;
        _redrawTimer.Stop();
        base.OnDetachedFromVisualTree(e);
    }

    // The brushes are looked up when the text is built, so a light/dark switch needs a rebuild.
    private void OnThemeChanged(object? sender, EventArgs e)
    {
        Clear();
        PlanDraw();
    }

    private IBrush ThemeBrush(string resourceKey, string fallbackHex)
    {
        if (this.TryFindResource(resourceKey, out var val) && val is IBrush brush)
            return brush;
        // Rendering can run before the control is in the tree (a drawer body, say): ask the app for the current theme's brush
        // rather than using a hard-coded dark-theme colour, which is invisible on the light theme.
        var app = Application.Current;
        if (app is not null && app.TryGetResource(resourceKey, app.ActualThemeVariant, out var appVal) && appVal is IBrush appBrush)
            return appBrush;
        return new SolidColorBrush(Color.Parse(fallbackHex));
    }

    private Border CreatePlaceholder(string words) => new()
    {
        Margin = new Thickness(0, 8, 0, 12),
        Padding = new Thickness(12, 9),
        CornerRadius = new CornerRadius(11),
        BorderThickness = new Thickness(1),
        BorderBrush = ThemeBrush("SurfaceBorder", "#3A3A3A"),
        Background = ThemeBrush("SurfaceCard", "#2A2A2A"),
        Child = new TextBlock { Text = words, FontSize = 12.5, Foreground = ThemeBrush("TextMuted", "#9E9E9E") },
    };

    private Control? RenderBlock(Block block)
    {
        switch (block)
        {
            case HeadingBlock heading:
                var fontSize = heading.Level switch
                {
                    1 => 22.0,
                    2 => 18.0,
                    3 => 16.0,
                    _ => 15.0,
                };
                var headerTb = new SelectableTextBlock
                {
                    FontSize = fontSize,
                    FontWeight = FontWeight.Bold,
                    TextWrapping = TextWrapping.Wrap,
                    Foreground = ThemeBrush("TextPrimary", "#E0E0E0"),
                    Margin = new Thickness(0, 4, 0, 2),
                };
                SetInlines(headerTb, heading.Inline);
                return headerTb;

            case ParagraphBlock paragraph:
                var paraTb = new SelectableTextBlock
                {
                    FontSize = 14,
                    TextWrapping = TextWrapping.Wrap,
                    Foreground = ThemeBrush("TextPrimary", "#E0E0E0"),
                    Margin = new Thickness(0, 2, 0, 2),
                };
                SetInlines(paraTb, paragraph.Inline);
                return paraTb;

            case CodeBlock code when DiagramDrawer.IsDiagram(ReplyMarkdown.LanguageOf(code)) && !ReplyMarkdown.IsBeingWritten(code, IsArriving):
                return new DiagramCardView
                {
                    DataContext = new DiagramCardViewModel(ReplyMarkdown.CodeOf(code)),
                    [!DiagramCardView.AskForFixCommandProperty] = this[!AskForFixCommandProperty],
                };

            // Suggestions are buttons under the reply, not part of its text.
            case CodeBlock { Parent: MarkdownDocument } code when ChartReader.IsChart(ReplyMarkdown.LanguageOf(code))
                    && (ReplyMarkdown.IsBeingWritten(code, IsArriving)
                        ? FollowUpReader.MayBeFollowUps(ReplyMarkdown.CodeOf(code))
                        : FollowUpReader.LooksLikeFollowUps(ReplyMarkdown.CodeOf(code))):
                return null;

            case CodeBlock code when ChartReader.IsChart(ReplyMarkdown.LanguageOf(code)) && ReplyMarkdown.IsBeingWritten(code, IsArriving):
                return CreatePlaceholder(FormReader.LooksLikeForm(ReplyMarkdown.CodeOf(code)) ? FormText.Writing
                    : ChartReader.LooksLikeTable(ReplyMarkdown.CodeOf(code)) ? "Table · Writing…" : "Chart · Writing…");

            case CodeBlock { Parent: MarkdownDocument } code when FormChat is { FormChat: not null } reply
                    && ChartReader.IsChart(ReplyMarkdown.LanguageOf(code)) && FormReader.LooksLikeForm(ReplyMarkdown.CodeOf(code))
                    && FormReader.Read(ReplyMarkdown.CodeOf(code)) is { } form:
                return new FormCardView { DataContext = new FormCardViewModel(ReplyMarkdown.CodeOf(code), form, reply) };

            case CodeBlock code when ChartReader.IsChart(ReplyMarkdown.LanguageOf(code)) && ChartReader.Read(ReplyMarkdown.CodeOf(code)) is { } chart:
                return new ChartCardView { DataContext = new ChartCardViewModel(chart) };

            case CodeBlock code:
                return CreateCodeBlock(code);

            case ListBlock list:
                return RenderList(list);

            case ThematicBreakBlock:
                return new Border
                {
                    Height = 1,
                    Background = ThemeBrush("SurfaceBorder", "#3A3A3A"),
                    Margin = new Thickness(0, 8),
                };

            case QuoteBlock quote:
                var quotePanel = new StackPanel { Spacing = 4 };
                foreach (var child in quote)
                {
                    var c = RenderBlock(child);
                    if (c is not null) quotePanel.Children.Add(c);
                }
                return new Border
                {
                    BorderBrush = ThemeBrush("BrandPrimary", "#6D52C6"),
                    BorderThickness = new Thickness(3, 0, 0, 0),
                    Padding = new Thickness(12, 4, 0, 4),
                    Child = quotePanel,
                    Margin = new Thickness(0, 4),
                };

            case Table table:
                return RenderTable(table);

            case LinkReferenceDefinitionGroup:
                return null;

            // Kinds without a look of their own, such as footnotes: show what is in them.
            case ContainerBlock container:
                var parts = new StackPanel { Spacing = 4 };
                foreach (var child in container)
                    if (RenderBlock(child) is { } part) parts.Children.Add(part);
                return parts;

            case LeafBlock { Inline: not null } leaf:
                var leafText = new SelectableTextBlock
                {
                    FontSize = 14,
                    TextWrapping = TextWrapping.Wrap,
                    Foreground = ThemeBrush("TextPrimary", "#E0E0E0"),
                };
                SetInlines(leafText, leaf.Inline);
                return leafText;

            default:
                return null;
        }
    }

    private Border CreateCodeBlock(CodeBlock block)
    {
        var code = ReplyMarkdown.CodeOf(block);
        var language = ReplyMarkdown.LanguageOf(block);

        var header = new DockPanel { Margin = new Thickness(14, 4, 8, 4), MinHeight = 28 };
        Control action = ReplyMarkdown.IsBeingWritten(block, IsArriving)
            ? new TextBlock
            {
                Text = "Writing…",
                FontSize = 12,
                Foreground = ThemeBrush("TextMuted", "#9E9E9E"),
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 6, 0),
            }
            : CreateCopyButton(code);
        DockPanel.SetDock(action, Dock.Right);
        header.Children.Add(action);
        header.Children.Add(new TextBlock
        {
            Text = language,
            FontFamily = s_codeFont,
            FontSize = 12,
            Foreground = ThemeBrush("TextMuted", "#9E9E9E"),
            VerticalAlignment = VerticalAlignment.Center,
        });

        var codeText = new SelectableTextBlock
        {
            FontFamily = s_codeFont,
            FontSize = 12,
            LineHeight = 20,
            Foreground = ThemeBrush("TextPrimary", "#E0E0E0"),
            TextWrapping = TextWrapping.NoWrap,
            Padding = new Thickness(14, 12),
            Inlines = [],
        };
        foreach (var piece in CodeColors.Split(code, language))
        {
            var run = new Run(piece.Text);
            if (CodeBrush(piece.Kind) is { } brush) run.Foreground = brush;
            codeText.Inlines.Add(run);
        }
        _lastText = codeText;

        var panel = new StackPanel();
        panel.Children.Add(new Border
        {
            BorderBrush = ThemeBrush("SurfaceBorder", "#3A3A3A"),
            BorderThickness = new Thickness(0, 0, 0, 1),
            Child = header,
        });
        panel.Children.Add(new ScrollViewer
        {
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
            Content = codeText,
        });

        return new Border
        {
            Background = ThemeBrush("SurfaceCard", "#2A2A2A"),
            BorderBrush = ThemeBrush("SurfaceBorder", "#3A3A3A"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(11),
            Margin = new Thickness(0, 4),
            Child = panel,
        };
    }

    private IBrush? CodeBrush(CodeKind kind) => kind switch
    {
        CodeKind.Keyword => ThemeBrush("CodeKeyword", "#B7A2F5"),
        CodeKind.Text => ThemeBrush("CodeText", "#7CC58F"),
        CodeKind.Name => ThemeBrush("CodeName", "#7FB4E6"),
        CodeKind.Number => ThemeBrush("CodeNumber", "#E3B062"),
        CodeKind.Comment => ThemeBrush("CodeComment", "#9E9E9E"),
        _ => null,
    };

    private Button CreateCopyButton(string code)
    {
        var button = new Button
        {
            Content = "Copy",
            FontSize = 12,
            Padding = new Thickness(8, 4),
            Background = Brushes.Transparent,
            Foreground = ThemeBrush("TextSecondary", "#AAAAAA"),
            BorderThickness = new Thickness(0),
            CornerRadius = new CornerRadius(7),
            Cursor = new Cursor(StandardCursorType.Hand),
        };
        button.Click += async (_, _) =>
        {
            if (TopLevel.GetTopLevel(button)?.Clipboard is not { } clipboard) return;
            await clipboard.SetValueAsync(DataFormat.Text, code);
            button.Content = "Copied!";
            await Task.Delay(1500);
            button.Content = "Copy";
        };
        return button;
    }

    private Border RenderList(ListBlock list)
    {
        var panel = new StackPanel { Spacing = 2, Margin = new Thickness(0, 4) };
        var index = int.TryParse(list.OrderedStart, NumberStyles.None, CultureInfo.InvariantCulture, out var first) ? first : 1;

        foreach (var item in list)
        {
            if (item is not ListItemBlock listItem) continue;

            var bullet = list.IsOrdered ? $"{index++}." : "\u2022";
            var bulletWidth = list.IsOrdered ? 24 : 16;

            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition(new GridLength(bulletWidth)));
            grid.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Star));

            var bulletBlock = new TextBlock
            {
                Text = bullet,
                FontSize = 14,
                Foreground = ThemeBrush("TextSecondary", "#999999"),
                TextAlignment = TextAlignment.Right,
                VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(0, 2, 6, 0),
            };
            Grid.SetColumn(bulletBlock, 0);
            grid.Children.Add(bulletBlock);

            var contentPanel = new StackPanel { Spacing = 2 };
            Grid.SetColumn(contentPanel, 1);
            foreach (var child in listItem)
            {
                var c = RenderBlock(child);
                if (c is not null) contentPanel.Children.Add(c);
            }
            grid.Children.Add(contentPanel);
            panel.Children.Add(grid);
        }

        return new Border
        {
            Padding = new Thickness(16, 0, 0, 0),
            Child = panel,
        };
    }

    private void SetInlines(SelectableTextBlock tb, ContainerInline? inlines)
    {
        var avInlines = new InlineCollection();
        foreach (var inline in inlines ?? Enumerable.Empty<Inline>())
            AddInline(avInlines, inline);

        tb.Inlines = avInlines;
        _lastText = tb;
    }

    private void AddInline(InlineCollection inlines, Inline inline)
    {
        switch (inline)
        {
            case LiteralInline literal:
                inlines.Add(new Run(literal.Content.ToString()));
                break;

            case EmphasisInline emphasis:
                var span = new Span();
                if (emphasis.DelimiterChar is '*' or '_')
                {
                    if (emphasis.DelimiterCount >= 2) span.FontWeight = FontWeight.Bold;
                    else span.FontStyle = FontStyle.Italic;
                }
                else if (emphasis is { DelimiterChar: '~', DelimiterCount: >= 2 })
                {
                    span.TextDecorations = TextDecorations.Strikethrough;
                }
                foreach (var child in emphasis)
                    AddInline(span.Inlines, child);
                inlines.Add(span);
                break;

            case HtmlEntityInline entity:
                inlines.Add(new Run(entity.Transcoded.ToString()));
                break;

            case MathInline math:
                inlines.Add(new Run(math.Content.ToString()));
                break;

            case TaskList task:
                inlines.Add(new InlineUIContainer(new Border
                {
                    Width = 14,
                    Height = 14,
                    CornerRadius = new CornerRadius(3),
                    BorderThickness = new Thickness(1),
                    BorderBrush = ThemeBrush("TextMuted", "#9E9E9E"),
                    Child = task.Checked ? new SovrantIcon { IconName = IconNames.Done, Size = 10 } : null,
                }) { BaselineAlignment = BaselineAlignment.Center });
                break;

            case CodeInline code:
                var codeRun = new Run(code.Content)
                {
                    FontFamily = s_codeFont,
                    Background = ThemeBrush("SurfaceHover", "#2A2A2A"),
                    Foreground = ThemeBrush("TextPrimary", "#E0E0E0"),
                };
                inlines.Add(codeRun);
                break;

            case LineBreakInline lineBreak:
                inlines.Add(lineBreak.IsHard ? new LineBreak() : new Run(" "));
                break;

            case LinkInline link:
            {
                var url = link.Url ?? "";
                var words = PlainText(link);
                var displayText = words.Length > 0 ? words : url;
                if (link.IsImage)
                {
                    // Phase 136: an image icon instead of an emoji prefix.
                    inlines.Add(new InlineUIContainer(
                        new SovrantIcon { IconName = IconNames.Image, Size = 13, Margin = new Thickness(0, 0, 4, 0) })
                    { BaselineAlignment = BaselineAlignment.Center });
                }
                inlines.Add(MakeLinkInline(displayText, url));
                break;
            }

            case AutolinkInline autolink:
                inlines.Add(MakeLinkInline(autolink.Url, autolink.Url));
                break;

            default:
                // For any other inline, try to get its text content
                if (inline is ContainerInline container)
                {
                    foreach (var child in container)
                        AddInline(inlines, child);
                }
                break;
        }
    }

    private Avalonia.Controls.Documents.Inline MakeLinkInline(string displayText, string url)
    {
        if (!SafeMarkdown.CanOpenOutsideBrowser(url))
            return new Run(displayText);

        var btn = new Button
        {
            Content = displayText,
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Padding = new Thickness(0),
            Cursor = new Cursor(StandardCursorType.Hand),
            Foreground = ThemeBrush("BrandPrimary", "#6D52C6"),
            FontSize = 14,
            VerticalAlignment = VerticalAlignment.Center,
        };
        btn.Click += (_, _) => OpenUrl(url);
        return new InlineUIContainer { Child = btn, BaselineAlignment = BaselineAlignment.TextBottom };
    }

    private static void OpenUrl(string url)
    {
        try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException) { /* no browser to open it with */ }
    }

    private Control RenderTable(Table table)
    {
        var rows = table.OfType<TableRow>().ToList();
        if (rows.Count == 0) return new TextBlock { Text = string.Empty };

        var colCount = rows.Max(r => r.Count);
        if (colCount == 0) return new TextBlock { Text = string.Empty };

        var grid = new Grid();
        for (var c = 0; c < colCount; c++)
            grid.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Star));

        for (var r = 0; r < rows.Count; r++)
        {
            grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
            var row = rows[r];
            for (var c = 0; c < row.Count; c++)
            {
                var cell = (TableCell)row[c];
                var isHeader = row.IsHeader;
                var cellText = new SelectableTextBlock
                {
                    FontSize = 13,
                    FontWeight = isHeader ? FontWeight.SemiBold : FontWeight.Normal,
                    TextWrapping = TextWrapping.Wrap,
                    Foreground = ThemeBrush("TextPrimary", "#E0E0E0"),
                };
                SetInlines(cellText, cell.OfType<ParagraphBlock>().FirstOrDefault()?.Inline);

                var cellBorder = new Border
                {
                    BorderBrush = ThemeBrush("SurfaceBorder", "#3A3A3A"),
                    BorderThickness = new Thickness(0, 0, 1, 1),
                    Padding = new Thickness(8, 5),
                    Background = isHeader
                        ? ThemeBrush("SurfaceHover", "#2A2A2A")
                        : Brushes.Transparent,
                    Child = cellText,
                };

                Grid.SetRow(cellBorder, r);
                Grid.SetColumn(cellBorder, c);
                grid.Children.Add(cellBorder);
            }
        }

        return new Border
        {
            BorderBrush = ThemeBrush("SurfaceBorder", "#3A3A3A"),
            BorderThickness = new Thickness(1, 1, 0, 0),
            Margin = new Thickness(0, 4),
            Child = grid,
        };
    }

    private static string PlainText(ContainerInline container) =>
        string.Concat(container.Descendants().Select(inline => inline switch
        {
            LiteralInline literal => literal.Content.ToString(),
            CodeInline code => code.Content,
            HtmlEntityInline entity => entity.Transcoded.ToString(),
            _ => string.Empty,
        }));

    private SelectableTextBlock CreateFallback(string text) => new()
    {
        Text = text,
        TextWrapping = TextWrapping.Wrap,
        FontSize = 14,
        Foreground = ThemeBrush("TextPrimary", "#E0E0E0"),
    };
}
