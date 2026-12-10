using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Security.Principal;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using EsmTspiot.Shared.Logging;
using EsmTspiot.Shared.Models;
using EsmTspiot.Shared.Services;

namespace EsmTspiot.WinForms.Shared
{
    internal sealed class FullAutomaticLocalSetupOutcome
    {
        internal FullAutomaticLocalSetupOutcome()
        {
            LocalModuleLines = new List<string>();
            EsmLines = new List<string>();
            IncompleteReason = string.Empty;
            KktStates = new Dictionary<string, string>(StringComparer.Ordinal);
            FailedSerials = new List<string>();
            RemoteModuleInns = new HashSet<string>(StringComparer.Ordinal);
        }

        internal DirectControllerSetupOutcome Controllers { get; set; }
        internal bool FmuApiMode { get; set; }
        internal int EsmVerifiedCount { get; set; }
        internal int EsmLocalModulePendingCount { get; set; }
        internal int EsmAttentionCount { get; set; }
        internal bool Complete { get; set; }
        internal bool Cancelled { get; set; }
        internal bool InstallerDeferred { get; set; }
        internal string IncompleteReason { get; set; }
        internal IList<string> LocalModuleLines { get; private set; }
        internal IList<string> EsmLines { get; private set; }
        internal IDictionary<string, string> KktStates { get; private set; }
        internal IList<string> FailedSerials { get; private set; }
        internal ISet<string> RemoteModuleInns { get; private set; }

        internal void RecordKktStates(IList<LmGatewayKkt> kkts,
            IDictionary<string, LocalModuleMsiProvisioningItemResult> modules,
            IDictionary<string, LmGatewayBindingStatus> bindings)
        {
            KktStates.Clear();
            FailedSerials.Clear();
            foreach (LmGatewayKkt kkt in kkts)
            {
                string state;
                bool failed = false;
                LocalModuleMsiProvisioningItemResult module;
                LmGatewayBindingStatus binding;
                if (modules.TryGetValue(kkt.KktInn, out module) && module.Status != LmServiceProvisioningStatus.Succeeded)
                {
                    if (module.Status == LmServiceProvisioningStatus.Cancelled)
                        state = "Установка ЛМ отложена";
                    else if (module.RebootRequired)
                        state = "Установлен, требуется перезагрузка";
                    else
                        state = string.IsNullOrWhiteSpace(module.Message)
                            ? "Установка ЛМ не подтверждена" : SensitiveDataMasker.Mask(module.Message);
                    failed = module.Status != LmServiceProvisioningStatus.Cancelled;
                }
                else if (FmuApiMode)
                    state = RemoteModuleInns.Contains(kkt.KktInn) ? "Адрес готового ЛМ учтён; контроллеры пропущены"
                        : module != null && module.Status == LmServiceProvisioningStatus.Succeeded
                            ? "ЛМ подготовлен; контроллеры пропущены" : Cancelled ? "Состояние ЛМ не подтверждено" : "Подготовка ЛМ не запускалась";
                else if (bindings.TryGetValue(kkt.KktSerial, out binding))
                {
                    bool accepted = binding == LmGatewayBindingStatus.BindingAccepted ||
                        binding == LmGatewayBindingStatus.BindingObserved || binding == LmGatewayBindingStatus.BindingVerified;
                    state = accepted ? "Параметры применены" : binding == LmGatewayBindingStatus.RequiresAttention
                        ? "Применение привязки не подтверждено" : binding == LmGatewayBindingStatus.Cancelled
                            ? "Привязка не запускалась" : "Привязка не применена";
                    failed = !accepted && binding != LmGatewayBindingStatus.Cancelled;
                }
                else if (Controllers == null) state = module != null && module.Status == LmServiceProvisioningStatus.Succeeded
                    ? "ЛМ установлен; контроллеры не настраивались"
                    : Cancelled ? "Остановлено; состояние компонентов не подтверждено" : "Контроллеры не настраивались";
                else if (Controllers.ReadyAssignments.ContainsKey(kkt.KktSerial))
                    state = "Контроллер настроен; привязка не выполнена";
                else
                {
                    state = "Контроллер не настроен";
                    failed = Controllers.FailedSerials.Contains(kkt.KktSerial);
                }
                KktStates[kkt.KktSerial] = state;
                if (failed) FailedSerials.Add(kkt.KktSerial);
            }
        }

