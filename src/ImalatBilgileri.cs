using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;

namespace Pronom.Copilot.Odoo
{
    internal sealed class ImalatBilgileri
    {
        static readonly CultureInfo Turkish = CultureInfo.GetCultureInfo("tr-TR");

        internal sealed class Control
        {
            internal readonly string Name, Size, Lower, Upper;

            internal Control(string name, string size, string lower = "", string upper = "")
            {
                Name = name;
                Size = size;
                Lower = lower;
                Upper = upper;
            }
        }

        internal readonly List<Control> Controls = new List<Control>();
        internal readonly List<string> Notes = new List<string>();
        internal readonly string Code, Product, Material, Quantity, Revision, Project, Operation, Source, Stock, Set;
        internal readonly bool ExplicitControls;

        internal ImalatBilgileri(ModelDoc2 model, string configuration, SolidWorksOzelOzellikleri properties)
        {
            string file = model.GetPathName();
            Code = First(properties.Value("Parça Kodu", "Parça No", "Stok Kodu", "CP_Code"), Path.GetFileNameWithoutExtension(file));
            Product = properties.Value("Ad", "Parça Adı", "Montaj Adı", "CP_Name", "Açıklama");
            Material = properties.Value("Malzeme", "CP_Material", "Material");
            if (Material.Length == 0) Material = ModelMalzemesi(model, configuration);
            Quantity = First(properties.Value("Adet / Takım", "Miktar", "Adet", "Quantity"), "");
            Revision = properties.Value("Revizyon", "CP_Revision", "Revision");
            Project = properties.Value("Proje Adı", "Proje", "CP_Project");
            Operation = properties.Value("İmalat Yöntemi", "İşlem", "Operasyon", "Üretim Yöntemi");
            Source = First(properties.Value("Kaynak Model", "Kaynak Dosya"), Path.GetFileName(file));
            Stock = properties.Value("Ham Malzeme", "Stok Açıklaması", "Ham Ölçü", "CP_StockSize");
            Set = properties.Value("Takım Adı", "Takım", "Seri", "Numune Takımı");

            string specification = properties.Value("Kontrol Ölçüleri", "İmalat Ölçüleri");
            ExplicitControls = specification.Length != 0;
            if (specification.Length == 0)
                Controls.AddRange(ReadMarkedDimensions(model, configuration));
            else
                Controls.AddRange(ParseControls(specification));

            foreach (string notes in new[] {
                properties.Value("İşleme ve Kontrol"),
                properties.Value("İmalat Notları", "İmalat Notu", "İşleme Notları", "İşleme Notu"),
                properties.Value("Kontrol Notları", "Kontrol Notu")
            }.Where(value => value.Length != 0).Distinct(StringComparer.Ordinal)) {
                Notes.AddRange(Lines(notes));
            }
        }

        static string First(string value, string fallback) => string.IsNullOrWhiteSpace(value) ? fallback : value.Trim();

        internal static string ModelMalzemesi(ModelDoc2 model, string configuration) =>
            model is IPartDoc part ? part.GetMaterialPropertyName2(configuration ?? "", out _)?.Trim() ?? "" : "";

        internal static List<Control> ParseControls(string specification)
        {
            return Lines(specification).Select(line => {
                string[] cells = line.Split('|').Select(cell => cell.Trim()).ToArray();
                if (cells.Length != 4 || cells[0].Length == 0 || cells[1].Length == 0)
                    throw new IOException("Kontrol Ölçüleri alanında her satır şu biçimde olmalı: Kontrol | Ölçü | Alt sınır | Üst sınır.");
                return new Control(cells[0], cells[1], cells[2], cells[3]);
            }).ToList();
        }

        static IEnumerable<string> Lines(string input) => input.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
            .Select(line => line.Trim()).Where(line => line.Length != 0);

