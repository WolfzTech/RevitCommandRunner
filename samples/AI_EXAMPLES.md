# Sample AI Interaction Script

This document demonstrates how an AI agent would interact with the RevitCommandRunner MCP to perform common tasks.

## Example 1: Getting Started - Document Information

First, check if Revit is running and ready:

```javascript
// Check Revit status
await mcp.call("check_revit_status");

// Response:
{
  "ready": true,
  "queueDirectory": "C:\\Users\\...\\AppData\\Local\\RevitCommandRunner",
  "message": "Revit is ready to accept commands"
}
```

Then get basic document information:

```javascript
// Execute GetDocumentInfoCommand
await mcp.call("execute_revit_command", {
  dllPath: "D:\\RevitCommandRunner\\samples\\SampleRevitPlugin\\bin\\Release\\net8.0\\SampleRevitPlugin.dll",
  commandClassName: "SampleRevitPlugin.Commands.GetDocumentInfoCommand",
  timeoutSeconds: 30
});

// Response:
{
  "id": "mcp-1234567890-abc123",
  "success": true,
  "result": "Succeeded",
  "message": {
    "title": "My Project",
    "pathName": "C:\\Projects\\MyProject.rvt",
    "totalElements": 1543,
    "walls": 45,
    "doors": 12,
    "windows": 18
  },
  "executionTimeMs": 125
}
```

## Example 2: Creating Elements

Create a wall by providing coordinates:

```javascript
// Create a wall from (0,0,0) to (10,0,0) with height 10 feet
await mcp.call("execute_revit_command", {
  dllPath: "D:\\RevitCommandRunner\\samples\\SampleRevitPlugin\\bin\\Release\\net8.0\\SampleRevitPlugin.dll",
  commandClassName: "SampleRevitPlugin.Commands.CreateWallCommand",
  args: ["0", "0", "0", "10", "0", "0", "10"],
  timeoutSeconds: 30
});

// Response:
{
  "success": true,
  "wallId": 123456,
  "startPoint": { "x": 0, "y": 0, "z": 0 },
  "endPoint": { "x": 10, "y": 0, "z": 0 },
  "height": 10,
  "length": 10,
  "wallTypeName": "Generic - 8\""
}
```

## Example 3: Counting Elements

Count all walls in the project:

```javascript
await mcp.call("execute_revit_command", {
  dllPath: "D:\\RevitCommandRunner\\samples\\SampleRevitPlugin\\bin\\Release\\net8.0\\SampleRevitPlugin.dll",
  commandClassName: "SampleRevitPlugin.Commands.CountElementsCommand",
  args: ["Walls"]
});

// Response:
{
  "success": true,
  "category": "Walls",
  "count": 46,
  "documentName": "My Project"
}
```

## Example 4: Exporting Data

Export wall data to JSON:

```javascript
await mcp.call("execute_revit_command", {
  dllPath: "D:\\RevitCommandRunner\\samples\\SampleRevitPlugin\\bin\\Release\\net8.0\\SampleRevitPlugin.dll",
  commandClassName: "SampleRevitPlugin.Commands.ExportElementsToJsonCommand",
  args: ["Walls", "10"]
});

// Response:
{
  "success": true,
  "category": "Walls",
  "totalElements": 46,
  "exportedElements": 10,
  "elements": [
    {
      "id": 123456,
      "name": "Basic Wall",
      "category": "Walls",
      "level": "Level 1",
      "location": {
        "start": { "x": 0, "y": 0, "z": 0 },
        "end": { "x": 10, "y": 0, "z": 0 },
        "length": 10,
        "type": "curve"
      },
      "parameters": {
        "Length": 10.0,
        "Height": 10.0,
        "Volume": 66.67
      }
    }
  ]
}
```

## Example 5: Creating Views

Create a new 3D view:

```javascript
await mcp.call("execute_revit_command", {
  dllPath: "D:\\RevitCommandRunner\\samples\\SampleRevitPlugin\\bin\\Release\\net8.0\\SampleRevitPlugin.dll",
  commandClassName: "SampleRevitPlugin.Commands.Create3DViewCommand",
  args: ["My AI Generated View"]
});

// Response:
{
  "success": true,
  "viewId": 789012,
  "viewName": "My AI Generated View",
  "viewType": "3D Isometric",
  "detailLevel": "Medium",
  "displayStyle": "Shading"
}
```

## Example 6: Modifying Elements

Modify an element's parameter:

```javascript
await mcp.call("execute_revit_command", {
  dllPath: "D:\\RevitCommandRunner\\samples\\SampleRevitPlugin\\bin\\Release\\net8.0\\SampleRevitPlugin.dll",
  commandClassName: "SampleRevitPlugin.Commands.ModifyElementCommand",
  args: ["123456", "Comments", "Modified by AI"]
});

// Response:
{
  "success": true,
  "elementId": 123456,
  "elementName": "Basic Wall",
  "parameterName": "Comments",
  "parameterType": "String",
  "newValue": "Modified by AI"
}
```

## Example 7: Error Handling

When a command fails:

```javascript
await mcp.call("execute_revit_command", {
  dllPath: "D:\\RevitCommandRunner\\samples\\SampleRevitPlugin\\bin\\Release\\net8.0\\SampleRevitPlugin.dll",
  commandClassName: "SampleRevitPlugin.Commands.CreateWallCommand",
  args: ["invalid", "args"]
});

// Response:
{
  "id": "mcp-1234567890-def456",
  "success": false,
  "result": "Failed",
  "message": "Invalid arguments. Expected: startX startY startZ endX endY endZ [height]",
  "executionTimeMs": 25,
  "exception": null
}
```

## Example 8: Iterative Development

AI can rebuild and retry commands:

1. First attempt fails:
```javascript
// Command fails with error
{
  "success": false,
  "message": "Element not found"
}
```

2. AI analyzes the error and modifies the code

3. AI rebuilds the DLL:
```bash
dotnet build -c Release
```

4. AI retries with the fixed command:
```javascript
// Command now succeeds
{
  "success": true,
  "message": "Operation completed"
}
```

## Example 9: Complex Workflow

Create multiple walls forming a room:

```javascript
// Create four walls
const walls = [
  { start: [0, 0, 0], end: [20, 0, 0] },   // South wall
  { start: [20, 0, 0], end: [20, 15, 0] }, // East wall
  { start: [20, 15, 0], end: [0, 15, 0] }, // North wall
  { start: [0, 15, 0], end: [0, 0, 0] }    // West wall
];

for (const wall of walls) {
  await mcp.call("execute_revit_command", {
    dllPath: "D:\\RevitCommandRunner\\samples\\SampleRevitPlugin\\bin\\Release\\net8.0\\SampleRevitPlugin.dll",
    commandClassName: "SampleRevitPlugin.Commands.CreateWallCommand",
    args: [...wall.start, ...wall.end, "10"]
  });
}

// Verify the count
await mcp.call("execute_revit_command", {
  dllPath: "D:\\RevitCommandRunner\\samples\\SampleRevitPlugin\\bin\\Release\\net8.0\\SampleRevitPlugin.dll",
  commandClassName: "SampleRevitPlugin.Commands.CountElementsCommand",
  args: ["Walls"]
});
```

## Tips for AI Agents

1. Always check Revit status before executing commands
2. Use appropriate timeouts for long-running operations
3. Parse JSON responses to extract relevant data
4. Handle errors gracefully and provide context
5. Build absolute paths for DLL files
6. Use structured data in command results
7. Iterate and improve based on errors
8. Keep track of created element IDs for future operations
