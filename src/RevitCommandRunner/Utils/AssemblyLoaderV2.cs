using System;
using System.IO;
using System.Reflection;
#if NETCOREAPP
using System.Runtime.Loader;
#endif

namespace RevitCommandRunner.Utils
{
#if NETCOREAPP
    /// <summary>
    /// Collectible assembly load context for true hot-reload with unloading.
    /// Only available in .NET Core/.NET 5+ (Revit 2025+ uses .NET 8).
    /// </summary>
    internal sealed class CollectibleAssemblyLoadContext : AssemblyLoadContext
    {
        // Assemblies that define shared interfaces between host and plugin.
        // These must always come from the default context so type identity is preserved
        // across the ALC boundary (IsAssignableFrom, is, as all depend on reference equality).
        // Do NOT use a name-only scan of Default.Assemblies — that would kill version isolation
        // for plugins that intentionally bundle a different version of a shared library.
        internal static readonly HashSet<string> _hostAssemblies = new(StringComparer.OrdinalIgnoreCase)
        {
            "RevitCommandRunner",   // IExternalCommandWithUIApp, ICommandWithData
            "RevitAPI",             // Document, Element, ElementSet, …
            "RevitAPIUI",           // UIApplication, IExternalCommand, Result, …
            "AdWindows",            // Revit UI framework
        };

        private readonly AssemblyDependencyResolver _resolver;
        private readonly string _pluginDirectory;

        public CollectibleAssemblyLoadContext(string pluginPath) : base(isCollectible: true)
        {
            _resolver = new AssemblyDependencyResolver(pluginPath);
            _pluginDirectory = Path.GetDirectoryName(pluginPath) ?? "";
        }

        protected override Assembly? Load(AssemblyName assemblyName)
        {
            // Host/framework assemblies come from the default context — type identity preserved.
            if (_hostAssemblies.Contains(assemblyName.Name ?? ""))
                return null;

            // First try the dependency resolver (uses .deps.json)
            string? assemblyPath = _resolver.ResolveAssemblyToPath(assemblyName);
            if (assemblyPath != null)
                return LoadAssemblySafely(assemblyPath);

            // Fallback: probe the plugin directory for the DLL
            string localPath = Path.Combine(_pluginDirectory, assemblyName.Name + ".dll");
            if (File.Exists(localPath))
                return LoadAssemblySafely(localPath);

            return null;
        }
        
        /// <summary>
        /// Load an assembly with automatic unblocking and stream-based loading to avoid file locks.
        /// </summary>
        private Assembly? LoadAssemblySafely(string assemblyPath)
        {
            try
            {
                // Unblock first to remove Zone.Identifier
                AssemblyLoaderV2.TryUnblockFile(assemblyPath);
                
                // Always use stream loading to avoid file locks
                using (var stream = new FileStream(assemblyPath, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    return LoadFromStream(stream);
                }
            }
            catch
            {
                return null;
            }
        }

        protected override IntPtr LoadUnmanagedDll(string unmanagedDllName)
        {
            string? libraryPath = _resolver.ResolveUnmanagedDllToPath(unmanagedDllName);
            return libraryPath == null ? IntPtr.Zero : LoadUnmanagedDllFromPath(libraryPath);
        }
    }

    /// <summary>
    /// Non-collectible assembly load context for assemblies with native P/Invoke dependencies.
    /// Used as fallback when collectible loading fails (e.g., Xbim.Ifc → Xbim.IO.Esent → esent.dll P/Invoke).
    /// Uses LoadFromAssemblyPath instead of LoadFromStream to support native interop.
    /// </summary>
    internal sealed class NonCollectibleAssemblyLoadContext : AssemblyLoadContext
    {
        private readonly AssemblyDependencyResolver _resolver;
        private readonly string _pluginDirectory;

        public NonCollectibleAssemblyLoadContext(string pluginPath) : base(isCollectible: false)
        {
            _resolver = new AssemblyDependencyResolver(pluginPath);
            _pluginDirectory = Path.GetDirectoryName(pluginPath) ?? "";
        }

        protected override Assembly? Load(AssemblyName assemblyName)
        {
            // Same host-assembly deferral as CollectibleAssemblyLoadContext — type identity.
            if (CollectibleAssemblyLoadContext._hostAssemblies.Contains(assemblyName.Name ?? ""))
                return null;

            string? assemblyPath = _resolver.ResolveAssemblyToPath(assemblyName);
            if (assemblyPath != null)
                return LoadAssemblySafely(assemblyPath);

            string localPath = Path.Combine(_pluginDirectory, assemblyName.Name + ".dll");
            if (File.Exists(localPath))
                return LoadAssemblySafely(localPath);

            return null;
        }

