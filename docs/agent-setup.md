# Connect an agent

Open **Agents → Open agent setup** inside iPhone Control and select **Codex**, **Hermes Agent**, **Claude Desktop**, or **Claude Code**. Follow the preparation, connection, and prompt sections; command-line examples and the tool reference are available separately. Copying instructions does not register a server or change an agent's settings.

**Paths → This PC · ready to use** fills in the bundled agent tool's actual installation path. This is generated on each customer's PC, not a fixed developer folder or a reference to phone files. A path under a Windows user folder may contain that user's name; keep runnable local instructions in your private configuration. If you move the app, update the client entry using the newly generated instructions.

**Paths → Shareable template** replaces that path with `<INSTALL_FOLDER>\iphone-control-agent.exe` in every setup, prompt and command-line copy action. Use it for public instructions or screenshots of the setup guide. Replace `<INSTALL_FOLDER>` with the target installation folder before using the template; it cannot run unchanged. This setting changes examples only, not permissions or client configuration.

This guide's `C:\Tools\iPhoneControl\iphone-control-agent.exe` is a public example path. Replace it with your installation, or copy the generated instructions from the app. Keep personal paths in local user configuration, outside a public repository.

The recipes below were checked against official documentation, with offline configuration and quoting tests. They have not all been live-tested in their respective clients. Uninstalled or unconfigured clients still require their own status-only connection check; a generated recipe is not evidence of a working integration.

## Prepare the controller

1. Start Bluetooth and select the intended subscribed iPhone.
2. Start mirroring and keep the iPhone unlocked.
3. Turn on **Allow agent control**, then wait for the phone preview to be ready.
4. Turn on **Share phone image with agents** when the task needs images.
5. Choose **Enable control** last. Switching agent mode pauses existing input.

Run the agent's backend on the same Windows PC under the same Windows user. The MCP bridge uses local **stdio** and a Windows named pipe; it needs no HTTP URL or API key. WSL, containers, and remote backends are not verified routes to the controller. A provider's own login requirements are separate from this local bridge. Visual navigation requires a client and model that can view image tool results.

Manual and agent control are separate modes. Grant image access only when wanted: screenshots may be sent to the selected agent provider. The controller remains responsible for device selection and permissions; an agent cannot enable them itself.

## Codex

In native Windows PowerShell with Codex CLI installed:

```powershell
codex mcp add iphone-control -- 'C:\Tools\iPhoneControl\iphone-control-agent.exe' mcp
codex mcp get iphone-control
```

If the server already exists, inspect or update only that entry. Alternatively, merge this table into the active Codex config, normally `~/.codex/config.toml`:

```toml
[mcp_servers.iphone-control]
command = "C:\\Tools\\iPhoneControl\\iphone-control-agent.exe"
args = ["mcp"]
```

Preserve other tables and servers. Codex app, CLI, and IDE extension share this local configuration. Start a new session or refresh the connection; `/mcp` in the CLI shows MCP status. [Official Codex MCP setup](https://learn.chatgpt.com/docs/extend/mcp?surface=cli), checked 2026-11-06.

## Hermes Agent

Use a working native Windows Hermes installation. Run `hermes config edit` to open the active `config.yaml`, then merge:

```yaml
mcp_servers:
  iphone_control:
    command: "C:\\Tools\\iPhoneControl\\iphone-control-agent.exe"
    args: ["mcp"]
```

Keep other `mcp_servers` entries. Profiles and `HERMES_HOME` can change the configuration location, so use the editor command instead of guessing a directory. Check the server with:

```powershell
hermes mcp test iphone_control
```

Use `/reload-mcp` in Hermes or start a new session. Discover the available tools: Hermes commonly names the status tool `mcp_iphone_control_iphone_status`. These instructions do not install or repair Hermes, and generating them is not evidence that a local Hermes installation has connected. [Official Hermes MCP guide](https://hermes-agent.nousresearch.com/docs/user-guide/features/mcp), [configuration](https://hermes-agent.nousresearch.com/docs/user-guide/configuration), and [native Windows guide](https://hermes-agent.nousresearch.com/docs/user-guide/windows-native), checked 2026-11-06.

## Claude Desktop

Open **Settings → Developer → Edit Config**. Add the `iphone-control` entry to the existing `mcpServers` object, preserving all other settings:

```json
{
  "mcpServers": {
    "iphone-control": {
      "command": "C:\\Tools\\iPhoneControl\\iphone-control-agent.exe",
      "args": ["mcp"]
    }
  }
}
```

The usual Windows file is `%APPDATA%\Claude\claude_desktop_config.json`; use **Edit Config** to find the active file. Fully quit Claude Desktop, reopen it, and check that the server's tools are available. This recipe is for the local desktop app: Claude on the web or a phone cannot launch this Windows executable, and a chat prompt alone cannot register a missing local tool. [Official local MCP server guide](https://modelcontextprotocol.io/docs/develop/connect-local-servers), checked 2026-11-06.

## Claude Code

In native Windows PowerShell with Claude Code installed:

```powershell
claude mcp add --transport stdio --scope user iphone-control -- 'C:\Tools\iPhoneControl\iphone-control-agent.exe' mcp
claude mcp get iphone-control
```

User scope keeps the personal executable path out of a project's `.mcp.json`. If this server already exists, inspect or update only its entry; retain other servers. Start a new session and use `/mcp` to check the connection and tools. These commands target a native Windows backend. [Official Claude Code MCP setup](https://code.claude.com/docs/en/mcp), checked 2026-11-06.

## First connection prompt

The in-app **Copy prompt** action generates a complete prompt for the selected client, including its actual installation path and setup instructions. For clients with local configuration access, it authorizes adding only this server while preserving existing settings. For Claude Desktop, it explains the manual setup when tools are absent. It checks `iphone_status` only: it does not ask for a screenshot or send phone input.

After registering the server, use this shorter connection-check prompt in the selected client:

> Find the iPhone Control tools, allowing for your client's server-name prefix. Call only `iphone_status` and report Bluetooth, selected-target, agent-access, input, mirroring, and image-sharing readiness. Do not move, click, type, take a screenshot, or pause during this connection check. If tools are missing, explain the missing setup step. Do not change global approval settings or controller permissions. Wait for my phone task before acting.

For a later task, inspect a fresh phone image, observe the pointer, send one bounded action, and verify its visible outcome. Relative HID motion is not a screenshot coordinate. On `frame_stale` or `capture_unavailable`, wait for a new image. Use `iphone_pause` after the requested task. The [agent guide](agent-guide.md) describes tool arguments, limits, privacy boundaries, and the observe–act–verify workflow.

## CLI fallback

An agent with a local Windows terminal can use the same companion directly. PowerShell requires the call operator before a quoted executable path:

```powershell
& 'C:\Tools\iPhoneControl\iphone-control-agent.exe' status
```

Each command returns one JSON response. For a path containing an apostrophe, double it inside the single-quoted PowerShell string; the in-app instructions already handle this. Keep the terminal under the same Windows user as the controller. The CLI requires the same app permissions as MCP and cannot work around disabled input or image consent.