        internal string FormatSummary()
        {
            StringBuilder text = new StringBuilder();
            if (Cancelled) text.Append("Операция остановлена. Подтверждённые результаты сохранены. ");
            if (FmuApiMode) text.Append("Подготовка FMU-API. ");
            if (FmuApiMode)
            {
                text.Append("Контроллеры, привязка и проверка привязки ЕСМ " +
                    "не применяются. Установка и настройка FMU-API, " +
                    "инициализация ЛМ выполняются отдельно.");
            }
            else
            {
                text.Append((Controllers == null
                        ? "контроллеры не запускались."
                        : Controllers.FormatSummary()) +
                    " Готовность ЛМ по ЕСМ не проверялась; " +
                    "диагностика доступна отдельной кнопкой.");
            }
            if (!Complete && !string.IsNullOrEmpty(IncompleteReason))
                text.Append((FmuApiMode
                        ? " Подготовка не завершена: "
                        : " Настройка не завершена: ") + IncompleteReason + ".");
            for (int index = 0; index < LocalModuleLines.Count; index++)
                text.Append("\r\n" + LocalModuleLines[index]);
            for (int index = 0; index < EsmLines.Count; index++)
                text.Append("\r\n" + EsmLines[index]);
            return text.ToString();
        }
    }

    public sealed partial class LmGatewayPage
    {
        private readonly Dictionary<string, LocalModuleMsiProvisioningItemResult> _lastMsiItemResults =
            new Dictionary<string, LocalModuleMsiProvisioningItemResult>(StringComparer.Ordinal);
        private bool HasOwnedComponentsForRemoval()
        {
            return (_localModuleMsiInventory != null &&
                    _localModuleMsiInventory.Items.Count > 0) ||
                _appliedLmTargets.Count > 0;
        }

        private async Task ConfirmAndRemoveEverythingAsync()
        {
            RefreshServiceInventory();
            IList<DirectControllerProvisioningItemRequest> controllers =
                new DirectControllerOperatorInventoryReader()
                    .ReadRemovalItems();
            IList<LocalModuleMsiProvisioningItemRequest> localModules =
                CreateMsiRemovalItems(_localModuleMsiInventory);
            if (controllers.Count == 0 && localModules.Count == 0)
            {
                MessageBox.Show(
                    this,
                    "Созданные программой контроллеры и ЛМ ЧЗ не найдены.",
                    "Удалить всё созданное",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Information);
                return;
            }
            string confirmation =
                LocalModuleRemovalMessagePolicy.BuildRemoveEverythingConfirmation(
                controllers.Count,
                CountMsiClones(_localModuleMsiInventory),
                HasPreExistingMsiBase(_localModuleMsiInventory),
                HasOwnedMsiBase(_localModuleMsiInventory));
            if (MessageBox.Show(
                    this,
                    confirmation,
                    "Удалить всё созданное",
                    MessageBoxButtons.YesNo,
                    MessageBoxIcon.Warning,
                    MessageBoxDefaultButton.Button2) != DialogResult.Yes)
                return;

            bool preservedBase = HasPreExistingMsiBase(
                _localModuleMsiInventory);
            await RunOperationAsync(
                async delegate(CancellationToken operationCancellation)
                {
                    List<LmServiceProvisioningStatus> outcomes =
                        new List<LmServiceProvisioningStatus>();
                    if (localModules.Count > 0)
                    {
                        LmServiceProvisioningBatchRequest request =
                            CreateMsiMutationRequest(
                                LmServiceOperation.RemoveAllMsiLocalModules,
                                localModules);
                        LmServiceProvisioningBatchResult msi =
                            await WithHeartbeatAsync(
                                "Удаление ЛМ ЧЗ",
                                _localModuleMsiProvisioner.RunAsync(
                                    request,
                                    operationCancellation)).ConfigureAwait(true);
                        for (int index = 0;
                            index < msi.LocalModuleMsiItems.Count;
                            index++)
                        {
                            LocalModuleMsiProvisioningItemResult item =
                                msi.LocalModuleMsiItems[index];
                            outcomes.Add(item.Status);
                            Log("ИНН " + (item.Inn ?? string.Empty) +
                                ": удаление ЛМ " + item.Status.ToString() +
                                "; " + SensitiveDataMasker.Mask(
                                    item.Message) + "\r\n");
                        }
                    }
                    if (controllers.Count > 0)
                    {
                        LmServiceProvisioningBatchResult direct =
                            await _serviceProvisioner
                                .RemoveAllDirectControllersAsync(
                                    controllers,
                                    Guid.NewGuid().ToString("N"),
                                    operationCancellation).ConfigureAwait(true);
                        for (int index = 0; index < direct.Items.Count; index++)
                        {
                            outcomes.Add(direct.Items[index].Status);
                            Log(direct.Items[index].FormatLogLine() + "\r\n");
                        }
                    }
                    await RefreshCoreAsync(CancellationToken.None);
                    _statusLabel.Text = LocalModuleRemovalMessagePolicy
                        .BuildRemoveEverythingSummary(outcomes, preservedBase);
                },
                "Удаление созданных ЛМ и контроллеров; " +
                ElevationHint() + "...");
        }

