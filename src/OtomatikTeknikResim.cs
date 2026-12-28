using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;

namespace Pronom.Copilot.Odoo
{
    public static class OtomatikTeknikResim
    {
        internal const string Profile = "pronom-a4-template-fit-v6";
        static readonly CultureInfo Turkish = CultureInfo.GetCultureInfo("tr-TR");

        internal static void Populate(ModelDoc2 drawing, DrawingDoc document, ModelDoc2 model, string configuration) =>
            PopulateDrawing(drawing, document, model, configuration, manufacturing: false, null);

        public static string CreateManufacturingDrawing(ISldWorks app, ModelDoc2 model)
        {
            if (model == null || (!(model is IPartDoc) && !(model is IAssemblyDoc)) ||
                !File.Exists(model.GetPathName()) || model.GetSaveFlag())
                throw new InvalidOperationException("Teknik resim için açık parça veya montajı önce kaydedin.");

            var selectedPoint = SelectedDetailPoint(model);
            string template = SolidWorksTemplates.RequireAutomaticDrawing(app);
            var drawing = app.NewDocument(template, (int)swDwgPaperSizes_e.swDwgPaperA4size, 0, 0) as ModelDoc2;
            if (!(drawing is DrawingDoc document))
                throw new IOException("SolidWorks Pronom A4 antetini açamadı. Aynı antetin bu SolidWorks sürümüyle " +
                    "uyumlu A4 Teknik Resim.DRWDOT kopyasını varsayılan teknik resim şablonu olarak seçin. Dosya: " + template);
            try {
                bool detail = PopulateDrawing(drawing, document, model, model.ConfigurationManager.ActiveConfiguration?.Name,
                    manufacturing: true, selectedPoint);
                drawing.ForceRebuild3(false);
                drawing.ViewZoomtofit2();
                return "Pronom A4 antetli teknik resim taslağı açıldı. " + (detail
                    ? "Seçilen bölge için Detay A oluşturuldu."
                    : "Detay A için parçada bir kenar veya köşe seçip komutu tekrar uygulayabilirsiniz.");
            }
            catch {
                app.CloseDoc(drawing.GetTitle());
                int error = 0;
                app.ActivateDoc3(model.GetTitle(), false, (int)swRebuildOnActivation_e.swDontRebuildActiveDoc, ref error);
                throw;
            }
        }

        static bool PopulateDrawing(ModelDoc2 drawing, DrawingDoc document, ModelDoc2 model, string configuration,
            bool manufacturing, double[] selectedPoint)
        {
            var sheet = (Sheet)document.GetCurrentSheet();
            double width = 0, height = 0;
            sheet.GetSize(ref width, ref height);
            if (Math.Abs(Math.Max(width, height) - .297) > .001 ||
                Math.Abs(Math.Min(width, height) - .210) > .001)
                throw new IOException("Özel teknik resim şablonunun sayfası A4 olmalıdır.");
            if (manufacturing && width < height)
                throw new IOException("İmalat çizimi için Pronom A4 yatay anteti gereklidir.");
            sheet.SheetFormatVisible = true;

            if (!document.Create1stAngleViews2(model.GetPathName()))
                throw new IOException("SolidWorks ön, üst ve yan görünümü oluşturamadı.");
            var views = (document.GetViews() as object[] ?? Array.Empty<object>())
                .OfType<object[]>().SelectMany(group => group).OfType<View>()
                .Where(view => view.ReferencedDocument is ModelDoc2 referenced &&
                    string.Equals(referenced.GetPathName(), model.GetPathName(), StringComparison.OrdinalIgnoreCase))
                .ToArray();
            if (views.Length != 3)
                throw new IOException("SolidWorks üç standart görünümü tamamlayamadı.");
            var front = views.FirstOrDefault(view => view.GetBaseView() == null) ?? views[0];
            var frontPosition = (double[])front.Position;
            var top = views.Where(view => view != front).OrderBy(view =>
                Math.Abs(((double[])view.Position)[0] - frontPosition[0])).First();
            var side = views.First(view => view != front && view != top);
            bool sideOnRight = ((double[])side.Position)[0] > frontPosition[0];
            foreach (var view in views)
                if (!string.IsNullOrEmpty(configuration)) view.ReferencedConfiguration = configuration;

            sheet.CustomPropertyView = front.GetName2();
            drawing.ForceRebuild3(false);
            top.RemoveAlignment();
            side.RemoveAlignment();
            if (manufacturing)
                return PopulateManufacturing(drawing, document, sheet, model, configuration, front, top, side, selectedPoint);

            var iso = TryCreateIso(drawing, document, front);
            if (iso != null) iso.RemoveAlignment();
            if (iso != null && !string.IsNullOrEmpty(configuration)) iso.ReferencedConfiguration = configuration;

            foreach (var view in views) {
                view.UseParentScale = false;
                view.UseSheetScale = 1;
            }
            drawing.EditRebuild3();
            var spans = views.ToDictionary(view => view,
                view => GetSpans(view, model, configuration, horizontal: true, vertical: true));
            var frontExtent = UnscaledExtent(front, spans[front]);
            var topExtent = UnscaledExtent(top, spans[top]);
            var sideExtent = UnscaledExtent(side, spans[side]);
            const double leftEdge = .020, lowerEdge = .064, gap = .019;
            double rightEdge = width - .029, upperEdge = height - .033;
            double wide = Math.Max(frontExtent.Width, topExtent.Width), narrow = sideExtent.Width;
            double upperHeight = Math.Max(frontExtent.Height, sideExtent.Height);
            double frontWidth = (rightEdge - leftEdge - gap) * wide / (wide + narrow);
            double lowerHeight = (upperEdge - lowerEdge - gap) * topExtent.Height / (upperHeight + topExtent.Height);
            var frontColumn = sideOnRight ? (leftEdge, leftEdge + frontWidth) : (rightEdge - frontWidth, rightEdge);
            var sideColumn = sideOnRight ? (frontColumn.Item2 + gap, rightEdge) : (leftEdge, frontColumn.Item1 - gap);
            var positions = new[] {
                (View: front, Box: new ViewBox(frontColumn, lowerEdge + lowerHeight + gap, upperEdge)),
                (View: side, Box: new ViewBox(sideColumn, lowerEdge + lowerHeight + gap, upperEdge)),
                (View: top, Box: new ViewBox(frontColumn, lowerEdge, lowerEdge + lowerHeight))
            };
            double fit = positions.Min(position => Fit(position.View, spans[position.View], position.Box));
            for (int attempt = 0; ; attempt++) {
                var scale = ChooseScale(fit);
                if (!sheet.SetScale(scale.Numerator, scale.Denominator, false, false))
                    throw new IOException("SolidWorks teknik resim sayfa ölçeğini uygulayamadı.");
                drawing.EditRebuild3();
                foreach (var position in positions) position.Box.Center(position.View);
                drawing.EditRebuild3();
                if (positions.All(position => position.Box.Contains(VisibleOutline(position.View, spans[position.View])))) break;
                if (attempt == 7) throw new IOException("Teknik resim görünümleri antet alanı korunarak A4 sayfasına sığdırılamadı.");
                fit = .92 * Math.Min((double)scale.Numerator / scale.Denominator,
                    positions.Min(position => Fit(position.View, spans[position.View], position.Box)));
            }

            var frontSize = spans[front];
            var topSize = spans[top];
            document.ActivateSheet(sheet.GetName());
            drawing.ClearSelection2(true);
            document.EditSheet();
            document.ActivateView("");
            var ink = new SheetInk(drawing, front.ScaleDecimal);
            if (iso != null) {
                var isoBox = new ViewBox(sideColumn, lowerEdge, lowerEdge + lowerHeight);
                var isoSpans = GetSpans(iso, model, configuration, horizontal: true, vertical: true);
                iso.UseParentScale = false;
                iso.UseSheetScale = 0;
                var ratio = ChooseScale(Math.Min(front.ScaleDecimal, .95 * Fit(iso, isoSpans, isoBox)));
                iso.ScaleRatio = new[] { (double)ratio.Numerator, (double)ratio.Denominator };
                drawing.EditRebuild3();
                isoBox.Center(iso);
                drawing.EditRebuild3();
                if (Math.Abs(iso.ScaleDecimal - front.ScaleDecimal) > .000001) {
                    var box = VisibleOutline(iso, isoSpans);
                    ink.Note($"İzometrik {ratio.Numerator}:{ratio.Denominator}", (box[0] + box[2]) / 2,
                        box[3] + .004, .0025, centered: true);
                }
            }
            FillTitleBlock(drawing, document, sheet, model, configuration);
            int count = 0;
            if (ink.Dimension(front, frontSize, true)) count++;
            if (ink.Dimension(front, frontSize, false)) count++;
            if (ink.Dimension(top, topSize, false)) count++;
            if (count < 3) ink.Note("Bazı genel ölçüler doğrulanamadı.", .012, height - .013, .0025);
            return false;
        }

