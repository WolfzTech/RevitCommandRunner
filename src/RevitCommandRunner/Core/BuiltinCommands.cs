using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Newtonsoft.Json.Linq;
using RevitCommandRunner.Models;

namespace RevitCommandRunner.Core
{
    /// <summary>
    /// Commands run by the add-in itself, without a user DLL: view listing, activation,
    /// view properties, 3D camera control and image capture.
    /// All lengths are in the units given by the "units" parameter (feet, the Revit internal unit, by default).
    /// </summary>
    public static class BuiltinCommands
    {
        public class BuiltinResult
        {
            public bool Success { get; set; }
            public string Message { get; set; } = string.Empty;
            public Dictionary<string, object> Data { get; set; } = new Dictionary<string, object>();
        }

        private class CommandException : Exception
        {
            public CommandException(string message) : base(message) { }
        }

        public static readonly string[] Names =
        {
            "list_views", "get_view_info", "activate_view", "set_view_properties",
            "set_view_camera", "create_3d_view", "capture_view", "run_csharp"
        };

        public static BuiltinResult Execute(UIApplication app, CommandRequest request, RevitCommandRunnerConfig config)
        {
            if (string.Equals(request.Builtin?.Trim(), "run_csharp", StringComparison.OrdinalIgnoreCase))
                return CSharpScriptRunner.Execute(app, request, config);

            var p = request.Params ?? new JObject();
            try
            {
                var uiDoc = app.ActiveUIDocument
                    ?? throw new CommandException("No document is open in this Revit instance.");

                Dictionary<string, object> data;
                switch ((request.Builtin ?? string.Empty).Trim().ToLowerInvariant())
                {
                    case "list_views": data = ListViews(uiDoc, p); break;
                    case "get_view_info": data = ViewInfo(uiDoc, ResolveView(uiDoc, p, true), Units(p)); break;
                    case "activate_view": data = ActivateView(uiDoc, p); break;
                    case "set_view_properties": data = SetViewProperties(uiDoc, p); break;
                    case "set_view_camera": data = SetViewCamera(uiDoc, p); break;
                    case "create_3d_view": data = Create3DView(uiDoc, p); break;
                    case "capture_view": data = CaptureView(uiDoc, p, config, request.Id); break;
                    default:
                        throw new CommandException(
                            $"Unknown built-in command '{request.Builtin}'. Available: {string.Join(", ", Names)}");
                }

                var message = data.TryGetValue("message", out var m) ? m?.ToString() ?? "" : "";
                data.Remove("message");
                return new BuiltinResult { Success = true, Message = message, Data = data };
            }
            catch (CommandException ex)
            {
                return new BuiltinResult { Success = false, Message = ex.Message };
            }
            catch (Autodesk.Revit.Exceptions.ApplicationException ex)
            {
                return new BuiltinResult { Success = false, Message = $"Revit refused: {ex.Message}" };
            }
        }

        // ------------------------------------------------------------------ list / info

        private static Dictionary<string, object> ListViews(UIDocument uiDoc, JObject p)
        {
            var doc = uiDoc.Document;
            bool includeTemplates = p.Value<bool?>("includeTemplates") ?? false;
            string? nameContains = p.Value<string>("nameContains");
            string? viewType = p.Value<string>("viewType");
            int limit = p.Value<int?>("limit") ?? 200;

            var openIds = new HashSet<string>(uiDoc.GetOpenUIViews().Select(v => IdString(v.ViewId)));
            var activeId = uiDoc.ActiveView?.Id;

            var views = new FilteredElementCollector(doc)
                .OfClass(typeof(View))
                .Cast<View>()
                .Where(v => v.ViewType != ViewType.Internal && v.ViewType != ViewType.ProjectBrowser
                            && v.ViewType != ViewType.SystemBrowser && v.ViewType != ViewType.Undefined)
                .Where(v => includeTemplates || !v.IsTemplate)
                .Where(v => string.IsNullOrEmpty(nameContains) || v.Name.IndexOf(nameContains, StringComparison.OrdinalIgnoreCase) >= 0)
                .Where(v => string.IsNullOrEmpty(viewType) || string.Equals(v.ViewType.ToString(), viewType, StringComparison.OrdinalIgnoreCase))
                .OrderBy(v => v.ViewType.ToString()).ThenBy(v => v.Name)
                .ToList();

            var list = views.Take(limit).Select(v =>
            {
                var item = new Dictionary<string, object?>
                {
                    ["id"] = IdValue(v.Id),
                    ["name"] = v.Name,
                    ["viewType"] = v.ViewType.ToString(),
                    ["isTemplate"] = v.IsTemplate,
                    ["isOpen"] = openIds.Contains(IdString(v.Id)),
                    ["isActive"] = activeId != null && v.Id == activeId,
                    ["canCapture"] = !v.IsTemplate && v.CanBePrinted,
                };
                if (v is View3D v3) item["isPerspective"] = v3.IsPerspective;
                return item;
            }).ToList();

            return new Dictionary<string, object>
            {
                ["document"] = doc.Title,
                ["activeViewId"] = activeId != null ? IdValue(activeId) : (object)"",
                ["activeViewName"] = uiDoc.ActiveView?.Name ?? "",
                ["total"] = views.Count,
                ["returned"] = list.Count,
                ["views"] = list,
                ["message"] = views.Count > limit ? $"{views.Count} views match; showing {limit}. Use nameContains/viewType/limit to narrow." : ""
            };
        }

