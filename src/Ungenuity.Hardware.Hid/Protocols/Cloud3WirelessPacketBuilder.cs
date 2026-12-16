namespace Ungenuity.Hardware.Hid.Protocols;

/// <summary>
/// Stateless builder and parser for the HyperX Cloud III Wireless (VID 0x03F0, PID 0x05B7 / 0x0C9D)
/// HID Interrupt Report 0x66 protocol on Usage Page 0xFF13, Usage 0x0001.
/// Protocol attribution (MIT): HyperHeadset (cloud_iii_wireless.rs) and HyperXWM (TrayApp.cs).
/// </summary>
public static class Cloud3WirelessPacketBuilder
{
    public const ushort VendorId = 0x03F0;
    public const ushort ProductIdPrimary = 0x05B7;
    public const ushort ProductIdSecondary = 0x0C9D;

    public static IReadOnlyList<ushort> ProductIds { get; } = [ProductIdPrimary, ProductIdSecondary];

    public const ushort TargetUsagePage = 0xFF13;
    public const ushort TargetUsage = 0x0001;

    public const byte ReportId = 0x66;
    public const int DefaultReportLength = 62;
    public const int MinFrameLength = 5;

    // GET opcodes
    public const byte CommandGetWirelessStatus = 0x82; // 130
    public const byte CommandGetSirk = 0x83;           // 131 (documented only)
    public const byte CommandGetSidetoneToggle = 0x84; // 132
    public const byte CommandGetAutoPowerOff = 0x85;   // 133
    public const byte CommandGetMicMute = 0x86;        // 134
    public const byte CommandGetSilentMode = 0x87;     // 135 (documented only)
    public const byte CommandGetSidetoneVolume = 0x88; // 136 (0x00..0x05; 1-query lazy dongle cache)
    public const byte CommandGetBattery = 0x89;        // 137
    public const byte CommandGetCharging = 0x8A;       // 138
    public const byte CommandGetProductColor = 0x8F;   // 143 (read-only Probe)

    // SET opcodes
    public const byte CommandSetSidetoneToggle = 0x01; // 1
    public const byte CommandSetAutoPowerOff = 0x02;   // 2
    public const byte CommandSetMicMute = 0x03;        // 3 (documented only)
    public const byte CommandSetSilentMode = 0x04;     // 4 (documented only)
    public const byte CommandSetSidetoneVolume = 0x05; // 5 (0x00..0x05, 6 discrete steps; verified on 0x05B7)

    public const byte MinSidetoneVolume = 0x00;
    public const byte MaxSidetoneVolume = 0x05;

    // Unsolicited async event opcodes
    public const byte EventMicMuteChanged = 0x0A;        // 10
    public const byte EventWirelessStatusChanged = 0x0B; // 11
    public const byte EventChargingChanged = 0x0C;       // 12
    public const byte EventBatteryChanged = 0x0D;        // 13

    public const byte ChargingStateNotCharging = 0x00;
    public const byte ChargingStateCharging = 0x01;
    public const byte ChargingStateFullyCharged = 0x02;

    public const int MaxAutoPowerOffMinutes = byte.MaxValue;

    public enum WirelessEventKind
    {
        WirelessStatus,
        Battery,
        Charging,
        MicMute,
    }

    public readonly record struct ParsedWirelessEvent(
        WirelessEventKind Kind,
        bool BoolValue,
        int IntValue,
        byte RawByte);

    public static byte[] BuildGetWirelessStatus(int reportLength = DefaultReportLength) =>
        CreateFrame(CommandGetWirelessStatus, 0x00, reportLength);

    public static byte[] BuildGetBattery(int reportLength = DefaultReportLength) =>
        CreateFrame(CommandGetBattery, 0x00, reportLength);

    public static byte[] BuildGetCharging(int reportLength = DefaultReportLength) =>
        CreateFrame(CommandGetCharging, 0x00, reportLength);

    public static byte[] BuildGetSidetoneEnabled(int reportLength = DefaultReportLength) =>
        CreateFrame(CommandGetSidetoneToggle, 0x00, reportLength);

