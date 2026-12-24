using System.Globalization;

namespace Ungenuity.Hardware.Hid.Protocols;

/// <summary>
/// Stateless packet builder and report parser for the Kingston HyperX Cloud II Wireless
/// (VID 0x0951, PID 0x1718, Usage 0xFF13:0x0001, 62-byte reports).
/// Verified against v1/v3 hardware probe logs and the Kingston 0x0951:0x1718 specification.
/// </summary>
public static class Cloud2WirelessKingstonProtocol
{
    public const ushort VendorId = 0x0951;
    public const ushort ProductId = 0x1718;

    public const ushort TargetUsagePage = 0xFF13;
    public const ushort TargetUsage = 0x0001;

    public const int ReportLength = 62;
    public const int ExpectedFeatureReportLength = 0;

    public const byte OutputReportId = 0x06;
    public const byte PreReadInputReportId = 0x06;
    public const byte InputReportIdBitmask = 0x0A;
    public const byte InputReportIdEvent = 0x0B;
    public const byte EventHeaderByte = 0xBB;

    // Verified Kingston subcommands
    public const byte SubcmdConnection = 0x01;       // GET / RX (0x01/0x04 connected, 0x02 pairing, 0x03 standby)
    public const byte SubcmdBattery = 0x02;          // GET / RX
    public const byte SubcmdCharging = 0x03;         // GET / RX
    public const byte SubcmdMicMute = 0x08;          // RX-only (MUTE_RESPONSE_ID; never send as TX query)
    public const byte SubcmdFirmwareVersion = 0x11;  // GET / RX (17)
    public const byte SubcmdSetAutoPowerOff = 0x18;  // SET (24, minutes; 0 = disabled)
    public const byte SubcmdSidetone = 0x19;         // SET / RX (25, SET_SIDE_TONE_ON; never probe on startup)
    public const byte SubcmdGetAutoPowerOff = 0x1A;  // GET / RX (26, minutes; 0 = disabled)

    // Connection / wake state values (0B 00 BB 01 <state>)
    public const byte ConnectionAwake = 0x01;
    public const byte ConnectionPairing = 0x02;
    public const byte ConnectionStandby = 0x03;
    public const byte ConnectionConnectedAlt = 0x04;

    // Charging state values (0B 00 BB 03 <state>)
    public const byte ChargingUnplugged = 0x00;
    public const byte ChargingActive = 0x01;
    public const byte ChargingFull = 0x02;

    // Bitmask status report (0A 00 <b2> 03 <b4>)
    public const byte BitmaskMarkerByte3 = 0x03;
    public const byte BitmaskSurround71Mask = 0x02; // byte 2
    public const byte BitmaskMicMuteMask = 0x02;    // byte 4
    public const byte BitmaskSidetoneMask = 0x10;   // byte 4

    // Boot debounce threshold for transient 0% battery reports while voltage is healthy
    public const int BootDebounceVoltageThresholdMv = 3500;

    private static ReadOnlySpan<byte> QueryPrefix =>
    [
        0x06, 0x00, 0x02, 0x00, 0x9A, 0x00, 0x00, 0x68,
        0x4A, 0x8E, 0x0A, 0x00, 0x00, 0x00, 0xBB,
    ];

    private static ReadOnlySpan<byte> DspStatusQueryPrefix =>
    [
        0x06, 0x00, 0x00, 0x00, 0xFF, 0x00, 0x00, 0x68,
        0x4A, 0x8E,
    ];

    public enum KingstonConnectionStatus
    {
        Connected = 1,
        Pairing = 2,
        Standby = 3,
    }

    public enum KingstonChargingState
    {
        Unplugged = 0,
        Charging = 1,
        FullyCharged = 2,
    }

    public readonly record struct KingstonBatteryReading(int VoltageMv, int Percent);

    public readonly record struct KingstonBitmaskStatus(
        bool Surround71Enabled,
        bool MicMuted,
        bool SidetoneEnabled);

    public enum KingstonReportKind
    {
        Connection,
        Battery,
        Charging,
        MicMute,
        Sidetone,
        BitmaskStatus,
        AutoPowerOff,
        FirmwareVersion,
    }

    public readonly record struct ParsedKingstonReport(
        KingstonReportKind Kind,
        bool BoolValue = false,
        KingstonBatteryReading Battery = default,
        KingstonChargingState ChargingState = default,
        KingstonBitmaskStatus Bitmask = default,
        KingstonConnectionStatus ConnectionStatus = default,
        int IntValue = 0,
        string? FirmwareVersion = null);

    public static byte[] BuildQuery(byte subcommand)
    {
        var frame = new byte[ReportLength];
        QueryPrefix.CopyTo(frame);
        frame[QueryPrefix.Length] = subcommand;
        return frame;
    }

