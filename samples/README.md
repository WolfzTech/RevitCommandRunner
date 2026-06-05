# RevitCommandRunner Sample Project

This sample demonstrates how to create a Revit plugin that works with the RevitCommandRunner MCP server, enabling AI agents to execute commands in Revit.

## Overview

This sample project includes several example commands that demonstrate:

1. **Basic information retrieval** - Getting document info, element counts
2. **Element creation** - Creating walls, floors, and other elements
3. **Element modification** - Moving, rotating, and updating elements
4. **Data extraction** - Exporting element data to JSON
5. **View operations** - Creating views, applying view templates
6. **Error handling** - Showing how to handle and report errors

## Project Structure

```
samples/
├── SampleRevitPlugin/
│   ├── SampleRevitPlugin.csproj
│   ├── Commands/
│   │   ├── GetDocumentInfoCommand.cs
│   │   ├── CreateWallCommand.cs
│   │   ├── CountElementsCommand.cs
│   │   ├── ExportElementsToJsonCommand.cs
│   │   └── Create3DViewCommand.cs
│   └── Utils/
│       └── JsonHelper.cs
└── README.md (this file)
```

## Building the Sample

### Prerequisites

- Windows
- Autodesk Revit 2021-2027 installed
- .NET SDK 8.0+
- RevitCommandRunner installed (via the installer)

### Build Steps

1. Open the solution in Visual Studio or use the command line:

```cmd
cd samples\SampleRevitPlugin
dotnet build -c Release
```

2. The DLL will be output to:
```
samples\SampleRevitPlugin\bin\Release\net8.0\SampleRevitPlugin.dll
```

## Using with AI Agents

Once built, AI agents can execute commands from this sample plugin via the MCP server:

### Example 1: Get Document Information

```typescript
// AI agent calls via MCP
execute_revit_command({
  dllPath: "D:\\RevitCommandRunner\\samples\\SampleRevitPlugin\\bin\\Release\\net8.0\\SampleRevitPlugin.dll",
  commandClassName: "SampleRevitPlugin.Commands.GetDocumentInfoCommand"
})
```

### Example 2: Create a Wall

```typescript
execute_revit_command({
  dllPath: "D:\\RevitCommandRunner\\samples\\SampleRevitPlugin\\bin\\Release\\net8.0\\SampleRevitPlugin.dll",
  commandClassName: "SampleRevitPlugin.Commands.CreateWallCommand",
  args: ["0", "0", "0", "10", "0", "0", "10"]
})
```

### Example 3: Count Elements by Category

```typescript
execute_revit_command({
  dllPath: "D:\\RevitCommandRunner\\samples\\SampleRevitPlugin\\bin\\Release\\net8.0\\SampleRevitPlugin.dll",
  commandClassName: "SampleRevitPlugin.Commands.CountElementsCommand",
  args: ["Walls"]
})
```

## Command Interface

All commands in this sample implement `IExternalCommandWithUIApp` for full access to the UIApplication:

```csharp
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using RevitCommandRunner.Core;

public class MyCommand : IExternalCommandWithUIApp
{
    public Result Execute(UIApplication app, ref string message, ElementSet elements)
    {
        var doc = app.ActiveUIDocument.Document;
        
        // Your command logic here
        
        message = "Command completed successfully";
        return Result.Succeeded;
    }
}
```

## Returning Custom Data

Commands can return structured data via the `message` parameter. The MCP server will parse JSON and include it in the result:

```csharp
public Result Execute(UIApplication app, ref string message, ElementSet elements)
{
    var data = new {
        documentName = doc.Title,
        elementCount = new FilteredElementCollector(doc).WhereElementIsNotElementType().Count(),
        timestamp = DateTime.Now.ToString("o")
    };
    
    message = JsonConvert.SerializeObject(data, Formatting.Indented);
    return Result.Succeeded;
}
```

## AI Agent Workflow Example

Here's a typical workflow an AI agent might follow:

1. **Check Revit Status**
   ```typescript
   check_revit_status()
   ```

2. **Execute Command**
   ```typescript
   execute_revit_command({
     dllPath: "...",
     commandClassName: "...",
     timeoutSeconds: 30
   })
   ```

3. **Process Result**
   - The MCP server returns a `CommandResult` object
   - Check `success` field
   - Read `message` for returned data
   - Check `logs` for debug output
   - Handle `exception` if present

4. **Iterate if Needed**
   - If command fails, AI can fix the code
   - Rebuild the DLL
   - Execute again without restarting Revit

## Best Practices

1. **Use Transactions**
   - Always wrap modifications in transactions
   - Use `using` statements for proper disposal

2. **Error Handling**
   - Catch exceptions and set meaningful error messages
   - Return `Result.Failed` for recoverable errors
   - Return `Result.Cancelled` for user-cancelled operations

3. **Return Structured Data**
   - Use JSON for complex return values
   - Include relevant IDs, names, and metadata
   - Make it easy for AI to parse and understand

4. **Logging**
   - Use `TaskDialog.Show()` sparingly (blocks execution)
   - Return diagnostic info in the message string
   - Consider using the CustomData dictionary in CommandResult

5. **Performance**
   - Set appropriate timeouts for long-running operations
   - Use filtered element collectors efficiently
   - Avoid unnecessary document regenerations

## Troubleshooting

### Command Not Found
- Verify the DLL path is absolute and correct
- Ensure the class name is fully qualified (namespace.classname)
- Check that the class implements `IExternalCommand` or `IExternalCommandWithUIApp`

### Timeout Errors
- Increase the `timeoutSeconds` parameter
- Check if Revit is hanging or waiting for user input
- Avoid using modal dialogs in commands

### Build Errors
- Ensure correct Revit API NuGet package version
- Check that .NET target framework matches
- Verify RevitCommandRunner is installed

## Additional Resources

- [Revit API Documentation](https://www.revitapidocs.com/)
- [RevitCommandRunner Repository](https://github.com/yourusername/RevitCommandRunner)
- [MCP Protocol Specification](https://modelcontextprotocol.io/)

## License

This sample code is provided as-is for demonstration purposes.