        static bool PopulateManufacturing(ModelDoc2 drawing, DrawingDoc document, Sheet sheet, ModelDoc2 model,
            string configuration, View front, View top, View side, double[] selectedPoint)
        {
            var views = new[] { front, top, side };
            foreach (var view in views) {
                view.UseParentScale = false;
                view.UseSheetScale = 1;
            }
            drawing.EditRebuild3();
            var spans = views.ToDictionary(view => view, view => GetSpans(view, model, configuration, true, true));
            var boxes = new[] {
                new ViewBox((.020, .158), .128, .159),
                new ViewBox((.020, .158), .111, .118),
                new ViewBox((.249, .283), .115, .122),
            };
            double fit = Fit(front, spans[front], boxes[0]);
            for (int attempt = 0; ; attempt++) {
                var ratio = ChooseScale(fit);
                if (!sheet.SetScale(ratio.Numerator, ratio.Denominator, false, false))
                    throw new IOException("İmalat görünüşlerinin ölçeği ayarlanamadı.");
                drawing.EditRebuild3();
                boxes[0].Center(front);
                drawing.EditRebuild3();
                if (boxes[0].Contains(VisibleOutline(front, spans[front]))) break;
                if (attempt == 7) throw new IOException("İmalat görünüşleri Pronom antetine sığdırılamadı.");
                fit = ratio.Numerator / (double)ratio.Denominator * .88;
            }
            var secondaryScales = new (int Numerator, int Denominator)[2];
            for (int i = 1; i < views.Length; i++) {
                var view = views[i];
                var ratio = ChooseScale(.90 * Fit(view, spans[view], boxes[i]));
                secondaryScales[i - 1] = ratio;
                view.UseSheetScale = 0;
                view.ScaleRatio = new[] { (double)ratio.Numerator, (double)ratio.Denominator };
                drawing.EditRebuild3();
                boxes[i].Center(view);
            }
            drawing.EditRebuild3();

            var auxiliary = new ViewBox((.195, .268), .120, .169);
            bool detail = TryCreateDetail(drawing, document, front, auxiliary, selectedPoint);
            if (!detail) {
                var ratio = ChooseScale(.92 * Fit(side, spans[side], auxiliary));
                secondaryScales[1] = ratio;
                side.ScaleRatio = new[] { (double)ratio.Numerator, (double)ratio.Denominator };
                drawing.EditRebuild3();
                auxiliary.Center(side);
                drawing.EditRebuild3();
            }

            FillTitleBlock(drawing, document, sheet, model, configuration);
            var data = new ImalatBilgileri(model, configuration, SolidWorksOzelOzellikleri.Read(model));
            int annotations = ImportManufacturingAnnotations(drawing, document, front);
            var ink = new SheetInk(drawing, front.ScaleDecimal, manufacturing: true);
            var heading = string.Join("   ", new[] { data.Code, data.Product }.Where(value => value.Length != 0));
            ink.Note(ShortText(heading, 53), .014, .185, .0041, bold: true);
            var subtitle = string.Join("  /  ", new[] { data.Project, data.Operation, data.Set }.Where(value => value.Length != 0));
            if (subtitle.Length != 0) ink.Note(ShortText(subtitle, 90), .014, .178, .00255, bold: true);
            ink.Note("REV " + ValueOrDash(data.Revision, 10) + "  /  " + DateTime.Today.ToString("dd.MM.yyyy"), .221, .183, .0027);
            ink.Line(.014, .172, .283, .172);
            ink.Line(.180, .104, .180, .171);
            var factor = ChooseScale(front.ScaleDecimal + .00000001);
            ink.Note($"ANA GÖRÜNÜŞ  {factor.Numerator}:{factor.Denominator}", .014, .169, .003, bold: true);
            ink.Note(detail ? "DETAY A" : $"YAN GÖRÜNÜŞ  {secondaryScales[1].Numerator}:{secondaryScales[1].Denominator}",
                .191, .169, .003, bold: true);
            ink.Note($"ÜST  {secondaryScales[0].Numerator}:{secondaryScales[0].Denominator}", .014, .121, .0025);
            if (detail) ink.Note($"YAN  {secondaryScales[1].Numerator}:{secondaryScales[1].Denominator}", .263, .125, .0025);
            if (annotations == 0) {
                ink.Dimension(front, spans[front], true, reference: true);
                ink.Dimension(front, spans[front], false, reference: true);
            }
            DrawControlPanel(ink, spans[front], spans[top], data);
            return detail;
        }

