namespace Ungenuity.Hardware.Hid.Protocols;

/// <summary>
/// Stateless packet builder and report parser for the HP HyperX Cloud II Wireless
/// (VID 0x03F0, PID 0x018B, Usage 0xFF90:0x0303, Report ID 0x06, 20-byte interrupt reports).
/// Hardware-verified on firmware BCD 0x4107. Restricted strictly to 0x03F0:0x018B.
/// </summary>
public static class Cloud2WirelessHpProtocol
{
    public const ushort VendorId = 0x03F0;
    public const ushort ProductId = 0x018B;

    public const ushort TargetUsagePage = 0xFF90;
    public const ushort TargetUsage = 0x0303;

    public const byte ReportId = 0x06;
    public const byte HeaderByte1 = 0xFF;
    public const byte HeaderByte2 = 0xBB;

    public const int ReportLength = 20;
    public const int MinFrameLength = 5;
    public const int BatteryFrameMinLength = 8;

    // Verified commands (excluded opcodes 0x09, 0x0B, 0x23 are intentionally omitted).
    public const byte CommandWirelessState = 0x01;   // GET & async
    public const byte CommandGetBattery = 0x02;      // GET
    public const byte CommandChargeStatus = 0x03;    // GET & async
    public const byte CommandGetMicMute = 0x05;      // GET
    public const byte CommandGetSidetone = 0x06;     // GET
    public const byte CommandGetAutoPowerOff = 0x07; // GET
    public const byte CommandMicBoomStatus = 0x08;   // GET & async
    public const byte EventMicMute = 0x20;           // Async (SET documented only)
    public const byte CommandSetSidetone = 0x21;     // SET & async
    public const byte CommandSetAutoPowerOff = 0x22; // SET

    // Wireless state values (byte[4] on opcode 0x01)
    public const byte WirelessStateConnected = 0x01;
    public const byte WirelessStatePoweredOff = 0x03;

    // Charge status values (byte[4] on opcode 0x03)
    public const byte ChargeNotCharging = 0x00;
    public const byte ChargeCharging = 0x01;
    public const byte ChargeFull = 0x02;
    public const byte ChargeError = 0x03;

    public enum HpWirelessState
    {
        Connected = 1,
        PoweredOff = 3,
    }

    public enum HpChargingState
    {
        NotCharging = 0,
        Charging = 1,
        Full = 2,
        Error = 3,
    }

    public readonly record struct HpBatteryReading(int VoltageMv, int Percent);

    public enum HpEventKind
    {
        WirelessState,
        ChargeStatus,
        MicBoom,
        MicMute,
        Sidetone,
    }

    public readonly record struct ParsedHpEvent(
        HpEventKind Kind,
        bool BoolValue = false,
        HpWirelessState WirelessState = default,
        HpChargingState ChargingState = default,
        byte RawByte = 0);

    public static byte[] BuildGetWirelessState() => CreateFrame(CommandWirelessState, 0x00);

    public static byte[] BuildGetBattery() => CreateFrame(CommandGetBattery, 0x00);

    public static byte[] BuildGetChargeStatus() => CreateFrame(CommandChargeStatus, 0x00);

    public static byte[] BuildGetMicMute() => CreateFrame(CommandGetMicMute, 0x00);

    public static byte[] BuildGetSidetoneEnabled() => CreateFrame(CommandGetSidetone, 0x00);

    public static byte[] BuildGetAutoPowerOff() => CreateFrame(CommandGetAutoPowerOff, 0x00);

    public static byte[] BuildGetMicBoomStatus() => CreateFrame(CommandMicBoomStatus, 0x00);

    public static byte[] BuildSetSidetoneEnabled(bool enabled) =>
        CreateFrame(CommandSetSidetone, enabled ? (byte)0x01 : (byte)0x00);

    public static byte[] BuildSetAutoPowerOff(int minutes) =>
        CreateFrame(CommandSetAutoPowerOff, (byte)Math.Clamp(minutes, 0, byte.MaxValue));

