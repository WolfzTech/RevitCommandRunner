#!/usr/bin/env node

import { Server } from "@modelcontextprotocol/sdk/server/index.js";
import { StdioServerTransport } from "@modelcontextprotocol/sdk/server/stdio.js";
import {
  CallToolRequestSchema,
  ListToolsRequestSchema,
  Tool,
} from "@modelcontextprotocol/sdk/types.js";
import { spawn } from "child_process";
import { promises as fs } from "fs";
import * as path from "path";
import * as os from "os";

// Configuration
const QUEUE_DIR = path.join(os.homedir(), "AppData", "Local", "RevitCommandRunner");
const QUEUE_FILE = path.join(QUEUE_DIR, "command-queue.json");
const RESULTS_DIR = path.join(QUEUE_DIR, "results");
const SERVER_VERSION = "1.3.0";
const INSTANCES_DIR = path.join(QUEUE_DIR, "instances");
const ISSUES_DIR = path.join(QUEUE_DIR, "issues");

const SERVER_INSTRUCTIONS = `RevitCommandRunner runs compiled IExternalCommand classes from a DLL inside a running Revit session.

Multiple Revit instances (e.g. Revit 2024 and Revit 2027) can run at the same time. Each one has its own instanceId ("Revit<year>-<pid>").
- Call list_revit_instances first to see what is running: Revit version, build, PID, busy/idle status, active and open documents.
- Pass instanceId (or revitVersion) to execute_revit_command whenever more than one instance is running. If the user did not say which Revit to use and several are running, ask them instead of guessing - they may be working in one of them.
- Build the command DLL against the Revit API version of the instance you target.

Built-in view tools need no DLL: list_views, get_view_info, activate_view, set_view_properties, set_view_camera, create_3d_view and capture_view. They act on the active document of the target instance.
- capture_view returns the rendered view as an image you can look at. Use it to check the result of camera or property changes and iterate (e.g. orbit, capture again).
- An existing 3D view cannot be switched between perspective and isometric; use create_3d_view with perspective true/false (it copies the camera of the active or given 3D view).
- Lengths default to feet (Revit internal units); pass units: "mm" or "m" to work in metric.
- run_csharp compiles and runs a C# method body inside Revit (no project or DLL needed) and returns its return value as JSON. Prefer it for queries and small model edits; build a DLL for large, multi-file or reusable commands. It is off unless the user enabled it in the installer; if it reports that it is off, tell the user rather than retrying.
- Use transaction: "rollback" to try out model changes without keeping them.
- Commands built into a DLL can also return images: put an absolute file path in customData.imagePath (or a list in customData.imagePaths) and the image is returned with the result.

Problems with the add-in itself: if you hit anything that looks like a bug, limitation, confusing behaviour or missing feature of RevitCommandRunner (the add-in, this MCP server, the queue/result files, assembly loading, timeouts, wrong or missing instance info, unclear errors) rather than a bug in the user's own command code, do two things:
1. Tell the user plainly in your reply, so they can improve the add-in.
2. Call report_addin_issue with what happened, what you expected, and the details needed to reproduce it.
Do not silently work around add-in problems.`;

interface CommandRequest {
  id: string;
  timestamp: string;
  dll?: string;
  command?: string;
  builtin?: string;
  params?: Record<string, any>;
  args?: string[];
  metadata?: Record<string, any>;
}

interface CommandResult {
  id: string;
  instanceId?: string;
  revitVersion?: string;
  success: boolean;
  result: string;
  message: string;
  executionTimeMs: number;
  timestamp: string;
  logs: string[];
  exception: any;
  customData?: Record<string, any>;
}

interface DocumentSummary {
  title: string;
  path: string;
  isFamilyDocument: boolean;
  isWorkshared: boolean;
}

interface InstanceInfo {
  instanceId: string;
  pid: number;
  processStartTime?: string;
  revitVersion: string;
  versionName: string;
  versionBuild: string;
  subVersion: string;
  addinVersion: string;
  machineName: string;
  userName: string;
  startedAt: string;
  updatedAt: string;
  queueFile: string;
  status: "idle" | "busy" | string;
  currentCommandId?: string | null;
  lastCommandAt?: string | null;
  activeDocument?: DocumentSummary | null;
  openDocuments: DocumentSummary[];
}