        static int ImportManufacturingAnnotations(ModelDoc2 drawing, DrawingDoc document, View front)
        {
            drawing.ClearSelection2(true);
            try {
                if (!drawing.Extension.SelectByID2(front.GetName2(), "DRAWINGVIEW", 0, 0, 0, false, 0, null, 0))
                    throw new IOException("İmalat ölçülerini aktarmak için ana görünüş seçilemedi.");
                const swInsertAnnotation_e types = swInsertAnnotation_e.swInsertDimensionsMarkedForDrawing |
                    swInsertAnnotation_e.swInsertSFSymbols | swInsertAnnotation_e.swInsertGTols |
                    swInsertAnnotation_e.swInsertDatums | swInsertAnnotation_e.swInsertNotes | swInsertAnnotation_e.swInsertholeCallout;
                var items = document.InsertModelAnnotations3(0, (int)types, true, false, false, false) as object[];
                int dimensions = 0;
                foreach (var item in (items ?? Array.Empty<object>()).OfType<Annotation>()) {
                    if (!(item.GetSpecificAnnotation() is DisplayDimension)) continue;
                    dimensions++;
                    if (item.GetTextFormat(0) is TextFormat format) {
                        format.CharHeight = .0026;
                        item.SetTextFormat(0, false, format);
                    }
                }
                return dimensions;
            }
            finally {
                drawing.ClearSelection2(true);
                document.ActivateView("");
            }
        }

        static double[] SelectedDetailPoint(ModelDoc2 model)
        {
            if (!(model is IPartDoc) || !(model.SelectionManager is SelectionMgr selection) ||
                selection.GetSelectedObjectCount2(-1) != 1)
                return null;
            object selected = selection.GetSelectedObject6(1, -1);
            if (selected is Vertex vertex) return vertex.GetPoint() as double[];
            return selected is Edge ? selection.GetSelectionPoint2(1, -1) as double[] : null;
        }

