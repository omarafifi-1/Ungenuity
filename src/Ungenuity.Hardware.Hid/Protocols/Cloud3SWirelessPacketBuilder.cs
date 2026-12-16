using Ungenuity.Core.Models;

namespace Ungenuity.Hardware.Hid.Protocols;

/// <summary>
/// Stateless builder and parser for the HyperX Cloud III S Wireless (VID 0x03F0, PID 0x06BE / 0x02CC)
/// HID Interrupt Report 0x0C / 0x0D protocol on Usage Page 0x01C0, Usage 0x0001.
/// Protocol attribution (MIT / Public Domain): cloud3s-web-control (PROTOCOL.md / hyperx_cloud3s.py),
/// HaloBattery, HyperHeadset (cloud_iii_s_wireless.rs), and HeadsetControl #486.
/// </summary>
public static class Cloud3SWirelessPacketBuilder
{
    public const ushort VendorId = 0x03F0;
    public const ushort ProductIdRev1 = 0x06BE;
    public const ushort ProductIdRev2 = 0x02CC;

    public static IReadOnlyList<ushort> ProductIds { get; } = [ProductIdRev1, ProductIdRev2];

    public const ushort TargetUsagePage = 0x01C0;
    public const ushort TargetUsage = 0x0001;

    public const byte CommandReportId = 0x0C;
    public const byte NotificationReportId = 0x0D;
    public const byte TelephonyMicReportId = 0x05;

    public const byte HeaderByte1 = 0x02;
    public const byte HeaderByte2 = 0x03;
    public const byte RwSet = 0x00;
    public const byte RwGet = 0x01;
    public const byte NoValueSentinel = 0xFF;

    public const int DefaultReportLength = 64;
    public const int MinFrameLength = 10;
    public const int DefaultInterWriteDelayMs = 10;

    // 16-bit unsigned seconds max = 65535 -> 1092 full minutes (65520 s).
    public const int MaxAutoPowerOffMinutes = 1092;
    public const double MaxEqGainDb = 8.0;
    public const sbyte MinSidetoneLevelDb = -6; // 0xFA
    public const sbyte MaxSidetoneLevelDb = 6;  // 0x06

    // Confirmed Cloud III S opcodes
    public const byte CommandSetMicMute = 0x01;
    public const byte CommandGetLink = 0x02;
    public const byte CommandGetMicMute = 0x04;
    public const byte CommandGetBattery = 0x06;
    public const byte CommandSetVoicePrompts = 0x0B;
    public const byte CommandSetSidetone = 0x0D;
    public const byte CommandSetEqSlot = 0x0F;         // experimental (not exposed in driver UI)
    public const byte CommandGetVoicePrompts = 0x14;
    public const byte CommandGetSidetone = 0x16;
    public const byte CommandGetEqSlot = 0x1C;         // read-only Probe
    public const byte CommandGetMicBoom = 0x43;        // unconfirmed raw
    public const byte CommandSetSidetoneLevel = 0x44;  // signed dB (-6..+6 / 0xFA..0x06)
    public const byte CommandGetSidetoneLevel = 0x45;  // signed dB (-6..+6 / 0xFA..0x06)
    public const byte CommandSetPlaybackMute = 0x46;   // experimental
    public const byte CommandGetPlaybackMute = 0x47;   // experimental
    public const byte CommandGetCharging = 0x48;
    public const byte CommandGetHeadsetInfo = 0x49;    // unconfirmed raw
    public const byte CommandSetAutoPowerOff = 0x4A;
    public const byte CommandGetAutoPowerOff = 0x4B;
    public const byte CommandGetColor = 0x4D;          // read-only Probe
    public const byte CommandSetEqBand = 0x5F;

    // Unsolicited notification types (Report 0x0D: 0D 02 03 00 <TT> <VV>)
    public const byte NotifyTypeBattery = 1;
    public const byte NotifyTypeMicMute = 3;
    public const byte NotifyTypeSidetone = 5;
    public const byte NotifyTypeCharging = 10;
    public const byte NotifyTypeHeadsetLink = 12;

    public const byte LinkConnectedValue = 0x02;
    public const byte ChargingStateNotCharging = 0x00;
    public const byte ChargingStateCharging = 0x01;
    public const byte ChargingStateFullyCharged = 0x02;

    public enum Cloud3SEventKind
    {
        HeadsetLink,
        Battery,
        Charging,
        MicMute,
        Sidetone,
    }

    public readonly record struct ParsedNotification(
        Cloud3SEventKind Kind,
        bool BoolValue,
        int IntValue,
        byte RawByte);

    public static byte[] BuildGetLinkStatus(int reportLength = DefaultReportLength) =>
        CreateCommandFrame(RwGet, CommandGetLink, [], reportLength);

