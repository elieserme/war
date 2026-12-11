using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Media;

namespace Decisao.Desktop.Controls;

/// <summary>
/// A Phosphor duotone icon (docs/12 §6) from Assets/Icons.axaml: the stroke in the color of the text
/// around it and the second tone in the primary color, light. Vector: sharp at any scale.
/// </summary>
public sealed class Icon : Control
{
    public static readonly StyledProperty<string> KindProperty = AvaloniaProperty.Register<Icon, string>(nameof(Kind), "");

    public static readonly StyledProperty<IBrush?> ForegroundProperty = TextElement.ForegroundProperty.AddOwner<Icon>();

    public static readonly StyledProperty<IBrush?> ToneProperty = AvaloniaProperty.Register<Icon, IBrush?>(nameof(Tone));

    static Icon()
    {
        AffectsRender<Icon>(KindProperty, ForegroundProperty, ToneProperty);
        AffectsMeasure<Icon>(KindProperty);
    }

    public Icon()
    {
        Width = 20;
        Height = 20;
    }

    /// <summary>The name of the icon: Cart, Wrench, Package... (tools/icons.mjs).</summary>
    public string Kind
    {
        get => GetValue(KindProperty);
        set => SetValue(KindProperty, value);
    }

    public IBrush? Foreground
    {
        get => GetValue(ForegroundProperty);
        set => SetValue(ForegroundProperty, value);
    }

    /// <summary>The second tone; the primary color when not set.</summary>
    public IBrush? Tone
    {
        get => GetValue(ToneProperty);
        set => SetValue(ToneProperty, value);
    }

    Geometry? Find(string key) => this.TryFindResource(key, out var value) ? value as Geometry : null;

    public override void Render(DrawingContext context)
    {
        if (Kind.Length == 0)
            return;
        var stroke = Find("Icon." + Kind);
        var tone = Find("Icon." + Kind + ".Tone");
        if (stroke is null)
            return;
        var size = Math.Min(Bounds.Width, Bounds.Height);
        var scale = size / 256;
        var offset = new Point((Bounds.Width - size) / 2, (Bounds.Height - size) / 2);
        using (context.PushTransform(Matrix.CreateScale(scale, scale) * Matrix.CreateTranslation(offset.X, offset.Y)))
        {
            if (tone is not null)
                using (context.PushOpacity(0.35))
                    context.DrawGeometry(Tone ?? (this.TryFindResource("Brand.Primary", ActualThemeVariant, out var b) ? b as IBrush : null) ?? Brushes.MediumPurple,
                        null, tone);
            context.DrawGeometry(Foreground ?? Brushes.Gray, null, stroke);
        }
    }
}
