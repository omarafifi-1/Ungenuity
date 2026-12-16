using Ungenuity.Hardware.Hid.Protocols;

namespace Ungenuity.Tests;

public sealed class Cloud3WirelessPacketBuilderTests
{
    [Fact]
    public void BuildGetPackets_HaveReportId0x66AndCorrectCommandBytesAcrossReportLengths()
    {
        foreach (int len in new[] { 62, 64, 65 })
        {
            byte[] link = Cloud3WirelessPacketBuilder.BuildGetWirelessStatus(len);
            byte[] bat = Cloud3WirelessPacketBuilder.BuildGetBattery(len);
            byte[] chg = Cloud3WirelessPacketBuilder.BuildGetCharging(len);
            byte[] st = Cloud3WirelessPacketBuilder.BuildGetSidetoneEnabled(len);
            byte[] autoOff = Cloud3WirelessPacketBuilder.BuildGetAutoPowerOff(len);
            byte[] mute = Cloud3WirelessPacketBuilder.BuildGetMicMute(len);

            Assert.All([link, bat, chg, st, autoOff, mute], p =>
            {
                Assert.Equal(len, p.Length);
                Assert.Equal(0x66, p[0]);
                Assert.All(p[2..], b => Assert.Equal(0, b));
            });

            Assert.Equal(0x82, link[1]);
            Assert.Equal(0x89, bat[1]);
            Assert.Equal(0x8A, chg[1]);
            Assert.Equal(0x84, st[1]);
            Assert.Equal(0x85, autoOff[1]);
            Assert.Equal(0x86, mute[1]);
        }
    }

    [Fact]
    public void BuildSetPackets_EncodeSidetoneAndClampedAutoPowerOffMinutes()
    {
        byte[] stOn = Cloud3WirelessPacketBuilder.BuildSetSidetoneEnabled(true);
        byte[] stOff = Cloud3WirelessPacketBuilder.BuildSetSidetoneEnabled(false);
        Assert.Equal([0x66, 0x01, 0x01], stOn[..3]);
        Assert.Equal([0x66, 0x01, 0x00], stOff[..3]);

        byte[] offNever = Cloud3WirelessPacketBuilder.BuildSetAutoPowerOff(-10);
        byte[] off20 = Cloud3WirelessPacketBuilder.BuildSetAutoPowerOff(20);
        byte[] offMax = Cloud3WirelessPacketBuilder.BuildSetAutoPowerOff(999);
        Assert.Equal([0x66, 0x02, 0x00], offNever[..3]);
        Assert.Equal([0x66, 0x02, 20], off20[..3]);
        Assert.Equal([0x66, 0x02, 0xFF], offMax[..3]);
    }

    [Fact]
    public void TryParseBatteryPercent_HandlesValidInvalidAndZeroStateFramesAcrossLengths()
    {
        // Valid GET 0x89 reply (62 bytes)
        var validGet = new byte[62];
        validGet[0] = 0x66;
        validGet[1] = 0x89;
        validGet[2] = 0x01;
        validGet[3] = 0x00;
        validGet[4] = 87;
        Assert.True(Cloud3WirelessPacketBuilder.TryParseBatteryPercent(validGet, out int pct1));
        Assert.Equal(87, pct1);

        // Valid async 0x0D event (65 bytes)
        var validAsync = new byte[65];
        validAsync[0] = 0x66;
        validAsync[1] = 0x0D;
        validAsync[2] = 0x00;
        validAsync[3] = 0x01;
        validAsync[4] = 42;
        Assert.True(Cloud3WirelessPacketBuilder.TryParseBatteryPercent(validAsync, out int pct2));
        Assert.Equal(42, pct2);

        // Standby / invalid when state1 == 0 && state2 == 0
        var standbyZeros = new byte[62];
        standbyZeros[0] = 0x66;
        standbyZeros[1] = 0x89;
        standbyZeros[4] = 87;
        Assert.False(Cloud3WirelessPacketBuilder.TryParseBatteryPercent(standbyZeros, out _));

        // Invalid when > 100 (e.g. 0xFF)
        var over100 = new byte[62];
        over100[0] = 0x66;
        over100[1] = 0x89;
        over100[2] = 0x01;
        over100[4] = 0xFF;
        Assert.False(Cloud3WirelessPacketBuilder.TryParseBatteryPercent(over100, out _));
    }