        // Инвентарь ЛМ сверяется с SCM тем же читателем, что и контроллеры:
        // запись на диске без служб — не установка.
        private static LocalModuleMsiOperatorInventoryReader
            CreateLocalModuleInventoryReader()
        {
            ReadOnlyWindowsServiceReader services =
                new ReadOnlyWindowsServiceReader();
            return new LocalModuleMsiOperatorInventoryReader(
                delegate(string serviceName)
                {
                    return services.Query(serviceName) != null;
                });
        }

        private static int CountMsiClones(
            LocalModuleMsiOperatorInventorySnapshot inventory)
        {
            int result = 0;
            for (int index = 0;
                inventory != null && index < inventory.Items.Count;
                index++)
                if (inventory.Items[index].CloneOrdinal > 0) result++;
            return result;
        }

        private static bool HasPreExistingMsiBase(
            LocalModuleMsiOperatorInventorySnapshot inventory)
        {
            for (int index = 0;
                inventory != null && index < inventory.Items.Count;
                index++)
            {
                LocalModuleMsiInventoryItem item = inventory.Items[index];
                if (item.CloneOrdinal == 0 && item.PreExisting) return true;
            }
            return false;
        }

        // База, поставленная самой программой (вендорной не было), снимается
        // вместе с клонами — подтверждение обязано назвать это прямо.
        private static bool HasOwnedMsiBase(
            LocalModuleMsiOperatorInventorySnapshot inventory)
        {
            for (int index = 0;
                inventory != null && index < inventory.Items.Count;
                index++)
            {
                LocalModuleMsiInventoryItem item = inventory.Items[index];
                if (item.CloneOrdinal == 0 && !item.PreExisting) return true;
            }
            return false;
        }

        private static IList<LocalModuleMsiProvisioningItemRequest>
            CreateMsiRemovalItems(
                LocalModuleMsiOperatorInventorySnapshot inventory)
        {
            return CreateMsiRemovalItems(inventory == null
                ? new List<LocalModuleMsiInventoryItem>()
                : inventory.Items);
        }

        private static IList<LocalModuleMsiProvisioningItemRequest>
            CreateMsiRemovalItems(IList<LocalModuleMsiInventoryItem> items)
        {
            List<LocalModuleMsiProvisioningItemRequest> result =
                new List<LocalModuleMsiProvisioningItemRequest>();
            for (int index = 0; index < items.Count; index++)
            {
                LocalModuleMsiInventoryItem item = items[index];
                result.Add(new LocalModuleMsiProvisioningItemRequest
                {
                    Inn = item.Inn,
                    CloneOrdinal = item.CloneOrdinal,
                    ApiPort = item.ApiPort,
                    DatabasePort = item.DatabasePort,
                    InstallVolumeRoot =
                        LocalModuleInstallRootPolicy.GetVolumeRoot(
                            item.InstallRoot),
                    RemoteAddress = "LocalSubnet",
                    ExpectedManifestSha256 = item.ManifestSha256
                });
            }
            result.Sort(delegate(
                LocalModuleMsiProvisioningItemRequest left,
                LocalModuleMsiProvisioningItemRequest right)
            {
                return left.CloneOrdinal.CompareTo(right.CloneOrdinal);
            });
            return result;
        }

        private static LmServiceProvisioningBatchRequest
            CreateMsiMutationRequest(
                LmServiceOperation operation,
                IList<LocalModuleMsiProvisioningItemRequest> items)
        {
            WindowsIdentity identity = WindowsIdentity.GetCurrent();
            if (identity == null || identity.User == null)
                throw new InvalidOperationException(
                    "Не удалось определить SID текущего пользователя.");
            LmServiceProvisioningBatchRequest request =
                new LmServiceProvisioningBatchRequest
                {
                    SchemaVersion = 3,
                    Operation = operation,
                    OperationId = Guid.NewGuid().ToString("N"),
                    InitiatingSid = identity.User.Value
                };
            for (int index = 0; index < items.Count; index++)
                request.LocalModuleMsiItems.Add(items[index]);
            request.PlanHash = CanonicalLmPlanHasher.Compute(request);
            return request;
        }

