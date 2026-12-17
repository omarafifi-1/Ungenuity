using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Metadata;
using Avalonia.Media;

namespace Ungenuity.App.Avalonia.Controls;

public enum StatusPillTone
{
    Success,
    Info,
    Warning,
    Muted,
}

/// <summary>
/// Pill-shaped hardware/DSP status badge (999px radius) supporting Success, Info, Warning (Amber), and Muted tones.
/// </summary>
[PseudoClasses(":success", ":info", ":warning", ":muted", ":has-icon")]
public sealed class StatusPill : ContentControl
{
    public static readonly StyledProperty<StatusPillTone> ToneProperty =
        AvaloniaProperty.Register<StatusPill, StatusPillTone>(nameof(Tone), StatusPillTone.Info);

    public static readonly StyledProperty<bool> ShowDotProperty =
        AvaloniaProperty.Register<StatusPill, bool>(nameof(ShowDot), true);

    public static readonly StyledProperty<Geometry?> IconDataProperty =
        AvaloniaProperty.Register<StatusPill, Geometry?>(nameof(IconData));

    static StatusPill()
    {
        ToneProperty.Changed.AddClassHandler<StatusPill>((x, e) => x.UpdateToneClasses(e.GetNewValue<StatusPillTone>()));
        IconDataProperty.Changed.AddClassHandler<StatusPill>((x, e) => x.PseudoClasses.Set(":has-icon", e.GetNewValue<Geometry?>() is not null));
    }

    public StatusPill()
    {
        UpdateToneClasses(Tone);
    }

    public StatusPillTone Tone
    {
        get => GetValue(ToneProperty);
        set => SetValue(ToneProperty, value);
    }

    public bool ShowDot
    {
        get => GetValue(ShowDotProperty);
        set => SetValue(ShowDotProperty, value);
    }

    public Geometry? IconData
    {
        get => GetValue(IconDataProperty);
        set => SetValue(IconDataProperty, value);
    }

    private void UpdateToneClasses(StatusPillTone tone)
    {
        PseudoClasses.Set(":success", tone == StatusPillTone.Success);
        PseudoClasses.Set(":info", tone == StatusPillTone.Info);
        PseudoClasses.Set(":warning", tone == StatusPillTone.Warning);
        PseudoClasses.Set(":muted", tone == StatusPillTone.Muted);
    }
}
