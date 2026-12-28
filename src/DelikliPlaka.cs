using System;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using System.Windows.Forms;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;

namespace Pronom.Copilot.Odoo
{
    internal sealed class PlakaPlani
    {
        const string Number = @"[+-]?\d{1,7}(?:[.,]\d{1,6})?";
        const string Sizes = @"(?<w>" + Number + @")\s*[x×*]\s*(?<h>" + Number +
            @")\s*[x×*]\s*(?<t>" + Number + @")\s*mm";
        const string Diameter = @"(?:ø|⌀|çap\s*)\s*(?<d>" + Number + @")\s*mm";
        const string Offset = @"(?<o>" + Number + @")\s*mm";
        static readonly Regex FlangeRequest = new Regex(
            @"\Aflanş\s*:\s*dış çap\s*(?:ø|⌀)?\s*(?<outside>" + Number + @")\s*mm\s*,\s*" +
            @"kalınlık\s*(?<t>" + Number + @")\s*mm\s*,\s*merkez deliği\s*" + Diameter +
            @"\s*,\s*(?:4|dört)\s+(?:bağlantı\s+)?(?:deliği|delik)\s*(?:ø|⌀|çap\s*)\s*(?<bolt>" + Number +
            @")\s*mm\s*,\s*(?:cıvata dairesi|pcd)\s*(?:ø|⌀)?\s*(?<pitch>" + Number + @")\s*mm[.!]?\z",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        static readonly Regex[] Requests = {
            new Regex(@"\A" + Sizes + @"\s+plaka oluştur[.!;]?\s+(?:dört|4) köşeye,?\s+" +
                @"merkezleri iki kenardan da\s+" + Offset + @"\s+içeride olacak şekilde\s+" + Diameter + @"\s+delik aç[.!]?\z",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant),
            new Regex(@"\Adelikli plaka\s*:\s*" + Sizes + @"\s*,\s*(?:4|dört) delik\s*,\s*" +
                Diameter + @"\s*,\s*kenar payı\s+" + Offset + @"[.!]?\z",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant),
        };

        internal double Width, Height, Thickness, HoleDiameter, EdgeOffset;
        internal double OuterDiameter, BoreDiameter, PitchDiameter;
        internal bool IsFlange => OuterDiameter != 0;

        internal static PlakaPlani Parse(string request)
        {
            string text = request?.Trim() ?? "";
            if (text.Length > 512)
                return null;
            text = Regex.Replace(text, @"\s+", " ");
            var flange = FlangeRequest.Match(text);
            if (flange.Success)
            {
                var flangePlan = new PlakaPlani {
                    OuterDiameter = Read(flange, "outside"), Thickness = Read(flange, "t"),
                    BoreDiameter = Read(flange, "d"), HoleDiameter = Read(flange, "bolt"),
                    PitchDiameter = Read(flange, "pitch"),
                };
                flangePlan.ValidateFlange();
                return flangePlan;
            }
            var match = Requests.Select(pattern => pattern.Match(text)).FirstOrDefault(candidate => candidate.Success);
            if (match == null)
                return null;
            var plan = new PlakaPlani {
                Width = Read(match, "w"), Height = Read(match, "h"), Thickness = Read(match, "t"),
                HoleDiameter = Read(match, "d"), EdgeOffset = Read(match, "o"),
            };
            plan.Validate();
            return plan;
        }

        static double Read(Match match, string key) =>
            double.Parse(match.Groups[key].Value.Replace(',', '.'), CultureInfo.InvariantCulture);

        static void ValidateRange(params double[] values)
        {
            if (values.Any(value => value < .1 || value > 20000))
                throw new ArgumentException("Ölçüler 0,1 ile 20.000 mm arasında olmalıdır.");
        }

        void Validate()
        {
            ValidateRange(Width, Height, Thickness, HoleDiameter, EdgeOffset);
            if (EdgeOffset <= HoleDiameter / 2 + .01)
                throw new ArgumentException("Delik kenarı plaka dışına taşıyor veya kenara teğet. Kenar payını artırın.");
            if (Math.Min(Width, Height) - 2 * EdgeOffset <= HoleDiameter + .01)
                throw new ArgumentException("Delikler çakışıyor. Plaka ölçülerini, delik çapını veya kenar payını düzenleyin.");
        }

        void ValidateFlange()
        {
            ValidateRange(OuterDiameter, Thickness, BoreDiameter, HoleDiameter, PitchDiameter);
            if ((OuterDiameter - PitchDiameter - HoleDiameter) / 2 <= .01)
                throw new ArgumentException("Bağlantı delikleri flanşın dış kenarına değiyor veya dışına taşıyor.");
            if ((PitchDiameter - BoreDiameter - HoleDiameter) / 2 <= .01)
                throw new ArgumentException("Bağlantı delikleri merkez deliğine değiyor veya taşıyor.");
            if (PitchDiameter / Math.Sqrt(2) - HoleDiameter <= .01)
                throw new ArgumentException("Bağlantı delikleri birbirine değiyor veya çakışıyor.");
        }

        internal (double X, double Y)[] Centers => IsFlange ? new[] {
            (PitchDiameter / 2, 0d), (0d, PitchDiameter / 2),
            (-PitchDiameter / 2, 0d), (0d, -PitchDiameter / 2),
        } : new[] {
            (-Width / 2 + EdgeOffset, -Height / 2 + EdgeOffset),
            (Width / 2 - EdgeOffset, -Height / 2 + EdgeOffset),
            (Width / 2 - EdgeOffset, Height / 2 - EdgeOffset),
            (-Width / 2 + EdgeOffset, Height / 2 - EdgeOffset),
        };

        internal double VolumeM3 {
            get {
                var area = IsFlange
                    ? Math.PI / 4 * (OuterDiameter * OuterDiameter - BoreDiameter * BoreDiameter)
                    : Width * Height;
                return (area - Math.PI * HoleDiameter * HoleDiameter) * Thickness * 1e-9;
            }
        }
    }

