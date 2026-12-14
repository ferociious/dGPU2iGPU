using dGPU2iGPU.Core;

namespace dGPU2iGPU.Core.Tests;

public class DdcInputTests
{
    [Theory]
    [InlineData("HDMI1", 0x11)]
    [InlineData("hdmi2", 0x12)]
    [InlineData("HDMI-3", 0x13)]
    [InlineData("hdmi_4", 0x14)]
    [InlineData("DP1", 0x0F)]
    [InlineData("dp2", 0x10)]
    [InlineData("DisplayPort1", 0x0F)]
    [InlineData("display port 2", 0x10)]
    [InlineData("VGA", 0x01)]
    [InlineData("DVI1", 0x03)]
    [InlineData("DVI2", 0x04)]
    [InlineData("USB-C", 0x1B)]
    [InlineData("usbc", 0x1B)]
    [InlineData("Type-C", 0x1B)]
    [InlineData("0x11", 0x11)]
    [InlineData("0X0F", 0x0F)]
    [InlineData("0F", 0x0F)]
    [InlineData("1A", 0x1A)]
    [InlineData("  HDMI2  ", 0x12)]
    public void Parse_ValidInputs(string text, byte expected)
    {
        Assert.True(DdcInput.TryParse(text, out var input));
        Assert.Equal(expected, input.Value);
        Assert.Equal(new DdcInput(expected), DdcInput.Parse(text));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("HDMI")]
    [InlineData("DP")]
    [InlineData("HDMI9")]
    [InlineData("11")]
    [InlineData("0x00")]
    [InlineData("0xGG")]
    [InlineData("0x123")]
    [InlineData("banana")]
    public void TryParse_InvalidInputs(string? text)
    {
        Assert.False(DdcInput.TryParse(text, out _));
    }

    [Fact]
    public void Parse_InvalidThrowsFormatException()
    {
        Assert.Throws<FormatException>(() => DdcInput.Parse("banana"));
    }

    [Theory]
    [InlineData("HDMI1", "HDMI1")]
    [InlineData("0x12", "HDMI2")]
    [InlineData("DP1", "DP1")]
    [InlineData("DP2", "DP2")]
    [InlineData("USB-C", "USB-C")]
    [InlineData("0x42", "0x42")]
    public void ToString_UsesCanonicalNameOrHex(string parsed, string expected)
    {
        Assert.Equal(expected, DdcInput.Parse(parsed).ToString());
    }

    [Fact]
    public void Equality_ByValue()
    {
        Assert.Equal(DdcInput.Hdmi1, DdcInput.Parse("hdmi1"));
        Assert.NotEqual(DdcInput.Hdmi1, DdcInput.Hdmi2);
        Assert.Equal(DdcInput.Hdmi1.GetHashCode(), DdcInput.Parse("0x11").GetHashCode());
        Assert.True(DdcInput.Hdmi1 == new DdcInput(0x11));
    }
}
