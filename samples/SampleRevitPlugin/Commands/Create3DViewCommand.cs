using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using SampleRevitPlugin.Core;
using Newtonsoft.Json;

namespace SampleRevitPlugin.Commands
{
    /// <summary>
    /// Creates a new 3D view with a specified name.
    /// Demonstrates view creation and configuration.
    /// 
    /// Arguments:
    ///   args[0]: View name - optional, defaults to "3D View - AI Generated"
    ///   args[1]: View template name - optional, no template if not specified
    /// </summary>
    public class Create3DViewCommand : IExternalCommandWithUIApp
    {
        public Result Execute(UIApplication app, ref string message, ElementSet elements)
        {
            try
            {
                var doc = app.ActiveUIDocument.Document;

                // Parse arguments
                string viewName = "3D View - AI Generated";
                string? templateName = null;

                string? argsJson = Environment.GetEnvironmentVariable("REVIT_COMMAND_ARGS");
                if (!string.IsNullOrEmpty(argsJson))
                {
                    string[]? args = JsonConvert.DeserializeObject<string[]>(argsJson);
                    if (args != null && args.Length > 0)
                    {
                        if (!string.IsNullOrEmpty(args[0]))
                            viewName = args[0];
                        
                        if (args.Length > 1 && !string.IsNullOrEmpty(args[1]))
                            templateName = args[1];
                    }
                }

                View3D? newView = null;
                ElementId viewId = ElementId.InvalidElementId;

                using (Transaction trans = new Transaction(doc, "Create 3D View"))
                {
                    trans.Start();

                    try
                    {
                        // Get the default 3D view type
                        var viewFamilyType = new FilteredElementCollector(doc)
                            .OfClass(typeof(ViewFamilyType))
                            .Cast<ViewFamilyType>()
                            .FirstOrDefault(vft => vft.ViewFamily == ViewFamily.ThreeDimensional);

                        if (viewFamilyType == null)
                        {
                            message = "No 3D view type found in the document.";
                            return Result.Failed;
                        }

                        // Create the 3D view
                        newView = View3D.CreateIsometric(doc, viewFamilyType.Id);
                        newView.Name = viewName;
                        viewId = newView.Id;

                        // Apply view template if specified
                        if (!string.IsNullOrEmpty(templateName))
                        {
                            var template = new FilteredElementCollector(doc)
                                .OfClass(typeof(View))
                                .Cast<View>()
                                .FirstOrDefault(v => v.IsTemplate && 
                                    v.Name.Equals(templateName, StringComparison.OrdinalIgnoreCase));

                            if (template != null)
                            {
                                newView.ViewTemplateId = template.Id;
                            }
                        }

                        // Set some basic view properties
                        newView.DetailLevel = ViewDetailLevel.Medium;
                        newView.DisplayStyle = DisplayStyle.Shading;

                        trans.Commit();
                    }
                    catch (Exception ex)
                    {
                        trans.RollBack();
                        throw new Exception($"Failed to create 3D view: {ex.Message}", ex);
                    }
                }

                // Get view details
                var viewInfo = new
                {
                    success = true,
                    viewId = viewId.IntegerValue,
                    viewName = newView?.Name,
                    viewType = "3D Isometric",
                    detailLevel = newView?.DetailLevel.ToString(),
                    displayStyle = newView?.DisplayStyle.ToString(),
                    scale = newView?.Scale,
                    templateApplied = !string.IsNullOrEmpty(templateName),
                    timestamp = DateTime.Now.ToString("o")
                };

                message = JsonConvert.SerializeObject(viewInfo, Formatting.Indented);
                return Result.Succeeded;
            }
            catch (Exception ex)
            {
                message = $"Error: {ex.Message}\n\nStack trace:\n{ex.StackTrace}";
                return Result.Failed;
            }
        }
    }
}
