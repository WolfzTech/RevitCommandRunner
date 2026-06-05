using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using SampleRevitPlugin.Core;
using Newtonsoft.Json;

namespace SampleRevitPlugin.Commands
{
    /// <summary>
    /// Creates a wall between two points with a specified height.
    /// Demonstrates how to accept arguments and perform element creation with transactions.
    /// 
    /// Arguments:
    ///   args[0]: Start X coordinate (in feet)
    ///   args[1]: Start Y coordinate (in feet)
    ///   args[2]: Start Z coordinate (in feet)
    ///   args[3]: End X coordinate (in feet)
    ///   args[4]: End Y coordinate (in feet)
    ///   args[5]: End Z coordinate (in feet)
    ///   args[6]: Height (in feet) - optional, defaults to 10
    /// </summary>
    public class CreateWallCommand : IExternalCommandWithUIApp
    {
        public Result Execute(UIApplication app, ref string message, ElementSet elements)
        {
            try
            {
                var doc = app.ActiveUIDocument.Document;
                var uidoc = app.ActiveUIDocument;

                // Parse arguments (expecting coordinates in feet)
                if (!TryParseArguments(out double startX, out double startY, out double startZ,
                    out double endX, out double endY, out double endZ, out double height))
                {
                    message = "Invalid arguments. Expected: startX startY startZ endX endY endZ [height]";
                    return Result.Failed;
                }

                Wall? wall = null;
                ElementId wallId = ElementId.InvalidElementId;

                using (Transaction trans = new Transaction(doc, "Create Wall"))
                {
                    trans.Start();

                    try
                    {
                        // Create points (coordinates are in feet)
                        XYZ start = new XYZ(startX, startY, startZ);
                        XYZ end = new XYZ(endX, endY, endZ);

                        // Create line
                        Line line = Line.CreateBound(start, end);

                        // Find the first available wall type
                        FilteredElementCollector collector = new FilteredElementCollector(doc);
                        WallType? wallType = collector.OfClass(typeof(WallType))
                            .Cast<WallType>()
                            .FirstOrDefault();

                        if (wallType == null)
                        {
                            message = "No wall types found in the document.";
                            return Result.Failed;
                        }

                        // Find the first level or use the active view's level
                        Level? level = new FilteredElementCollector(doc)
                            .OfClass(typeof(Level))
                            .Cast<Level>()
                            .OrderBy(l => l.Elevation)
                            .FirstOrDefault();

                        if (level == null)
                        {
                            message = "No levels found in the document.";
                            return Result.Failed;
                        }

                        // Create the wall
                        wall = Wall.Create(doc, line, wallType.Id, level.Id, height, 0, false, false);
                        wallId = wall.Id;

                        trans.Commit();
                    }
                    catch (Exception ex)
                    {
                        trans.RollBack();
                        throw new Exception($"Failed to create wall: {ex.Message}", ex);
                    }
                }

                // Return information about the created wall
                var result = new
                {
                    success = true,
                    wallId = wallId.IntegerValue,
                    startPoint = new { x = startX, y = startY, z = startZ },
                    endPoint = new { x = endX, y = endY, z = endZ },
                    height = height,
                    length = Math.Sqrt(Math.Pow(endX - startX, 2) + Math.Pow(endY - startY, 2)),
                    wallTypeName = wall?.WallType.Name,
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

        private bool TryParseArguments(out double startX, out double startY, out double startZ,
            out double endX, out double endY, out double endZ, out double height)
        {
            startX = startY = startZ = endX = endY = endZ = height = 0;

            // Get arguments from environment variable (set by RevitCommandRunner)
            string? argsJson = Environment.GetEnvironmentVariable("REVIT_COMMAND_ARGS");
            if (string.IsNullOrEmpty(argsJson))
                return false;

            string[]? args = JsonConvert.DeserializeObject<string[]>(argsJson);
            if (args == null || args.Length < 6)
                return false;

            if (!double.TryParse(args[0], out startX)) return false;
            if (!double.TryParse(args[1], out startY)) return false;
            if (!double.TryParse(args[2], out startZ)) return false;
            if (!double.TryParse(args[3], out endX)) return false;
            if (!double.TryParse(args[4], out endY)) return false;
            if (!double.TryParse(args[5], out endZ)) return false;

            // Height is optional, default to 10 feet
            height = 10;
            if (args.Length > 6)
            {
                double.TryParse(args[6], out height);
            }

            return true;
        }
    }
}