        // Пакет ЛМ ЧЗ без .NET Framework 4.8 не ставится (тихая установка
        // кончается 1603), а после установки .NET нужна перезагрузка.
        // Поэтому спрашиваем до начала настройки, а не на шаге ЛМ.
        public bool RequireDotNetForLocalModule(IWin32Window owner)
        {
            if (IsDotNet48Installed()) return true;
            if (MessageBox.Show(
                    owner,
                    "Для ЛМ ЧЗ нужен .NET Framework 4.8, а на этом компьютере " +
                        "его нет.\r\n\r\nСкачайте и установите .NET Framework 4.8, " +
                        "перезагрузите компьютер и запустите настройку снова." +
                        "\r\n\r\nОткрыть страницу загрузки?",
                    "Нужен .NET Framework 4.8",
                    MessageBoxButtons.YesNo,
                    MessageBoxIcon.Warning) == DialogResult.Yes)
            {
                try
                {
                    System.Diagnostics.Process.Start(
                        new System.Diagnostics.ProcessStartInfo(
                            "https://dotnet.microsoft.com/ru-ru/download/dotnet-framework/net48")
                        {
                            UseShellExecute = true
                        });
                }
                catch (Exception)
                {
                    // Браузер не открылся — адрес уже назван в сообщении.
                }
            }
            return false;
        }

        private static bool IsDotNet48Installed()
        {
            try
            {
                using (Microsoft.Win32.RegistryKey key =
                    Microsoft.Win32.Registry.LocalMachine.OpenSubKey(
                        @"SOFTWARE\Microsoft\NET Framework Setup\NDP\v4\Full"))
                {
                    object value = key == null ? null : key.GetValue("Release");
                    return value is int && (int)value >= 528040;
                }
            }
            catch (Exception)
            {
                // Реестр не прочитан — не мешаем настройке, при 1603
                // помощник сам подскажет про .NET.
                return true;
            }
        }

        // Помощник не работает с папками программы, которые может менять
        // обычная учётная запись (иначе подменённый манифест заставит его
        // удалить чужое от имени администратора). Чаще всего такие права
        // появляются после «Продолжить» в Проводнике — предлагаем снять их.
        private void OfferProgramDataAclRepair()
        {
            string root = Path.Combine(
                Environment.GetFolderPath(
                    Environment.SpecialFolder.CommonApplicationData),
                "KRS",
                "MultiKKT");
            List<string> unsafeDirectories = new List<string>();
            CollectUnsafeDirectories(root, unsafeDirectories);
            if (unsafeDirectories.Count == 0) return;

            StringBuilder list = new StringBuilder();
            for (int index = 0; index < unsafeDirectories.Count && index < 5; index++)
                list.Append(unsafeDirectories[index]).Append("\r\n");
            if (unsafeDirectories.Count > 5)
                list.Append("и ещё ").Append(unsafeDirectories.Count - 5).Append("\r\n");
            if (MessageBox.Show(
                    this,
                    "Эти папки программы может изменять обычная учётная запись " +
                        "(так бывает после кнопки «Продолжить» в Проводнике):\r\n\r\n" +
                        list +
                        "\r\nС такими правами установка ЛМ ЧЗ остановится. " +
                        "Оставить доступ на изменение только администраторам и SYSTEM?",
                    "Лишние права на папки программы",
                    MessageBoxButtons.YesNo,
                    MessageBoxIcon.Warning) != DialogResult.Yes)
            {
                Log("Лишние права на папки программы оставлены оператором.\r\n");
                return;
            }
            for (int index = 0; index < unsafeDirectories.Count; index++)
            {
                string directory = unsafeDirectories[index];
                try
                {
                    DirectoryInfo info = new DirectoryInfo(directory);
                    System.Security.AccessControl.DirectorySecurity security =
                        info.GetAccessControl();
                    EsmTspiot.WindowsSecurity.ProtectedAclPolicy
                        .RemoveUnsafeWriters(security);
                    info.SetAccessControl(security);
                    Log("Сняты лишние права: " + directory + "\r\n");
                }
                catch (Exception ex)
                {
                    Log("Не удалось снять лишние права с " + directory + ": " +
                        ex.GetType().Name + ": " + ex.Message + "\r\n");
                }
            }
        }

        private static void CollectUnsafeDirectories(string directory, List<string> result)
        {
            try
            {
                if (!Directory.Exists(directory)) return;
                // Через reparse point не идём: чужой каталог не наш.
                if ((File.GetAttributes(directory) & FileAttributes.ReparsePoint) != 0)
                    return;
                if (EsmTspiot.WindowsSecurity.ProtectedAclPolicy.RemoveUnsafeWriters(
                        new DirectoryInfo(directory).GetAccessControl()) > 0)
                    result.Add(directory);
                string[] children = Directory.GetDirectories(directory);
                for (int index = 0; index < children.Length; index++)
                    CollectUnsafeDirectories(children[index], result);
            }
            catch (Exception ex)
            {
                if (!(ex is IOException) && !(ex is UnauthorizedAccessException) &&
                    !(ex is SystemException)) throw;
                // Папку не прочитать — решит проверка помощника.
            }
        }