    public static bool HasValidHeader(ReadOnlySpan<byte> report) =>
        report.Length >= MinFrameLength &&
        report[0] == ReportId &&
        report[1] == HeaderByte1 &&
        report[2] == HeaderByte2;

    public static bool IsReportMatch(ReadOnlySpan<byte> report, byte expectedCommand) =>
        HasValidHeader(report) && report[3] == expectedCommand;

    /// <summary>
    /// Parses wireless state (<c>0x01</c> = connected/on, <c>0x03</c> = powered off/asleep).
    /// Trailing firmware buffer noise bytes (including <c>byte[17]</c> = <c>0x7F</c>) are ignored.
    /// </summary>
    public static bool TryParseWirelessState(ReadOnlySpan<byte> report, out HpWirelessState state)
    {
        state = default;
        if (!IsReportMatch(report, CommandWirelessState))
        {
            return false;
        }

        switch (report[4])
        {
            case WirelessStateConnected:
                state = HpWirelessState.Connected;
                return true;
            case WirelessStatePoweredOff:
                state = HpWirelessState.PoweredOff;
                return true;
            default:
                return false;
        }
    }

    /// <summary>
    /// Parses battery telemetry from opcode <c>0x02</c>: big-endian <c>uint16</c> voltage (mV) in
    /// <c>bytes[5..6]</c> and percentage (0..100) in <c>byte[7]</c>. Ignores <c>byte[4]</c> and trailing
    /// firmware buffer noise bytes (including <c>byte[17]</c> = <c>0x7F</c>).
    /// </summary>
    public static bool TryParseBatteryReport(ReadOnlySpan<byte> report, out HpBatteryReading reading)
    {
        reading = default;
        if (!IsReportMatch(report, CommandGetBattery) || report.Length < BatteryFrameMinLength)
        {
            return false;
        }

        int voltageMv = (report[5] << 8) | report[6];
        int percent = report[7];
        if (voltageMv == 0 || percent > 100)
        {
            return false;
        }

        reading = new HpBatteryReading(voltageMv, percent);
        return true;
    }

    /// <summary>
    /// Parses charge status from opcode <c>0x03</c> (<c>0x00</c>..`<c>0x03</c>`).
    /// Trailing firmware buffer noise bytes (including <c>byte[17]</c> = <c>0x7F</c>) are ignored.
    /// </summary>
    public static bool TryParseChargeStatus(ReadOnlySpan<byte> report, out HpChargingState state)
    {
        state = default;
        if (!IsReportMatch(report, CommandChargeStatus))
        {
            return false;
        }

        switch (report[4])
        {
            case ChargeNotCharging:
                state = HpChargingState.NotCharging;
                return true;
            case ChargeCharging:
                state = HpChargingState.Charging;
                return true;
            case ChargeFull:
                state = HpChargingState.Full;
                return true;
            case ChargeError:
                state = HpChargingState.Error;
                return true;
            default:
                return false;
        }
    }

    public static bool IsActivelyCharging(HpChargingState state) =>
        state == HpChargingState.Charging;

    /// <summary>
    /// Parses mic mute status from opcode <c>0x05</c> (GET) or <c>0x20</c> (async).
    /// Trailing firmware buffer noise bytes (including <c>byte[17]</c> = <c>0x7F</c>) are ignored.
    /// </summary>
    public static bool TryParseMicMute(ReadOnlySpan<byte> report, out bool isMuted)
    {
        isMuted = false;
        if (!HasValidHeader(report) || report[3] is not (CommandGetMicMute or EventMicMute))
        {
            return false;
        }

        return TryParseBoolByte(report[4], out isMuted);
    }

    /// <summary>
    /// Parses sidetone enabled status from opcode <c>0x06</c> (GET) or <c>0x21</c> (SET/async).
    /// Trailing firmware buffer noise bytes (including <c>byte[17]</c> = <c>0x7F</c>) are ignored.
    /// </summary>
    public static bool TryParseSidetoneEnabled(ReadOnlySpan<byte> report, out bool enabled)
    {
        enabled = false;
        if (!HasValidHeader(report) || report[3] is not (CommandGetSidetone or CommandSetSidetone))
        {
            return false;
        }

        return TryParseBoolByte(report[4], out enabled);
    }