    [Fact]
    public void TryParseChargingStatusAndUnsolicitedEvents_ParseAllVerifiedOpcodes()
    {
        Assert.True(Cloud3WirelessPacketBuilder.TryParseChargingStatus([0x66, 0x8A, 0x00, 0x00, 0x00], out bool chg0, out byte r0));
        Assert.False(chg0);
        Assert.Equal(0, r0);

        Assert.True(Cloud3WirelessPacketBuilder.TryParseChargingStatus([0x66, 0x0C, 0x01, 0x00, 0x00], out bool chg1, out byte r1));
        Assert.True(chg1);
        Assert.Equal(1, r1);

        Assert.True(Cloud3WirelessPacketBuilder.TryParseChargingStatus([0x66, 0x8A, 0x02, 0x00, 0x00], out bool chg2, out byte r2));
        Assert.False(chg2); // 2 = fully charged (not actively charging)
        Assert.Equal(2, r2);

        Assert.True(Cloud3WirelessPacketBuilder.TryParseUnsolicitedEvent([0x66, 0x0B, 0x01, 0x00, 0x00], out var linkOn));
        Assert.Equal(Cloud3WirelessPacketBuilder.WirelessEventKind.WirelessStatus, linkOn.Kind);
        Assert.True(linkOn.BoolValue);

        Assert.True(Cloud3WirelessPacketBuilder.TryParseUnsolicitedEvent([0x66, 0x0A, 0x01, 0x00, 0x00], out var muted));
        Assert.Equal(Cloud3WirelessPacketBuilder.WirelessEventKind.MicMute, muted.Kind);
        Assert.True(muted.BoolValue);
    }

    [Fact]
    public void SidetoneVolumeProbeHelpers_Build0x05AndParse0x88Frames()
    {
        byte[] setPkt = Cloud3WirelessPacketBuilder.BuildSetSidetoneVolumeRaw(0x04, 64);
        Assert.Equal(64, setPkt.Length);
        Assert.Equal([0x66, 0x05, 0x04], setPkt[..3]);

        Assert.True(Cloud3WirelessPacketBuilder.TryParseSidetoneVolume([0x66, 0x88, 0x04], out byte vol));
        Assert.Equal(0x04, vol);

        Assert.False(Cloud3WirelessPacketBuilder.TryParseSidetoneVolume([0x66, 0x84, 0x01], out _));
    }

    [Fact]
    public void SidetoneVolume_ClampsMapsAndRoundTripsAll6Steps()
    {
        Assert.Equal((byte)0, Cloud3WirelessPacketBuilder.PercentToSidetoneVolume(-20));
        Assert.Equal((byte)0, Cloud3WirelessPacketBuilder.PercentToSidetoneVolume(0));
        Assert.Equal((byte)1, Cloud3WirelessPacketBuilder.PercentToSidetoneVolume(20));
        Assert.Equal((byte)2, Cloud3WirelessPacketBuilder.PercentToSidetoneVolume(40));
        Assert.Equal((byte)3, Cloud3WirelessPacketBuilder.PercentToSidetoneVolume(60));
        Assert.Equal((byte)4, Cloud3WirelessPacketBuilder.PercentToSidetoneVolume(80));
        Assert.Equal((byte)5, Cloud3WirelessPacketBuilder.PercentToSidetoneVolume(100));
        Assert.Equal((byte)5, Cloud3WirelessPacketBuilder.PercentToSidetoneVolume(150));

        for (byte step = 0; step <= 5; step++)
        {
            int pct = Cloud3WirelessPacketBuilder.SidetoneVolumeToPercent(step);
            Assert.InRange(pct, 0, 100);
            Assert.Equal(step, Cloud3WirelessPacketBuilder.PercentToSidetoneVolume(pct));
        }

        Assert.Equal(100, Cloud3WirelessPacketBuilder.SidetoneVolumeToPercent(0x06));
        Assert.Equal(100, Cloud3WirelessPacketBuilder.SidetoneVolumeToPercent(0xFF));

        foreach (int len in new[] { 62, 64, 65 })
        {
            byte[] minPkt = Cloud3WirelessPacketBuilder.BuildSetSidetoneVolume(0, len);
            byte[] midPkt = Cloud3WirelessPacketBuilder.BuildSetSidetoneVolume(60, len);
            byte[] maxPkt = Cloud3WirelessPacketBuilder.BuildSetSidetoneVolume(100, len);

            Assert.Equal(len, minPkt.Length);
            Assert.Equal([0x66, 0x05, 0x00], minPkt[..3]);
            Assert.Equal([0x66, 0x05, 0x03], midPkt[..3]);
            Assert.Equal([0x66, 0x05, 0x05], maxPkt[..3]);
        }
    }
}