// Helper: Is a process with this PID running?
function isProcessAlive(pid: number): boolean {
  if (!pid || pid <= 0) return false;
  try {
    process.kill(pid, 0);
    return true;
  } catch (error: any) {
    // EPERM = exists but we may not signal it
    return error?.code === "EPERM";
  }
}

// Helper: List running Revit instances that registered with the add-in
async function listInstances(): Promise<InstanceInfo[]> {
  let dirs: string[];
  try {
    dirs = await fs.readdir(INSTANCES_DIR);
  } catch {
    return [];
  }

  const instances: InstanceInfo[] = [];
  for (const dir of dirs) {
    try {
      const content = await fs.readFile(path.join(INSTANCES_DIR, dir, "instance.json"), "utf-8");
      const info = JSON.parse(content) as InstanceInfo;
      if (isProcessAlive(info.pid)) instances.push(info);
    } catch {
      // Missing, partially written or stale - skip
    }
  }

  instances.sort((a, b) => a.revitVersion.localeCompare(b.revitVersion) || a.pid - b.pid);
  return instances;
}

function describeInstance(i: InstanceInfo): string {
  const doc = i.activeDocument ? ` - active: ${i.activeDocument.title}` : " - no document open";
  return `${i.instanceId} (${i.versionName || "Revit " + i.revitVersion}, ${i.status})${doc}`;
}

// Helper: Pick the target instance for a command
async function resolveInstance(instanceId?: string, revitVersion?: string): Promise<InstanceInfo> {
  const instances = await listInstances();
  const available = instances.length
    ? `Running instances:\n${instances.map((i) => "- " + describeInstance(i)).join("\n")}`
    : "No Revit instance with RevitCommandRunner is running.";

  if (instanceId) {
    const match = instances.find((i) => i.instanceId.toLowerCase() === instanceId.toLowerCase());
    if (!match) throw new Error(`Revit instance '${instanceId}' is not running.\n${available}`);
    return match;
  }

  let candidates = instances;
  if (revitVersion) {
    const wanted = String(revitVersion).replace(/^revit\s*/i, "").trim();
    candidates = instances.filter((i) => i.revitVersion === wanted);
    if (candidates.length === 0) throw new Error(`No running Revit ${wanted} instance.\n${available}`);
  }

  if (candidates.length === 0) {
    throw new Error(`${available} Start Revit (with the add-in installed) and try again.`);
  }
  if (candidates.length > 1) {
    throw new Error(
      `Multiple Revit instances match. Pass instanceId to choose one (ask the user if unsure which they want).\n` +
        candidates.map((i) => "- " + describeInstance(i)).join("\n")
    );
  }
  return candidates[0];
}

// Helper: Generate unique ID
function generateId(): string {
  return `mcp-${Date.now()}-${Math.random().toString(36).substr(2, 9)}`;
}

// Helper: Execute PowerShell command
async function executePowerShell(script: string): Promise<string> {
  return new Promise((resolve, reject) => {
    const ps = spawn("pwsh", ["-NoProfile", "-Command", script], {
      stdio: ["pipe", "pipe", "pipe"],
    });

    let stdout = "";
    let stderr = "";

    ps.stdout.on("data", (data) => {
      stdout += data.toString();
    });

    ps.stderr.on("data", (data) => {
      stderr += data.toString();
    });

    ps.on("close", (code) => {
      if (code !== 0) {
        reject(new Error(`PowerShell exited with code ${code}: ${stderr}`));
      } else {
        resolve(stdout);
      }
    });
  });
}

// Helper: Wait for result file
async function waitForResult(id: string, timeoutSeconds: number = 60): Promise<CommandResult> {
  const resultPath = path.join(RESULTS_DIR, `results-${id}.json`);
  const startTime = Date.now();
  const timeoutMs = timeoutSeconds * 1000;

  while (Date.now() - startTime < timeoutMs) {
    try {
      const content = await fs.readFile(resultPath, "utf-8");
      const result = JSON.parse(content) as CommandResult;
      return result;
    } catch (error) {
      // File doesn't exist yet, wait and retry
      await new Promise((resolve) => setTimeout(resolve, 500));
    }
  }

  throw new Error(`Timeout waiting for result after ${timeoutSeconds} seconds`);
}

