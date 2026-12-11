using HidSharp;
using HidSharp.Reports;

namespace CloudControl.Probe;

internal static class Program
{
    private const int HpHyperXVendorId = 0x03F0;
    private static readonly ushort[] HighlightedUsagePages = [0xFFC0, 0x01C0];

    private sealed record ProbeRow(
        bool IsHighlighted,
        string ProductId,
        string ProductName,
        string UsagePage,
        string Usage,
        string MaxIn,
        string MaxOut,
        string MaxFeat,
        string DevicePath);

    private static void Main()
    {
        Console.WriteLine($"CloudControl HID Probe — VID 0x{HpHyperXVendorId:X4} (HP / HyperX)");
        Console.WriteLine(new string('=', 72));

        var devices = DeviceList.Local
            .GetHidDevices(vendorID: HpHyperXVendorId)
            .OrderBy(d => d.ProductID)
            .ThenBy(d => d.DevicePath, StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (devices.Count == 0)
        {
            Console.WriteLine($"No USB HID devices found matching Vendor ID 0x{HpHyperXVendorId:X4}.");
            return;
        }

        var rows = new List<ProbeRow>();
        foreach (var device in devices)
        {
            rows.AddRange(InspectDevice(device));
        }

        PrintTable(rows);

        var highlightedCount = rows.Count(r => r.IsHighlighted);
        Console.WriteLine();
        Console.WriteLine(
            $"Summary: {devices.Count} HID interface(s) across {rows.Count} usage entry/entries; " +
            $"{highlightedCount} vendor interface(s) matching Usage Page 0xFFC0 or 0x01C0.");
    }

    private static IEnumerable<ProbeRow> InspectDevice(HidDevice device)
    {
        var productId = $"0x{device.ProductID:X4}";
        var productName = GetSafeProductName(device);
        var maxIn = GetSafeReportLength(() => device.GetMaxInputReportLength());
        var maxOut = GetSafeReportLength(() => device.GetMaxOutputReportLength());
        var maxFeat = GetSafeReportLength(() => device.GetMaxFeatureReportLength());
        var devicePath = device.DevicePath ?? "(unknown)";

        var usages = GetSafeUsages(device);
        if (usages.Count == 0)
        {
            yield return new ProbeRow(
                IsHighlighted: false,
                ProductId: productId,
                ProductName: productName,
                UsagePage: "N/A",
                Usage: "N/A",
                MaxIn: maxIn,
                MaxOut: maxOut,
                MaxFeat: maxFeat,
                DevicePath: devicePath);
            yield break;
        }

        foreach (var (usagePage, usage) in usages)
        {
            var isHighlighted = HighlightedUsagePages.Contains(usagePage);
            yield return new ProbeRow(
                IsHighlighted: isHighlighted,
                ProductId: productId,
                ProductName: productName,
                UsagePage: $"0x{usagePage:X4}",
                Usage: $"0x{usage:X4}",
                MaxIn: maxIn,
                MaxOut: maxOut,
                MaxFeat: maxFeat,
                DevicePath: devicePath);
        }
    }

    private static string GetSafeProductName(HidDevice device)
    {
        try
        {
            var productName = device.GetProductName();
            if (!string.IsNullOrWhiteSpace(productName))
            {
                return productName.Trim();
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            // Some Windows-locked HID collections deny product string queries.
        }

        try
        {
            var friendly = device.GetFriendlyName();
            if (!string.IsNullOrWhiteSpace(friendly))
            {
                return friendly.Trim();
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            // Some Windows-locked HID collections deny friendly name queries.
        }

        return "(unknown)";
    }

    private static string GetSafeReportLength(Func<int> getter)
    {
        try
        {
            return getter().ToString();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            return "N/A";
        }
    }

    private static List<(ushort UsagePage, ushort Usage)> GetSafeUsages(HidDevice device)
    {
        var results = new List<(ushort UsagePage, ushort Usage)>();
        var seen = new HashSet<(ushort UsagePage, ushort Usage)>();

        try
        {
            ReportDescriptor descriptor = device.GetReportDescriptor();
            if (descriptor is null)
            {
                return results;
            }

            foreach (var item in descriptor.DeviceItems)
            {
                foreach (uint raw in item.Usages.GetAllValues())
                {
                    var usagePage = (ushort)(raw >> 16);
                    var usage = (ushort)(raw & 0xFFFF);
                    if (seen.Add((usagePage, usage)))
                    {
                        results.Add((usagePage, usage));
                    }
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            // Report descriptor may be inaccessible on exclusive-access system collections.
        }

        return results;
    }

    private static void PrintTable(IReadOnlyList<ProbeRow> rows)
    {
        const int matchWidth = 8;
        const int pidWidth = 9;
        int nameWidth = Math.Clamp(rows.Max(r => r.ProductName.Length), 11, 32);
        const int usagePageWidth = 9;
        const int usageWidth = 7;
        const int lenWidth = 7;

        string FormatRow(
            string match,
            string pid,
            string name,
            string usagePage,
            string usage,
            string maxIn,
            string maxOut,
            string maxFeat,
            string path)
        {
            var truncatedName = name.Length > nameWidth
                ? string.Concat(name.AsSpan(0, nameWidth - 1), "…")
                : name;

            return string.Join(" | ",
                match.PadRight(matchWidth),
                pid.PadRight(pidWidth),
                truncatedName.PadRight(nameWidth),
                usagePage.PadRight(usagePageWidth),
                usage.PadRight(usageWidth),
                maxIn.PadLeft(lenWidth),
                maxOut.PadLeft(lenWidth),
                maxFeat.PadLeft(lenWidth),
                path);
        }

        var header = FormatRow(
            "Match",
            "ProductID",
            "ProductName",
            "UsagePage",
            "Usage",
            "MaxIn",
            "MaxOut",
            "MaxFeat",
            "DevicePath");

        Console.WriteLine(header);
        Console.WriteLine(new string('-', Math.Min(header.Length + 20, 140)));

        var useColor = !Console.IsOutputRedirected;

        foreach (var row in rows)
        {
            var marker = row.IsHighlighted ? "[VENDOR]" : string.Empty;
            var line = FormatRow(
                marker,
                row.ProductId,
                row.ProductName,
                row.UsagePage,
                row.Usage,
                row.MaxIn,
                row.MaxOut,
                row.MaxFeat,
                row.DevicePath);

            if (row.IsHighlighted && useColor)
            {
                var previousColor = Console.ForegroundColor;
                Console.ForegroundColor = ConsoleColor.Yellow;
                Console.WriteLine(line);
                Console.ForegroundColor = previousColor;
            }
            else
            {
                Console.WriteLine(line);
            }
        }
    }
}
