using System.Globalization;

namespace dGPU2iGPU.Core;

/// <summary>
/// A monitor input select value for DDC/CI VCP feature 0x60 (Input Select).
/// Values are the raw VCP values monitors expect, e.g. HDMI1 = 0x11, DP1 = 0x0F.
/// </summary>
public readonly struct DdcInput : IEquatable<DdcInput>
{
    /// <summary>Raw VCP value sent to the monitor.</summary>
    public byte Value { get; }

    public DdcInput(byte value)
    {
        Value = value;
    }

    // Well-known inputs. Values follow the MCCS spec; USB-C = 0x1B on many monitors.
    public static DdcInput Vga => new(0x01);
    public static DdcInput Dvi1 => new(0x03);
    public static DdcInput Dvi2 => new(0x04);
    public static DdcInput Dp1 => new(0x0F);
    public static DdcInput Dp2 => new(0x10);
    public static DdcInput Hdmi1 => new(0x11);
    public static DdcInput Hdmi2 => new(0x12);
    public static DdcInput Hdmi3 => new(0x13);
    public static DdcInput Hdmi4 => new(0x14);
    public static DdcInput UsbC => new(0x1B);

    private static readonly Dictionary<string, DdcInput> Names = new(StringComparer.OrdinalIgnoreCase)
    {
        ["vga"] = Vga,
        ["dvi1"] = Dvi1,
        ["dvi2"] = Dvi2,
        ["dp1"] = Dp1,
        ["displayport1"] = Dp1,
        ["dp2"] = Dp2,
        ["displayport2"] = Dp2,
        ["hdmi1"] = Hdmi1,
        ["hdmi2"] = Hdmi2,
        ["hdmi3"] = Hdmi3,
        ["hdmi4"] = Hdmi4,
        ["usbc"] = UsbC,
        ["typec"] = UsbC,
    };

    /// <summary>
    /// Parses an input name ("HDMI1", "DP-2", "DisplayPort1", "USB-C") or a raw hex
    /// value ("0x11", or bare hex like "0F"). Bare values without a 0x prefix are
    /// read as hex, matching how monitor OSD codes are usually listed. A bare port
    /// name without a number ("HDMI", "DP") is ambiguous and rejected.
    /// </summary>
    public static bool TryParse(string? text, out DdcInput input)
    {
        input = default;
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        var trimmed = text.Trim();

        // Raw hex such as "0x11" or bare "0F" / "11".
        var hexCandidate = trimmed.StartsWith("0x", StringComparison.OrdinalIgnoreCase)
            ? trimmed[2..]
            : trimmed;
        if (IsHexValue(hexCandidate) && (trimmed.StartsWith("0x", StringComparison.OrdinalIgnoreCase)
            || (hexCandidate.Length <= 2 && hexCandidate.All(Uri.IsHexDigit) && hexCandidate.Any(char.IsLetter))))
        {
            // Bare values need at least one hex letter (A-F) so plain decimals like
            // "12" are not silently read as hex; use the 0x prefix for purely
            // numeric hex values such as "0x11".
            if (byte.TryParse(hexCandidate, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var raw)
                && raw != 0)
            {
                input = new DdcInput(raw);
                return true;
            }

            return false;
        }

        var normalized = trimmed.Replace("-", "").Replace("_", "").Replace(" ", "");
        if (Names.TryGetValue(normalized, out var named))
        {
            input = named;
            return true;
        }

        return false;
    }

    private static bool IsHexValue(string text) =>
        text.Length is >= 1 and <= 2 && text.All(Uri.IsHexDigit);

    public static DdcInput Parse(string? text) =>
        TryParse(text, out var input)
            ? input
            : throw new FormatException(
                $"Unknown monitor input '{text}'. Use a name like HDMI1, HDMI2, DP1, DP2, " +
                "USB-C, or a raw hex value like 0x11.");

    /// <summary>Canonical name when the value is a well-known input, else "0xNN".</summary>
    public override string ToString()
    {
        foreach (var (name, value) in Names)
        {
            if (value.Value == Value && !name.StartsWith("displayport", StringComparison.OrdinalIgnoreCase)
                && name != "typec")
            {
                return name.ToUpperInvariant().Replace("USB", "USB-");
            }
        }

        return $"0x{Value:X2}";
    }

    public bool Equals(DdcInput other) => Value == other.Value;

    public override bool Equals(object? obj) => obj is DdcInput other && Equals(other);

    public override int GetHashCode() => Value.GetHashCode();

    public static bool operator ==(DdcInput left, DdcInput right) => left.Equals(right);

    public static bool operator !=(DdcInput left, DdcInput right) => !left.Equals(right);

    public static implicit operator DdcInput(byte value) => new(value);
}
