using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.RegularExpressions;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using RevitCommandRunner.Models;
#if NETCOREAPP
using System.Runtime.Loader;
#endif

namespace RevitCommandRunner.Core
{
    /// <summary>
    /// run_csharp: compiles a C# method body sent by an AI agent with Roslyn and runs it inside Revit.
    /// The body sees app (UIApplication), uidoc (UIDocument), doc (Document), args (string[]) and
    /// output (Dictionary&lt;string, object&gt; merged into the result's customData); its return value is
    /// serialized to customData.result.
    /// </summary>
    public static class CSharpScriptRunner
    {
        private static readonly string[] DefaultUsings =
        {
            "System", "System.Collections.Generic", "System.IO", "System.Linq", "System.Text",
            "Autodesk.Revit.DB", "Autodesk.Revit.DB.Architecture", "Autodesk.Revit.DB.Structure",
            "Autodesk.Revit.UI", "Autodesk.Revit.UI.Selection"
        };

        private const int MaxResultChars = 2_000_000;

        public static BuiltinCommands.BuiltinResult Execute(UIApplication app, CommandRequest request, RevitCommandRunnerConfig config)
        {
            var p = request.Params ?? new JObject();
            var data = new Dictionary<string, object>();

            // Opt-in, read fresh so the setting applies without restarting Revit
            var current = RevitCommandRunnerConfig.FromFile(RevitCommandRunnerConfig.GetDefaultConfigPath());
            if (!current.EnableCodeExecution)
            {
                return Fail(data,
                    "run_csharp is turned off. To allow AI agents to run C# code in Revit, rerun the RevitCommandRunner installer " +
                    "and tick \"Allow AI to run C# code\", or set \"enableCodeExecution\": true in " +
                    RevitCommandRunnerConfig.GetDefaultConfigPath() + ". Until then, build a command DLL and use execute_revit_command.");
            }

            string code = p.Value<string>("code") ?? "";
            if (string.IsNullOrWhiteSpace(code))
                return Fail(data, "code is required.");

            string helpers = p.Value<string>("helpers") ?? "";
            var extraUsings = (p["usings"] as JArray)?.Select(t => t.ToString()).ToList() ?? new List<string>();
            var extraRefs = (p["references"] as JArray)?.Select(t => t.ToString()).ToList() ?? new List<string>();
            var args = (p["args"] as JArray)?.Select(t => t.ToString()).ToArray() ?? Array.Empty<string>();
            string mode = (p.Value<string>("transaction") ?? "auto").Trim().ToLowerInvariant();
            if (mode != "auto" && mode != "none" && mode != "rollback")
                return Fail(data, "transaction must be auto, none or rollback.");

            bool ownsTransactions = Regex.IsMatch(code + "\n" + helpers, @"\bnew\s+(Transaction|TransactionGroup|SubTransaction)\s*\(");

            // Keep a copy of every script for the user to review
            string baseDir = Path.GetDirectoryName(config.ResultsDirectory.TrimEnd('\\', '/')) ?? config.ResultsDirectory;
            string scriptsDir = Path.Combine(baseDir, "scripts");
            string scriptFile = Path.Combine(scriptsDir, SafeFileName(request.Id) + ".cs");
            try
            {
                Directory.CreateDirectory(scriptsDir);
                File.WriteAllText(scriptFile,
                    $"// run_csharp {request.Id} at {DateTime.Now:yyyy-MM-dd HH:mm:ss}, transaction: {mode}, document: {app.ActiveUIDocument?.Document?.Title ?? "(none)"}\n" +
                    (extraUsings.Count > 0 ? "// usings: " + string.Join(", ", extraUsings) + "\n" : "") +
                    (extraRefs.Count > 0 ? "// references: " + string.Join(", ", extraRefs) + "\n" : "") +
                    code + (helpers.Length > 0 ? "\n\n// ---- helpers ----\n" + helpers : "") + "\n");
                data["scriptFile"] = scriptFile;
            }
            catch { }

            if (!RoslynResolver.EnsureRegistered(out string resolverError))
                return Fail(data, resolverError);

            // Compile (in a separate non-inlined method so Roslyn is loaded only after the resolver is registered)
            var compile = ScriptCompiler.Compile(code, helpers, DefaultUsings.Concat(extraUsings), extraRefs);
            if (compile.Warnings.Count > 0) data["compilerWarnings"] = compile.Warnings;
            if (compile.Assembly == null)
            {
                data["compilerErrors"] = compile.Errors;
                return Fail(data, "Compilation failed:\n" + string.Join("\n", compile.Errors.Take(20)) +
                                  (compile.Errors.Count > 20 ? $"\n... and {compile.Errors.Count - 20} more" : ""));
            }

            var uiDoc = app.ActiveUIDocument;
            var doc = uiDoc?.Document;
            var output = new Dictionary<string, object>();
            var failures = new FailureCollector();
            Action? unload = null;

            // Transaction handling
            bool wrap = doc != null && mode != "none" && !(mode == "auto" && ownsTransactions);
            TransactionGroup? group = null;
            Transaction? tx = null;
            try
            {
                var (assembly, unloadFn) = ScriptLoader.Load(compile.Assembly, compile.Pdb);
                unload = unloadFn;
                var method = assembly.GetType("AIScript.Script")!.GetMethod("__Run", BindingFlags.Public | BindingFlags.Static)!;

                if (doc != null && mode == "rollback")
                {
                    group = new TransactionGroup(doc, "AI: C# script (rolled back)");
                    group.Start();
                }
                if (wrap && !(mode == "rollback" && ownsTransactions))
                {
                    tx = new Transaction(doc, "AI: C# script");
                    var opts = tx.GetFailureHandlingOptions();
                    opts.SetFailuresPreprocessor(failures);
                    opts.SetClearAfterRollback(true);
                    tx.SetFailureHandlingOptions(opts);
                    tx.Start();
                }

                object? returned;
                try
                {
                    returned = method.Invoke(null, new object?[] { app, uiDoc, doc, args, output });
                }
                catch (TargetInvocationException tie) when (tie.InnerException != null)
                {
                    throw new ScriptException(tie.InnerException);
                }

                if (tx != null)
                {
                    if (mode == "rollback")
                    {
                        tx.RollBack();
                    }
                    else
                    {
                        var status = tx.Commit();
                        if (status != TransactionStatus.Committed)
                        {
                            AddFailures(data, failures);
                            return Fail(data, $"The script ran, but Revit did not commit its changes (status {status}). " +
                                              (failures.Errors.Count > 0 ? "Errors: " + string.Join("; ", failures.Errors) : ""));
                        }
                    }
                }
                group?.RollBack();

                data["transaction"] = doc == null ? "none (no document open)"
                    : mode == "rollback" ? "rolled back"
                    : tx != null ? "committed"
                    : mode == "none" ? "none (transaction: none)" : "none (script managed its own)";

                // Serialize while the script assembly is still loaded
                if (returned != null)
                    data["result"] = ToJson(returned, out bool truncated, data);
                foreach (var kv in output)
                    if (!data.ContainsKey(kv.Key))
                        data[kv.Key] = kv.Value is string || kv.Value == null || kv.Value.GetType().IsPrimitive ? kv.Value! : ToJson(kv.Value, out _, data);

                AddFailures(data, failures);
                return new BuiltinCommands.BuiltinResult
                {
                    Success = true,
                    Message = mode == "rollback" ? "Script ran; all model changes were rolled back." : "Script ran.",
                    Data = data
                };
            }
            catch (ScriptException ex)
            {
                RollBackQuietly(tx, group);
                AddFailures(data, failures);
                var inner = ex.InnerException!;
                data["exception"] = new Dictionary<string, object>
                {
                    ["type"] = inner.GetType().FullName ?? inner.GetType().Name,
                    ["message"] = inner.Message,
                    ["stackTrace"] = ScriptStack(inner),
                };
                return Fail(data, $"Script threw {inner.GetType().Name}: {inner.Message}" +
                                  (tx != null || group != null ? " (changes rolled back)" : ""));
            }
            catch (Exception ex)
            {
                RollBackQuietly(tx, group);
                AddFailures(data, failures);
                return Fail(data, $"run_csharp failed: {ex.GetType().Name}: {ex.Message}");
            }
            finally
            {
                tx?.Dispose();
                group?.Dispose();
                try { unload?.Invoke(); } catch { }
            }
        }

