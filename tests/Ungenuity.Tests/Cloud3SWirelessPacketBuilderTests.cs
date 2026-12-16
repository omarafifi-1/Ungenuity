using Ungenuity.Core.Models;
using Ungenuity.Hardware.Hid.Protocols;

namespace Ungenuity.Tests;

public sealed class Cloud3SWirelessPacketBuilderTests
{
    [Fact]
    public void BuildGetPackets_HaveReportId0x0CHeaderAndRwGet()
    {
        foreach (int len in new[] { 64, 65 })
        {
            byte[] link = Cloud3SWirelessPacketBuilder.BuildGetLinkStatus(len);
            byte[] bat = Cloud3SWirelessPacketBuilder.BuildGetBattery(len);
            byte[] chg = Cloud3SWirelessPacketBuilder.BuildGetCharging(len);
            byte[] st = Cloud3SWirelessPacketBuilder.BuildGetSidetoneEnabled(len);
            byte[] autoOff = Cloud3SWirelessPacketBuilder.BuildGetAutoPowerOff(len);
            byte[] voice = Cloud3SWirelessPacketBuilder.BuildGetVoicePrompts(len);
            byte[] mute = Cloud3SWirelessPacketBuilder.BuildGetMicMute(len);

            Assert.All([link, bat, chg, st, autoOff, voice, mute], p =>
            {
                Assert.Equal(len, p.Length);
                Assert.Equal(0x0C, p[0]);
                Assert.Equal(0x02, p[1]);
                Assert.Equal(0x03, p[2]);
                Assert.Equal(0x01, p[3]); // RW_GET
                Assert.Equal(0x00, p[4]);
            });

            Assert.Equal(0x02, link[5]);
            Assert.Equal(0x06, bat[5]);
            Assert.Equal(0x48, chg[5]);
            Assert.Equal(0x16, st[5]);
            Assert.Equal(0x4B, autoOff[5]);
            Assert.Equal(0x14, voice[5]);
            Assert.Equal(0x04, mute[5]);
        }
    }

    [Fact]
    public void AutoPowerOff_EncodesAndDecodesBigEndianSecondsWithSafeBounds()
    {
        // 0 min = 0x0000 (Never)
        byte[] neverPkt = Cloud3SWirelessPacketBuilder.BuildSetAutoPowerOff(-5);
        Assert.Equal([0x0C, 0x02, 0x03, 0x00, 0x00, 0x4A, 0x00, 0x00], neverPkt[..8]);

        // 10 min = 600 s = 0x0258
        byte[] pkt10 = Cloud3SWirelessPacketBuilder.BuildSetAutoPowerOff(10);
        Assert.Equal([0x0C, 0x02, 0x03, 0x00, 0x00, 0x4A, 0x02, 0x58], pkt10[..8]);

        // 20 min = 1200 s = 0x04B0
        byte[] pkt20 = Cloud3SWirelessPacketBuilder.BuildSetAutoPowerOff(20);
        Assert.Equal([0x0C, 0x02, 0x03, 0x00, 0x00, 0x4A, 0x04, 0xB0], pkt20[..8]);

        // 30 min = 1800 s = 0x0708
        byte[] pkt30 = Cloud3SWirelessPacketBuilder.BuildSetAutoPowerOff(30);
        Assert.Equal([0x0C, 0x02, 0x03, 0x00, 0x00, 0x4A, 0x07, 0x08], pkt30[..8]);

        // Clamped max 1092 min = 65520 s = 0xFFF0 (never overflows ushort)
        byte[] pktMax = Cloud3SWirelessPacketBuilder.BuildSetAutoPowerOff(5000);
        Assert.Equal([0x0C, 0x02, 0x03, 0x00, 0x00, 0x4A, 0xFF, 0xF0], pktMax[..8]);

        // Parse GET 0x4B reply
        byte[] reply30 = [0x0C, 0x02, 0x03, 0x01, 0x00, 0x4B, 0x07, 0x08, 0x00, 0x00];
        Assert.True(Cloud3SWirelessPacketBuilder.TryParseAutoPowerOffMinutes(reply30, out int mins));
        Assert.Equal(30, mins);

        // Parse 0xFFFF standby sentinel -> false
        byte[] replyOff = [0x0C, 0x02, 0x03, 0x01, 0x00, 0x4B, 0xFF, 0xFF, 0x00, 0x00];
        Assert.False(Cloud3SWirelessPacketBuilder.TryParseAutoPowerOffMinutes(replyOff, out _));
    }