// Helper: List recent results
async function listRecentResults(limit: number = 10, instanceId?: string): Promise<CommandResult[]> {
  try {
    const files = await fs.readdir(RESULTS_DIR);
    const resultFiles = files
      .filter((f) => f.startsWith("results-") && f.endsWith(".json"))
      .sort()
      .reverse();

    const results: CommandResult[] = [];
    for (const file of resultFiles) {
      if (results.length >= limit) break;
      try {
        const content = await fs.readFile(path.join(RESULTS_DIR, file), "utf-8");
        const result = JSON.parse(content) as CommandResult;
        if (instanceId && result.instanceId?.toLowerCase() !== instanceId.toLowerCase()) continue;
        results.push(result);
      } catch (error) {
        // Skip invalid files
      }
    }

    return results;
  } catch (error) {
    return [];
  }
}

// Helper: Execute Revit command from a DLL
async function executeRevitCommand(
  dllPath: string,
  commandClassName: string,
  args?: string[],
  timeoutSeconds: number = 60,
  instanceId?: string,
  revitVersion?: string
): Promise<CommandResult> {
  return sendRequest({ dll: dllPath, command: commandClassName, args: args || [] }, timeoutSeconds, instanceId, revitVersion);
}

// Helper: Run a command built into the add-in (no DLL)
async function executeBuiltin(
  builtin: string,
  params: Record<string, any>,
  timeoutSeconds: number = 60,
  instanceId?: string,
  revitVersion?: string
): Promise<CommandResult> {
  return sendRequest({ builtin, params }, timeoutSeconds, instanceId, revitVersion);
}

// Helper: Queue a request for one Revit instance and wait for its result
async function sendRequest(
  body: Pick<CommandRequest, "dll" | "command" | "args" | "builtin" | "params">,
  timeoutSeconds: number,
  instanceId?: string,
  revitVersion?: string
): Promise<CommandResult> {
  const instance = await resolveInstance(instanceId, revitVersion);

  // Ensure directories exist
  await fs.mkdir(RESULTS_DIR, { recursive: true });

  // Generate request
  const id = generateId();
  const request: CommandRequest = {
    id,
    timestamp: new Date().toISOString(),
    ...body,
    metadata: {
      source: "mcp-server",
      targetInstanceId: instance.instanceId,
    },
  };

  // Write to the instance's queue via temp file + rename so Revit never reads a partial file
  const queueFile = instance.queueFile || path.join(INSTANCES_DIR, instance.instanceId, "command-queue.json");
  const tmpFile = `${queueFile}.${id}.tmp`;
  await fs.writeFile(tmpFile, JSON.stringify(request, null, 2), "utf-8");
  await fs.rename(tmpFile, queueFile);

  // Wait for result
  try {
    return await waitForResult(id, timeoutSeconds);
  } catch (error) {
    const alive = isProcessAlive(instance.pid);
    throw new Error(
      `${error instanceof Error ? error.message : String(error)} (command ${id} sent to ${instance.instanceId}; ` +
        (alive
          ? `Revit is still running and may be busy or showing a dialog - check later with get_command_result)`
          : `that Revit process is no longer running)`)
    );
  }
}

const MAX_IMAGE_BYTES = 8 * 1024 * 1024;
const IMAGE_MIME: Record<string, string> = {
  ".png": "image/png",
  ".jpg": "image/jpeg",
  ".jpeg": "image/jpeg",
  ".gif": "image/gif",
  ".webp": "image/webp",
};

