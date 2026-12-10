using System.Globalization;
using System.Text;
using System.Text.Json;
using IPhoneControl.AgentProtocol;

namespace IPhoneControl.AgentCli;

public static class Program
{
    public static async Task<int> Main(string[] args)
    {
        Console.InputEncoding = new UTF8Encoding(false);
        Console.OutputEncoding = new UTF8Encoding(false);
        using var cancellation = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) => { e.Cancel = true; cancellation.Cancel(); };
        if (args.Length == 1 && args[0] == "mcp")
        {
            await using var server = new McpServer(new PipeAgentTransport(), async (line, token) =>
            {
                await Console.Out.WriteLineAsync(line.AsMemory(), token).ConfigureAwait(false);
                await Console.Out.FlushAsync(token).ConfigureAwait(false);
            });
            try { await server.RunAsync(Console.OpenStandardInput(), cancellation.Token).ConfigureAwait(false); return 0; }
            catch (IOException) { return 1; }
        }
        if (args.Length == 0 || args.Contains("--help") || args[0] == "help")
        {
            await Console.Out.WriteLineAsync(Help).ConfigureAwait(false);
            return 0;
        }
        return await RunCliAsync(args, new PipeAgentTransport(), Console.In, Console.Out, cancellation.Token).ConfigureAwait(false);
    }

    public static async Task<int> RunCliAsync(string[] args, IAgentTransport transport, TextReader input, TextWriter output, CancellationToken cancellationToken = default)
    {
        try
        {
            var parsed = await ParseAsync(args, input, cancellationToken).ConfigureAwait(false);
            if (parsed.OutputPath is not null)
            {
                var outputTarget = Path.GetFullPath(parsed.OutputPath);
                if (File.Exists(outputTarget) || Directory.Exists(outputTarget) || !Directory.Exists(Path.GetDirectoryName(outputTarget)))
                    throw new AgentTransportException("output_unavailable", "Choose a new PNG filename in an existing directory. No action was sent.");
            }
            var response = await transport.SendAsync(new AgentRequest(Guid.NewGuid().ToString("N"), parsed.Command, parsed.Arguments), cancellationToken).ConfigureAwait(false);
            var resultData = JsonSerializer.SerializeToElement(response.Result, AgentJson.Options);
            bool directImage = parsed.Command is "screenshot" or "observe";
            bool nestedImage = resultData.ValueKind == JsonValueKind.Object && resultData.TryGetProperty("screenshot", out var nested) && nested.ValueKind == JsonValueKind.Object;
            if (response.Ok && (directImage || nestedImage))
            {
                var screenshot = ScreenshotResult.Parse(directImage ? resultData : resultData.GetProperty("screenshot"));
                var path = Path.GetFullPath(parsed.OutputPath!);
                var png = Convert.FromBase64String(screenshot.PngBase64);
                try
                {
                    await using var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, FileOptions.Asynchronous);
                    await file.WriteAsync(png, CancellationToken.None).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    var partial = new { inputCompleted = nestedImage, inputMayHaveOccurred = nestedImage, observationCompleted = true, imageSaved = false };
                    var failed = new AgentResponse(response.Id, false, partial, new("output_unavailable", "The image could not be saved. Input may already have completed; do not replay it. Choose a new output path and observe."));
                    await output.WriteLineAsync(AgentJson.SerializeResponse(failed)).ConfigureAwait(false);
                    return 1;
                }
                object savedImage = new { path, screenshot.Width, screenshot.Height, screenshot.TimestampUtc, screenshot.Kind, screenshot.Sequence, screenshot.SourceGeneration };
                object savedResult = directImage ? savedImage : resultData.EnumerateObject().ToDictionary(p => p.Name, p => p.Name == "screenshot" ? savedImage : (object)p.Value.Clone());
                response = response with { Result = savedResult };
            }
            await output.WriteLineAsync(AgentJson.SerializeResponse(response)).ConfigureAwait(false);
            return response.Ok && !(resultData.ValueKind == JsonValueKind.Object && resultData.TryGetProperty("observationCompleted", out var observed) && !observed.GetBoolean() && resultData.TryGetProperty("observationError", out _)) ? 0 : 1;
        }
        catch (OperationCanceledException)
        {
            await output.WriteLineAsync(JsonSerializer.Serialize(new { ok = false, error = new { code = "cancelled", message = "The command was cancelled." } })).ConfigureAwait(false);
            return 1;
        }
        catch (AgentTransportException ex)
        {
            await output.WriteLineAsync(JsonSerializer.Serialize(new { ok = false, error = new { code = ex.Code, message = ex.Message } })).ConfigureAwait(false);
            return ex.Code == "invalid_arguments" ? 2 : 1;
        }
        catch
        {
            await output.WriteLineAsync(JsonSerializer.Serialize(new { ok = false, error = new { code = "bridge_error", message = "The local command could not be completed." } })).ConfigureAwait(false);
            return 1;
        }
    }

    private sealed record ParsedCommand(string Command, JsonElement Arguments, string? OutputPath);

    private static async Task<ParsedCommand> ParseAsync(string[] args, TextReader input, CancellationToken cancellationToken)
    {
        if (args.Length == 0 || !ToolCatalog.Commands.Contains(args[0], StringComparer.Ordinal)) Invalid("Unknown command. Use --help for syntax.");
        var command = args[0];
        var options = new Dictionary<string, string>(StringComparer.Ordinal);
        bool fromStdin = false;
        for (var i = 1; i < args.Length; i++)
        {
            if (args[i] == "--stdin")
            {
                if (fromStdin) Invalid("Duplicate --stdin option.");
                fromStdin = true;
                continue;
            }
            if (!args[i].StartsWith("--", StringComparison.Ordinal) || i + 1 >= args.Length || !options.TryAdd(args[i], args[i + 1]))
                Invalid("Each option requires one value and may appear only once.");
            i++;
        }
        var data = new Dictionary<string, object>();
        string Required(string name)
        {
            if (!options.Remove(name, out var value)) Invalid("Missing required option: " + name + ".");
            return value!;
        }
        int Integer(string name)
        {
            if (!int.TryParse(Required(name), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var value)) Invalid(name + " must be an integer.");
            return value;
        }
        string? outputPath = null;
        if (command is "observe" or "navigate" or "scroll_view" or "swipe_view" or "act" or "type_text")
        {
            if (options.ContainsKey("--timeout-ms")) data["timeoutMs"] = Integer("--timeout-ms");
            bool observe = true;
            if (command != "observe" && options.Remove("--observe", out var flag))
            {
                if (!bool.TryParse(flag, out observe)) Invalid("--observe must be true or false.");
                data["observe"] = observe;
            }
            if (observe)
            {
                outputPath = Required("--output");
                if (string.IsNullOrWhiteSpace(outputPath)) Invalid("--output must name a new PNG file.");
            }
        }
        switch (command)
        {
            case "navigate": data["destination"] = Required("--destination"); break;
            case "scroll_view":
                data["direction"] = Required("--direction");
                if (options.ContainsKey("--ticks")) data["ticks"] = Integer("--ticks");
                break;
            case "swipe_view":
                data["direction"] = Required("--direction");
                if (options.ContainsKey("--distance")) data["distance"] = Integer("--distance");
                if (options.ContainsKey("--duration-ms")) data["durationMs"] = Integer("--duration-ms");
                break;
            case "act":
                data["action"] = Required("--action");
                try { using var document = JsonDocument.Parse(Required("--arguments")); data["arguments"] = document.RootElement.Clone(); }
                catch (JsonException) { Invalid("--arguments must be a JSON object for the selected primitive."); }
                break;
            case "move": case "drag":
                data["dx"] = Integer("--dx"); data["dy"] = Integer("--dy");
                if (command == "drag" && options.ContainsKey("--duration-ms")) data["durationMs"] = Integer("--duration-ms");
                break;
            case "scroll": data["delta"] = Integer("--delta"); break;
            case "click":
                if (options.Remove("--button", out var button)) data["button"] = button;
                if (options.ContainsKey("--count")) data["count"] = Integer("--count");
                break;
            case "type_text":
            case "type":
                if (fromStdin)
                {
                    if (options.ContainsKey("--text")) Invalid("Choose either --text or --stdin.");
                    var buffer = new char[513];
                    int total = 0;
                    while (total < buffer.Length)
                    {
                        int read = await input.ReadAsync(buffer.AsMemory(total), cancellationToken).ConfigureAwait(false);
                        if (read == 0) break;
                        total += read;
                    }
                    if (total > 512) Invalid("Text is limited to 512 characters.");
                    data["text"] = new string(buffer, 0, total);
                }
                else data["text"] = Required("--text");
                break;
            case "key":
                data["key"] = Required("--key");
                if (options.Remove("--modifiers", out var modifiers)) data["modifiers"] = modifiers.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
                break;
            case "screenshot":
                outputPath = Required("--output");
                if (string.IsNullOrWhiteSpace(outputPath)) Invalid("--output must name a new PNG file.");
                break;
        }
        if (fromStdin && command is not ("type" or "type_text")) Invalid("--stdin is supported only for type or type_text.");
        if (options.Count > 0) Invalid("Unknown option for this command.");
        var arguments = JsonSerializer.SerializeToElement(data);
        if (!ToolCatalog.Validate(command, arguments, out var message)) Invalid(message);
        return new ParsedCommand(command, arguments, outputPath);
    }

    [System.Diagnostics.CodeAnalysis.DoesNotReturn]
    private static void Invalid(string message) => throw new AgentTransportException("invalid_arguments", message);

    public static readonly string Help = $"""
        iPhone Control agent bridge v{ProductInfo.Version}
        Open the desktop app, select a phone, and explicitly enable agent access and input.

        iphone-control-agent capabilities
        iphone-control-agent type_text --stdin --output new-image.png
        iphone-control-agent status
        iphone-control-agent move --dx 80 --dy 0
        iphone-control-agent click [--button left|right|middle] [--count 1|2]
        iphone-control-agent scroll --delta -3
        iphone-control-agent drag --dx 0 --dy -200 [--duration-ms 400]
        iphone-control-agent type --text "Test text"
        iphone-control-agent type --stdin
        iphone-control-agent key --key Enter [--modifiers Ctrl,Shift]
        iphone-control-agent release
        iphone-control-agent pause
        iphone-control-agent screenshot --output new-image.png
        iphone-control-agent observe --output new-image.png [--timeout-ms 2500]
        iphone-control-agent navigate --destination home|search|previous_app --output new-image.png
        iphone-control-agent scroll_view --direction up|down [--ticks 3] --output new-image.png
        iphone-control-agent act --action click --arguments JSON_OBJECT --output new-image.png
        iphone-control-agent swipe_view --direction up|down|left|right [--distance 200] [--duration-ms 400] --output new-image.png
        swipe_view holds left at the current phone pointer and moves it; it is not native touch.
        navigate, scroll_view, swipe_view, type_text and act accept --observe false instead of --output.
        Observation failure after input is partial completion. Never blindly replay an action.
        previous_app is experimental Command+Tab, not the recent-apps screen.
        iphone-control-agent mcp

        Pointer values are relative HID units, not screenshot coordinates. Screenshots require
        separate opt-in and an explicitly selected viewer window. --output never overwrites a file.
        Use type --stdin to avoid placing text in command-line arguments or shell history.
        mcp uses newline-framed JSON-RPC on stdio; no HTTP listener is created.
        Supported legacy MCP versions: 2025-11-25, 2025-06-18, 2025-03-26.
        """;
}