        internal async Task<FullAutomaticLocalSetupOutcome>
            RunFullAutomaticLocalSetupFromHostAsync(
                IList<LmGatewayKkt> registeredKkts,
                CancellationToken cancellation,
                IDictionary<string, string> choices = null,
                Func<CancellationToken, Task> confirmTargetsAndSave = null,
                IDictionary<string, LmGatewayCredentials> confirmedCredentials = null)
        {
            bool fmuApiMode = FmuApiMode;
            if (registeredKkts == null || registeredKkts.Count == 0)
                throw new InvalidOperationException(
                    "В ЕСМ нет зарегистрированных ККТ для настройки.");

            SortedDictionary<string, string> targets = ReadRemoteLocalModulesStrict();
            if (choices != null) targets = MergeLmEndpoints(targets, choices);
            IList<LmGatewayKkt> localLmKkts = SelectLocalLmKkts(registeredKkts, targets);
            IList<int> reservedPorts = localLmKkts.Count == 0 ? new List<int>() : ReservedExistingLocalApiPorts(targets);
            if (localLmKkts.Count > 0 && !RequireDotNetForLocalModule(this))
                throw new InvalidOperationException(
                    "Не установлен .NET Framework 4.8 — он нужен для ЛМ ЧЗ. " +
                    "Установите его, перезагрузите компьютер и повторите настройку.");

            FullAutomaticLocalSetupOutcome outcome =
                new FullAutomaticLocalSetupOutcome { FmuApiMode = fmuApiMode };
            var localInns = new HashSet<string>(StringComparer.Ordinal);
            foreach (LmGatewayKkt kkt in localLmKkts) localInns.Add(kkt.KktInn);
            foreach (LmGatewayKkt kkt in registeredKkts)
                if (!localInns.Contains(kkt.KktInn)) outcome.RemoteModuleInns.Add(kkt.KktInn);
            _lastAutomaticLocalModuleLines.Clear();
            _lastMsiItemResults.Clear();
            LocalModuleMsiOperatorInventorySnapshot inventory = localLmKkts.Count == 0
                ? new LocalModuleMsiOperatorInventorySnapshot()
                : CreateLocalModuleInventoryReader().Read();
            LocalModuleMsiPlan plan = localLmKkts.Count == 0
                ? new LocalModuleMsiPlan()
                : LocalModuleMsiPlanner.Build(localLmKkts, inventory.Assignments,
                    inventory.BaseInventory, null, inventory.Listeners, reservedPorts);
            if (!plan.IsValid)
                throw new InvalidOperationException(
                    "Не удалось построить план ЛМ ЧЗ: " +
                    string.Join("; ", plan.ValidationMessages));

            string requestedVolume = ResolveInstallVolume(plan, inventory);
            if (!string.IsNullOrEmpty(requestedVolume))
            {
                plan = LocalModuleMsiPlanner.Build(
                    localLmKkts,
                    inventory.Assignments,
                    inventory.BaseInventory,
                    requestedVolume,
                    inventory.Listeners, reservedPorts);
                if (!plan.IsValid)
                    throw new InvalidOperationException(
                        "Системный диск не подходит для ЛМ ЧЗ: " +
                        string.Join("; ", plan.ValidationMessages));
            }

            bool installationApproved = RequiresLocalModuleInstallation(plan, inventory);
            if (plan.Assignments.Count > 0)
            {
                bool installerReady = installationApproved
                    ? ConfirmLocalModuleInstallerForInstallation(FindForm(),
                        DescribeAutomaticLmPlan(plan, inventory, registeredKkts, targets, fmuApiMode))
                    : RequireLocalModuleInstaller(FindForm());
                if (!installerReady)
                {
                    outcome.InstallerDeferred = true;
                    outcome.IncompleteReason = "установка ЛМ ЧЗ отложена";
                    _statusLabel.Text = "Настройка ЛМ отложена. Регистрация сохранена.";
                    return outcome;
                }
            }

            cancellation.ThrowIfCancellationRequested();
            if (confirmTargetsAndSave != null)
                await confirmTargetsAndSave(cancellation).ConfigureAwait(true);
            foreach (LmGatewayKkt kkt in registeredKkts)
                _lastLmStates.Remove(kkt.KktSerial);
            DirectControllerSetupOutcome controllers = null;
            LmAutomaticSetupResult coordinated = null;
            try
            {
                coordinated = await new LmAutomaticSetupCoordinator().ExecuteFullAsync(
                    delegate { return Task.FromResult(true); },
                    async delegate(CancellationToken operationCancellation)
                    {
                        if (plan.Assignments.Count == 0)
                        {
                            Log("Для всех ИНН указаны готовые ЛМ; установка пропущена.\r\n");
                            return true;
                        }
                        return await EnsureMsiLocalModulesAsync(
                            plan, inventory, operationCancellation, installationApproved).ConfigureAwait(true);
                    },
                    async delegate(CancellationToken operationCancellation)
                    {
                        controllers =
                            await EnsureDirectControllersFromHostAsync(
                                registeredKkts,
                                CreateControllerTargetPorts(plan, targets),
                                operationCancellation,
                                targetLmEndpoints: targets).ConfigureAwait(true);
                        outcome.Controllers = controllers;
                        return DirectControllerSetupPolicy.IsComplete(
                            registeredKkts.Count,
                            controllers.ReadyCount,
                            controllers.FailedCount,
                            controllers.Cancelled);
                    },
                    async delegate(CancellationToken operationCancellation)
                    {
                        if (controllers == null) return false;
                        await BindReadyDirectControllersAsync(
                            registeredKkts,
                            controllers,
                            operationCancellation,
                            credentialsForTarget: delegate(LmGatewayKkt kkt)
                            {
                                LmGatewayCredentials approved;
                                if (confirmedCredentials != null &&
                                    confirmedCredentials.TryGetValue(kkt.KktInn, out approved))
                                    return new LmGatewayCredentials { Login = approved.Login, Password = approved.Password };
                                string endpoint;
                                targets.TryGetValue(kkt.KktInn, out endpoint);
                                return GetLmCredentialsForEndpoint(kkt.KktInn, endpoint);
                            }).ConfigureAwait(true);
                        FinalizeDirectControllerOutcome(controllers);
                        return controllers.Complete;
                    },
                    ReportFullAutomaticStage,
                    cancellation,
                    fmuApiMode).ConfigureAwait(true);
            }
            catch (OperationCanceledException)
            {
                outcome.Cancelled = true;
            }

            // Отложил оператор — это одно, а ЛМ не встал — совсем другое.
            // Раньше любая ошибка ЛМ печаталась как «отложена оператором»,
            // и настоящая причина терялась.
            outcome.Complete = coordinated != null && coordinated.Complete;
            outcome.IncompleteReason = outcome.Cancelled ? "операция остановлена; незавершённые этапы можно повторить"
                : coordinated.IncompleteReason;
            outcome.RecordKktStates(registeredKkts, _lastMsiItemResults,
                controllers == null ? new Dictionary<string, LmGatewayBindingStatus>() : controllers.BindingStates);
            for (int index = 0;
                index < _lastAutomaticLocalModuleLines.Count;
                index++)
                outcome.LocalModuleLines.Add(_lastAutomaticLocalModuleLines[index]);
            foreach (string inn in outcome.RemoteModuleInns)
                outcome.LocalModuleLines.Add("ИНН " + inn + ": выбран существующий ЛМ ЧЗ.");
            foreach (var assignment in plan.Assignments)
                if (!_lastMsiItemResults.ContainsKey(assignment.Inn))
                    outcome.LocalModuleLines.Add("ИНН " + assignment.Inn + ": результат установки ЛМ не получен.");
            string completionStatus = outcome.Cancelled ? "Настройка остановлена. Подтверждённые действия сохранены." : outcome.Complete
                ? fmuApiMode
                    ? "Подготовка FMU-API завершена: ККТ зарегистрированы, размещение ЛМ ЧЗ учтено. " +
                        "FMU-API и инициализация ЛМ настраиваются отдельно."
                    : "Настройка завершена: размещение ЛМ ЧЗ учтено, контроллеры настроены, " +
                        "параметры привязки применены. Готовность ЛМ проверяется отдельно."
                : (fmuApiMode ? "Подготовка FMU-API не завершена: "
                    : "Настройка завершена частично: ") +
                    outcome.IncompleteReason + ". Проверьте журнал.";
            _statusLabel.Text = completionStatus;
            Log("=== Результат автоматической настройки ===\r\n" +
                outcome.FormatSummary() + "\r\n");

            // Таблица на этой вкладке держала снимок, снятый до прогона:
            // модули и контроллеры уже стояли, а оператор видел старые
            // строки, пока не перезапускал утилиту.
            try
            {
                if (!cancellation.IsCancellationRequested) await RefreshCoreAsync(cancellation);
            }
            catch (OperationCanceledException)
            {
                outcome.Cancelled = true;
                completionStatus = "Настройки применены; обновление списка остановлено. Результаты сохранены.";
            }
            catch (Exception ex)
            {
                Log("Таблицу ЛМ ЧЗ не удалось обновить после настройки: " +
                    SensitiveDataMasker.Mask(ex.Message) + Environment.NewLine);
            }

            _statusLabel.Text = completionStatus;

            return outcome;
        }

