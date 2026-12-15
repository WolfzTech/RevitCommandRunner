using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using Autodesk.Revit.ApplicationServices;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Events;
using Autodesk.Revit.UI;
using Autodesk.Revit.UI.Events;
using Newtonsoft.Json;
using RevitCommandRunner.Models;

namespace RevitCommandRunner.Core
{
    /// <summary>
    /// Registers this Revit process as an addressable instance under
    /// %LOCALAPPDATA%\RevitCommandRunner\instances\{instanceId}\ and keeps instance.json current
    /// (version, open/active documents, busy state) so agents can choose which Revit to target.
    /// </summary>
    public class InstanceRegistry : IDisposable
    {
        public const string InstanceFileName = "instance.json";
        public const string QueueFileName = "command-queue.json";

        private readonly object _lock = new object();
        private readonly InstanceInfo _info;
        private UIControlledApplication? _app;

        public string InstanceId => _info.InstanceId;
        public string RevitVersion => _info.RevitVersion;
        public string InstanceDirectory { get; }
        public string QueueFilePath { get; }
        public string InstanceFilePath { get; }

        public InstanceRegistry(string baseDirectory, UIControlledApplication app)
        {
            var process = Process.GetCurrentProcess();
            var revit = app.ControlledApplication;

            _info = new InstanceInfo
            {
                InstanceId = $"Revit{revit.VersionNumber}-{process.Id}",
                ProcessId = process.Id,
                ProcessStartTime = TryGetStartTime(process),
                RevitVersion = revit.VersionNumber ?? string.Empty,
                VersionName = revit.VersionName ?? string.Empty,
                VersionBuild = revit.VersionBuild ?? string.Empty,
                SubVersion = TryGet(() => revit.SubVersionNumber) ?? string.Empty,
                AddinVersion = Assembly.GetExecutingAssembly().GetName().Version?.ToString() ?? string.Empty,
            };

            string instancesRoot = GetInstancesRoot(baseDirectory);
            InstanceDirectory = Path.Combine(instancesRoot, _info.InstanceId);
            QueueFilePath = Path.Combine(InstanceDirectory, QueueFileName);
            InstanceFilePath = Path.Combine(InstanceDirectory, InstanceFileName);
            _info.QueueFile = QueueFilePath;

            CleanupStaleInstances(instancesRoot);
            Directory.CreateDirectory(InstanceDirectory);
            Save();

            _app = app;
            app.ViewActivated += OnViewActivated;
            revit.DocumentOpened += OnDocumentOpened;
            revit.DocumentCreated += OnDocumentCreated;
            revit.DocumentClosed += OnDocumentClosed;
            revit.DocumentSavedAs += OnDocumentSavedAs;
        }

        public static string GetInstancesRoot(string baseDirectory) => Path.Combine(baseDirectory, "instances");

        /// <summary>Mark the instance busy while a command runs.</summary>
        public void SetBusy(string commandId)
        {
            lock (_lock)
            {
                _info.Status = "busy";
                _info.CurrentCommandId = commandId;
            }
            Save();
        }

        /// <summary>Mark the instance idle and refresh document state (the command may have changed it).</summary>
        public void SetIdle(UIApplication? uiApp)
        {
            lock (_lock)
            {
                _info.Status = "idle";
                _info.CurrentCommandId = null;
                _info.LastCommandAt = DateTime.UtcNow;
            }

            if (uiApp != null)
                RefreshDocuments(uiApp.Application, uiApp.ActiveUIDocument?.Document);
            else
                Save();
        }

        private void OnViewActivated(object? sender, ViewActivatedEventArgs e)
        {
            if (sender is UIApplication ui)
                RefreshDocuments(ui.Application, e.Document);
        }

        private void OnDocumentOpened(object? sender, DocumentOpenedEventArgs e)
        {
            if (sender is Application app)
                RefreshDocuments(app, null);
        }

        private void OnDocumentCreated(object? sender, DocumentCreatedEventArgs e)
        {
            if (sender is Application app)
                RefreshDocuments(app, null);
        }

        private void OnDocumentClosed(object? sender, DocumentClosedEventArgs e)
        {
            if (sender is Application app)
                RefreshDocuments(app, null);
        }

        private void OnDocumentSavedAs(object? sender, DocumentSavedAsEventArgs e)
        {
            if (sender is Application app)
                RefreshDocuments(app, e.Document);
        }