        private static BuiltinCommands.BuiltinResult Fail(Dictionary<string, object> data, string message) =>
            new BuiltinCommands.BuiltinResult { Success = false, Message = message, Data = data };

        private static void RollBackQuietly(Transaction? tx, TransactionGroup? group)
        {
            try { if (tx != null && tx.GetStatus() == TransactionStatus.Started) tx.RollBack(); } catch { }
            try { if (group != null && group.GetStatus() == TransactionStatus.Started) group.RollBack(); } catch { }
        }

        private static void AddFailures(Dictionary<string, object> data, FailureCollector f)
        {
            if (f.Warnings.Count > 0) data["revitWarnings"] = f.Warnings;
            if (f.Errors.Count > 0) data["revitErrors"] = f.Errors;
        }

        /// <summary>Stack trace lines from the script itself, with user line numbers.</summary>
        private static List<string> ScriptStack(Exception ex)
        {
            var lines = (ex.StackTrace ?? "").Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(l => l.Trim()).ToList();
            var own = lines.TakeWhile(l => !l.Contains("System.RuntimeMethodHandle") && !l.Contains("System.Reflection.")).ToList();
            return own.Count > 0 ? own : lines.Take(15).ToList();
        }

        private sealed class ScriptException : Exception
        {
            public ScriptException(Exception inner) : base(inner.Message, inner) { }
        }