        private static Dictionary<string, object> ViewInfo(UIDocument uiDoc, View view, double units)
        {
            var doc = uiDoc.Document;
            var info = new Dictionary<string, object>
            {
                ["id"] = IdValue(view.Id),
                ["name"] = view.Name,
                ["viewType"] = view.ViewType.ToString(),
                ["isTemplate"] = view.IsTemplate,
                ["isActive"] = uiDoc.ActiveView != null && uiDoc.ActiveView.Id == view.Id,
                ["canCapture"] = !view.IsTemplate && view.CanBePrinted,
                ["units"] = UnitName(units),
            };

            TryAdd(info, "scale", () => view.Scale);
            TryAdd(info, "detailLevel", () => view.DetailLevel.ToString());
            TryAdd(info, "displayStyle", () => view.DisplayStyle.ToString());
            TryAdd(info, "discipline", () => view.Discipline.ToString());
            TryAdd(info, "cropBoxActive", () => view.CropBoxActive);
            TryAdd(info, "cropBoxVisible", () => view.CropBoxVisible);
            TryAdd(info, "viewTemplateId", () => IdValue(view.ViewTemplateId));
            TryAdd(info, "viewTemplateName", () => view.ViewTemplateId == ElementId.InvalidElementId ? "" : doc.GetElement(view.ViewTemplateId)?.Name ?? "");

            if (view is View3D v3)
            {
                info["isPerspective"] = v3.IsPerspective;
                info["isLocked"] = v3.IsLocked;
                info["isSectionBoxActive"] = v3.IsSectionBoxActive;
                if (v3.IsSectionBoxActive)
                {
                    var box = v3.GetSectionBox();
                    info["sectionBox"] = new Dictionary<string, object>
                    {
                        ["min"] = Pt(box.Transform.OfPoint(box.Min), units),
                        ["max"] = Pt(box.Transform.OfPoint(box.Max), units),
                    };
                }
                var o = v3.GetOrientation();
                info["camera"] = new Dictionary<string, object>
                {
                    ["eye"] = Pt(o.EyePosition, units),
                    ["forward"] = Vec(o.ForwardDirection),
                    ["up"] = Vec(o.UpDirection),
                };
            }

            // Editable view parameters (instance parameters of the view element)
            var parameters = new Dictionary<string, object>();
            foreach (Parameter prm in view.Parameters)
            {
                try
                {
                    if (prm.Definition == null || parameters.ContainsKey(prm.Definition.Name)) continue;
                    string value = prm.StorageType switch
                    {
                        StorageType.String => prm.AsString() ?? "",
                        StorageType.ElementId => prm.AsValueString() ?? IdString(prm.AsElementId()),
                        _ => prm.AsValueString() ?? ""
                    };
                    parameters[prm.Definition.Name] = prm.IsReadOnly ? value + " (read-only)" : value;
                }
                catch { }
            }
            info["parameters"] = parameters;
            return info;
        }

        // ------------------------------------------------------------------ activate

        private static Dictionary<string, object> ActivateView(UIDocument uiDoc, JObject p)
        {
            var view = ResolveView(uiDoc, p, false);
            Activate(uiDoc, view);
            if (p.Value<bool?>("zoomToFit") ?? false)
                ZoomToFit(uiDoc, view);

            var data = ViewInfo(uiDoc, view, Units(p));
            data["message"] = $"Activated view '{view.Name}'.";
            return data;
        }

        private static void Activate(UIDocument uiDoc, View view)
        {
            if (view.IsTemplate)
                throw new CommandException($"'{view.Name}' is a view template and cannot be opened.");
            if (uiDoc.ActiveView != null && uiDoc.ActiveView.Id == view.Id) return;
            try
            {
                uiDoc.ActiveView = view;
            }
            catch (Exception ex)
            {
                throw new CommandException($"Could not activate view '{view.Name}': {ex.Message}");
            }
        }

