namespace CloudControl.Hardware.Hid.Protocols;

/// <summary>
/// Stateless builder and parser for the HyperX Cloud III Wired (VID 0x03F0, PID 0x089D)
/// 62-byte HID Feature Report 0x20 protocol on Usage Page 0x01C0, Usage 0x0001.
/// </summary>
public static class Cloud3WiredPacketBuilder
{
    public const ushort VendorId = 0x03F0;
    public const ushort ProductId = 0x089D;
    public const ushort TargetUsagePage = 0x01C0;
    public const ushort TargetUsage = 0x0001;

    public const byte ReportId = 0x20;
    public const int ReportLength = 62;

    public const byte CommandSetSidetoneToggle = 0x86;
    public const byte CommandGetSidetoneToggle = 0x06;
    public const byte CommandSetSidetoneLevel = 0x85;
    public const byte CommandGetSidetoneLevel = 0x05;
    public const byte CommandSaveDefaultGain = 0x87;

    public const byte SidetoneOffValue = 0x00;
    public const byte SidetoneOnValue = 0x01;

    public const byte MinGainRaw = 0xC4;
    public const byte MaxGainRaw = 0xFA;
    public const byte DefaultInitGainRaw = 0xF0;
    public const byte SaveDefaultGainValue = 0x01;

    public const int ResponseValueIndex = 2;
    public const int QueryResponseDelayMs = 500;

    /// <summary>
    /// Clamps a raw gain byte to the verified range [0xC4, 0xFA].
    /// </summary>
    public static byte ClampRawGain(byte rawGain) =>
        Math.Clamp(rawGain, MinGainRaw, MaxGainRaw);

    /// <summary>
    /// Returns true if the raw gain byte falls within [0xC4, 0xFA].
    /// </summary>
    public static bool IsRawGainInRange(byte rawGain) =>
        rawGain is >= MinGainRaw and <= MaxGainRaw;

    /// <summary>
    /// Linearly maps a UI percentage (clamped to 0..100) to the hardware gain range 0xC4..0xFA.
    /// </summary>
    public static byte PercentToRawGain(int percent)
    {
        int clampedPercent = Math.Clamp(percent, 0, 100);
        int raw = MinGainRaw + (int)Math.Round(
            clampedPercent * (MaxGainRaw - MinGainRaw) / 100.0,
            MidpointRounding.AwayFromZero);

        return (byte)Math.Clamp(raw, MinGainRaw, MaxGainRaw);
    }

    /// <summary>
    /// Linearly maps a raw hardware gain byte (clamped to 0xC4..0xFA) to 0..100%.
    /// </summary>
    public static int RawGainToPercent(byte rawGain)
    {
        byte clampedRaw = ClampRawGain(rawGain);
        int percent = (int)Math.Round(
            (clampedRaw - MinGainRaw) * 100.0 / (MaxGainRaw - MinGainRaw),
            MidpointRounding.AwayFromZero);

        return Math.Clamp(percent, 0, 100);
    }

    /// <summary>
    /// Builds a 62-byte Feature Report 0x20 frame to toggle sidetone on (0x01) or off (0x00).
    /// </summary>
    public static byte[] BuildSetSidetoneToggle(bool enabled) =>
        CreateFrame(CommandSetSidetoneToggle, enabled ? SidetoneOnValue : SidetoneOffValue);

    /// <summary>
    /// Builds a 62-byte Feature Report 0x20 request to query current sidetone toggle state.
    /// </summary>
    public static byte[] BuildGetSidetoneToggle() =>
        CreateFrame(CommandGetSidetoneToggle, 0x00);

    /// <summary>
    /// Builds a 62-byte Feature Report 0x20 frame to set sidetone gain from a 0..100% value.
    /// </summary>
    public static byte[] BuildSetSidetoneLevel(int percent) =>
        BuildSetSidetoneLevelRaw(PercentToRawGain(percent));

    /// <summary>
    /// Builds a 62-byte Feature Report 0x20 frame to set sidetone gain from a raw byte, clamped to [0xC4, 0xFA].
    /// </summary>
    public static byte[] BuildSetSidetoneLevelRaw(byte rawGain) =>
        CreateFrame(CommandSetSidetoneLevel, ClampRawGain(rawGain));

    /// <summary>
    /// Builds a 62-byte Feature Report 0x20 request to query current sidetone raw gain.
    /// </summary>
    public static byte[] BuildGetSidetoneLevel() =>
        CreateFrame(CommandGetSidetoneLevel, 0x00);

    /// <summary>
    /// Builds the 62-byte default gain initialization frame (20 85 F0).
    /// </summary>
    public static byte[] BuildInitializeDefaultGain() =>
        CreateFrame(CommandSetSidetoneLevel, DefaultInitGainRaw);

    /// <summary>
    /// Builds the 62-byte save default gain commit frame (20 87 01).
    /// </summary>
    public static byte[] BuildSaveDefaultGain() =>
        CreateFrame(CommandSaveDefaultGain, SaveDefaultGainValue);

    /// <summary>
    /// Allocates a zero-padded 62-byte Feature Report buffer pre-populated with Report ID 0x20 at index 0.
    /// </summary>
    public static byte[] CreateFeatureResponseBuffer()
    {
        var buffer = new byte[ReportLength];
        buffer[0] = ReportId;
        return buffer;
    }

    /// <summary>
    /// Validates a 62-byte Feature Report 0x20 response and returns the value byte at index 2.
    /// </summary>
    public static byte ParseResponseByte(ReadOnlySpan<byte> response)
    {
        if (response.Length != ReportLength)
        {
            throw new ArgumentException(
                $"Expected a {ReportLength}-byte Feature Report response, but received {response.Length} bytes.",
                nameof(response));
        }

        if (response[0] != ReportId)
        {
            throw new InvalidDataException(
                $"Unexpected HID Report ID 0x{response[0]:X2}; expected 0x{ReportId:X2}.");
        }

        return response[ResponseValueIndex];
    }

    /// <summary>
    /// Parses a sidetone toggle query response from buffer[2] (0x00 = off, non-zero = on).
    /// </summary>
    public static bool ParseSidetoneToggleResponse(ReadOnlySpan<byte> response) =>
        ParseResponseByte(response) != SidetoneOffValue;

    /// <summary>
    /// Parses the raw sidetone gain byte at buffer[2] without clamping, allowing out-of-range detection.
    /// </summary>
    public static byte ParseSidetoneLevelRawResponse(ReadOnlySpan<byte> response) =>
        ParseResponseByte(response);

    /// <summary>
    /// Parses the sidetone gain byte at buffer[2] and converts it to a clamped 0..100% level.
    /// </summary>
    public static int ParseSidetoneLevelPercentResponse(ReadOnlySpan<byte> response) =>
        RawGainToPercent(ParseSidetoneLevelRawResponse(response));

    private static byte[] CreateFrame(byte command, byte value)
    {
        var frame = new byte[ReportLength];
        frame[0] = ReportId;
        frame[1] = command;
        frame[2] = value;
        return frame;
    }
}
