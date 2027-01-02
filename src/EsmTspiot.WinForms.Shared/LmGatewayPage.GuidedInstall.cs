using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using EsmTspiot.Shared.Logging;
using EsmTspiot.Shared.Models;
using EsmTspiot.Shared.Services;

namespace EsmTspiot.WinForms.Shared
{
    public sealed partial class LmGatewayPage
    {
        private async Task<string> InstallGuidedModuleAsync(LmGatewayKkt kkt,
            IEnumerable<LmCatalogEntry> known, CancellationToken cancellation, bool automatic = false)
        {
            TraceEnvironmentOnce();
            IWin32Window owner = (IWin32Window)FindForm() ?? this;
            string[] addresses = known.Where(item => !string.IsNullOrEmpty(item.Endpoint))
                .Select(item => item.Endpoint).Distinct(StringComparer.Ordinal).ToArray();
            LocalModuleMsiOperatorInventorySnapshot inventory;
            LocalModuleMsiPlan plan;
            string systemVolume = LocalModuleInstallRootPolicy.GetSystemVolumeRoot();
            string selectedVolume = automatic ? systemVolume : SelectGuidedInstallVolume(owner, systemVolume);
            if (selectedVolume == null)
            {
                TraceDecision("Установка ЛМ отменена оператором: " + TraceKktCom(kkt) +
                    " · диск установки не выбран.");
                return null;
            }
            selectedVolume = LocalModuleInstallRootPolicy.ResolveVolumeRoot(selectedVolume, systemVolume);

            cancellation.ThrowIfCancellationRequested();
            plan = ReadGuidedInstallPlan(kkt.KktInn, selectedVolume, addresses, out inventory);
            LocalModuleMsiAssignment module = plan.Assignments[0];
            string endpoint = LocalModuleTargetAddress.Key(LocalModuleTargetAddress.Local, module.ApiPort);
            TraceDecision("Установка ЛМ: старт; " + TraceKktCom(kkt) +
                " · " + TraceMsiSelection() +
                " · ЛМ " + endpoint + " (порт БД " + module.DatabasePort +
                ", клон " + module.CloneOrdinal + ", диск " + selectedVolume + ")" +
                " · режим " + (automatic ? "автоматический" : "ручной") + ".");
            RequireGuidedInstallSpace(module, systemVolume);
            if (automatic ? !RequireLocalModuleInstaller(owner) : !ConfirmLocalModuleInstallerForInstallation(owner,
                "Новый ЛМ ЧЗ для ККТ " + kkt.KktSerial + " (ИНН " + kkt.KktInn + ")." + Environment.NewLine +
                "Адрес API  " + endpoint + Environment.NewLine +
                "Порт базы  " + module.DatabasePort + Environment.NewLine +
                "Диск установки  " + selectedVolume + Environment.NewLine +
                "Для локальной кассы открывать порт в брандмауэре не требуется."))
            {
                TraceDecision("Установка ЛМ не запущена: " + TraceKktCom(kkt) +
                    " · MSI не подтверждён оператором.");
                return null;
            }

            cancellation.ThrowIfCancellationRequested();
            OfferProgramDataAclRepair();
            plan = ReadGuidedInstallPlan(kkt.KktInn, selectedVolume, addresses, out inventory);
            LocalModuleMsiAssignment confirmed = plan.Assignments[0];
            if (confirmed.CloneOrdinal != module.CloneOrdinal || confirmed.ApiPort != module.ApiPort ||
                confirmed.DatabasePort != module.DatabasePort || confirmed.Inn != module.Inn)
                throw new InvalidOperationException("Состав служб или занятость портов изменились. Подтвердите новый план установки.");
            RequireGuidedInstallSpace(confirmed, systemVolume);

            LmServiceProvisioningBatchRequest request = CreateMsiEnsureRequest(plan, inventory, true);
            _statusLabel.Text = "Установка нового ЛМ ЧЗ; " + ElevationHint() + "…";
            LmServiceProvisioningBatchResult result = await WithHeartbeatAsync("ЛМ ЧЗ",
                _localModuleMsiProvisioner.RunEnsureAsync(request, cancellation));
            LocalModuleMsiProvisioningItemResult installed = result.LocalModuleMsiItems.SingleOrDefault();
            if (installed == null)
            {
                TraceDecision("Установка ЛМ: " + TraceKktCom(kkt) + " · ЛМ " + endpoint +
                    " · помощник не вернул результат.");
                throw new InvalidOperationException("Помощник не вернул результат установки ЛМ ЧЗ.");
            }
            if (installed.Status == LmServiceProvisioningStatus.Cancelled)
            {
                TraceDecision("Установка ЛМ отменена: " + TraceKktCom(kkt) + " · ЛМ " + endpoint + ".");
                return null;
            }
            string message = SensitiveDataMasker.Mask(installed.Message ?? string.Empty);
            TraceDecision("Установка ЛМ: итог; " + TraceKktCom(kkt) + " · ЛМ " + endpoint +
                " · статус " + installed.Status + " · " + message);
            Log("ККТ " + kkt.KktSerial + " · ЛМ " + endpoint + " · " + message + Environment.NewLine);
            if (installed.Status != LmServiceProvisioningStatus.Succeeded ||
                installed.Inn != confirmed.Inn || installed.CloneOrdinal != confirmed.CloneOrdinal ||
                installed.ApiPort != confirmed.ApiPort)
                throw new InvalidOperationException("Установка ЛМ не подтверждена. " + message);
            return endpoint;
        }