        private static void ZoomToFit(UIDocument uiDoc, View view)
        {
            var uiView = uiDoc.GetOpenUIViews().FirstOrDefault(v => v.ViewId == view.Id);
            uiView?.ZoomToFit();
        }

        // ------------------------------------------------------------------ properties

        private static Dictionary<string, object> SetViewProperties(UIDocument uiDoc, JObject p)
        {
            var doc = uiDoc.Document;
            var view = ResolveView(uiDoc, p, true);
            double units = Units(p);
            var changed = new List<string>();

            using (var t = new Transaction(doc, "AI: Set view properties"))
            {
                t.Start();

                if (p["viewTemplate"] is JToken tpl && tpl.Type != JTokenType.Null)
                {
                    string s = tpl.ToString();
                    if (s.Length == 0 || s.Equals("none", StringComparison.OrdinalIgnoreCase))
                        view.ViewTemplateId = ElementId.InvalidElementId;
                    else
                    {
                        var template = FindView(doc, s, templatesOnly: true)
                            ?? throw new CommandException($"View template '{s}' not found.");
                        view.ViewTemplateId = template.Id;
                    }
                    changed.Add("viewTemplate");
                }

                if (p.Value<string>("detailLevel") is string dl)
                {
                    view.DetailLevel = ParseEnum<ViewDetailLevel>(dl, "detailLevel");
                    changed.Add("detailLevel");
                }
                if (p.Value<string>("displayStyle") is string ds)
                {
                    view.DisplayStyle = ParseEnum<DisplayStyle>(ds, "displayStyle");
                    changed.Add("displayStyle");
                }
                if (p.Value<string>("discipline") is string disc)
                {
                    view.Discipline = ParseEnum<ViewDiscipline>(disc, "discipline");
                    changed.Add("discipline");
                }
                if (p.Value<int?>("scale") is int scale)
                {
                    view.Scale = scale;
                    changed.Add("scale");
                }
                if (p.Value<bool?>("cropBoxActive") is bool ca)
                {
                    view.CropBoxActive = ca;
                    changed.Add("cropBoxActive");
                }
                if (p.Value<bool?>("cropBoxVisible") is bool cv)
                {
                    view.CropBoxVisible = cv;
                    changed.Add("cropBoxVisible");
                }
                if (p.Value<string>("name") is string newName && newName.Length > 0)
                {
                    view.Name = newName;
                    changed.Add("name");
                }

                // Section box (3D views only)
                bool hasSectionBoxChange = p["sectionBoxActive"] != null || p["sectionBox"] != null || p["sectionBoxElementIds"] != null;
                if (hasSectionBoxChange)
                {
                    if (!(view is View3D v3))
                        throw new CommandException("Section box settings apply only to 3D views.");

                    if (p["sectionBox"] is JObject sb)
                    {
                        var min = ReadPoint(sb["min"], units, "sectionBox.min");
                        var max = ReadPoint(sb["max"], units, "sectionBox.max");
                        v3.SetSectionBox(new BoundingBoxXYZ { Min = Min(min, max), Max = Max(min, max) });
                        changed.Add("sectionBox");
                    }
                    else if (p["sectionBoxElementIds"] is JArray ids)
                    {
                        double pad = (p.Value<double?>("sectionBoxPadding") ?? 0) / units;
                        var box = ElementsBox(doc, ids.Select(i => ToId(i.Value<long>())))
                            ?? throw new CommandException("None of sectionBoxElementIds has a bounding box.");
                        v3.SetSectionBox(new BoundingBoxXYZ
                        {
                            Min = box.Min - new XYZ(pad, pad, pad),
                            Max = box.Max + new XYZ(pad, pad, pad)
                        });
                        changed.Add("sectionBox");
                    }
                    if (p.Value<bool?>("sectionBoxActive") is bool sba)
                    {
                        v3.IsSectionBoxActive = sba;
                        changed.Add("sectionBoxActive");
                    }
                }

                // Any other view parameter by name
                if (p["parameters"] is JObject prms)
                {
                    foreach (var kv in prms)
                    {
                        SetParameter(view, kv.Key, kv.Value);
                        changed.Add(kv.Key);
                    }
                }

                if (changed.Count == 0)
                    t.RollBack();
                else
                    t.Commit();
            }

            var data = ViewInfo(uiDoc, view, units);
            data["changed"] = changed;
            data["message"] = changed.Count == 0
                ? "Nothing to change; returned the current view properties."
                : $"Updated {string.Join(", ", changed)} on '{view.Name}'.";
            return data;
        }

