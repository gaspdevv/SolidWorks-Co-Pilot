using System;
using System.Globalization;
using System.IO;
using System.Linq;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;
using Environment = System.Environment;

namespace Pronom.Copilot.Odoo
{
    public static class SolidWorksTemplates
    {
        internal const string AutomaticDrawingTemplateName = "A4 Teknik Resim.DRWDOT";

        public static string FindPart(ISldWorks app) => Find(
            app, swDocumentTypes_e.swDocPART, swUserPreferenceStringValue_e.swDefaultTemplatePart, ".prtdot");

        public static string FindDrawing(ISldWorks app) => Find(
            app, swDocumentTypes_e.swDocDRAWING, swUserPreferenceStringValue_e.swDefaultTemplateDrawing, ".drwdot");

        internal static string RequireAutomaticDrawing(ISldWorks app)
        {
            string packaged = Path.Combine(Path.GetDirectoryName(typeof(SolidWorksTemplates).Assembly.Location),
                AutomaticDrawingTemplateName);
            // The 2020 package contains a verified native template. An earlier Windows
            // preference can still point to the same name saved by a newer SolidWorks.
            if (app.RevisionNumber().StartsWith("28.", StringComparison.Ordinal) && File.Exists(packaged))
                return packaged;

            string configured = app.GetUserPreferenceStringValue((int)swUserPreferenceStringValue_e.swDefaultTemplateDrawing);
            if (File.Exists(configured) && string.Equals(Path.GetFileName(configured), AutomaticDrawingTemplateName,
                StringComparison.OrdinalIgnoreCase)) return configured;

            if (File.Exists(packaged)) return packaged;

            string sibling = Path.Combine(Path.GetDirectoryName(configured ?? "") ?? "", AutomaticDrawingTemplateName);
            if (Path.IsPathRooted(sibling) && File.Exists(sibling)) return sibling;

            throw new IOException("Otomatik PDF için A4 Teknik Resim.DRWDOT özel anteti bulunamadı. " +
                "Şablonu Co-Pilot eklenti klasörüne ekleyin veya SolidWorks varsayılan teknik resim şablonu olarak seçin.");
        }

        public static string RequireDrawing(ISldWorks app)
        {
            string template = FindDrawing(app);
            if (string.IsNullOrWhiteSpace(template))
                throw new InvalidOperationException(
                    "Teknik resim şablonu bulunamadı. SolidWorks > Araçlar > Seçenekler > Varsayılan Şablonlar bölümünden bir DRWDOT dosyası seçin.");
            return template;
        }

        static string Find(ISldWorks app, swDocumentTypes_e kind, swUserPreferenceStringValue_e preference, string extension)
        {
            string configured = app.GetUserPreferenceStringValue((int)preference);
            if (File.Exists(configured))
                return configured;

            string template = app.GetDocumentTemplate((int)kind, "", (int)swDwgPaperSizes_e.swDwgPaperA4size, 0, 0);
            if (File.Exists(template))
                return template;

            return FindInstalled(
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "SOLIDWORKS"),
                app.RevisionNumber(), extension);
        }

        internal static string FindInstalled(string root, string revision, string extension)
        {
            string majorText = (revision ?? "").Split('.')[0];
            if (!int.TryParse(majorText, NumberStyles.None, CultureInfo.InvariantCulture, out int major) ||
                major < 20 || major > 100 || !Directory.Exists(root))
                return "";

            string currentYear = (1992 + major).ToString(CultureInfo.InvariantCulture);
            try
            {
                return Directory.EnumerateDirectories(root, "SOLIDWORKS " + currentYear + "*")
                    .OrderBy(path => path, StringComparer.OrdinalIgnoreCase)
                    .SelectMany(path => Directory.EnumerateFiles(path, "*" + extension, SearchOption.AllDirectories))
                    .OrderBy(path => path, StringComparer.OrdinalIgnoreCase)
                    .FirstOrDefault() ?? "";
            }
            catch (IOException) { return ""; }
            catch (UnauthorizedAccessException) { return ""; }
        }
    }
}