        static bool TryCreateDetail(ModelDoc2 drawing, DrawingDoc document, View front, ViewBox box, double[] point)
        {
            if (point == null || point.Length < 3 || !(front.ModelToViewTransform?.ArrayData is double[] matrix) ||
                matrix.Length < 13)
                return false;
            var bounds = Outline(front);
            double x = matrix[12] * (point[0] * matrix[0] + point[1] * matrix[3] + point[2] * matrix[6]) + matrix[9];
            double y = matrix[12] * (point[0] * matrix[1] + point[1] * matrix[4] + point[2] * matrix[7]) + matrix[10];
            if (x < bounds[0] || x > bounds[2] || y < bounds[1] || y > bounds[3]) return false;
            var origin = (double[])front.Position;
            double radius = Math.Min(.009, Math.Max(.003, Math.Min(bounds[2] - bounds[0], bounds[3] - bounds[1]) / 4));
            var scale = ChooseScale(front.ScaleDecimal * 1.8);
            SketchSegment circle = null;
            View detail = null;
            try {
                drawing.ClearSelection2(true);
                if (!document.ActivateView(front.GetName2())) return false;
                circle = drawing.SketchManager.CreateCircleByRadius(x, y, 0, radius) as SketchSegment;
                if (circle == null || !circle.Select4(false, null)) return false;
                detail = document.CreateDetailViewAt3(box.CenterX, box.CenterY, 0, 0,
                    scale.Numerator, scale.Denominator, "A", 1, false) as View;
                if (detail == null) return false;
                var profile = detail.GetDetail() as DetailCircle;
                if (!(profile?.SetParameters((x - origin[0]) / front.ScaleDecimal,
                    (y - origin[1]) / front.ScaleDecimal, radius / front.ScaleDecimal) ?? false)) {
                    DeleteDetail();
                    return false;
                }
                drawing.EditRebuild3();
                box.Center(detail);
                drawing.EditRebuild3();
                if (detail.GetPolyLineCount5(0, out _) == 0) {
                    DeleteDetail();
                    return false;
                }
                if (box.Contains(Outline(detail))) return true;
                var retryScale = ChooseScale(.88 * Fit(detail, new double[2], box));
                if (retryScale.Numerator / (double)retryScale.Denominator > front.ScaleDecimal) {
                    detail.UseSheetScale = 0;
                    detail.UseParentScale = false;
                    detail.ScaleRatio = new[] { (double)retryScale.Numerator, (double)retryScale.Denominator };
                    drawing.EditRebuild3();
                    box.Center(detail);
                    drawing.EditRebuild3();
                    if (box.Contains(Outline(detail))) return true;
                }
                DeleteDetail();
                return false;
            }
            catch (COMException) {
                if (detail != null) DeleteDetail();
                return false;
            }
            finally {
                if (detail == null && circle != null) {
                    drawing.ClearSelection2(true);
                    if (circle.Select4(false, null)) drawing.Extension.DeleteSelection2(0);
                }
                drawing.ClearSelection2(true);
                document.ActivateView("");
            }

            void DeleteDetail()
            {
                drawing.ClearSelection2(true);
                var detailCircle = detail.GetDetail() as DetailCircle;
                if (!(detailCircle?.Select(false, null) ?? false) || !drawing.Extension.DeleteSelection2(0))
                    throw new IOException("A4 alanına sığmayan Detay A kaldırılamadı.");
                circle = null; // SolidWorks removes the dependent detail circle with the view.
                detail = null;
            }
        }

        static void DrawControlPanel(SheetInk ink, double[] front, double[] top, ImalatBilgileri data)
        {
            string Reference(double value) => value > 0 ? ImalatBilgileri.Number(value * 1000) + " REF" : "—";
            var controls = data.Controls.Count != 0 ? data.Controls.ToArray() : new[] {
                new ImalatBilgileri.Control("Ana görünüş eni", Reference(front[0])),
                new ImalatBilgileri.Control("Ana görünüş yüksekliği", Reference(front[1])),
                new ImalatBilgileri.Control("Derinlik", Reference(top[1]))
            };
            const int maxRows = 8;
            if (data.ExplicitControls && controls.Length > maxRows)
                throw new IOException("A4 kontrol tablosuna en fazla sekiz tanımlı kontrol satırı sığıyor. Ek ölçüleri modelde işaretleyin.");
            double[] columns = { .014, .069, .117, .143, .172 };
            string[] titles = { "KONTROL", "ÖLÇÜ", "ALT SINIR", "ÜST SINIR" };
            for (int i = 0; i < titles.Length; i++)
                ink.Note(titles[i], columns[i] + .0015, .1022, .0025, bold: true);
            int printed = Math.Min(maxRows, controls.Length);
            const double lineTop = .104;
            double lineHeight = Math.Min(.0055, .037 / (printed + 1));
            ink.Line(columns[0], lineTop, columns[4], lineTop);
            ink.Line(columns[0], lineTop - lineHeight, columns[4], lineTop - lineHeight);
            for (int index = 0; index < printed; index++) {
                var item = controls[index];
                double y = lineTop - (index + 1) * lineHeight;
                string[] cells = { item.Name, item.Size, item.Lower, item.Upper };
                int[] caps = { 37, 28, 15, 15 };
                for (int i = 0; i < cells.Length; i++)
                    ink.Note(ValueOrDash(cells[i], caps[i]), columns[i] + .0015, y - .0012, .00235);
                ink.Line(columns[0], y - lineHeight, columns[4], y - lineHeight);
            }
            foreach (double column in columns) ink.Line(column, lineTop, column, lineTop - (printed + 1) * lineHeight);
            if (controls.Length > printed)
                ink.Note($"Tabloda {printed}/{controls.Length} işaretli ölçü gösteriliyor.", .015, .108, .0022);

            var notes = data.Notes.Count == 0 ? new[] { "İmalat ve kontrol notu girilmemiş." }
                : data.Notes.SelectMany((note, i) => WrapNote(note, i + 1)).ToArray();
            if (notes.Length > 10)
                throw new IOException("İşleme ve kontrol notları A4 alanına sığmadı. Modeldeki notları kısaltın.");
            ink.Note("İŞLEME VE KONTROL", .182, .1022, .0027, bold: true);
            ink.Line(.182, .0985, .283, .0985);
            for (int i = 0; i < notes.Length; i++)
                ink.Note(notes[i], .183, .096 - .00305 * i, .00235);

            ink.Note("MALZEME  " + ValueOrDash(data.Material, 23) + "      ADET / TAKIM  " + ValueOrDash(data.Quantity, 10) +
                "      BİRİM  mm", .014, .064, .0024, bold: true);
            ink.Note("KAYNAK  " + ValueOrDash(data.Source, 31) +
                (data.Stock.Length == 0 ? "" : "   /   " + ShortText(data.Stock, 23)), .182, .064, .0024, bold: true);
        }

        static IEnumerable<string> WrapNote(string note, int index)
        {
            string text = Regex.Replace(note, @"\s+", " ").Trim();
            string prefix = index.ToString("00") + "   ";
            const int width = 65;
            while (text.Length > width) {
                int split = text.LastIndexOf(' ', width);
                if (split <= 0) split = width;
                yield return prefix + text.Substring(0, split);
                text = text.Substring(split).TrimStart();
                prefix = "       ";
            }
            yield return prefix + text;
        }