// Helper: Turn a command result into MCP content: the JSON as text, plus any images it points to
// (customData.imagePath or customData.imagePaths) as image content the AI can see.
async function resultContent(result: CommandResult): Promise<any[]> {
  const content: any[] = [{ type: "text", text: JSON.stringify(result, null, 2) }];
  const data = result.customData || {};
  const paths: string[] = [];
  if (typeof data.imagePath === "string") paths.push(data.imagePath);
  if (Array.isArray(data.imagePaths)) paths.push(...data.imagePaths.filter((p: unknown) => typeof p === "string"));

  for (const imagePath of [...new Set(paths)]) {
    const mimeType = IMAGE_MIME[path.extname(imagePath).toLowerCase()];
    if (!mimeType) {
      content.push({ type: "text", text: `Image not attached (unsupported type): ${imagePath}` });
      continue;
    }
    try {
      const stat = await fs.stat(imagePath);
      if (stat.size > MAX_IMAGE_BYTES) {
        content.push({
          type: "text",
          text: `Image not attached (${(stat.size / 1048576).toFixed(1)} MB is over the ${MAX_IMAGE_BYTES / 1048576} MB limit; capture at a smaller width or as jpg): ${imagePath}`,
        });
        continue;
      }
      const bytes = await fs.readFile(imagePath);
      content.push({ type: "image", data: bytes.toString("base64"), mimeType });
    } catch (error) {
      content.push({
        type: "text",
        text: `Image not attached (could not read ${imagePath}: ${error instanceof Error ? error.message : String(error)})`,
      });
    }
  }
  return content;
}

// Helper: Get command result by ID
async function getCommandResult(id: string): Promise<CommandResult> {
  const resultPath = path.join(RESULTS_DIR, `results-${id}.json`);
  const content = await fs.readFile(resultPath, "utf-8");
  return JSON.parse(content);
}

// Helper: Save an add-in issue report for the developers
async function reportAddinIssue(report: {
  title: string;
  description: string;
  severity?: string;
  category?: string;
  stepsToReproduce?: string;
  expectedBehavior?: string;
  actualBehavior?: string;
  commandId?: string;
  instanceId?: string;
  errorMessage?: string;
  suggestion?: string;
}): Promise<{ id: string; file: string }> {
  await fs.mkdir(ISSUES_DIR, { recursive: true });
  const now = new Date();
  const id = `issue-${now.toISOString().replace(/[-:T]/g, "").slice(0, 14)}-${Math.random().toString(36).slice(2, 6)}`;

  let instance: InstanceInfo | undefined;
  if (report.instanceId) {
    instance = (await listInstances()).find((i) => i.instanceId.toLowerCase() === report.instanceId!.toLowerCase());
  }
  let commandResult: CommandResult | undefined;
  if (report.commandId) {
    try {
      commandResult = await getCommandResult(report.commandId);
    } catch {
      // Result may not exist (e.g. timeout)
    }
  }

  const record = {
    id,
    reportedAt: now.toISOString(),
    source: "mcp-server",
    mcpServerVersion: SERVER_VERSION,
    ...report,
    instance,
    commandResult,
  };

  const file = path.join(ISSUES_DIR, `${id}.json`);
  await fs.writeFile(file, JSON.stringify(record, null, 2), "utf-8");
  return { id, file };
}

const instanceSelectorProps = {
  instanceId: {
    type: "string",
    description:
      "Target Revit instance id from list_revit_instances (e.g. Revit2024-12345). Required when several Revit instances are running, unless revitVersion uniquely identifies one.",
  },
  revitVersion: {
    type: "string",
    description: "Target Revit major version (e.g. 2024). Used when instanceId is not given.",
  },
};

const unitsProp = {
  units: {
    type: "string",
    enum: ["ft", "in", "mm", "cm", "m"],
    description: "Length units for points, distances and returned coordinates (default ft, Revit internal units)",
  },
};
const viewProp = {
  viewId: {
    type: "string",
    description: "View element id or exact view name (see list_views). Defaults to the active view.",
  },
};
const timeoutProp = {
  timeoutSeconds: { type: "number", description: "Maximum time to wait (default: 60)", default: 60 },
};
const point3 = (description: string) => ({
  type: "array",
  items: { type: "number" },
  minItems: 3,
  maxItems: 3,
  description,
});

// Built-in view tools: MCP tool name -> add-in built-in command name
const BUILTIN_TOOLS: Record<string, string> = {
  list_views: "list_views",
  get_view_info: "get_view_info",
  activate_view: "activate_view",
  set_view_properties: "set_view_properties",
  set_view_camera: "set_view_camera",
  create_3d_view: "create_3d_view",
  capture_view: "capture_view",
  run_csharp: "run_csharp",
};