        private static void SetParameter(Element element, string name, JToken? value)
        {
            var prm = element.LookupParameter(name)
                ?? throw new CommandException($"View has no parameter named '{name}'. Call get_view_info to see its parameters.");
            if (prm.IsReadOnly)
                throw new CommandException($"Parameter '{name}' is read-only.");
            if (value == null || value.Type == JTokenType.Null)
                throw new CommandException($"No value given for parameter '{name}'.");

            bool ok;
            switch (prm.StorageType)
            {
                case StorageType.String:
                    ok = prm.Set(value.ToString());
                    break;
                case StorageType.Integer:
                    ok = value.Type == JTokenType.Boolean ? prm.Set(value.Value<bool>() ? 1 : 0)
                        : value.Type == JTokenType.Integer ? prm.Set(value.Value<int>())
                        : prm.SetValueString(value.ToString());
                    break;
                case StorageType.Double:
                    // Strings use the project's display units (e.g. "1200 mm"); numbers are Revit internal units
                    ok = value.Type == JTokenType.String ? prm.SetValueString(value.ToString()) : prm.Set(value.Value<double>());
                    break;
                case StorageType.ElementId:
                    ok = prm.Set(ToId(value.Value<long>()));
                    break;
                default:
                    ok = false;
                    break;
            }
            if (!ok)
                throw new CommandException($"Revit did not accept value '{value}' for parameter '{name}'.");
        }

        // ------------------------------------------------------------------ camera

        private static Dictionary<string, object> SetViewCamera(UIDocument uiDoc, JObject p)
        {
            var doc = uiDoc.Document;
            var view = ResolveView(uiDoc, p, true);
            double units = Units(p);
            if (!(view is View3D v3))
                throw new CommandException($"'{view.Name}' is a {view.ViewType} view; the camera can only be set on 3D views. Use create_3d_view first.");

            var current = v3.GetOrientation();
            XYZ eye = current.EyePosition, forward = current.ForwardDirection, up = current.UpDirection;
            var actions = new List<string>();

            // Pivot / target point used for presets and orbiting
            XYZ? target = p["target"] != null ? ReadPoint(p["target"], units, "target") : null;
            BoundingBoxXYZ? extents = null;
            XYZ Pivot()
            {
                if (target != null) return target;
                extents ??= ViewExtents(doc, v3, wholeModel: v3.IsPerspective);
                return extents != null ? (extents.Min + extents.Max) / 2 : eye + forward * 50;
            }
            double FitDistance()
            {
                extents ??= ViewExtents(doc, v3, wholeModel: v3.IsPerspective);
                if (extents == null) return eye.DistanceTo(Pivot());
                double diag = extents.Min.DistanceTo(extents.Max);
                double factor = p.Value<double?>("distanceFactor") ?? 1.2;
                return Math.Max(diag * factor, 1);
            }

            if (p.Value<string>("preset") is string preset)
            {
                var (dir, presetUp) = PresetDirection(preset);
                var pivot = Pivot();
                forward = -dir;
                up = presetUp;
                eye = pivot + dir * FitDistance();
                actions.Add($"preset {preset}");
            }

            if (p["eye"] != null)
            {
                eye = ReadPoint(p["eye"], units, "eye");
                actions.Add("eye");
            }
            if (p["forward"] != null)
            {
                forward = ReadVector(p["forward"], "forward");
                actions.Add("forward");
            }
            else if (target != null && p["preset"] == null)
            {
                if (eye.IsAlmostEqualTo(target))
                    throw new CommandException("eye and target are the same point.");
                forward = (target - eye).Normalize();
                actions.Add("look at target");
            }
            if (p["up"] != null)
            {
                up = ReadVector(p["up"], "up");
                actions.Add("up");
            }

            // Orbit around the pivot: yaw about world Z, pitch about the camera's right axis (degrees)
            double yaw = p.Value<double?>("orbitYaw") ?? 0, pitch = p.Value<double?>("orbitPitch") ?? 0;
            if (Math.Abs(yaw) > 1e-9 || Math.Abs(pitch) > 1e-9)
            {
                var pivot = Pivot();
                var offset = eye - pivot;
                if (Math.Abs(yaw) > 1e-9)
                {
                    var rz = Transform.CreateRotationAtPoint(XYZ.BasisZ, yaw * Math.PI / 180, XYZ.Zero);
                    offset = rz.OfVector(offset); forward = rz.OfVector(forward); up = rz.OfVector(up);
                }
                if (Math.Abs(pitch) > 1e-9)
                {
                    var right = forward.CrossProduct(up).Normalize();
                    var rx = Transform.CreateRotationAtPoint(right, pitch * Math.PI / 180, XYZ.Zero);
                    offset = rx.OfVector(offset); forward = rx.OfVector(forward); up = rx.OfVector(up);
                }
                eye = pivot + offset;
                actions.Add($"orbit yaw {yaw}° pitch {pitch}°");
            }

            // Move the eye towards (positive) or away from (negative) what it looks at
            if (p.Value<double?>("dolly") is double dolly && Math.Abs(dolly) > 1e-12)
            {
                eye = eye + forward.Normalize() * (dolly / units);
                actions.Add($"dolly {dolly}");
            }

            // Make up perpendicular to forward
            forward = forward.Normalize();
            var r = forward.CrossProduct(up);
            if (r.GetLength() < 1e-6)
                r = forward.CrossProduct(Math.Abs(forward.Z) > 0.99 ? XYZ.BasisY : XYZ.BasisZ);
            up = r.Normalize().CrossProduct(forward).Normalize();

            bool changedOrientation = actions.Count > 0;
            if (changedOrientation)
            {
                using (var t = new Transaction(doc, "AI: Set camera"))
                {
                    t.Start();
                    if (v3.IsLocked)
                    {
                        if (p.Value<bool?>("unlock") ?? false) v3.Unlock();
                        else throw new CommandException($"View '{view.Name}' is locked. Pass unlock: true to unlock it.");
                    }
                    v3.SetOrientation(new ViewOrientation3D(eye, up, forward));
                    EnsureFarClip(doc, v3);
                    t.Commit();
                }
            }

            bool activate = p.Value<bool?>("activate") ?? false;
            if (activate) Activate(uiDoc, view);
            if (p.Value<bool?>("zoomToFit") ?? (p["preset"] != null && !v3.IsPerspective))
            {
                ZoomToFit(uiDoc, view);
                actions.Add("zoom to fit");
            }
            if (p["zoomToElementIds"] is JArray zoomIds)
            {
                Activate(uiDoc, view);
                uiDoc.ShowElements(zoomIds.Select(i => ToId(i.Value<long>())).ToList());
                actions.Add("zoom to elements");
            }

            var data = ViewInfo(uiDoc, view, units);
            data["message"] = actions.Count == 0
                ? "No camera change requested; returned the current camera."
                : $"Camera on '{view.Name}': {string.Join(", ", actions)}." +
                  (uiDoc.GetOpenUIViews().Any(v => v.ViewId == view.Id) ? "" : " (View is not open, so zoom options were skipped; pass activate: true.)");
            return data;
        }

