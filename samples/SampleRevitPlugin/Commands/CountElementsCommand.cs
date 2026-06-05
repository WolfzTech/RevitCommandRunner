using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using SampleRevitPlugin.Core;
using Newtonsoft.Json;

namespace SampleRevitPlugin.Commands
{
    /// <summary>
    /// Counts elements by category name.
    /// Demonstrates filtering and querying the Revit database.
    /// 
    /// Arguments:
    ///   args[0]: Category name (e.g., "Walls", "Doors", "Windows") - optional, counts all if not specified
    /// </summary>
    public class CountElementsCommand : IExternalCommandWithUIApp
    {
        public Result Execute(UIApplication app, ref string message, ElementSet elements)
        {
            try
            {
                var doc = app.ActiveUIDocument.Document;

                // Get category name from arguments
                string? categoryName = null;
                string? argsJson = Environment.GetEnvironmentVariable("REVIT_COMMAND_ARGS");
                if (!string.IsNullOrEmpty(argsJson))
                {
                    string[]? args = JsonConvert.DeserializeObject<string[]>(argsJson);
                    if (args != null && args.Length > 0)
                    {
                        categoryName = args[0];
                    }
                }

                int count = 0;
                string countType = "";

                if (string.IsNullOrEmpty(categoryName))
                {
                    // Count all elements (not element types)
                    count = new FilteredElementCollector(doc)
                        .WhereElementIsNotElementType()
                        .GetElementCount();
                    countType = "All Elements";
                }
                else
                {
                    // Try to find the category by name
                    BuiltInCategory? builtInCategory = TryParseBuiltInCategory(categoryName);

                    if (builtInCategory.HasValue)
                    {
                        count = new FilteredElementCollector(doc)
                            .OfCategory(builtInCategory.Value)
                            .WhereElementIsNotElementType()
                            .GetElementCount();
                        countType = categoryName;
                    }
                    else
                    {
                        // Try to find by category name in document
                        var categories = doc.Settings.Categories;
                        Category? targetCategory = null;

                        foreach (Category cat in categories)
                        {
                            if (cat.Name.Equals(categoryName, StringComparison.OrdinalIgnoreCase))
                            {
                                targetCategory = cat;
                                break;
                            }
                        }

                        if (targetCategory != null)
                        {
                            count = new FilteredElementCollector(doc)
                                .OfCategoryId(targetCategory.Id)
                                .WhereElementIsNotElementType()
                                .GetElementCount();
                            countType = targetCategory.Name;
                        }
                        else
                        {
                            message = $"Category '{categoryName}' not found. Available categories:\n" +
                                     string.Join(", ", GetAvailableCategories(doc));
                            return Result.Failed;
                        }
                    }
                }

                // Return count information
                var result = new
                {
                    success = true,
                    category = countType,
                    count = count,
                    documentName = doc.Title,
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

        private BuiltInCategory? TryParseBuiltInCategory(string categoryName)
        {
            // Map common category names to BuiltInCategory enum
            var mapping = new Dictionary<string, BuiltInCategory>(StringComparer.OrdinalIgnoreCase)
            {
                { "Walls", BuiltInCategory.OST_Walls },
                { "Doors", BuiltInCategory.OST_Doors },
                { "Windows", BuiltInCategory.OST_Windows },
                { "Floors", BuiltInCategory.OST_Floors },
                { "Roofs", BuiltInCategory.OST_Roofs },
                { "Ceilings", BuiltInCategory.OST_Ceilings },
                { "Columns", BuiltInCategory.OST_Columns },
                { "Beams", BuiltInCategory.OST_StructuralFraming },
                { "Furniture", BuiltInCategory.OST_Furniture },
                { "Rooms", BuiltInCategory.OST_Rooms },
                { "Spaces", BuiltInCategory.OST_MEPSpaces },
                { "Areas", BuiltInCategory.OST_Areas },
                { "Grids", BuiltInCategory.OST_Grids },
                { "Levels", BuiltInCategory.OST_Levels },
            };

            return mapping.TryGetValue(categoryName, out var category) ? category : null;
        }

        private List<string> GetAvailableCategories(Document doc)
        {
            var categories = new List<string>();
            foreach (Category cat in doc.Settings.Categories)
            {
                if (cat.AllowsBoundParameters)
                {
                    categories.Add(cat.Name);
                }
            }
            return categories.OrderBy(c => c).Take(20).ToList();
        }
    }
}