        /// <summary>Dismisses warnings (so no dialog blocks Revit) and records warnings and errors.</summary>
        private sealed class FailureCollector : IFailuresPreprocessor
        {
            public List<string> Warnings { get; } = new List<string>();
            public List<string> Errors { get; } = new List<string>();

            public FailureProcessingResult PreprocessFailures(FailuresAccessor accessor)
            {
                bool hasError = false;
                foreach (var f in accessor.GetFailureMessages())
                {
                    string text = f.GetDescriptionText();
                    if (f.GetSeverity() == FailureSeverity.Warning)
                    {
                        Warnings.Add(text);
                        accessor.DeleteWarning(f);
                    }
                    else
                    {
                        Errors.Add(text);
                        hasError = true;
                    }
                }
                return hasError ? FailureProcessingResult.ProceedWithRollBack : FailureProcessingResult.Continue;
            }
        }

        // ------------------------------------------------------------------ result serialization

        private static JToken ToJson(object value, out bool truncated, Dictionary<string, object> data)
        {
            truncated = false;
            var settings = new JsonSerializerSettings
            {
                ReferenceLoopHandling = ReferenceLoopHandling.Ignore,
                MaxDepth = 6,
                Converters = { new RevitJsonConverter() },
                Error = (s, e) => e.ErrorContext.Handled = true,
            };
            var serializer = JsonSerializer.Create(settings);
            JToken token;
            try
            {
                token = JToken.FromObject(value, serializer);
            }
            catch (Exception ex)
            {
                return new JValue($"<could not serialize {value.GetType().Name}: {ex.Message}>");
            }
            string text = token.ToString(Formatting.None);
            if (text.Length > MaxResultChars)
            {
                truncated = true;
                data["resultTruncated"] = $"Result was {text.Length:N0} characters; only the first {MaxResultChars:N0} are returned. Return less data.";
                return new JValue(text.Substring(0, MaxResultChars));
            }
            return token;
        }

        /// <summary>Compact JSON for Revit objects that would otherwise serialize their whole object graph.</summary>
        private sealed class RevitJsonConverter : JsonConverter
        {
            public override bool CanRead => false;

            public override bool CanConvert(Type t) =>
                typeof(ElementId).IsAssignableFrom(t) || typeof(Element).IsAssignableFrom(t) || typeof(XYZ).IsAssignableFrom(t)
                || typeof(UV).IsAssignableFrom(t) || typeof(Document).IsAssignableFrom(t) || typeof(Parameter).IsAssignableFrom(t)
                || typeof(BoundingBoxXYZ).IsAssignableFrom(t) || typeof(Category).IsAssignableFrom(t)
                || typeof(Curve).IsAssignableFrom(t) || typeof(GeometryObject).IsAssignableFrom(t);

