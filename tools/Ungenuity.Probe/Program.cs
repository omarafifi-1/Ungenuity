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

    internal abstract record ProbeCommand
    {
        public sealed record SetSidetone(bool Enabled) : ProbeCommand;
        public sealed record SetSidetoneLevel(int Percent) : ProbeCommand;
        public sealed record GetSidetoneStatus : ProbeCommand;
        public sealed record DumpDiagnosticReport : ProbeCommand;
        public sealed record ProbeSidetoneInteractive : ProbeCommand;
        public sealed record TestSidetoneSingle(int Value, bool AllowNegative) : ProbeCommand;
    }

    private sealed record ProbeStepResult(
        int RequestedValue,
        byte SentByte,
        byte? FirstReadbackByte,
        byte? SettledReadbackByte,
        string Classification,
        string? UserNote);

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

        if (commands.FirstOrDefault(c => c is ProbeCommand.ProbeSidetoneInteractive or ProbeCommand.TestSidetoneSingle) is { } probeCommand)
        {
            return await RunSidetoneProbeAsync(probeCommand).ConfigureAwait(false);
        }

        return await ExecuteCommandsAsync(commands).ConfigureAwait(false);
    }

    internal static bool TryParseCommands(
        string[] args,
        out List<ProbeCommand> commands,
        out bool showHelp,
        out string? error)
    {
        commands = new List<ProbeCommand>();
        showHelp = false;
        error = null;

        bool hasAllowNegative = false;
        bool hasDump = false;
        bool hasProbeSidetone = false;
        int? testSidetoneValue = null;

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
                    hasDump = true;
                    commands.Add(new ProbeCommand.DumpDiagnosticReport());
                    break;

                case "--probe-sidetone":
                    if (hasProbeSidetone)
                    {
                        error = "--probe-sidetone can only be specified once.";
                        return false;
                    }

                    hasProbeSidetone = true;
                    commands.Add(new ProbeCommand.ProbeSidetoneInteractive());
                    break;

                case "--test-sidetone":
                    if (testSidetoneValue.HasValue)
                    {
                        error = "--test-sidetone can only be specified once.";
                        return false;
                    }

                    if (i + 1 >= args.Length)
                    {
                        error = "Missing value for --test-sidetone. Expected a signed integer.";
                        return false;
                    }

                    string testArg = args[++i];
                    if (!int.TryParse(testArg, NumberStyles.Integer, CultureInfo.InvariantCulture, out int testVal))
                    {
                        error = $"Invalid value '{testArg}' for --test-sidetone. Expected a signed integer.";
                        return false;
                    }

                    testSidetoneValue = testVal;
                    break;

                case "--allow-negative":
                    hasAllowNegative = true;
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

        if (testSidetoneValue.HasValue)
        {
            commands.Add(new ProbeCommand.TestSidetoneSingle(testSidetoneValue.Value, hasAllowNegative));
        }
        else if (hasAllowNegative)
        {
            error = "--allow-negative can only be used together with --test-sidetone <int>.";
            return false;
        }

        if (hasDump && (commands.Count > 1 || hasAllowNegative))
        {
            error = "--dump / --diagnose is strictly read-only and cannot be combined with other commands.";
            return false;
        }

        if ((hasProbeSidetone || testSidetoneValue.HasValue) && commands.Count > 1)
        {
            error = "--probe-sidetone and --test-sidetone cannot be combined with other commands.";
            return false;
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
            ("GET Sidetone Volume (0x88)", Cloud3WirelessPacketBuilder.CommandGetSidetoneVolume, Cloud3WirelessPacketBuilder.BuildGetSidetoneVolume(len),
                r => $"level={r[2]}/{Cloud3WirelessPacketBuilder.MaxSidetoneVolume} ({Cloud3WirelessPacketBuilder.SidetoneVolumeToPercent(r[2])}%, raw=0x{r[2]:X2})"),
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
            ("GET Sidetone Level (0x45)", Cloud3SWirelessPacketBuilder.CommandGetSidetoneLevel, Cloud3SWirelessPacketBuilder.BuildGetSidetoneLevel(len),
                r =>
                {
                    if (!Cloud3SWirelessPacketBuilder.TryParseSidetoneLevelSignedByte(r, out sbyte lvl, out bool ambiguous))
                    {
                        return "Invalid";
                    }

                    int pct = Cloud3SWirelessPacketBuilder.SidetoneLevelDbToPercent(lvl);
                    string note = ambiguous ? "; note: 0xFF is also standby/no-value sentinel" : string.Empty;
                    return $"signed={lvl} dB (0x{(byte)lvl:X2}, unsigned={(byte)lvl}, {pct}%{note})";
                }),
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
                            else if (driver is Cloud3SWirelessDriver)
                            {
                                sbyte db = Cloud3SWirelessPacketBuilder.PercentToSidetoneLevelDb(setLevel.Percent);
                                Console.WriteLine($"Sidetone level set: {setLevel.Percent}% ({db:+#;-#;0} dB, raw 0x{(byte)db:X2})");
                            }
                            else if (driver is Cloud3WirelessDriver)
                            {
                                byte step = Cloud3WirelessPacketBuilder.PercentToSidetoneVolume(setLevel.Percent);
                                Console.WriteLine($"Sidetone level set: {setLevel.Percent}% (Level {step}/{Cloud3WirelessPacketBuilder.MaxSidetoneVolume}, raw 0x{step:X2})");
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
                            else if (driver is Cloud3SWirelessDriver)
                            {
                                int percent = await sidetone.GetSidetoneLevelAsync().ConfigureAwait(false);
                                sbyte db = Cloud3SWirelessPacketBuilder.PercentToSidetoneLevelDb(percent);
                                Console.WriteLine(
                                    $"Sidetone status: {(enabled ? "ON (0x01)" : "OFF (0x00)")}, " +
                                    $"Level: {percent}% ({db:+#;-#;0} dB, raw 0x{(byte)db:X2})");
                            }
                            else if (driver is Cloud3WirelessDriver)
                            {
                                int percent = await sidetone.GetSidetoneLevelAsync().ConfigureAwait(false);
                                byte step = Cloud3WirelessPacketBuilder.PercentToSidetoneVolume(percent);
                                Console.WriteLine(
                                    $"Sidetone status: {(enabled ? "ON (0x01)" : "OFF (0x00)")}, " +
                                    $"Level: {percent}% (Level {step}/{Cloud3WirelessPacketBuilder.MaxSidetoneVolume}, raw 0x{step:X2})");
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

    private static async Task<int> RunSidetoneProbeAsync(ProbeCommand command)
    {
        Console.WriteLine("IMPORTANT: Close HyperX NGENUITY completely before running sidetone probes.");
        Console.WriteLine("           Running both tools at the same time causes HID traffic collisions.");
        Console.WriteLine();

        var devices = DeviceList.Local
            .GetHidDevices(vendorID: HpHyperXVendorId)
            .ToList();

        ushort[] detectionOrder =
        [
            .. Cloud3SWirelessPacketBuilder.ProductIds,
            .. Cloud3WirelessPacketBuilder.ProductIds,
        ];

        ushort? detectedPid = null;
        SidetoneProbeModel model = default;
        foreach (ushort pid in detectionOrder)
        {
            if (devices.Any(d => d.ProductID == pid) && SidetoneProbeSafety.TryDetectModel(pid, out model))
            {
                detectedPid = pid;
                break;
            }
        }

        if (!detectedPid.HasValue)
        {
            Console.Error.WriteLine(
                "Error: No Cloud III S Wireless (0x06BE/0x02CC) or Cloud III Wireless (0x05B7/0x0C9D) receiver found.");
            return 1;
        }

        if (command is ProbeCommand.TestSidetoneSingle singleTest)
        {
            if (!SidetoneProbeSafety.TryValidateTestValue(
                    model,
                    singleTest.Value,
                    singleTest.AllowNegative,
                    out string? validationError))
            {
                Console.Error.WriteLine($"Error: {validationError}");
                return 1;
            }

            if (model == SidetoneProbeModel.Cloud3Wireless && singleTest.Value < 0)
            {
                Console.WriteLine(
                    "WARNING: --allow-negative is active for Cloud III Wireless (0x88/0x05). " +
                    "If the headset expects unsigned volume, negative bytes (e.g. 0xFF) could produce very loud sidetone.");
                Console.WriteLine();
            }
        }

        string modelName = model == SidetoneProbeModel.Cloud3SWireless
            ? "HyperX Cloud III S Wireless"
            : "HyperX Cloud III Wireless";

        Console.WriteLine($"Detected: {modelName} (VID=0x{HpHyperXVendorId:X4}, PID=0x{detectedPid.Value:X4})");

        var transport = new HidSharpInterruptTransport();
        IHidInterruptStream? stream;
        if (model == SidetoneProbeModel.Cloud3SWireless)
        {
            if (!transport.TryOpenInterruptStream(
                    Cloud3SWirelessPacketBuilder.VendorId,
                    detectedPid.Value,
                    Cloud3SWirelessPacketBuilder.TargetUsagePage,
                    Cloud3SWirelessPacketBuilder.TargetUsage,
                    Cloud3SWirelessPacketBuilder.MinFrameLength,
                    Cloud3SWirelessPacketBuilder.MinFrameLength,
                    Cloud3SWirelessPacketBuilder.CommandReportId,
                    out stream))
            {
                Console.Error.WriteLine("Error: Unable to open Cloud III S Wireless HID Interrupt control stream.");
                return 1;
            }
        }
        else
        {
            if (!transport.TryOpenInterruptStream(
                    Cloud3WirelessPacketBuilder.VendorId,
                    detectedPid.Value,
                    Cloud3WirelessPacketBuilder.TargetUsagePage,
                    Cloud3WirelessPacketBuilder.TargetUsage,
                    Cloud3WirelessPacketBuilder.MinFrameLength,
                    Cloud3WirelessPacketBuilder.MinFrameLength,
                    Cloud3WirelessPacketBuilder.ReportId,
                    out stream))
            {
                Console.Error.WriteLine("Error: Unable to open Cloud III Wireless HID Interrupt control stream.");
                return 1;
            }
        }

        await using var session = new HidInterruptSession(stream, deviceLabel: $"SidetoneProbe 0x{detectedPid.Value:X4}");
        int frameLen = session.MaxOutputReportLength;
        int trimKeep = model == SidetoneProbeModel.Cloud3SWireless ? 10 : 8;
        Console.WriteLine($"Stream opened: MaxIn={session.MaxInputReportLength}, MaxOut={frameLen}");
        Console.WriteLine();

        // 1. Verify wireless link status
        byte[] linkTx = model == SidetoneProbeModel.Cloud3SWireless
            ? Cloud3SWirelessPacketBuilder.BuildGetLinkStatus(frameLen)
            : Cloud3WirelessPacketBuilder.BuildGetWirelessStatus(frameLen);
        Console.WriteLine($"[Link Check] TX -> {FormatHexTrimmed(linkTx, trimKeep)}");
        bool isLinked;
        try
        {
            byte[] linkRx = await session.QueryAsync(
                linkTx,
                p => model == SidetoneProbeModel.Cloud3SWireless
                    ? Cloud3SWirelessPacketBuilder.IsCommandReply(p.Span, Cloud3SWirelessPacketBuilder.CommandGetLink)
                    : Cloud3WirelessPacketBuilder.IsReportMatch(p.Span, Cloud3WirelessPacketBuilder.CommandGetWirelessStatus),
                DumpQueryTimeout,
                operationName: "SidetoneProbe.GetLink").ConfigureAwait(false);
            Console.WriteLine($"[Link Check] RX <- {FormatHexTrimmed(linkRx, trimKeep)}");

            isLinked = model == SidetoneProbeModel.Cloud3SWireless
                ? Cloud3SWirelessPacketBuilder.TryParseLinkStatus(linkRx, out bool c3sLinked, out _) && c3sLinked
                : Cloud3WirelessPacketBuilder.TryParseWirelessStatus(linkRx, out bool c3wLinked) && c3wLinked;
        }
        catch (TimeoutException)
        {
            Console.WriteLine("[Link Check] RX <- (timeout)");
            isLinked = false;
        }

        if (!isLinked)
        {
            Console.Error.WriteLine(
                "Headset appears powered off, asleep, or in standby. Power on the headset and re-run (zero writes were sent).");
            return 1;
        }

        // 2. Check Sidetone ON/OFF toggle state
        bool? sidetoneEnabled = null;
        byte[] toggleTx = model == SidetoneProbeModel.Cloud3SWireless
            ? Cloud3SWirelessPacketBuilder.BuildGetSidetoneEnabled(frameLen)
            : Cloud3WirelessPacketBuilder.BuildGetSidetoneEnabled(frameLen);
        Console.WriteLine($"[Sidetone Toggle] TX -> {FormatHexTrimmed(toggleTx, trimKeep)}");
        try
        {
            byte[] toggleRx = await session.QueryAsync(
                toggleTx,
                p => model == SidetoneProbeModel.Cloud3SWireless
                    ? Cloud3SWirelessPacketBuilder.IsCommandReply(p.Span, Cloud3SWirelessPacketBuilder.CommandGetSidetone)
                    : Cloud3WirelessPacketBuilder.IsReportMatch(p.Span, Cloud3WirelessPacketBuilder.CommandGetSidetoneToggle),
                DumpQueryTimeout,
                operationName: "SidetoneProbe.GetToggle").ConfigureAwait(false);
            Console.WriteLine($"[Sidetone Toggle] RX <- {FormatHexTrimmed(toggleRx, trimKeep)}");

            if (model == SidetoneProbeModel.Cloud3SWireless &&
                Cloud3SWirelessPacketBuilder.TryParseSidetoneEnabled(toggleRx, out bool c3sOn))
            {
                sidetoneEnabled = c3sOn;
            }
            else if (model == SidetoneProbeModel.Cloud3Wireless &&
                     Cloud3WirelessPacketBuilder.TryParseSidetoneEnabled(toggleRx, out bool c3wOn))
            {
                sidetoneEnabled = c3wOn;
            }
        }
        catch (TimeoutException)
        {
            Console.WriteLine("[Sidetone Toggle] RX <- (timeout)");
        }

        string toggleLabel = sidetoneEnabled switch
        {
            true => "ON",
            false => "OFF",
            null => "UNKNOWN",
        };
        Console.WriteLine($"Current Sidetone Toggle: {toggleLabel}");
        if (sidetoneEnabled == false)
        {
            Console.WriteLine(
                "WARNING: Sidetone is currently OFF! You will not hear gain changes in the headset until sidetone is enabled " +
                "(e.g. via Ungenuity.Probe --sidetone on or the headset button). Also ensure NGENUITY is closed.");
        }

        // 2b. Check Mic Mute status (read-only context)
        bool? micMuted = null;
        byte[] muteTx = model == SidetoneProbeModel.Cloud3SWireless
            ? Cloud3SWirelessPacketBuilder.BuildGetMicMute(frameLen)
            : Cloud3WirelessPacketBuilder.BuildGetMicMute(frameLen);
        Console.WriteLine($"[Mic Mute] TX -> {FormatHexTrimmed(muteTx, trimKeep)}");
        try
        {
            byte[] muteRx = await session.QueryAsync(
                muteTx,
                p => model == SidetoneProbeModel.Cloud3SWireless
                    ? Cloud3SWirelessPacketBuilder.IsCommandReply(p.Span, Cloud3SWirelessPacketBuilder.CommandGetMicMute)
                    : Cloud3WirelessPacketBuilder.IsReportMatch(p.Span, Cloud3WirelessPacketBuilder.CommandGetMicMute),
                DumpQueryTimeout,
                operationName: "SidetoneProbe.GetMicMute").ConfigureAwait(false);
            Console.WriteLine($"[Mic Mute] RX <- {FormatHexTrimmed(muteRx, trimKeep)}");

            if (model == SidetoneProbeModel.Cloud3SWireless &&
                Cloud3SWirelessPacketBuilder.TryParseMicMute(muteRx, out bool c3sMuted))
            {
                micMuted = c3sMuted;
            }
            else if (model == SidetoneProbeModel.Cloud3Wireless &&
                     Cloud3WirelessPacketBuilder.TryParseMicMute(muteRx, out bool c3wMuted))
            {
                micMuted = c3wMuted;
            }
        }
        catch (TimeoutException)
        {
            Console.WriteLine("[Mic Mute] RX <- (timeout)");
        }

        string micMuteLabel = micMuted switch
        {
            true => "MUTED",
            false => "UNMUTED",
            null => "UNKNOWN",
        };
        Console.WriteLine($"Current Mic Mute: {micMuteLabel}");
        if (micMuted == true)
        {
            Console.WriteLine("WARNING: Microphone is currently MUTED — unmute your mic so you can hear sidetone when speaking.");
        }

        Console.WriteLine();

        // 3. Read baseline sidetone level using double-GET to flush any dongle cache lag
        byte[] BuildLevelGetFrame() => model == SidetoneProbeModel.Cloud3SWireless
            ? Cloud3SWirelessPacketBuilder.BuildGetSidetoneLevel(frameLen)
            : Cloud3WirelessPacketBuilder.BuildGetSidetoneVolume(frameLen);

        byte[] BuildLevelSetFrame(byte rawByte) => model == SidetoneProbeModel.Cloud3SWireless
            ? Cloud3SWirelessPacketBuilder.BuildSetSidetoneLevelRaw(rawByte, frameLen)
            : Cloud3WirelessPacketBuilder.BuildSetSidetoneVolumeRaw(rawByte, frameLen);

        bool IsLevelGetReply(ReadOnlySpan<byte> span) => model == SidetoneProbeModel.Cloud3SWireless
            ? Cloud3SWirelessPacketBuilder.IsCommandReply(span, Cloud3SWirelessPacketBuilder.CommandGetSidetoneLevel)
            : Cloud3WirelessPacketBuilder.IsReportMatch(span, Cloud3WirelessPacketBuilder.CommandGetSidetoneVolume);

        bool TryExtractLevelByte(byte[] reply, out byte rawLevel)
        {
            if (model == SidetoneProbeModel.Cloud3SWireless)
            {
                if (Cloud3SWirelessPacketBuilder.TryParseSidetoneLevelSignedByte(reply, out sbyte signedVal, out _))
                {
                    rawLevel = unchecked((byte)signedVal);
                    return true;
                }

                rawLevel = 0;
                return false;
            }

            return Cloud3WirelessPacketBuilder.TryParseSidetoneVolume(reply, out rawLevel);
        }

        async Task<byte?> QueryLevelOnceAsync(string tag, string opName, CancellationToken ct)
        {
            byte[] getTx = BuildLevelGetFrame();
            Console.WriteLine($"  {tag} TX -> {FormatHexTrimmed(getTx, trimKeep)}");
            try
            {
                byte[] getRx = await session.QueryAsync(
                    getTx,
                    p => IsLevelGetReply(p.Span),
                    DumpQueryTimeout,
                    ct,
                    opName).ConfigureAwait(false);
                Console.WriteLine($"  {tag} RX <- {FormatHexTrimmed(getRx, trimKeep)}");
                return TryExtractLevelByte(getRx, out byte parsed) ? parsed : null;
            }
            catch (TimeoutException)
            {
                Console.WriteLine($"  {tag} RX <- (timeout)");
                return null;
            }
        }

        Console.WriteLine("[Baseline Double-GET]");
        byte? baseRx1 = await QueryLevelOnceAsync("GET#1", "SidetoneProbe.BaselineGet1", CancellationToken.None).ConfigureAwait(false);
        await Task.Delay(SidetoneProbeSafety.FirstToSecondGetDelayMs, CancellationToken.None).ConfigureAwait(false);
        byte? baseRx2 = await QueryLevelOnceAsync("GET#2", "SidetoneProbe.BaselineGet2", CancellationToken.None).ConfigureAwait(false);

        byte? baselineCandidate = baseRx2 ?? baseRx1;
        if (!baselineCandidate.HasValue)
        {
            Console.Error.WriteLine("Error: Baseline sidetone GET timed out or could not be parsed. Aborting with zero writes.");
            return 1;
        }

        byte baselineRaw = baselineCandidate.Value;
        Console.WriteLine($"Baseline Sidetone Level: {SidetoneProbeSafety.FormatRawByte(baselineRaw)}");
        Console.WriteLine();

        using var probeCts = new CancellationTokenSource();
        void OnCancelKeyPress(object? sender, ConsoleCancelEventArgs e)
        {
            e.Cancel = true;
            probeCts.Cancel();
            Console.WriteLine();
            Console.WriteLine("Ctrl+C received — stopping probe and restoring baseline...");
        }

        Console.CancelKeyPress += OnCancelKeyPress;

        var stepResults = new List<ProbeStepResult>();
        bool wroteAny = false;
        byte? previousSettledReadback = baselineRaw;
        byte? restoredReadback = null;
        string restoreStatus = "NOT NEEDED (no writes sent)";

        async Task<ProbeStepResult> ExecuteProbeStepAsync(int targetValue, bool promptForAudible)
        {
            byte wireByte = SidetoneProbeSafety.ToWireByte(targetValue);
            byte[] setTx = BuildLevelSetFrame(wireByte);

            Console.WriteLine($"[Step {targetValue:+#;-#;0} -> 0x{wireByte:X2}]");
            Console.WriteLine($"  SET TX   -> {FormatHexTrimmed(setTx, trimKeep)}");
            wroteAny = true;
            await session.SendAsync(setTx, CancellationToken.None).ConfigureAwait(false);
            await Task.Delay(SidetoneProbeSafety.SetToFirstGetDelayMs, CancellationToken.None).ConfigureAwait(false);

            byte? rx1 = await QueryLevelOnceAsync("GET#1", $"SidetoneProbe.StepGet1.{targetValue}", CancellationToken.None).ConfigureAwait(false);
            await Task.Delay(SidetoneProbeSafety.FirstToSecondGetDelayMs, CancellationToken.None).ConfigureAwait(false);
            byte? rx2 = await QueryLevelOnceAsync("GET#2", $"SidetoneProbe.StepGet2.{targetValue}", CancellationToken.None).ConfigureAwait(false);

            byte? settled = rx2 ?? rx1;
            string classification = SidetoneProbeSafety.ClassifyReadback(wireByte, settled, previousSettledReadback);

            string rx1Display = rx1.HasValue ? SidetoneProbeSafety.FormatRawByte(rx1.Value) : "(timeout)";
            string rx2Display = rx2.HasValue ? SidetoneProbeSafety.FormatRawByte(rx2.Value) : "(timeout)";
            Console.WriteLine($"  Readback: RX1={rx1Display} | Settled RX2={rx2Display} [{classification}]");

            if (settled.HasValue)
            {
                previousSettledReadback = settled.Value;
            }

            string? note = null;
            if (promptForAudible && !probeCts.IsCancellationRequested)
            {
                Console.Write("  Speak into mic — compared to previous step? [l=louder / q=quieter / s=same / n=no sidetone, or Enter]: ");
                note = SidetoneProbeSafety.NormalizeAudibleNote(ReadLineCancelable(probeCts.Token));
            }

            var result = new ProbeStepResult(targetValue, wireByte, rx1, settled, classification, note);
            stepResults.Add(result);
            Console.WriteLine();
            return result;
        }

        try
        {
            if (command is ProbeCommand.ProbeSidetoneInteractive)
            {
                IReadOnlyList<int> steps = SidetoneProbeSafety.GetGuidedSteps(model);
                Console.WriteLine($"Starting guided sidetone probe ({steps.Count} step(s)). Press Ctrl+C anytime to abort and restore.");
                Console.WriteLine();

                foreach (int step in steps)
                {
                    if (probeCts.IsCancellationRequested)
                    {
                        break;
                    }

                    await ExecuteProbeStepAsync(step, promptForAudible: true).ConfigureAwait(false);
                }

                IReadOnlyList<int> edgeSteps = SidetoneProbeSafety.GetOptionalEdgeSteps(model);
                if (edgeSteps.Count > 0 && !probeCts.IsCancellationRequested)
                {
                    if (model == SidetoneProbeModel.Cloud3SWireless)
                    {
                        Console.Write($"Run optional out-of-range firmware clamp check ({string.Join(", ", edgeSteps)})? [y/N]: ");
                        string? answer = ReadLineCancelable(probeCts.Token);
                        if (IsYes(answer))
                        {
                            Console.WriteLine();
                            foreach (int edgeStep in edgeSteps)
                            {
                                if (probeCts.IsCancellationRequested)
                                {
                                    break;
                                }

                                await ExecuteProbeStepAsync(edgeStep, promptForAudible: true).ConfigureAwait(false);
                            }
                        }
                    }
                    else
                    {
                        Console.Write("Test signed negative byte (-1 / 0xFF) to check whether scale is signed or unsigned? (Hold headset slightly off ears just in case) [y/N]: ");
                        string? negAnswer = ReadLineCancelable(probeCts.Token);
                        if (IsYes(negAnswer) && !probeCts.IsCancellationRequested)
                        {
                            Console.WriteLine();
                            Console.WriteLine("Resetting cleanly to 0 (0x00) before probing -1 (0xFF)...");
                            await ExecuteProbeStepAsync(0, promptForAudible: false).ConfigureAwait(false);

                            if (!probeCts.IsCancellationRequested)
                            {
                                ProbeStepResult minusOneResult = await ExecuteProbeStepAsync(-1, promptForAudible: true).ConfigureAwait(false);
                                if (minusOneResult.SettledReadbackByte != 0xFF)
                                {
                                    Console.WriteLine("Firmware did not accept 0xFF (-1); stopping negative sweep — scale appears unsigned.");
                                    Console.WriteLine();
                                }
                                else if (!probeCts.IsCancellationRequested)
                                {
                                    int[] remainingNegative = edgeSteps.Where(v => v < -1).ToArray();
                                    Console.Write($"0xFF (-1) was accepted! Continue probing {string.Join(", ", remainingNegative)} to find the floor? [y/N]: ");
                                    string? moreNeg = ReadLineCancelable(probeCts.Token);
                                    if (IsYes(moreNeg))
                                    {
                                        Console.WriteLine();
                                        foreach (int negStep in remainingNegative)
                                        {
                                            if (probeCts.IsCancellationRequested)
                                            {
                                                break;
                                            }

                                            await ExecuteProbeStepAsync(negStep, promptForAudible: true).ConfigureAwait(false);
                                        }
                                    }
                                }
                            }
                        }
                    }
                }
            }
            else if (command is ProbeCommand.TestSidetoneSingle singleCmd)
            {
                await ExecuteProbeStepAsync(singleCmd.Value, promptForAudible: false).ConfigureAwait(false);
                if (!probeCts.IsCancellationRequested)
                {
                    Console.Write("Speak into the mic, then press Enter to restore baseline (or Ctrl+C)...");
                    _ = ReadLineCancelable(probeCts.Token);
                    Console.WriteLine();
                }
            }
        }
        finally
        {
            Console.CancelKeyPress -= OnCancelKeyPress;

            if (wroteAny)
            {
                restoreStatus = "RESTORE ATTEMPTED (not verified)";
                for (int attempt = 1; attempt <= SidetoneProbeSafety.RestoreMaxAttempts; attempt++)
                {
                    try
                    {
                        byte[] restoreTx = BuildLevelSetFrame(baselineRaw);
                        Console.WriteLine($"[Restore Baseline #{attempt}] SET TX -> {FormatHexTrimmed(restoreTx, trimKeep)}");
                        await session.SendAsync(restoreTx, CancellationToken.None).ConfigureAwait(false);
                        await Task.Delay(SidetoneProbeSafety.SetToFirstGetDelayMs, CancellationToken.None).ConfigureAwait(false);

                        Console.WriteLine($"[Restore Verify   #{attempt}]");
                        byte? verifyRx1 = await QueryLevelOnceAsync("GET#1", $"SidetoneProbe.RestoreVerify1.{attempt}", CancellationToken.None).ConfigureAwait(false);
                        await Task.Delay(SidetoneProbeSafety.FirstToSecondGetDelayMs, CancellationToken.None).ConfigureAwait(false);
                        byte? verifyRx2 = await QueryLevelOnceAsync("GET#2", $"SidetoneProbe.RestoreVerify2.{attempt}", CancellationToken.None).ConfigureAwait(false);

                        byte? verifiedByte = verifyRx2 ?? verifyRx1;
                        if (verifiedByte.HasValue)
                        {
                            restoredReadback = verifiedByte.Value;
                            if (verifiedByte.Value == baselineRaw)
                            {
                                restoreStatus = $"RESTORED ({SidetoneProbeSafety.FormatRawByte(verifiedByte.Value)})";
                                break;
                            }

                            restoreStatus = $"MISMATCH (expected 0x{baselineRaw:X2}, read {SidetoneProbeSafety.FormatRawByte(verifiedByte.Value)})";
                        }
                        else
                        {
                            restoreStatus = "VERIFY TIMEOUT";
                        }
                    }
                    catch (Exception ex)
                    {
                        restoreStatus = $"RESTORE ERROR: {ex.Message}";
                    }
                }
            }
        }

        Console.WriteLine();
        Console.WriteLine("--- BEGIN SIDETONE PROBE ---");
        Console.WriteLine($"Timestamp (UTC): {DateTimeOffset.UtcNow:O}");
        Console.WriteLine($"Model: {modelName} (VID=0x{HpHyperXVendorId:X4}, PID=0x{detectedPid.Value:X4})");
        Console.WriteLine(command is ProbeCommand.TestSidetoneSingle singleSummary
            ? $"Mode: --test-sidetone {singleSummary.Value} (allowNegative={singleSummary.AllowNegative})"
            : "Mode: --probe-sidetone (all-in-one guided)");
        Console.WriteLine($"HID Report Lengths: MaxIn={session.MaxInputReportLength}, MaxOut={frameLen}");
        Console.WriteLine($"Sidetone Toggle: {toggleLabel} | Mic Mute: {micMuteLabel}");
        Console.WriteLine($"Baseline: {SidetoneProbeSafety.FormatRawByte(baselineRaw)}");
        Console.WriteLine($"Steps ({stepResults.Count}):");
        foreach (ProbeStepResult step in stepResults)
        {
            string sentText = string.Create(
                CultureInfo.InvariantCulture,
                $"sent={step.RequestedValue:+#;-#;0} (0x{step.SentByte:X2})");
            string rx1Text = step.FirstReadbackByte.HasValue
                ? $"0x{step.FirstReadbackByte.Value:X2}"
                : "(timeout)";
            string rx2Text = step.SettledReadbackByte.HasValue
                ? SidetoneProbeSafety.FormatRawByte(step.SettledReadbackByte.Value)
                : "(timeout)";
            string noteText = step.UserNote is not null ? $" | audible=\"{step.UserNote}\"" : string.Empty;
            Console.WriteLine($"  - {sentText} => rx1={rx1Text}, settled={rx2Text} [{step.Classification}]{noteText}");
        }

        Console.WriteLine($"Restore: {restoreStatus}" +
            (restoredReadback.HasValue && restoredReadback.Value != baselineRaw
                ? $" (baseline=0x{baselineRaw:X2})"
                : string.Empty));
        Console.WriteLine("--- END SIDETONE PROBE ---");

        return 0;
    }

    private static bool IsYes(string? answer) =>
        answer is not null &&
        (answer.Trim().Equals("y", StringComparison.OrdinalIgnoreCase) ||
         answer.Trim().Equals("yes", StringComparison.OrdinalIgnoreCase));

    private static string? ReadLineCancelable(CancellationToken cancellationToken)
    {
        if (cancellationToken.IsCancellationRequested)
        {
            return null;
        }

        if (Console.IsInputRedirected)
        {
            return Console.ReadLine();
        }

        var readTask = Task.Run(Console.ReadLine);
        try
        {
            return readTask.WaitAsync(cancellationToken).GetAwaiter().GetResult();
        }
        catch (OperationCanceledException)
        {
            return null;
        }
    }

    private static void PrintUsage(TextWriter writer)
    {
        writer.WriteLine("Ungenuity HID Probe");
        writer.WriteLine("Usage:");
        writer.WriteLine("  Ungenuity.Probe                              Enumerate VID 0x03F0 HID interfaces");
        writer.WriteLine("  Ungenuity.Probe --dump                       Print read-only HID, MMDevice, and GET hex diagnostic dump");
        writer.WriteLine("  Ungenuity.Probe --diagnose                   Alias for --dump");
        writer.WriteLine("  Ungenuity.Probe --sidetone on|off            Enable or disable sidetone");
        writer.WriteLine("  Ungenuity.Probe --sidetone-level <0-100>     Set sidetone level percentage (0..100)");
        writer.WriteLine("  Ungenuity.Probe --sidetone-status            Read sidetone toggle state and raw/percent gain");
        writer.WriteLine("  Ungenuity.Probe --probe-sidetone             All-in-one guided sidetone probe (auto-restores baseline)");
        writer.WriteLine("  Ungenuity.Probe --test-sidetone <int>        Write one bounded value, read back twice, and restore baseline");
        writer.WriteLine("                  [--allow-negative]           Permit -6..10 on Cloud III Wireless (0x88/0x05); default is 0..10");
        writer.WriteLine("  Ungenuity.Probe --help                       Show this help message");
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
