using System.Text.Json;

namespace IPhoneControl.AgentCli;

public static class ToolCatalog
{
    public static readonly string[] Commands = ["status", "move", "click", "scroll", "drag", "type", "key", "release", "pause", "screenshot", "observe", "navigate", "scroll_view", "swipe_view", "act", "capabilities", "type_text"];
    private static readonly string[] Modifiers = ["Ctrl", "Control", "Shift", "Alt", "Meta", "Win", "Command"];
    public static object[] ListTools() => Commands.Select(command => (object)new
    {
        name = "iphone_" + command,
        description = Description(command),
        inputSchema = Schema(command),
        annotations = new
        {
            readOnlyHint = command is "status" or "capabilities" or "screenshot" or "observe",
            destructiveHint = command is not ("status" or "capabilities" or "screenshot" or "observe" or "release" or "pause"),
            idempotentHint = command is "status" or "capabilities" or "release" or "pause",
            openWorldHint = command is not ("status" or "capabilities" or "screenshot" or "observe" or "release" or "pause")
        }
    }).ToArray();

    public static string Description(string command) => command switch
    {
        "capabilities" => "Read an anonymous inventory of supported tools, strict bounds, backend features and limitations. Does not access phone content, select a device, or enable permissions. Use status for current readiness.",
        "type_text" => "Type up to 512 basic US-layout characters into the CURRENTLY focused field, then return a new phone image by default. Does not focus or clear a field. Newline/tab can submit or change focus. Unsupported text fails before input. On observation failure do not repeat typing; observe again.",
        "observe" => "Wait for a new phone image after this request, with original timestamp and optional stream sequence. Requires separately enabled image sharing; never captures the desktop.",
        "navigate" => "Send an iOS keyboard navigation shortcut, then observe by default. home=Command+H (returns Home, does not force quit); search=Command+Space (does not type); previous_app=Command+Tab (experimental app switch, not a recent-apps view). Support depends on iOS and keyboard settings. Inspect the returned image; input completion is not visual success.",
        "scroll_view" => "Send 1-12 paced physical mouse-wheel ticks: up=positive, down=negative. iOS settings/app may reverse content travel. Not touchscreen swipe or pixel-accurate scroll. Observe by default.",
        "swipe_view" => "Hold the left button at the CURRENT phone pointer location, move in the named direction, then release. up moves the held pointer upward. Distance is relative HID units, not image pixels; iOS/app settings determine travel. Inspect the starting location first: dragging can activate controls. Not native touch, absolute positioning, or multitouch. Observe by default; never replay on observation failure.",
        "act" => "Perform ONE validated relative-input primitive and return a newer image by default in one call. Not a batch, absolute tap, or app API. If input completed but observation failed, do not replay the action; observe again. Inputs can submit forms or trigger consequential actions; follow the user's authorization.",
        "status" => "Read controller readiness, input state, and anonymous target state. Does not enable access or select a phone.",
        "move" => "Move the selected iPhone mouse pointer by relative dx/dy HID units. Positive dx moves right; positive dy moves down. This is not absolute screen-coordinate positioning. Requires explicit agent and input enablement in the desktop app.",
        "click" => "Click at the iPhone pointer's CURRENT location. It does not move to a screenshot coordinate. Single or double left/right/middle click; observe the screen before clicking.",
        "scroll" => "Send a relative mouse-wheel delta (-127 to 127) to the selected iPhone. Positive is wheel up. Application scroll direction can vary; observe afterward.",
        "drag" => "Hold the left pointer button, move by relative dx/dy over a bounded duration, then release. This is one-pointer dragging, not multitouch or absolute touchscreen swiping.",
        "type" => "Type up to 512 basic US-layout characters into the field currently focused on iPhone. Does not focus a field. Unsupported characters fail before typing. May trigger actions when newline/tab is included.",
        "key" => "Press and release one supported key or US-layout character, optionally with Ctrl/Shift/Alt/Meta modifiers. Enter may submit the focused form; inspect state first.",
        "release" => "Release held input states for the selected phone. Does not enable access or input.",
        "pause" => "Pause phone input and release held keys/buttons. Resuming requires the desktop app; agents cannot enable themselves.",
        "screenshot" => "Return a PNG from only the explicitly selected live phone stream or phone viewer window, when image sharing is enabled in the desktop app. Metadata preserves the source kind and original frame timestamp. No desktop capture or automatic file saving. The image may contain private phone content.",
        _ => throw new ArgumentOutOfRangeException(nameof(command))
    };

