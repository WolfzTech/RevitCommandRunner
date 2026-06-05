# Diagnostic Script - Check if Assembly Loading Fix is Active
# Run this to verify the updated RevitCommandRunner code contains the fix

$ErrorActionPreference = "Stop"

Write-Host "======================================" -ForegroundColor Cyan
Write-Host "Assembly Loading Fix Verification" -ForegroundColor Cyan
Write-Host "======================================" -ForegroundColor Cyan
Write-Host ""

# Check installed DLL
$installPath = "$env:APPDATA\Autodesk\ApplicationPlugins\RevitCommandRunner.bundle\Contents\2026"
$dllPath = "$installPath\RevitCommandRunner.dll"

if (!(Test-Path $dllPath)) {
    Write-Host "ERROR: RevitCommandRunner.dll not found!" -ForegroundColor Red
    Write-Host "Expected: $dllPath" -ForegroundColor Yellow
    exit 1
}

$dll = Get-Item $dllPath
Write-Host "Installed DLL:" -ForegroundColor Cyan
Write-Host "  Path: $($dll.FullName)" -ForegroundColor Gray
Write-Host "  Size: $($dll.Length) bytes" -ForegroundColor Gray
Write-Host "  Modified: $($dll.LastWriteTime)" -ForegroundColor Gray
Write-Host ""

# Check source DLL
$buildPath = "D:\RevitCommandRunner\build\Revit2026\RevitCommandRunner.dll"
if (Test-Path $buildPath) {
    $sourceDll = Get-Item $buildPath
    Write-Host "Built DLL:" -ForegroundColor Cyan
    Write-Host "  Path: $($sourceDll.FullName)" -ForegroundColor Gray
    Write-Host "  Size: $($sourceDll.Length) bytes" -ForegroundColor Gray
    Write-Host "  Modified: $($sourceDll.LastWriteTime)" -ForegroundColor Gray
    Write-Host ""
    
    if ($dll.LastWriteTime -lt $sourceDll.LastWriteTime) {
        Write-Host "⚠ WARNING: Installed version is OLDER than built version!" -ForegroundColor Yellow
        Write-Host "Run Quick-Update.ps1 to install the latest build." -ForegroundColor Yellow
        Write-Host ""
    } elseif ($dll.Length -ne $sourceDll.Length) {
        Write-Host "⚠ WARNING: File sizes don't match!" -ForegroundColor Yellow
        Write-Host "Run Quick-Update.ps1 to sync the files." -ForegroundColor Yellow
        Write-Host ""
    } else {
        Write-Host "✓ Installed version matches build!" -ForegroundColor Green
        Write-Host ""
    }
}

# Check source code for the fix
$sourceFile = "D:\RevitCommandRunner\src\RevitCommandRunner\Utils\AssemblyLoaderV2.cs"
if (Test-Path $sourceFile) {
    $sourceCode = Get-Content $sourceFile -Raw
    
    Write-Host "Source Code Verification:" -ForegroundColor Cyan
    
    # Check for TryUnblockFile method
    if ($sourceCode -match "public static void TryUnblockFile") {
        Write-Host "  ✓ TryUnblockFile method exists" -ForegroundColor Green
    } else {
        Write-Host "  ✗ TryUnblockFile method NOT FOUND" -ForegroundColor Red
    }
    
    # Check for Zone.Identifier removal
    if ($sourceCode -match "Zone\.Identifier") {
        Write-Host "  ✓ Zone.Identifier unblocking code exists" -ForegroundColor Green
    } else {
        Write-Host "  ✗ Zone.Identifier code NOT FOUND" -ForegroundColor Red
    }
    
    # Check for 0x80131515 error handling
    if ($sourceCode -match "0x80131515") {
        Write-Host "  ✓ LOAD_FROM_BLOCKED_ZONE error handler exists" -ForegroundColor Green
    } else {
        Write-Host "  ✗ Error handler NOT FOUND" -ForegroundColor Red
    }
    
    # Check for LoadFromStream fallback
    if ($sourceCode -match "LoadFromStream") {
        Write-Host "  ✓ Byte-stream fallback exists" -ForegroundColor Green
    } else {
        Write-Host "  ✗ Byte-stream fallback NOT FOUND" -ForegroundColor Red
    }
    
    Write-Host ""
}

# Check CommandExecutor for enhanced resolver
$executorFile = "D:\RevitCommandRunner\src\RevitCommandRunner\Core\CommandExecutor.cs"
if (Test-Path $executorFile) {
    $executorCode = Get-Content $executorFile -Raw
    
    Write-Host "CommandExecutor Verification:" -ForegroundColor Cyan
    
    if ($executorCode -match "AssemblyLoaderV2\.TryUnblockFile") {
        Write-Host "  ✓ AppDomain resolver uses TryUnblockFile" -ForegroundColor Green
    } else {
        Write-Host "  ✗ AppDomain resolver NOT enhanced" -ForegroundColor Red
    }
    
    if ($executorCode -match "0x80131515.*byte.*assemblyBytes") {
        Write-Host "  ✓ Byte-stream fallback in resolver exists" -ForegroundColor Green
    } else {
        Write-Host "  ✗ Resolver fallback NOT FOUND" -ForegroundColor Red
    }
    
    Write-Host ""
}

Write-Host "======================================" -ForegroundColor Cyan
Write-Host "Summary:" -ForegroundColor Yellow
Write-Host ""
Write-Host "If all checks are green (✓), the fix is in the source code" -ForegroundColor White
Write-Host "and has been built into the DLL." -ForegroundColor White
Write-Host ""
Write-Host "To activate the fix in Revit:" -ForegroundColor Yellow
Write-Host "  1. Close Revit completely" -ForegroundColor White
Write-Host "  2. Run Quick-Update.ps1 (if needed)" -ForegroundColor White
Write-Host "  3. Restart Revit" -ForegroundColor White
Write-Host "  4. Test your IFC import command" -ForegroundColor White
Write-Host "======================================" -ForegroundColor Cyan
