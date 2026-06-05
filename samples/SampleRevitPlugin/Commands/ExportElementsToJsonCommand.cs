using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using SampleRevitPlugin.Core;
using Newtonsoft.Json;

namespace SampleRevitPlugin.Commands
{
    /// <summary>
    /// Exports element data to JSON format.
    /// Demonstrates data extraction and serialization for AI processing.
    /// 
    /// Arguments:
    ///   args[0]: Category name (e.g., "Walls", "Doors") - optional, exports all categories if not specified
    ///   args[1]: Max elements to export - optional, defaults to 100
    /// </summary>
    public class ExportElementsToJsonCommand : IExternalCommandWithUIApp
    {
        public Result Execute(UIApplication app, ref string message, ElementSet elements)
        {
            try
            {
                var doc = app.ActiveUIDocument.Document;

                // Parse arguments
                string? categoryName = null;
                int maxElements = 100;

                string? argsJson = Environment.GetEnvironmentVariable("REVIT_COMMAND_ARGS");
                if (!string.IsNullOrEmpty(argsJson))
                {
                    string[]? args = JsonConvert.DeserializeObject<string[]>(argsJson);
                    if (args != null && args.Length > 0)
                    {
                        categoryName = args[0];
                        if (args.Length > 1)
                        {
                            int.TryParse(args[1], out maxElements);
                        }
                    }
                }

                // Collect elements
                FilteredElementCollector collector = new FilteredElementCollector(doc)
                    .WhereElementIsNotElementType();

                if (!string.IsNullOrEmpty(categoryName))
                {
                    var builtInCategory = TryParseBuiltInCategory(categoryName);
                    if (builtInCategory.HasValue)
                    {
                        collector = collector.OfCategory(builtInCategory.Value);
                    }
                }

                var elementList = collector.ToElements().Take(maxElements).ToList();

                // Extract element data
                var elementData = elementList.Select(elem => ExtractElementData(elem)).ToList();

                // Create result
                var result = new
                {
                    success = true,
                    documentName = doc.Title,
                    category = categoryName ?? "All",
                    totalElements = collector.GetElementCount(),
                    exportedElements = elementData.Count,
                    elements = elementData,
                    timestamp = DateTime.Now.ToString("o")
                };

                message = JsonConvert.SerializeObject(result, Formatting.Indented);
                return Result.Succeeded;
            }
            catch (Exception ex)
            {
                message = $"Error: {ex.Message}\n\nStack trace:\n{ex.StackTrace}";
                return Result.Failed;
            }
        }

        private object ExtractElementData(Element elem)
        {
            var data = new Dictionary<string, object>
            {
                { "id", elem.Id.IntegerValue },
                { "name", elem.Name },
                { "category", elem.Category?.Name ?? "N/A" },
                { "level", GetElementLevel(elem) },
                { "parameters", ExtractParameters(elem) }
            };

            // Add location if available
            var location = elem.Location;
            if (location is LocationPoint locPoint)
            {
                var pt = locPoint.Point;
                data["location"] = new { x = pt.X, y = pt.Y, z = pt.Z, type = "point" };
            }
            else if (location is LocationCurve locCurve)
            {
                var curve = locCurve.Curve;
                var start = curve.GetEndPoint(0);
                var end = curve.GetEndPoint(1);
                data["location"] = new
                {
                    start = new { x = start.X, y = start.Y, z = start.Z },
                    end = new { x = end.X, y = end.Y, z = end.Z },
                    length = curve.Length,
                    type = "curve"
                };
            }

            // Add bounding box
            var bbox = elem.get_BoundingBox(null);
            if (bbox != null)
            {
                data["boundingBox"] = new
                {
                    min = new { x = bbox.Min.X, y = bbox.Min.Y, z = bbox.Min.Z },
                    max = new { x = bbox.Max.X, y = bbox.Max.Y, z = bbox.Max.Z }
                };
            }

            return data;
        }

        private string GetElementLevel(Element elem)
        {
            // Try to get level from parameters
            var levelParam = elem.get_Parameter(BuiltInParameter.FAMILY_LEVEL_PARAM);
            if (levelParam != null && levelParam.HasValue)
            {
                var levelId = levelParam.AsElementId();
                if (levelId != ElementId.InvalidElementId)
                {
                    var level = elem.Document.GetElement(levelId) as Level;
                    return level?.Name ?? "Unknown";
                }
            }

            // Try RBS_START_LEVEL_PARAM for MEP elements
            levelParam = elem.get_Parameter(BuiltInParameter.RBS_START_LEVEL_PARAM);
            if (levelParam != null && levelParam.HasValue)
            {
                var levelId = levelParam.AsElementId();
                if (levelId != ElementId.InvalidElementId)
                {
                    var level = elem.Document.GetElement(levelId) as Level;
                    return level?.Name ?? "Unknown";
                }
            }

            return "N/A";
        }

        private Dictionary<string, object> ExtractParameters(Element elem)
        {
            var parameters = new Dictionary<string, object>();
            var paramCount = 0;

            foreach (Parameter param in elem.Parameters)
            {
                if (paramCount >= 10) break; // Limit to 10 parameters to avoid huge output

                if (param.HasValue && !string.IsNullOrEmpty(param.Definition.Name))
                {
                    object? value = null;

                    switch (param.StorageType)
                    {
                        case StorageType.String:
                            value = param.AsString();
                            break;
                        case StorageType.Integer:
                            value = param.AsInteger();
                            break;
                        case StorageType.Double:
                            value = param.AsDouble();
                            break;
                        case StorageType.ElementId:
                            value = param.AsElementId().IntegerValue;
                            break;
                    }

                    if (value != null)
                    {
                        parameters[param.Definition.Name] = value;
                        paramCount++;
                    }
                }
            }

            return parameters;
        }

        private BuiltInCategory? TryParseBuiltInCategory(string categoryName)
        {
            var mapping = new Dictionary<string, BuiltInCategory>(StringComparer.OrdinalIgnoreCase)
            {
                { "Walls", BuiltInCategory.OST_Walls },
                { "Doors", BuiltInCategory.OST_Doors },
                { "Windows", BuiltInCategory.OST_Windows },
                { "Floors", BuiltInCategory.OST_Floors },
                { "Roofs", BuiltInCategory.OST_Roofs },
                { "Columns", BuiltInCategory.OST_Columns },
                { "Furniture", BuiltInCategory.OST_Furniture },
                { "Rooms", BuiltInCategory.OST_Rooms },
            };

            return mapping.TryGetValue(categoryName, out var category) ? category : null;
        }
    }
}