        private static (XYZ dirToEye, XYZ up) PresetDirection(string preset)
        {
            var k = preset.Trim().ToLowerInvariant().Replace("_", "-").Replace(" ", "-");
            switch (k)
            {
                case "iso-ne": case "ne": return (new XYZ(1, 1, 1).Normalize(), XYZ.BasisZ);
                case "iso-nw": case "nw": return (new XYZ(-1, 1, 1).Normalize(), XYZ.BasisZ);
                case "iso-se": case "se": return (new XYZ(1, -1, 1).Normalize(), XYZ.BasisZ);
                case "iso-sw": case "sw": return (new XYZ(-1, -1, 1).Normalize(), XYZ.BasisZ);
                case "top": return (XYZ.BasisZ, XYZ.BasisY);
                case "bottom": return (-XYZ.BasisZ, XYZ.BasisY);
                case "front": case "south": return (-XYZ.BasisY, XYZ.BasisZ);
                case "back": case "north": return (XYZ.BasisY, XYZ.BasisZ);
                case "left": case "west": return (-XYZ.BasisX, XYZ.BasisZ);
                case "right": case "east": return (XYZ.BasisX, XYZ.BasisZ);
                default:
                    throw new CommandException($"Unknown preset '{preset}'. Use iso-ne, iso-nw, iso-se, iso-sw, top, bottom, front, back, left, right.");
            }
        }

        // ------------------------------------------------------------------ create 3D view