            public override void WriteJson(JsonWriter writer, object? value, JsonSerializer serializer)
            {
                JToken token;
                switch (value)
                {
                    case null: token = JValue.CreateNull(); break;
                    case ElementId id: token = new JValue(IdValue(id)); break;
                    case XYZ p: token = new JArray(Math.Round(p.X, 6), Math.Round(p.Y, 6), Math.Round(p.Z, 6)); break;
                    case UV uv: token = new JArray(Math.Round(uv.U, 6), Math.Round(uv.V, 6)); break;
                    case Document d: token = new JObject { ["title"] = d.Title, ["path"] = d.PathName }; break;
                    case Category c: token = new JObject { ["id"] = IdValue(c.Id), ["name"] = c.Name }; break;
                    case Parameter prm:
                        token = new JObject
                        {
                            ["name"] = prm.Definition?.Name,
                            ["value"] = prm.StorageType == StorageType.String ? prm.AsString() : prm.AsValueString(),
                        };
                        break;
                    case BoundingBoxXYZ bb:
                        token = new JObject
                        {
                            ["min"] = JToken.FromObject(bb.Transform.OfPoint(bb.Min), serializer),
                            ["max"] = JToken.FromObject(bb.Transform.OfPoint(bb.Max), serializer),
                        };
                        break;
                    case Line line when line.IsBound:
                        token = new JObject
                        {
                            ["type"] = "Line",
                            ["start"] = JToken.FromObject(line.GetEndPoint(0), serializer),
                            ["end"] = JToken.FromObject(line.GetEndPoint(1), serializer),
                        };
                        break;
                    case Curve curve when curve.IsBound:
                        token = new JObject
                        {
                            ["type"] = curve.GetType().Name,
                            ["start"] = JToken.FromObject(curve.GetEndPoint(0), serializer),
                            ["end"] = JToken.FromObject(curve.GetEndPoint(1), serializer),
                            ["length"] = Math.Round(curve.Length, 6),
                        };
                        break;
                    case GeometryObject g: token = new JObject { ["type"] = g.GetType().Name }; break;
                    case Element e:
                        var o = new JObject
                        {
                            ["id"] = IdValue(e.Id),
                            ["name"] = SafeGet(() => e.Name),
                            ["category"] = SafeGet(() => e.Category?.Name),
                            ["class"] = e.GetType().Name,
                        };
                        token = o;
                        break;
                    default: token = new JValue(value.ToString()); break;
                }
                token.WriteTo(writer);
            }

            public override object ReadJson(JsonReader reader, Type objectType, object? existingValue, JsonSerializer serializer) =>
                throw new NotSupportedException();

            private static string? SafeGet(Func<string?> f)
            {
                try { return f(); } catch { return null; }
            }
        }

#if NETCOREAPP
        private static long IdValue(ElementId id) => id.Value;
#else
        private static long IdValue(ElementId id) => id.IntegerValue;
#endif

        private static string SafeFileName(string s)
        {
            foreach (var c in Path.GetInvalidFileNameChars()) s = s.Replace(c, '_');
            return s;
        }

        // ------------------------------------------------------------------ loading the compiled script

        private static class ScriptLoader
        {
            public static (Assembly, Action?) Load(byte[] image, byte[]? pdb)
            {
#if NETCOREAPP
                var alc = new ScriptLoadContext();
                using var ms = new MemoryStream(image);
                using var symbols = pdb != null ? new MemoryStream(pdb) : null;
                return (alc.LoadFromStream(ms, symbols), alc.Unload);
#else
                // .NET Framework cannot unload; each script stays loaded until Revit closes (small, a few KB)
                return (pdb != null ? Assembly.Load(image, pdb) : Assembly.Load(image), null);
#endif
            }
        }

#if NETCOREAPP
        /// <summary>Collectible context for one script; every dependency comes from the context that loaded the add-in.</summary>
        private sealed class ScriptLoadContext : AssemblyLoadContext
        {
            public ScriptLoadContext() : base("RevitCommandRunner.Script", isCollectible: true) { }

