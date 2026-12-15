using System;
using System.Reflection;
using System.Threading;

namespace RevitCommandRunner.Utils
{
    /// <summary>
    /// Keeps command DLLs bound to the RevitCommandRunner assembly Revit already loaded.
    ///
    /// Command DLLs reference RevitCommandRunner for IExternalCommandWithUIApp and ICommandWithData.
    /// Its AssemblyVersion is pinned to 1.0.0.0 (see RevitCommandRunner.csproj) so commands compiled against
    /// any release bind to any installed release. As a second guard, on Revit 2021-2024 (.NET Framework)
    /// a request for RevitCommandRunner of any version resolves to the loaded copy; on Revit 2025+ the
    /// command load contexts already defer it to the host (AssemblyLoaderV2._hostAssemblies).
    /// Without this, a version mismatch gives "Could not load file or assembly 'RevitCommandRunner,
    /// Version=x'" for every command type that uses the interfaces, and a Copy Local copy next to the
    /// command DLL would be loaded as a second, incompatible assembly.
    /// </summary>
    public static class HostAssembly
    {
        private static int _registered;

        public static Assembly Assembly => typeof(HostAssembly).Assembly;

        /// <summary>Release version (e.g. 1.3.3) from the file/informational version, not the pinned AssemblyVersion.</summary>
        public static string ReleaseVersion
        {
            get
            {
                try
                {
                    var informational = Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
                    if (!string.IsNullOrWhiteSpace(informational))
                        return informational!.Split('+')[0];
                    var file = Assembly.GetCustomAttribute<AssemblyFileVersionAttribute>()?.Version;
                    if (!string.IsNullOrWhiteSpace(file))
                        return file!;
                }
                catch { }
                return Assembly.GetName().Version?.ToString() ?? string.Empty;
            }
        }

        /// <summary>Register the resolver once. Call before any other AssemblyResolve handler so it wins.</summary>
        public static void RegisterResolver()
        {
            if (Interlocked.Exchange(ref _registered, 1) == 0)
                AppDomain.CurrentDomain.AssemblyResolve += Resolve;
        }

        public static Assembly? Resolve(object? sender, ResolveEventArgs args)
        {
            var requested = new AssemblyName(args.Name).Name;
            return string.Equals(requested, Assembly.GetName().Name, StringComparison.OrdinalIgnoreCase) ? Assembly : null;
        }
    }
}