        private static Dictionary<string, object> Create3DView(UIDocument uiDoc, JObject p)
        {
            var doc = uiDoc.Document;
            double units = Units(p);
            bool perspective = p.Value<bool?>("perspective") ?? false;
            string? name = p.Value<string>("name");

            View3D? source = null;
            if (p["copyCameraFrom"] is JToken src && src.Type != JTokenType.Null)
            {
                source = FindView(doc, src.ToString(), templatesOnly: false) as View3D
                    ?? throw new CommandException($"3D view '{src}' not found for copyCameraFrom.");
            }
            else if (uiDoc.ActiveView is View3D active)
            {
                source = active;
            }

            var vft = new FilteredElementCollector(doc)
                .OfClass(typeof(ViewFamilyType))
                .Cast<ViewFamilyType>()
                .FirstOrDefault(t => t.ViewFamily == ViewFamily.ThreeDimensional)
                ?? throw new CommandException("This document has no 3D view type.");

            View3D view;
            using (var t = new Transaction(doc, "AI: Create 3D view"))
            {
                t.Start();
                view = perspective ? View3D.CreatePerspective(doc, vft.Id) : View3D.CreateIsometric(doc, vft.Id);
                if (!string.IsNullOrWhiteSpace(name))
                    view.Name = UniqueViewName(doc, name!);

                if (source != null)
                {
                    var o = source.GetOrientation();
                    XYZ eye = o.EyePosition;
                    // Isometric cameras have no meaningful eye distance; pull back so a perspective sees the model
                    if (perspective && !source.IsPerspective)
                    {
                        var ext = ViewExtents(doc, source);
                        if (ext != null)
                        {
                            var c = (ext.Min + ext.Max) / 2;
                            eye = c - o.ForwardDirection * ext.Min.DistanceTo(ext.Max) * 1.2;
                        }
                    }
                    view.SetOrientation(new ViewOrientation3D(eye, o.UpDirection, o.ForwardDirection));
                    if (source.IsSectionBoxActive)
                    {
                        view.SetSectionBox(source.GetSectionBox());
                        view.IsSectionBoxActive = true;
                    }
                    try { view.DisplayStyle = source.DisplayStyle; view.DetailLevel = source.DetailLevel; } catch { }
                }
                EnsureFarClip(doc, view);
                t.Commit();
            }

            if (p.Value<bool?>("activate") ?? true)
            {
                Activate(uiDoc, view);
                if (!perspective) ZoomToFit(uiDoc, view);
            }

            var data = ViewInfo(uiDoc, view, units);
            data["message"] = $"Created {(perspective ? "perspective" : "isometric")} 3D view '{view.Name}'" +
                              (source != null ? $" with the camera of '{source.Name}'." : ".");
            return data;
        }

        private static string UniqueViewName(Document doc, string name)
        {
            var names = new HashSet<string>(new FilteredElementCollector(doc).OfClass(typeof(View)).Cast<View>().Select(v => v.Name),
                StringComparer.OrdinalIgnoreCase);
            if (!names.Contains(name)) return name;
            for (int i = 2; ; i++)
                if (!names.Contains($"{name} ({i})")) return $"{name} ({i})";
        }

        // ------------------------------------------------------------------ capture

