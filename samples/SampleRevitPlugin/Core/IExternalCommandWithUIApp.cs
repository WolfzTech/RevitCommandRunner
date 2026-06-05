using Autodesk.Revit.DB;
using Autodesk.Revit.UI;

namespace SampleRevitPlugin.Core
{
    /// <summary>
    /// Alternative to IExternalCommand that provides direct access to UIApplication.
    /// This interface is recognized by RevitCommandRunner for command execution.
    /// </summary>
    public interface IExternalCommandWithUIApp
    {
        /// <summary>
        /// Execute the command with direct UIApplication access.
        /// </summary>
        /// <param name="app">The Revit UI application</param>
        /// <param name="message">Return message or result data (can be JSON)</param>
        /// <param name="elements">Element set for error reporting</param>
        /// <returns>Result status</returns>
        Result Execute(UIApplication app, ref string message, ElementSet elements);
    }
}
