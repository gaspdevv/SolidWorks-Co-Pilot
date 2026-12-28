using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace Pronom.Copilot.Odoo
{
    public static class YayinAyarlari
    {
        public static readonly string VarsayilanSunucu = Environment.GetEnvironmentVariable("COPILOT_ODOO_URL") ?? "http://127.0.0.1:8069";
        internal static readonly string VarsayilanVeritabani = Environment.GetEnvironmentVariable("COPILOT_ODOO_DB") ?? "odoo";
        static readonly string OncekiSunucu = "http://localhost:8069/";
        internal static readonly string ProfilYolu = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Pronom", "CoPilotOdoo", "ayar.json");
        static readonly object CizimHesabiKilidi = new object();

        internal static string CizimHesapAdi(string profilYolu)
        {
            try
            {
                return Oku(CizimHesabiYolu(profilYolu)).TryGetValue("name", out var name) ? name : "";
            }
            catch (Exception error) when (ProfilHatasi(error)) { return ""; }
        }

        internal static string CizimHesapAdi()
        {
            string name = CizimHesapAdi(ProfilYolu);
            if (!string.IsNullOrWhiteSpace(name)) return name;

            // Eski kurulumda kaydedilmiş bir hesap varsa ilk çizimde bir kez doğrulamayı dene.
            try
            {
                var saved = Oku(ProfilYolu);
                var server = YayinKurallari.Sunucu(saved["server"]);
                string database = saved["database"], login = saved["login"];
                string password = ReadPassword(saved["protectedPassword"], saved["server"], database, login);
                using (var client = new OdooIstemcisi(server, TimeSpan.FromSeconds(2)))
                {
                    client.Giris(database, login, password).GetAwaiter().GetResult();
                    return CizimHesapAdi(ProfilYolu);
                }
            }
            catch (Exception error) when (ProfilHatasi(error) || error is CryptographicException ||
                error is KeyNotFoundException || error is FormatException || error is OdooHatasi ||
                error is HttpRequestException || error is TaskCanceledException) { return ""; }
        }

        internal static void CizimHesabiniHatirla(string profilYolu, Uri server, string database, string login, string name)
        {
            if (string.IsNullOrWhiteSpace(name)) return;
            lock (CizimHesabiKilidi)
            {
                try
                {
                    var saved = Oku(profilYolu);
                    if (!saved.TryGetValue("server", out var currentServer) || YayinKurallari.Sunucu(currentServer) != server ||
                        !saved.TryGetValue("database", out var currentDatabase) || currentDatabase != database ||
                        !saved.TryGetValue("login", out var currentLogin) || currentLogin != login)
                        return;
                    string currentName = CizimHesapAdi(profilYolu);
                    if (currentName != name)
                        Yaz(CizimHesabiYolu(profilYolu), new Dictionary<string, string> { ["name"] = name });
                }
                catch (Exception error) when (ProfilHatasi(error) || error is OdooHatasi) {
                    System.Diagnostics.Trace.TraceWarning("Teknik resim için Odoo hesap adı saklanamadı: " + error.GetType().Name);
                }
            }
        }

        static string CizimHesabiYolu(string profilYolu) =>
            Path.Combine(Path.GetDirectoryName(profilYolu), "cizim-hesabi.json");

        static bool ProfilHatasi(Exception error) => error is IOException || error is UnauthorizedAccessException ||
            error is ArgumentException || error is InvalidOperationException;

        public static string YayinSunucusunuGuncelle(string path)
        {
            if (!File.Exists(path))
            {
                Yaz(path, new Dictionary<string, string>
                {
                    ["server"] = VarsayilanSunucu,
                    ["database"] = VarsayilanVeritabani,
                    ["login"] = "",
                    ["folder"] = ""
                });
                return "new";
            }

            var saved = Oku(path);
            if (!saved.TryGetValue("server", out var oldServer) ||
                !Uri.TryCreate(oldServer?.Trim(), UriKind.Absolute, out var address) ||
                address.AbsoluteUri != OncekiSunucu)
                return "preserved";

            bool signInRequired = false;
            if (saved.TryGetValue("protectedPassword", out var encrypted) &&
                !string.IsNullOrWhiteSpace(encrypted))
            {
                byte[] clear = null;
                try
                {
                    var database = saved["database"];
                    var login = saved["login"];
                    clear = ProtectedData.Unprotect(
                        Convert.FromBase64String(encrypted), Scope(oldServer, database, login),
                        DataProtectionScope.CurrentUser);
                    saved["protectedPassword"] = Convert.ToBase64String(
                        ProtectedData.Protect(clear, Scope(VarsayilanSunucu, database, login),
                            DataProtectionScope.CurrentUser));
                }
                catch (Exception error) when (error is CryptographicException ||
                    error is FormatException || error is KeyNotFoundException)
                {
                    saved.Remove("protectedPassword");
                    signInRequired = true;
                }
                finally
                {
                    if (clear != null) Array.Clear(clear, 0, clear.Length);
                }
            }
            saved["server"] = VarsayilanSunucu;
            Yaz(path, saved, path + ".onceki-" + Guid.NewGuid().ToString("N") + ".json");
            return signInRequired ? "signin" : "migrated";
        }

        internal static Dictionary<string, string> Oku(string path)
        {
            return new JavaScriptSerializer().Deserialize<Dictionary<string, string>>(
                File.ReadAllText(path, Encoding.UTF8)) ?? throw new IOException("Odoo bağlantı profili okunamadı.");
        }

        static byte[] Scope(string server, string database, string login)
        {
            return Encoding.UTF8.GetBytes(YayinKurallari.Sunucu(server).AbsoluteUri + "\n" + database + "\n" + login);
        }

        public static string ProtectPassword(string password, string server, string database, string login)
        {
            byte[] clear = Encoding.UTF8.GetBytes(password);
            try
            {
                return Convert.ToBase64String(ProtectedData.Protect(clear, Scope(server, database, login), DataProtectionScope.CurrentUser));
            }
            finally { Array.Clear(clear, 0, clear.Length); }
        }

        public static string ReadPassword(string protectedPassword, string server, string database, string login)
        {
            byte[] clear = ProtectedData.Unprotect(Convert.FromBase64String(protectedPassword), Scope(server, database, login), DataProtectionScope.CurrentUser);
            try { return Encoding.UTF8.GetString(clear); }
            finally { Array.Clear(clear, 0, clear.Length); }
        }

        public static void Save(string path, string server, string database, string login, string folder, string password)
        {
            var values = new Dictionary<string, string>
            {
                ["server"] = server,
                ["database"] = database,
                ["login"] = login,
                ["folder"] = folder,
                ["protectedPassword"] = ProtectPassword(password, server, database, login)
            };
            lock (CizimHesabiKilidi) Yaz(path, values);
        }

        static void Yaz(string path, Dictionary<string, string> values, string backup = null)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.WriteAllText(temporary, new JavaScriptSerializer().Serialize(values), Encoding.UTF8);
                if (File.Exists(path)) File.Replace(temporary, path, backup);
                else File.Move(temporary, path);
            }
            finally { File.Delete(temporary); }
        }
    }
}
