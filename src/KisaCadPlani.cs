using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Web.Script.Serialization;

namespace Pronom.Copilot.Odoo
{
    public static class KisaCadPlani
    {
        public const string PlateAction = "plate_four_corner_holes";
        // Shared by the prompt, response schema and decoder.
        public const string Arguments =
            "connect;new_part;new_assembly;create_box width_mm height_mm depth_mm;" +
            "create_cylinder diameter_mm height_mm;mate_coincident;mate_concentric;mate_distance distance_mm;" +
            "fillet radius_mm;chamfer distance_mm;set_dimension dimension_name value_mm;sketch_start plane;" +
            "sketch_line x1_mm y1_mm x2_mm y2_mm;sketch_arc cx_mm cy_mm x1_mm y1_mm x2_mm y2_mm direction;" +
            "sketch_circle x1_mm y1_mm radius_mm;sketch_rectangle x1_mm y1_mm x2_mm y2_mm;sketch_end;" +
            "extrude depth_mm;cut depth_mm;write_property property_name property_value;" +
            "create_drawing;create_smart_drawing;rebuild;zoom_to_fit;save_as file_path;" +
            PlateAction + " width_mm height_mm depth_mm diameter_mm inset_x_mm inset_y_mm";

        static readonly Dictionary<string, string[]> Fields = Arguments.Split(';')
            .Select(row => row.Split(' ')).ToDictionary(row => row[0], row => row.Skip(1).ToArray(), StringComparer.Ordinal);
        [ThreadStatic] internal static KalinlikTaslagi LatestDraft;

        public static string Expand(string response)
        {
            try {
                var json = new JavaScriptSerializer();
                var plan = (Dictionary<string, object>)json.DeserializeObject(response);
                var steps = (object[])plan["steps"];
                if (!(plan["summary"] is string) || steps.Length > 20)
                    throw new FormatException();
                foreach (var value in steps) {
                    var step = (Dictionary<string, object>)value;
                    var action = (string)step["action"];
                    var values = (object[])step["args"];
                    if (!Fields.TryGetValue(action, out var names) || names.Length != values.Length ||
                        !(step["summary"] is string) || step.Count != 3)
                        throw new FormatException();
                    step.Remove("args");
                    for (int i = 0; i < names.Length; i++) {
                        bool numeric = names[i].EndsWith("_mm", StringComparison.Ordinal) || names[i] == "direction";
                        object argument = values[i];
                        if (numeric ? !(argument is int || argument is long || argument is decimal ||
                                        argument is double d && !double.IsNaN(d) && !double.IsInfinity(d))
                                    : !(argument is string))
                            throw new FormatException();
                        step[names[i]] = argument;
                    }
                }
                bool pending = plan.TryGetValue("needs_thickness", out var flag) && flag is bool requested && requested;
                plan.Remove("needs_thickness");
                var shortcut = steps.Cast<Dictionary<string, object>>().Where(step => (string)step["action"] == PlateAction).ToArray();
                if (shortcut.Length != 0) {
                    bool newPart = steps.Length == 2 && (string)((Dictionary<string, object>)steps[0])["action"] == "new_part";
                    if (shortcut.Length != 1 || (steps.Length != 1 && !newPart))
                        throw new FormatException("Kısa plaka profili başka çizim adımlarıyla birleştirilemez.");
                    plan["steps"] = ExpandPlate(shortcut[0], pending, newPart);
                }
                var draft = KalinlikTaslagi.Create(plan, pending);
                if (pending) {
                    if (draft == null)
                        throw new FormatException();
                    throw new KalinlikSorusu(draft);
                }
                LatestDraft = draft;
                return json.Serialize(plan);
            }
            catch (Exception error) when (error is ArgumentException || error is InvalidCastException ||
                error is KeyNotFoundException || error is FormatException || error is NullReferenceException) {
                throw new InvalidOperationException("Planın kısa CAD yanıtı doğrulanamadı. args listesini ve geometrinin geçerliliğini kontrol et." +
                    (error is FormatException ? " " + error.Message : ""), error);
            }
        }

        static object[] ExpandPlate(Dictionary<string, object> profile, bool pending, bool newPart)
        {
            double Number(string name) => Convert.ToDouble(profile[name], CultureInfo.InvariantCulture);
            double width = Number("width_mm"), height = Number("height_mm"), depth = Number("depth_mm");
            double diameter = Number("diameter_mm"), insetX = Number("inset_x_mm"), insetY = Number("inset_y_mm");
            if (new[] { width, height, diameter, insetX, insetY }.Any(value => value < .1 || value > 20000) ||
                (pending ? depth != 0 : depth < .1 || depth > 20000))
                throw new FormatException("Plaka ölçüleri geçersiz.");
            double radius = diameter / 2, x = width / 2 - insetX, y = height / 2 - insetY;
            if (Math.Min(insetX, insetY) <= radius + .01 || Math.Min(x, y) <= radius + .01)
                throw new FormatException("Delikler plaka kenarlarına ya da birbirine değiyor.");
            var steps = new List<object>();
            void Add(string action, string summary, params (string Field, object Value)[] fields)
            {
                var step = fields.ToDictionary(field => field.Field, field => field.Value);
                step["action"] = action;
                step["summary"] = summary;
                steps.Add(step);
            }
            if (newPart)
                Add("new_part", "Yeni parça");
            Add("sketch_start", "Ön düzlemde eskizi aç", ("plane", "front"));
            Add("sketch_rectangle", $"Dış profil {width} × {height} mm",
                ("x1_mm", -width / 2), ("y1_mm", -height / 2), ("x2_mm", width / 2), ("y2_mm", height / 2));
            foreach (var center in new[] { (-x,-y), (x,-y), (x,y), (-x,y) }) {
                Add("sketch_circle", $"Ø{diameter} mm delik, merkez ({center.Item1}, {center.Item2})",
                    ("x1_mm", center.Item1), ("y1_mm", center.Item2), ("radius_mm", radius));
            }
            Add("sketch_end", "Eskizi kapat");
            Add("extrude", $"Kalınlık {depth} mm", ("depth_mm", depth));
            return steps.ToArray();
        }
    }
}