    /// <summary>
    /// Parses auto power-off minutes (<c>0</c> = disabled/never) from opcode <c>0x07</c> or <c>0x22</c>.
    /// Trailing firmware buffer noise bytes (including <c>byte[17]</c> = <c>0x7F</c>) are ignored.
    /// </summary>
    public static bool TryParseAutoPowerOffMinutes(ReadOnlySpan<byte> report, out int minutes)
    {
        minutes = 0;
        if (!HasValidHeader(report) || report[3] is not (CommandGetAutoPowerOff or CommandSetAutoPowerOff))
        {
            return false;
        }

        minutes = report[4];
        return true;
    }

    /// <summary>
    /// Parses mic boom status from opcode <c>0x08</c> (<c>0x01</c> = attached, <c>0x00</c> = detached).
    /// Trailing firmware buffer noise bytes (including <c>byte[17]</c> = <c>0x7F</c>) are ignored.
    /// </summary>
    public static bool TryParseMicBoomAttached(ReadOnlySpan<byte> report, out bool isAttached)
    {
        isAttached = false;
        if (!IsReportMatch(report, CommandMicBoomStatus))
        {
            return false;
        }

        return TryParseBoolByte(report[4], out isAttached);
    }

    /// <summary>
    /// Parses verified asynchronous HP Cloud II Wireless events (<c>0x01</c>, <c>0x03</c>, <c>0x08</c>,
    /// <c>0x20</c>, <c>0x21</c>). Returns <c>false</c> for solicited-only (<c>0x02</c>, <c>0x05</c>,
    /// <c>0x06</c>, <c>0x07</c>) and unknown or excluded opcodes (<c>0x09</c>, <c>0x0B</c>, <c>0x23</c>).
    /// </summary>
    public static bool TryParseUnsolicitedEvent(ReadOnlySpan<byte> report, out ParsedHpEvent parsedEvent)
    {
        parsedEvent = default;
        if (!HasValidHeader(report))
        {
            return false;
        }

        switch (report[3])
        {
            case CommandWirelessState when TryParseWirelessState(report, out HpWirelessState wirelessState):
                parsedEvent = new ParsedHpEvent(
                    HpEventKind.WirelessState,
                    BoolValue: wirelessState == HpWirelessState.Connected,
                    WirelessState: wirelessState,
                    RawByte: report[4]);
                return true;

            case CommandChargeStatus when TryParseChargeStatus(report, out HpChargingState chargeState):
                parsedEvent = new ParsedHpEvent(
                    HpEventKind.ChargeStatus,
                    BoolValue: IsActivelyCharging(chargeState),
                    ChargingState: chargeState,
                    RawByte: report[4]);
                return true;

            case CommandMicBoomStatus when TryParseMicBoomAttached(report, out bool attached):
                parsedEvent = new ParsedHpEvent(
                    HpEventKind.MicBoom,
                    BoolValue: attached,
                    RawByte: report[4]);
                return true;

            case EventMicMute when TryParseMicMute(report, out bool muted):
                parsedEvent = new ParsedHpEvent(
                    HpEventKind.MicMute,
                    BoolValue: muted,
                    RawByte: report[4]);
                return true;

            case CommandSetSidetone when TryParseSidetoneEnabled(report, out bool sidetoneEnabled):
                parsedEvent = new ParsedHpEvent(
                    HpEventKind.Sidetone,
                    BoolValue: sidetoneEnabled,
                    RawByte: report[4]);
                return true;

            default:
                return false;
        }
    }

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

    private static byte[] CreateFrame(byte command, byte param)
    {
        var frame = new byte[ReportLength];
        frame[0] = ReportId;
        frame[1] = HeaderByte1;
        frame[2] = HeaderByte2;
        frame[3] = command;
        frame[4] = param;
        return frame;
    }
}
