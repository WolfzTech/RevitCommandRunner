# RevitCommandRunner

AI-driven command execution framework for Autodesk Revit.

RevitCommandRunner installs as a Revit application plugin and exposes an MCP server so AI agents can execute Revit commands, read results, fix code, rebuild, and run again without restarting Revit.

## Components

- `src/RevitCommandRunner` - Revit add-in source.
- `mcp-server` - Node.js MCP server used by AI clients.
- `installer/RevitCommandRunnerInstaller` - WPF installer EXE source.
- `installer/Create-Embedded-Installer.ps1` - embeds the built bundle and MCP server into one distributable installer.
- `Rebuild-Installer.bat` - one-click release build wrapper.

## Build Installer

Run from the repository root:

```cmd
Rebuild-Installer.bat 1.0.2
```

The output is:

```text
releases\RevitCommandRunner-v1.0.2-Installer.exe
```

Distribute only that EXE. It contains the Revit bundle, MCP server, and dependencies.

## Installer Behavior

The installer places the bundle here:

```text
%APPDATA%\Autodesk\ApplicationPlugins\RevitCommandRunner.bundle
```

After installing the bundle, it shows a WPF checkbox dialog for MCP client configuration. All clients are checked by default:

- Claude Code
- Claude Desktop
- OpenCode
- Antigravity
- Cursor

The installer creates or updates the relevant MCP config entry. Existing unrelated MCP servers are preserved. If `revit-command-runner` already exists, it is updated instead of duplicated.

## MCP Server Path

All clients point to the bundled MCP server:

```text
%APPDATA%/Autodesk/ApplicationPlugins/RevitCommandRunner.bundle/mcp-server/index.js
```

## Requirements

### End Users (Running Installer)
- Windows
- Autodesk Revit 2021-2027
- [.NET 8 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/8.0) (x64)

### Developers (Building from Source)
- Windows
- Autodesk Revit 2021-2027
- .NET SDK 8.0+
- Node.js 18+ and npm
- PowerShell 7+ (`pwsh`)

## Development Build Steps

`Rebuild-Installer.bat` runs these steps:

```cmd
pwsh -NoProfile -ExecutionPolicy Bypass -File src\RevitCommandRunner\Build-AllVersions.ps1 -Configuration Release
cd mcp-server
npm install
npm run build
cd ..
pwsh -NoProfile -ExecutionPolicy Bypass -File installer\Create-Embedded-Installer.ps1 -Version 1.0.2
```

## Runtime Files

The add-in and MCP server communicate through JSON files in:

```text
%LOCALAPPDATA%\RevitCommandRunner
```

Main files:

- `command-queue.json`
- `results\results-{id}.json`

## Command Interface

Commands can implement `IExternalCommandWithUIApp` for direct `UIApplication` access:

```csharp
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using RevitCommandRunner.Core;

public class MyCommand : IExternalCommandWithUIApp
{
    public Result Execute(UIApplication app, ref string message, ElementSet elements)
    {
        var doc = app.ActiveUIDocument.Document;
        message = $"Active document: {doc.Title}";
        return Result.Succeeded;
    }
}
```

Standard `IExternalCommand` is also supported, but `IExternalCommandWithUIApp` is preferred.

## Troubleshooting

### Assembly Loading Errors (0x80131515)

HRESULT `0x80131515` is shared by two unrelated .NET errors. RevitCommandRunner handles both automatically.

---

#### Case 1: Blocked Zone (cloud-synced or downloaded DLLs)

```
Could not load file or assembly 'YourDLL, Version=X.X.X.X, Culture=neutral, PublicKeyToken=null'.
Operation is not supported. (0x80131515)
```

Caused by Windows security restrictions when:

- Your DLL is in a **cloud-synced folder** (OneDrive, Dropbox, Google Drive, etc.)
- The DLL is marked as **"downloaded from the internet"** by Windows

**Automatic fix:** RevitCommandRunner removes the `Zone.Identifier` alternate data stream and falls back to byte-stream loading if unblocking fails.

**Manual workaround:**

```powershell
Unblock-File -Path "d:\YourProject\bin\2026\*.dll"
```

Or move your project to a local directory like `C:\Projects\`.

---

#### Case 2: Native P/Invoke in Collectible ALC (Revit 2025+, .NET 8)

```
Could not load file or assembly 'Xbim.Ifc, Version=6.0.0.0, Culture=neutral, PublicKeyToken=11e3655e576ec5a9'.
Operation is not supported. (0x80131515)
```

On Revit 2025+ (.NET 8), RevitCommandRunner loads plugin DLLs into a *collectible* `AssemblyLoadContext` so assemblies can be unloaded and memory reclaimed after each run. The .NET runtime enforces a hard restriction: **assemblies with native P/Invoke cannot be loaded into a collectible context.** The runtime cannot guarantee the lifetime of a native DLL (e.g., `esent.dll`) and refuses to load it.

This affects any plugin that depends on libraries using native interop, most commonly:

| Library | Native dependency |
|---|---|
| Xbim.Ifc v6 | `Xbim.IO.Esent` → `esent.dll` (Windows ESENT engine) |
| Any `[DllImport]` assembly | The referenced native DLL |

**Automatic fix:** RevitCommandRunner catches the `NotSupportedException`, logs a warning, and retries the same command with a *non-collectible* context. The command runs successfully on the second attempt. You will see this message in the logs:

```
[Warning] Collectible ALC failed (native P/Invoke dependency, e.g. Xbim Esent). Retrying with non-collectible context.
```

**Trade-off:** Assemblies that fall back to non-collectible loading are not unloaded after execution. Memory is held until Revit restarts. This is the same behavior as Revit 2024 and earlier. Pure managed command DLLs (no native interop) are unaffected and continue to use collectible loading with full unloading support.

---

**Implementation references:**

- [`AssemblyLoaderV2.cs`](src/RevitCommandRunner/Utils/AssemblyLoaderV2.cs) - `CollectibleAssemblyLoadContext` and `NonCollectibleAssemblyLoadContext`
- [`CommandExecutor.cs`](src/RevitCommandRunner/Core/CommandExecutor.cs) - `LoadAndExecute` with collectible→non-collectible retry and `IsNativePInvokeCollectibleError`
