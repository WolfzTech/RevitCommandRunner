using System;
using System.Collections.Generic;
using Newtonsoft.Json;

namespace RevitCommandRunner.Models
{
    /// <summary>
    /// Describes one running Revit process hosting RevitCommandRunner.
    /// Written to instances\{instanceId}\instance.json so AI agents can pick a target instance.
    /// </summary>
    public class InstanceInfo
    {
        /// <summary>Unique id for this Revit process, e.g. "Revit2024-12345".</summary>
        [JsonProperty("instanceId")]
        public string InstanceId { get; set; } = string.Empty;

        /// <summary>Windows process id of Revit.</summary>
        [JsonProperty("pid")]
        public int ProcessId { get; set; }

        /// <summary>Process start time (UTC), used to detect PID reuse.</summary>
        [JsonProperty("processStartTime")]
        public DateTime? ProcessStartTime { get; set; }

        /// <summary>Revit major version, e.g. "2024".</summary>
        [JsonProperty("revitVersion")]
        public string RevitVersion { get; set; } = string.Empty;

        /// <summary>Revit product name, e.g. "Autodesk Revit 2024".</summary>
        [JsonProperty("versionName")]
        public string VersionName { get; set; } = string.Empty;

        /// <summary>Revit build string.</summary>
        [JsonProperty("versionBuild")]
        public string VersionBuild { get; set; } = string.Empty;

        /// <summary>Revit update/sub-version, e.g. "2024.2".</summary>
        [JsonProperty("subVersion")]
        public string SubVersion { get; set; } = string.Empty;

        /// <summary>RevitCommandRunner add-in assembly version.</summary>
        [JsonProperty("addinVersion")]
        public string AddinVersion { get; set; } = string.Empty;

        [JsonProperty("machineName")]
        public string MachineName { get; set; } = Environment.MachineName;

        [JsonProperty("userName")]
        public string UserName { get; set; } = Environment.UserName;

        /// <summary>When the add-in started in this process (UTC).</summary>
        [JsonProperty("startedAt")]
        public DateTime StartedAt { get; set; } = DateTime.UtcNow;

        /// <summary>When this file was last written (UTC).</summary>
        [JsonProperty("updatedAt")]
        public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;

        /// <summary>Queue file this instance watches. Write a CommandRequest here to target it.</summary>
        [JsonProperty("queueFile")]
        public string QueueFile { get; set; } = string.Empty;

        /// <summary>"idle" or "busy".</summary>
        [JsonProperty("status")]
        public string Status { get; set; } = "idle";

        /// <summary>Id of the command currently executing, if busy.</summary>
        [JsonProperty("currentCommandId")]
        public string? CurrentCommandId { get; set; }

        /// <summary>When the last command finished (UTC).</summary>
        [JsonProperty("lastCommandAt")]
        public DateTime? LastCommandAt { get; set; }

        /// <summary>Document in the active view, or null if none is open.</summary>
        [JsonProperty("activeDocument")]
        public DocumentSummary? ActiveDocument { get; set; }

        /// <summary>All open (non-linked) documents.</summary>
        [JsonProperty("openDocuments")]
        public List<DocumentSummary> OpenDocuments { get; set; } = new List<DocumentSummary>();
    }

    /// <summary>
    /// Minimal description of an open Revit document.
    /// </summary>
    public class DocumentSummary
    {
        [JsonProperty("title")]
        public string Title { get; set; } = string.Empty;

        /// <summary>Full path, or empty for an unsaved document.</summary>
        [JsonProperty("path")]
        public string Path { get; set; } = string.Empty;

        [JsonProperty("isFamilyDocument")]
        public bool IsFamilyDocument { get; set; }

        [JsonProperty("isWorkshared")]
        public bool IsWorkshared { get; set; }

        internal string Key => string.IsNullOrEmpty(Path) ? "title:" + Title : "path:" + Path;
    }
}
