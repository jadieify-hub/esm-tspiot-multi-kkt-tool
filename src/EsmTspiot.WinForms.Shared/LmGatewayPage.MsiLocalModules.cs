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
        internal readonly Dictionary<string, int> RecoverySteps = new Dictionary<string, int>();
        internal readonly HashSet<string> RemoteSerials = new HashSet<string>(StringComparer.Ordinal);

        internal void RecordKktStates(IList<LmGatewayKkt> kkts,
            IDictionary<string, LocalModuleMsiProvisioningItemResult> modules,
            IDictionary<string, LmGatewayBindingStatus> bindings)
        {
            KktStates.Clear();
            RecoverySteps.Clear();
            FailedSerials.Clear();
            foreach (LmGatewayKkt kkt in kkts)
            {
                string state;
                bool failed = false;
                LocalModuleMsiProvisioningItemResult module = null;
                bool existing = RemoteSerials.Contains(kkt.KktSerial) || RemoteModuleInns.Contains(kkt.KktInn);
                LmGatewayBindingStatus binding;
                if (!existing && modules.TryGetValue(kkt.KktInn, out module) && module.Status != LmServiceProvisioningStatus.Succeeded)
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
                    state = existing ? "Адрес готового ЛМ учтён; контроллеры пропущены"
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
                int step = 3;
                if (bindings.TryGetValue(kkt.KktSerial, out binding))
                    step = binding == LmGatewayBindingStatus.BindingAccepted || binding == LmGatewayBindingStatus.BindingObserved ||
                        binding == LmGatewayBindingStatus.BindingVerified ? 6 : 5;
                else if (Controllers != null) step = Controllers.ReadyAssignments.ContainsKey(kkt.KktSerial) ? 5 : 4;
                RecoverySteps[kkt.KktSerial] = step;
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
                    (EsmLines.Count > 0 ? "" : " Готовность ЛМ по ЕСМ не проверялась; диагностика доступна отдельной кнопкой."));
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

        internal Func<TimeSpan> AutomaticWaitElapsed { get; set; }
        internal Func<TimeSpan, CancellationToken, Task> AutomaticWaitDelay { get; set; }

        private TimeSpan ReadAutomaticWaitElapsed(System.Diagnostics.Stopwatch startup)
        {
            return AutomaticWaitElapsed == null ? startup.Elapsed : AutomaticWaitElapsed();
        }

        private Task WaitAutomaticModuleAsync(TimeSpan delay, CancellationToken cancellation)
        {
            return AutomaticWaitDelay == null
                ? Task.Delay(delay, cancellation)
                : AutomaticWaitDelay(delay, cancellation);
        }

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
            {
                TraceDecision("Удаление всех компонентов: отменено оператором.");
                return;
            }
            TraceDecision("Удаление всех компонентов: старт; контроллеров " + controllers.Count +
                ", записей MSI " + localModules.Count +
                ", базовый MSI сохранён=" + HasPreExistingMsiBase(_localModuleMsiInventory) + ".");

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
                    TraceDecision("Удаление всех компонентов: итог; статусы " +
                        string.Join(", ", outcomes.ConvertAll(delegate(LmServiceProvisioningStatus status)
                        { return status.ToString(); }).ToArray()) + ".");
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
            TraceDecision("Проверка .NET Framework 4.8: не установлен; установка ЛМ ЧЗ невозможна.");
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
                TraceDecision("Оператор запросил открытие страницы загрузки .NET Framework 4.8.");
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
            else
            {
                TraceDecision("Оператор отказался открыть страницу загрузки .NET Framework 4.8.");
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
            TraceDecision("Права ProgramData: найдено папок с лишними правами — " +
                unsafeDirectories.Count + "; требуется решение оператора.");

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
                TraceDecision("Права ProgramData: оператор отказался снимать лишние права; установка может остановиться.");
                Log("Лишние права на папки программы оставлены оператором.\r\n");
                return;
            }
            TraceDecision("Права ProgramData: оператор подтвердил снятие лишних прав.");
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
                Func<CancellationToken, IDictionary<string, string>, Task> confirmTargetsAndSave = null,
                IDictionary<string, LmGatewayCredentials> confirmedCredentials = null,
                ISet<string> newModules = null, bool automatic = false)
        {
            bool fmuApiMode = FmuApiMode;
            if (registeredKkts == null || registeredKkts.Count == 0)
                throw new InvalidOperationException(
                    "В ЕСМ нет зарегистрированных ККТ для настройки.");

            TraceEnvironmentOnce();
            StringBuilder traceKkts = new StringBuilder();
            for (int index = 0; index < registeredKkts.Count; index++)
            {
                if (index > 0) traceKkts.Append(" | ");
                traceKkts.Append(TraceKktCom(registeredKkts[index]));
                if (registeredKkts[index] != null && !string.IsNullOrEmpty(registeredKkts[index].EsmVersion))
                    traceKkts.Append(" · ЕСМ ").Append(registeredKkts[index].EsmVersion);
            }
            TraceDecision("Автонастройка ЛМ: старт; " + traceKkts.ToString() +
                " · режим " + (fmuApiMode ? "FMU-API" : "контроллеры и привязка") +
                " · " + (automatic ? "автоматический" : "ручной") +
                " · " + TraceMsiSelection() + ".");

            SortedDictionary<string, string> targets = ReadKktTargets(registeredKkts, choices);
            var externalPorts = new HashSet<int>();
            var moduleIds = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var verified = await CheckAutomaticTargetsAsync(registeredKkts, targets, choices, confirmedCredentials,
                moduleIds, externalPorts, cancellation, newModules, automatic);
            var pending = new List<LmGatewayKkt>();
            var pendingSerials = new List<string>();
            foreach (var kkt in registeredKkts)
                if (!verified.Contains(kkt.KktSerial))
                {
                    pending.Add(kkt);
                    pendingSerials.Add(kkt.KktSerial);
                }
            TraceDecision("Автонастройка ЛМ: проверка маршрутов завершена; подтверждено " +
                verified.Count + ", требует настройки " + pending.Count +
                (pendingSerials.Count == 0 ? "." : ": " + string.Join(", ", pendingSerials.ToArray()) + "."));
            IList<LmGatewayKkt> localLmKkts = SelectLocalLmKkts(registeredKkts, targets);
            IList<int> reservedPorts = localLmKkts.Count == 0 ? new List<int>() : ReservedExistingLocalApiPorts(targets);
            foreach (int port in externalPorts) reservedPorts.Add(port);
            if (localLmKkts.Count > 0 && !RequireDotNetForLocalModule(this))
                throw new InvalidOperationException(
                    "Не установлен .NET Framework 4.8 — он нужен для ЛМ ЧЗ. " +
                    "Установите его, перезагрузите компьютер и повторите настройку.");

            FullAutomaticLocalSetupOutcome outcome =
                new FullAutomaticLocalSetupOutcome { FmuApiMode = fmuApiMode };
            var localInns = new HashSet<string>(StringComparer.Ordinal);
            foreach (LmGatewayKkt kkt in localLmKkts) localInns.Add(kkt.KktInn);
            foreach (LmGatewayKkt kkt in registeredKkts)
            {
                if (!localInns.Contains(kkt.KktInn)) outcome.RemoteModuleInns.Add(kkt.KktInn);
                if (!localLmKkts.Contains(kkt)) outcome.RemoteSerials.Add(kkt.KktSerial);
            }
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
            {
                TraceDecision("Автонастройка ЛМ: отказ — план ЛМ не построен: " +
                    string.Join("; ", plan.ValidationMessages));
                throw new InvalidOperationException(
                    "Не удалось построить план ЛМ ЧЗ: " +
                    string.Join("; ", plan.ValidationMessages));
            }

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
                {
                    TraceDecision("Автонастройка ЛМ: отказ — системный диск не подходит: " +
                        string.Join("; ", plan.ValidationMessages));
                    throw new InvalidOperationException(
                        "Системный диск не подходит для ЛМ ЧЗ: " +
                        string.Join("; ", plan.ValidationMessages));
                }
            }

            TraceDecision("Автонастройка ЛМ: план; локальных ИНН " + localLmKkts.Count +
                ", назначений MSI " + plan.Assignments.Count + ".");
            for (int index = 0; index < plan.Assignments.Count; index++)
            {
                LocalModuleMsiAssignment traceAssignment = plan.Assignments[index];
                TraceDecision("План ЛМ: ИНН " + traceAssignment.Inn +
                    " → 127.0.0.1:" + traceAssignment.ApiPort + " · клон " + traceAssignment.CloneOrdinal +
                    " · порт БД " + traceAssignment.DatabasePort +
                    " · диск " + traceAssignment.InstallVolumeRoot +
                    " · " + (IsModuleAlreadyInstalled(traceAssignment, inventory)
                        ? "использовать установленный" : "установить") + ".");
            }

            bool installationApproved = RequiresLocalModuleInstallation(plan, inventory);
            if (plan.Assignments.Count > 0)
            {
                bool installerReady = installationApproved && !automatic
                    ? ConfirmLocalModuleInstallerForInstallation(FindForm(),
                        DescribeAutomaticLmPlan(plan, inventory, registeredKkts, targets, fmuApiMode))
                    : RequireLocalModuleInstaller(FindForm());
                if (!installerReady)
                {
                    TraceDecision("Автонастройка ЛМ: установка отложена — MSI не выбран/не подтверждён; " +
                        TraceMsiSelection() + ".");
                    outcome.InstallerDeferred = true;
                    outcome.IncompleteReason = "установка ЛМ ЧЗ отложена";
                    _statusLabel.Text = "Настройка ЛМ отложена. Регистрация сохранена.";
                    return outcome;
                }
            }

            cancellation.ThrowIfCancellationRequested();
            if (confirmTargetsAndSave != null)
                await confirmTargetsAndSave(cancellation, moduleIds).ConfigureAwait(true);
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
                            Log("Для всех касс выбраны установленные ЛМ. Установка пропущена.\r\n");
                            return true;
                        }
                        return await EnsureMsiLocalModulesAsync(
                            plan, inventory, operationCancellation, installationApproved).ConfigureAwait(true);
                    },
                    async delegate(CancellationToken operationCancellation)
                    {
                        controllers = pending.Count == 0 ? new DirectControllerSetupOutcome() :
                            await EnsureDirectControllersFromHostAsync(
                                pending,
                                CreateControllerTargetPorts(plan, targets),
                                operationCancellation,
                                targetLmEndpoints: targets).ConfigureAwait(true);
                        controllers.ExpectedKktCount = registeredKkts.Count;
                        foreach (var serial in verified)
                        {
                            controllers.ReadyCount++;
                            controllers.BindingStates[serial] = LmGatewayBindingStatus.BindingVerified;
                            Log("ККТ " + serial + " · маршрут подтверждён, повторная настройка пропущена.\r\n");
                        }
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
                            pending,
                            controllers,
                            operationCancellation,
                            credentialsForTarget: delegate(LmGatewayKkt kkt)
                            {
                                LmGatewayCredentials approved;
                                if (confirmedCredentials != null &&
                                    confirmedCredentials.TryGetValue(KktLmStore.Key(kkt), out approved))
                                    return new LmGatewayCredentials { Login = approved.Login, Password = approved.Password };
                                string endpoint;
                                targets.TryGetValue(KktLmStore.Key(kkt), out endpoint);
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
            TraceDecision("Автонастройка ЛМ: этапы; ЛМ=" + (coordinated != null && coordinated.LocalModuleEnsureSucceeded) +
                " · контроллеры=" + (coordinated != null && coordinated.ControllerEnsureSucceeded) +
                " · привязка=" + (coordinated != null && coordinated.EsmBindingSucceeded) +
                " · complete=" + outcome.Complete + " · cancelled=" + outcome.Cancelled +
                " · причина: " + (outcome.IncompleteReason ?? string.Empty) + ".");
            outcome.RecordKktStates(registeredKkts, _lastMsiItemResults,
                controllers == null ? new Dictionary<string, LmGatewayBindingStatus>() : controllers.BindingStates);
            foreach (var kkt in registeredKkts)
                _guidedChecks[kkt.KktSerial] = new GuidedCheck { Kkt = kkt, RecoveryStep = outcome.RecoverySteps[kkt.KktSerial] };
            for (int index = 0;
                index < _lastAutomaticLocalModuleLines.Count;
                index++)
                outcome.LocalModuleLines.Add(_lastAutomaticLocalModuleLines[index]);
            foreach (string inn in outcome.RemoteModuleInns)
                outcome.LocalModuleLines.Add("ИНН " + inn + ": выбран существующий ЛМ ЧЗ.");
            foreach (var assignment in plan.Assignments)
                if (!_lastMsiItemResults.ContainsKey(assignment.Inn))
                    outcome.LocalModuleLines.Add("ИНН " + assignment.Inn + ": результат установки ЛМ не получен.");
            if (automatic && outcome.Complete && !fmuApiMode)
                await FinishAutomaticModulesAsync(registeredKkts, targets, plan, outcome, cancellation);
            for (int index = 0; index < registeredKkts.Count; index++)
            {
                LmGatewayKkt traceKkt = registeredKkts[index];
                string traceState;
                if (!outcome.KktStates.TryGetValue(traceKkt.KktSerial, out traceState))
                    traceState = "Требуется внимание";
                string traceTarget;
                targets.TryGetValue(KktLmStore.Key(traceKkt), out traceTarget);
                TraceDecision("Автонастройка ЛМ: итог по ККТ; " + TraceKktCom(traceKkt) +
                    " · ЕСМ " + (traceKkt.EsmVersion ?? string.Empty) +
                    " · ЛМ " + (traceTarget ?? string.Empty) +
                    " · состояние: " + traceState +
                    " · шаг восстановления " + outcome.RecoverySteps[traceKkt.KktSerial] + ".");
            }
            string completionStatus = outcome.Cancelled ? "Настройка остановлена. Подтверждённые действия сохранены." : outcome.Complete
                ? fmuApiMode
                    ? "Подготовка FMU-API завершена: ККТ зарегистрированы, размещение ЛМ ЧЗ учтено. " +
                        "FMU-API и инициализация ЛМ настраиваются отдельно."
                    : outcome.EsmLocalModulePendingCount > 0 ? "Контроллеры настроены. Идёт инициализация ЛМ."
                    : "Настройка завершена: размещение ЛМ ЧЗ учтено, контроллеры настроены, " +
                        "параметры привязки применены. Состояние ЛМ указано в результате."
                : (fmuApiMode ? "Подготовка FMU-API не завершена: "
                    : "Настройка завершена частично: ") +
                    outcome.IncompleteReason + ". Проверьте журнал.";
            _statusLabel.Text = completionStatus;
            TraceDecision("Автонастройка ЛМ: завершение; complete=" + outcome.Complete +
                " · cancelled=" + outcome.Cancelled +
                " · ЛМ готово " + outcome.EsmVerifiedCount +
                " · инициализация " + outcome.EsmLocalModulePendingCount +
                " · внимание " + outcome.EsmAttentionCount +
                " · ошибки ККТ " + outcome.FailedSerials.Count +
                " · причина: " + (outcome.IncompleteReason ?? string.Empty) + ".");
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

        private sealed class AutomaticTargetWaitState
        {
            internal TimeSpan StartedAt;
            internal TimeSpan ForeignWork;
            internal bool Attempted;
            internal bool Retry2035Allowed;
            internal TimeSpan RetryNotBefore;
            internal int TraceAttempts;
        }

        private sealed class AutomaticKktProgress
        {
            internal LmGatewayKkt Kkt;
            internal string Target;
            internal string LastReason;
            internal bool FinalReadDone;
            internal bool PollScheduled;
            internal TimeSpan NextPollAt;
            internal bool Finished;
        }

        private sealed class AutomaticWaitTimeoutException : Exception
        {
        }

        private async Task<T> RunWithinAutomaticBudgetAsync<T>(TimeSpan timeout, CancellationToken cancellation,
            Func<CancellationToken, Task<T>> action)
        {
            using (var budget = CancellationTokenSource.CreateLinkedTokenSource(cancellation))
            {
                if (timeout > TimeSpan.Zero) budget.CancelAfter(timeout);
                else budget.Cancel();
                try
                {
                    return await action(budget.Token).ConfigureAwait(true);
                }
                catch (OperationCanceledException)
                {
                    cancellation.ThrowIfCancellationRequested();
                    if (budget.IsCancellationRequested) throw new AutomaticWaitTimeoutException();
                    throw;
                }
            }
        }

        private TimeSpan ReadAutomaticTargetElapsed(System.Diagnostics.Stopwatch startup, AutomaticTargetWaitState state)
        {
            TimeSpan elapsed = ReadAutomaticWaitElapsed(startup) - state.StartedAt - state.ForeignWork;
            return elapsed < TimeSpan.Zero ? TimeSpan.Zero : elapsed;
        }

        private static void RecordAutomaticForeignWork(IDictionary<string, AutomaticTargetWaitState> states,
            string target, TimeSpan startedAt, TimeSpan finishedAt)
        {
            TimeSpan work = finishedAt - startedAt;
            if (work <= TimeSpan.Zero) return;
            foreach (var pair in states)
            {
                if (string.Equals(pair.Key, target, StringComparison.OrdinalIgnoreCase)) continue;
                pair.Value.ForeignWork += work;
            }
        }

        private async Task FinishAutomaticModulesAsync(IList<LmGatewayKkt> kkts, IDictionary<string, string> targets,
            LocalModuleMsiPlan plan, FullAutomaticLocalSetupOutcome outcome, CancellationToken cancellation)
        {
            var localPorts = plan.CreateTargetApiPortMap();
            var routes = new Dictionary<string, string>();
            foreach (var kkt in kkts)
            {
                string address;
                if (!targets.TryGetValue(KktLmStore.Key(kkt), out address) || string.IsNullOrEmpty(address))
                    address = LocalModuleTargetAddress.Key(LocalModuleTargetAddress.Local, localPorts[kkt.KktInn]);
                routes.Add(kkt.KktSerial, LmCatalog.Normalize(address));
            }

            var startup = System.Diagnostics.Stopwatch.StartNew();
            var targetStates = new Dictionary<string, AutomaticTargetWaitState>(StringComparer.OrdinalIgnoreCase);
            var progresses = new List<AutomaticKktProgress>();
            foreach (var kkt in kkts)
                progresses.Add(new AutomaticKktProgress { Kkt = kkt, Target = routes[kkt.KktSerial] });

            int unfinished = progresses.Count;
            while (unfinished > 0)
            {
                cancellation.ThrowIfCancellationRequested();
                foreach (var progress in progresses)
                {
                    if (progress.Finished) continue;
                    AutomaticTargetWaitState state;
                    if (!targetStates.TryGetValue(progress.Target, out state))
                    {
                        state = new AutomaticTargetWaitState();
                        state.StartedAt = ReadAutomaticWaitElapsed(startup);
                        targetStates.Add(progress.Target, state);
                        TraceDecision("Ожидание ЛМ: старт; " + TraceKktCom(progress.Kkt) +
                            " · ЛМ " + progress.Target +
                            " · ЕСМ " + (progress.Kkt.EsmVersion ?? string.Empty) +
                            " · бюджет 180 с.");
                    }
                    TimeSpan now = ReadAutomaticWaitElapsed(startup);
                    if (progress.PollScheduled && now < progress.NextPollAt) continue;
                    progress.PollScheduled = false;
                    string result = null;
                    TimeSpan workStarted = ReadAutomaticWaitElapsed(startup);
                    try
                    {
                        _statusLabel.Text = "ККТ " + progress.Kkt.KktSerial + " · проверяем привязку и состояние ЛМ " +
                            progress.Target + "…";
                        result = await StepAutomaticModuleAsync(progress, kkts, routes, startup, state, cancellation);
                        if (result != null && result == "Идёт инициализация") outcome.EsmLocalModulePendingCount++;
                    }
                    catch (Exception ex)
                    {
                        cancellation.ThrowIfCancellationRequested();
                        result = SensitiveDataMasker.Mask(ex.Message);
                        TraceDecision("Проверка ЛМ: ошибка; " + TraceKktCom(progress.Kkt) +
                            " · ЛМ " + progress.Target + " · " + ex.GetType().Name +
                            ": " + result);
                        outcome.Complete = false;
                        outcome.IncompleteReason = "проверьте результат по кассам";
                        outcome.FailedSerials.Add(progress.Kkt.KktSerial);
                    }
                    finally
                    {
                        RecordAutomaticForeignWork(targetStates, progress.Target, workStarted,
                            ReadAutomaticWaitElapsed(startup));
                    }
                    if (result == null) continue;
                    progress.Finished = true;
                    unfinished--;
                    outcome.KktStates[progress.Kkt.KktSerial] = result;
                    AutomaticTargetWaitState traceWaitState;
                    int traceAttempts = targetStates.TryGetValue(progress.Target, out traceWaitState)
                        ? traceWaitState.TraceAttempts : 0;
                    TraceDecision("Автомат: итог на ККТ; " + TraceKktCom(progress.Kkt) +
                        " · ЛМ " + progress.Target + " · попыток " + traceAttempts +
                        " · " + result + ".");
                    outcome.EsmLines.Add("ККТ " + progress.Kkt.KktSerial + " · ИНН " + progress.Kkt.KktInn +
                        " · ЛМ " + progress.Target + " · " + result);
                }
                if (unfinished == 0) break;
                TimeSpan? earliest = null;
                foreach (var progress in progresses)
                {
                    if (progress.Finished) continue;
                    if (!progress.PollScheduled) continue;
                    if (!earliest.HasValue || progress.NextPollAt < earliest.Value) earliest = progress.NextPollAt;
                }
                TimeSpan current = ReadAutomaticWaitElapsed(startup);
                if (!earliest.HasValue || earliest.Value <= current) continue;
                await WaitAutomaticModuleAsync(earliest.Value - current, cancellation);
            }
        }

        private async Task<string> ReadOtherLmRouteAsync(string url, LmGatewayKkt kkt, string target,
            CancellationToken cancellation)
        {
            var esm = await _readbackWorkflow.ReadStatusAsync(url, kkt, null, cancellation);
            if (!esm.IsAvailable)
                return "ККТ " + kkt.KktSerial + " · " + esm.Details;
            var proof = await ReadGuidedProofAsync(kkt, cancellation, checkDriver: false, identity: esm);
            if (string.IsNullOrEmpty(target) || LmCatalog.Normalize(proof.ControllerTarget) != target)
                throw new InvalidDataException("ККТ " + kkt.KktSerial + " · контроллер направлен на " +
                    (string.IsNullOrEmpty(proof.ControllerTarget) ? "не подтверждённый адрес" : proof.ControllerTarget) +
                    ", ожидается " + target + ".");
            RequireBoundRouteIdentity(kkt, target, esm, proof);
            return null;
        }

        // A successful binding request can still leave two KKT pointing to the same LM in ESM.
        private async Task<string> CheckOtherLmRoutesAsync(string url, LmGatewayKkt selected, string target,
            IList<LmGatewayKkt> kkts, IDictionary<string, string> routes, CancellationToken cancellation)
        {
            foreach (var other in kkts)
            {
                if (other.KktInn == selected.KktInn) continue;
                string expected;
                if (routes == null || !routes.TryGetValue(other.KktSerial, out expected))
                    expected = GuidedTarget(other);
                expected = LmCatalog.Normalize(expected);
                if (expected == target)
                {
                    TraceDecision("Отказ инициализации: один ЛМ " + target + " назначен двум ИНН (" +
                        (selected.KktInn ?? string.Empty) + " и " + (other.KktInn ?? string.Empty) + ").");
                    throw new InvalidOperationException("Один ЛМ " + target + " назначен двум ИНН. Инициализация остановлена.");
                }
                if (string.IsNullOrEmpty(expected))
                {
                    TraceDecision("Отказ инициализации: не подтверждён маршрут ККТ " + other.KktSerial +
                        " с другим ИНН " + (other.KktInn ?? string.Empty) + ".");
                    throw new InvalidOperationException("Не подтверждён маршрут ККТ " + other.KktSerial + " с другим ИНН. Инициализация остановлена.");
                }
                string waitReason;
                try { waitReason = await ReadOtherLmRouteAsync(url, other, expected, cancellation); }
                catch (InvalidDataException ex)
                {
                    TraceDecision("Ожидание ЛМ: маршрут другой ККТ " + other.KktSerial +
                        " (ИНН " + (other.KktInn ?? string.Empty) + ", ожидался ЛМ " + expected +
                        ") не подтверждён: " + SensitiveDataMasker.Mask(ex.Message));
                    throw new InvalidOperationException("Запуск отложен из-за другой кассы. " + ex.Message, ex);
                }
                if (waitReason != null)
                {
                    TraceDecision("Ожидание ЛМ: другая ККТ " + other.KktSerial +
                        " (ИНН " + (other.KktInn ?? string.Empty) + ", ЛМ " + expected +
                        ") ещё не подтверждена: " + SensitiveDataMasker.Mask(waitReason));
                    return waitReason;
                }
            }
            return null;
        }

        private static InvalidOperationException AutomaticBoundaryFailure(string target, string lastReason)
        {
            TraceDecision("Бюджет 3 минуты исчерпан: готовность ЛМ " + target +
                " не подтверждена; причина: " +
                (lastReason ?? ("ЛМ " + target + " не готов к инициализации.")));
            return new InvalidOperationException("За 3 минуты не удалось подтвердить готовность к инициализации. " +
                (lastReason ?? ("ЛМ " + target + " не готов к инициализации.")));
        }

        private string EvaluateAutomaticModuleObservation(LmGatewayKkt kkt, string target,
            LmGatewayReadbackObservation observed, bool atBoundary, string lastReason, out string waitReason)
        {
            waitReason = null;
            if (observed == null || !observed.IsAvailable)
            {
                if (atBoundary) throw AutomaticBoundaryFailure(target, lastReason);
                waitReason = "Ждём ответа по ЛМ " + target + ". " + (observed == null ? "" : observed.Details);
                return null;
            }
            RecordLmState(kkt, observed);
            if (!MatchesLm(observed, target))
                throw new InvalidOperationException("Не подтверждён адрес выбранного ЛМ. " + observed.Details);
            if (MatchesReadyLm(observed, target)) return "ЛМ готов";
            if (string.Equals(observed.LmStatus, "initialization", StringComparison.OrdinalIgnoreCase))
                return "Идёт инициализация";
            if (!string.Equals(observed.LmStatus, "not_configured", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException(LmContourReadbackPolicy.DescribeStatus(observed.LmStatus));
            if (atBoundary) throw AutomaticBoundaryFailure(target, lastReason);
            return null;
        }

        private string FinishAutomaticModuleObservationAtBoundary(LmGatewayKkt kkt, string target,
            LmGatewayReadbackObservation observed, string lastReason)
        {
            string waitReason;
            return EvaluateAutomaticModuleObservation(kkt, target, observed, true, lastReason, out waitReason);
        }

        private async Task<string> FinishAutomaticModuleAtBoundaryAsync(LmGatewayKkt kkt, string target,
            AutomaticKktProgress progress, string lastReason, CancellationToken cancellation)
        {
            if (progress.FinalReadDone) throw AutomaticBoundaryFailure(target, lastReason);
            progress.FinalReadDone = true;
            TraceDecision("Бюджет ожидания ЛМ: финальная проверка; " + TraceKktCom(kkt) +
                " · ЛМ " + target + " · последняя причина: " + (lastReason ?? string.Empty) + ".");
            string url = _baseUrlProvider();
            LmGatewayReadbackObservation observed;
            try
            {
                observed = await RunWithinAutomaticBudgetAsync(TimeSpan.FromSeconds(4), cancellation,
                    delegate(CancellationToken readCancellation)
                    {
                        return ReadBoundModuleAsync(url, kkt, target, readCancellation);
                    });
            }
            catch (AutomaticWaitTimeoutException)
            {
                throw AutomaticBoundaryFailure(target, lastReason);
            }
            return FinishAutomaticModuleObservationAtBoundary(kkt, target, observed, lastReason);
        }

        private async Task<string> StepAutomaticModuleAsync(AutomaticKktProgress progress,
            IList<LmGatewayKkt> kkts, IDictionary<string, string> routes, System.Diagnostics.Stopwatch startup,
            AutomaticTargetWaitState state, CancellationToken cancellation)
        {
            LmGatewayKkt kkt = progress.Kkt;
            string target = progress.Target;
            state.TraceAttempts++;
            string url = _baseUrlProvider();
            var limit = TimeSpan.FromMinutes(3);
            TimeSpan elapsed = ReadAutomaticTargetElapsed(startup, state);
            TimeSpan remaining = limit - elapsed;
            if (remaining <= TimeSpan.Zero)
                return await FinishAutomaticModuleAtBoundaryAsync(kkt, target, progress, progress.LastReason, cancellation);

            LmGatewayReadbackObservation observed = null;
            bool readTimedOut = false;
            try
            {
                observed = await RunWithinAutomaticBudgetAsync(remaining, cancellation,
                    delegate(CancellationToken readCancellation)
                    {
                        return ReadBoundModuleAsync(url, kkt, target, readCancellation);
                    });
            }
            catch (AutomaticWaitTimeoutException)
            {
                readTimedOut = true;
                TraceDecision("Бюджет ожидания ЛМ: чтение состояния не уложилось в остаток бюджета; " +
                    TraceKktCom(kkt) + " · ЛМ " + target + ".");
            }
            if (readTimedOut)
                return await FinishAutomaticModuleAtBoundaryAsync(kkt, target, progress, progress.LastReason, cancellation);

            elapsed = ReadAutomaticTargetElapsed(startup, state);
            if (elapsed >= limit)
            {
                progress.FinalReadDone = true;
                return FinishAutomaticModuleObservationAtBoundary(kkt, target, observed, progress.LastReason);
            }

            string waitReason;
            string result = EvaluateAutomaticModuleObservation(kkt, target, observed, false, progress.LastReason, out waitReason);
            if (result != null) return result;
            string reason = waitReason;
            if (reason == null)
            {
                elapsed = ReadAutomaticTargetElapsed(startup, state);
                remaining = limit - elapsed;
                if (remaining <= TimeSpan.Zero)
                    return await FinishAutomaticModuleAtBoundaryAsync(kkt, target, progress, progress.LastReason, cancellation);
                bool routeTimedOut = false;
                try
                {
                    reason = await RunWithinAutomaticBudgetAsync(remaining, cancellation,
                        delegate(CancellationToken readCancellation)
                        {
                            return CheckOtherLmRoutesAsync(url, kkt, target, kkts, routes, readCancellation);
                        });
                }
                catch (AutomaticWaitTimeoutException)
                {
                    routeTimedOut = true;
                    TraceDecision("Бюджет ожидания ЛМ: проверка маршрутов других ККТ не уложилась в остаток бюджета; " +
                        TraceKktCom(kkt) + " · ЛМ " + target + ".");
                }
                if (routeTimedOut)
                    return await FinishAutomaticModuleAtBoundaryAsync(kkt, target, progress, progress.LastReason, cancellation);

                elapsed = ReadAutomaticTargetElapsed(startup, state);
                remaining = limit - elapsed;
                if (remaining <= TimeSpan.Zero)
                    return await FinishAutomaticModuleAtBoundaryAsync(kkt, target, progress, progress.LastReason, cancellation);
                if (reason == null)
                {
                    TimeSpan nowBeforeInit = ReadAutomaticWaitElapsed(startup);
                    if (state.Attempted && !state.Retry2035Allowed)
                    {
                        TraceDecision("Повтор инициализации запрещён: запрос по адресу " + target +
                            " уже отправлен; " + TraceKktCom(kkt) + ".");
                        throw new InvalidOperationException("Запрос по этому адресу уже отправлен. Проверьте состояние ЛМ.");
                    }
                    if (state.Attempted && state.Retry2035Allowed && nowBeforeInit < state.RetryNotBefore)
                    {
                        TimeSpan waitRetry = state.RetryNotBefore - nowBeforeInit;
                        int waitRetrySeconds = (int)Math.Ceiling(waitRetry.TotalSeconds);
                        reason = "ЕСМ 2035 · повторная проверка ЛМ " + target + " не раньше чем через " +
                            waitRetrySeconds.ToString(CultureInfo.InvariantCulture) + " с";
                        TraceDecision("ЕСМ 2035: повторная проверка ЛМ " + target + " отложена на " +
                            waitRetrySeconds.ToString(CultureInfo.InvariantCulture) + " с; " + TraceKktCom(kkt) + ".");
                    }
                    else
                    {
                        bool markedAttempt = false;
                        bool previousAttempted = state.Attempted;
                        bool previousRetryAllowed = state.Retry2035Allowed;
                        result = null;
                        bool initTimedOut = false;
                        try
                        {
                            result = await RunWithinAutomaticBudgetAsync(remaining, cancellation,
                                delegate(CancellationToken readCancellation)
                                {
                                    return TryInitializeAutomaticModuleAsync(
                                        url, kkt, target, cancellation, readCancellation,
                                        delegate
                                        {
                                            TimeSpan current = ReadAutomaticTargetElapsed(startup, state);
                                            return current < limit && !readCancellation.IsCancellationRequested;
                                        },
                                        delegate
                                        {
                                            if (state.Attempted && !state.Retry2035Allowed)
                                            {
                                                TraceDecision("Повтор инициализации запрещён перед отправкой: " +
                                                    TraceKktCom(kkt) + " · ЛМ " + target + ".");
                                                throw new InvalidOperationException("Запрос по этому адресу уже отправлен. Проверьте состояние ЛМ.");
                                            }
                                            state.Attempted = true;
                                            state.Retry2035Allowed = false;
                                            markedAttempt = true;
                                        },
                                        delegate
                                        {
                                            if (!markedAttempt) return;
                                            state.Attempted = previousAttempted;
                                            state.Retry2035Allowed = previousRetryAllowed;
                                            markedAttempt = false;
                                        });
                                });
                        }
                        catch (AutomaticWaitTimeoutException)
                        {
                            initTimedOut = true;
                            TraceDecision("Бюджет ожидания ЛМ: запуск инициализации не уложился в остаток бюджета; " +
                                TraceKktCom(kkt) + " · ЛМ " + target + ".");
                        }
                        catch (LmInitializationNotSentException ex)
                        {
                            reason = SensitiveDataMasker.Mask(ex.Message);
                            TraceDecision("Инициализация не отправлена: " + TraceKktCom(kkt) +
                                " · ЛМ " + target + " · причина: " + reason + ".");
                        }
                        if (initTimedOut)
                            return await FinishAutomaticModuleAtBoundaryAsync(kkt, target, progress, progress.LastReason, cancellation);
                        if (result != null) return result;
                        if (reason == null)
                        {
                            state.Retry2035Allowed = true;
                            state.RetryNotBefore = ReadAutomaticWaitElapsed(startup).Add(TimeSpan.FromSeconds(15));
                            reason = "ЕСМ 2035 · клиент не инициализирован. Повторно проверяем ЛМ " + target;
                            TraceDecision("ЕСМ 2035: клиент не инициализирован; повторная проверка ЛМ " +
                                target + " разрешена через 15 с; " + TraceKktCom(kkt) + ".");
                        }
                    }
                }
            }

            if (reason != progress.LastReason)
            {
                TraceDecision("Ожидание ЛМ: " + TraceKktCom(kkt) +
                    " · ЛМ " + target + " · причина: " + reason +
                    " · попытка " + state.TraceAttempts +
                    " · прошло " + (int)elapsed.TotalSeconds + " из 180 с" +
                    " · 2035-повтор " + (state.Retry2035Allowed ? "разрешён" : "не разрешён") + ".");
                Log("ККТ " + kkt.KktSerial + " · " + reason + " (до 3 минут)." + Environment.NewLine);
                progress.LastReason = reason;
            }
            elapsed = ReadAutomaticTargetElapsed(startup, state);
            remaining = limit - elapsed;
            if (remaining <= TimeSpan.Zero)
                return await FinishAutomaticModuleAtBoundaryAsync(kkt, target, progress, progress.LastReason, cancellation);
            _statusLabel.Text = reason + " · " + (int)elapsed.TotalSeconds + " из 180 с.";
            TimeSpan now = ReadAutomaticWaitElapsed(startup);
            TimeSpan delay = TimeSpan.FromSeconds(5);
            if (state.Retry2035Allowed && state.RetryNotBefore > now)
                delay = state.RetryNotBefore - now;
            if (delay.TotalSeconds > remaining.TotalSeconds) delay = remaining;
            if (delay <= TimeSpan.Zero) delay = remaining;
            progress.NextPollAt = now + delay;
            progress.PollScheduled = true;
            return null;
        }

        private async Task RequireUnconfiguredLmAsync(string url, LmGatewayKkt kkt, string target,
            CancellationToken cancellation)
        {
            var current = await ReadBoundModuleAsync(url, kkt, target, cancellation);
            if (!MatchesLm(current, target) || !string.Equals(current.LmStatus, "not_configured", StringComparison.OrdinalIgnoreCase))
            {
                TraceDecision("Отказ инициализации: " + TraceKktCom(kkt) +
                    " · ожидался ненастроенный ЛМ " + target +
                    " · фактически: ЛМ " + (current.LmAddress ?? string.Empty) + ":" + (current.LmPort ?? string.Empty) +
                    " состояние " + (current.LmStatus ?? string.Empty) +
                    " · " + SensitiveDataMasker.Mask(current.Details));
                throw new InvalidOperationException("Инициализация остановлена. Ожидался ненастроенный ЛМ " + target + ". " + current.Details);
            }
        }

        private Task<ApiResponse> InitializeAutomaticLmAsync(string url, string instanceId,
            CancellationToken cancellation, CancellationToken preRequestCancellation, Func<bool> canSend)
        {
            var budgeted = _apiClient as ITspiotApiClientWithLmInitializationBudget;
            if (budgeted != null)
                return budgeted.InitializeLmAsync(url, instanceId, cancellation, preRequestCancellation, canSend);
            return _apiClient.InitializeLmAsync(url, instanceId, cancellation);
        }

        private async Task<string> TryInitializeAutomaticModuleAsync(string url, LmGatewayKkt kkt,
            string target, CancellationToken cancellation, CancellationToken preRequestCancellation,
            Func<bool> budgetAvailable, Action markAttempt, Action releaseAttempt)
        {
            return await WithConnectedKktAsync(url, kkt, preRequestCancellation, async fresh =>
            {
                Version version;
                if (!Version.TryParse(fresh.EsmVersion, out version) || version < new Version(1, 6, 4, 3))
                {
                    TraceDecision("Отказ инициализации: " + TraceKktCom(fresh) +
                        " · версия ЕСМ " + (fresh.EsmVersion ?? "не указана") +
                        " ниже 1.6.4.3.");
                    throw new InvalidOperationException("Для запуска инициализации нужен ЕСМ 1.6.4.3 или новее. Проверьте версию ЕСМ.");
                }
                await RequireUnconfiguredLmAsync(url, fresh, target, preRequestCancellation);
                preRequestCancellation.ThrowIfCancellationRequested();
                cancellation.ThrowIfCancellationRequested();
                if (budgetAvailable != null && !budgetAvailable())
                {
                    TraceDecision("Отказ инициализации: бюджет 3 минуты исчерпан до отправки; " +
                        TraceKktCom(fresh) + " · ЛМ " + target + ".");
                    throw new InvalidOperationException(
                        "За 3 минуты не удалось подтвердить готовность к инициализации. ЛМ " + target + " не инициализирован.");
                }
                _statusLabel.Text = "ККТ " + kkt.KktSerial + " · запускаем инициализацию ЛМ " + target + "…";
                if (markAttempt != null) markAttempt();
                TraceDecision("Запрос инициализации ЛМ: отправка; " + TraceKktCom(fresh) +
                    " · ЛМ " + target + " · ЕСМ " + (fresh.EsmVersion ?? string.Empty) + ".");
                ApiResponse response = null;
                LmGatewayReadbackObservation after = null;
                string message = null;
                try
                {
                    try
                    {
                        response = await InitializeAutomaticLmAsync(url, fresh.InstanceId, cancellation,
                            preRequestCancellation, budgetAvailable);
                    }
                    catch (LmInitializationNotSentException)
                    {
                        if (releaseAttempt != null) releaseAttempt();
                        throw;
                    }
                    // Only an explicit rejection permits retry after another KKT, route and LM check.
                    if (response != null && !response.IsConnectionFailure && response.StatusCode == 500 &&
                        TspiotErrorDecoder.ContainsErrorCode(response.ResponseBody, 2035))
                    {
                        TraceDecision("ЕСМ 2035: запрос инициализации отклонён (HTTP 500); " +
                            TraceKktCom(fresh) + " · ЛМ " + target +
                            " · повтор разрешён после повторной проверки состояния.");
                        return null;
                    }
                    message = await _readbackWorkflow.ReadInitializationResultAsync(url, kkt, response, cancellation,
                        value => after = value);
                    if (after != null)
                    {
                        after = await ReadBoundModuleAsync(url, fresh, target, cancellation, esm: after);
                        RecordLmState(kkt, after);
                        message = "ЕСМ принял запрос. " + after.Details;
                    }
                }
                catch (OperationCanceledException)
                {
                    cancellation.ThrowIfCancellationRequested();
                    TraceDecision("Неизвестный исход инициализации ЛМ: ответ ЕСМ не получен; " +
                        TraceKktCom(kkt) + " · ЛМ " + target +
                        " · повтор без проверки состояния запрещён.");
                    throw new InvalidOperationException("Ответ ЕСМ не получен. Перед повтором проверьте состояние ЛМ диагностикой.");
                }
                TraceDecision("Итог запроса инициализации ЛМ: " + TraceKktCom(kkt) +
                    " · ЛМ " + target +
                    " · HTTP " + (response == null ? "нет ответа" : response.StatusCode.ToString(CultureInfo.InvariantCulture)) +
                    " · состояние " + (after == null ? "не прочитано" :
                        ((after.LmStatus ?? string.Empty) + " · " + (after.LmAddress ?? string.Empty) + ":" +
                        (after.LmPort ?? string.Empty) +
                        (string.IsNullOrEmpty(after.LmVersion) ? string.Empty : " · версия " + after.LmVersion))) +
                    " · " + (message ?? string.Empty) + ".");
                if (MatchesReadyLm(after, target)) return "ЛМ готов";
                if (MatchesLm(after, target) && string.Equals(after.LmStatus, "initialization", StringComparison.OrdinalIgnoreCase) ||
                    response != null && response.StatusCode == 409 && TspiotErrorDecoder.ContainsErrorCode(response.ResponseBody, 2073))
                    return "Идёт инициализация";
                throw new InvalidOperationException(message);
            });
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
                TraceDecision("Диск установки: отказ; системный диск " + systemVolume +
                    ", нужно " + (required / 1048576L).ToString(CultureInfo.InvariantCulture) +
                    " МиБ, свободно " + (free / 1048576L).ToString(CultureInfo.InvariantCulture) + " МиБ.");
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
                string endpoint;
                if (remote.TryGetValue(KktLmStore.Key(kkt), out endpoint) && !string.IsNullOrEmpty(endpoint))
                    lines.Append(endpoint).Append(" · готовый ЛМ");
                else if (assignments.TryGetValue(kkt.KktInn, out item))
                {
                    lines.Append("127.0.0.1:").Append(item.ApiPort).Append(" · ");
                    if (!describedInns.Add(item.Inn)) lines.Append("общий ЛМ");
                    else if (IsModuleAlreadyInstalled(item, inventory)) lines.Append("использовать установленный ЛМ");
                    else lines.Append("установить ЛМ");
                }
                else if (remote.TryGetValue(kkt.KktInn, out endpoint))
                    lines.Append(endpoint).Append(" · готовый ЛМ");
                else throw new InvalidOperationException("Не выбрано размещение ЛМ для ККТ " + kkt.KktSerial);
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
            TraceDecision("Этап MSI ЛМ ЧЗ: старт; назначений " + plan.Assignments.Count +
                " · установка разрешена=" + installationApproved +
                " · " + TraceMsiSelection() + ".");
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
            TraceDecision("Этап MSI ЛМ ЧЗ: итог; успешно " + succeeded + ", ошибок " + failed +
                ", всего " + result.LocalModuleMsiItems.Count + ".");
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
                        RemoteAddress = existing == null && !LocalModuleServerKey.IsServerKey(assignment.Inn)
                            ? LocalModuleTargetAddress.Local : "LocalSubnet",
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
            else if (stage == LmAutomaticSetupStage.InitializationDeferred && FmuApiMode)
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
