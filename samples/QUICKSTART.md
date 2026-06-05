# Quick Start Guide

This guide will help you get started with the SampleRevitPlugin and test it with AI agents.

## Prerequisites

1. Install RevitCommandRunner using the installer
2. Have Revit 2021-2027 installed
3. Have .NET SDK 8.0+ installed

## Build the Sample

Open PowerShell and navigate to the sample directory:

```powershell
cd D:\RevitCommandRunner\samples\SampleRevitPlugin
dotnet build -c Release
```

The DLL will be output to:
```
samples\SampleRevitPlugin\bin\Release\net8.0\SampleRevitPlugin.dll
```

## Test with Claude Code or Other AI

1. Open Revit with a project
2. Ensure RevitCommandRunner is loaded (you should see it in Add-Ins)
3. Ask your AI assistant:

### Example Prompts

**Get document information:**
```
Can you execute the GetDocumentInfoCommand from the sample plugin at 
D:\RevitCommandRunner\samples\SampleRevitPlugin\bin\Release\net8.0\SampleRevitPlugin.dll
to show me information about my Revit document?
```

**Create a wall:**
```
Create a 20-foot long wall in my Revit project using the CreateWallCommand. 
The wall should start at origin (0,0,0) and go to (20,0,0) with a height of 12 feet.
```

**Count elements:**
```
How many walls are in my current Revit project? Use the CountElementsCommand.
```

**Export data:**
```
Export all door information to JSON using the ExportElementsToJsonCommand.
Limit it to 20 doors.
```

**Create a 3D view:**
```
Create a new 3D view called "AI Analysis View" using the Create3DViewCommand.
```

## Testing Commands Manually

You can also test commands using the MCP tools directly:

### 1. Check Revit Status

```javascript
check_revit_status()
```

### 2. Execute a Command

```javascript
execute_revit_command({
  dllPath: "D:\\RevitCommandRunner\\samples\\SampleRevitPlugin\\bin\\Release\\net8.0\\SampleRevitPlugin.dll",
  commandClassName: "SampleRevitPlugin.Commands.GetDocumentInfoCommand",
  timeoutSeconds: 30
})
```

### 3. View Recent Results

```javascript
list_recent_results({ limit: 5 })
```

## Available Commands

| Command | Description | Arguments |
|---------|-------------|-----------|
| `GetDocumentInfoCommand` | Get basic document info | None |
| `CreateWallCommand` | Create a wall | startX, startY, startZ, endX, endY, endZ, height |
| `CountElementsCommand` | Count elements by category | categoryName (optional) |
| `ExportElementsToJsonCommand` | Export element data | categoryName (optional), maxElements (optional) |
| `Create3DViewCommand` | Create 3D view | viewName (optional), templateName (optional) |
| `ModifyElementCommand` | Modify element parameters | elementId, parameterName, newValue |

## Troubleshooting

### Build Errors

**Error: RevitCommandRunner.Core.dll not found**

Solution: Install RevitCommandRunner first. The installer places `RevitCommandRunner.Core.dll` in:
```
%APPDATA%\Autodesk\ApplicationPlugins\RevitCommandRunner.bundle\Contents\
```

**Error: Revit API package not found**

Solution: The project uses NuGet to pull Revit API packages. Ensure you have internet connectivity and run:
```powershell
dotnet restore
```

### Runtime Errors

**Error: Timeout waiting for result**

Solutions:
- Ensure Revit is running
- Check that RevitCommandRunner is loaded in Revit
- Increase the timeout value
- Check the queue directory exists: `%LOCALAPPDATA%\RevitCommandRunner`

**Error: Command class not found**

Solutions:
- Verify the DLL path is absolute and correct
- Ensure the class name includes the namespace
- Check that the DLL was built successfully

**Error: No active document**

Solution: Open a Revit project before executing commands. Commands need an active document.

## Next Steps

1. **Explore the Code**: Review each command to understand the patterns
2. **Create Your Own**: Use these commands as templates for your own
3. **Extend Functionality**: Add new commands for your specific needs
4. **Integrate with AI**: Build workflows that leverage AI to automate Revit tasks

## Build for Different Revit Versions

To build for a specific Revit version:

```powershell
dotnet build -c Release -p:RevitVersion=2024
```

Supported versions: 2021, 2022, 2023, 2024, 2025, 2026, 2027

## Advanced Usage

### Custom Return Data

Commands can return structured JSON data:

```csharp
var result = new {
    customField = "value",
    nestedData = new { 
        field1 = 123,
        field2 = "test"
    }
};
message = JsonConvert.SerializeObject(result, Formatting.Indented);
```

### Using the JsonHelper

```csharp
using SampleRevitPlugin.Utils;

public Result Execute(UIApplication app, ref string message, ElementSet elements)
{
    // Get arguments easily
    string name = JsonHelper.GetArg(0, "default");
    JsonHelper.TryGetIntArg(1, out int count);
    
    // Return success result
    message = JsonHelper.SuccessResult(new { 
        name = name, 
        count = count 
    });
    return Result.Succeeded;
}
```

## Support

For issues or questions:
- Review the [main README](../README.md)
- Check the [AI Examples](AI_EXAMPLES.md)
- Review Revit API documentation at [revitapidocs.com](https://www.revitapidocs.com)