    public static byte[] BuildSetSidetoneEnabled(bool enabled, int reportLength = DefaultReportLength) =>
        CreateFrame(CommandSetSidetoneToggle, enabled ? (byte)0x01 : (byte)0x00, reportLength);

    public static byte ClampSidetoneVolume(byte rawVolume) =>
        Math.Clamp(rawVolume, MinSidetoneVolume, MaxSidetoneVolume);

    public static byte PercentToSidetoneVolume(int percent)
    {
        int clamped = Math.Clamp(percent, 0, 100);
        int step = (int)Math.Round(
            clamped * (double)MaxSidetoneVolume / 100.0,
            MidpointRounding.AwayFromZero);
        return (byte)Math.Clamp(step, MinSidetoneVolume, MaxSidetoneVolume);
    }

    public static int SidetoneVolumeToPercent(byte rawVolume)
    {
        byte clamped = ClampSidetoneVolume(rawVolume);
        int percent = (int)Math.Round(
            clamped * 100.0 / MaxSidetoneVolume,
            MidpointRounding.AwayFromZero);
        return Math.Clamp(percent, 0, 100);
    }

    public static byte[] BuildGetSidetoneVolume(int reportLength = DefaultReportLength) =>
        CreateFrame(CommandGetSidetoneVolume, 0x00, reportLength);

    public static byte[] BuildSetSidetoneVolume(int percent, int reportLength = DefaultReportLength) =>
        BuildSetSidetoneVolumeClamped(PercentToSidetoneVolume(percent), reportLength);

    public static byte[] BuildSetSidetoneVolumeClamped(byte rawVolume, int reportLength = DefaultReportLength) =>
        CreateFrame(CommandSetSidetoneVolume, ClampSidetoneVolume(rawVolume), reportLength);

    /// <summary>
    /// Builds an unclamped SET 0x05 frame for opt-in hardware probe boundary testing only.
    /// </summary>
    internal static byte[] BuildSetSidetoneVolumeRaw(byte rawVolume, int reportLength = DefaultReportLength) =>
        CreateFrame(CommandSetSidetoneVolume, rawVolume, reportLength);

    public static byte[] BuildGetAutoPowerOff(int reportLength = DefaultReportLength) =>
        CreateFrame(CommandGetAutoPowerOff, 0x00, reportLength);

    public static byte[] BuildSetAutoPowerOff(int minutes, int reportLength = DefaultReportLength)
    {
        byte clampedMinutes = (byte)Math.Clamp(minutes, 0, MaxAutoPowerOffMinutes);
        return CreateFrame(CommandSetAutoPowerOff, clampedMinutes, reportLength);
    }

    public static byte[] BuildGetMicMute(int reportLength = DefaultReportLength) =>
        CreateFrame(CommandGetMicMute, 0x00, reportLength);

    public static byte[] BuildGetProductColor(int reportLength = DefaultReportLength) =>
        CreateFrame(CommandGetProductColor, 0x00, reportLength);

    public static bool IsReportMatch(ReadOnlySpan<byte> report, byte expectedCommand) =>
        report.Length >= 3 && report[0] == ReportId && report[1] == expectedCommand;

    public static bool TryParseWirelessStatus(ReadOnlySpan<byte> response, out bool isConnected)
    {
        isConnected = false;
        if (response.Length < 3 || response[0] != ReportId)
        {
            return false;
        }

        if (response[1] is not (CommandGetWirelessStatus or EventWirelessStatusChanged))
        {
            return false;
        }

        isConnected = response[2] == 0x01;
        return true;
    }

    public static bool TryParseBatteryPercent(ReadOnlySpan<byte> response, out int percent)
    {
        percent = 0;
        if (response.Length < 5 || response[0] != ReportId)
        {
            return false;
        }

        if (response[1] is not (CommandGetBattery or EventBatteryChanged))
        {
            return false;
        }

        // Per HyperHeadset: state1 or state2 must be non-zero, and battery level must be 0..100.
        if (response[2] == 0x00 && response[3] == 0x00)
        {
            return false;
        }

        if (response[4] > 100)
        {
            return false;
        }

        percent = response[4];
        return true;
    }