        private Assembly? LoadAssemblySafely(string assemblyPath)
        {
            try
            {
                AssemblyLoaderV2.TryUnblockFile(assemblyPath);
                return LoadFromAssemblyPath(assemblyPath);
            }
            catch
            {
                return null;
            }
        }

        protected override IntPtr LoadUnmanagedDll(string unmanagedDllName)
        {
            string? libraryPath = _resolver.ResolveUnmanagedDllToPath(unmanagedDllName);
            return libraryPath == null ? IntPtr.Zero : LoadUnmanagedDllFromPath(libraryPath);
        }
    }
#endif

    /// <summary>
    /// Assembly loader with version-specific strategies.
    /// Uses AssemblyLoadContext for .NET 8.0+ (Revit 2025+) and Assembly.Load(bytes) for older versions.
    /// </summary>
    public static class AssemblyLoaderV2
    {
        /// <summary>
        /// Load assembly with the best available strategy for the current runtime.
        /// Returns the assembly and an optional unload action.
        /// </summary>
        public static (Assembly Assembly, Action? Unload) LoadAssembly(string dllPath, bool isCollectible = true)
        {
#if NETCOREAPP
            return isCollectible ? LoadWithContext(dllPath) : LoadWithNonCollectibleContext(dllPath);
#else
            return LoadFromBytes(dllPath);
#endif
        }

#if NETCOREAPP
        /// <summary>
        /// Load assembly using collectible AssemblyLoadContext (.NET 8.0+).
        /// Supports true unloading after execution.
        /// Uses stream-based loading to avoid file locks (enables hot-reload).
        /// Handles LOAD_FROM_BLOCKED_ZONE errors (0x80131515) from cloud-synced folders.
        /// </summary>
        private static (Assembly, Action?) LoadWithContext(string dllPath)
        {
            var context = new CollectibleAssemblyLoadContext(dllPath);
            Assembly assembly;

            // Unblock the file first to remove Zone.Identifier
            TryUnblockFile(dllPath);

            // Always use stream loading to avoid file locks (critical for hot-reload)
            // This allows the user to rebuild their DLL while Revit is running
            using (var stream = new FileStream(dllPath, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                assembly = context.LoadFromStream(stream);
            }

            // Return unload action
            Action unload = () =>
            {
                context.Unload();
                
                // Force garbage collection to free memory
                GC.Collect();
                GC.WaitForPendingFinalizers();
                GC.Collect();
            };

            return (assembly, unload);
        }

        private static (Assembly, Action?) LoadWithNonCollectibleContext(string dllPath)
        {
            var context = new NonCollectibleAssemblyLoadContext(dllPath);
            TryUnblockFile(dllPath);
            var assembly = context.LoadFromAssemblyPath(dllPath);
            return (assembly, null); // Non-collectible contexts cannot be unloaded
        }
#endif

        /// <summary>
        /// Programmatically unblock a file by removing Zone.Identifier alternate data stream.
        /// This is equivalent to right-click > Properties > Unblock in Windows Explorer.
        /// </summary>
        public static void TryUnblockFile(string filePath)
        {
            try
            {
                string zoneIdentifier = filePath + ":Zone.Identifier";
                if (File.Exists(zoneIdentifier))
                {
                    File.Delete(zoneIdentifier);
                    Console.WriteLine($"[Info] Unblocked file: {Path.GetFileName(filePath)}");
                }
            }
            catch (Exception ex)
            {
                // Non-critical - ignore unblock failures
                Console.WriteLine($"[Warning] Could not unblock file: {ex.Message}");
            }
        }


        /// <summary>
        /// Load assembly from bytes (fallback for .NET Framework 4.8).
        /// No unloading support, but enables hot-reload.
        /// </summary>
        private static (Assembly, Action?) LoadFromBytes(string dllPath)
        {
            byte[] assemblyBytes = File.ReadAllBytes(dllPath);
            
            // Try to load PDB for debugging
            string pdbPath = Path.ChangeExtension(dllPath, ".pdb");
            Assembly assembly;
            
            if (File.Exists(pdbPath))
            {
                byte[] pdbBytes = File.ReadAllBytes(pdbPath);
                assembly = Assembly.Load(assemblyBytes, pdbBytes);
            }
            else
            {
                assembly = Assembly.Load(assemblyBytes);
            }

            // No unload action available for Assembly.Load(bytes)
            return (assembly, null);
        }

        /// <summary>
        /// Get a description of the current loading strategy.
        /// </summary>
        public static string GetStrategyDescription(bool isCollectible = true)
        {
#if NETCOREAPP
            return isCollectible
                ? "AssemblyLoadContext (collectible) - Supports true unloading"
                : "AssemblyLoadContext (non-collectible) - Native P/Invoke compatible, no unloading";
#else
            return "Assembly.Load(bytes) - Hot-reload only, no unloading";
#endif
        }
    }
}
