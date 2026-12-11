using CloudControl.Hardware.Hid.Protocols;

namespace CloudControl.Tests;

public sealed class Cloud3WiredPacketBuilderTests
{
    [Fact]
    public void BuildSetSidetoneToggle_ReturnsExpected62ByteZeroPaddedFrames()
    {
        var enableFrame = Cloud3WiredPacketBuilder.BuildSetSidetoneToggle(true);
        AssertFramePrefixAndZeroPadding(enableFrame, 0x20, 0x86, 0x01);

        var disableFrame = Cloud3WiredPacketBuilder.BuildSetSidetoneToggle(false);
        AssertFramePrefixAndZeroPadding(disableFrame, 0x20, 0x86, 0x00);
    }

    [Fact]
    public void BuildGetSidetoneToggle_ReturnsExpected62ByteFrame()
    {
        var frame = Cloud3WiredPacketBuilder.BuildGetSidetoneToggle();
        AssertFramePrefixAndZeroPadding(frame, 0x20, 0x06, 0x00);
    }

    [Fact]
    public void BuildGetSidetoneLevel_ReturnsExpected62ByteFrame()
    {
        var frame = Cloud3WiredPacketBuilder.BuildGetSidetoneLevel();
        AssertFramePrefixAndZeroPadding(frame, 0x20, 0x05, 0x00);
    }

    [Fact]
    public void BuildGainInitAndSaveFrames_ReturnExactProtocolBytes()
    {
        var initFrame = Cloud3WiredPacketBuilder.BuildInitializeDefaultGain();
        AssertFramePrefixAndZeroPadding(initFrame, 0x20, 0x85, 0xF0);

        var saveFrame = Cloud3WiredPacketBuilder.BuildSaveDefaultGain();
        AssertFramePrefixAndZeroPadding(saveFrame, 0x20, 0x87, 0x01);
    }

    [Fact]
    public void CreateFeatureResponseBuffer_PrepopulatesReportIdAndZeroPads()
    {
        var buffer = Cloud3WiredPacketBuilder.CreateFeatureResponseBuffer();
        AssertFramePrefixAndZeroPadding(buffer, 0x20, 0x00, 0x00);
    }

    [Theory]
    [InlineData(int.MinValue, 0xC4)]
    [InlineData(-10, 0xC4)]
    [InlineData(0, 0xC4)]
    [InlineData(50, 0xDF)]
    [InlineData(100, 0xFA)]
    [InlineData(101, 0xFA)]
    [InlineData(int.MaxValue, 0xFA)]
    public void PercentToRawGain_AndBuildSetSidetoneLevel_ClampAndMapLinearly(int percent, byte expectedRaw)
    {
        Assert.Equal(expectedRaw, Cloud3WiredPacketBuilder.PercentToRawGain(percent));

        var frame = Cloud3WiredPacketBuilder.BuildSetSidetoneLevel(percent);
        AssertFramePrefixAndZeroPadding(frame, 0x20, 0x85, expectedRaw);
    }

    [Theory]
    [InlineData(0x00, 0xC4)]
    [InlineData(0xC3, 0xC4)]
    [InlineData(0xC4, 0xC4)]
    [InlineData(0xDF, 0xDF)]
    [InlineData(0xF0, 0xF0)]
    [InlineData(0xFA, 0xFA)]
    [InlineData(0xFB, 0xFA)]
    [InlineData(0xFF, 0xFA)]
    public void BuildSetSidetoneLevelRaw_ClampsRawGainToVerifiedRange(byte inputRaw, byte expectedRaw)
    {
        Assert.Equal(expectedRaw, Cloud3WiredPacketBuilder.ClampRawGain(inputRaw));

        var frame = Cloud3WiredPacketBuilder.BuildSetSidetoneLevelRaw(inputRaw);
        AssertFramePrefixAndZeroPadding(frame, 0x20, 0x85, expectedRaw);
    }

    [Theory]
    [InlineData(0x00, 0)]
    [InlineData(0xC3, 0)]
    [InlineData(0xC4, 0)]
    [InlineData(0xDF, 50)]
    [InlineData(0xFA, 100)]
    [InlineData(0xFB, 100)]
    [InlineData(0xFF, 100)]
    public void RawGainToPercent_ClampsAndMapsLinearly(byte rawGain, int expectedPercent)
    {
        Assert.Equal(expectedPercent, Cloud3WiredPacketBuilder.RawGainToPercent(rawGain));
    }

