namespace dGPU2iGPU.Core;

/// <summary>
/// A parsed hotkey such as "Ctrl+Shift+G". At least one modifier is required so the
/// hotkey never swallows a bare letter or function key system-wide.
/// </summary>
public readonly record struct HotkeySpec(bool Ctrl, bool Alt, bool Shift, bool Win, string Key)
{
    private static readonly HashSet<string> NamedKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        "Space", "Escape", "Tab", "Enter", "Backspace", "Delete",
        "Home", "End", "PageUp", "PageDown", "Left", "Right", "Up", "Down",
    };

    public static HotkeySpec Default => new(Ctrl: true, Alt: false, Shift: true, Win: false, Key: "G");

    public static bool TryParse(string? text, out HotkeySpec spec)
    {
        spec = default;
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        var parts = text.Split('+', StringSplitOptions.TrimEntries);
        if (parts.Length < 2)
        {
            return false;
        }

        var ctrl = false;
        var alt = false;
        var shift = false;
        var win = false;
        string? key = null;

        foreach (var part in parts)
        {
            switch (part.ToLowerInvariant())
            {
                case "ctrl":
                case "control":
                    if (ctrl) return false;
                    ctrl = true;
                    break;
                case "alt":
                    if (alt) return false;
                    alt = true;
                    break;
                case "shift":
                    if (shift) return false;
                    shift = true;
                    break;
                case "win":
                case "windows":
                case "meta":
                    if (win) return false;
                    win = true;
                    break;
                default:
                    if (key is not null || !TryNormalizeKey(part, out key))
                    {
                        return false;
                    }
                    break;
            }
        }

        if (key is null || !(ctrl || alt || shift || win))
        {
            return false;
        }

        spec = new HotkeySpec(ctrl, alt, shift, win, key);
        return true;
    }

    private static bool TryNormalizeKey(string part, out string key)
    {
        key = "";
        if (part.Length == 1 && char.IsLetterOrDigit(part[0]))
        {
            key = char.ToUpperInvariant(part[0]).ToString();
            return true;
        }

        if (part.Length is 2 or 3
            && (part[0] == 'F' || part[0] == 'f')
            && int.TryParse(part[1..], out var n)
            && n is >= 1 and <= 12)
        {
            key = $"F{n}";
            return true;
        }

        foreach (var named in NamedKeys)
        {
            if (string.Equals(part, named, StringComparison.OrdinalIgnoreCase))
            {
                key = named;
                return true;
            }
        }

        return false;
    }

    public static HotkeySpec Parse(string? text) =>
        TryParse(text, out var spec)
            ? spec
            : throw new FormatException(
                $"Invalid hotkey '{text}'. Use modifiers plus one key, for example 'Ctrl+Shift+G'.");

    public override string ToString()
    {
        var parts = new List<string>(5);
        if (Ctrl) parts.Add("Ctrl");
        if (Alt) parts.Add("Alt");
        if (Shift) parts.Add("Shift");
        if (Win) parts.Add("Win");
        parts.Add(Key);
        return string.Join("+", parts);
    }
}
