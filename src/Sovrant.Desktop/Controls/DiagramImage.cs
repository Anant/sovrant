using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.Svg.Skia;
using Sovrant.Rendering;

namespace Sovrant.Desktop.Controls;

/// <summary>A drawn diagram as a picture, in the colours of the current theme (Phase 152).</summary>
public sealed class DiagramImage : Image
{
    public static readonly StyledProperty<Diagram?> DiagramProperty =
        AvaloniaProperty.Register<DiagramImage, Diagram?>(nameof(Diagram));

    // An Image looks for the styles of Image, not of this class.
    protected override Type StyleKeyOverride => typeof(Image);

    static DiagramImage()
    {
        StretchDirectionProperty.OverrideDefaultValue<DiagramImage>(StretchDirection.DownOnly);
        DiagramProperty.Changed.AddClassHandler<DiagramImage>((image, _) => image.Draw());
    }

    public DiagramImage() => ActualThemeVariantChanged += (_, _) => Draw();

    public Diagram? Diagram
    {
        get => GetValue(DiagramProperty);
        set => SetValue(DiagramProperty, value);
    }

    /// <summary>The picture as shown, at twice its size so that it stays sharp in a document.</summary>
    /// <param name="background">What to put behind it; the drawing itself has none.</param>
    public RenderTargetBitmap? ToBitmap(IBrush background)
    {
        if (Source is not { } source) return null;
        var size = PixelSize.FromSize(source.Size, 2);
        var bitmap = new RenderTargetBitmap(size, new Vector(192, 192));
        using var context = bitmap.CreateDrawingContext();
        var area = new Rect(source.Size);
        context.FillRectangle(background, area);
        context.DrawImage(source, area);
        return bitmap;
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        Draw();
    }

    private void Draw()
    {
        var svg = ActualThemeVariant == ThemeVariant.Light ? Diagram?.LightSvg : Diagram?.DarkSvg;
        Source = svg is null ? null : new SvgImage { Source = SvgSource.LoadFromSvg(svg) };
        AutomationProperties.SetName(this, Diagram?.Description);
    }
}