const viewTools: Tool[] = [
  {
    name: "run_csharp",
    description: `Compile and run C# code inside Revit, without building a DLL. The code is a method body with these variables already defined:
- app (Autodesk.Revit.UI.UIApplication), uidoc (UIDocument, null if no document is open), doc (Document, may be null)
- args (string[]) from the args parameter
- output (Dictionary<string, object>): entries are added to the result's customData; set output["imagePath"] to an image file to have it returned as an image
Return any value with "return ...;" (it is serialized to JSON: Elements become {id, name, category, class}, XYZ becomes [x, y, z], ElementId a number). "return;" without a value is not allowed; omitting return returns null.
Imported namespaces: System, System.Collections.Generic, System.IO, System.Linq, System.Text, Autodesk.Revit.DB (+ .Architecture, .Structure), Autodesk.Revit.UI (+ .Selection). Add more with leading "using X;" lines or the usings parameter. Local functions work; put classes in helpers.
Transactions: by default (auto) the code runs inside a Transaction that is committed, unless the code creates its own Transaction/TransactionGroup, in which case none is opened. Revit warnings are dismissed and returned in revitWarnings; errors roll the change back.
Compile errors come back with line numbers of your code (script.cs / helpers.cs). The code runs on Revit's main thread: an endless loop freezes Revit. Lengths are Revit internal units (feet).`,
    inputSchema: {
      type: "object",
      properties: {
        code: { type: "string", description: "C# method body to run" },
        helpers: { type: "string", description: "Optional C# classes/types used by the code" },
        usings: { type: "array", items: { type: "string" }, description: "Extra namespaces to import, e.g. [\"Autodesk.Revit.DB.Mechanical\"]" },
        references: { type: "array", items: { type: "string" }, description: "Absolute paths of extra DLLs to reference (they must already be loadable in Revit)" },
        transaction: {
          type: "string",
          enum: ["auto", "none", "rollback"],
          description: "auto (default): wrap in a committed Transaction unless the code makes its own. none: no transaction. rollback: run, then undo every model change (dry run).",
        },
        args: { type: "array", items: { type: "string" }, description: "Strings passed to the code as args" },
        ...timeoutProp,
        ...instanceSelectorProps,
      },
      required: ["code"],
    },
  },
  {
    name: "list_views",
    description:
      "List the views of the active document in a Revit instance: id, name, type, template, open/active, perspective, whether it can be captured. Also returns the active view.",
    inputSchema: {
      type: "object",
      properties: {
        nameContains: { type: "string", description: "Only views whose name contains this text" },
        viewType: { type: "string", description: "Only this Revit ViewType, e.g. ThreeD, FloorPlan, Section, Elevation, Sheet" },
        includeTemplates: { type: "boolean", description: "Include view templates (default false)" },
        limit: { type: "number", description: "Maximum views to return (default 200)" },
        ...timeoutProp,
        ...instanceSelectorProps,
      },
    },
  },
  {
    name: "get_view_info",
    description:
      "Get a view's properties: scale, detail level, display style, discipline, crop, template, all view parameters, and for 3D views the camera (eye, forward, up), perspective flag and section box.",
    inputSchema: {
      type: "object",
      properties: { ...viewProp, ...unitsProp, ...timeoutProp, ...instanceSelectorProps },
    },
  },
  {
    name: "activate_view",
    description: "Open and make a view the active view in Revit.",
    inputSchema: {
      type: "object",
      properties: {
        ...viewProp,
        zoomToFit: { type: "boolean", description: "Zoom to fit after activating" },
        ...timeoutProp,
        ...instanceSelectorProps,
      },
      required: ["viewId"],
    },
  },
  {
    name: "set_view_properties",
    description:
      "Change view properties in one transaction: detail level, display (visual) style, discipline, scale, crop box, view template, name, 3D section box, or any view parameter by name. Returns the updated view info. Call with no changes to read the current values.",
    inputSchema: {
      type: "object",
      properties: {
        ...viewProp,
        detailLevel: { type: "string", enum: ["Coarse", "Medium", "Fine"] },
        displayStyle: {
          type: "string",
          description: "Revit DisplayStyle, e.g. Wireframe, HLR (hidden line), Shading, ShadingWithEdges, Realistic, FlatColors",
        },
        discipline: { type: "string", description: "Architectural, Structural, Mechanical, Electrical, Plumbing, Coordination" },
        scale: { type: "number", description: "View scale denominator, e.g. 100 for 1:100" },
        cropBoxActive: { type: "boolean" },
        cropBoxVisible: { type: "boolean" },
        viewTemplate: { type: "string", description: "View template id or name to apply; 'none' to remove" },
        name: { type: "string", description: "Rename the view" },
        sectionBoxActive: { type: "boolean", description: "3D views: turn the section box on/off" },
        sectionBox: {
          type: "object",
          description: "3D views: section box corners in world coordinates",
          properties: { min: point3("[x, y, z]"), max: point3("[x, y, z]") },
          required: ["min", "max"],
        },
        sectionBoxElementIds: {
          type: "array",
          items: { type: "number" },
          description: "3D views: fit the section box around these elements",
        },
        sectionBoxPadding: { type: "number", description: "Padding around sectionBoxElementIds, in units" },
        parameters: {
          type: "object",
          description:
            "Any other view parameters by name, e.g. {\"Far Clip Active\": true}. Strings for length parameters use project display units (\"1200 mm\"); numbers are Revit internal units.",
          additionalProperties: true,
        },
        ...unitsProp,
        ...timeoutProp,
        ...instanceSelectorProps,
      },
    },
  },
  {
    name: "set_view_camera",
    description:
      "Set or move the camera of a 3D view (perspective or isometric). Options combine in this order: preset, eye/target/forward/up, orbit, dolly, then zoom. Returns the new camera. Call with no options to read the current camera. Follow with capture_view to see the result.",
    inputSchema: {
      type: "object",
      properties: {
        ...viewProp,
        preset: {
          type: "string",
          enum: ["iso-ne", "iso-nw", "iso-se", "iso-sw", "top", "bottom", "front", "back", "left", "right"],
          description: "Standard direction, framed on target or on the model shown in the view",
        },
        eye: point3("Camera position [x, y, z]"),
        target: point3("Point to look at [x, y, z]; also the pivot for preset and orbit"),
        forward: point3("View direction vector (instead of target)"),
        up: point3("Up vector (default keeps current; made perpendicular to forward)"),
        orbitYaw: { type: "number", description: "Rotate the camera around the pivot about world Z, degrees" },
        orbitPitch: { type: "number", description: "Tilt the camera around the pivot about its right axis, degrees" },
        dolly: { type: "number", description: "Move the eye forward (positive) or back (negative) along the view direction, in units" },
        distanceFactor: { type: "number", description: "With preset: eye distance as a multiple of the model extents diagonal (default 1.2)" },
        zoomToFit: { type: "boolean", description: "Zoom to fit (default true for presets on isometric views; the view must be open)" },
        zoomToElementIds: { type: "array", items: { type: "number" }, description: "Activate the view and zoom to these elements" },
        activate: { type: "boolean", description: "Make the view active first (default false)" },
        unlock: { type: "boolean", description: "Unlock a locked 3D view to change its camera" },
        ...unitsProp,
        ...timeoutProp,
        ...instanceSelectorProps,
      },
    },
  },
  {
    name: "create_3d_view",
    description:
      "Create a new perspective or isometric 3D view. Copies the camera, section box, display style and detail level from copyCameraFrom or the active 3D view. Use this to switch an existing view between perspective and isometric.",
    inputSchema: {
      type: "object",
      properties: {
        perspective: { type: "boolean", description: "true for a perspective (camera) view, false for isometric (default false)" },
        name: { type: "string", description: "View name (made unique if taken)" },
        copyCameraFrom: { type: "string", description: "3D view id or name to copy the camera from (default: active view if 3D)" },
        activate: { type: "boolean", description: "Open the new view (default true)" },
        ...unitsProp,
        ...timeoutProp,
        ...instanceSelectorProps,
      },
    },
  },
  {
    name: "capture_view",
    description:
      "Render a view to an image with Revit's image export and return it as an image you can see. Works on any printable view (3D, plans, sections, sheets...), not just the active one, and does not depend on the window being visible. The image shows the view's model graphics only, not the Revit UI.",
    inputSchema: {
      type: "object",
      properties: {
        ...viewProp,
        width: { type: "number", description: "Image width in pixels (default 1600, max 8000)" },
        format: { type: "string", enum: ["png", "jpg"], description: "Image format (default png; jpg is smaller)" },
        fileName: { type: "string", description: "File name without extension" },
        outputDirectory: {
          type: "string",
          description: "Folder to save into (default %LOCALAPPDATA%\\RevitCommandRunner\\captures\\<request id>)",
        },
        timeoutSeconds: { type: "number", description: "Maximum time to wait (default: 120)", default: 120 },
        ...instanceSelectorProps,
      },
    },
  },
];