    public static byte[] BuildCommand(byte subcommand, byte arg)
    {
        var frame = new byte[ReportLength];
        QueryPrefix.CopyTo(frame);
        frame[QueryPrefix.Length] = subcommand;
        frame[QueryPrefix.Length + 1] = arg;
        return frame;
    }

    public static byte[] BuildGetConnection() => BuildQuery(SubcmdConnection);

    public static byte[] BuildGetBattery() => BuildQuery(SubcmdBattery);

    public static byte[] BuildGetCharging() => BuildQuery(SubcmdCharging);

    public static byte[] BuildGetAutoPowerOff() => BuildQuery(SubcmdGetAutoPowerOff);

    public static byte[] BuildSetAutoPowerOff(int minutes) =>
        BuildCommand(SubcmdSetAutoPowerOff, (byte)Math.Clamp(minutes, 0, byte.MaxValue));

    public static byte[] BuildSetSidetoneEnabled(bool enabled) =>
        BuildCommand(SubcmdSidetone, enabled ? (byte)0x01 : (byte)0x00);

    public static byte[] BuildGetFirmwareVersion() => BuildQuery(SubcmdFirmwareVersion);

    public static byte[] BuildGetDspStatus()
    {
        var frame = new byte[ReportLength];
        DspStatusQueryPrefix.CopyTo(frame);
        return frame;
    }

    public static bool IsSubcommandReportMatch(ReadOnlySpan<byte> report, byte expectedSubcommand) =>
        HasEventHeader(report) && report[3] == expectedSubcommand;

    public static bool IsBitmaskStatusReport(ReadOnlySpan<byte> report) =>
        report.Length >= 5 &&
        report[0] == InputReportIdBitmask &&
        report[1] == 0x00 &&
        report[3] == BitmaskMarkerByte3;

    public static bool TryParseBatteryReport(ReadOnlySpan<byte> report, out KingstonBatteryReading reading)
    {
        reading = default;
        if (!IsSubcommandReportMatch(report, SubcmdBattery) || report.Length < 8 || report[4] != 0x00)
        {
            return false;
        }

        int voltageMv = (report[5] << 8) | report[6];
        int percent = report[7];
        if (voltageMv == 0 || percent > 100)
        {
            return false;
        }

        reading = new KingstonBatteryReading(voltageMv, percent);
        return true;
    }

    public static bool IsInvalidOrAsleepBatteryReport(ReadOnlySpan<byte> report)
    {
        if (!IsSubcommandReportMatch(report, SubcmdBattery) || report.Length < 8)
        {
            return false;
        }

        int voltageMv = (report[5] << 8) | report[6];
        return voltageMv == 0;
    }

    public static bool IsTransientBootZeroPercent(KingstonBatteryReading reading) =>
        IsTransientBootZeroPercent(reading.VoltageMv, reading.Percent);

    public static bool IsTransientBootZeroPercent(int voltageMv, int percent) =>
        percent == 0 && voltageMv >= BootDebounceVoltageThresholdMv;

    public static bool TryParseConnectionStatus(ReadOnlySpan<byte> report, out KingstonConnectionStatus status)
    {
        status = default;
        if (!IsSubcommandReportMatch(report, SubcmdConnection))
        {
            return false;
        }

        switch (report[4])
        {
            case ConnectionAwake:
            case ConnectionConnectedAlt:
                status = KingstonConnectionStatus.Connected;
                return true;
            case ConnectionPairing:
                status = KingstonConnectionStatus.Pairing;
                return true;
            case ConnectionStandby:
                status = KingstonConnectionStatus.Standby;
                return true;
            default:
                return false;
        }
    }

    public static bool TryParseConnectionReport(ReadOnlySpan<byte> report, out bool isConnected)
    {
        isConnected = false;
        if (!TryParseConnectionStatus(report, out KingstonConnectionStatus status))
        {
            return false;
        }

        switch (status)
        {
            case KingstonConnectionStatus.Connected:
                isConnected = true;
                return true;
            case KingstonConnectionStatus.Standby:
                isConnected = false;
                return true;
            default:
                return false;
        }
    }

    public static bool TryParseChargingReport(ReadOnlySpan<byte> report, out KingstonChargingState state)
    {
        state = default;
        if (!IsSubcommandReportMatch(report, SubcmdCharging))
        {
            return false;
        }

        switch (report[4])
        {
            case ChargingUnplugged:
                state = KingstonChargingState.Unplugged;
                return true;
            case ChargingActive:
                state = KingstonChargingState.Charging;
                return true;
            case ChargingFull:
                state = KingstonChargingState.FullyCharged;
                return true;
            default:
                return false;
        }
    }

    public static bool IsActivelyCharging(KingstonChargingState state) =>
        state == KingstonChargingState.Charging;

    public static bool TryParseMicMuteReport(ReadOnlySpan<byte> report, out bool isMuted)
    {
        isMuted = false;
        if (!IsSubcommandReportMatch(report, SubcmdMicMute))
        {
            return false;
        }

        return TryParseBoolByte(report[4], out isMuted);
    }

