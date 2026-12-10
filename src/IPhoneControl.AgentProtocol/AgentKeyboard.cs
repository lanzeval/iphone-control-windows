namespace IPhoneControl.AgentProtocol;

// A private US hardware-keyboard map. Keeping it private avoids exposing duplicate Core types
// when the Windows app references both the platform-independent protocol and the WinRT core.
internal static class AgentKeyboard
{
    internal readonly record struct Stroke(byte Modifier, byte Usage);

    internal static bool TryCharacter(char character, out Stroke stroke)
    {
        stroke = default;
        if (character is >= 'a' and <= 'z') { stroke = new(0, (byte)(character - 'a' + 4)); return true; }
        if (character is >= 'A' and <= 'Z') { stroke = new(2, (byte)(character - 'A' + 4)); return true; }
        const string digits = "1234567890";
        int digit = digits.IndexOf(character);
        if (digit >= 0) { stroke = new(0, (byte)(digit + 30)); return true; }
        const string shiftedDigits = "!@#$%^&*()";
        int shifted = shiftedDigits.IndexOf(character);
        if (shifted >= 0) { stroke = new(2, (byte)(shifted + 30)); return true; }
        const string plainPunctuation = "-=[]\\;'`,./";
        const string shiftPunctuation = "_+{}|:\"~<>?";
        byte[] punctuationCodes = [45, 46, 47, 48, 49, 51, 52, 53, 54, 55, 56];
        int punctuation = plainPunctuation.IndexOf(character);
        if (punctuation >= 0) { stroke = new(0, punctuationCodes[punctuation]); return true; }
        punctuation = shiftPunctuation.IndexOf(character);
        if (punctuation >= 0) { stroke = new(2, punctuationCodes[punctuation]); return true; }
        byte control = character switch { '\r' or '\n' => 40, '\b' => 42, '\t' => 43, ' ' => 44, _ => 0 };
        if (control == 0) return false;
        stroke = new(0, control);
        return true;
    }

    internal static bool TryNamedKey(string name, out Stroke stroke)
    {
        if (name.Length == 1) return TryCharacter(name[0], out stroke);
        string normalized = name.ToLowerInvariant();
        byte usage = normalized switch
        {
            "enter" or "return" => 40, "escape" or "esc" => 41, "backspace" => 42,
            "tab" => 43, "space" => 44, "home" => 74, "pageup" => 75,
            "delete" => 76, "end" => 77, "pagedown" => 78,
            "right" or "arrowright" => 79, "left" or "arrowleft" => 80,
            "down" or "arrowdown" => 81, "up" or "arrowup" => 82, _ => 0
        };
        if (usage == 0 && normalized.Length is 2 or 3 && normalized[0] == 'f' &&
            int.TryParse(normalized.AsSpan(1), out int function) && function is >= 1 and <= 12)
            usage = (byte)(57 + function);
        stroke = new(0, usage);
        return usage != 0;
    }

    internal static byte Modifier(string name) => name.ToLowerInvariant() switch
    {
        "ctrl" or "control" => 1,
        "shift" => 2,
        "alt" or "option" => 4,
        "meta" or "win" or "command" => 8,
        _ => throw new AgentCommandException("invalid_arguments", "Unknown keyboard modifier. Use Ctrl, Shift, Alt, or Meta.")
    };
}