    public static class DelikliPlaka
    {
        public static bool TryHandle(Form owner, TextBox input, bool askMode, BackgroundWorker planner)
        {
            if (askMode || planner.IsBusy)
                return false;
            PlakaPlani plan;
            try { plan = PlakaPlani.Parse(input.Text); }
            catch (ArgumentException error) {
                MessageBox.Show(owner, error.Message, "Parça ölçüleri", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return true;
            }
            if (plan == null)
                return false;
            var culture = CultureInfo.GetCultureInfo("tr-TR");
            string Number(double value) => value.ToString("0.######", culture);
            string partName = plan.IsFlange ? "Flanş" : "Delikli plaka";
            string summary = plan.IsFlange ?
                $"Dış çap Ø{Number(plan.OuterDiameter)} mm, kalınlık {Number(plan.Thickness)} mm\n" +
                $"Boydan boya merkez deliği Ø{Number(plan.BoreDiameter)} mm\n" +
                $"Ø{Number(plan.PitchDiameter)} mm cıvata dairesinde 90° arayla dört boydan boya Ø{Number(plan.HoleDiameter)} mm delik."
                : $"{Number(plan.Width)} × {Number(plan.Height)} × {Number(plan.Thickness)} mm plaka\n" +
                $"Dört adet boydan boya Ø{Number(plan.HoleDiameter)} mm delik\n" +
                $"Delik merkezleri her iki kenardan {Number(plan.EdgeOffset)} mm içeride.";
            if (MessageBox.Show(owner, summary + "\n\nYeni parça oluşturulsun mu?", partName + " önizlemesi",
                MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK)
                return true;
            try {
                Build(CopilotMenu.Application, plan);
                input.Clear();
                MessageBox.Show(owner, partName + " yeni bir parça olarak açıldı.", partName);
            }
            catch (Exception error) {
                MessageBox.Show(owner, error.Message, partName + " oluşturulamadı",
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
            return true;
        }

        internal static ModelDoc2 Build(ISldWorks app, PlakaPlani plan)
        {
            if (app == null)
                throw new InvalidOperationException("Co-Pilot’u SolidWorks içinden açın.");
            string template = SolidWorksTemplates.FindPart(app);
            if (string.IsNullOrWhiteSpace(template))
                throw new InvalidOperationException("SolidWorks varsayılan parça şablonunu seçin.");
            var model = app.NewDocument(template, 0, 0, 0) as ModelDoc2;
            if (model == null)
                throw new InvalidOperationException("Yeni SolidWorks parçası açılamadı.");
            string title = model.GetTitle();
            try {
                var part = model as PartDoc;
                if (part == null || SolidBodies(part).Length != 0)
                    throw new InvalidOperationException("Boş bir parça şablonu gerekli.");
                model.ClearSelection2(true);
                var plane = FirstPlane(model);
                if (plane == null || !plane.Select2(false, 0))
                    throw new InvalidOperationException("Yeni parçanın referans düzlemi seçilemedi.");
                var sketch = model.SketchManager;
                sketch.InsertSketch(true);
                var profile = sketch.ActiveSketch as Feature;
                if (profile == null)
                    throw new InvalidOperationException("Parçanın eskizi açılamadı.");
                if (plan.IsFlange)
                {
                    Circle(sketch, 0, 0, plan.OuterDiameter);
                    Circle(sketch, 0, 0, plan.BoreDiameter);
                }
                else
                {
                    var sides = sketch.CreateCornerRectangle(-plan.Width / 2000, -plan.Height / 2000, 0,
                        plan.Width / 2000, plan.Height / 2000, 0) as object[];
                    if (sides == null || sides.Length != 4)
                        throw new InvalidOperationException("Plaka dış çizgisi oluşturulamadı.");
                }
                foreach (var center in plan.Centers)
                    Circle(sketch, center.X, center.Y, plan.HoleDiameter);
                sketch.InsertSketch(true);
                model.ClearSelection2(true);
                if (!profile.Select2(false, 0))
                    throw new InvalidOperationException("Parçanın eskizi seçilemedi.");
                var extrusion = model.FeatureManager.FeatureExtrusion2(true, false, false, 0, 0,
                    plan.Thickness / 1000, 0, false, false, false, false, 0, 0,
                    false, false, false, false, true, true, true, 0, 0, false);
                if (extrusion == null || !model.ForceRebuild3(false))
                    throw new InvalidOperationException("Parçanın katı gövdesi oluşturulamadı veya yeniden oluşturma hatası verdi.");
                var mass = model.Extension.CreateMassProperty() as MassProperty;
                if (mass == null || SolidBodies(part).Length != 1)
                    throw new InvalidOperationException("Sonuç tek bir katı gövde içermiyor.");
                mass.UseSystemUnits = true;
                double volume = mass.Volume;
                if (double.IsNaN(volume) || Math.Abs(volume - plan.VolumeM3) > Math.Max(1e-15, plan.VolumeM3 * .0001))
                    throw new InvalidOperationException("Oluşan parçanın hacmi ölçüler ve deliklerle eşleşmiyor.");
                model.ViewZoomtofit2();
                return model;
            }
            catch {
                app.CloseDoc(title);
                throw;
            }
        }

        static void Circle(SketchManager sketch, double x, double y, double diameter)
        {
            if (sketch.CreateCircleByRadius(x / 1000, y / 1000, 0, diameter / 2000) == null)
                throw new InvalidOperationException("Dairesel profil oluşturulamadı.");
        }

        static object[] SolidBodies(PartDoc part) =>
            part.GetBodies2((int)swBodyType_e.swSolidBody, false) as object[] ?? Array.Empty<object>();

        static Feature FirstPlane(ModelDoc2 model)
        {
            for (var feature = model.FirstFeature() as Feature; feature != null; feature = feature.GetNextFeature() as Feature)
                if (feature.GetTypeName2() == "RefPlane")
                    return feature;
            return null;
        }
    }
}
