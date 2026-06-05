using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using SampleRevitPlugin.Core;
using Newtonsoft.Json;

namespace SampleRevitPlugin.Commands
{
    /// <summary>
    /// Finds and modifies elements by their ID.
    /// Demonstrates element modification and parameter updates.
    /// 
    /// Arguments:
    ///   args[0]: Element ID (integer)
    ///   args[1]: Parameter name to modify
    ///   args[2]: New parameter value
    /// </summary>
    public class ModifyElementCommand : IExternalCommandWithUIApp
    {
        public Result Execute(UIApplication app, ref string message, ElementSet elements)
        {
            try
            {
                var doc = app.ActiveUIDocument.Document;

                // Parse arguments
                if (!TryParseArguments(out int elementId, out string parameterName, out string newValue))
                {
                    message = "Invalid arguments. Expected: elementId parameterName newValue";
                    return Result.Failed;
                }

                using (Transaction trans = new Transaction(doc, "Modify Element"))
                {
                    trans.Start();

                    try
                    {
                        // Get the element
                        Element? elem = doc.GetElement(new ElementId(elementId));
                        if (elem == null)
                        {
                            message = $"Element with ID {elementId} not found.";
                            return Result.Failed;
                        }

                        // Find the parameter
                        Parameter? param = elem.LookupParameter(parameterName);
                        if (param == null)
                        {
                            message = $"Parameter '{parameterName}' not found on element {elementId}.\n" +
                                     $"Available parameters: {string.Join(", ", GetParameterNames(elem))}";
                            return Result.Failed;
                        }

                        if (param.IsReadOnly)
                        {
                            message = $"Parameter '{parameterName}' is read-only and cannot be modified.";
                            return Result.Failed;
                        }

                        // Set the parameter value based on its storage type
                        bool success = false;
                        object? actualValue = null;

                        switch (param.StorageType)
                        {
                            case StorageType.String:
                                success = param.Set(newValue);
                                actualValue = param.AsString();
                                break;

                            case StorageType.Integer:
                                if (int.TryParse(newValue, out int intValue))
                                {
                                    success = param.Set(intValue);
                                    actualValue = param.AsInteger();
                                }
                                break;

                            case StorageType.Double:
                                if (double.TryParse(newValue, out double doubleValue))
                                {
                                    success = param.Set(doubleValue);
                                    actualValue = param.AsDouble();
                                }
                                break;

                            case StorageType.ElementId:
                                if (int.TryParse(newValue, out int idValue))
                                {
                                    success = param.Set(new ElementId(idValue));
                                    actualValue = param.AsElementId().IntegerValue;
                                }
                                break;
                        }

                        if (!success)
                        {
                            trans.RollBack();
                            message = $"Failed to set parameter '{parameterName}' to '{newValue}'. " +
                                     $"Parameter type is {param.StorageType}.";
                            return Result.Failed;
                        }

                        trans.Commit();

                        // Return success info
                        var result = new
                        {
                            success = true,
                            elementId = elementId,
                            elementName = elem.Name,
                            elementCategory = elem.Category?.Name ?? "N/A",
                            parameterName = parameterName,
                            parameterType = param.StorageType.ToString(),
                            oldValue = "N/A", // We don't track old value in this simple example
                            newValue = actualValue,
                            timestamp = DateTime.Now.ToString("o")
                        };

                        message = JsonConvert.SerializeObject(result, Formatting.Indented);
                        return Result.Succeeded;
                    }
                    catch (Exception ex)
                    {
                        trans.RollBack();
                        throw new Exception($"Failed to modify element: {ex.Message}", ex);
                    }
                }
            }
            catch (Exception ex)
            {
                message = $"Error: {ex.Message}\n\nStack trace:\n{ex.StackTrace}";
                return Result.Failed;
            }
        }

        private bool TryParseArguments(out int elementId, out string parameterName, out string newValue)
        {
            elementId = 0;
            parameterName = string.Empty;
            newValue = string.Empty;

            string? argsJson = Environment.GetEnvironmentVariable("REVIT_COMMAND_ARGS");
            if (string.IsNullOrEmpty(argsJson))
                return false;

            string[]? args = JsonConvert.DeserializeObject<string[]>(argsJson);
            if (args == null || args.Length < 3)
                return false;

            if (!int.TryParse(args[0], out elementId))
                return false;

            parameterName = args[1];
            newValue = args[2];

            return true;
        }

        private List<string> GetParameterNames(Element elem)
        {
            var names = new List<string>();
            foreach (Parameter param in elem.Parameters)
            {
                if (!param.IsReadOnly && !string.IsNullOrEmpty(param.Definition.Name))
                {
                    names.Add(param.Definition.Name);
                }
            }
            return names.Take(20).ToList();
        }
    }
}
