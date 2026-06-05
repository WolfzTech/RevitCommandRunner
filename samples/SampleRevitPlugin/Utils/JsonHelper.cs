using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace SampleRevitPlugin.Utils
{
    /// <summary>
    /// Helper utilities for JSON serialization and parsing.
    /// Useful for working with command arguments and results.
    /// </summary>
    public static class JsonHelper
    {
        /// <summary>
        /// Parses command arguments from the REVIT_COMMAND_ARGS environment variable.
        /// </summary>
        public static string[]? GetCommandArgs()
        {
            string? argsJson = Environment.GetEnvironmentVariable("REVIT_COMMAND_ARGS");
            if (string.IsNullOrEmpty(argsJson))
                return null;

            return JsonConvert.DeserializeObject<string[]>(argsJson);
        }

        /// <summary>
        /// Safely gets a command argument by index, returning null if not found.
        /// </summary>
        public static string? GetArg(int index)
        {
            var args = GetCommandArgs();
            if (args == null || index >= args.Length)
                return null;

            return args[index];
        }

        /// <summary>
        /// Safely gets a command argument by index, returning a default value if not found.
        /// </summary>
        public static string GetArg(int index, string defaultValue)
        {
            return GetArg(index) ?? defaultValue;
        }

        /// <summary>
        /// Tries to parse a command argument as an integer.
        /// </summary>
        public static bool TryGetIntArg(int index, out int value)
        {
            value = 0;
            var arg = GetArg(index);
            if (string.IsNullOrEmpty(arg))
                return false;

            return int.TryParse(arg, out value);
        }

        /// <summary>
        /// Tries to parse a command argument as a double.
        /// </summary>
        public static bool TryGetDoubleArg(int index, out double value)
        {
            value = 0;
            var arg = GetArg(index);
            if (string.IsNullOrEmpty(arg))
                return false;

            return double.TryParse(arg, out value);
        }

        /// <summary>
        /// Tries to parse a command argument as a boolean.
        /// </summary>
        public static bool TryGetBoolArg(int index, out bool value)
        {
            value = false;
            var arg = GetArg(index);
            if (string.IsNullOrEmpty(arg))
                return false;

            return bool.TryParse(arg, out value);
        }

        /// <summary>
        /// Serializes an object to formatted JSON string.
        /// </summary>
        public static string ToJson(object obj)
        {
            return JsonConvert.SerializeObject(obj, Formatting.Indented);
        }

        /// <summary>
        /// Creates a success result object.
        /// </summary>
        public static string SuccessResult(object data)
        {
            var result = new
            {
                success = true,
                data = data,
                timestamp = DateTime.Now.ToString("o")
            };
            return ToJson(result);
        }

        /// <summary>
        /// Creates an error result object.
        /// </summary>
        public static string ErrorResult(string errorMessage, Exception? ex = null)
        {
            var result = new
            {
                success = false,
                error = errorMessage,
                stackTrace = ex?.StackTrace,
                timestamp = DateTime.Now.ToString("o")
            };
            return ToJson(result);
        }

        /// <summary>
        /// Parses a JSON string to a JObject for dynamic access.
        /// </summary>
        public static JObject? ParseJson(string json)
        {
            try
            {
                return JObject.Parse(json);
            }
            catch
            {
                return null;
            }
        }
    }
}