// Define MCP tools
const tools: Tool[] = [
  {
    name: "execute_revit_command",
    description:
      "Execute a Revit command from a DLL in a specific running Revit instance. The command must implement IExternalCommand or IExternalCommandWithUIApp and be built for that instance's Revit version. If more than one Revit is running, pass instanceId or revitVersion (see list_revit_instances). Returns execution results including success status, executing instance, logs, exceptions, and custom data. If customData.imagePath (string) or customData.imagePaths (array) holds absolute image file paths, those images are returned as image content.",
    inputSchema: {
      type: "object",
      properties: {
        dllPath: {
          type: "string",
          description: "Absolute path to the DLL containing the command (e.g., D:\\MyPlugin\\bin\\Debug\\MyPlugin.dll)",
        },
        commandClassName: {
          type: "string",
          description: "Fully qualified class name of the command (e.g., MyNamespace.MyCommand)",
        },
        args: {
          type: "array",
          items: { type: "string" },
          description: "Optional arguments to pass to the command",
        },
        timeoutSeconds: {
          type: "number",
          description: "Maximum time to wait for command execution (default: 60)",
          default: 60,
        },
        ...instanceSelectorProps,
      },
      required: ["dllPath", "commandClassName"],
    },
  },
  {
    name: "get_command_result",
    description: "Retrieve the result of a previously executed command by its ID.",
    inputSchema: {
      type: "object",
      properties: {
        id: {
          type: "string",
          description: "The command ID returned from execute_revit_command",
        },
      },
      required: ["id"],
    },
  },
  {
    name: "list_revit_instances",
    description:
      "List every running Revit instance that has RevitCommandRunner loaded: instanceId, Revit version/build, PID, busy/idle status, the active document and all open documents. Use this to choose which Revit to send commands to.",
    inputSchema: {
      type: "object",
      properties: {},
    },
  },
  {
    name: "check_revit_status",
    description:
      "Check whether any Revit instance is running with the RevitCommandRunner add-in and ready to accept commands. Returns ready plus a summary of running instances.",
    inputSchema: {
      type: "object",
      properties: {},
    },
  },
  {
    name: "list_recent_results",
    description: "List recent command execution results, sorted by most recent first.",
    inputSchema: {
      type: "object",
      properties: {
        limit: {
          type: "number",
          description: "Maximum number of results to return (default: 10)",
          default: 10,
        },
        instanceId: {
          type: "string",
          description: "Only return results executed by this Revit instance",
        },
      },
    },
  },
  {
    name: "report_addin_issue",
    description:
      "Report a problem with the RevitCommandRunner add-in or this MCP server (bug, crash, confusing error, missing instance info, timeout, assembly-loading failure, missing feature) so the developers can improve it. Use it for add-in problems, not for bugs in the user's own command code. Also tell the user about the issue in your reply. Saves a JSON report locally and returns its path.",
    inputSchema: {
      type: "object",
      properties: {
        title: { type: "string", description: "One-line summary of the problem" },
        description: { type: "string", description: "What happened, in detail" },
        severity: {
          type: "string",
          enum: ["low", "medium", "high", "critical"],
          description: "How badly it blocks work",
        },
        category: {
          type: "string",
          enum: ["bug", "error-message", "performance", "instance-info", "assembly-loading", "feature-request", "documentation", "other"],
        },
        stepsToReproduce: { type: "string" },
        expectedBehavior: { type: "string" },
        actualBehavior: { type: "string" },
        errorMessage: { type: "string", description: "Exact error text, if any" },
        commandId: { type: "string", description: "Related command id; its result is attached automatically" },
        instanceId: { type: "string", description: "Related Revit instance; its info is attached automatically" },
        suggestion: { type: "string", description: "Idea for how the add-in could be improved" },
      },
      required: ["title", "description"],
    },
  },
  ...viewTools,
];

