using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using EsmTspiot.Shared.Models;
using EsmTspiot.Shared.Services;

namespace EsmTspiot.WinForms.Shared
{
    internal static class LmCatalogInstallPlan
    {
        private const string AdditionalKeyPrefix = "00000001";

        internal static bool IsAdditionalKey(string value)
        {
            int number;
            return value != null && value.Length == 10 &&
                value.StartsWith(AdditionalKeyPrefix, StringComparison.Ordinal) &&
                int.TryParse(value.Substring(8), NumberStyles.None, CultureInfo.InvariantCulture, out number) &&
                number >= 1 && number <= LocalModuleMsiIdentity.MaximumCloneOrdinal;
        }

        internal static LocalModuleMsiPlan Build(LocalModuleMsiOperatorInventorySnapshot inventory,
            string inn, string volume, IEnumerable<int> knownLocalApiPorts, Func<string, bool> serviceExists)
        {
            if (!LmCatalog.IsRealInn(inn)) throw new ArgumentException("Для установки требуется ИНН кассы.");
            var ports = new HashSet<int>(knownLocalApiPorts);
            if (inventory.BaseInventory.IsInstalled)
            {
                ports.Add(inventory.BaseInventory.ApiPort);
                ports.Add(inventory.BaseInventory.DatabasePort);
            }
            foreach (TcpListenerSnapshotItem listener in inventory.Listeners) ports.Add(listener.Port);
            foreach (LocalModuleMsiInventoryItem item in inventory.Items)
            {
                ports.Add(item.ApiPort);
                ports.Add(item.DatabasePort);
            }

            var plan = new LocalModuleMsiPlan();
            for (int ordinal = 0; ordinal <= LocalModuleMsiIdentity.MaximumCloneOrdinal; ordinal++)
            {
                string key = ordinal == 0 ? inn : AdditionalKeyPrefix + ordinal.ToString("00", CultureInfo.InvariantCulture);
                if (ordinal == 0 && inventory.BaseInventory.IsInstalled) continue;
                if (inventory.Items.Any(item => item.Inn == key || item.CloneOrdinal == ordinal)) continue;
                int apiPort = ordinal == 0 ? inventory.BaseInventory.ApiPort : LocalModuleMsiIdentity.ApiPortForClone(ordinal);
                int databasePort = ordinal == 0 ? inventory.BaseInventory.DatabasePort : LocalModuleMsiIdentity.DatabasePortForClone(ordinal);
                if (ports.Contains(apiPort) || ports.Contains(databasePort)) continue;
                if (serviceExists(LocalModuleMsiIdentity.ApiServiceName(ordinal)) ||
                    serviceExists(LocalModuleMsiIdentity.DatabaseServiceName(ordinal))) continue;
                plan.Assignments.Add(new LocalModuleMsiAssignment
                {
                    Inn = key,
                    CloneOrdinal = ordinal,
                    ApiPort = apiPort,
                    DatabasePort = databasePort,
                    InstallVolumeRoot = volume
                });
                return plan;
            }
            throw new InvalidOperationException("Для нового ЛМ нет свободной пары служб и портов.");
        }
    }
}
