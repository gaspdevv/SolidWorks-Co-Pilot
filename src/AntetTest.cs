using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Threading;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;

internal static class AntetTest
{
    const int ObjectUnavailable = unchecked((int)0x800401E3);
    const int AccessDenied = unchecked((int)0x80070005);
    const int ClassNotRegistered = unchecked((int)0x80040154);
    const int InvalidClassString = unchecked((int)0x800401F3);

    [DllImport("ole32.dll")]
    static extern int CreateBindCtx(uint reserved, out IBindCtx context);

    [STAThread]
    static int Main(string[] args)
    {
        try {
            var assembly = Assembly.LoadFrom(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Pronom.Copilot.Odoo.dll"));
            const BindingFlags internalStatic = BindingFlags.NonPublic | BindingFlags.Static;
            if (args.Length == 1 && args[0] == "--self-test") {
                var scale = assembly.GetType("Pronom.Copilot.Odoo.OtomatikTeknikResim", true).GetMethod("ChooseScale", internalStatic);
                foreach (double fit in new[] { .00042, .001, .014, .048, .24, .51, .99, 1, 1.8, 2, 8, 100, 924.4 }) {
                    var choice = ((int, int))scale.Invoke(null, new object[] { fit });
                    if (choice.Item1 <= 0 || choice.Item2 <= 0 || (double)choice.Item1 / choice.Item2 > fit)
                        throw new InvalidOperationException("Ölçek görünüm alanına sığmıyor.");
                    if ((double)choice.Item1 / choice.Item2 < .90 * fit)
                        throw new InvalidOperationException("Ölçek A4 üzerindeki kullanılabilir alanı yeterince doldurmuyor.");
                }
                Console.WriteLine("AUTOMATIC_DRAWING_SCALE_OK");
                CheckDrawingAccount(assembly, null);
                return 0;
            }

            bool explicitFixture = args.Length == 2 && args[0] == "--manufacturing-spec-fixture";
            bool markedFixture = args.Length == 2 && args[0] == "--manufacturing-marked-fixture";
            bool selectDetail = explicitFixture || (args.Length == 2 && args[0] == "--manufacturing-detail");
            bool editFixture = explicitFixture || markedFixture;
            bool openFixture = selectDetail || editFixture || (args.Length == 2 && args[0] == "--manufacturing-model");
            string progId = "SldWorks.Application." + typeof(ISldWorks).Assembly.GetName().Version.Major;
            var app = openFixture
                ? TryGetActive(progId) ?? (ISldWorks)Activator.CreateInstance(Type.GetTypeFromProgID(progId, true))
                : FindRunningSolidWorks();
            ModelDoc2 model;
            if (openFixture) {
                app.Visible = true;
                string template = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "A4 Teknik Resim.DRWDOT");
                var history = app.VersionHistory(template) as object[];
                Console.WriteLine("SolidWorks " + app.RevisionNumber() + " | Antet: " +
                    (history == null ? "sürüm geçmişi okunamadı" : string.Join(", ", history)));
                int errors = 0, warnings = 0;
                int options = (int)swOpenDocOptions_e.swOpenDocOptions_Silent;
                if (!editFixture) options |= (int)swOpenDocOptions_e.swOpenDocOptions_ReadOnly;
                model = app.OpenDoc6(Path.GetFullPath(args[1]), (int)swDocumentTypes_e.swDocPART, options,
                    "", ref errors, ref warnings) as ModelDoc2;
            } else {
                model = app.ActiveDoc as ModelDoc2;
            }
            if (model == null || (model.GetType() != (int)swDocumentTypes_e.swDocPART &&
                model.GetType() != (int)swDocumentTypes_e.swDocASSEMBLY) ||
                !File.Exists(model.GetPathName()) || model.GetSaveFlag())
                throw new InvalidOperationException("SolidWorks’te kaydedilmiş bir parça veya montaj açın.");
            if (editFixture) {
                if (!Path.GetFullPath(model.GetPathName()).StartsWith(Path.GetTempPath(), StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("İmalat testi yalnızca geçici test kopyasını değiştirebilir.");
                PrepareManufacturingFixture(model, explicitFixture);
                if (explicitFixture) CheckDrawingAccount(assembly, Path.GetDirectoryName(model.GetPathName()));
            }
            if (selectDetail && model is IPartDoc part) {
                var body = (part.GetBodies2((int)swBodyType_e.swSolidBody, true) as object[]).OfType<IBody2>().First();
                var corner = (body.GetEdges() as object[]).OfType<Edge>().Select(edge => edge.GetStartVertex())
                    .OfType<Entity>().First();
                if (!corner.Select4(false, null)) throw new InvalidOperationException("Test köşesi seçilemedi.");
            }

            string folder = Path.GetFullPath(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "..", "..", "Test-PDF"));
            Directory.CreateDirectory(folder);
            string file = Path.Combine(folder, Path.GetFileNameWithoutExtension(model.GetPathName()) + "-" +
                DateTime.Now.ToString("yyyyMMdd-HHmmssfff") + ".pdf");
            var exporter = assembly.GetType("Pronom.Copilot.Odoo.DriveAktarimi", true).GetMethod("ExportDrawing", internalStatic);
            var validator = assembly.GetType("Pronom.Copilot.Odoo.MontajTeknikResim", true).GetMethod("ValidPdf", internalStatic);
            if (openFixture || (args.Length == 1 && args[0] == "--manufacturing")) {
                var generator = assembly.GetType("Pronom.Copilot.Odoo.OtomatikTeknikResim", true).GetMethod("CreateManufacturingDrawing");
                Console.WriteLine(generator.Invoke(null, new object[] { app, model }));
                var draft = (ModelDoc2)app.ActiveDoc;
                if (editFixture) CheckTitleProperties(draft, model, explicitFixture);
                var pdf = assembly.GetType("Pronom.Copilot.Odoo.DriveAktarimi", true).GetMethod("ExportPdf", internalStatic);
                pdf.Invoke(null, new object[] { app, draft, (DrawingDoc)draft, file });
            } else {
                exporter.Invoke(null, new object[] { app, model, null, file, model.ConfigurationManager.ActiveConfiguration.Name });
            }
            if (!(bool)validator.Invoke(null, new object[] { file })) throw new IOException("Geçerli bir PDF oluşmadı.");
            Console.WriteLine("TAMAMLANDI");
            Console.WriteLine(file);
            return 0;
        }
        catch (Exception error) {
            Console.Error.WriteLine((error is TargetInvocationException && error.InnerException != null ? error.InnerException : error).Message);
            return 1;
        }
    }

    static void CheckDrawingAccount(Assembly assembly, string fixtureDirectory)
    {
        const BindingFlags flags = BindingFlags.NonPublic | BindingFlags.Static;
        var settings = assembly.GetType("Pronom.Copilot.Odoo.YayinAyarlari", true);
        var read = settings.GetMethod("CizimHesapAdi", flags, null, new[] { typeof(string) }, null);
        var remember = settings.GetMethod("CizimHesabiniHatirla", flags);
        var server = new Uri("http://localhost:8069/");
        string testRoot = fixtureDirectory ?? Path.GetFullPath(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "..", "..", ".."));
        string directory = Path.Combine(testRoot, "hesap-" + Guid.NewGuid().ToString("N").Substring(0, 8));
        Directory.CreateDirectory(directory);
        string profile = Path.Combine(directory, "ayar.json");
        string cache = Path.Combine(directory, "cizim-hesabi.json");
        string Read() => (string)read.Invoke(null, new object[] { profile });
        void Remember(string login, string name) => remember.Invoke(null, new object[] { profile, server, "test", login, name });
        void SetLogin(string login) => File.WriteAllText(profile,
            "{\"server\":\"http://localhost:8069/\",\"database\":\"test\",\"login\":\"" + login + "\"}");
        try {
            SetLogin("bir");
            Remember("bir", "Deneme Çizeri");
            File.Delete(profile);
            if (Read() != "Deneme Çizeri") throw new IOException("Odoo bağlantısı kaldırılınca çizen adı kayboldu.");
            SetLogin("iki");
            Remember("bir", "Eski Oturum");
            Remember("iki", "");
            if (Read() != "Deneme Çizeri") throw new IOException("Geçersiz oturum çizen adını değiştirdi.");
            Remember("iki", "Yeni Çizer");
            if (Read() != "Yeni Çizer") throw new IOException("Yeni Odoo oturumu çizen adını güncellemedi.");
            if (fixtureDirectory != null)
                settings.GetField("ProfilYolu", flags).SetValue(null, profile);
            Console.WriteLine("DRAWING_ACCOUNT_CACHE_OK");
        }
        finally {
            if (fixtureDirectory == null) {
                File.Delete(profile);
                File.Delete(cache);
                Directory.Delete(directory);
            }
        }
    }