        private static Dictionary<string, object> CaptureView(UIDocument uiDoc, JObject p, RevitCommandRunnerConfig config, string requestId)
        {
            var doc = uiDoc.Document;
            var view = ResolveView(uiDoc, p, true);
            if (view.IsTemplate || !view.CanBePrinted)
                throw new CommandException($"View '{view.Name}' ({view.ViewType}) cannot be exported as an image.");

            int width = Math.Max(64, Math.Min(p.Value<int?>("width") ?? 1600, 8000));
            string format = (p.Value<string>("format") ?? "png").ToLowerInvariant();
            var fileType = format switch
            {
                "png" => ImageFileType.PNG,
                "jpg" or "jpeg" => ImageFileType.JPEGMedium,
                _ => throw new CommandException("format must be png or jpg.")
            };

            string baseDir = Path.GetDirectoryName(config.ResultsDirectory.TrimEnd('\\', '/')) ?? config.ResultsDirectory;
            string outDir = p.Value<string>("outputDirectory") is string od && od.Length > 0
                ? od
                : Path.Combine(baseDir, "captures", SafeFileName(requestId));
            Directory.CreateDirectory(outDir);
            string stem = SafeFileName(p.Value<string>("fileName") ?? $"capture-{DateTime.Now:yyyyMMdd-HHmmss}");
            var before = new HashSet<string>(Directory.GetFiles(outDir), StringComparer.OrdinalIgnoreCase);

            var options = new ImageExportOptions
            {
                ZoomType = ZoomFitType.FitToPage,
                PixelSize = width,
                FitDirection = FitDirectionType.Horizontal,
                ImageResolution = ImageResolution.DPI_150,
                HLRandWFViewsFileType = fileType,
                ShadowViewsFileType = fileType,
                ExportRange = ExportRange.SetOfViews,
                FilePath = Path.Combine(outDir, stem),
            };
            options.SetViewsAndSheets(new List<ElementId> { view.Id });

            doc.ExportImage(options);

            // Revit appends the view type/name to the file name; pick up what it wrote
            var written = Directory.GetFiles(outDir)
                .Where(f => !before.Contains(f))
                .Where(f => f.EndsWith(".png", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".jpg", StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(File.GetLastWriteTimeUtc)
                .FirstOrDefault()
                ?? throw new CommandException($"Revit reported no error but wrote no image to {outDir}.");

            string final = Path.Combine(outDir, stem + Path.GetExtension(written).ToLowerInvariant());
            if (!string.Equals(written, final, StringComparison.OrdinalIgnoreCase))
            {
                if (File.Exists(final)) File.Delete(final);
                File.Move(written, final);
            }

            return new Dictionary<string, object>
            {
                ["imagePath"] = final,
                ["mimeType"] = fileType == ImageFileType.PNG ? "image/png" : "image/jpeg",
                ["width"] = width,
                ["viewId"] = IdValue(view.Id),
                ["viewName"] = view.Name,
                ["viewType"] = view.ViewType.ToString(),
                ["message"] = $"Captured '{view.Name}' to {final}."
            };
        }

        private static string SafeFileName(string s)
        {
            foreach (var c in Path.GetInvalidFileNameChars()) s = s.Replace(c, '_');
            return s;
        }

        // ------------------------------------------------------------------ helpers

        private static View ResolveView(UIDocument uiDoc, JObject p, bool defaultToActive)
        {
            var doc = uiDoc.Document;
            var token = p["viewId"] ?? p["view"] ?? p["viewName"];
            if (token == null || token.Type == JTokenType.Null || token.ToString().Length == 0)
            {
                if (defaultToActive && uiDoc.ActiveView != null) return uiDoc.ActiveView;
                throw new CommandException("Pass viewId or viewName (see list_views).");
            }
            return FindView(doc, token.ToString(), templatesOnly: false)
                ?? throw new CommandException($"View '{token}' not found in '{doc.Title}'. Use list_views to see view ids and names.");
        }

        private static View? FindView(Document doc, string idOrName, bool templatesOnly)
        {
            if (long.TryParse(idOrName, out var idNum))
            {
                if (doc.GetElement(ToId(idNum)) is View byId && (!templatesOnly || byId.IsTemplate)) return byId;
            }
            var views = new FilteredElementCollector(doc).OfClass(typeof(View)).Cast<View>()
                .Where(v => !templatesOnly || v.IsTemplate).ToList();
            return views.FirstOrDefault(v => v.Name == idOrName && !v.IsTemplate)
                   ?? views.FirstOrDefault(v => v.Name == idOrName)
                   ?? views.FirstOrDefault(v => string.Equals(v.Name, idOrName, StringComparison.OrdinalIgnoreCase));
        }

        /// <summary>
        /// Bounding box of what the 3D view shows: its section box, else model elements visible in it.
        /// With wholeModel, every model element in the document (still limited by an active section box).
        /// Cameras and the origin/base/survey points are left out: they sit outside the building and skew framing.
        /// </summary>
        private static BoundingBoxXYZ? ViewExtents(Document doc, View3D view, bool wholeModel = false)
        {
            if (view.IsSectionBoxActive)
            {
                var sb = view.GetSectionBox();
                return new BoundingBoxXYZ { Min = sb.Transform.OfPoint(sb.Min), Max = sb.Transform.OfPoint(sb.Max) };
            }
            var skip = new HashSet<string>();
            foreach (var name in new[] { "OST_Cameras", "OST_SharedBasePoint", "OST_ProjectBasePoint", "OST_IOS_GeoSite", "OST_InternalOrigin", "OST_IOSModelOrigin" })
                if (Enum.TryParse<BuiltInCategory>(name, out var bic))
                    skip.Add(IdString(new ElementId(bic)));

            var collector = wholeModel ? new FilteredElementCollector(doc) : new FilteredElementCollector(doc, view.Id);
            var ids = collector
                .WhereElementIsNotElementType()
                .Where(e => e.Category != null && e.Category.CategoryType == CategoryType.Model && !skip.Contains(IdString(e.Category.Id)))
                .Select(e => e.Id);
            return ElementsBox(doc, ids, wholeModel ? null : view);
        }

        /// <summary>
        /// A perspective view only draws up to its far clip plane. Revit gives new perspectives a fixed far clip
        /// (749 ft), so a camera placed further away shows nothing: push the far clip past the whole model.
        /// Must run inside a transaction.
        /// </summary>
        private static void EnsureFarClip(Document doc, View3D view)
        {
            if (!view.IsPerspective) return;
            var active = view.get_Parameter(BuiltInParameter.VIEWER_BOUND_ACTIVE_FAR);
            if (active != null && active.StorageType == StorageType.Integer && active.AsInteger() == 0) return;
            var offset = view.get_Parameter(BuiltInParameter.VIEWER_BOUND_OFFSET_FAR);
            if (offset == null || offset.IsReadOnly) return;

            var ext = ViewExtents(doc, view, wholeModel: true);
            if (ext == null) return;
            var o = view.GetOrientation();
            double far = 0;
            foreach (var x in new[] { ext.Min.X, ext.Max.X })
                foreach (var y in new[] { ext.Min.Y, ext.Max.Y })
                    foreach (var z in new[] { ext.Min.Z, ext.Max.Z })
                        far = Math.Max(far, (new XYZ(x, y, z) - o.EyePosition).DotProduct(o.ForwardDirection));
            far *= 1.1;
            if (far > offset.AsDouble())
                offset.Set(far);
        }

        private static BoundingBoxXYZ? ElementsBox(Document doc, IEnumerable<ElementId> ids, View? view = null)
        {
            XYZ? min = null, max = null;
            foreach (var id in ids)
            {
                var bb = doc.GetElement(id)?.get_BoundingBox(view);
                if (bb == null) continue;
                var a = bb.Transform.OfPoint(bb.Min);
                var b = bb.Transform.OfPoint(bb.Max);
                var lo = Min(a, b); var hi = Max(a, b);
                min = min == null ? lo : Min(min, lo);
                max = max == null ? hi : Max(max, hi);
            }
            return min == null || max == null ? null : new BoundingBoxXYZ { Min = min, Max = max };
        }

        private static XYZ Min(XYZ a, XYZ b) => new XYZ(Math.Min(a.X, b.X), Math.Min(a.Y, b.Y), Math.Min(a.Z, b.Z));
        private static XYZ Max(XYZ a, XYZ b) => new XYZ(Math.Max(a.X, b.X), Math.Max(a.Y, b.Y), Math.Max(a.Z, b.Z));

        /// <summary>User units per foot for the "units" parameter.</summary>
        private static double Units(JObject p)
        {
            var u = (p.Value<string>("units") ?? "ft").Trim().ToLowerInvariant();
            return u switch
            {
                "ft" or "feet" or "foot" => 1.0,
                "in" or "inch" or "inches" => 12.0,
                "mm" or "millimeter" or "millimeters" => 304.8,
                "cm" or "centimeter" or "centimeters" => 30.48,
                "m" or "meter" or "meters" => 0.3048,
                _ => throw new CommandException($"Unknown units '{u}'. Use ft, in, mm, cm or m.")
            };
        }

        private static string UnitName(double perFoot) => perFoot switch
        {
            1.0 => "ft", 12.0 => "in", 304.8 => "mm", 30.48 => "cm", _ => "m"
        };

        private static XYZ ReadPoint(JToken? t, double units, string name)
        {
            var v = ReadXYZ(t, name);
            return new XYZ(v.X / units, v.Y / units, v.Z / units);
        }

        private static XYZ ReadVector(JToken? t, string name)
        {
            var v = ReadXYZ(t, name);
            if (v.GetLength() < 1e-9) throw new CommandException($"{name} must not be a zero vector.");
            return v.Normalize();
        }

        private static XYZ ReadXYZ(JToken? t, string name)
        {
            try
            {
                if (t is JArray a && a.Count == 3)
                    return new XYZ(a[0].Value<double>(), a[1].Value<double>(), a[2].Value<double>());
                if (t is JObject o)
                    return new XYZ(o.Value<double>("x"), o.Value<double>("y"), o.Value<double>("z"));
            }
            catch { }
            throw new CommandException($"{name} must be [x, y, z] or {{\"x\":..,\"y\":..,\"z\":..}}.");
        }

        private static double[] Pt(XYZ p, double units) =>
            new[] { Math.Round(p.X * units, 4), Math.Round(p.Y * units, 4), Math.Round(p.Z * units, 4) };

        private static double[] Vec(XYZ v) =>
            new[] { Math.Round(v.X, 6), Math.Round(v.Y, 6), Math.Round(v.Z, 6) };

        private static T ParseEnum<T>(string value, string name) where T : struct
        {
            var key = value.Replace(" ", "").Replace("-", "").Replace("_", "");
            if (Enum.TryParse<T>(key, true, out var r) && Enum.IsDefined(typeof(T), r)) return r;
            throw new CommandException($"Invalid {name} '{value}'. Use one of: {string.Join(", ", Enum.GetNames(typeof(T)))}.");
        }

        private static void TryAdd(Dictionary<string, object> d, string key, Func<object> get)
        {
            try { d[key] = get(); } catch { }
        }

#if NETCOREAPP
        private static object IdValue(ElementId id) => id.Value;
        private static ElementId ToId(long v) => new ElementId(v);
#else
        private static object IdValue(ElementId id) => id.IntegerValue;
        private static ElementId ToId(long v) => new ElementId((int)v);
#endif
        private static string IdString(ElementId id) => IdValue(id).ToString() ?? "";
    }
}