    public static object Schema(string command)
    {
        var properties = new Dictionary<string, object>();
        var required = new List<string>();
        void Integer(string name, int minimum, int maximum, bool isRequired = true, int? defaultValue = null)
        {
            var property = new Dictionary<string, object> { ["type"] = "integer", ["minimum"] = minimum, ["maximum"] = maximum };
            if (defaultValue.HasValue) property["default"] = defaultValue.Value;
            properties[name] = property;
            if (isRequired) required.Add(name);
        }
        if (command is "observe" or "navigate" or "scroll_view" or "swipe_view" or "act" or "type_text")
        {
            Integer("timeoutMs", 100, 5000, false, 2500);
            if (command != "observe") properties["observe"] = new { type = "boolean", @default = true };
        }
        switch (command)
        {
            case "type_text":
                properties["text"] = new { type = "string", maxLength = 512 }; required.Add("text"); break;
            case "navigate":
                properties["destination"] = new { type = "string", @enum = new[] { "home", "search", "previous_app" } }; required.Add("destination"); break;
            case "scroll_view":
                properties["direction"] = new { type = "string", @enum = new[] { "up", "down" }, description = "Physical wheel direction, not guaranteed viewport travel." }; required.Add("direction");
                Integer("ticks", 1, 12, false, 3); break;
            case "swipe_view":
                properties["direction"] = new { type = "string", @enum = new[] { "up", "down", "left", "right" }, description = "Held pointer movement from its current location, not viewport travel." }; required.Add("direction");
                Integer("distance", 1, 1024, false, 200);
                Integer("durationMs", 100, 2000, false, 400); break;
            case "act":
                properties["action"] = new { type = "string", @enum = new[] { "move", "click", "scroll", "drag", "type", "key" } }; required.Add("action");
                properties["arguments"] = new { anyOf = new[] { "move", "click", "scroll", "drag", "type", "key" }.Select(Schema).ToArray(), description = "Arguments for the selected primitive, validated together with action." }; required.Add("arguments"); break;
            case "move": case "drag":
                Integer("dx", -4096, 4096); Integer("dy", -4096, 4096);
                if (command == "drag") Integer("durationMs", 50, 5000, false, 400);
                break;
            case "click":
                properties["button"] = new { type = "string", @enum = new[] { "left", "right", "middle" }, @default = "left" };
                Integer("count", 1, 2, false, 1);
                break;
            case "scroll": Integer("delta", -127, 127); break;
            case "type": properties["text"] = new { type = "string", maxLength = 512 }; required.Add("text"); break;
            case "key":
                properties["key"] = new { type = "string", minLength = 1, maxLength = 32, description = "Single US-layout character, Enter, Tab, Escape, Backspace, Delete, arrows, Home, End, PageUp, PageDown, Space, or F1-F12." };
                properties["modifiers"] = new { type = "array", maxItems = 4, uniqueItems = true, items = new { type = "string", @enum = Modifiers } };
                required.Add("key");
                break;
        }
        return new { type = "object", properties, required, additionalProperties = false };
    }