    static void PrepareManufacturingFixture(ModelDoc2 model, bool explicitSpecification)
    {
        if (explicitSpecification) {
            var properties = model.Extension.CustomPropertyManager[""];
            Write("Parça Kodu", "DEN-01");
            Write("Ad", "İmalat bilgisi denemesi");
            Write("Proje", "Ölçü kontrolü");
            Write("İşlem", "Freze denemesi");
            Write("Numune Takımı", "Pilot takım");
            Write("Revizyon", "02");
            Write("Miktar", "4");
            Write("Ağırlık", "700 g");
            Write("Malzeme", "Test malzemesi");
            Write("Stok Kodu", "STK-42");
            Write("Proje Kodu", "PR-42");
            Write("Açıklama", "Test çizimi");
            Write("Kaynak Model", "Test-Kaynak.step");
            Write("Kontrol Ölçüleri", "Kontrol 1 | 24 ±0,05 | 23,95 | 24,05\nKontrol 2 | Ø8 g6 | 7,986 | 7,995\n" +
                "Kontrol 3 | 0,89 | 0,89 | 1,02\nKontrol 4 | 1,80 REF | |\nKontrol 5 | R1 | 0,95 | 1,05");
            Write("İşleme ve Kontrol", "İlk örnek ölçüyü komparatörle kontrol edin.\nKenar ve köşe yüzeylerini karşılaştırın.\n" +
                "Diğer yüzleri kontrol planına göre inceleyin.\nDört örnek parça için sonuçları kaydedin.");

            void Write(string key, string value)
            {
                if (properties.Add3(key, (int)swCustomInfoType_e.swCustomInfoText, value,
                    (int)swCustomPropertyAddOption_e.swCustomPropertyDeleteAndAdd) != 0)
                    throw new IOException("Test alanı yazılamadı: " + key);
            }
        } else {
            string configuration = model.ConfigurationManager.ActiveConfiguration.Name;
            var part = (IPartDoc)model;
            part.SetMaterialPropertyName2(configuration, "", "Sade Karbon Çeliği");
            if (string.IsNullOrWhiteSpace(part.GetMaterialPropertyName2(configuration, out _)))
                part.SetMaterialPropertyName2(configuration, "", "Plain Carbon Steel");
            if (string.IsNullOrWhiteSpace(part.GetMaterialPropertyName2(configuration, out _)))
                throw new IOException("Test modeline SolidWorks malzemesi atanamadı.");
            var custom = model.Extension.CustomPropertyManager[configuration];
            if (custom.Add3("Adet", (int)swCustomInfoType_e.swCustomInfoText, "7",
                (int)swCustomPropertyAddOption_e.swCustomPropertyDeleteAndAdd) != 0)
                throw new IOException("Test konfigürasyonuna adet atanamadı.");
            model.Extension.CustomPropertyManager[""].Add3("Miktar", (int)swCustomInfoType_e.swCustomInfoText, "2",
                (int)swCustomPropertyAddOption_e.swCustomPropertyDeleteAndAdd);
            DisplayDimension Find(Feature feature)
            {
                if (feature.GetFirstDisplayDimension() is DisplayDimension display) return display;
                for (var child = feature.GetFirstSubFeature() as Feature; child != null; child = child.GetNextSubFeature() as Feature) {
                    var found = Find(child);
                    if (found != null) return found;
                }
                return null;
            }
            DisplayDimension item = null;
            for (var feature = model.FirstFeature() as Feature; feature != null && item == null;
                feature = feature.GetNextFeature() as Feature) item = Find(feature);
            if (item == null || !(item.GetDimension2(0) is Dimension dimension))
                throw new IOException("Test modelinde CAD ölçüsü bulunamadı.");
            item.MarkedForDrawing = true;
            dimension.Tolerance.Type = (int)swTolType_e.swTolBILAT;
            if (!dimension.Tolerance.SetValues(-.00005, .00007))
                throw new IOException("Test toleransı atanamadı.");
        }
        int error = 0, warning = 0;
        if (!model.Save3((int)swSaveAsOptions_e.swSaveAsOptions_Silent, ref error, ref warning))
            throw new IOException("Test modeli kaydedilemedi: " + error);
    }

