namespace Ungenuity.Hardware.Hid.Protocols;

/// <summary>
/// Stateless builder and parser for the HyperX Cloud Alpha Wireless (VID 0x03F0, PID 0x098D)
/// HID Interrupt Report 0x21 protocol on Usage Page 0xFF43, Usage 0x0202.
/// Verified against hardware diagnostic dump (firmware v41.8, BCD 0x4108).
/// </summary>
public static class CloudAlphaWirelessProtocol
{
    public const ushort VendorId = 0x03F0;
    public const ushort ProductId = 0x098D;

    public const ushort TargetUsagePage = 0xFF43;
    public const ushort TargetUsage = 0x0202;

    public const byte ReportId = 0x21;
    public const byte HeaderByte = 0xBB;
    public const int ReportLength = 31;
    public const int MinFrameLength = 4;

    // GET opcodes
    public const byte CommandGetConnection = 0x03;
    public const byte CommandGetMicMute = 0x05;
    public const byte CommandGetSleepTimer = 0x07;
    public const byte CommandGetVoicePrompts = 0x09;
    public const byte CommandGetBattery = 0x0B;
    public const byte CommandGetCharging = 0x0C;

    // SET opcodes
    public const byte CommandSetSidetone = 0x10;
    public const byte CommandSetSleepTimer = 0x12;
    public const byte CommandSetVoicePrompts = 0x13;

    // Unsolicited / async event opcodes
    public const byte EventBoomMic = 0x20;
    public const byte EventSidetone = 0x22;
    public const byte EventMicMute = 0x23;
    public const byte EventPowerState = 0x24;
    public const byte EventCharging = 0x26;

    // Power / connection state bytes
    public const byte PowerStateDisconnected = 0x01;
    public const byte PowerStateConnected = 0x02;

    // Valid firmware sleep timer presets (minutes: 0x0A, 0x14, 0x1E)
    public const int SleepTimerMin10 = 10;
    public const int SleepTimerMin20 = 20;
    public const int SleepTimerMin30 = 30;

    public static IReadOnlyList<int> SupportedSleepTimerMinutes { get; } =
        [SleepTimerMin10, SleepTimerMin20, SleepTimerMin30];

    public enum AlphaEventKind
    {
        BoomMic,
        Sidetone,
        MicMute,
        PowerState,
        Charging,
    }

    public readonly record struct ParsedAlphaEvent(
        AlphaEventKind Kind,
        bool BoolValue,
        int IntValue,
        byte RawByte);

    public static byte[] BuildGetConnection() => CreateFrame(CommandGetConnection, 0x00);

    public static byte[] BuildGetMicMute() => CreateFrame(CommandGetMicMute, 0x00);

    public static byte[] BuildGetSleepTimer() => CreateFrame(CommandGetSleepTimer, 0x00);

    public static byte[] BuildGetVoicePrompts() => CreateFrame(CommandGetVoicePrompts, 0x00);

    public static byte[] BuildGetBattery() => CreateFrame(CommandGetBattery, 0x00);

    public static byte[] BuildGetCharging() => CreateFrame(CommandGetCharging, 0x00);

    public static byte[] BuildSetSidetoneEnabled(bool enabled) =>
        CreateFrame(CommandSetSidetone, enabled ? (byte)0x01 : (byte)0x00);

    public static int NormalizeSleepTimerMinutes(int minutes) => minutes switch
    {
        <= 0 => SleepTimerMin30,
        <= 15 => SleepTimerMin10,
        <= 25 => SleepTimerMin20,
        _ => SleepTimerMin30,
    };

    public static byte[] BuildSetSleepTimer(int minutes) =>
        CreateFrame(CommandSetSleepTimer, (byte)NormalizeSleepTimerMinutes(minutes));

    public static byte[] BuildSetVoicePrompts(bool enabled) =>
        CreateFrame(CommandSetVoicePrompts, enabled ? (byte)0x01 : (byte)0x00);

    public static bool IsReportMatch(ReadOnlySpan<byte> report, byte expectedOpcode) =>
        HasValidHeader(report) && report[2] == expectedOpcode;

    public static bool TryParseConnectionState(ReadOnlySpan<byte> report, out bool isConnected)
    {
        isConnected = false;
        if (!HasValidHeader(report))
        {
            return false;
        }

        if (report[2] is not (CommandGetConnection or EventPowerState))
        {
            return false;
        }

        return report[3] switch
        {
            PowerStateConnected => SetOut(out isConnected, true),
            PowerStateDisconnected => SetOut(out isConnected, false),
            _ => false,
        };
    }

    /// <summary>
    /// Parses mic mute status from opcode <c>0x05</c> (solicited) or <c>0x23</c> (unsolicited).
    /// Strictly mic mute — never physical boom-mic presence.
    /// </summary>
    public static bool TryParseMicMute(ReadOnlySpan<byte> report, out bool isMuted)
    {
        isMuted = false;
        if (!HasValidHeader(report))
        {
            return false;
        }

        if (report[2] is not (CommandGetMicMute or EventMicMute))
        {
            return false;
        }

        return TryParseBoolByte(report[3], out isMuted);
    }

