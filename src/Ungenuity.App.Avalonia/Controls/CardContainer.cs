using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Metadata;

namespace Ungenuity.App.Avalonia.Controls;

/// <summary>
/// Primary surface container with 12px radius, 1px hairline border, 16px padding,
/// and an uppercase tracked micro-header.
/// </summary>
[PseudoClasses(":active")]
public sealed class CardContainer : ContentControl
{
    public static readonly StyledProperty<string?> HeaderProperty =
        AvaloniaProperty.Register<CardContainer, string?>(nameof(Header));

    public static readonly StyledProperty<object?> HeaderRightProperty =
        AvaloniaProperty.Register<CardContainer, object?>(nameof(HeaderRight));

    public static readonly StyledProperty<bool> IsActiveProperty =
        AvaloniaProperty.Register<CardContainer, bool>(nameof(IsActive));

    static CardContainer()
    {
        IsActiveProperty.Changed.AddClassHandler<CardContainer>((x, e) =>
            x.PseudoClasses.Set(":active", e.GetNewValue<bool>()));
    }

    public string? Header
    {
        get => GetValue(HeaderProperty);
        set => SetValue(HeaderProperty, value);
    }

    public object? HeaderRight
    {
        get => GetValue(HeaderRightProperty);
        set => SetValue(HeaderRightProperty, value);
    }

    public bool IsActive
    {
        get => GetValue(IsActiveProperty);
        set => SetValue(IsActiveProperty, value);
    }
}