    public static bool Validate(string command, JsonElement args, out string message)
    {
        message = "The tool arguments do not match its schema.";
        if (!Commands.Contains(command, StringComparer.Ordinal)) { message = "Unknown tool."; return false; }
        if (args.ValueKind != JsonValueKind.Object) return false;
        var allowed = command switch
        {
            "move" => new[] { "dx", "dy" }, "drag" => ["dx", "dy", "durationMs"],
            "click" => ["button", "count"], "scroll" => ["delta"], "type" => ["text"],
            "key" => ["key", "modifiers"],
            "observe" => ["timeoutMs"], "navigate" => ["destination", "observe", "timeoutMs"],
            "scroll_view" => ["direction", "ticks", "observe", "timeoutMs"],
            "swipe_view" => ["direction", "distance", "durationMs", "observe", "timeoutMs"],
            "act" => ["action", "arguments", "observe", "timeoutMs"], "type_text" => ["text", "observe", "timeoutMs"], _ => []
        };
        var unique = new HashSet<string>(StringComparer.Ordinal);
        foreach (var property in args.EnumerateObject())
            if (!allowed.Contains(property.Name, StringComparer.Ordinal) || !unique.Add(property.Name)) return false;
        bool Integer(string name, int min, int max, bool required = true) =>
            args.TryGetProperty(name, out var value) ? value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out int number) && number >= min && number <= max : !required;
        bool String(string name, int min, int max) => args.TryGetProperty(name, out var value) &&
            value.ValueKind == JsonValueKind.String && value.GetString() is string text && text.Length >= min && text.Length <= max;
        if (command is "observe" or "navigate" or "scroll_view" or "swipe_view" or "act" or "type_text")
        {
            if (!Integer("timeoutMs", 100, 5000, false)) return false;
            if (args.TryGetProperty("observe", out var observe) && observe.ValueKind is not (JsonValueKind.True or JsonValueKind.False)) return false;
        }
        switch (command)
        {
            case "navigate":
                return String("destination", 1, 24) && new[] { "home", "search", "previous_app" }.Contains(args.GetProperty("destination").GetString());
            case "scroll_view":
                return String("direction", 1, 8) && new[] { "up", "down" }.Contains(args.GetProperty("direction").GetString()) && Integer("ticks", 1, 12, false);
            case "swipe_view":
                return String("direction", 1, 8) && new[] { "up", "down", "left", "right" }.Contains(args.GetProperty("direction").GetString()) &&
                    Integer("distance", 1, 1024, false) && Integer("durationMs", 100, 2000, false);
            case "act":
                return String("action", 1, 16) && new[] { "move", "click", "scroll", "drag", "type", "key" }.Contains(args.GetProperty("action").GetString()) &&
                    args.TryGetProperty("arguments", out var inner) && Validate(args.GetProperty("action").GetString()!, inner, out message);
            case "move": case "drag":
                return Integer("dx", -4096, 4096) && Integer("dy", -4096, 4096) && (command != "drag" || Integer("durationMs", 50, 5000, false));
            case "click":
                return Integer("count", 1, 2, false) && (!args.TryGetProperty("button", out var button) ||
                    button.ValueKind == JsonValueKind.String && new[] { "left", "right", "middle" }.Contains(button.GetString()));
            case "scroll": return Integer("delta", -127, 127);
            case "type_text":
            case "type":
                if (!String("text", 0, 512)) return false;
                var text = args.GetProperty("text").GetString()!;
                if (text.Any(c => c is not (>= ' ' and <= '~') and not ('\n' or '\r' or '\t' or '\b')))
                { message = "Only basic US-layout characters are supported. No text was sent."; return false; }
                return true;
            case "key":
                if (!String("key", 1, 32)) return false;
                if (!args.TryGetProperty("modifiers", out var modifiers)) return true;
                if (modifiers.ValueKind != JsonValueKind.Array || modifiers.GetArrayLength() > 4) return false;
                var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                return modifiers.EnumerateArray().All(m => m.ValueKind == JsonValueKind.String &&
                    Modifiers.Contains(m.GetString()!, StringComparer.OrdinalIgnoreCase) && seen.Add(m.GetString()!));
            default: return true;
        }
    }
}
