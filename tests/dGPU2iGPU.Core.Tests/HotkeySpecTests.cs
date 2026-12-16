using dGPU2iGPU.Core;

namespace dGPU2iGPU.Core.Tests;

public class HotkeySpecTests
{
    [Fact]
    public void Default_IsCtrlAltG()
    {
        Assert.Equal("Ctrl+Shift+G", HotkeySpec.Default.ToString());
    }

    [Theory]
    [InlineData("Ctrl+Alt+G", true, true, false, false, "G")]
    [InlineData("ctrl+shift+f5", true, false, true, false, "F5")]
    [InlineData("Alt+F4", false, true, false, false, "F4")]
    [InlineData("Win+Space", false, false, false, true, "Space")]
    [InlineData("Control+Alt+9", true, true, false, false, "9")]
    public void Parse_Valid(string text, bool ctrl, bool alt, bool shift, bool win, string key)
    {
        Assert.True(HotkeySpec.TryParse(text, out var spec));
        Assert.Equal(ctrl, spec.Ctrl);
        Assert.Equal(alt, spec.Alt);
        Assert.Equal(shift, spec.Shift);
        Assert.Equal(win, spec.Win);
        Assert.Equal(key, spec.Key);
    }

    [Theory]
    [InlineData("Ctrl+Alt+G", "Ctrl+Alt+G")]
    [InlineData("ctrl+shift+f5", "Ctrl+Shift+F5")]
    [InlineData("alt+f4", "Alt+F4")]
    [InlineData("WIN+space", "Win+Space")]
    public void ToString_IsCanonical(string text, string expected)
    {
        Assert.Equal(expected, HotkeySpec.Parse(text).ToString());
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("G")]
    [InlineData("Ctrl")]
    [InlineData("Ctrl+Alt")]
    [InlineData("Ctrl+Ctrl+G")]
    [InlineData("Ctrl+Banana")]
    [InlineData("Ctrl+Alt+F13")]
    [InlineData("Ctrl++G")]
    public void TryParse_Invalid(string? text)
    {
        Assert.False(HotkeySpec.TryParse(text, out _));
    }

    [Fact]
    public void Parse_InvalidThrowsFormatException()
    {
        Assert.Throws<FormatException>(() => HotkeySpec.Parse("G"));
    }
}