    public static byte[] BuildGetBattery(int reportLength = DefaultReportLength) =>
        CreateCommandFrame(RwGet, CommandGetBattery, [], reportLength);

    public static byte[] BuildGetCharging(int reportLength = DefaultReportLength) =>
        CreateCommandFrame(RwGet, CommandGetCharging, [], reportLength);

    public static byte[] BuildGetSidetoneEnabled(int reportLength = DefaultReportLength) =>
        CreateCommandFrame(RwGet, CommandGetSidetone, [], reportLength);

    public static byte[] BuildSetSidetoneEnabled(bool enabled, int reportLength = DefaultReportLength) =>
        CreateCommandFrame(RwSet, CommandSetSidetone, [enabled ? (byte)0x01 : (byte)0x00], reportLength);

    public static sbyte ClampSidetoneLevelDb(sbyte levelDb) =>
        Math.Clamp(levelDb, MinSidetoneLevelDb, MaxSidetoneLevelDb);

    public static bool IsSidetoneLevelInRange(sbyte levelDb) =>
        levelDb is >= MinSidetoneLevelDb and <= MaxSidetoneLevelDb;

    public static sbyte PercentToSidetoneLevelDb(int percent)
    {
        int clamped = Math.Clamp(percent, 0, 100);
        int db = MinSidetoneLevelDb + (int)Math.Round(
            clamped * (MaxSidetoneLevelDb - MinSidetoneLevelDb) / 100.0,
            MidpointRounding.AwayFromZero);

        return (sbyte)Math.Clamp(db, MinSidetoneLevelDb, MaxSidetoneLevelDb);
    }

    public static byte PercentToSidetoneLevelByte(int percent) =>
        unchecked((byte)PercentToSidetoneLevelDb(percent));

    public static int SidetoneLevelDbToPercent(sbyte levelDb)
    {
        sbyte clamped = ClampSidetoneLevelDb(levelDb);
        int percent = (int)Math.Round(
            (clamped - MinSidetoneLevelDb) * 100.0 / (MaxSidetoneLevelDb - MinSidetoneLevelDb),
            MidpointRounding.AwayFromZero);

        return Math.Clamp(percent, 0, 100);
    }

    public static byte[] BuildGetSidetoneLevel(int reportLength = DefaultReportLength) =>
        CreateCommandFrame(RwGet, CommandGetSidetoneLevel, [], reportLength);

    public static byte[] BuildSetSidetoneLevel(int percent, int reportLength = DefaultReportLength) =>
        BuildSetSidetoneLevelDb(PercentToSidetoneLevelDb(percent), reportLength);

    public static byte[] BuildSetSidetoneLevelDb(sbyte levelDb, int reportLength = DefaultReportLength) =>
        CreateCommandFrame(
            RwSet,
            CommandSetSidetoneLevel,
            [unchecked((byte)ClampSidetoneLevelDb(levelDb))],
            reportLength);

    /// <summary>
    /// Builds an unclamped SET 0x44 frame for opt-in hardware probe boundary testing only.
    /// </summary>
    internal static byte[] BuildSetSidetoneLevelRaw(byte rawByte, int reportLength = DefaultReportLength) =>
        CreateCommandFrame(RwSet, CommandSetSidetoneLevel, [rawByte], reportLength);

    public static byte[] BuildGetAutoPowerOff(int reportLength = DefaultReportLength) =>
        CreateCommandFrame(RwGet, CommandGetAutoPowerOff, [], reportLength);

    public static byte[] BuildSetAutoPowerOff(int minutes, int reportLength = DefaultReportLength)
    {
        int clampedMinutes = Math.Clamp(minutes, 0, MaxAutoPowerOffMinutes);
        ushort seconds = (ushort)(clampedMinutes * 60);
        return CreateCommandFrame(
            RwSet,
            CommandSetAutoPowerOff,
            [(byte)(seconds >> 8), (byte)(seconds & 0xFF)],
            reportLength);
    }

    public static byte[] BuildGetVoicePrompts(int reportLength = DefaultReportLength) =>
        CreateCommandFrame(RwGet, CommandGetVoicePrompts, [], reportLength);

    public static byte[] BuildSetVoicePrompts(bool enabled, int reportLength = DefaultReportLength) =>
        CreateCommandFrame(RwSet, CommandSetVoicePrompts, [enabled ? (byte)0x01 : (byte)0x00], reportLength);

    public static byte[] BuildGetMicMute(int reportLength = DefaultReportLength) =>
        CreateCommandFrame(RwGet, CommandGetMicMute, [], reportLength);

    public static byte[] BuildGetEqSlot(int reportLength = DefaultReportLength) =>
        CreateCommandFrame(RwGet, CommandGetEqSlot, [], reportLength);

    public static byte[] BuildGetColor(int reportLength = DefaultReportLength) =>
        CreateCommandFrame(RwGet, CommandGetColor, [], reportLength);