        private string ResolveInstallVolume(
            LocalModuleMsiPlan plan,
            LocalModuleMsiOperatorInventorySnapshot inventory)
        {
            int newClones = 0;
            int newProducts = 0;
            for (int index = 0; index < plan.Assignments.Count; index++)
            {
                LocalModuleMsiAssignment assignment = plan.Assignments[index];
                if (FindInventoryItem(inventory, assignment.Inn) != null)
                    continue;
                newProducts++;
                if (assignment.CloneOrdinal > 0) newClones++;
            }
            if (newProducts == 0) return string.Empty;

            string systemVolume = LocalModuleInstallRootPolicy.GetSystemVolumeRoot();
            long free = new DriveInfo(systemVolume).AvailableFreeSpace;
            LocalModuleDiskSpaceProjection projection =
                LocalModuleDiskSpacePolicy.Evaluate(
                    newClones,
                    newProducts,
                    free,
                    free);
            long required = projection.InstallVolumeRequiredBytes +
                projection.SystemVolumeRequiredBytes;
            if (free < required)
            {
                throw new InvalidOperationException(
                    "На системном диске " + systemVolume +
                    " недостаточно места для ЛМ ЧЗ: нужно не менее " +
                    (required / 1048576L).ToString(CultureInfo.InvariantCulture) +
                    " МиБ, свободно " +
                    (free / 1048576L).ToString(CultureInfo.InvariantCulture) +
                    " МиБ.");
            }
            Log("Новые ЛМ ЧЗ будут установлены на системный диск " +
                systemVolume + ".\r\n");
            return systemVolume;
        }