        static string ValueOrDash(string text, int max) => string.IsNullOrWhiteSpace(text) ? "—" : ShortText(text, max);

        static string ShortText(string text, int max)
        {
            text = Regex.Replace(text, @"\s+", " ").Trim();
            return text.Length <= max ? text : text.Substring(0, max - 1) + "…";
        }

        readonly struct ViewBox
        {
            readonly double left, right, bottom, top;
            internal ViewBox((double Left, double Right) column, double bottom, double top)
            {
                left = column.Left;
                right = column.Right;
                this.bottom = bottom;
                this.top = top;
            }
            internal double Width => right - left;
            internal double Height => top - bottom;
            internal double CenterX => (left + right) / 2;
            internal double CenterY => (bottom + top) / 2;
            internal void Center(View view)
            {
                var bounds = Outline(view);
                var current = (double[])view.Position;
                view.Position = new[] { current[0] + (left + right - bounds[0] - bounds[2]) / 2,
                    current[1] + (bottom + top - bounds[1] - bounds[3]) / 2 };
            }
            internal bool Contains(double[] bounds) =>
                bounds[0] >= left - .0001 && bounds[1] >= bottom - .0001 &&
                bounds[2] <= right + .0001 && bounds[3] <= top + .0001;
        }

        static View TryCreateIso(ModelDoc2 drawing, DrawingDoc document, View front)
        {
            drawing.ClearSelection2(true);
            try {
                if (!drawing.Extension.SelectByID2(front.GetName2(), "DRAWINGVIEW", 0, 0, 0, false, 0, null, 0))
                    return null;
                var center = (double[])front.Position;
                return document.CreateUnfoldedViewAt3(center[0] - .04, center[1] - .04, 0, true);
            }
            catch (COMException) { return null; }
            finally { drawing.ClearSelection2(true); }
        }

        static double Fit(View view, double[] spans, ViewBox box)
        {
            var outline = VisibleOutline(view, spans);
            return view.ScaleDecimal * Math.Min(box.Width / (outline[2] - outline[0]), box.Height / (outline[3] - outline[1]));
        }

        static (double Width, double Height) UnscaledExtent(View view, double[] spans)
        {
            var outline = VisibleOutline(view, spans);
            return ((outline[2] - outline[0]) / view.ScaleDecimal, (outline[3] - outline[1]) / view.ScaleDecimal);
        }