        private LocalModuleMsiPlan ReadGuidedInstallPlan(string inn, string volume, string[] knownAddresses,
            out LocalModuleMsiOperatorInventorySnapshot inventory)
        {
            inventory = CreateLocalModuleInventoryReader().Read();
            var endpoints = ReadRemoteLocalModulesStrict().Values.Concat(knownAddresses).Distinct()
                .Select((address, index) => new { Address = address, Index = index })
                .ToDictionary(item => item.Index.ToString(), item => item.Address);
            var services = new ReadOnlyWindowsServiceReader();
            return LmCatalogInstallPlan.Build(inventory, inn, volume, ReservedExistingLocalApiPorts(endpoints),
                name => services.Query(name) != null);
        }

        private static void RequireGuidedInstallSpace(LocalModuleMsiAssignment module, string systemVolume)
        {
            long freeOnSystem = new DriveInfo(systemVolume).AvailableFreeSpace;
            bool sameVolume = string.Equals(module.InstallVolumeRoot, systemVolume, StringComparison.OrdinalIgnoreCase);
            long freeOnInstall = sameVolume ? freeOnSystem : new DriveInfo(module.InstallVolumeRoot).AvailableFreeSpace;
            string shortage = GuidedSpaceShortage(module.InstallVolumeRoot, systemVolume, freeOnInstall, freeOnSystem);
            if (shortage.Length > 0) throw new InvalidOperationException(shortage);
        }

        internal static string GuidedSpaceShortage(string install, string system, long freeInstall, long freeSystem)
        {
            var space = LocalModuleDiskSpacePolicy.Evaluate(1, 1, freeInstall, freeSystem);
            if (string.Equals(install, system, StringComparison.OrdinalIgnoreCase))
                return VolumeShortage(system, freeSystem, space.InstallVolumeRequiredBytes + space.SystemVolumeRequiredBytes);
            return (VolumeShortage(install, freeInstall, space.InstallVolumeRequiredBytes) + " " +
                VolumeShortage(system, freeSystem, space.SystemVolumeRequiredBytes)).Trim();
        }

        private static string VolumeShortage(string volume, long free, long required)
        {
            if (free >= required) return "";
            const long mib = 1024L * 1024L;
            return volume + " не хватает " + ((required - free + mib - 1) / mib) +
                " МиБ. Свободно " + (free / mib) + " из требуемых " + (required / mib) + " МиБ.";
        }

        private static string SelectGuidedInstallVolume(IWin32Window owner, string systemVolume)
        {
            using (var dialog = new Form
            {
                Text = "Диск для нового ЛМ ЧЗ",
                Icon = OperatorTheme.AppIcon,
                StartPosition = FormStartPosition.CenterParent,
                FormBorderStyle = FormBorderStyle.FixedDialog,
                ClientSize = new Size(350, 108),
                MaximizeBox = false,
                MinimizeBox = false,
                ShowInTaskbar = false
            })
            {
                var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, Padding = new Padding(10) };
                var disks = new ComboBox
                {
                    DropDownStyle = ComboBoxStyle.DropDownList,
                    Dock = DockStyle.Top,
                    AccessibleName = "Диск установки"
                };
                foreach (DriveInfo disk in DriveInfo.GetDrives())
                    if (disk.DriveType == DriveType.Fixed && disk.IsReady) disks.Items.Add(disk.Name);
                disks.SelectedItem = systemVolume;
                if (disks.SelectedIndex < 0 && disks.Items.Count > 0) disks.SelectedIndex = 0;
                var next = new Button { Text = "Далее", DialogResult = DialogResult.OK, Enabled = disks.SelectedIndex >= 0 };
                var cancel = new Button { Text = "Отмена", DialogResult = DialogResult.Cancel };
                var buttons = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.RightToLeft };
                buttons.Controls.Add(cancel);
                buttons.Controls.Add(next);
                layout.Controls.Add(new Label { Text = "Выберите локальный диск установки.", AutoSize = true });
                layout.Controls.Add(disks);
                layout.Controls.Add(buttons);
                dialog.AcceptButton = next;
                dialog.CancelButton = cancel;
                dialog.Controls.Add(layout);
                return dialog.ShowDialog(owner) == DialogResult.OK ? disks.SelectedItem as string : null;
            }
        }
    }
}
