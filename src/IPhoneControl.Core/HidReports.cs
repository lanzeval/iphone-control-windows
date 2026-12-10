namespace IPhoneControl.Core;

public readonly record struct HidKey(byte Modifier, byte Key)
{
    public byte Usage => Key;
}

/// <summary>HID payloads omit report IDs: the GATT Report Reference identifies them.</summary>
public static class HidReports
{
    public const int KeyboardLength = 8;
    public const int MouseLength = 6;

    public static byte[] Keyboard(byte modifiers, params byte[] usages)
    {
        if (usages.Length > 6) throw new ArgumentOutOfRangeException(nameof(usages), "At most six keys may be held.");
        if (usages.Any(key => key > 0x65)) throw new ArgumentOutOfRangeException(nameof(usages), "Key is outside the advertised keyboard usage range.");
        var result = new byte[KeyboardLength];
        result[0] = modifiers;
        usages.CopyTo(result, 2);
        return result;
    }

    public static byte[] Mouse(byte buttons, int dx, int dy, int wheel = 0)
    {
        if ((buttons & ~7) != 0) throw new ArgumentOutOfRangeException(nameof(buttons), "Only left, right and middle buttons are supported.");
        short x = (short)Math.Clamp(dx, -32767, 32767);
        short y = (short)Math.Clamp(dy, -32767, 32767);
        return [buttons, (byte)x, (byte)(x >> 8), (byte)y, (byte)(y >> 8), unchecked((byte)(sbyte)Math.Clamp(wheel, -127, 127))];
    }

    /// <summary>Maps characters using the US hardware-keyboard layout. No silent replacement of unsupported characters.</summary>
    public static bool TryMapCharacter(char character, out HidKey key)
    {
        key = default;
        if (character is >= 'a' and <= 'z') { key = new(0, (byte)(4 + character - 'a')); return true; }
        if (character is >= 'A' and <= 'Z') { key = new(2, (byte)(4 + character - 'A')); return true; }
        if (character is >= '1' and <= '9') { key = new(0, (byte)(30 + character - '1')); return true; }
        var mapping = character switch
        {
            '0' => (0, 39), '\n' or '\r' => (0, 40), '\b' => (0, 42), '\t' => (0, 43), ' ' => (0, 44),
            '-' => (0, 45), '_' => (2, 45), '=' => (0, 46), '+' => (2, 46),
            '[' => (0, 47), '{' => (2, 47), ']' => (0, 48), '}' => (2, 48),
            '\\' => (0, 49), '|' => (2, 49), ';' => (0, 51), ':' => (2, 51),
            '\'' => (0, 52), '"' => (2, 52), '`' => (0, 53), '~' => (2, 53),
            ',' => (0, 54), '<' => (2, 54), '.' => (0, 55), '>' => (2, 55), '/' => (0, 56), '?' => (2, 56),
            '!' => (2, 30), '@' => (2, 31), '#' => (2, 32), '$' => (2, 33), '%' => (2, 34),
            '^' => (2, 35), '&' => (2, 36), '*' => (2, 37), '(' => (2, 38), ')' => (2, 39),
            _ => (-1, 0)
        };
        if (mapping.Item1 < 0) return false;
        key = new((byte)mapping.Item1, (byte)mapping.Item2);
        return true;
    }

    public static bool TryMapVirtualKey(int virtualKey, out byte usage)
    {
        usage = 0;
        if (virtualKey is >= 0x41 and <= 0x5A) usage = (byte)(4 + virtualKey - 0x41);
        else if (virtualKey is >= 0x31 and <= 0x39) usage = (byte)(30 + virtualKey - 0x31);
        else if (virtualKey is >= 0x70 and <= 0x7B) usage = (byte)(58 + virtualKey - 0x70);
        else usage = virtualKey switch
        {
            0x30 => 39, 0x0D => 40, 0x1B => 41, 0x08 => 42, 0x09 => 43, 0x20 => 44,
            0xBD => 45, 0xBB => 46, 0xDB => 47, 0xDD => 48, 0xDC => 49,
            0xBA => 51, 0xDE => 52, 0xC0 => 53, 0xBC => 54, 0xBE => 55, 0xBF => 56,
            0x14 => 57, 0x2D => 73, 0x24 => 74, 0x21 => 75, 0x2E => 76, 0x23 => 77,
            0x22 => 78, 0x27 => 79, 0x25 => 80, 0x28 => 81, 0x26 => 82, _ => 0
        };
        return usage != 0;
    }
}
