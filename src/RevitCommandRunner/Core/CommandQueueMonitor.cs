using System;
using System.IO;
using Autodesk.Revit.UI;
using RevitCommandRunner.Models;

namespace RevitCommandRunner.Core
{
    /// <summary>
    /// Monitors the command queue files and triggers execution via ExternalEvent.
    /// Implements IExternalApplication for Revit add-in lifecycle.
    ///
    /// Each Revit process registers its own instance folder (see <see cref="InstanceRegistry"/>)
    /// and watches instances\{instanceId}\command-queue.json, so agents can target a specific
    /// Revit version/process. The legacy shared command-queue.json is still honoured: whichever
    /// instance claims it first (atomic rename) runs it.
    /// </summary>
    public class CommandQueueMonitor : IExternalApplication
    {
        private FileSystemWatcher? _instanceWatcher;
        private FileSystemWatcher? _legacyWatcher;
        private ExternalEvent? _externalEvent;
        private CommandExecutor? _executor;
        private RevitCommandRunnerConfig? _config;
        private InstanceRegistry? _registry;

        public Result OnStartup(UIControlledApplication application)
        {
            try
            {
                // Load configuration
                string configPath = RevitCommandRunnerConfig.GetDefaultConfigPath();
                _config = RevitCommandRunnerConfig.FromFile(configPath);

                string baseDir = Path.GetDirectoryName(_config.QueueFilePath) ?? "";

                // Ensure directories exist
                Directory.CreateDirectory(baseDir);
                Directory.CreateDirectory(_config.ResultsDirectory);

                // Register this Revit process as an addressable instance
                _registry = new InstanceRegistry(baseDir, application);

                // Create executor and external event
                _executor = new CommandExecutor(_config, _registry);
                _externalEvent = ExternalEvent.Create(_executor);

                // Per-instance queue
                _instanceWatcher = CreateWatcher(_registry.InstanceDirectory, InstanceRegistry.QueueFileName,
                    (s, e) => ProcessQueueFile(_registry.QueueFilePath));

                // Legacy shared queue (first instance to claim it wins)
                _legacyWatcher = CreateWatcher(baseDir, Path.GetFileName(_config.QueueFilePath),
                    (s, e) => ProcessQueueFile(_config.QueueFilePath));

                return Result.Succeeded;
            }
            catch (Exception ex)
            {
                TaskDialog.Show("RevitCommandRunner Error",
                    $"Failed to start: {ex.Message}\n\n{ex.StackTrace}");
                return Result.Failed;
            }
        }

        public Result OnShutdown(UIControlledApplication application)
        {
            try
            {
                DisposeWatcher(_instanceWatcher);
                DisposeWatcher(_legacyWatcher);
                _externalEvent?.Dispose();
                _registry?.Dispose();

                return Result.Succeeded;
            }
            catch
            {
                return Result.Failed;
            }
        }

        private static FileSystemWatcher CreateWatcher(string directory, string fileName, FileSystemEventHandler handler)
        {
            var watcher = new FileSystemWatcher(directory)
            {
                Filter = fileName,
                NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.CreationTime | NotifyFilters.FileName,
                EnableRaisingEvents = true
            };

            watcher.Changed += handler;
            watcher.Created += handler;
            // Writers that write a temp file and rename it into place raise Renamed
            watcher.Renamed += (s, e) => handler(s, e);
            return watcher;
        }

        private static void DisposeWatcher(FileSystemWatcher? watcher)
        {
            if (watcher == null)
                return;
            watcher.EnableRaisingEvents = false;
            watcher.Dispose();
        }

        private void ProcessQueueFile(string queuePath)
        {
            if (_config == null || _executor == null || _externalEvent == null || _registry == null)
                return;

            string? claimedPath = null;
            try
            {
                // Wait a bit for file write to complete
                System.Threading.Thread.Sleep(100);

                // Claim the file with an atomic rename so duplicate watcher events and
                // other Revit instances (legacy queue) can't process it twice.
                claimedPath = Path.Combine(_registry.InstanceDirectory, $"processing-{Guid.NewGuid():N}.json");
                try
                {
                    File.Move(queuePath, claimedPath);
                }
                catch (FileNotFoundException)
                {
                    return; // Already claimed
                }
                catch (IOException)
                {
                    return; // Still being written or claimed elsewhere; a later event will retry
                }
                catch (UnauthorizedAccessException)
                {
                    return;
                }

                string json = File.ReadAllText(claimedPath);
                var request = CommandRequest.FromJson(json);

                if (_config.DeleteQueueFileAfterRead)
                {
                    try { File.Delete(claimedPath); } catch { }
                }

                // Queue command and raise event
                _executor.QueueCommand(request);
                _externalEvent.Raise();
            }
            catch (Exception ex)
            {
                // Write error to results directory
                string errorPath = Path.Combine(_config.ResultsDirectory,
                    $"error-{_registry.InstanceId}-{DateTime.UtcNow:yyyyMMddHHmmssfff}.txt");
                File.WriteAllText(errorPath, $"[{_registry.InstanceId}] Failed to process queue file {claimedPath ?? queuePath}: {ex}");
            }
        }
    }
}