        static readonly Regex TitlePropertyLink = new Regex(
            @"\$(?:PRPSHEET|PRPVIEW|PRP):""(?<key>[^""]+)""", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        static readonly string[][] TitleAliases = {
            new[] { "Resim No", "Resim No.", "Resim Numarası", "Belge Numarası", "CP_DocumentNumber", "Drawing No", "Drawing Number", "Parça Kodu", "Parça No" },
            new[] { "Teknik Resim Açıklaması", "Açıklama", "Tanım", "CP_Description", "Drawing Description", "Description" },
            new[] { "Stok Kodu", "Katalog Kodu", "CP_CatalogCode", "Stock Code", "Catalog Code" },
            new[] { "Proje Adı", "Proje", "CP_Project", "Project Name", "Project" },
            new[] { "Proje Kodu", "CP_ProjectCode", "Project Code" },
            new[] { "Miktar", "Adet", "Adet / Takım", "Quantity", "Qty" },
            new[] { "Revizyon", "CP_Revision", "Revision", "Rev" },
        };

        static readonly string[] CizenAlanlari = { "Çizen", "Tasarımcı", "CP_Designer", "Drawn By", "Designer" };
        static readonly string[] KontrolAlanlari = { "Kontrol", "Kontrol Eden", "CP_CheckedBy", "Control", "Checked By" };
        static readonly string[] OnayAlanlari = { "Onay", "Onaylayan", "CP_ApprovedBy", "Approval", "Approved By" };
        static readonly string[] MalzemeAlanlari = { "Malzeme", "CP_Material", "Material" };
        static readonly string[] AgirlikAlanlari = { "Ağırlık (kg)", "Kütle (kg)", "Mass (kg)", "Weight (kg)", "Ağırlık", "Kütle", "Mass", "Weight" };
        static readonly string[] AdAlanlari = { "Parça Adı", "Montaj Adı", "Parça/Montaj Adı", "Parça/Montaj", "Ad", "CP_Name", "Part Name", "Part/Assembly Name" };
        static readonly string[] TarihAlanlari = { "Tarih", "Çizim Tarihi", "Date", "Drawing Date" };

        static void FillTitleBlock(ModelDoc2 drawing, DrawingDoc document, Sheet sheet, ModelDoc2 model, string configuration)
        {
            string author = YayinAyarlari.CizimHesapAdi();
            string active = model.ConfigurationManager.ActiveConfiguration?.Name ?? "";
            string scope = configuration ?? active;
            var modelScope = model.Extension.CustomPropertyManager[scope];
            var modelFile = model.Extension.CustomPropertyManager[""];
            var drawingProps = drawing.Extension.CustomPropertyManager[""];
            string Read(CustomPropertyManager manager, string key)
            {
                if (manager == null) return "";
                int result = manager.Get6(key, scope != active, out _, out string value, out _, out _);
                return result != (int)swCustomInfoGetResult_e.swCustomInfoGetResult_NotPresent && !string.IsNullOrWhiteSpace(value)
                    ? value.Trim() : "";
            }
            bool Matches(string[] names, string key) => names.Any(name =>
                Turkish.CompareInfo.Compare(name, key, CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace) == 0);
            string ModelValue(IEnumerable<string> fields)
            {
                var candidates = fields.Distinct().ToArray();
                return candidates.Select(candidate => Read(modelScope, candidate)).Concat(
                    candidates.Select(candidate => Read(modelFile, candidate))).FirstOrDefault(value => value.Length != 0);
            }
            string mass = null;
            string material = null;

            document.EditTemplate();
            try {
                var formatNotes = ((document.GetFirstView() as View)?.GetNotes() as object[] ?? Array.Empty<object>()).OfType<Note>();
                var blockNotes = (sheet.TitleBlock?.GetNotes() as object[] ?? Array.Empty<object>()).OfType<Note>();
                var linkedNotes = new List<Note>();
                foreach (var note in formatNotes.Concat(blockNotes).Distinct()) {
                    string linkedText = note.PropertyLinkedText ?? "";
                    string updated = TitlePropertyLink.Replace(linkedText, match => {
                        string key = match.Groups["key"].Value;
                        if (key.StartsWith("SW-", StringComparison.OrdinalIgnoreCase)) return match.Value;
                        string value;
                        if (Matches(CizenAlanlari, key)) value = author;
                        else if (Matches(KontrolAlanlari, key)) value = System.Environment.GetEnvironmentVariable("COPILOT_CHECKED_BY") ?? "";
                        else if (Matches(OnayAlanlari, key)) value = System.Environment.GetEnvironmentVariable("COPILOT_APPROVED_BY") ?? "";
                        else if (Matches(MalzemeAlanlari, key))
                            value = material ?? (material = ModelValue(MalzemeAlanlari) ?? ImalatBilgileri.ModelMalzemesi(model, scope));
                        else if (Matches(AgirlikAlanlari, key))
                            value = mass ?? (mass = KilogramDegeri(ModelValue(AgirlikAlanlari)) ??
                                ModelAgirligi(model, scope == active));
                        else if (Matches(AdAlanlari, key))
                            value = ModelValue(new[] { key }.Concat(AdAlanlari)) ?? Path.GetFileNameWithoutExtension(model.GetPathName());
                        else if (Matches(TarihAlanlari, key))
                            value = ModelValue(TarihAlanlari) ?? DateTime.Today.ToString("dd.MM.yyyy", Turkish);
                        else {
                            var aliases = TitleAliases.FirstOrDefault(group => Matches(group, key));
                            value = ModelValue(new[] { key }.Concat(aliases ?? Array.Empty<string>()));
                        }
                        if (value == null) return match.Value;
                        int result = drawingProps.Add3(key, (int)swCustomInfoType_e.swCustomInfoText, value,
                            (int)swCustomPropertyAddOption_e.swCustomPropertyDeleteAndAdd);
                        if (result != (int)swCustomInfoAddResult_e.swCustomInfoAddResult_AddedOrChanged)
                            throw new IOException("Antet alanı yazılamadı: " + key);
                        return "$PRP:\"" + key + "\"";
                    });
                    if (linkedText == updated) updated = SourceFileNote(linkedText, model, drawingProps);
                    if (!string.Equals(updated, linkedText, StringComparison.Ordinal)) {
                        note.PropertyLinkedText = updated;
                        if (TitlePropertyLink.IsMatch(updated)) linkedNotes.Add(note);
                    }
                }
                if (linkedNotes.Count != 0) drawing.EditRebuild3();
                foreach (var note in linkedNotes) FitPronomTitleCell(note);
            }
            finally {
                document.EditSheet();
                drawing.ClearSelection2(true);
            }
        }

        static void FitPronomTitleCell(Note note)
        {
            // Origins and right edges are in sheet millimetres for the bundled Pronom title block.
            if (!(note.GetTextPoint2() is double[] origin) || origin.Length < 2 ||
                !(note.GetExtent() is double[] extent) || extent.Length < 6) return;
            double x = origin[0] * 1000, y = (origin[1] * 1000 - 15) * 46 / 42 + 15;
            double right = (x, y) switch {
                _ when Math.Abs(x - 121) < .3 && y > 40 && y < 54 => 144,
                _ when Math.Abs(x - 146) < .3 && Math.Abs(y - 53) < .3 => 160,
                _ when Math.Abs(x - 146) < .3 && y > 21 && y < 30 => 176.5,
                _ when Math.Abs(x - 178.8) < .3 && y > 40 && y < 54 => 210.5,
                _ when Math.Abs(x - 178.8) < .3 && Math.Abs(y - 22) < .3 => 240.5,
                _ when Math.Abs(x - 213) < .3 && y > 40 && y < 54 => 240.5,
                _ when Math.Abs(x - 243) < .3 && y > 21 && y < 54 => 280,
                _ => 0
            };
            double available = (right - x - .7) / 1000, width = extent[3] - extent[0];
            if (available <= 0 || width <= available || !(note.GetAnnotation() is Annotation annotation) ||
                !(annotation.GetTextFormat(0) is TextFormat format)) return;
            format.CharHeight *= available / width;
            annotation.SetTextFormat(0, false, format);
        }

        static string KilogramDegeri(string value)
        {
            var match = Regex.Match(value ?? "", @"^([0-9]+(?:[.,][0-9]+)?)\s*(kg|g|mg|t|lb)?$", RegexOptions.IgnoreCase);
            if (!match.Success || !double.TryParse(match.Groups[1].Value.Replace(',', '.'),
                NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out double amount)) return null;
            switch (match.Groups[2].Value.ToLowerInvariant()) {
                case "g": amount /= 1000; break;
                case "mg": amount /= 1000000; break;
                case "t": amount *= 1000; break;
                case "lb": amount *= .45359237; break;
            }
            return FormatKg(amount);
        }

        static string ModelAgirligi(ModelDoc2 model, bool activeConfiguration)
        {
            if (!activeConfiguration) return "";
            try {
                var properties = model.Extension.CreateMassProperty();
                if (properties == null) return "";
                properties.UseSystemUnits = true;
                return FormatKg(properties.Mass) ?? "";
            }
            catch (COMException) { return ""; }
        }

        static string FormatKg(double kg) =>
            kg > 0 && !double.IsInfinity(kg) ? kg.ToString(kg >= .000000001 ? "0.#########" : "G6", Turkish) : null;

        static string SourceFileNote(string text, ModelDoc2 model, CustomPropertyManager drawingProps)
        {
            string label = text.Trim().TrimEnd(':');
            string value;
            switch (label) {
                case "DOSYAYI SON KAYDEDEN":
                    value = model.get_SummaryInfo((int)swSummInfoField_e.swSumInfoSavedBy);
                    break;
                case "SON KAYIT TARİHİ":
                    value = model.get_SummaryInfo((int)swSummInfoField_e.swSumInfoSaveDate);
                    break;
                case "DOSYA ADI":
                    value = Path.GetFileName(model.GetPathName());
                    break;
                case "DOSYA YOLU":
                    string path = model.GetPathName();
                    drawingProps.Add3("Kaynak Dosya Yolu", (int)swCustomInfoType_e.swCustomInfoText, path,
                        (int)swCustomPropertyAddOption_e.swCustomPropertyDeleteAndAdd);
                    value = path.Length <= 145 ? path : path.Substring(0, 44) + "…" + path.Substring(path.Length - 100);
                    break;
                default: return text;
            }
            return string.IsNullOrWhiteSpace(value) ? text : label + ": " + value.Trim();
        }

        static double[] VisibleOutline(View view, double[] spans)
        {
            var bounds = Outline(view);
            // GetOutline görünümün çevresindeki seçim payını da kapsar.
            // Ölçülebilen eksenlerde modeli kullan, diğer eksenlerde API sınırını koru.
            for (int axis = 0; axis < 2; axis++) {
                double projected = spans[axis] * view.ScaleDecimal;
                double envelope = bounds[axis + 2] - bounds[axis];
                if (projected > 0 && projected <= envelope) {
                    double padding = (envelope - projected) / 2;
                    bounds[axis] += padding;
                    bounds[axis + 2] -= padding;
                }
            }
            return bounds;
        }

        static double[] Outline(View view)
        {
            if (!(view.GetOutline() is double[] outline) || outline.Length < 4 ||
                !(outline[2] > outline[0] && outline[3] > outline[1]))
                throw new IOException("SolidWorks teknik resim görünümünün sınırlarını döndürmedi.");
            return outline;
        }

        internal static (int Numerator, int Denominator) ChooseScale(double fit)
        {
            if (!(fit > 0) || double.IsInfinity(fit)) throw new IOException("Teknik resim ölçeği hesaplanamadı.");
            double bounded = Math.Min(fit, int.MaxValue);
            int denominator = (int)Math.Min(int.MaxValue, Math.Pow(10, Math.Max(0, 1 - Math.Floor(Math.Log10(bounded)))));
            int numerator = (int)Math.Floor(bounded * denominator);
            if ((double)numerator / denominator > fit) numerator--;
            if (numerator < 1) throw new IOException("Teknik resim ölçeği desteklenen aralığın dışında.");
            int a = numerator, b = denominator;
            while (b != 0) { int rest = a % b; a = b; b = rest; }
            return (numerator / a, denominator / a);
        }

        static double[] GetSpans(View view, ModelDoc2 model, string configuration, bool horizontal, bool vertical)
        {
            try { return MeasureView(view, model, configuration, horizontal, vertical); }
            catch (COMException) { return new double[2]; }
        }

        static double[] MeasureView(View view, ModelDoc2 model, string configuration, bool horizontal, bool vertical)
        {
            var spans = new double[2];
            if (!(view.ModelToViewTransform?.ArrayData is double[] matrix) || matrix.Length < 13) return spans;
            var x = new Axis(matrix[0], matrix[3], matrix[6]);
            var y = new Axis(matrix[1], matrix[4], matrix[7]);
            var limits = new[] { new Extents(), new Extents() };
            bool found = false;
            if (model is IPartDoc part) {
                var bodies = view.Bodies as object[];
                if (bodies == null || bodies.Length == 0) {
                    if (configuration != null && model.ConfigurationManager.ActiveConfiguration.Name != configuration) return spans;
                    bodies = (part.GetBodies2((int)swBodyType_e.swSolidBody, true) as object[] ?? Array.Empty<object>())
                        .Concat(part.GetBodies2((int)swBodyType_e.swSheetBody, true) as object[] ?? Array.Empty<object>()).ToArray();
                }
                foreach (var body in (bodies ?? Array.Empty<object>()).OfType<IBody2>()) {
                    if (horizontal) limits[0].Add(body, x, null);
                    if (vertical) limits[1].Add(body, y, null);
                    found = true;
                }
            } else {
                var components = (view.GetVisibleComponents() as object[] ?? Array.Empty<object>()).OfType<Component2>();
                foreach (var component in components) {
                    if (!(component.Transform2?.ArrayData is double[] transform) || transform.Length < 13) return spans;
                    object info;
                    var solid = component.GetBodies3((int)swBodyType_e.swSolidBody, out info) as object[];
                    var surface = component.GetBodies3((int)swBodyType_e.swSheetBody, out info) as object[];
                    var bodies = (solid ?? Array.Empty<object>()).Concat(surface ?? Array.Empty<object>()).OfType<IBody2>();
                    bool componentMeasured = false;
                    foreach (var body in bodies) {
                        if (horizontal) limits[0].Add(body, x, transform);
                        if (vertical) limits[1].Add(body, y, transform);
                        componentMeasured = true;
                    }
                    if (!componentMeasured) return spans;
                    found = true;
                }
            }
            return found ? new[] { limits[0].Span, limits[1].Span } : spans;
        }

        struct Axis
        {
            internal readonly double X, Y, Z;
            internal Axis(double x, double y, double z) { X = x; Y = y; Z = z; }
            internal double Project(double x, double y, double z) => X * x + Y * y + Z * z;
        }

        sealed class Extents
        {
            double low = double.PositiveInfinity, high = double.NegativeInfinity;
            bool invalid;
            internal double Span => !invalid && high > low && high - low < 1e6 ? high - low : 0;

            internal void Add(IBody2 body, Axis world, double[] transform)
            {
                var local = transform == null ? world : new Axis(
                    world.Project(transform[0], transform[1], transform[2]),
                    world.Project(transform[3], transform[4], transform[5]),
                    world.Project(transform[6], transform[7], transform[8]));
                if (!body.GetExtremePoint(local.X, local.Y, local.Z, out double hx, out double hy, out double hz) ||
                    !body.GetExtremePoint(-local.X, -local.Y, -local.Z, out double lx, out double ly, out double lz)) {
                    invalid = true;
                    return;
                }
                double offset = transform == null ? 0 : world.Project(transform[9], transform[10], transform[11]);
                double scale = transform == null ? 1 : transform[12];
                low = Math.Min(low, local.Project(lx, ly, lz) * scale + offset);
                high = Math.Max(high, local.Project(hx, hy, hz) * scale + offset);
            }
        }

        sealed class SheetInk
        {
            readonly ModelDoc2 drawing;
            readonly double sheetScale;
            readonly string layer;
            internal SheetInk(ModelDoc2 drawing, double sheetScale, bool manufacturing = false)
            {
                this.drawing = drawing;
                this.sheetScale = sheetScale;
                if (manufacturing && drawing.GetLayerManager() is LayerMgr layers) {
                    const string name = "Pronom - Imalat Isaretleri";
                    const int navy = 0x4B321A;
                    if (layers.GetLayer(name) == null) layers.AddLayer(name, "Imalat olculeri ve notlar", navy, 0, 0);
                    if (layers.GetLayer(name) is Layer drawingLayer) {
                        drawingLayer.Color = navy;
                        layer = name;
                    }
                }
            }

            internal void Line(double x, double y, double endX, double endY)
            {
                var sketch = drawing.SketchManager;
                bool addToDb = sketch.AddToDB;
                bool displayWhenAdded = sketch.DisplayWhenAdded;
                try {
                    sketch.AddToDB = true;
                    sketch.DisplayWhenAdded = true;
                    // Sayfa eskizi model birimindedir. Not konumları ise doğrudan kağıt koordinatlarıdır.
                    if (!(sketch.CreateLine(x / sheetScale, y / sheetScale, 0, endX / sheetScale, endY / sheetScale, 0) is SketchSegment segment))
                        throw new IOException(FormattableString.Invariant(
                            $"Otomatik ölçü çizgisi eklenemedi ({x:F6}, {y:F6}) → ({endX:F6}, {endY:F6})."));
                    if (layer != null) segment.Layer = layer;
                }
                finally {
                    sketch.DisplayWhenAdded = displayWhenAdded;
                    sketch.AddToDB = addToDb;
                }
            }

            internal void Note(string text, double x, double y, double height, bool centered = false, bool bold = false)
            {
                drawing.ClearSelection2(true);
                if (!(drawing.InsertNote(text) is Note note) || !(note.GetAnnotation() is Annotation annotation) ||
                    !(annotation.GetTextFormat(0) is TextFormat font))
                    throw new IOException("Otomatik teknik resim notu eklenemedi.");
                font.TypeFaceName = "Arial";
                font.CharHeight = height;
                font.Bold = bold;
                annotation.SetTextFormat(0, false, font);
                if (layer != null) annotation.Layer = layer;
                if (centered) note.SetTextJustification((int)swTextJustification_e.swTextJustificationCenter);
                annotation.SetPosition2(x, y, 0);
                drawing.ClearSelection2(true);
            }

            internal bool Dimension(View view, double[] spans, bool horizontal, bool reference = false)
            {
                var box = VisibleOutline(view, spans);
                double span = spans[horizontal ? 0 : 1];
                double visual = span * view.ScaleDecimal;
                double available = horizontal ? box[2] - box[0] : box[3] - box[1];
                if (!(visual > 0) || visual > available + .002) return false;
                double center = horizontal ? (box[0] + box[2]) / 2 : (box[1] + box[3]) / 2;
                double from = center - visual / 2, to = center + visual / 2;
                string size = (span * 1000).ToString("0.###", Turkish) + (reference ? " REF" : "");
                double arrow = Math.Min(.0022, visual / 4);
                if (horizontal) {
                    double y = box[3] + .008;
                    Line(from, box[3], from, y + .002);
                    Line(to, box[3], to, y + .002);
                    Line(from, y, to, y);
                    Line(from, y, from + arrow, y + arrow / 3);
                    Line(from, y, from + arrow, y - arrow / 3);
                    Line(to, y, to - arrow, y + arrow / 3);
                    Line(to, y, to - arrow, y - arrow / 3);
                    Note(size, center, y + .0045, .0025, centered: true);
                } else {
                    double x = box[2] + .008;
                    Line(box[2], from, x + .002, from);
                    Line(box[2], to, x + .002, to);
                    Line(x, from, x, to);
                    Line(x, from, x + arrow / 3, from + arrow);
                    Line(x, from, x - arrow / 3, from + arrow);
                    Line(x, to, x + arrow / 3, to - arrow);
                    Line(x, to, x - arrow / 3, to - arrow);
                    Note(size, x + .0035, center + .0015, .0025);
                }
                return true;
            }
        }
    }
}
