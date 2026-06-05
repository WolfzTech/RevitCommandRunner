# Quick Reinstall Script for RevitCommandRunner
# Run this after closing Revit to update the add-in

$ErrorActionPreference = "Stop"

Write-Host "======================================" -ForegroundColor Cyan
Write-Host "RevitCommandRunner Quick Update" -ForegroundColor Cyan
Write-Host "======================================" -ForegroundColor Cyan
Write-Host ""

# Check if Revit is running
$revitProcess = Get-Process -Name "Revit" -ErrorAction SilentlyContinue
if ($revitProcess) {
    Write-Host "ERROR: Revit is currently running!" -ForegroundColor Red
    Write-Host "Please close Revit 2026 before updating." -ForegroundColor Yellow
    Write-Host ""
    Write-Host "Running Revit instances:" -ForegroundColor Yellow
    $revitProcess | Select-Object Id, StartTime, Path | Format-Table
    exit 1
}

Write-Host "✓ Revit is not running" -ForegroundColor Green
Write-Host ""

# Source and destination paths
$buildPath = "D:\RevitCommandRunner\build\Revit2026"
$installPath = "$env:APPDATA\Autodesk\ApplicationPlugins\RevitCommandRunner.bundle\Contents\2026"

Write-Host "Copying updated files..." -ForegroundColor Cyan
Write-Host "  From: $buildPath" -ForegroundColor Gray
Write-Host "  To:   $installPath" -ForegroundColor Gray
Write-Host ""

# Copy all files
Copy-Item -Path "$buildPath\*" -Destination "$installPath" -Recurse -Force

# Verify the update
$dll = Get-Item "$installPath\RevitCommandRunner.dll"
Write-Host "✓ Update complete!" -ForegroundColor Green
Write-Host ""
Write-Host "Updated DLL Info:" -ForegroundColor Cyan
Write-Host "  File: $($dll.Name)" -ForegroundColor Gray
Write-Host "  Size: $($dll.Length) bytes" -ForegroundColor Gray
Write-Host "  Modified: $($dll.LastWriteTime)" -ForegroundColor Gray
Write-Host ""

Write-Host "======================================" -ForegroundColor Cyan
Write-Host "Next Steps:" -ForegroundColor Yellow
Write-Host "  1. Start Revit 2026" -ForegroundColor White
Write-Host "  2. Open your project" -ForegroundColor White
Write-Host "  3. Run your IFC import command via MCP" -ForegroundColor White
Write-Host "  4. The assembly loading fix is now active!" -ForegroundColor White
Write-Host "======================================" -ForegroundColor Cyan