    [Theory]
    [InlineData(0xC3, false)]
    [InlineData(0xC4, true)]
    [InlineData(0xF0, true)]
    [InlineData(0xFA, true)]
    [InlineData(0xFB, false)]
    public void IsRawGainInRange_ValidatesInclusiveBounds(byte rawGain, bool expected)
    {
        Assert.Equal(expected, Cloud3WiredPacketBuilder.IsRawGainInRange(rawGain));
    }

    [Fact]
    public void PercentToRawGain_IsMonotonicAcrossFullPercentRange()
    {
        byte previous = Cloud3WiredPacketBuilder.PercentToRawGain(0);
        for (int p = 1; p <= 100; p++)
        {
            byte current = Cloud3WiredPacketBuilder.PercentToRawGain(p);
            Assert.True(current >= previous, $"Expected raw gain at {p}% ({current}) >= {previous}.");
            Assert.True(Cloud3WiredPacketBuilder.IsRawGainInRange(current));
            previous = current;
        }
    }

    [Fact]
    public void ParseResponseMethods_ReadBufferIndex2AndValidateHeader()
    {
        var offBuffer = Cloud3WiredPacketBuilder.CreateFeatureResponseBuffer();
        offBuffer[2] = 0x00;
        Assert.Equal(0x00, Cloud3WiredPacketBuilder.ParseResponseByte(offBuffer));
        Assert.False(Cloud3WiredPacketBuilder.ParseSidetoneToggleResponse(offBuffer));

        var onBuffer = Cloud3WiredPacketBuilder.CreateFeatureResponseBuffer();
        onBuffer[2] = 0x01;
        Assert.Equal(0x01, Cloud3WiredPacketBuilder.ParseResponseByte(onBuffer));
        Assert.True(Cloud3WiredPacketBuilder.ParseSidetoneToggleResponse(onBuffer));

        var outOfRangeGainBuffer = Cloud3WiredPacketBuilder.CreateFeatureResponseBuffer();
        outOfRangeGainBuffer[2] = 0x7F;
        Assert.Equal(0x7F, Cloud3WiredPacketBuilder.ParseSidetoneLevelRawResponse(outOfRangeGainBuffer));
        Assert.Equal(0, Cloud3WiredPacketBuilder.ParseSidetoneLevelPercentResponse(outOfRangeGainBuffer));

        var midGainBuffer = Cloud3WiredPacketBuilder.CreateFeatureResponseBuffer();
        midGainBuffer[2] = 0xDF;
        Assert.Equal(0xDF, Cloud3WiredPacketBuilder.ParseSidetoneLevelRawResponse(midGainBuffer));
        Assert.Equal(50, Cloud3WiredPacketBuilder.ParseSidetoneLevelPercentResponse(midGainBuffer));
    }

    [Fact]
    public void ParseResponseByte_RejectsInvalidLengthOrWrongReportId()
    {
        var shortBuffer = new byte[61];
        shortBuffer[0] = 0x20;
        Assert.Throws<ArgumentException>(() => Cloud3WiredPacketBuilder.ParseResponseByte(shortBuffer));

        var wrongReportId = new byte[Cloud3WiredPacketBuilder.ReportLength];
        wrongReportId[0] = 0x01;
        Assert.Throws<InvalidDataException>(() => Cloud3WiredPacketBuilder.ParseResponseByte(wrongReportId));
    }

    private static void AssertFramePrefixAndZeroPadding(
        byte[] frame,
        byte expectedByte0,
        byte expectedByte1,
        byte expectedByte2)
    {
        Assert.Equal(Cloud3WiredPacketBuilder.ReportLength, frame.Length);
        Assert.Equal(expectedByte0, frame[0]);
        Assert.Equal(expectedByte1, frame[1]);
        Assert.Equal(expectedByte2, frame[2]);

        for (int i = 3; i < frame.Length; i++)
        {
            Assert.Equal(0x00, frame[i]);
        }
    }
}