    public static byte[] BuildSetEqBand(
        int bandIndex,
        double gainDb,
        bool depop = false,
        int reportLength = DefaultReportLength)
    {
        if (bandIndex is < 0 or >= EqProfile.ExpectedBandCount)
        {
            throw new ArgumentOutOfRangeException(
                nameof(bandIndex),
                $"EQ band index must be between 0 and {EqProfile.ExpectedBandCount - 1}.");
        }

        double clampedDb = Math.Clamp(gainDb, -MaxEqGainDb, MaxEqGainDb);
        short centiDb = (short)Math.Round(clampedDb * 100.0, MidpointRounding.AwayFromZero);
        byte gainHigh = (byte)((centiDb >> 8) & 0xFF);
        byte gainLow = (byte)(centiDb & 0xFF);
        byte depopByte = depop ? (byte)0x01 : (byte)0x00;

        return CreateCommandFrame(
            RwSet,
            CommandSetEqBand,
            [(byte)bandIndex, gainHigh, gainLow, depopByte],
            reportLength);
    }

    public static IReadOnlyList<byte[]> BuildSetEqProfile(
        EqProfile eqProfile,
        int reportLength = DefaultReportLength)
    {
        ArgumentNullException.ThrowIfNull(eqProfile);
        if (eqProfile.Bands.Count != EqProfile.ExpectedBandCount)
        {
            throw new ArgumentException(
                $"Cloud III S hardware EQ requires exactly {EqProfile.ExpectedBandCount} bands.",
                nameof(eqProfile));
        }

        var packets = new byte[EqProfile.ExpectedBandCount][];
        for (int i = 0; i < EqProfile.ExpectedBandCount; i++)
        {
            bool isLastBand = i == EqProfile.ExpectedBandCount - 1;
            packets[i] = BuildSetEqBand(i, eqProfile.Bands[i].GainDb, depop: isLastBand, reportLength);
        }

        return packets;
    }

    public static IReadOnlyList<byte[]> BuildFlatEqPackets(int reportLength = DefaultReportLength)
    {
        var packets = new byte[EqProfile.ExpectedBandCount][];
        for (int i = 0; i < EqProfile.ExpectedBandCount; i++)
        {
            bool isLastBand = i == EqProfile.ExpectedBandCount - 1;
            packets[i] = BuildSetEqBand(i, 0.0, depop: isLastBand, reportLength);
        }

        return packets;
    }

    public static bool IsCommandReply(
        ReadOnlySpan<byte> response,
        byte expectedOpcode,
        byte expectedRw = RwGet) =>
        response.Length >= 7 &&
        response[0] == CommandReportId &&
        response[1] == HeaderByte1 &&
        response[2] == HeaderByte2 &&
        response[3] == expectedRw &&
        response[5] == expectedOpcode;

    public static bool TryParseLinkStatus(
        ReadOnlySpan<byte> response,
        out bool isConnected,
        out bool isNoValueSentinel)
    {
        isConnected = false;
        isNoValueSentinel = false;
        if (!IsCommandReply(response, CommandGetLink))
        {
            return false;
        }

        if (response[6] == NoValueSentinel)
        {
            isNoValueSentinel = true;
            return false;
        }

        isConnected = response[6] == LinkConnectedValue;
        return true;
    }

    public static bool TryParseBatteryPercent(ReadOnlySpan<byte> response, out int percent)
    {
        percent = 0;
        if (!IsCommandReply(response, CommandGetBattery))
        {
            return false;
        }

        if (response[6] > 100)
        {
            return false;
        }

        percent = response[6];
        return true;
    }

    public static bool TryParseChargingStatus(ReadOnlySpan<byte> response, out bool isCharging, out byte rawState)
    {
        isCharging = false;
        rawState = 0;
        if (!IsCommandReply(response, CommandGetCharging))
        {
            return false;
        }

        rawState = response[6];
        if (rawState == NoValueSentinel || rawState > ChargingStateFullyCharged)
        {
            return false;
        }

        isCharging = rawState == ChargingStateCharging;
        return true;
    }

    public static bool TryParseSidetoneEnabled(ReadOnlySpan<byte> response, out bool enabled)
    {
        enabled = false;
        if (!IsCommandReply(response, CommandGetSidetone) || response[6] == NoValueSentinel)
        {
            return false;
        }

        enabled = response[6] == 0x01;
        return true;
    }

    public static bool TryParseAutoPowerOffMinutes(ReadOnlySpan<byte> response, out int minutes)
    {
        minutes = 0;
        if (response.Length < 8 || !IsCommandReply(response, CommandGetAutoPowerOff))
        {
            return false;
        }

        if (response[6] == NoValueSentinel && response[7] == NoValueSentinel)
        {
            return false;
        }

        ushort seconds = (ushort)((response[6] << 8) | response[7]);
        minutes = seconds / 60;
        return true;
    }

