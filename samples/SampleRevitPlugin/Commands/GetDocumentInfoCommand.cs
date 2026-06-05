using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using SampleRevitPlugin.Core;
using Newtonsoft.Json;

namespace SampleRevitPlugin.Commands
{
    /// <summary>
    /// Simple command that returns basic information about the active document.
    /// This demonstrates the simplest use case for RevitCommandRunner.
    /// </summary>
    public class GetDocumentInfoCommand : IExternalCommandWithUIApp
    {
        public Result Execute(UIApplication app, ref string message, ElementSet elements)
        {
            try
            {
                var doc = app.ActiveUIDocument.Document;

                // Gather document information
                var info = new
                {
                    title = doc.Title,
                    pathName = doc.PathName,
                    isModified = doc.IsModified,
                    isFamilyDocument = doc.IsFamilyDocument,
                    isWorkshared = doc.IsWorkshared,
                    activeViewName = doc.ActiveView?.Name,
                    
                    // Element counts
                    totalElements = new FilteredElementCollector(doc)
                        .WhereElementIsNotElementType()
                        .GetElementCount(),
                    
                    elementTypes = new FilteredElementCollector(doc)
                        .WhereElementIsElementType()
                        .GetElementCount(),
                    
                    // View counts
                    views = new FilteredElementCollector(doc)
                        .OfClass(typeof(View))
                        .GetElementCount(),
                    
                    // Category counts
                    walls = new FilteredElementCollector(doc)
                        .OfCategory(BuiltInCategory.OST_Walls)
                        .WhereElementIsNotElementType()
                        .GetElementCount(),
                    
                    doors = new FilteredElementCollector(doc)
                        .OfCategory(BuiltInCategory.OST_Doors)
                        .WhereElementIsNotElementType()
                        .GetElementCount(),
                    
                    windows = new FilteredElementCollector(doc)
                        .OfCategory(BuiltInCategory.OST_Windows)
                        .WhereElementIsNotElementType()
                        .GetElementCount(),
                    
                    // Units
                    units = doc.GetUnits().GetFormatOptions(SpecTypeId.Length).GetUnitTypeId().TypeId,
                    
                    timestamp = DateTime.Now.ToString("o")
                };

                // Return as formatted JSON
                message = JsonConvert.SerializeObject(info, Formatting.Indented);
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