    static void CheckTitleProperties(ModelDoc2 drawing, ModelDoc2 model, bool explicitSpecification)
    {
        var properties = drawing.Extension.CustomPropertyManager[""];
        string Read(string key) {
            properties.Get6(key, false, out _, out var value, out _, out _);
            return value;
        }
        void Equal(string key, string expected) {
            if (Read(key) != expected) throw new IOException("Antet alanı testten geçmedi: " + key + " = " + Read(key));
        }
        Equal("Miktar", explicitSpecification ? "4" : "7");
        Equal("Malzeme", explicitSpecification ? "Test malzemesi" :
            ((IPartDoc)model).GetMaterialPropertyName2(model.ConfigurationManager.ActiveConfiguration.Name, out _));
        if (explicitSpecification) {
            Equal("Ağırlık (kg)", "0,7");
            Equal("Resim No", "DEN-01");
            Equal("Stok Kodu", "STK-42");
            Equal("Proje Kodu", "PR-42");
            Equal("Teknik Resim Açıklaması", "Test çizimi");
        } else {
            var native = model.Extension.CreateMassProperty();
            native.UseSystemUnits = true;
            var tr = System.Globalization.CultureInfo.GetCultureInfo("tr-TR");
            if (!(native.Mass > 0) || !double.TryParse(Read("Ağırlık (kg)"), System.Globalization.NumberStyles.Number,
                tr, out var shown) || Math.Abs(shown - native.Mass) > .000000001)
                throw new IOException("Antetteki ağırlık, modelin kilogram cinsinden kütlesiyle eşleşmedi.");
        }
        Equal("Kaynak Dosya Yolu", model.GetPathName());
        Console.WriteLine("TITLE_BLOCK_MODEL_FIELDS_OK");
    }

