using Ungenuity.Probe;

namespace Ungenuity.Tests;

public sealed class SidetoneProbeSafetyTests
{
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(6)]
    [InlineData(10)]
    public void TryValidateTestValue_Cloud3Wireless_AllowsZeroToTenWithoutAllowNegative(int value)
    {
        Assert.True(SidetoneProbeSafety.IsWriteProbingSupported(SidetoneProbeModel.Cloud3Wireless));

        bool ok = SidetoneProbeSafety.TryValidateTestValue(
            SidetoneProbeModel.Cloud3Wireless,
            value,
            allowNegative: false,
            out string? error);

        Assert.True(ok);
        Assert.Null(error);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(-6)]
    [InlineData(11)]
    [InlineData(255)]
    public void TryValidateTestValue_Cloud3Wireless_RejectsNegativeAndOutOfRangeWithoutAllowNegative(int value)
    {
        bool ok = SidetoneProbeSafety.TryValidateTestValue(
            SidetoneProbeModel.Cloud3Wireless,
            value,
            allowNegative: false,
            out string? error);

        Assert.False(ok);
        Assert.NotNull(error);
    }

    [Theory]
    [InlineData(-6, true)]
    [InlineData(-1, true)]
    [InlineData(0, true)]
    [InlineData(10, true)]
    [InlineData(-7, false)]
    [InlineData(11, false)]
    public void TryValidateTestValue_Cloud3Wireless_WithAllowNegativeEnforcesMinus6To10(int value, bool expectedValid)
    {
        bool ok = SidetoneProbeSafety.TryValidateTestValue(
            SidetoneProbeModel.Cloud3Wireless,
            value,
            allowNegative: true,
            out string? error);

        Assert.Equal(expectedValid, ok);
        if (expectedValid)
        {
            Assert.Null(error);
        }
        else
        {
            Assert.NotNull(error);
        }
    }

    [Theory]
    [InlineData(-12, true)]
    [InlineData(-6, true)]
    [InlineData(0, true)]
    [InlineData(6, true)]
    [InlineData(12, true)]
    [InlineData(-13, false)]
    [InlineData(13, false)]
    public void TryValidateTestValue_Cloud3SWireless_EnforcesMinus12To12(int value, bool expectedValid)
    {
        Assert.True(SidetoneProbeSafety.IsWriteProbingSupported(SidetoneProbeModel.Cloud3SWireless));

        bool ok = SidetoneProbeSafety.TryValidateTestValue(
            SidetoneProbeModel.Cloud3SWireless,
            value,
            allowNegative: false,
            out _);

        Assert.Equal(expectedValid, ok);
    }

    [Fact]
    public void GuidedAndOptionalSteps_MatchAllInOneProbeSweepForBothModels()
    {
        IReadOnlyList<int> c3wSteps = SidetoneProbeSafety.GetGuidedSteps(SidetoneProbeModel.Cloud3Wireless);
        Assert.Equal([0, 1, 2, 3, 4, 5, 6], c3wSteps);
        Assert.All(c3wSteps, v => Assert.True(v >= 0));
        Assert.Equal([-1, -2, -4, -5, -6], SidetoneProbeSafety.GetOptionalEdgeSteps(SidetoneProbeModel.Cloud3Wireless));

        IReadOnlyList<int> c3sSteps = SidetoneProbeSafety.GetGuidedSteps(SidetoneProbeModel.Cloud3SWireless);
        Assert.Equal([-6, -3, 0, 3, 6], c3sSteps);
        Assert.Equal([-7, 7], SidetoneProbeSafety.GetOptionalEdgeSteps(SidetoneProbeModel.Cloud3SWireless));
    }

    [Theory]
    [InlineData(-12, 0xF4)]
    [InlineData(-6, 0xFA)]
    [InlineData(-1, 0xFF)]
    [InlineData(0, 0x00)]
    [InlineData(6, 0x06)]
    [InlineData(12, 0x0C)]
    public void ToWireByte_EncodesSignedTwoComplementBytes(int value, byte expectedByte)
    {
        Assert.Equal(expectedByte, SidetoneProbeSafety.ToWireByte(value));
    }

    [Theory]
    [InlineData(null, null)]
    [InlineData("   ", null)]
    [InlineData("l", "louder")]
    [InlineData("L", "louder")]
    [InlineData("q", "quieter")]
    [InlineData("s", "same")]
    [InlineData("n", "no sidetone")]
    [InlineData("slightly louder", "slightly louder")]
    public void NormalizeAudibleNote_ExpandsShortcutsAndTrimsCustomNotes(string? input, string? expected)
    {
        Assert.Equal(expected, SidetoneProbeSafety.NormalizeAudibleNote(input));
    }

    [Fact]
    public void TryParseCommands_ParsesProbeAndTestFlagsAndEnforcesMutualExclusion()
    {
        Assert.True(Program.TryParseCommands(["--probe-sidetone"], out var probeCmds, out bool help1, out string? err1));
        Assert.False(help1);
        Assert.Null(err1);
        Assert.IsType<Program.ProbeCommand.ProbeSidetoneInteractive>(Assert.Single(probeCmds));

        Assert.True(Program.TryParseCommands(["--test-sidetone", "4"], out var testPosCmds, out _, out _));
        var singlePos = Assert.IsType<Program.ProbeCommand.TestSidetoneSingle>(Assert.Single(testPosCmds));
        Assert.Equal(4, singlePos.Value);
        Assert.False(singlePos.AllowNegative);

        Assert.True(Program.TryParseCommands(["--test-sidetone", "-3", "--allow-negative"], out var testNegCmds, out _, out _));
        var singleNeg = Assert.IsType<Program.ProbeCommand.TestSidetoneSingle>(Assert.Single(testNegCmds));
        Assert.Equal(-3, singleNeg.Value);
        Assert.True(singleNeg.AllowNegative);

        Assert.True(Program.TryParseCommands(["--allow-negative", "--test-sidetone", "-3"], out var testNegRevCmds, out _, out _));
        var singleNegRev = Assert.IsType<Program.ProbeCommand.TestSidetoneSingle>(Assert.Single(testNegRevCmds));
        Assert.Equal(-3, singleNegRev.Value);
        Assert.True(singleNegRev.AllowNegative);

        Assert.False(Program.TryParseCommands(["--dump", "--probe-sidetone"], out _, out _, out _));
        Assert.False(Program.TryParseCommands(["--dump", "--test-sidetone", "2"], out _, out _, out _));
        Assert.False(Program.TryParseCommands(["--probe-sidetone", "--test-sidetone", "2"], out _, out _, out _));
        Assert.False(Program.TryParseCommands(["--allow-negative"], out _, out _, out _));
        Assert.False(Program.TryParseCommands(["--probe-sidetone", "--allow-negative"], out _, out _, out _));
    }
}
