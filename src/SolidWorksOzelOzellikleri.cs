using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;

namespace Pronom.Copilot.Odoo
{
    internal sealed class SolidWorksOzelOzellikleri
    {
        readonly string activeConfiguration;
        readonly List<Dictionary<string, string>> rows = new List<Dictionary<string, string>>();
        static readonly StringComparer TurkishNames = StringComparer.Create(CultureInfo.GetCultureInfo("tr-TR"), true);

        SolidWorksOzelOzellikleri(ModelDoc2 model)
        {
            activeConfiguration = model.ConfigurationManager.ActiveConfiguration?.Name ?? "";
            var extension = model.Extension;
            ReadScope(extension.CustomPropertyManager[""], "");
            if (model.GetConfigurationNames() is Array configurations)
                foreach (string configuration in configurations)
                    ReadScope(extension.CustomPropertyManager[configuration], configuration);
        }

        internal static SolidWorksOzelOzellikleri Read(ModelDoc2 model) => new SolidWorksOzelOzellikleri(model);

        void ReadScope(CustomPropertyManager manager, string configuration)
        {
            if (manager == null)
                throw new IOException("SolidWorks özel özellikleri okunamadı: " + configuration);
            if (!(manager.GetNames() is Array names))
                return;
            // Inactive configurations can supply cached values without being activated.
            bool useCached = configuration.Length != 0 && configuration != activeConfiguration;
            foreach (string name in names)
            {
                int result = manager.Get6(name, useCached, out var expression, out var value, out _, out _);
                if (result == (int)swCustomInfoGetResult_e.swCustomInfoGetResult_NotPresent)
                    throw new IOException("SolidWorks özel özelliği okunamadı: " + name);
                rows.Add(new Dictionary<string, string>
                {
                    ["configuration"] = configuration,
                    ["name"] = name,
                    ["expression"] = expression ?? "",
                    ["value"] = value ?? ""
                });
            }
        }

        internal string Value(params string[] names)
        {
            foreach (string scope in new[] { activeConfiguration, "" })
                foreach (string name in names)
                    foreach (var row in rows)
                        if (row["configuration"] == scope &&
                            (StringComparer.OrdinalIgnoreCase.Equals(row["name"], name) || TurkishNames.Equals(row["name"], name)))
                        {
                            string value = row["value"];
                            if (!string.IsNullOrWhiteSpace(value))
                                return value.Trim();
                        }
            return "";
        }

        internal Dictionary<string, object> Payload => new Dictionary<string, object>
        {
            ["active_configuration"] = activeConfiguration,
            ["rows"] = rows
        };

        internal void AddToPublication(Dictionary<string, object> payload, Dictionary<string, object> preflight,
            string checkedBy, string approvedBy)
        {
            if (!preflight.TryGetValue("cad_properties_supported", out var supported) || !Convert.ToBoolean(supported))
                throw new OdooHatasi("SolidWorks özel özelliklerini aktarmak için Odoo sunucu modülünü güncelleyin.");
            if (!preflight.TryGetValue("publication_roles_supported", out var rolesSupported) || !Convert.ToBoolean(rolesSupported))
                throw new OdooHatasi("Çizen, kontrol eden ve onaylayan bilgileri için Odoo sunucu güncellemesini kurun.");
            var snapshot = Payload;
            snapshot["publication_roles"] = new Dictionary<string, string>
            {
                ["checked_by"] = checkedBy.Trim(),
                ["approved_by"] = approvedBy.Trim()
            };
            payload["cad_properties"] = snapshot;
        }
    }
}