            protected override Assembly? Load(AssemblyName assemblyName)
            {
                var host = GetLoadContext(typeof(CSharpScriptRunner).Assembly);
                if (host != null && host != Default)
                {
                    var match = host.Assemblies.FirstOrDefault(a => string.Equals(a.GetName().Name, assemblyName.Name, StringComparison.OrdinalIgnoreCase));
                    if (match != null) return match;
                }
                return null; // default context
            }
        }
#endif
    }

    /// <summary>
    /// Finds the Roslyn assemblies, which live in the bundle's shared Contents\Roslyn\(net48|netcore) folder
    /// instead of next to the add-in DLL for each Revit year.
    /// </summary>
    internal static class RoslynResolver
    {
        private static bool _registered;
        private static string? _dir;
        private static readonly Dictionary<string, Assembly> _loaded = new Dictionary<string, Assembly>(StringComparer.OrdinalIgnoreCase);

        public static bool EnsureRegistered(out string error)
        {
            error = string.Empty;
            if (_registered)
                return Check(out error);
            _registered = true;

            string here = Path.GetDirectoryName(typeof(RoslynResolver).Assembly.Location) ?? "";
#if NETCOREAPP
            const string kind = "netcore";
#else
            const string kind = "net48";
#endif
            _dir = new[] { Path.Combine(here, "..", "Roslyn", kind), Path.Combine(here, "Roslyn", kind), here }
                .Select(d => { try { return Path.GetFullPath(d); } catch { return d; } })
                .FirstOrDefault(d => File.Exists(Path.Combine(d, "Microsoft.CodeAnalysis.CSharp.dll")));

            if (_dir != null)
            {
#if NETCOREAPP
                var alc = AssemblyLoadContext.GetLoadContext(typeof(RoslynResolver).Assembly);
                if (alc != null)
                    alc.Resolving += (ctx, name) => LoadFromDir(name.Name, path => ctx.LoadFromAssemblyPath(path));
#endif
                AppDomain.CurrentDomain.AssemblyResolve += (s, e) => LoadFromDir(new AssemblyName(e.Name).Name, Assembly.LoadFrom);
            }
            return Check(out error);
        }

        private static bool Check(out string error)
        {
            error = _dir == null
                ? "The C# compiler (Roslyn) was not found in the RevitCommandRunner bundle (Contents\\Roslyn). Reinstall RevitCommandRunner."
                : string.Empty;
            return _dir != null;
        }

        private static Assembly? LoadFromDir(string? name, Func<string, Assembly> load)
        {
            if (_dir == null || string.IsNullOrEmpty(name)) return null;
            lock (_loaded)
            {
                if (_loaded.TryGetValue(name!, out var cached)) return cached;
                string path = Path.Combine(_dir, name + ".dll");
                if (!File.Exists(path)) return null;
                try
                {
                    var asm = load(path);
                    _loaded[name!] = asm;
                    return asm;
                }
                catch
                {
                    return null;
                }
            }
        }
    }

    /// <summary>Wraps the user's code and compiles it. Kept separate so Roslyn types are touched only here.</summary>
    internal static class ScriptCompiler
    {
        public sealed class Output
        {
            public byte[]? Assembly { get; set; }
            public byte[]? Pdb { get; set; }
            public List<string> Errors { get; } = new List<string>();
            public List<string> Warnings { get; } = new List<string>();
        }

        private static List<Microsoft.CodeAnalysis.MetadataReference>? _baseReferences;

        private static readonly Regex UsingLine = new Regex(
            @"^\s*using\s+((static\s+)?[A-Za-z_][\w.]*|[A-Za-z_]\w*\s*=\s*[A-Za-z_][\w.<>, ]*)\s*;\s*$", RegexOptions.Compiled);