        private static string DescribeAutomaticLmPlan(LocalModuleMsiPlan plan,
            LocalModuleMsiOperatorInventorySnapshot inventory, IList<LmGatewayKkt> kkts,
            IDictionary<string, string> remote, bool fmuApiMode, bool configureControllers = true)
        {
            var assignments = new Dictionary<string, LocalModuleMsiAssignment>(StringComparer.Ordinal);
            foreach (LocalModuleMsiAssignment item in plan.Assignments) assignments.Add(item.Inn, item);
            var describedInns = new HashSet<string>(StringComparer.Ordinal);
            var lines = new StringBuilder("ККТ в плане: ").Append(kkts.Count)
                .Append(" · Локальные ЛМ по ИНН: ").Append(assignments.Count).AppendLine().AppendLine();
            foreach (LmGatewayKkt kkt in kkts)
            {
                lines.Append(kkt.KktSerial).Append(" · ИНН ").Append(kkt.KktInn).Append(" · ");
                LocalModuleMsiAssignment item;
                if (assignments.TryGetValue(kkt.KktInn, out item))
                {
                    lines.Append("127.0.0.1:").Append(item.ApiPort).Append(" · ");
                    if (!describedInns.Add(item.Inn)) lines.Append("общий ЛМ");
                    else if (IsModuleAlreadyInstalled(item, inventory)) lines.Append("использовать установленный ЛМ");
                    else lines.Append("установить ЛМ");
                }
                else lines.Append(remote[kkt.KktInn]).Append(" · готовый ЛМ");
                lines.AppendLine();
            }
            lines.AppendLine().AppendLine(fmuApiMode ? "Контроллеры и привязка к ЕСМ пропускаются."
                : configureControllers
                    ? "При настройке контроллеров перечисленные экземпляры ЕСМ могут кратковременно перезапуститься."
                    : "Область шага: локальные ЛМ ЧЗ по перечисленным ИНН.");
            return lines.ToString();
        }