// Create MCP server
const server = new Server(
  {
    name: "revit-command-runner",
    version: SERVER_VERSION,
  },
  {
    capabilities: {
      tools: {},
    },
    instructions: SERVER_INSTRUCTIONS,
  }
);

// Handle tool list requests
server.setRequestHandler(ListToolsRequestSchema, async () => {
  return { tools };
});

// Handle tool execution
server.setRequestHandler(CallToolRequestSchema, async (request) => {
  const { name, arguments: args } = request.params;

  try {
    switch (name) {
      case "execute_revit_command": {
        const { dllPath, commandClassName, args: cmdArgs, timeoutSeconds, instanceId, revitVersion } = args as {
          dllPath: string;
          commandClassName: string;
          args?: string[];
          timeoutSeconds?: number;
          instanceId?: string;
          revitVersion?: string;
        };

        const result = await executeRevitCommand(
          dllPath,
          commandClassName,
          cmdArgs,
          timeoutSeconds || 60,
          instanceId,
          revitVersion
        );

        return { content: await resultContent(result) };
      }

      case "get_command_result": {
        const { id } = args as { id: string };
        const result = await getCommandResult(id);

        return { content: await resultContent(result) };
      }

      case "list_revit_instances": {
        const instances = await listInstances();
        return {
          content: [
            {
              type: "text",
              text: JSON.stringify(
                {
                  count: instances.length,
                  instances,
                  message: instances.length
                    ? undefined
                    : "No Revit instance with RevitCommandRunner is running.",
                },
                null,
                2
              ),
            },
          ],
        };
      }

      case "check_revit_status": {
        const instances = await listInstances();
        const ready = instances.length > 0;

        return {
          content: [
            {
              type: "text",
              text: JSON.stringify(
                {
                  ready,
                  queueDirectory: QUEUE_DIR,
                  instances: instances.map((i) => ({
                    instanceId: i.instanceId,
                    revitVersion: i.revitVersion,
                    status: i.status,
                    activeDocument: i.activeDocument?.title ?? null,
                  })),
                  message: !ready
                    ? "Revit is not running or RevitCommandRunner is not installed"
                    : instances.length === 1
                      ? `Revit is ready: ${describeInstance(instances[0])}`
                      : `${instances.length} Revit instances are running; pass instanceId to execute_revit_command`,
                },
                null,
                2
              ),
            },
          ],
        };
      }

      case "list_recent_results": {
        const { limit, instanceId } = args as { limit?: number; instanceId?: string };
        const results = await listRecentResults(limit || 10, instanceId);

        return {
          content: [
            {
              type: "text",
              text: JSON.stringify(results, null, 2),
            },
          ],
        };
      }

      case "report_addin_issue": {
        const report = args as Parameters<typeof reportAddinIssue>[0];
        if (!report?.title || !report?.description) {
          throw new Error("title and description are required");
        }
        const saved = await reportAddinIssue(report);
        return {
          content: [
            {
              type: "text",
              text: JSON.stringify(
                {
                  saved: true,
                  ...saved,
                  message: "Issue saved for the RevitCommandRunner developers. Also mention it to the user in your reply.",
                },
                null,
                2
              ),
            },
          ],
        };
      }

      default: {
        const builtin = BUILTIN_TOOLS[name];
        if (!builtin) throw new Error(`Unknown tool: ${name}`);

        const { instanceId, revitVersion, timeoutSeconds, ...params } = (args || {}) as Record<string, any>;
        const result = await executeBuiltin(
          builtin,
          params,
          timeoutSeconds || (builtin === "capture_view" ? 120 : 60),
          instanceId,
          revitVersion
        );
        return { content: await resultContent(result), isError: !result.success };
      }
    }
  } catch (error) {
    const errorMessage = error instanceof Error ? error.message : String(error);
    const stackTrace = error instanceof Error ? error.stack : undefined;
    return {
      content: [
        {
          type: "text",
          text: JSON.stringify({ 
            error: errorMessage,
            stack: stackTrace 
          }, null, 2),
        },
      ],
      isError: true,
    };
  }
});

// Start server
async function main() {
  const transport = new StdioServerTransport();
  await server.connect(transport);
  console.error("RevitCommandRunner MCP server running on stdio");
}

main().catch((error) => {
  console.error("Fatal error:", error);
  process.exit(1);
});