    static ISldWorks FindRunningSolidWorks()
    {
        using (var current = Process.GetCurrentProcess()) {
            var windows = Process.GetProcessesByName("SLDWORKS");
            try {
                var processIds = windows.Where(process => process.SessionId == current.SessionId)
                    .Select(process => process.Id).ToArray();
                if (processIds.Length == 0)
                    throw new InvalidOperationException("Bu Windows oturumunda açık SolidWorks bulunamadı.");
                if (processIds.Length > 1)
                    throw new InvalidOperationException("Birden fazla SolidWorks açık. Test edilecek modeli tek bir SolidWorks oturumunda açık bırakın.");

                var timeout = Stopwatch.StartNew();
                int apiVersion = typeof(ISldWorks).Assembly.GetName().Version.Major;
                while (timeout.Elapsed < TimeSpan.FromSeconds(5)) {
                    var app = FindByProcessId(processIds[0])
                        ?? TryGetActive("SldWorks.Application." + apiVersion)
                        ?? TryGetActive("SldWorks.Application");
                    if (app != null) return app;
                    Thread.Sleep(250);
                }
                throw new InvalidOperationException(
                    "Açık SolidWorks bulundu ancak otomasyon bağlantısı alınamadı. SolidWorks ve PDF_TEST.cmd dosyasını aynı Windows kullanıcısıyla ve aynı yetki düzeyinde açın.");
            }
            finally {
                foreach (var process in windows) process.Dispose();
            }
        }
    }

    static ISldWorks TryGetActive(string progId)
    {
        try { return Marshal.GetActiveObject(progId) as ISldWorks; }
        catch (COMException error) when (error.ErrorCode == ObjectUnavailable || error.ErrorCode == AccessDenied
            || error.ErrorCode == ClassNotRegistered || error.ErrorCode == InvalidClassString) { return null; }
        catch (UnauthorizedAccessException) { return null; }
    }

    static ISldWorks FindByProcessId(int processId)
    {
        IBindCtx context = null;
        IRunningObjectTable table = null;
        IEnumMoniker entries = null;
        try {
            Marshal.ThrowExceptionForHR(CreateBindCtx(0, out context));
            context.GetRunningObjectTable(out table);
            table.EnumRunning(out entries);
            string expected = "SolidWorks_PID_" + processId;
            var buffer = new IMoniker[1];
            while (entries.Next(1, buffer, IntPtr.Zero) == 0) {
                var entry = buffer[0];
                try {
                    entry.GetDisplayName(context, null, out string name);
                    if (string.Equals(name?.TrimStart('!'), expected, StringComparison.OrdinalIgnoreCase) &&
                        table.GetObject(entry, out object running) == 0)
                        return running as ISldWorks;
                }
                catch (COMException) { /* A ROT entry can disappear before it is read. */ }
                catch (UnauthorizedAccessException) { /* Unrelated elevated ROT entries are inaccessible. */ }
                finally { Marshal.ReleaseComObject(entry); }
            }
            return null;
        }
        finally {
            if (entries != null) Marshal.ReleaseComObject(entries);
            if (table != null) Marshal.ReleaseComObject(table);
            if (context != null) Marshal.ReleaseComObject(context);
        }
    }
}