    public static bool TryParseVoicePromptsEnabled(ReadOnlySpan<byte> response, out bool enabled)
    {
        enabled = false;
        if (!IsCommandReply(response, CommandGetVoicePrompts) || response[6] == NoValueSentinel)
        {
            return false;
        }

        enabled = response[6] == 0x01;
        return true;
    }

    public static bool TryParseMicMute(ReadOnlySpan<byte> response, out bool muted)
    {
        muted = false;
        if (!IsCommandReply(response, CommandGetMicMute) || response[6] == NoValueSentinel)
        {
            return false;
        }

        muted = response[6] == 0x01;
        return true;
    }

    public static bool TryParseSidetoneLevelSignedByte(ReadOnlySpan<byte> response, out sbyte level) =>
        TryParseSidetoneLevelSignedByte(response, out level, out _);

    public static bool TryParseSidetoneLevelSignedByte(
        ReadOnlySpan<byte> response,
        out sbyte level,
        out bool isAmbiguousSentinel)
    {
        level = 0;
        isAmbiguousSentinel = false;
        if (!IsCommandReply(response, CommandGetSidetoneLevel))
        {
            return false;
        }

        // Note: two's-complement -1 dB is 0xFF, which collides with NoValueSentinel.
        // Callers that have already verified link status should treat 0xFF as -1 dB.
        isAmbiguousSentinel = response[6] == NoValueSentinel;
        level = unchecked((sbyte)response[6]);
        return true;
    }

    public static bool TryParseSidetoneLevelPercent(ReadOnlySpan<byte> response, out int percent)
    {
        percent = 0;
        if (!TryParseSidetoneLevelSignedByte(response, out sbyte level, out _))
        {
            return false;
        }

        percent = SidetoneLevelDbToPercent(level);
        return true;
    }

    public static bool TryParseColor(ReadOnlySpan<byte> response, out byte colorCode)
    {
        colorCode = 0;
        if (!IsCommandReply(response, CommandGetColor) || response[6] == NoValueSentinel)
        {
            return false;
        }

        colorCode = response[6];
        return true;
    }

    public static bool TryParseEqSlot(ReadOnlySpan<byte> response, out byte slot)
    {
        slot = 0;
        if (!IsCommandReply(response, CommandGetEqSlot) || response[6] == NoValueSentinel)
        {
            return false;
        }

        slot = response[6];
        return true;
    }

    public static bool TryParseNotification(ReadOnlySpan<byte> report, out ParsedNotification notification)
    {
        notification = default;
        if (report.Length >= 2 && report[0] == TelephonyMicReportId)
        {
            bool muted = (report[1] & 0x02) != 0;
            notification = new ParsedNotification(Cloud3SEventKind.MicMute, muted, muted ? 1 : 0, report[1]);
            return true;
        }

        if (report.Length < 6 ||
            report[0] != NotificationReportId ||
            report[1] != HeaderByte1 ||
            report[2] != HeaderByte2)
        {
            return false;
        }

        byte type = report[4];
        byte value = report[5];
        switch (type)
        {
            case NotifyTypeBattery when value <= 100:
                notification = new ParsedNotification(Cloud3SEventKind.Battery, false, value, value);
                return true;

            case NotifyTypeMicMute when value != NoValueSentinel:
                notification = new ParsedNotification(Cloud3SEventKind.MicMute, value == 0x01, value, value);
                return true;

            case NotifyTypeSidetone when value != NoValueSentinel:
                notification = new ParsedNotification(Cloud3SEventKind.Sidetone, value == 0x01, value, value);
                return true;

            case NotifyTypeCharging when value <= ChargingStateFullyCharged:
                notification = new ParsedNotification(Cloud3SEventKind.Charging, value == ChargingStateCharging, value, value);
                return true;

            case NotifyTypeHeadsetLink when value != NoValueSentinel:
                notification = new ParsedNotification(Cloud3SEventKind.HeadsetLink, value == 0x01, value, value);
                return true;

            default:
                return false;
        }
    }

    private static byte[] CreateCommandFrame(
        byte rw,
        byte opcode,
        ReadOnlySpan<byte> args,
        int reportLength)
    {
        if (reportLength < MinFrameLength)
        {
            throw new ArgumentOutOfRangeException(
                nameof(reportLength),
                $"Cloud III S HID frame length must be at least {MinFrameLength} bytes.");
        }

        var packet = new byte[reportLength];
        packet[0] = CommandReportId;
        packet[1] = HeaderByte1;
        packet[2] = HeaderByte2;
        packet[3] = rw;
        packet[4] = 0x00;
        packet[5] = opcode;

        for (int i = 0; i < args.Length && 6 + i < packet.Length; i++)
        {
            packet[6 + i] = args[i];
        }

        return packet;
    }
}