        [MethodImpl(MethodImplOptions.NoInlining)]
        public static Output Compile(string code, string helpers, IEnumerable<string> usings, IList<string> extraReferences)
        {
            var result = new Output();
            var allUsings = new List<string>(usings.Select(u => u.Trim().TrimEnd(';').Replace("using ", "").Trim()));

            // Leading "using X;" lines in the body move to the top; blank lines keep line numbers aligned
            code = LiftUsings(code, allUsings);
            helpers = LiftUsings(helpers, allUsings);

            var sb = new StringBuilder();
            foreach (var u in allUsings.Where(u => u.Length > 0).Distinct())
                sb.Append("using ").Append(u).Append(";\n");
            sb.Append("namespace AIScript {\n");
            sb.Append("public static class Script {\n");
            sb.Append("public static object __Run(Autodesk.Revit.UI.UIApplication app, Autodesk.Revit.UI.UIDocument uidoc, Autodesk.Revit.DB.Document doc, string[] args, System.Collections.Generic.Dictionary<string, object> output) {\n");
            sb.Append("#line 1 \"script.cs\"\n");
            sb.Append(code).Append('\n');
            sb.Append("#line default\n");
            sb.Append("#pragma warning disable CS0162\nreturn null;\n#pragma warning restore CS0162\n");
            sb.Append("}\n}\n");
            if (helpers.Trim().Length > 0)
            {
                sb.Append("#line 1 \"helpers.cs\"\n");
                sb.Append(helpers).Append('\n');
                sb.Append("#line default\n");
            }
            sb.Append("}\n");

            var tree = Microsoft.CodeAnalysis.CSharp.CSharpSyntaxTree.ParseText(sb.ToString(),
                new Microsoft.CodeAnalysis.CSharp.CSharpParseOptions(Microsoft.CodeAnalysis.CSharp.LanguageVersion.Latest));

            var references = new List<Microsoft.CodeAnalysis.MetadataReference>(BaseReferences());
            foreach (var r in extraReferences)
            {
                if (!File.Exists(r)) { result.Errors.Add($"reference not found: {r}"); continue; }
                references.Add(Microsoft.CodeAnalysis.MetadataReference.CreateFromFile(r));
            }
            if (result.Errors.Count > 0) return result;

            var compilation = Microsoft.CodeAnalysis.CSharp.CSharpCompilation.Create(
                "AIScript_" + Guid.NewGuid().ToString("N"),
                new[] { tree },
                references,
                new Microsoft.CodeAnalysis.CSharp.CSharpCompilationOptions(
                    Microsoft.CodeAnalysis.OutputKind.DynamicallyLinkedLibrary,
                    optimizationLevel: Microsoft.CodeAnalysis.OptimizationLevel.Debug,
                    platform: Microsoft.CodeAnalysis.Platform.X64,
                    allowUnsafe: true));

            using var pe = new MemoryStream();
            using var pdb = new MemoryStream();
            // Portable PDB so exception stack traces carry script.cs line numbers
            var emit = compilation.Emit(pe, pdb, options: new Microsoft.CodeAnalysis.Emit.EmitOptions(
                debugInformationFormat: Microsoft.CodeAnalysis.Emit.DebugInformationFormat.PortablePdb));
            foreach (var d in emit.Diagnostics)
            {
                if (d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Hidden) continue;
                if (d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Info) continue;
                var span = d.Location.GetMappedLineSpan();
                string where = span.IsValid && !string.IsNullOrEmpty(span.Path)
                    ? $"{span.Path}({span.StartLinePosition.Line + 1},{span.StartLinePosition.Character + 1})"
                    : "(generated)";
                string text = $"{where}: {d.Id}: {d.GetMessage()}";
                if (d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error) result.Errors.Add(text);
                else if (d.Id != "CS1701" && d.Id != "CS1702") result.Warnings.Add(text);
            }
            if (emit.Success)
            {
                result.Assembly = pe.ToArray();
                result.Pdb = pdb.ToArray();
            }
            return result;
        }

        private static string LiftUsings(string source, List<string> usings)
        {
            if (string.IsNullOrEmpty(source)) return source;
            var lines = source.Replace("\r\n", "\n").Split('\n');
            for (int i = 0; i < lines.Length; i++)
            {
                var t = lines[i].Trim();
                if (t.Length == 0 || t.StartsWith("//")) continue;
                var m = UsingLine.Match(lines[i]);
                if (!m.Success) break;
                usings.Add(m.Groups[1].Value.Trim());
                lines[i] = "";
            }
            return string.Join("\n", lines);
        }

