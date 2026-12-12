using System.Globalization;
using Ungenuity.Core.Interfaces;
using Ungenuity.Hardware.Hid.Drivers;
using Ungenuity.Hardware.Hid.Protocols;
using Ungenuity.Hardware.Hid.Registry;
using HidSharp;
using HidSharp.Reports;

namespace Ungenuity.Probe;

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

    private abstract record ProbeCommand
    {
        public sealed record SetSidetone(bool Enabled) : ProbeCommand;
        public sealed record SetSidetoneLevel(int Percent) : ProbeCommand;
        public sealed record GetSidetoneStatus : ProbeCommand;
    }

    private static async Task<int> Main(string[] args)
    {
        if (args.Length == 0)
        {
            RunEnumeration();
            return 0;
        }

        if (!TryParseCommands(args, out var commands, out bool showHelp, out string? parseError))
        {
            Console.Error.WriteLine($"Error: {parseError}");
            Console.Error.WriteLine();
            PrintUsage(Console.Error);
            return 1;
        }

        if (showHelp)
        {
            PrintUsage(Console.Out);
            return 0;
        }

        return await ExecuteCommandsAsync(commands).ConfigureAwait(false);
    }

    private static bool TryParseCommands(
        string[] args,
        out List<ProbeCommand> commands,
        out bool showHelp,
        out string? error)
    {
        commands = new List<ProbeCommand>();
        showHelp = false;
        error = null;

        for (int i = 0; i < args.Length; i++)
        {
            string arg = args[i];
            switch (arg)
            {
                case "--help":
                case "-h":
                    showHelp = true;
                    return true;

                case "--sidetone":
                    if (i + 1 >= args.Length)
                    {
                        error = "Missing value for --sidetone. Expected 'on' or 'off'.";
                        return false;
                    }

                    string toggleArg = args[++i];
                    if (toggleArg.Equals("on", StringComparison.OrdinalIgnoreCase))
                    {
                        commands.Add(new ProbeCommand.SetSidetone(true));
                    }
                    else if (toggleArg.Equals("off", StringComparison.OrdinalIgnoreCase))
                    {
                        commands.Add(new ProbeCommand.SetSidetone(false));
                    }
                    else
                    {
                        error = $"Invalid value '{toggleArg}' for --sidetone. Expected 'on' or 'off'.";
                        return false;
                    }
                    break;

                case "--sidetone-level":
                    if (i + 1 >= args.Length)
                    {
                        error = "Missing value for --sidetone-level. Expected an integer between 0 and 100.";
                        return false;
                    }

                    string levelArg = args[++i];
                    if (!int.TryParse(levelArg, NumberStyles.Integer, CultureInfo.InvariantCulture, out int level) ||
                        level is < 0 or > 100)
                    {
                        error = $"Invalid sidetone level '{levelArg}'. Expected an integer between 0 and 100.";
                        return false;
                    }

                    commands.Add(new ProbeCommand.SetSidetoneLevel(level));
                    break;

                case "--sidetone-status":
                    commands.Add(new ProbeCommand.GetSidetoneStatus());
                    break;

                default:
                    error = $"Unknown argument '{arg}'.";
                    return false;
            }
        }

        if (commands.Count == 0)
        {
            error = "No valid command specified.";
            return false;
        }

        return true;
    }

    private static async Task<int> ExecuteCommandsAsync(IReadOnlyList<ProbeCommand> commands)
    {
        var registry = HeadsetDriverRegistry.CreateDefault();
        var discovered = registry.DiscoverConnectedHeadsets();
        var descriptor = discovered.FirstOrDefault();

        IHeadsetDriver driver = descriptor is not null
            ? descriptor.Factory()
            : registry.CreateDriver(Cloud3WiredPacketBuilder.VendorId, Cloud3WiredPacketBuilder.ProductId);

        try
        {
            await using (driver.ConfigureAwait(false))
            {
                await driver.ConnectAsync().ConfigureAwait(false);

                if (driver is not ISidetoneControl sidetone)
                {
                    Console.Error.WriteLine($"Error: Driver '{driver.DisplayName}' does not support sidetone control.");
                    return 1;
                }

                Console.WriteLine($"Connected: {driver.DisplayName} (Capabilities: {driver.Capabilities})");

                foreach (var command in commands)
                {
                    switch (command)
                    {
                        case ProbeCommand.SetSidetone setToggle:
                            await sidetone.SetSidetoneEnabledAsync(setToggle.Enabled).ConfigureAwait(false);
                            Console.WriteLine($"Sidetone enabled: {(setToggle.Enabled ? "ON" : "OFF")}");
                            break;

                        case ProbeCommand.SetSidetoneLevel setLevel:
                            await sidetone.SetSidetoneLevelAsync(setLevel.Percent).ConfigureAwait(false);
                            if (driver is Cloud3WiredDriver)
                            {
                                byte rawSent = Cloud3WiredPacketBuilder.PercentToRawGain(setLevel.Percent);
                                Console.WriteLine($"Sidetone level set: {setLevel.Percent}% (raw 0x{rawSent:X2})");
                            }
                            else
                            {
                                Console.WriteLine($"Sidetone level set: {setLevel.Percent}%");
                            }
                            break;

                        case ProbeCommand.GetSidetoneStatus:
                            bool enabled = await sidetone.GetSidetoneEnabledAsync().ConfigureAwait(false);
                            if (driver is Cloud3WiredDriver wiredDriver)
                            {
                                byte rawGain = await wiredDriver.GetSidetoneLevelRawAsync().ConfigureAwait(false);
                                int percent = Cloud3WiredPacketBuilder.RawGainToPercent(rawGain);
                                bool inRange = Cloud3WiredPacketBuilder.IsRawGainInRange(rawGain);
                                string rangeNote = inRange
                                    ? "within 0xC4..0xFA"
                                    : "OUTSIDE 0xC4..0xFA";

                                Console.WriteLine(
                                    $"Sidetone status: {(enabled ? "ON (0x01)" : "OFF (0x00)")}, " +
                                    $"Level: {percent}% (raw 0x{rawGain:X2}, {rangeNote})");
                            }
                            else
                            {
                                int percent = await sidetone.GetSidetoneLevelAsync().ConfigureAwait(false);
                                Console.WriteLine(
                                    $"Sidetone status: {(enabled ? "ON" : "OFF")}, Level: {percent}%");
                            }
                            break;
                    }
                }
            }

            return 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or NotSupportedException)
        {
            Console.Error.WriteLine($"Hardware command failed: {ex.Message}");
            return 1;
        }
    }

    private static void PrintUsage(TextWriter writer)
    {
        writer.WriteLine("Ungenuity HID Probe");
        writer.WriteLine("Usage:");
        writer.WriteLine("  Ungenuity.Probe                          Enumerate VID 0x03F0 HID interfaces");
        writer.WriteLine("  Ungenuity.Probe --sidetone on|off        Enable or disable sidetone");
        writer.WriteLine("  Ungenuity.Probe --sidetone-level <0-100> Set sidetone level percentage (0..100)");
        writer.WriteLine("  Ungenuity.Probe --sidetone-status        Read sidetone toggle state and raw/percent gain");
        writer.WriteLine("  Ungenuity.Probe --help                   Show this help message");
    }

    private static void RunEnumeration()
    {
        Console.WriteLine($"Ungenuity HID Probe — VID 0x{HpHyperXVendorId:X4} (HP / HyperX)");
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
            return getter().ToString(CultureInfo.InvariantCulture);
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
