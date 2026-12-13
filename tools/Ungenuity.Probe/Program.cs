using System.Globalization;
using Ungenuity.Audio.Windows.Endpoints;
using Ungenuity.Core.Interfaces;
using Ungenuity.Core.Models;
using Ungenuity.Hardware.Hid.Drivers;
using Ungenuity.Hardware.Hid.Protocols;
using Ungenuity.Hardware.Hid.Registry;
using Ungenuity.Hardware.Hid.Transport;
using HidSharp;
using HidSharp.Reports;

namespace Ungenuity.Probe;

internal static class Program
{
    private const int HpHyperXVendorId = 0x03F0;
    private static readonly ushort[] HighlightedUsagePages = [0xFFC0, 0x01C0, 0xFF13];
    private static readonly TimeSpan DumpQueryTimeout = TimeSpan.FromMilliseconds(900);

    private sealed record ProbeRow(
        bool IsHighlighted,
        string ProductId,
        string ProductName,
        string UsagePage,
        string Usage,
        string MaxIn,
        string MaxOut,
        string MaxFeat,
        string ReportIds,
        string DevicePath);

    private abstract record ProbeCommand
    {
        public sealed record SetSidetone(bool Enabled) : ProbeCommand;
        public sealed record SetSidetoneLevel(int Percent) : ProbeCommand;
        public sealed record GetSidetoneStatus : ProbeCommand;
        public sealed record DumpDiagnosticReport : ProbeCommand;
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