        static List<Control> ReadMarkedDimensions(ModelDoc2 model, string configuration)
        {
            var found = new List<Control>();
            var visited = new HashSet<string>(StringComparer.Ordinal);
            for (var feature = model.FirstFeature() as Feature; feature != null; feature = feature.GetNextFeature() as Feature)
                ReadFeature(feature);
            return found;

            void ReadFeature(Feature feature)
            {
                if (feature.IsSuppressed()) return;
                for (var item = feature.GetFirstDisplayDimension() as DisplayDimension; item != null;
                    item = feature.GetNextDisplayDimension(item) as DisplayDimension) {
                    if (!item.MarkedForDrawing || !(item.GetDimension2(0) is Dimension dimension) ||
                        !visited.Add(dimension.FullName)) continue;
                    var control = ReadDimension(item, dimension, feature.Name, configuration);
                    if (control != null) found.Add(control);
                }
                for (var child = feature.GetFirstSubFeature() as Feature; child != null;
                    child = child.GetNextSubFeature() as Feature) ReadFeature(child);
            }
        }

        static Control ReadDimension(DisplayDimension display, Dimension dimension, string featureName, string configuration)
        {
            int type = display.GetType();
            if (type == (int)swDimensionType_e.swChamferDimension) {
                double length = 0, angle = 0;
                if (!dimension.GetSystemChamferValues(ref length, ref angle)) return null;
                return new Control(featureName, $"{Number(length * 1000)} × {Number(angle * 180 / Math.PI)}°");
            }
            bool angular = type == (int)swDimensionType_e.swAngularDimension;
            double conversion = angular ? 180 / Math.PI : 1000;
            var nominal = dimension.GetSystemValue3(
                (int)swInConfigurationOpts_e.swSpecifyConfiguration, new[] { configuration }) as double[];
            if (nominal == null || nominal.Length != 1 || double.IsNaN(nominal[0]) || double.IsInfinity(nominal[0]))
                return null;
            double value = nominal[0];
            string prefix = type == (int)swDimensionType_e.swDiameterDimension ? "Ø" :
                type == (int)swDimensionType_e.swRadialDimension ? "R" : "";
            string units = angular ? "°" : "";
            string size = prefix + Number(value * conversion) + units;
            string name = dimension.FullName.Split('@')[0] + " · " + featureName;
            var tolerance = dimension.Tolerance;
            if (tolerance == null) return new Control(name, size);
            int kind = tolerance.Type;
            if (kind == (int)swTolType_e.swTolNONE || kind == (int)swTolType_e.swTolBASIC ||
                kind == (int)swTolType_e.swTolGeneral || kind == (int)swTolType_e.swTolBLOCK)
                return new Control(name, size);

            bool hasMin = tolerance.GetMinValue2(out double min) == (int)swDimensionToleranceWarning_e.swDimensionTolerance_ValidForType;
            bool hasMax = tolerance.GetMaxValue2(out double max) == (int)swDimensionToleranceWarning_e.swDimensionTolerance_ValidForType;
            bool fit = kind == (int)swTolType_e.swTolFIT || kind == (int)swTolType_e.swTolFITWITHTOL ||
                kind == (int)swTolType_e.swTolFITTOLONLY;
            if (fit) {
                var fits = new[] { tolerance.GetHoleFitValue(), tolerance.GetShaftFitValue() }
                    .Where(text => !string.IsNullOrWhiteSpace(text));
                size = (size + " " + string.Join("/", fits)).TrimEnd();
            } else if (kind == (int)swTolType_e.swTolSYMMETRIC && hasMax) {
                size += " ±" + Number(Math.Abs(max) * conversion) + units;
            } else if (kind == (int)swTolType_e.swTolBILAT && hasMin && hasMax) {
                size += " (" + Signed(max * conversion) + "/" + Signed(min * conversion) + ")" + units;
            }
            return new Control(name, size,
                hasMin ? Number((value + min) * conversion) + units : "",
                hasMax ? Number((value + max) * conversion) + units : "");
        }

        internal static string Number(double value) => value.ToString("0.######", Turkish);
        static string Signed(double value) => value > 0 ? "+" + Number(value) : Number(value);
    }
}
