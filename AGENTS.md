# Agent Notes

## Scope

- This repo is intentionally small: keep only the Revit add-in (`src/RevitCommandRunner`), MCP server (`mcp-server`), WPF installer (`installer/RevitCommandRunnerInstaller`), and release scripts.
- Do not reintroduce old release/docs/sample/tool folders unless explicitly requested.

## Build Commands

- Preferred full release build from repo root: `Rebuild-Installer.bat 1.0.2`.
- The batch requires `pwsh`, `dotnet`, `node`, and `npm`; it intentionally keeps the terminal open with `cmd /k`/`pause`.
- The batch runs, in order: Revit multi-version build, `npm install`, `npm run build`, embedded installer packaging.
- Use `pwsh`, not Windows PowerShell, for `.ps1` scripts. `Build-AllVersions.ps1` uses syntax that failed under Windows PowerShell.
- Focused checks: `npm run build --prefix mcp-server` and `dotnet publish installer\RevitCommandRunnerInstaller -c Release -r win-x64 --self-contained true`.

## Release Output

- Distribute only `releases\RevitCommandRunner-v<version>-Installer.exe`.
- Release folders/zips, `build/`, `mcp-server/dist/`, `mcp-server/node_modules/`, and installer `bin/obj` are generated and ignored.
- If `Create-Embedded-Installer.ps1` cannot overwrite the release EXE, an old installer process is probably still running and locking it.

## Revit Add-In Build

- `RevitCommandRunner.dll`'s AssemblyVersion is pinned to 1.0.0.0: user command DLLs reference it for `IExternalCommandWithUIApp`/`ICommandWithData`, and on Revit 2021-2024 a version mismatch fails to load them. The release number goes in FileVersion/InformationalVersion only (`Build-AllVersions.ps1 -Version`). `Utils/HostAssembly.cs` also resolves any requested version to the loaded copy.
- `src/RevitCommandRunner/Build-AllVersions.ps1` builds Revit 2021-2027 and temporarily edits `RevitCommandRunner.csproj` to inject per-version Revit API packages; it restores the original file in `finally`.
- The installed bundle path is `%APPDATA%\Autodesk\ApplicationPlugins\RevitCommandRunner.bundle`.
- Revit locks installed DLLs while running. Close Revit before reinstalling or replacing the bundle.

## MCP Runtime

- MCP server source is `mcp-server/src/index.ts`; compiled files are copied from `mcp-server/dist` into the installer bundle.
- Runtime IPC is file-based under `%LOCALAPPDATA%\RevitCommandRunner`: `results\results-{id}.json` (shared), plus one folder per Revit process at `instances\Revit{year}-{pid}\` with `instance.json` (version, PID, busy/idle, active/open documents) and its own `command-queue.json`.
- `InstanceRegistry` owns the instance folder: it is created on startup, refreshed on view/document events and around each command, deleted on shutdown, and stale folders (dead PID or reused PID) are cleaned up on the next Revit start.
- The MCP server routes commands by `instanceId`/`revitVersion` and refuses to guess when several instances match. The legacy shared `command-queue.json` still works; queue files are claimed by atomic rename, so only one instance runs each request.
- Requests are either DLL commands (`dll` + `command`) or built-in commands (`builtin` + `params`) handled by `Core/BuiltinCommands.cs`: `list_views`, `get_view_info`, `activate_view`, `set_view_properties`, `set_view_camera`, `create_3d_view`, `capture_view`. Each has a matching MCP tool (`BUILTIN_TOOLS` in `index.ts`).
- `capture_view` uses `Document.ExportImage` into `captures\{requestId}\`. The MCP server attaches any `customData.imagePath`/`imagePaths` file as MCP image content (also for user DLL commands), up to 8 MB.
- `BuiltinCommands` must compile for net48 and net8/10: use its `IdValue`/`ToId` helpers instead of `ElementId.IntegerValue`/`Value` directly.
- `run_csharp` (`Core/CSharpScriptRunner.cs`) compiles a C# method body with Roslyn 4.8 and runs it in Revit. It is off unless `%LOCALAPPDATA%\RevitCommandRunner\config.json` has `"enableCodeExecution": true` (installer checkbox; re-read per request). Every script is saved to `scripts\{id}.cs`.
- Roslyn is packaged once per runtime in `Contents\Roslyn\net48` (2021-2024, from build output) and `Contents\Roslyn\netcore` (2025+, copied from the NuGet cache because .NET 8+ library builds don't copy packages). `RoslynResolver` loads it from there; only `ScriptCompiler` may touch Roslyn types, so the resolver is registered before they are JIT-loaded.
- `report_addin_issue` writes add-in problem reports from the AI to `issues\issue-*.json`; the server `instructions` tell the AI to use it and also tell the user.
- The Revit entrypoint is `CommandQueueMonitor : IExternalApplication`; it watches the queue file and raises an `ExternalEvent` to execute commands safely in Revit.

## Installer MCP Config Gotchas

- The WPF installer updates existing `revit-command-runner` entries instead of duplicating them and preserves unrelated MCP servers.
- Claude Code global config goes in top-level `%USERPROFILE%\.claude.json -> mcpServers`; do not write under `projects` for this global Revit tool.
- Claude Desktop config goes in `%APPDATA%\Claude\claude_desktop_config.json -> mcpServers` and uses `command` plus `args`, without `type`.
- Claude Code and OpenCode should receive the fully expanded installed MCP path (`C:/Users/.../AppData/Roaming/.../index.js`), not `%APPDATA%`.
- OpenCode schema is `mcp.revit-command-runner = { "type": "local", "command": ["node", "<path>"], "enabled": true }`; it does not use `args`.
- Antigravity schema needs the `cmd /c` wrapper so `%APPDATA%` expands: `command: "cmd"`, `args: ["/c", "node", "%APPDATA%\\Autodesk\\ApplicationPlugins\\RevitCommandRunner.bundle\\mcp-server\\index.js"]`.
- Cursor config goes in `%USERPROFILE%\.cursor\mcp.json` and uses the same format as Claude Desktop (`command` plus `args`, without `type`).
- Config parsing allows comments/trailing commas, but structurally malformed JSON is skipped per client so installation can still complete.
