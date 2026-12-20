namespace Ungenuity.Core.Interfaces;

public interface IAutoPowerOffControl
{
    public static IReadOnlyList<int> DefaultSupportedMinutes { get; } = [0, 10, 20, 30];

    IReadOnlyList<int> SupportedAutoPowerOffMinutes => DefaultSupportedMinutes;

    Task<int> GetAutoPowerOffMinutesAsync(CancellationToken cancellationToken = default);
    Task SetAutoPowerOffMinutesAsync(int minutes, CancellationToken cancellationToken = default);
}