    [Fact]
    public void BuildSetEqProfile_ClampsToPlusMinus8DbEncodesBigEndianCentiDbAndSetsDepopOnLastBandOnly()
    {
        var bands = new[]
        {
            new EqBand(32, 12.0),    // clamped to +8.0 dB = 800 = 0x0320
            new EqBand(64, -12.0),   // clamped to -8.0 dB = -800 = 0xFCE0
            new EqBand(125, 6.0),    // +600 = 0x0258
            new EqBand(250, -2.5),   // -250 = 0xFF06
            new EqBand(500, 0.0),
            new EqBand(1000, 1.5),   // +150 = 0x0096
            new EqBand(2000, -1.5),  // -150 = 0xFF6A
            new EqBand(4000, 3.25),  // +325 = 0x0145
            new EqBand(8000, -3.25), // -325 = 0xFEBB
            new EqBand(16000, 4.0),  // +400 = 0x0190 (depop = 0x01)
        };

        var profile = new EqProfile("Test", PreampDb: 0.0, Bands: bands);
        IReadOnlyList<byte[]> packets = Cloud3SWirelessPacketBuilder.BuildSetEqProfile(profile);

        Assert.Equal(10, packets.Count);

        // Band 0: +8.0 dB clamped, depop = 0
        Assert.Equal([0x0C, 0x02, 0x03, 0x00, 0x00, 0x5F, 0x00, 0x03, 0x20, 0x00], packets[0][..10]);
        // Band 1: -8.0 dB clamped, depop = 0
        Assert.Equal([0x0C, 0x02, 0x03, 0x00, 0x00, 0x5F, 0x01, 0xFC, 0xE0, 0x00], packets[1][..10]);
        // Band 2: +6.0 dB
        Assert.Equal([0x0C, 0x02, 0x03, 0x00, 0x00, 0x5F, 0x02, 0x02, 0x58, 0x00], packets[2][..10]);
        // Band 3: -2.5 dB
        Assert.Equal([0x0C, 0x02, 0x03, 0x00, 0x00, 0x5F, 0x03, 0xFF, 0x06, 0x00], packets[3][..10]);
        // Band 9: +4.0 dB, depop = 1
        Assert.Equal([0x0C, 0x02, 0x03, 0x00, 0x00, 0x5F, 0x09, 0x01, 0x90, 0x01], packets[9][..10]);
    }

    [Fact]
    public void Parsers_Treat0xFFAsStandbySentinelAndParse0x0DAnd0x05Notifications()
    {
        // Link reply: 0x02 = connected, 0x00 = standby, 0xFF = sentinel
        Assert.True(Cloud3SWirelessPacketBuilder.TryParseLinkStatus([0x0C, 0x02, 0x03, 0x01, 0x00, 0x02, 0x02], out bool linkOn, out bool s0));
        Assert.True(linkOn);
        Assert.False(s0);

        Assert.False(Cloud3SWirelessPacketBuilder.TryParseLinkStatus([0x0C, 0x02, 0x03, 0x01, 0x00, 0x02, 0xFF], out bool linkSentinel, out bool s1));
        Assert.False(linkSentinel);
        Assert.True(s1);

        // Battery 0xFF sentinel -> false
        Assert.False(Cloud3SWirelessPacketBuilder.TryParseBatteryPercent([0x0C, 0x02, 0x03, 0x01, 0x00, 0x06, 0xFF], out _));

        // 0x0D notifications: battery(1), mic(3), sidetone(5), charging(10), link(12)
        Assert.True(Cloud3SWirelessPacketBuilder.TryParseNotification([0x0D, 0x02, 0x03, 0x00, 1, 76], out var bat));
        Assert.Equal(Cloud3SWirelessPacketBuilder.Cloud3SEventKind.Battery, bat.Kind);
        Assert.Equal(76, bat.IntValue);

        Assert.True(Cloud3SWirelessPacketBuilder.TryParseNotification([0x0D, 0x02, 0x03, 0x00, 3, 1], out var mic));
        Assert.Equal(Cloud3SWirelessPacketBuilder.Cloud3SEventKind.MicMute, mic.Kind);
        Assert.True(mic.BoolValue);

        Assert.True(Cloud3SWirelessPacketBuilder.TryParseNotification([0x0D, 0x02, 0x03, 0x00, 10, 1], out var chg));
        Assert.Equal(Cloud3SWirelessPacketBuilder.Cloud3SEventKind.Charging, chg.Kind);
        Assert.True(chg.BoolValue);

        Assert.True(Cloud3SWirelessPacketBuilder.TryParseNotification([0x0D, 0x02, 0x03, 0x00, 12, 1], out var lnk));
        Assert.Equal(Cloud3SWirelessPacketBuilder.Cloud3SEventKind.HeadsetLink, lnk.Kind);
        Assert.True(lnk.BoolValue);

        // 0x05 telephony mic mute fallback
        Assert.True(Cloud3SWirelessPacketBuilder.TryParseNotification([0x05, 0x02], out var telMuted));
        Assert.Equal(Cloud3SWirelessPacketBuilder.Cloud3SEventKind.MicMute, telMuted.Kind);
        Assert.True(telMuted.BoolValue);

        Assert.True(Cloud3SWirelessPacketBuilder.TryParseNotification([0x05, 0x00], out var telUnmuted));
        Assert.False(telUnmuted.BoolValue);
    }