        private async Task<bool> EnsureMsiLocalModulesAsync(
            LocalModuleMsiPlan plan,
            LocalModuleMsiOperatorInventorySnapshot inventory,
            CancellationToken cancellation, bool installationApproved)
        {
            OfferProgramDataAclRepair();
            LmServiceProvisioningBatchRequest request =
                CreateMsiEnsureRequest(plan, inventory, installationApproved);
            _statusLabel.Text =
                "Проверка MSI и установка независимых ЛМ; " +
                ElevationHint() + "...";
            LmServiceProvisioningBatchResult result =
                await WithHeartbeatAsync(
                    "ЛМ ЧЗ",
                    _localModuleMsiProvisioner.RunEnsureAsync(
                        request,
                        cancellation)).ConfigureAwait(true);
            int succeeded = 0;
            int failed = 0;
            for (int index = 0;
                index < result.LocalModuleMsiItems.Count;
                index++)
            {
                LocalModuleMsiProvisioningItemResult item =
                    result.LocalModuleMsiItems[index];
                RecordLocalModuleResult(plan, item);
                bool ready = item.Status ==
                    LmServiceProvisioningStatus.Succeeded;
                if (ready) succeeded++; else failed++;
            }
            cancellation.ThrowIfCancellationRequested();
            return failed == 0 && succeeded == plan.Assignments.Count;
        }

        private static bool RequiresLocalModuleInstallation(
            LocalModuleMsiPlan plan,
            LocalModuleMsiOperatorInventorySnapshot inventory)
        {
            foreach (LocalModuleMsiAssignment assignment in plan.Assignments)
            {
                if (!IsModuleAlreadyInstalled(assignment, inventory)) return true;
            }
            return false;
        }

        private static bool IsModuleAlreadyInstalled(LocalModuleMsiAssignment item,
            LocalModuleMsiOperatorInventorySnapshot inventory)
        {
            return inventory.HasInstalledModule(item) || (item.CloneOrdinal == 0 &&
                inventory.BaseInventory != null && inventory.BaseInventory.IsInstalled &&
                string.IsNullOrEmpty(inventory.BaseInventory.AssignedInn));
        }

        private LmServiceProvisioningBatchRequest CreateMsiEnsureRequest(
            LocalModuleMsiPlan plan,
            LocalModuleMsiOperatorInventorySnapshot inventory,
            bool installationApproved)
        {
            WindowsIdentity identity = WindowsIdentity.GetCurrent();
            if (identity == null || identity.User == null)
                throw new InvalidOperationException(
                    "Не удалось определить SID текущего пользователя.");
            LmServiceProvisioningBatchRequest request =
                new LmServiceProvisioningBatchRequest
                {
                    SchemaVersion = 3,
                    Operation = LmServiceOperation.EnsureMsiLocalModules,
                    OperationId = Guid.NewGuid().ToString("N"),
                    InitiatingSid = identity.User.Value,
                    LocalModuleInstallerSelection =
                        CopyLocalModuleInstallerForAutomaticSetup(
                            _localModuleInstallerSelection,
                            installationApproved)
                };
            for (int index = 0; index < plan.Assignments.Count; index++)
            {
                LocalModuleMsiAssignment assignment = plan.Assignments[index];
                LocalModuleMsiInventoryItem existing =
                    FindInventoryItem(inventory, assignment.Inn);
                request.LocalModuleMsiItems.Add(
                    new LocalModuleMsiProvisioningItemRequest
                    {
                        Inn = assignment.Inn,
                        CloneOrdinal = assignment.CloneOrdinal,
                        ApiPort = assignment.ApiPort,
                        DatabasePort = assignment.DatabasePort,
                        InstallVolumeRoot = assignment.InstallVolumeRoot,
                        RemoteAddress = "LocalSubnet",
                        InstallIfMissing = installationApproved && !IsModuleAlreadyInstalled(assignment, inventory),
                        ExpectedManifestSha256 = existing == null
                            ? string.Empty
                            : existing.ManifestSha256
                    });
            }
            request.PlanHash = CanonicalLmPlanHasher.Compute(request);
            return request;
        }

        private void ReportFullAutomaticStage(LmAutomaticSetupStage stage)
        {
            if (stage == LmAutomaticSetupStage.ControllerEnsure)
                _statusLabel.Text = "Создание независимых контроллеров...";
            else if (stage == LmAutomaticSetupStage.LocalModuleEnsure)
                _statusLabel.Text = "Установка независимых ЛМ ЧЗ...";
            else if (stage == LmAutomaticSetupStage.EsmBinding)
                _statusLabel.Text = "Привязка контроллеров к ЕСМ...";
            else if (stage == LmAutomaticSetupStage.InitializationDeferred)
                _statusLabel.Text = "Инициализация ЛМ выполняется отдельно.";
        }

        private static LocalModuleMsiInventoryItem FindInventoryItem(
            LocalModuleMsiOperatorInventorySnapshot inventory,
            string inn)
        {
            for (int index = 0; index < inventory.Items.Count; index++)
                if (string.Equals(inventory.Items[index].Inn,
                        inn, StringComparison.Ordinal))
                    return inventory.Items[index];
            return null;
        }

    }
}