        if (commands.Any(c => c is ProbeCommand.DumpDiagnosticReport))
        {
            if (commands.Count > 1)
            {
                Console.Error.WriteLine("Error: --dump / --diagnose is strictly read-only and cannot be combined with write commands.");
                return 1;
            }

            return await RunDiagnosticDumpAsync().ConfigureAwait(false);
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

                case "--dump":
                case "--diagnose":
                    commands.Add(new ProbeCommand.DumpDiagnosticReport());
                    break;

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

    private static async Task<int> RunDiagnosticDumpAsync()
    {
        Console.WriteLine("--- BEGIN UNGENUITY DIAGNOSTIC DUMP ---");
        Console.WriteLine($"Timestamp (UTC): {DateTimeOffset.UtcNow:O}");
        Console.WriteLine($"OS: {Environment.OSVersion}");
        Console.WriteLine();

        // 1. HID Interface Enumeration (VID 0x03F0)
        Console.WriteLine("=== 1. HP / HyperX HID Interfaces (VID 0x03F0) ===");
        var devices = DeviceList.Local
            .GetHidDevices(vendorID: HpHyperXVendorId)
            .OrderBy(d => d.ProductID)
            .ThenBy(d => d.DevicePath, StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (devices.Count == 0)
        {
            Console.WriteLine("No USB HID devices found matching Vendor ID 0x03F0.");
        }
        else
        {
            var rows = new List<ProbeRow>();
            foreach (var device in devices)
            {
                rows.AddRange(InspectDevice(device));
            }

            foreach (var row in rows)
            {
                string tag = row.IsHighlighted ? "[VENDOR]" : "[OTHER ]";
                Console.WriteLine(
                    $"{tag} VID=0x{HpHyperXVendorId:X4} PID={row.ProductId} Name=\"{row.ProductName}\" " +
                    $"Usage={row.UsagePage}:{row.Usage} MaxIn={row.MaxIn} MaxOut={row.MaxOut} MaxFeat={row.MaxFeat} " +
                    $"RIDs=[{row.ReportIds}] Path={row.DevicePath}");
            }
        }

        Console.WriteLine();

        // 2. Windows Audio MMDevice Endpoints
        Console.WriteLine("=== 2. Windows Audio Endpoints (Matching HyperX or Cloud) ===");
        await DumpAudioEndpointsAsync().ConfigureAwait(false);
        Console.WriteLine();

        // 3. Safe Read-Only HID GET Telemetry Probes
        Console.WriteLine("=== 3. Read-Only HID GET Probes ===");
        await DumpReadOnlyHidTelemetryAsync(devices).ConfigureAwait(false);

        Console.WriteLine("--- END UNGENUITY DIAGNOSTIC DUMP ---");
        return 0;
    }

    private static async Task DumpAudioEndpointsAsync()
    {
        try
        {
            using var audioService = new WindowsAudioEndpointService();
            IReadOnlyList<AudioEndpointInfo> playback = await audioService.GetPlaybackEndpointsAsync().ConfigureAwait(false);
            IReadOnlyList<AudioEndpointInfo> capture = await audioService.GetCaptureEndpointsAsync().ConfigureAwait(false);

            PrintMatchingEndpoints("Playback (Render)", playback);
            PrintMatchingEndpoints("Capture", capture);

            HeadsetAudioTarget[] targets =
            [
                HeadsetAudioTarget.Cloud3Wired,
                HeadsetAudioTarget.Cloud3Wireless,
                HeadsetAudioTarget.Cloud3SWireless,
            ];

            Console.WriteLine("Endpoint Matcher Resolution:");
            foreach (HeadsetAudioTarget target in targets)
            {
                AudioEndpointInfo? pb = HeadsetEndpointMatcher.FindBestMatch(
                    playback,
                    target.EndpointNameToken,
                    HeadsetEndpointMatcher.PlaybackConnectorToken);
                AudioEndpointInfo? cap = HeadsetEndpointMatcher.FindBestMatch(
                    capture,
                    target.EndpointNameToken,
                    HeadsetEndpointMatcher.CaptureConnectorToken);

                Console.WriteLine(
                    $"  Target \"{target.EndpointNameToken}\":");
                Console.WriteLine(
                    $"    Playback: FriendlyName=\"{pb?.FriendlyName ?? "(none)"}\" InterfaceName=\"{pb?.DeviceInterfaceFriendlyName ?? "(none)"}\" EndpointGuid={pb?.EndpointGuid ?? "(none)"}");
                Console.WriteLine(
                    $"    Capture : FriendlyName=\"{cap?.FriendlyName ?? "(none)"}\" InterfaceName=\"{cap?.DeviceInterfaceFriendlyName ?? "(none)"}\" EndpointGuid={cap?.EndpointGuid ?? "(none)"}");
            }
        }
        catch (Exception ex)
        {
            Console.WriteLine($"Failed to enumerate Windows audio endpoints: {ex.Message}");
        }
    }

    private static void PrintMatchingEndpoints(string label, IReadOnlyList<AudioEndpointInfo> endpoints)
    {
        var matches = endpoints
            .Where(e =>
                e.FriendlyName.Contains("HyperX", StringComparison.OrdinalIgnoreCase) ||
                e.FriendlyName.Contains("Cloud", StringComparison.OrdinalIgnoreCase) ||
                (e.DeviceInterfaceFriendlyName?.Contains("HyperX", StringComparison.OrdinalIgnoreCase) ?? false) ||
                (e.DeviceInterfaceFriendlyName?.Contains("Cloud", StringComparison.OrdinalIgnoreCase) ?? false))
            .ToList();

        Console.WriteLine($"{label} ({matches.Count} matching):");
        if (matches.Count == 0)
        {
            Console.WriteLine("  (none)");
            return;
        }

        foreach (var ep in matches)
        {
            string defTag = ep.IsDefault ? " [DEFAULT]" : string.Empty;
            Console.WriteLine(
                $"  \"{ep.FriendlyName}\"{defTag} InterfaceName=\"{ep.DeviceInterfaceFriendlyName ?? "(none)"}\" " +
                $"EndpointGuid={ep.EndpointGuid ?? "(none)"} Id={ep.Id}");
        }
    }

    private static async Task DumpReadOnlyHidTelemetryAsync(IReadOnlyList<HidDevice> devices)
    {
        var presentPids = devices
            .Select(d => (ushort)d.ProductID)
            .Distinct()
            .ToList();

        bool probedAny = false;

        if (presentPids.Contains(Cloud3WiredPacketBuilder.ProductId))
        {
            probedAny = true;
            await DumpCloud3WiredAsync().ConfigureAwait(false);
        }

        foreach (ushort pid in Cloud3WirelessPacketBuilder.ProductIds)
        {
            if (presentPids.Contains(pid))
            {
                probedAny = true;
                await DumpCloud3WirelessAsync(pid).ConfigureAwait(false);
            }
        }

        foreach (ushort pid in Cloud3SWirelessPacketBuilder.ProductIds)
        {
            if (presentPids.Contains(pid))
            {
                probedAny = true;
                await DumpCloud3SWirelessAsync(pid).ConfigureAwait(false);
            }
        }

        if (!probedAny)
        {
            Console.WriteLine("No supported Cloud III Wired/Wireless/S Wireless HID PIDs detected.");
        }
    }

    private static async Task DumpCloud3WiredAsync()
    {
        Console.WriteLine($"-- Cloud III Wired (0x{Cloud3WiredPacketBuilder.VendorId:X4}:0x{Cloud3WiredPacketBuilder.ProductId:X4}) --");
        var transport = new HidSharpFeatureTransport();
        if (!transport.TryOpenFeatureStream(
                Cloud3WiredPacketBuilder.VendorId,
                Cloud3WiredPacketBuilder.ProductId,
                Cloud3WiredPacketBuilder.TargetUsagePage,
                Cloud3WiredPacketBuilder.TargetUsage,
                Cloud3WiredPacketBuilder.ReportLength,
                out IHidFeatureStream? stream))
        {
            Console.WriteLine("  Unable to open Feature control stream.");
            return;
        }

        using (stream)
        {
            await ProbeWiredFeatureGetAsync(stream, "GET Sidetone Toggle (0x06)", Cloud3WiredPacketBuilder.BuildGetSidetoneToggle(),
                r => Cloud3WiredPacketBuilder.ParseSidetoneToggleResponse(r) ? "ON" : "OFF").ConfigureAwait(false);
            await ProbeWiredFeatureGetAsync(stream, "GET Sidetone Level (0x05)", Cloud3WiredPacketBuilder.BuildGetSidetoneLevel(),
                r =>
                {
                    byte raw = Cloud3WiredPacketBuilder.ParseSidetoneLevelRawResponse(r);
                    return $"raw=0x{raw:X2} ({Cloud3WiredPacketBuilder.RawGainToPercent(raw)}%)";
                }).ConfigureAwait(false);
        }
    }

    private static async Task ProbeWiredFeatureGetAsync(
        IHidFeatureStream stream,
        string label,
        byte[] tx,
        Func<byte[], string> decoder)
    {
        Console.WriteLine($"  [{label}]");
        Console.WriteLine($"    TX -> {FormatHexTrimmed(tx, 8)}");
        try
        {
            stream.SetFeature(tx);
            await Task.Delay(Cloud3WiredPacketBuilder.QueryResponseDelayMs).ConfigureAwait(false);
            byte[] rx = Cloud3WiredPacketBuilder.CreateFeatureResponseBuffer();
            stream.GetFeature(rx);
            Console.WriteLine($"    RX <- {FormatHexTrimmed(rx, 8)} => {decoder(rx)}");
        }
        catch (Exception ex)
        {
            Console.WriteLine($"    ERR: {ex.Message}");
        }
    }

    private static async Task DumpCloud3WirelessAsync(ushort pid)
    {
        Console.WriteLine($"-- Cloud III Wireless (0x{Cloud3WirelessPacketBuilder.VendorId:X4}:0x{pid:X4}) --");
        var transport = new HidSharpInterruptTransport();
        if (!transport.TryOpenInterruptStream(
                Cloud3WirelessPacketBuilder.VendorId,
                pid,
                Cloud3WirelessPacketBuilder.TargetUsagePage,
                Cloud3WirelessPacketBuilder.TargetUsage,
                Cloud3WirelessPacketBuilder.MinFrameLength,
                Cloud3WirelessPacketBuilder.MinFrameLength,
                Cloud3WirelessPacketBuilder.ReportId,
                out IHidInterruptStream? stream))
        {
            Console.WriteLine("  Unable to open Interrupt control stream.");
            return;
        }

        await using var session = new HidInterruptSession(stream, deviceLabel: $"Probe Cloud3W 0x{pid:X4}");
        Console.WriteLine($"  Stream opened: MaxIn={session.MaxInputReportLength}, MaxOut={session.MaxOutputReportLength}");

        int len = session.MaxOutputReportLength;
        (string Label, byte Cmd, byte[] Tx, Func<byte[], string> Decode)[] probes =
        [
            ("GET Wireless Status (0x82)", Cloud3WirelessPacketBuilder.CommandGetWirelessStatus, Cloud3WirelessPacketBuilder.BuildGetWirelessStatus(len),
                r => Cloud3WirelessPacketBuilder.TryParseWirelessStatus(r, out bool c) ? (c ? "Connected" : "Standby/Off") : "Invalid"),
            ("GET Battery (0x89)", Cloud3WirelessPacketBuilder.CommandGetBattery, Cloud3WirelessPacketBuilder.BuildGetBattery(len),
                r => Cloud3WirelessPacketBuilder.TryParseBatteryPercent(r, out int pct) ? $"{pct}%" : $"Standby/Invalid (s1=0x{r[2]:X2}, s2=0x{r[3]:X2}, val=0x{r[4]:X2})"),
            ("GET Charging (0x8A)", Cloud3WirelessPacketBuilder.CommandGetCharging, Cloud3WirelessPacketBuilder.BuildGetCharging(len),
                r => Cloud3WirelessPacketBuilder.TryParseChargingStatus(r, out bool chg, out byte raw) ? $"raw=0x{raw:X2} (IsCharging={chg})" : $"raw=0x{r[2]:X2}"),
            ("GET Sidetone Toggle (0x84)", Cloud3WirelessPacketBuilder.CommandGetSidetoneToggle, Cloud3WirelessPacketBuilder.BuildGetSidetoneEnabled(len),
                r => Cloud3WirelessPacketBuilder.TryParseSidetoneEnabled(r, out bool on) ? (on ? "ON" : "OFF") : "Invalid"),
            ("GET Sidetone Volume (0x88, unconfirmed)", Cloud3WirelessPacketBuilder.CommandGetSidetoneVolume, Cloud3WirelessPacketBuilder.BuildGetSidetoneVolume(len),
                r => $"raw=0x{r[2]:X2} ({r[2]})"),
            ("GET Auto Power-Off (0x85)", Cloud3WirelessPacketBuilder.CommandGetAutoPowerOff, Cloud3WirelessPacketBuilder.BuildGetAutoPowerOff(len),
                r => Cloud3WirelessPacketBuilder.TryParseAutoPowerOffMinutes(r, out int m) ? (m == 0 ? "Never (0 min)" : $"{m} min") : "Invalid"),
            ("GET Mic Mute (0x86)", Cloud3WirelessPacketBuilder.CommandGetMicMute, Cloud3WirelessPacketBuilder.BuildGetMicMute(len),
                r => Cloud3WirelessPacketBuilder.TryParseMicMute(r, out bool m) ? (m ? "Muted" : "Unmuted") : "Invalid"),
            ("GET Product Color (0x8F)", Cloud3WirelessPacketBuilder.CommandGetProductColor, Cloud3WirelessPacketBuilder.BuildGetProductColor(len),
                r => Cloud3WirelessPacketBuilder.TryParseProductColor(r, out byte c) ? $"code=0x{c:X2}" : "Invalid"),
        ];

        foreach (var (label, cmd, tx, decode) in probes)
        {
            Console.WriteLine($"  [{label}]");
            Console.WriteLine($"    TX -> {FormatHexTrimmed(tx, 8)}");
            try
            {
                byte[] rx = await session.QueryAsync(
                    tx,
                    p => Cloud3WirelessPacketBuilder.IsReportMatch(p.Span, cmd),
                    DumpQueryTimeout,
                    operationName: label).ConfigureAwait(false);
                Console.WriteLine($"    RX <- {FormatHexTrimmed(rx, 8)} => {decode(rx)}");
            }
            catch (TimeoutException)
            {
                Console.WriteLine("    RX <- (timeout)");
            }
            catch (Exception ex)
            {
                Console.WriteLine($"    ERR: {ex.Message}");
            }
        }
    }

    private static async Task DumpCloud3SWirelessAsync(ushort pid)
    {
        Console.WriteLine($"-- Cloud III S Wireless (0x{Cloud3SWirelessPacketBuilder.VendorId:X4}:0x{pid:X4}) --");
        var transport = new HidSharpInterruptTransport();
        if (!transport.TryOpenInterruptStream(
                Cloud3SWirelessPacketBuilder.VendorId,
                pid,
                Cloud3SWirelessPacketBuilder.TargetUsagePage,
                Cloud3SWirelessPacketBuilder.TargetUsage,
                Cloud3SWirelessPacketBuilder.MinFrameLength,
                Cloud3SWirelessPacketBuilder.MinFrameLength,
                Cloud3SWirelessPacketBuilder.CommandReportId,
                out IHidInterruptStream? stream))
        {
            Console.WriteLine("  Unable to open Interrupt control stream.");
            return;
        }

        await using var session = new HidInterruptSession(stream, deviceLabel: $"Probe Cloud3S 0x{pid:X4}");
        Console.WriteLine($"  Stream opened: MaxIn={session.MaxInputReportLength}, MaxOut={session.MaxOutputReportLength}");

        int len = session.MaxOutputReportLength;
        (string Label, byte Op, byte[] Tx, Func<byte[], string> Decode)[] probes =
        [
            ("GET Link Status (0x02)", Cloud3SWirelessPacketBuilder.CommandGetLink, Cloud3SWirelessPacketBuilder.BuildGetLinkStatus(len),
                r => Cloud3SWirelessPacketBuilder.TryParseLinkStatus(r, out bool conn, out bool sentinel)
                    ? (conn ? "Connected (0x02)" : $"Not connected (0x{r[6]:X2})")
                    : (sentinel ? "No value / Standby (0xFF)" : "Invalid")),
            ("GET Battery (0x06)", Cloud3SWirelessPacketBuilder.CommandGetBattery, Cloud3SWirelessPacketBuilder.BuildGetBattery(len),
                r => Cloud3SWirelessPacketBuilder.TryParseBatteryPercent(r, out int pct) ? $"{pct}%" : $"No value / Standby (0x{r[6]:X2})"),
            ("GET Charging (0x48)", Cloud3SWirelessPacketBuilder.CommandGetCharging, Cloud3SWirelessPacketBuilder.BuildGetCharging(len),
                r => Cloud3SWirelessPacketBuilder.TryParseChargingStatus(r, out bool chg, out byte raw) ? $"raw=0x{raw:X2} (IsCharging={chg})" : $"No value (0x{r[6]:X2})"),
            ("GET Sidetone Toggle (0x16)", Cloud3SWirelessPacketBuilder.CommandGetSidetone, Cloud3SWirelessPacketBuilder.BuildGetSidetoneEnabled(len),
                r => Cloud3SWirelessPacketBuilder.TryParseSidetoneEnabled(r, out bool on) ? (on ? "ON" : "OFF") : $"No value (0x{r[6]:X2})"),
            ("GET Sidetone Level (0x45, firmware-dependent)", Cloud3SWirelessPacketBuilder.CommandGetSidetoneLevel, Cloud3SWirelessPacketBuilder.BuildGetSidetoneLevel(len),
                r => Cloud3SWirelessPacketBuilder.TryParseSidetoneLevelSignedByte(r, out sbyte lvl) ? $"signed={lvl} (0x{(byte)lvl:X2})" : $"No value (0x{r[6]:X2})"),
            ("GET Auto Power-Off (0x4B)", Cloud3SWirelessPacketBuilder.CommandGetAutoPowerOff, Cloud3SWirelessPacketBuilder.BuildGetAutoPowerOff(len),
                r => Cloud3SWirelessPacketBuilder.TryParseAutoPowerOffMinutes(r, out int m) ? (m == 0 ? "Never (0 min)" : $"{m} min ({(r[6] << 8) | r[7]} s)") : "No value (0xFFFF)"),
            ("GET Voice Prompts (0x14)", Cloud3SWirelessPacketBuilder.CommandGetVoicePrompts, Cloud3SWirelessPacketBuilder.BuildGetVoicePrompts(len),
                r => Cloud3SWirelessPacketBuilder.TryParseVoicePromptsEnabled(r, out bool on) ? (on ? "ON" : "OFF") : $"No value (0x{r[6]:X2})"),
            ("GET Mic Mute (0x04)", Cloud3SWirelessPacketBuilder.CommandGetMicMute, Cloud3SWirelessPacketBuilder.BuildGetMicMute(len),
                r => Cloud3SWirelessPacketBuilder.TryParseMicMute(r, out bool m) ? (m ? "Muted" : "Unmuted") : $"No value (0x{r[6]:X2})"),
            ("GET Onboard EQ Slot (0x1C, experimental)", Cloud3SWirelessPacketBuilder.CommandGetEqSlot, Cloud3SWirelessPacketBuilder.BuildGetEqSlot(len),
                r => Cloud3SWirelessPacketBuilder.TryParseEqSlot(r, out byte slot) ? $"slot={slot}" : $"No value (0x{r[6]:X2})"),
            ("GET Color / SKU (0x4D)", Cloud3SWirelessPacketBuilder.CommandGetColor, Cloud3SWirelessPacketBuilder.BuildGetColor(len),
                r => Cloud3SWirelessPacketBuilder.TryParseColor(r, out byte c) ? $"sku=0x{c:X2} ({c})" : $"No value (0x{r[6]:X2})"),
        ];

        foreach (var (label, op, tx, decode) in probes)
        {
            Console.WriteLine($"  [{label}]");
            Console.WriteLine($"    TX -> {FormatHexTrimmed(tx, 10)}");
            try
            {
                byte[] rx = await session.QueryAsync(
                    tx,
                    p => Cloud3SWirelessPacketBuilder.IsCommandReply(p.Span, op),
                    DumpQueryTimeout,
                    operationName: label).ConfigureAwait(false);
                Console.WriteLine($"    RX <- {FormatHexTrimmed(rx, 10)} => {decode(rx)}");
            }
            catch (TimeoutException)
            {
                Console.WriteLine("    RX <- (timeout)");
            }
            catch (Exception ex)
            {
                Console.WriteLine($"    ERR: {ex.Message}");
            }

            await Task.Delay(Cloud3SWirelessPacketBuilder.DefaultInterWriteDelayMs).ConfigureAwait(false);
        }
    }

    private static string FormatHexTrimmed(byte[] data, int minKeep)
    {
        int end = data.Length;
        while (end > minKeep && data[end - 1] == 0)
        {
            end--;
        }

        return string.Join(' ', data.Take(end).Select(b => b.ToString("X2", CultureInfo.InvariantCulture)));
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

                Console.WriteLine($"Connected: {driver.DisplayName} (State: {driver.ConnectionState}, Capabilities: {driver.Capabilities})");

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
                                Console.WriteLine($"Sidetone status: {(enabled ? "ON" : "OFF")}");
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
        writer.WriteLine("  Ungenuity.Probe --dump                   Print read-only HID, MMDevice, and GET hex diagnostic dump");
        writer.WriteLine("  Ungenuity.Probe --diagnose               Alias for --dump");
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
            $"{highlightedCount} vendor interface(s) matching Usage Page 0xFFC0, 0x01C0, or 0xFF13.");
    }

    private static IEnumerable<ProbeRow> InspectDevice(HidDevice device)
    {
        var productId = $"0x{device.ProductID:X4}";
        var productName = GetSafeProductName(device);
        var maxIn = GetSafeReportLength(() => device.GetMaxInputReportLength());
        var maxOut = GetSafeReportLength(() => device.GetMaxOutputReportLength());
        var maxFeat = GetSafeReportLength(() => device.GetMaxFeatureReportLength());
        var reportIds = GetSafeReportIds(device);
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
                ReportIds: reportIds,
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
                ReportIds: reportIds,
                DevicePath: devicePath);
        }
    }

    private static string GetSafeReportIds(HidDevice device)
    {
        try
        {
            ReportDescriptor? descriptor = device.GetReportDescriptor();
            if (descriptor is null)
            {
                return "N/A";
            }

            string inputIds = FormatReportIdList(descriptor.InputReports.Select(r => r.ReportID));
            string outputIds = FormatReportIdList(descriptor.OutputReports.Select(r => r.ReportID));
            string featureIds = FormatReportIdList(descriptor.FeatureReports.Select(r => r.ReportID));
            return $"In:{inputIds} Out:{outputIds} Feat:{featureIds}";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            return "N/A";
        }
    }

    private static string FormatReportIdList(IEnumerable<byte> ids)
    {
        byte[] distinct = ids.Distinct().OrderBy(b => b).ToArray();
        return distinct.Length == 0
            ? "-"
            : string.Join(',', distinct.Select(id => $"0x{id:X2}"));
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