        /// <summary>
        /// Rebuild the open-document list. Must run on the Revit API thread.
        /// </summary>
        /// <param name="active">Newly active document, or null to keep the current one if still open.</param>
        private void RefreshDocuments(Application app, Document? active)
        {
            try
            {
                var docs = new List<DocumentSummary>();
                foreach (Document doc in app.Documents)
                {
                    if (doc.IsLinked)
                        continue;
                    docs.Add(Summarize(doc));
                }

                lock (_lock)
                {
                    _info.OpenDocuments = docs;

                    if (active != null && !active.IsLinked)
                    {
                        _info.ActiveDocument = Summarize(active);
                    }
                    else if (_info.ActiveDocument != null)
                    {
                        string key = _info.ActiveDocument.Key;
                        _info.ActiveDocument = docs.Find(d => d.Key == key);
                    }

                    if (_info.ActiveDocument == null && docs.Count == 1)
                        _info.ActiveDocument = docs[0];
                }

                Save();
            }
            catch
            {
                // Never let registry bookkeeping disturb Revit
            }
        }

        private static DocumentSummary Summarize(Document doc) => new DocumentSummary
        {
            Title = doc.Title ?? string.Empty,
            Path = doc.PathName ?? string.Empty,
            IsFamilyDocument = doc.IsFamilyDocument,
            IsWorkshared = doc.IsWorkshared,
        };

        private void Save()
        {
            string json;
            lock (_lock)
            {
                _info.UpdatedAt = DateTime.UtcNow;
                json = JsonConvert.SerializeObject(_info, Formatting.Indented);
            }

            // Write to a temp file and swap it in so readers never see a partial file
            string tmp = InstanceFilePath + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.WriteAllText(tmp, json);
                for (int attempt = 0; attempt < 5; attempt++)
                {
                    try
                    {
                        if (File.Exists(InstanceFilePath))
                            File.Replace(tmp, InstanceFilePath, null);
                        else
                            File.Move(tmp, InstanceFilePath);
                        return;
                    }
                    catch (IOException)
                    {
                        System.Threading.Thread.Sleep(20);
                    }
                    catch (UnauthorizedAccessException)
                    {
                        System.Threading.Thread.Sleep(20);
                    }
                }
            }
            catch
            {
                // Ignore - next update will retry
            }
            finally
            {
                try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
            }
        }

        /// <summary>
        /// Remove instance folders left behind by Revit processes that crashed or were killed.
        /// </summary>
        private void CleanupStaleInstances(string instancesRoot)
        {
            if (!Directory.Exists(instancesRoot))
                return;

            foreach (string dir in Directory.GetDirectories(instancesRoot))
            {
                try
                {
                    if (string.Equals(Path.GetFileName(dir), _info.InstanceId, StringComparison.OrdinalIgnoreCase))
                    {
                        // Same id = same PID as us, so whatever is there is stale
                        Directory.Delete(dir, true);
                        continue;
                    }

                    string file = Path.Combine(dir, InstanceFileName);
                    InstanceInfo? other = File.Exists(file)
                        ? JsonConvert.DeserializeObject<InstanceInfo>(File.ReadAllText(file))
                        : null;

                    if (other == null || !IsProcessAlive(other))
                        Directory.Delete(dir, true);
                }
                catch
                {
                    // Ignore - another instance may be cleaning up concurrently
                }
            }
        }

        private static bool IsProcessAlive(InstanceInfo info)
        {
            try
            {
                using var p = Process.GetProcessById(info.ProcessId);
                if (p.HasExited)
                    return false;

                var start = TryGetStartTime(p);
                if (start.HasValue && info.ProcessStartTime.HasValue)
                    return Math.Abs((start.Value - info.ProcessStartTime.Value).TotalSeconds) < 2;

                return true;
            }
            catch (ArgumentException)
            {
                return false; // No process with that id
            }
            catch
            {
                return true; // Can't tell - assume alive
            }
        }

        private static DateTime? TryGetStartTime(Process p)
        {
            try { return p.StartTime.ToUniversalTime(); }
            catch { return null; }
        }

        private static T? TryGet<T>(Func<T> getter) where T : class
        {
            try { return getter(); }
            catch { return null; }
        }

        public void Dispose()
        {
            if (_app != null)
            {
                try
                {
                    _app.ViewActivated -= OnViewActivated;
                    var revit = _app.ControlledApplication;
                    revit.DocumentOpened -= OnDocumentOpened;
                    revit.DocumentCreated -= OnDocumentCreated;
                    revit.DocumentClosed -= OnDocumentClosed;
                    revit.DocumentSavedAs -= OnDocumentSavedAs;
                }
                catch { }
                _app = null;
            }

            try
            {
                if (Directory.Exists(InstanceDirectory))
                    Directory.Delete(InstanceDirectory, true);
            }
            catch
            {
                // Ignore - stale folder will be cleaned by the next Revit start
            }
        }
    }
}