        /// <summary>Framework assemblies plus the Revit API, built once per Revit session.</summary>
        private static List<Microsoft.CodeAnalysis.MetadataReference> BaseReferences()
        {
            if (_baseReferences != null) return _baseReferences;

            var paths = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            void Add(string? path)
            {
                if (string.IsNullOrEmpty(path) || !File.Exists(path)) return;
                string name = Path.GetFileNameWithoutExtension(path);
                if (paths.ContainsKey(name)) return;
                try { AssemblyName.GetAssemblyName(path); } catch { return; } // not a managed assembly
                paths[name] = path!;
            }

            var loaded = AppDomain.CurrentDomain.GetAssemblies()
                .Where(a => !a.IsDynamic)
                .Select(a => { try { return a.Location; } catch { return ""; } })
                .Where(l => !string.IsNullOrEmpty(l))
                .GroupBy(l => Path.GetFileNameWithoutExtension(l), StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

            // Revit API first
            foreach (var n in new[] { "RevitAPI", "RevitAPIUI" })
                if (loaded.TryGetValue(n, out var l)) Add(l);

#if NETCOREAPP
            // Every managed assembly of the .NET runtime, then of the Windows Desktop runtime (WPF/WinForms)
            string runtimeDir = Path.GetDirectoryName(typeof(object).Assembly.Location) ?? "";
            foreach (var f in Directory.GetFiles(runtimeDir, "*.dll"))
                if (Path.GetFileName(f).StartsWith("System.") || Path.GetFileName(f).StartsWith("Microsoft.CSharp") ||
                    Path.GetFileName(f) is "mscorlib.dll" or "netstandard.dll" or "Microsoft.Win32.Primitives.dll" or "Microsoft.Win32.Registry.dll")
                    Add(f);
            // ...\shared\Microsoft.NETCore.App\8.0.x -> ...\shared\Microsoft.WindowsDesktop.App\8.0.x
            string? desktopDir = loaded.TryGetValue("PresentationCore", out var pc) ? Path.GetDirectoryName(pc) : null;
            if (desktopDir == null || !Directory.Exists(desktopDir))
            {
                var candidate = Path.Combine(Path.GetDirectoryName(Path.GetDirectoryName(runtimeDir)) ?? "", "Microsoft.WindowsDesktop.App", Path.GetFileName(runtimeDir));
                desktopDir = Directory.Exists(candidate) ? candidate : null;
            }
            if (desktopDir != null)
            {
                foreach (var f in Directory.GetFiles(desktopDir, "*.dll"))
                {
                    var n = Path.GetFileName(f);
                    if (n.StartsWith("System.") || n.StartsWith("Presentation") || n is "WindowsBase.dll" or "UIAutomationTypes.dll")
                        Add(f);
                }
            }
#else
            string fx = System.Runtime.InteropServices.RuntimeEnvironment.GetRuntimeDirectory();
            foreach (var n in new[] { "mscorlib", "System", "System.Core", "System.Data", "System.Drawing", "System.Xml", "System.Xml.Linq",
                                      "System.Numerics", "Microsoft.CSharp", "System.Windows.Forms", "System.Runtime", "netstandard" })
            {
                if (loaded.TryGetValue(n, out var l)) Add(l);
                Add(Path.Combine(fx, n + ".dll"));
                Add(Path.Combine(fx, "Facades", n + ".dll"));
            }
            foreach (var n in new[] { "PresentationCore", "PresentationFramework", "WindowsBase", "System.Xaml" })
            {
                if (loaded.TryGetValue(n, out var l)) Add(l);
                Add(Path.Combine(fx, "WPF", n + ".dll"));
                Add(Path.Combine(fx, n + ".dll"));
            }
#endif
            _baseReferences = paths.Values.Select(p => (Microsoft.CodeAnalysis.MetadataReference)Microsoft.CodeAnalysis.MetadataReference.CreateFromFile(p)).ToList();
            return _baseReferences;
        }
    }
}