    public static bool TryParseSidetoneReport(ReadOnlySpan<byte> report, out bool isEnabled)
    {
        isEnabled = false;
        if (!IsSubcommandReportMatch(report, SubcmdSidetone))
        {
            return false;
        }

        return TryParseBoolByte(report[4], out isEnabled);
    }

    public static bool TryParseAutoPowerOffReport(ReadOnlySpan<byte> report, out int minutes)
    {
        minutes = 0;
        if (!HasEventHeader(report) || report[3] is not (SubcmdGetAutoPowerOff or SubcmdSetAutoPowerOff))
        {
            return false;
        }

        minutes = report[4];
        return true;
    }

    public static bool TryParseFirmwareVersionReport(ReadOnlySpan<byte> report, out string version)
    {
        version = string.Empty;
        if (!IsSubcommandReportMatch(report, SubcmdFirmwareVersion) || report.Length < 8)
        {
            return false;
        }

        version = string.Create(
            CultureInfo.InvariantCulture,
            $"{report[4]}.{report[5]}.{report[6]}.{report[7]}");
        return true;
    }

    public static bool TryParseBitmaskStatusReport(ReadOnlySpan<byte> report, out KingstonBitmaskStatus status)
    {
        status = default;
        if (!IsBitmaskStatusReport(report))
        {
            return false;
        }

        status = new KingstonBitmaskStatus(
            Surround71Enabled: (report[2] & BitmaskSurround71Mask) != 0,
            MicMuted: (report[4] & BitmaskMicMuteMask) != 0,
            SidetoneEnabled: (report[4] & BitmaskSidetoneMask) != 0);
        return true;
    }

    public static bool TryParseReport(ReadOnlySpan<byte> report, out ParsedKingstonReport parsed)
    {
        parsed = default;

        if (report.Length >= 5 && report[0] == InputReportIdBitmask)
        {
            if (TryParseBitmaskStatusReport(report, out KingstonBitmaskStatus bitmask))
            {
                parsed = new ParsedKingstonReport(KingstonReportKind.BitmaskStatus, Bitmask: bitmask);
                return true;
            }

            return false;
        }

        if (!HasEventHeader(report))
        {
            return false;
        }

        switch (report[3])
        {
            case SubcmdConnection when TryParseConnectionStatus(report, out KingstonConnectionStatus connStatus):
                parsed = new ParsedKingstonReport(
                    KingstonReportKind.Connection,
                    BoolValue: connStatus == KingstonConnectionStatus.Connected,
                    ConnectionStatus: connStatus);
                return true;

            case SubcmdBattery when TryParseBatteryReport(report, out KingstonBatteryReading battery):
                parsed = new ParsedKingstonReport(KingstonReportKind.Battery, Battery: battery);
                return true;

            case SubcmdCharging when TryParseChargingReport(report, out KingstonChargingState chargingState):
                parsed = new ParsedKingstonReport(
                    KingstonReportKind.Charging,
                    BoolValue: IsActivelyCharging(chargingState),
                    ChargingState: chargingState);
                return true;

            case SubcmdMicMute when TryParseMicMuteReport(report, out bool muted):
                parsed = new ParsedKingstonReport(KingstonReportKind.MicMute, BoolValue: muted);
                return true;

            case SubcmdSidetone when TryParseSidetoneReport(report, out bool sidetoneOn):
                parsed = new ParsedKingstonReport(KingstonReportKind.Sidetone, BoolValue: sidetoneOn);
                return true;

            case SubcmdGetAutoPowerOff or SubcmdSetAutoPowerOff when TryParseAutoPowerOffReport(report, out int minutes):
                parsed = new ParsedKingstonReport(KingstonReportKind.AutoPowerOff, IntValue: minutes);
                return true;

            case SubcmdFirmwareVersion when TryParseFirmwareVersionReport(report, out string version):
                parsed = new ParsedKingstonReport(KingstonReportKind.FirmwareVersion, FirmwareVersion: version);
                return true;

            default:
                return false;
        }
    }

    public static string FormatHexFrame(ReadOnlySpan<byte> report)
    {
        if (report.IsEmpty)
        {
            return string.Empty;
        }

        return string.Join(
            ' ',
            report.ToArray().Select(static b => b.ToString("X2", CultureInfo.InvariantCulture)));
    }

    private static bool HasEventHeader(ReadOnlySpan<byte> report) =>
        report.Length >= 5 &&
        report[0] == InputReportIdEvent &&
        report[1] == 0x00 &&
        report[2] == EventHeaderByte;

    private static bool TryParseBoolByte(byte value, out bool result)
    {
        switch (value)
        {
            case 0x01:
                result = true;
                return true;
            case 0x00:
                result = false;
                return true;
            default:
                result = false;
                return false;
        }
    }
}