    public static bool TryParseSleepTimerMinutes(ReadOnlySpan<byte> report, out int minutes)
    {
        minutes = 0;
        if (!IsReportMatch(report, CommandGetSleepTimer))
        {
            return false;
        }

        switch (report[3])
        {
            case SleepTimerMin10:
            case SleepTimerMin20:
            case SleepTimerMin30:
                minutes = report[3];
                return true;
            default:
                return false;
        }
    }

    public static bool TryParseVoicePromptsEnabled(ReadOnlySpan<byte> report, out bool enabled)
    {
        enabled = false;
        if (!IsReportMatch(report, CommandGetVoicePrompts))
        {
            return false;
        }

        return TryParseBoolByte(report[3], out enabled);
    }

    /// <summary>
    /// Parses battery percentage (0..100) from <c>report[3]</c> on opcode <c>0x0B</c>.
    /// Explicitly allows non-zero trailing bytes in <c>report[4..30]</c> (e.g., <c>21 BB 0B 2C 0E F4 01 ...</c> = 44% on v41.8).
    /// </summary>
    public static bool TryParseBatteryPercent(ReadOnlySpan<byte> report, out int percent)
    {
        percent = 0;
        if (!IsReportMatch(report, CommandGetBattery))
        {
            return false;
        }

        if (report[3] > 100)
        {
            return false;
        }

        percent = report[3];
        return true;
    }

    public static bool TryParseChargingState(ReadOnlySpan<byte> report, out bool isCharging)
    {
        isCharging = false;
        if (!HasValidHeader(report))
        {
            return false;
        }

        if (report[2] is not (CommandGetCharging or EventCharging))
        {
            return false;
        }

        return TryParseBoolByte(report[3], out isCharging);
    }

    /// <summary>
    /// Parses physical boom-mic attach/detach state strictly from unsolicited opcode <c>0x20</c>.
    /// </summary>
    public static bool TryParseBoomMicAttached(ReadOnlySpan<byte> report, out bool isAttached)
    {
        isAttached = false;
        if (!IsReportMatch(report, EventBoomMic))
        {
            return false;
        }

        return TryParseBoolByte(report[3], out isAttached);
    }

    /// <summary>
    /// Parses sidetone enabled state from opcode <c>0x22</c>.
    /// </summary>
    public static bool TryParseSidetoneEnabled(ReadOnlySpan<byte> report, out bool enabled)
    {
        enabled = false;
        if (!IsReportMatch(report, EventSidetone))
        {
            return false;
        }

        return TryParseBoolByte(report[3], out enabled);
    }

    /// <summary>
    /// Parses unsolicited Cloud Alpha Wireless interrupt events (<c>0x20</c>, <c>0x22</c>, <c>0x23</c>, <c>0x24</c>, <c>0x26</c>).
    /// Explicitly returns <c>false</c> for solicited opcodes including <c>0x05</c>.
    /// </summary>
    public static bool TryParseUnsolicitedEvent(ReadOnlySpan<byte> report, out ParsedAlphaEvent parsedEvent)
    {
        parsedEvent = default;
        if (!HasValidHeader(report))
        {
            return false;
        }

        switch (report[2])
        {
            case EventBoomMic when TryParseBoolByte(report[3], out bool attached):
                parsedEvent = new ParsedAlphaEvent(AlphaEventKind.BoomMic, attached, attached ? 1 : 0, report[3]);
                return true;

            case EventSidetone when TryParseBoolByte(report[3], out bool sidetoneOn):
                parsedEvent = new ParsedAlphaEvent(AlphaEventKind.Sidetone, sidetoneOn, sidetoneOn ? 1 : 0, report[3]);
                return true;

            case EventMicMute when TryParseBoolByte(report[3], out bool muted):
                parsedEvent = new ParsedAlphaEvent(AlphaEventKind.MicMute, muted, muted ? 1 : 0, report[3]);
                return true;

            case EventPowerState when TryParseConnectionState(report, out bool connected):
                parsedEvent = new ParsedAlphaEvent(AlphaEventKind.PowerState, connected, report[3], report[3]);
                return true;

            case EventCharging when TryParseBoolByte(report[3], out bool charging):
                parsedEvent = new ParsedAlphaEvent(AlphaEventKind.Charging, charging, charging ? 1 : 0, report[3]);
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

        return string.Join(' ', report.ToArray().Select(static b => b.ToString("X2", System.Globalization.CultureInfo.InvariantCulture)));
    }

    private static bool HasValidHeader(ReadOnlySpan<byte> report) =>
        report.Length >= MinFrameLength && report[0] == ReportId && report[1] == HeaderByte;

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

    private static bool SetOut(out bool target, bool value)
    {
        target = value;
        return true;
    }

    private static byte[] CreateFrame(byte opcode, byte arg)
    {
        var frame = new byte[ReportLength];
        frame[0] = ReportId;
        frame[1] = HeaderByte;
        frame[2] = opcode;
        frame[3] = arg;
        return frame;
    }
}