    public static bool TryParseChargingStatus(ReadOnlySpan<byte> response, out bool isCharging, out byte rawState)
    {
        isCharging = false;
        rawState = 0;
        if (response.Length < 3 || response[0] != ReportId)
        {
            return false;
        }

        if (response[1] is not (CommandGetCharging or EventChargingChanged))
        {
            return false;
        }

        rawState = response[2];
        if (rawState > ChargingStateFullyCharged)
        {
            return false;
        }

        isCharging = rawState == ChargingStateCharging;
        return true;
    }

    public static bool TryParseSidetoneEnabled(ReadOnlySpan<byte> response, out bool enabled)
    {
        enabled = false;
        if (response.Length < 3 || response[0] != ReportId)
        {
            return false;
        }

        if (response[1] is not (CommandGetSidetoneToggle or CommandSetSidetoneToggle))
        {
            return false;
        }

        enabled = response[2] == 0x01;
        return true;
    }

    public static bool TryParseAutoPowerOffMinutes(ReadOnlySpan<byte> response, out int minutes)
    {
        minutes = 0;
        if (response.Length < 3 || response[0] != ReportId)
        {
            return false;
        }

        if (response[1] != CommandGetAutoPowerOff)
        {
            return false;
        }

        minutes = response[2];
        return true;
    }

    public static bool TryParseMicMute(ReadOnlySpan<byte> response, out bool muted)
    {
        muted = false;
        if (response.Length < 3 || response[0] != ReportId)
        {
            return false;
        }

        if (response[1] is not (CommandGetMicMute or EventMicMuteChanged))
        {
            return false;
        }

        muted = response[2] == 0x01;
        return true;
    }

    public static bool TryParseProductColor(ReadOnlySpan<byte> response, out byte colorCode)
    {
        colorCode = 0;
        if (response.Length < 3 || response[0] != ReportId || response[1] != CommandGetProductColor)
        {
            return false;
        }

        colorCode = response[2];
        return true;
    }

    public static bool TryParseSidetoneVolume(ReadOnlySpan<byte> response, out byte rawVolume)
    {
        rawVolume = 0;
        if (response.Length < 3 || response[0] != ReportId || response[1] != CommandGetSidetoneVolume)
        {
            return false;
        }

        rawVolume = response[2];
        return true;
    }

    public static bool TryParseSidetoneVolumePercent(ReadOnlySpan<byte> response, out int percent)
    {
        percent = 0;
        if (!TryParseSidetoneVolume(response, out byte rawVolume))
        {
            return false;
        }

        percent = SidetoneVolumeToPercent(rawVolume);
        return true;
    }

    public static bool TryParseUnsolicitedEvent(ReadOnlySpan<byte> report, out ParsedWirelessEvent parsedEvent)
    {
        parsedEvent = default;
        if (report.Length < 3 || report[0] != ReportId)
        {
            return false;
        }

        switch (report[1])
        {
            case EventWirelessStatusChanged when TryParseWirelessStatus(report, out bool connected):
                parsedEvent = new ParsedWirelessEvent(WirelessEventKind.WirelessStatus, connected, connected ? 1 : 0, report[2]);
                return true;

            case EventBatteryChanged when TryParseBatteryPercent(report, out int percent):
                parsedEvent = new ParsedWirelessEvent(WirelessEventKind.Battery, false, percent, report[4]);
                return true;

            case EventChargingChanged when TryParseChargingStatus(report, out bool charging, out byte rawCharging):
                parsedEvent = new ParsedWirelessEvent(WirelessEventKind.Charging, charging, rawCharging, rawCharging);
                return true;

            case EventMicMuteChanged when TryParseMicMute(report, out bool muted):
                parsedEvent = new ParsedWirelessEvent(WirelessEventKind.MicMute, muted, muted ? 1 : 0, report[2]);
                return true;

            default:
                return false;
        }
    }

    private static byte[] CreateFrame(byte command, byte arg, int reportLength)
    {
        if (reportLength < MinFrameLength)
        {
            throw new ArgumentOutOfRangeException(
                nameof(reportLength),
                $"Cloud III Wireless HID frame length must be at least {MinFrameLength} bytes.");
        }

        var frame = new byte[reportLength];
        frame[0] = ReportId;
        frame[1] = command;
        frame[2] = arg;
        return frame;
    }
}
