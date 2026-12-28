using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;

namespace Pronom.Copilot.Odoo
{
    internal sealed class KalinlikTaslagi
    {
        static readonly CultureInfo Turkish = CultureInfo.GetCultureInfo("tr-TR");
        const string Measurement = @"(?<size>\d{1,7}(?:[.,]\d{1,6})?)\s*(?<unit>mm|milimetre|cm|santimetre)";
        const string Thickness = @"(?:plakanın )?kalın(?:lık|lığı|lığını)";
        const string Address = @"(?:paşam|abi(?:m)?|hocam|kardeş(?:im)?(?: benim)?|babuş|dostum|arkadaşım)";
        const string Courtesy = @"(?:lütfen|teşekkür(?:ler| ederim)|" + Address + ")";
        const string Change = @"(?:yap|olsun|olacak|ayarla|belirle|olarak ayarla)";
        const string Keep = @"(?:(?:diğer ölçüler|diğerleri|gerisi|kalanı) aynı kalsın|gerisini değiştirme|diğer ölçülere dokunma)";
        static readonly Regex ConversationPrefix = new Regex(@"\A(?:(?:vazgeçtim|fikrimi değiştirdim|tamam|peki)(?:\s+" +
            Address + @")?[,.!]\s*|" + Courtesy + @"\s*,?\s+)+", RegexOptions.CultureInvariant);
        static readonly Regex ConversationSuffix = new Regex(@"(?:\s*,)?\s+" + Courtesy + @"[.!]?\z", RegexOptions.CultureInvariant);
        static readonly Regex Reply = new Regex(@"\A(?:" + Thickness + @"(?:\s+da)?\s*[:=]?\s*)?"
            + Measurement + @"(?:\s+" + Change + @")?[.!]?\z", RegexOptions.CultureInvariant);
        static readonly Regex Revision = new Regex(@"\A" + Thickness + @"(?:\s+ise)?\s*[:=]?\s*" +
            Measurement + @"\s+" + Change + @"(?:[,.]?\s+" + Keep + @")?[.!]?\z",
            RegexOptions.CultureInvariant);

        readonly string plan;
        internal bool Pending { get; }
        internal string Context { get; set; }

        KalinlikTaslagi(string plan, bool pending)
        {
            this.plan = plan;
            Pending = pending;
        }

        internal static KalinlikTaslagi Create(Dictionary<string, object> data, bool pending)
        {
            var steps = ((object[])data["steps"]).Cast<Dictionary<string, object>>().ToArray();
            var kinds = steps.Select(step => (string)step["action"]).ToArray();
            int sketch = Array.IndexOf(kinds, "sketch_start");
            if (!(sketch == 0 || sketch == 1 && kinds[0] == "new_part"))
                return null;
            int extrusion = Array.IndexOf(kinds, "extrude");
            if (extrusion < sketch + 3 || kinds[extrusion - 1] != "sketch_end" ||
                kinds.Skip(sketch + 1).Take(extrusion - sketch - 2).Any(kind => kind != "sketch_rectangle" && kind != "sketch_circle") ||
                kinds.Skip(extrusion + 1).Any(kind => kind != "rebuild" && kind != "zoom_to_fit"))
                return null;
            var depth = Convert.ToDouble(steps[extrusion]["depth_mm"], CultureInfo.InvariantCulture);
            if (pending ? depth != 0 : depth < .1 || depth > 20000)
                return null;
            return new KalinlikTaslagi(new JavaScriptSerializer().Serialize(data), pending);
        }

        internal bool TryUpdate(object planner, string command, string context, out object result, out KalinlikTaslagi updated)
        {
            result = null;
            updated = null;
            if (Context != context || command.Length > 160)
                return false;
            string text = command.Trim();
            if (text.Length > 1 && ((text[0] == '“' && text[text.Length - 1] == '”') ||
                (text[0] == '"' && text[text.Length - 1] == '"')))
                text = text.Substring(1, text.Length - 2).Trim();
            text = Regex.Replace(text.ToLower(Turkish), @"\s+", " ");
            text = ConversationSuffix.Replace(ConversationPrefix.Replace(text, ""), "").Trim();
            var match = (Pending ? Reply : Revision).Match(text);
            if (!match.Success)
                return false;
            var size = double.Parse(match.Groups["size"].Value.Replace(',', '.'), CultureInfo.InvariantCulture);
            var unit = match.Groups["unit"].Value;
            if (unit == "cm" || unit == "santimetre")
                size *= 10;
            if (size < .1 || size > 20000) {
                result = "Kalınlık 0,1 ile 20.000 mm arasında olmalı. Kaç mm olsun?";
                updated = this;
                return true;
            }
            var validator = planner.GetType().GetMethod("PlanFromJson",
                BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
            if (validator == null)
                return false;
            var data = (Dictionary<string, object>)new JavaScriptSerializer().DeserializeObject(plan);
            var extrusion = ((object[])data["steps"]).Cast<Dictionary<string, object>>()
                .Single(step => (string)step["action"] == "extrude");
            var displaySize = size.ToString("0.######", Turkish);
            extrusion["depth_mm"] = size;
            extrusion["summary"] = displaySize + " mm kalınlıkta ekstrüzyon";
            data["summary"] = "Plaka kalınlığı " + displaySize + " mm. Diğer ölçüler önceki plandaki gibi.";
            try {
                result = validator.Invoke(null, new object[] { data });
            }
            catch (TargetInvocationException) {
                return false;
            }
            updated = Create(data, false);
            updated.Context = context;
            return true;
        }
    }

    internal sealed class KalinlikSorusu : InvalidOperationException
    {
        internal KalinlikTaslagi Draft { get; }
        internal KalinlikSorusu(KalinlikTaslagi draft)
            : base("İşlem uygulanmadı. Plakanın kalınlığı kaç mm olsun?") => Draft = draft;
    }
}
