using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Metadata;
using Avalonia.Media;

namespace Ungenuity.App.Avalonia.Controls;

/// <summary>
/// Sidebar navigation rail item with a left 3px Cyber Cyan active indicator bar and elevated pill fill.
/// </summary>
[PseudoClasses(":preview-hover")]
public sealed class NavRailItem : RadioButton
{
    public static readonly StyledProperty<Geometry?> IconDataProperty =
        AvaloniaProperty.Register<NavRailItem, Geometry?>(nameof(IconData));

    public static readonly StyledProperty<bool> ForceHoverPreviewProperty =
        AvaloniaProperty.Register<NavRailItem, bool>(nameof(ForceHoverPreview));

    static NavRailItem()
    {
        ForceHoverPreviewProperty.Changed.AddClassHandler<NavRailItem>((x, e) =>
            x.PseudoClasses.Set(":preview-hover", e.GetNewValue<bool>()));
    }

    public Geometry? IconData
    {
        get => GetValue(IconDataProperty);
        set => SetValue(IconDataProperty, value);
    }

    public bool ForceHoverPreview
    {
        get => GetValue(ForceHoverPreviewProperty);
        set => SetValue(ForceHoverPreviewProperty, value);
    }
}
