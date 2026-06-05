# Deploy Updated RevitCommandRunner to Revit 2026

## What Changed

**Critical Fix**: For Revit 2026 (.NET 8), the assembly loader now:
1. **Loads directly from your project path** (no temp copy needed - we have true unloading!)
2. **Automatically unblocks** your DLL by removing `Zone.Identifier` before loading
3. **Falls back to byte-stream loading** if unblocking fails
4. **Applies same logic to all dependencies** (WT.RevitUtils.dll, GeometryGymIFCcore.dll, etc.)

This fixes the `0x80131515` error when loading DLLs from cloud-synced folders.

## Deployment Steps

### 1. Close Revit 2026
```powershell
# Check if Revit is running
Get-Process -Name "Revit" -ErrorAction SilentlyContinue

# If running, close it completely
```

### 2. Copy Updated Files
Run from PowerShell:

```powershell
Copy-Item -Path "D:\RevitCommandRunner\build\Revit2026\*" `
          -Destination "$env:APPDATA\Autodesk\ApplicationPlugins\RevitCommandRunner.bundle\Contents\2026" `
          -Recurse -Force
```

Or use the quick update script:
```powershell
pwsh -ExecutionPolicy Bypass -File "d:\RevitCommandRunner\Quick-Update.ps1"
```

### 3. Verify Update
```powershell
Get-Item "$env:APPDATA\Autodesk\ApplicationPlugins\RevitCommandRunner.bundle\Contents\2026\RevitCommandRunner.dll" | 
    Select-Object Name, Length, LastWriteTime
```

Expected: `LastWriteTime` should be today (June 5, 2026) around 12:16 AM

### 4. Restart Revit 2026
Launch Revit normally. The updated RevitCommandRunner will load automatically.

### 5. Test Your IFC Import
Run your MCP command that uses IFCImport.dll. You should see console output like:

```
[Info] Unblocked file: d:\WeDoProjects\WeDoProjects\Import-MagiCAD-IFC\bin\2026\IFCImport.dll
[Info] Unblocked file: d:\WeDoProjects\WeDoProjects\Import-MagiCAD-IFC\bin\2026\WT.RevitUtils.dll
[Info] Unblocked file: d:\WeDoProjects\WeDoProjects\Import-MagiCAD-IFC\bin\2026\GeometryGymIFCcore.dll
```

Or if byte-stream fallback is used:
```
[Warning] Assembly blocked by Windows security. Using byte stream loading: IFCImport.dll
```

**Either message means the fix is working!**

The `0x80131515` error should be gone.

## What's Different Now

### Before (Broken)
```
User Command → RevitCommandRunner
                ↓
              Copy to Temp (Zone.Identifier copied too!)
                ↓
              Try LoadFromAssemblyPath
                ↓
              ERROR: 0x80131515 ❌
```

### After (Fixed)
```
User Command → RevitCommandRunner (Revit 2026)
                ↓
              Load DIRECTLY from your project path
                ↓
              Unblock file (remove Zone.Identifier)
                ↓
              Try LoadFromAssemblyPath ✓
                ↓
              If blocked: LoadFromStream ✓
```

## Files Modified

- [CommandExecutor.cs](file:///d:/RevitCommandRunner/src/RevitCommandRunner/Core/CommandExecutor.cs#L149-L170) - Skip temp copy for .NET 8+
- [AssemblyLoaderV2.cs](file:///d:/RevitCommandRunner/src/RevitCommandRunner/Utils/AssemblyLoaderV2.cs) - Unblock + byte-stream fallback
- [AssemblyLoader.cs](file:///d:/RevitCommandRunner/src/RevitCommandRunner/Utils/AssemblyLoader.cs) - Unblock temp copies for .NET Framework

## If Issues Persist

If you still get errors after deployment:

1. **Verify the DLL timestamp** matches the build time
2. **Check Revit's console output** for unblocking messages
3. **Manually unblock all DLLs** as a last resort:
   ```powershell
   Unblock-File -Path "d:\WeDoProjects\WeDoProjects\Import-MagiCAD-IFC\bin\2026\*.dll"
   ```
4. **Move project out of OneDrive** to `C:\Projects\` if nothing else works