    [Fact]
    public void SidetoneLevel_MapsClampsAndRoundTripsAll13SignedDbSteps()
    {
        // Anchors: 0% -> -6 (0xFA), 50% -> 0 (0x00), 100% -> +6 (0x06)
        Assert.Equal((sbyte)-6, Cloud3SWirelessPacketBuilder.PercentToSidetoneLevelDb(-20));
        Assert.Equal((sbyte)-6, Cloud3SWirelessPacketBuilder.PercentToSidetoneLevelDb(0));
        Assert.Equal((sbyte)-3, Cloud3SWirelessPacketBuilder.PercentToSidetoneLevelDb(25));
        Assert.Equal((sbyte)0, Cloud3SWirelessPacketBuilder.PercentToSidetoneLevelDb(50));
        Assert.Equal((sbyte)3, Cloud3SWirelessPacketBuilder.PercentToSidetoneLevelDb(75));
        Assert.Equal((sbyte)6, Cloud3SWirelessPacketBuilder.PercentToSidetoneLevelDb(100));
        Assert.Equal((sbyte)6, Cloud3SWirelessPacketBuilder.PercentToSidetoneLevelDb(150));

        Assert.Equal((byte)0xFA, Cloud3SWirelessPacketBuilder.PercentToSidetoneLevelByte(0));
        Assert.Equal((byte)0x00, Cloud3SWirelessPacketBuilder.PercentToSidetoneLevelByte(50));
        Assert.Equal((byte)0x06, Cloud3SWirelessPacketBuilder.PercentToSidetoneLevelByte(100));

        // All 13 signed dB steps (-6..+6) round-trip cleanly through percent
        for (sbyte db = -6; db <= 6; db++)
        {
            int pct = Cloud3SWirelessPacketBuilder.SidetoneLevelDbToPercent(db);
            Assert.InRange(pct, 0, 100);
            Assert.Equal(db, Cloud3SWirelessPacketBuilder.PercentToSidetoneLevelDb(pct));
        }

        // Exact SET 0x44 framing across 64 and 65 byte report lengths
        foreach (int len in new[] { 64, 65 })
        {
            byte[] minPkt = Cloud3SWirelessPacketBuilder.BuildSetSidetoneLevel(0, len);
            byte[] midPkt = Cloud3SWirelessPacketBuilder.BuildSetSidetoneLevel(50, len);
            byte[] maxPkt = Cloud3SWirelessPacketBuilder.BuildSetSidetoneLevel(100, len);

            Assert.Equal(len, minPkt.Length);
            Assert.Equal([0x0C, 0x02, 0x03, 0x00, 0x00, 0x44, 0xFA], minPkt[..7]);
            Assert.Equal([0x0C, 0x02, 0x03, 0x00, 0x00, 0x44, 0x00], midPkt[..7]);
            Assert.Equal([0x0C, 0x02, 0x03, 0x00, 0x00, 0x44, 0x06], maxPkt[..7]);
        }

        // GET 0x45 parsing handles 0xFF as -1 dB (42%) while flagging ambiguity
        Assert.True(Cloud3SWirelessPacketBuilder.TryParseSidetoneLevelSignedByte(
            [0x0C, 0x02, 0x03, 0x01, 0x00, 0x45, 0xFF],
            out sbyte minusOneDb,
            out bool ambiguous));
        Assert.Equal((sbyte)-1, minusOneDb);
        Assert.True(ambiguous);
        Assert.True(Cloud3SWirelessPacketBuilder.TryParseSidetoneLevelPercent(
            [0x0C, 0x02, 0x03, 0x01, 0x00, 0x45, 0xFF],
            out int minusOnePct));
        Assert.Equal(42, minusOnePct);

        Assert.True(Cloud3SWirelessPacketBuilder.TryParseSidetoneLevelSignedByte(
            [0x0C, 0x02, 0x03, 0x01, 0x00, 0x45, 0xFA],
            out sbyte minDb,
            out bool minAmbiguous));
        Assert.Equal((sbyte)-6, minDb);
        Assert.False(minAmbiguous);

        Assert.False(Cloud3SWirelessPacketBuilder.TryParseSidetoneLevelSignedByte(
            [0x0C, 0x02, 0x03, 0x01, 0x00, 0x16, 0x01],
            out _));
    }
}
