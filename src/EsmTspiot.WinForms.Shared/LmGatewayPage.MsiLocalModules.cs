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
        internal bool WaitStopped { get; set; }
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
                    state = existing ? "Адрес ЛМ учтён; контроллеры пропущены"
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
                text.Append("Контроллеры и привязка к ЕСМ пропущены. Готовность ЛМ не проверялась. " +
                    "Установите и настройте FMU-API отдельно, затем проверьте инициализацию ЛМ.");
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
        internal event Action<string, string, string> AutomaticRowChanged;
        internal event Action<bool, FullAutomaticLocalSetupOutcome> AutomaticWaitChanged;

        private void ReportAutomaticRow(string serial, string phase, string next)
        {
            if (AutomaticRowChanged != null && !IsDisposed && !Disposing)
                AutomaticRowChanged(serial, phase, next);
        }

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
            AutomaticIssueSerial = null;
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
                InvalidateLmReading(kkt.KktSerial);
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
                    delegate(LmAutomaticSetupStage stage)
                    {
                        ReportFullAutomaticStage(stage);
                        if (!automatic) return;
                        if (stage == LmAutomaticSetupStage.LocalModuleEnsure)
                            foreach (var kkt in registeredKkts)
                                ReportAutomaticRow(kkt.KktSerial, outcome.RemoteSerials.Contains(kkt.KktSerial)
                                    ? "Адрес ЛМ выбран" : "Подготовка ЛМ", "Дождитесь окончания этапа");
                        if (stage == LmAutomaticSetupStage.ControllerEnsure || stage == LmAutomaticSetupStage.EsmBinding)
                            foreach (var kkt in pending)
                                ReportAutomaticRow(kkt.KktSerial, stage == LmAutomaticSetupStage.ControllerEnsure
                                    ? "Настройка контроллера" : "Привязка к ЕСМ", "Дождитесь окончания записи");
                    },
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
            if (IsDisposed || Disposing) return outcome;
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
            {
                if (AutomaticWaitChanged != null) AutomaticWaitChanged(true, null);
                try
                {
                    await FinishAutomaticModulesAsync(registeredKkts, targets, plan, outcome, cancellation);
                }
                catch (OperationCanceledException)
                {
                    outcome.Cancelled = true;
                    outcome.Complete = false;
                    outcome.WaitStopped = true;
                    outcome.IncompleteReason = "ожидание остановлено. Перед повтором проверьте состояние ЛМ";
                    throw;
                }
                finally
                {
                    if (AutomaticWaitChanged != null)
                        AutomaticWaitChanged(false, outcome.Cancelled ? outcome : null);
                }
            }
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

        private const string AutomaticLmReadyText = "ЛМ готов";
        private const string AutomaticLmPendingText = "Идёт инициализация";
        private const string AutomaticLmInitializationStartedText = "Инициализация началась";
        private static readonly TimeSpan AutomaticWaitLimit = TimeSpan.FromMinutes(3);
        private static readonly TimeSpan AutomaticControlledRetryInterval = TimeSpan.FromSeconds(60);
        private const int AutomaticControlledRetryLimit = 2;

        // История отправок живёт на странице. Закрытие программы не даёт сведений об исходе запроса.
        private readonly System.Diagnostics.Stopwatch _automaticClock = System.Diagnostics.Stopwatch.StartNew();
        private readonly Dictionary<string, AutomaticTargetWaitState> _automaticRequests =
            new Dictionary<string, AutomaticTargetWaitState>(StringComparer.OrdinalIgnoreCase);

        private sealed class AutomaticTargetWaitState
        {
            internal string Inn;
            internal string ModuleId;
            internal bool IdentityChanged;
            internal bool ReadOnly;
            internal TimeSpan StartedAt;
            internal TimeSpan ForeignWork;
            internal bool Attempted;
            internal bool Retry2035Allowed;
            internal TimeSpan RetryNotBefore;
            internal int TraceAttempts;
            internal bool SharedTarget;
            internal bool HasAcceptedPost;
            internal TimeSpan FirstAcceptedPostAt;
            internal TimeSpan LastAttemptPostAt;
            internal bool SendOutcomeUnknown;
            internal bool ConfirmedStartOrReady;
            internal int ControlledRetries;
            internal int NotConfiguredReads;
            internal TimeSpan? FirstNotConfiguredReadAt;
            internal TimeSpan? LastNotConfiguredReadAt;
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
            internal bool Started;
        }

        private static string WaitStatus(AutomaticTargetWaitState state, bool started)
        {
            if (state != null)
            {
                if (state.IdentityChanged) return "Сменился экземпляр ЛМ";
                if (state.SendOutcomeUnknown) return "Исход запроса неизвестен";
                if (state.Retry2035Allowed) return "ЕСМ отклонил запрос (2035)";
                if (state.HasAcceptedPost) return "ЕСМ принял запрос. Ждём ЛМ";
            }
            return started ? "Ждём ответ ЛМ" : "Проверка в очереди";
        }

        private void ReportAutomaticWait(AutomaticKktProgress progress, AutomaticTargetWaitState state, bool shared)
        {
            ReportAutomaticRow(progress.Kkt.KktSerial, (shared ? "Общий ЛМ " : "ЛМ ") + progress.Target,
                WaitStatus(state, progress.Started));
        }

        private sealed class AutomaticInitializationAttempt
        {
            internal string Result;
            internal bool Explicit2035;
            internal bool TimedOut;
            internal bool NotSent;
            internal string WaitReason;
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

        private TimeSpan ReadAutomaticBudgetElapsed(System.Diagnostics.Stopwatch startup, AutomaticTargetWaitState state)
        {
            TimeSpan elapsed = ReadAutomaticTargetElapsed(startup, state);
            if (!state.HasAcceptedPost) return elapsed;
            TimeSpan sinceAccepted = elapsed - state.FirstAcceptedPostAt;
            return sinceAccepted < TimeSpan.Zero ? TimeSpan.Zero : sinceAccepted;
        }

        private TimeSpan ReadAutomaticBudgetRemaining(System.Diagnostics.Stopwatch startup,
            AutomaticTargetWaitState state, TimeSpan limit)
        {
            TimeSpan remaining = limit - ReadAutomaticBudgetElapsed(startup, state);
            return remaining < TimeSpan.Zero ? TimeSpan.Zero : remaining;
        }

        private static void RecordAcceptedNotConfiguredRead(AutomaticTargetWaitState state, TimeSpan targetNow)
        {
            if (state.LastNotConfiguredReadAt.HasValue && targetNow <= state.LastNotConfiguredReadAt.Value)
                return;
            if (!state.FirstNotConfiguredReadAt.HasValue)
                state.FirstNotConfiguredReadAt = targetNow;
            state.LastNotConfiguredReadAt = targetNow;
            state.NotConfiguredReads++;
        }

        private static void MarkAcceptedPost(AutomaticTargetWaitState state, TimeSpan targetNow)
        {
            if (!state.HasAcceptedPost)
            {
                state.FirstAcceptedPostAt = targetNow;
                state.HasAcceptedPost = true;
            }
            state.LastAttemptPostAt = targetNow;
            state.Attempted = true;
            state.Retry2035Allowed = false;
            state.NotConfiguredReads = 0;
            state.FirstNotConfiguredReadAt = null;
            state.LastNotConfiguredReadAt = null;
        }

        private static bool HasSpacedNotConfiguredReads(AutomaticTargetWaitState state)
        {
            return state.NotConfiguredReads >= 2 &&
                state.FirstNotConfiguredReadAt.HasValue && state.LastNotConfiguredReadAt.HasValue &&
                state.LastNotConfiguredReadAt.Value > state.FirstNotConfiguredReadAt.Value;
        }

        private static bool CanRetryAcceptedNotConfigured(AutomaticTargetWaitState state, TimeSpan targetNow,
            out string reason)
        {
            reason = null;
            if (!state.HasAcceptedPost) return false;
            if (state.SendOutcomeUnknown)
            {
                reason = "исход предыдущей отправки на этот ЛМ неизвестен";
                return false;
            }
            if (state.ConfirmedStartOrReady)
            {
                reason = "старт или готовность ЛМ уже подтверждены другой ККТ";
                return false;
            }
            if (state.ControlledRetries >= AutomaticControlledRetryLimit)
            {
                reason = "лимит контролируемых повторов " + AutomaticControlledRetryLimit + " исчерпан";
                return false;
            }
            TimeSpan sinceAttempt = targetNow - state.LastAttemptPostAt;
            if (sinceAttempt < AutomaticControlledRetryInterval)
            {
                int wait = (int)Math.Ceiling((AutomaticControlledRetryInterval - sinceAttempt).TotalSeconds);
                reason = "ждём " + wait.ToString(CultureInfo.InvariantCulture) +
                    " с после POST инициализации";
                return false;
            }
            if (!HasSpacedNotConfiguredReads(state))
            {
                reason = "нужны минимум два разнесённых прямых чтения not_configured (сейчас " +
                    state.NotConfiguredReads.ToString(CultureInfo.InvariantCulture) + ")";
                return false;
            }
            return true;
        }

        private static string DescribeAcceptedPostWait(AutomaticTargetWaitState state, string target,
            TimeSpan targetNow, LmGatewayReadbackObservation observation)
        {
            string status = observation == null || !observation.IsAvailable
                ? (observation == null || string.IsNullOrEmpty(observation.Details)
                    ? "нет ответа ЛМ" : SensitiveDataMasker.Mask(observation.Details))
                : LmContourReadbackPolicy.DescribeStatus(observation.LmStatus);
            string suffix = string.Empty;
            if (state.ControlledRetries < AutomaticControlledRetryLimit)
            {
                TimeSpan sinceAttempt = targetNow - state.LastAttemptPostAt;
                int seconds = (int)Math.Floor(sinceAttempt.TotalSeconds);
                if (seconds < 0) seconds = 0;
                suffix = " · после POST " + seconds.ToString(CultureInfo.InvariantCulture) +
                    " с · повторов " + state.ControlledRetries.ToString(CultureInfo.InvariantCulture) +
                    " из " + AutomaticControlledRetryLimit.ToString(CultureInfo.InvariantCulture);
            }
            else
            {
                suffix = " · лимит повторов исчерпан";
            }
            if (state.SharedTarget) suffix += " · общий ЛМ";
            return "ЕСМ принял запрос инициализации; ждём готовности ЛМ " + target +
                " · " + status + suffix;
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

            var startup = _automaticClock;
            string url = _baseUrlProvider();
            var esm = new Uri(url);
            string destination = esm.Scheme + "://" + LocalModuleTargetAddress.Key(esm.Host, esm.Port) + "/";
            var routeCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            for (int index = 0; index < kkts.Count; index++)
            {
                string route = routes[kkts[index].KktSerial];
                int count;
                routeCounts.TryGetValue(route, out count);
                routeCounts[route] = count + 1;
            }
            var targetStates = new Dictionary<string, AutomaticTargetWaitState>(StringComparer.OrdinalIgnoreCase);
            var progresses = new List<AutomaticKktProgress>();
            foreach (var kkt in kkts)
            {
                var progress = new AutomaticKktProgress { Kkt = kkt, Target = routes[kkt.KktSerial] };
                progresses.Add(progress);
                ReportAutomaticWait(progress, null, routeCounts[progress.Target] > 1);
            }

            try
            {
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
                            if (!_automaticRequests.TryGetValue(destination + progress.Target, out state))
                                state = new AutomaticTargetWaitState { StartedAt = ReadAutomaticWaitElapsed(startup),
                                    Inn = progress.Kkt.KktInn };
                            else if (state.IdentityChanged)
                            {
                                // Новую проверку разрешаем. Переносить INIT прежнего экземпляра на новый нельзя.
                                state.ModuleId = null;
                                state.IdentityChanged = false;
                                state.ReadOnly = true;
                            }
                            int routeCount;
                            state.SharedTarget = routeCounts.TryGetValue(progress.Target, out routeCount) && routeCount > 1;
                            targetStates.Add(progress.Target, state);
                            TraceDecision("Ожидание ЛМ: старт; " + TraceKktCom(progress.Kkt) +
                                " · ЛМ " + progress.Target +
                                " · ЕСМ " + (progress.Kkt.EsmVersion ?? string.Empty) +
                                " · бюджет 180 с" +
                                (state.SharedTarget ? " · общий ЛМ" : string.Empty) + ".");
                        }
                        TimeSpan now = ReadAutomaticWaitElapsed(startup);
                        if (progress.PollScheduled && now < progress.NextPollAt) continue;
                        progress.PollScheduled = false;
                        string result = null;
                        TimeSpan workStarted = ReadAutomaticWaitElapsed(startup);
                        try
                        {
                            progress.Started = true;
                            ReportAutomaticWait(progress, state, state.SharedTarget);
                            _statusLabel.Text = "ККТ " + progress.Kkt.KktSerial + " · проверяем привязку и состояние ЛМ " +
                                progress.Target + "…";
                            if (state.Inn != progress.Kkt.KktInn)
                                throw new InvalidOperationException("Адрес ЛМ назначен другому ИНН. Проверьте привязки касс.");
                            result = await StepAutomaticModuleAsync(progress, url, startup, state, cancellation,
                                routeCancellation => CheckOtherLmRoutesAsync(url, progress.Kkt, progress.Target, kkts, routes, routeCancellation,
                                    other => InvalidateAutomaticResult(outcome, other, "Маршрут кассы больше не подтверждён.")));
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
                            if (!outcome.FailedSerials.Contains(progress.Kkt.KktSerial))
                                outcome.FailedSerials.Add(progress.Kkt.KktSerial);
                            if (state.IdentityChanged)
                                foreach (var other in progresses)
                                    if (other.Target == progress.Target)
                                        InvalidateAutomaticResult(outcome, other.Kkt, result);
                        }
                        finally
                        {
                            if (state.Attempted) _automaticRequests[destination + progress.Target] = state;
                            RecordAutomaticForeignWork(targetStates, progress.Target, workStarted,
                                ReadAutomaticWaitElapsed(startup));
                        }
                        if (result == null)
                        {
                            foreach (var other in progresses)
                                if (!other.Finished && other.Target == progress.Target)
                                    ReportAutomaticWait(other, state, state.SharedTarget);
                            continue;
                        }
                        progress.Finished = true;
                        unfinished--;
                        outcome.KktStates[progress.Kkt.KktSerial] = result;
                        ReportAutomaticRow(progress.Kkt.KktSerial, result, null);
                        AutomaticTargetWaitState traceWaitState;
                        int traceAttempts = targetStates.TryGetValue(progress.Target, out traceWaitState)
                            ? traceWaitState.TraceAttempts : 0;
                        TraceDecision("Автомат: итог на ККТ; " + TraceKktCom(progress.Kkt) +
                            " · ЛМ " + progress.Target + " · попыток " + traceAttempts +
                            " · " + result + ".");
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
            finally
            {
                foreach (var progress in progresses)
                {
                    if (!progress.Finished)
                    {
                        AutomaticTargetWaitState state;
                        targetStates.TryGetValue(progress.Target, out state);
                        outcome.KktStates[progress.Kkt.KktSerial] =
                            (routeCounts[progress.Target] > 1 ? "Общий ЛМ " : "ЛМ ") + progress.Target + " · " +
                            WaitStatus(state, progress.Started) + ". Готовность не подтверждена. Проверьте ЛМ в обзоре.";
                        continue;
                    }
                    string result = outcome.KktStates[progress.Kkt.KktSerial];
                    if (result == AutomaticLmPendingText || result == AutomaticLmInitializationStartedText)
                        outcome.EsmLocalModulePendingCount++;
                    else if (result == AutomaticLmReadyText) outcome.EsmVerifiedCount++;
                    else outcome.EsmAttentionCount++;
                    outcome.EsmLines.Add("ККТ " + progress.Kkt.KktSerial + " · ИНН " + progress.Kkt.KktInn +
                        " · ЛМ " + progress.Target + " · " + result);
                }
            }
        }

        private void InvalidateAutomaticResult(FullAutomaticLocalSetupOutcome outcome, LmGatewayKkt kkt, string reason)
        {
            RecordLmState(kkt, new LmGatewayReadbackObservation());
            string previous;
            if (!outcome.KktStates.TryGetValue(kkt.KktSerial, out previous) ||
                (previous != AutomaticLmReadyText && previous != AutomaticLmPendingText &&
                 previous != AutomaticLmInitializationStartedText)) return;
            outcome.KktStates[kkt.KktSerial] = reason;
            ReportAutomaticRow(kkt.KktSerial, reason, null);
            outcome.Complete = false;
            outcome.IncompleteReason = "проверьте результат по кассам";
            if (!outcome.FailedSerials.Contains(kkt.KktSerial)) outcome.FailedSerials.Add(kkt.KktSerial);
            TraceDecision("Итог ККТ " + kkt.KktSerial + " изменился. " + reason);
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
            IList<LmGatewayKkt> kkts, IDictionary<string, string> routes, CancellationToken cancellation,
            Action<LmGatewayKkt> invalidate = null)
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
                    if (invalidate != null) invalidate(other);
                    TraceDecision("Отказ инициализации: один ЛМ " + target + " назначен двум ИНН (" +
                        (selected.KktInn ?? string.Empty) + " и " + (other.KktInn ?? string.Empty) + ").");
                    throw new InvalidOperationException("Один ЛМ " + target + " назначен двум ИНН. Инициализация остановлена.");
                }
                if (string.IsNullOrEmpty(expected))
                {
                    if (invalidate != null) invalidate(other);
                    TraceDecision("Отказ инициализации: не подтверждён маршрут ККТ " + other.KktSerial +
                        " с другим ИНН " + (other.KktInn ?? string.Empty) + ".");
                    throw new InvalidOperationException("Не подтверждён маршрут ККТ " + other.KktSerial + " с другим ИНН. Инициализация остановлена.");
                }
                string waitReason;
                try { waitReason = await ReadOtherLmRouteAsync(url, other, expected, cancellation); }
                catch (InvalidDataException ex)
                {
                    if (invalidate != null) invalidate(other);
                    TraceDecision("Ожидание ЛМ: маршрут другой ККТ " + other.KktSerial +
                        " (ИНН " + (other.KktInn ?? string.Empty) + ", ожидался ЛМ " + expected +
                        ") не подтверждён: " + SensitiveDataMasker.Mask(ex.Message));
                    throw new InvalidOperationException("Запуск отложен из-за другой кассы. " + ex.Message, ex);
                }
                catch
                {
                    if (invalidate != null && !cancellation.IsCancellationRequested) invalidate(other);
                    throw;
                }
                if (waitReason != null)
                {
                    if (invalidate != null) invalidate(other);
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
            RecordLmState(kkt, observed, target);
            if (!MatchesLm(observed, target))
                throw new InvalidOperationException("Не подтверждён адрес выбранного ЛМ. " + observed.Details);
            if (MatchesReadyLm(observed, target)) return AutomaticLmReadyText;
            if (string.Equals(observed.LmStatus, "initialization", StringComparison.OrdinalIgnoreCase))
                return AutomaticLmPendingText;
            if (!string.Equals(observed.LmStatus, "not_configured", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException(LmContourReadbackPolicy.DescribeStatus(observed.LmStatus));
            if (atBoundary) throw AutomaticBoundaryFailure(target, lastReason);
            return null;
        }

        private static string MapAutomaticModuleResult(string result, AutomaticTargetWaitState state)
        {
            if (state != null && state.HasAcceptedPost &&
                string.Equals(result, AutomaticLmPendingText, StringComparison.Ordinal))
                return AutomaticLmInitializationStartedText;
            return result;
        }

        private static string CompleteAutomaticResult(string result, AutomaticTargetWaitState state)
        {
            string mapped = MapAutomaticModuleResult(result, state);
            if (state != null && (mapped == AutomaticLmReadyText || mapped == AutomaticLmPendingText ||
                mapped == AutomaticLmInitializationStartedText))
                state.ConfirmedStartOrReady = true;
            return mapped;
        }

        private string FinishAutomaticModuleObservationAtBoundary(LmGatewayKkt kkt, string target,
            LmGatewayReadbackObservation observed, string lastReason, AutomaticTargetWaitState state)
        {
            string waitReason;
            return CompleteAutomaticResult(
                EvaluateAutomaticModuleObservation(kkt, target, observed, true, lastReason, out waitReason), state);
        }

        private async Task<string> FinishAutomaticModuleAtBoundaryAsync(LmGatewayKkt kkt, string target,
            AutomaticKktProgress progress, AutomaticTargetWaitState state, string lastReason, CancellationToken cancellation)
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
                        return ReadBoundModuleAsync(url, kkt, target, readCancellation, automatic: state);
                    });
            }
            catch (AutomaticWaitTimeoutException)
            {
                throw AutomaticBoundaryFailure(target, lastReason);
            }
            return FinishAutomaticModuleObservationAtBoundary(kkt, target, observed, lastReason, state);
        }

        private async Task<AutomaticInitializationAttempt> SendAutomaticInitializationAsync(
            string url, LmGatewayKkt kkt, string target, System.Diagnostics.Stopwatch startup,
            AutomaticTargetWaitState state, CancellationToken cancellation, TimeSpan remaining, bool controlledRetry,
            Func<CancellationToken, Task<string>> checkOthers)
        {
            bool markedAttempt = false;
            bool previousAttempted = state.Attempted;
            bool previousRetryAllowed = state.Retry2035Allowed;
            int previousControlledRetries = state.ControlledRetries;
            TimeSpan previousAttemptAt = state.LastAttemptPostAt;
            try
            {
                AutomaticInitializationAttempt attempt = await RunWithinAutomaticBudgetAsync(remaining, cancellation,
                    delegate(CancellationToken readCancellation)
                    {
                        return TryInitializeAutomaticModuleAsync(
                            url, kkt, target, startup, state, cancellation, readCancellation, checkOthers,
                            delegate
                            {
                                return ReadAutomaticBudgetRemaining(startup, state, AutomaticWaitLimit) > TimeSpan.Zero &&
                                    !readCancellation.IsCancellationRequested;
                            },
                            delegate
                            {
                                if (state.SendOutcomeUnknown)
                                {
                                    TraceDecision("Повтор инициализации запрещён перед отправкой: исход предыдущей отправки " +
                                        "на ЛМ неизвестен; " + TraceKktCom(kkt) + " · ЛМ " + target + ".");
                                    throw new InvalidOperationException("Ответ ЕСМ не получен. Перед повтором проверьте состояние ЛМ диагностикой.");
                                }
                                if (state.Attempted && !state.Retry2035Allowed && !controlledRetry)
                                {
                                    TraceDecision("Повтор инициализации запрещён перед отправкой: " +
                                        TraceKktCom(kkt) + " · ЛМ " + target + ".");
                                    throw new InvalidOperationException("Запрос по этому адресу уже отправлен. Проверьте состояние ЛМ.");
                                }
                                state.Attempted = true;
                                state.Retry2035Allowed = false;
                                if (controlledRetry) state.ControlledRetries++;
                                state.LastAttemptPostAt = ReadAutomaticTargetElapsed(startup, state);
                                state.SendOutcomeUnknown = true;
                                markedAttempt = true;
                            },
                            delegate
                            {
                                if (!markedAttempt) return;
                                state.SendOutcomeUnknown = false;
                                state.Attempted = previousAttempted;
                                state.Retry2035Allowed = previousRetryAllowed;
                                if (controlledRetry) state.ControlledRetries = previousControlledRetries;
                                state.LastAttemptPostAt = previousAttemptAt;
                                markedAttempt = false;
                            });
                    });
                return attempt ?? new AutomaticInitializationAttempt();
            }
            catch (AutomaticWaitTimeoutException)
            {
                TraceDecision("Бюджет ожидания ЛМ: запуск инициализации не уложился в остаток бюджета; " +
                    TraceKktCom(kkt) + " · ЛМ " + target + ".");
                return new AutomaticInitializationAttempt { TimedOut = true };
            }
            catch (LmInitializationNotSentException ex)
            {
                string reason = SensitiveDataMasker.Mask(ex.Message);
                TraceDecision("Инициализация не отправлена: " + TraceKktCom(kkt) +
                    " · ЛМ " + target + " · причина: " + reason + ".");
                return new AutomaticInitializationAttempt { NotSent = true, WaitReason = reason };
            }
        }

        private async Task<string> StepAutomaticModuleAsync(AutomaticKktProgress progress,
            string url, System.Diagnostics.Stopwatch startup, AutomaticTargetWaitState state,
            CancellationToken cancellation, Func<CancellationToken, Task<string>> checkOthers)
        {
            LmGatewayKkt kkt = progress.Kkt;
            string target = progress.Target;
            state.TraceAttempts++;
            if (state.IdentityChanged)
                throw new InvalidDataException("Изменился экземпляр ЛМ. Проверьте адрес и привязку заново.");
            TimeSpan remaining = ReadAutomaticBudgetRemaining(startup, state, AutomaticWaitLimit);
            if (remaining <= TimeSpan.Zero)
                return await FinishAutomaticModuleAtBoundaryAsync(kkt, target, progress, state, progress.LastReason, cancellation);

            LmGatewayReadbackObservation observed = null;
            bool readTimedOut = false;
            try
            {
                observed = await RunWithinAutomaticBudgetAsync(remaining, cancellation,
                    delegate(CancellationToken readCancellation)
                    {
                        return ReadBoundModuleAsync(url, kkt, target, readCancellation, automatic: state);
                    });
            }
            catch (AutomaticWaitTimeoutException)
            {
                readTimedOut = true;
                TraceDecision("Бюджет ожидания ЛМ: чтение состояния не уложилось в остаток бюджета; " +
                    TraceKktCom(kkt) + " · ЛМ " + target + ".");
            }
            if (readTimedOut)
                return await FinishAutomaticModuleAtBoundaryAsync(kkt, target, progress, state, progress.LastReason, cancellation);

            if (ReadAutomaticBudgetRemaining(startup, state, AutomaticWaitLimit) <= TimeSpan.Zero)
            {
                progress.FinalReadDone = true;
                return FinishAutomaticModuleObservationAtBoundary(kkt, target, observed, progress.LastReason, state);
            }

            string waitReason;
            string result = EvaluateAutomaticModuleObservation(kkt, target, observed, false, progress.LastReason, out waitReason);
            if (result != null) return CompleteAutomaticResult(result, state);
            string reason = waitReason;
            if (reason == null)
            {
                remaining = ReadAutomaticBudgetRemaining(startup, state, AutomaticWaitLimit);
                if (remaining <= TimeSpan.Zero)
                    return await FinishAutomaticModuleAtBoundaryAsync(kkt, target, progress, state, progress.LastReason, cancellation);
                if (state.ReadOnly)
                    throw new InvalidOperationException("Проверьте экземпляр ЛМ. Автоматический повтор остановлен.");
                if (state.SendOutcomeUnknown)
                    throw new InvalidOperationException("Ответ ЕСМ не получен. Перед повтором проверьте состояние ЛМ диагностикой.");
                bool controlledRetry = false;
                if (state.HasAcceptedPost && !state.Retry2035Allowed)
                {
                    TimeSpan targetNow = ReadAutomaticTargetElapsed(startup, state);
                    if (observed != null && observed.IsAvailable && MatchesLm(observed, target) &&
                        string.Equals(observed.LmStatus, "not_configured", StringComparison.OrdinalIgnoreCase))
                        RecordAcceptedNotConfiguredRead(state, targetNow);
                    string blockedReason;
                    controlledRetry = CanRetryAcceptedNotConfigured(state, targetNow, out blockedReason);
                    if (controlledRetry)
                    {
                        TraceDecision("Контролируемый повтор инициализации ЛМ: " + TraceKktCom(kkt) +
                            " · ЛМ " + target +
                            " · попытка " + (state.ControlledRetries + 1).ToString(CultureInfo.InvariantCulture) +
                            " из " + AutomaticControlledRetryLimit.ToString(CultureInfo.InvariantCulture) +
                            " · not_configured подтверждён " +
                            state.NotConfiguredReads.ToString(CultureInfo.InvariantCulture) +
                            " прямыми чтениями · после POST " +
                            (int)(targetNow - state.LastAttemptPostAt).TotalSeconds +
                            " с · свежая проверка маршрута и ИНН.");
                    }
                    else
                    {
                        TraceDecision("Контролируемый повтор инициализации ЛМ не выполняется: " +
                            TraceKktCom(kkt) + " · ЛМ " + target + " · " + blockedReason + ".");
                        reason = DescribeAcceptedPostWait(state, target, targetNow, observed);
                    }
                }
                else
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
                }
                if (reason == null)
                {
                    AutomaticInitializationAttempt send = await SendAutomaticInitializationAsync(
                        url, kkt, target, startup, state, cancellation, remaining, controlledRetry, checkOthers);
                    if (send.TimedOut)
                        return await FinishAutomaticModuleAtBoundaryAsync(kkt, target, progress, state, progress.LastReason, cancellation);
                    if (send.Result != null)
                        return CompleteAutomaticResult(send.Result, state);
                    if (send.Explicit2035)
                    {
                        if (controlledRetry)
                        {
                            TraceDecision("ЕСМ 2035 на контролируемом повторе ЛМ " + target +
                                " · обход лимита повторов запрещён; следующий повтор только по общему лимиту 60 с / 2 повтора; " +
                                TraceKktCom(kkt) + ".");
                            reason = "ЕСМ 2035 · контролируемый повтор ЛМ " + target +
                                " отклонён; обход лимита 60 с / 2 повтора запрещён";
                        }
                        else
                        {
                            state.Retry2035Allowed = true;
                            state.RetryNotBefore = ReadAutomaticWaitElapsed(startup).Add(TimeSpan.FromSeconds(15));
                            reason = "ЕСМ 2035 · клиент не инициализирован. Повторно проверяем ЛМ " + target;
                            TraceDecision("ЕСМ 2035: клиент не инициализирован; повторная проверка ЛМ " +
                                target + " разрешена через 15 с; " + TraceKktCom(kkt) + ".");
                        }
                    }
                    else if (send.WaitReason != null)
                    {
                        reason = send.WaitReason;
                    }
                    else if (state.HasAcceptedPost)
                    {
                        reason = DescribeAcceptedPostWait(state, target, ReadAutomaticTargetElapsed(startup, state),
                            observed);
                    }
                    else
                    {
                        state.Retry2035Allowed = true;
                        state.RetryNotBefore = ReadAutomaticWaitElapsed(startup).Add(TimeSpan.FromSeconds(15));
                        reason = "ЕСМ 2035 · клиент не инициализирован. Повторно проверяем ЛМ " + target;
                        TraceDecision("ЕСМ 2035: клиент не инициализирован; повторная проверка ЛМ " +
                            target + " разрешена через 15 с; " + TraceKktCom(kkt) + ".");
                    }
                }
            }

            if (reason != progress.LastReason)
            {
                TimeSpan budgetElapsed = ReadAutomaticBudgetElapsed(startup, state);
                TraceDecision("Ожидание ЛМ: " + TraceKktCom(kkt) +
                    " · ЛМ " + target + " · причина: " + reason +
                    " · попытка " + state.TraceAttempts +
                    " · прошло " + (int)budgetElapsed.TotalSeconds + " из 180 с" +
                    " · POST принят " + (state.HasAcceptedPost ? "да" : "нет") +
                    " · 2035-повтор " + (state.Retry2035Allowed ? "разрешён" : "не разрешён") +
                    " · контролируемых повторов " + state.ControlledRetries.ToString(CultureInfo.InvariantCulture) + ".");
                Log("ККТ " + kkt.KktSerial + " · " + reason + " (до 3 минут)." + Environment.NewLine);
                progress.LastReason = reason;
            }
            TimeSpan budgetElapsedAfter = ReadAutomaticBudgetElapsed(startup, state);
            remaining = ReadAutomaticBudgetRemaining(startup, state, AutomaticWaitLimit);
            if (remaining <= TimeSpan.Zero)
                return await FinishAutomaticModuleAtBoundaryAsync(kkt, target, progress, state, progress.LastReason, cancellation);
            _statusLabel.Text = reason + " · " + (int)budgetElapsedAfter.TotalSeconds + " из 180 с.";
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

        private async Task<string> RequireUnconfiguredLmAsync(string url, LmGatewayKkt kkt, string target,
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
            return current.VerifiedController;
        }

        private Task<ApiResponse> InitializeAutomaticLmAsync(string url, string instanceId,
            CancellationToken cancellation, CancellationToken preRequestCancellation, Func<bool> canSend,
            string expectedController)
        {
            var budgeted = _apiClient as ITspiotApiClientWithLmInitializationBudget;
            if (budgeted != null)
                return budgeted.InitializeLmAsync(url, instanceId, cancellation, preRequestCancellation, canSend,
                    expectedController);
            if (!canSend()) throw new LmInitializationNotSentException("Время ожидания истекло до отправки.");
            return _apiClient.InitializeLmAsync(url, instanceId, cancellation, expectedController);
        }

        private async Task<AutomaticInitializationAttempt> TryInitializeAutomaticModuleAsync(string url,
            LmGatewayKkt kkt, string target, System.Diagnostics.Stopwatch startup, AutomaticTargetWaitState state,
            CancellationToken cancellation, CancellationToken preRequestCancellation,
            Func<CancellationToken, Task<string>> checkOthers, Func<bool> budgetAvailable,
            Action markAttempt, Action releaseAttempt)
        {
            AutomaticInitializationAttempt attempt = null;
            await WithConnectedKktAsync(url, kkt, preRequestCancellation, async fresh =>
            {
                string wait = await checkOthers(preRequestCancellation);
                if (wait != null)
                {
                    attempt = new AutomaticInitializationAttempt { WaitReason = wait };
                    return string.Empty;
                }
                attempt = await InitializeAutomaticModuleOnFreshKktAsync(fresh, url, target, startup, state,
                    cancellation, preRequestCancellation, budgetAvailable, markAttempt, releaseAttempt);
                return string.Empty;
            });
            return attempt;
        }

        private async Task<AutomaticInitializationAttempt> InitializeAutomaticModuleOnFreshKktAsync(
            LmGatewayKkt fresh, string url, string target, System.Diagnostics.Stopwatch startup,
            AutomaticTargetWaitState state, CancellationToken cancellation, CancellationToken preRequestCancellation,
            Func<bool> budgetAvailable, Action markAttempt, Action releaseAttempt)
        {
            Version version;
                if (!Version.TryParse(fresh.EsmVersion, out version) || version < new Version(1, 6, 4, 3))
                {
                    TraceDecision("Отказ инициализации: " + TraceKktCom(fresh) +
                        " · версия ЕСМ " + (fresh.EsmVersion ?? "не указана") +
                        " ниже 1.6.4.3.");
                    throw new InvalidOperationException("Для запуска инициализации нужен ЕСМ 1.6.4.3 или новее. Проверьте версию ЕСМ.");
                }
                LmGatewayReadbackObservation current = await ReadBoundModuleAsync(url, fresh, target, preRequestCancellation,
                    automatic: state);
                if (MatchesReadyLm(current, target))
                {
                    TraceDecision("Инициализация не отправлена: ЛМ " + target +
                        " уже готов; " + TraceKktCom(fresh) + ".");
                    return new AutomaticInitializationAttempt { Result = AutomaticLmReadyText };
                }
                if (MatchesLm(current, target) &&
                    string.Equals(current.LmStatus, "initialization", StringComparison.OrdinalIgnoreCase))
                {
                    TraceDecision("Инициализация не отправлена: ЛМ " + target +
                        " уже инициализируется; " + TraceKktCom(fresh) + ".");
                    return new AutomaticInitializationAttempt
                    {
                        Result = state.HasAcceptedPost ? AutomaticLmInitializationStartedText : AutomaticLmPendingText
                    };
                }
                if (!current.IsAvailable)
                {
                    string unavailable = "ЛМ " + target + " недоступен перед отправкой инициализации. " +
                        (current.Details ?? string.Empty);
                    TraceDecision("Инициализация не отправлена: " + TraceKktCom(fresh) +
                        " · ЛМ " + target + " · " + SensitiveDataMasker.Mask(unavailable));
                    return new AutomaticInitializationAttempt
                    {
                        WaitReason = state.HasAcceptedPost
                            ? DescribeAcceptedPostWait(state, target, ReadAutomaticTargetElapsed(startup, state), current)
                            : unavailable
                    };
                }
                if (!MatchesLm(current, target) ||
                    !string.Equals(current.LmStatus, "not_configured", StringComparison.OrdinalIgnoreCase))
                {
                    TraceDecision("Отказ инициализации: " + TraceKktCom(fresh) +
                        " · ожидался ненастроенный ЛМ " + target +
                        " · фактически: ЛМ " + (current.LmAddress ?? string.Empty) + ":" + (current.LmPort ?? string.Empty) +
                        " состояние " + (current.LmStatus ?? string.Empty) +
                        " · " + SensitiveDataMasker.Mask(current.Details));
                    throw new InvalidOperationException("Инициализация остановлена. Ожидался ненастроенный ЛМ " + target + ". " + current.Details);
                }
                preRequestCancellation.ThrowIfCancellationRequested();
                cancellation.ThrowIfCancellationRequested();
                if (budgetAvailable != null && !budgetAvailable())
                {
                    TraceDecision("Отказ инициализации: бюджет 3 минуты исчерпан до отправки; " +
                        TraceKktCom(fresh) + " · ЛМ " + target + ".");
                    throw new InvalidOperationException(
                        "За 3 минуты не удалось подтвердить готовность к инициализации. ЛМ " + target + " не инициализирован.");
                }
                _statusLabel.Text = "ККТ " + fresh.KktSerial + " · запускаем инициализацию ЛМ " + target + "…";
            ReportAutomaticRow(fresh.KktSerial, (state.SharedTarget ? "Общий ЛМ " : "ЛМ ") + target, "Подготовка запроса в ЕСМ");
                ApiResponse response = null;
                LmGatewayReadbackObservation after = null;
                string message = null;
                bool accepted = false;
                try
                {
                    try
                    {
                        response = await InitializeAutomaticLmAsync(url, fresh.InstanceId, cancellation,
                            preRequestCancellation, delegate
                            {
                                // Клиент вызывает проверку после GET настроек, перед самим POST.
                                if (cancellation.IsCancellationRequested || !budgetAvailable()) return false;
                                markAttempt();
                                TraceDecision("Запрос инициализации ЛМ: отправка; " + TraceKktCom(fresh) +
                                    " · ЛМ " + target + " · ЕСМ " + (fresh.EsmVersion ?? string.Empty) + ".");
                                return true;
                            }, current.VerifiedController);
                        state.SendOutcomeUnknown = response == null || response.IsConnectionFailure;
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
                        return new AutomaticInitializationAttempt { Explicit2035 = true };
                    }
                    accepted = response != null && response.IsSuccess && response.StatusCode == 200;
                    if (accepted)
                    {
                        MarkAcceptedPost(state, ReadAutomaticTargetElapsed(startup, state));
                    ReportAutomaticRow(fresh.KktSerial, (state.SharedTarget ? "Общий ЛМ " : "ЛМ ") + target,
                        "ЕСМ принял запрос. Ждём ЛМ");
                        TraceDecision("POST инициализации принят (HTTP 200): " + TraceKktCom(fresh) +
                            " · ЛМ " + target + " · дальнейший опрос без ошибки на одиночный таймаут/not_configured.");
                    }
                    message = await _readbackWorkflow.ReadInitializationResultAsync(url, fresh, response, cancellation,
                        value => after = value);
                    if (after != null)
                    {
                        after = await ReadBoundModuleAsync(url, fresh, target, cancellation, esm: after, automatic: state);
                        RecordLmState(fresh, after, target);
                        message = "ЕСМ принял запрос. " + after.Details;
                    }
                }
                catch (OperationCanceledException)
                {
                    cancellation.ThrowIfCancellationRequested();
                    if (accepted)
                    {
                        TraceDecision("POST инициализации принят, чтение состояния прервано по времени; " +
                            TraceKktCom(fresh) + " · ЛМ " + target + " · продолжаем опрос.");
                        return new AutomaticInitializationAttempt
                        {
                            WaitReason = DescribeAcceptedPostWait(state, target, ReadAutomaticTargetElapsed(startup, state), after)
                        };
                    }
                    TraceDecision("Неизвестный исход инициализации ЛМ: ответ ЕСМ не получен; " +
                        TraceKktCom(fresh) + " · ЛМ " + target +
                        " · повтор без проверки состояния запрещён.");
                    throw new InvalidOperationException("Ответ ЕСМ не получен. Перед повтором проверьте состояние ЛМ диагностикой.");
                }
                TraceDecision("Итог запроса инициализации ЛМ: " + TraceKktCom(fresh) +
                    " · ЛМ " + target +
                    " · HTTP " + (response == null ? "нет ответа" : response.StatusCode.ToString(CultureInfo.InvariantCulture)) +
                    " · состояние " + (after == null ? "не прочитано" :
                        ((after.LmStatus ?? string.Empty) + " · " + (after.LmAddress ?? string.Empty) + ":" +
                        (after.LmPort ?? string.Empty) +
                        (string.IsNullOrEmpty(after.LmVersion) ? string.Empty : " · версия " + after.LmVersion))) +
                    " · " + (message ?? string.Empty) + ".");
                if (MatchesReadyLm(after, target))
                    return new AutomaticInitializationAttempt { Result = AutomaticLmReadyText };
                if (MatchesLm(after, target) &&
                    string.Equals(after.LmStatus, "initialization", StringComparison.OrdinalIgnoreCase))
                    return new AutomaticInitializationAttempt
                    {
                        Result = accepted ? AutomaticLmInitializationStartedText : AutomaticLmPendingText
                    };
                if (response != null && response.StatusCode == 409 &&
                    TspiotErrorDecoder.ContainsErrorCode(response.ResponseBody, 2073))
                    return new AutomaticInitializationAttempt { Result = AutomaticLmPendingText };
                if (accepted)
                {
                    if (after != null && after.IsAvailable && MatchesLm(after, target) &&
                        string.Equals(after.LmStatus, "not_configured", StringComparison.OrdinalIgnoreCase))
                    {
                        TimeSpan targetNow = ReadAutomaticTargetElapsed(startup, state);
                        RecordAcceptedNotConfiguredRead(state, targetNow);
                        TraceDecision("После POST HTTP 200 ЛМ " + target +
                            " сообщает not_configured; ожидаем устойчивое состояние и проверяем условия повтора; " +
                            TraceKktCom(fresh) + " · прямых чтений " +
                            state.NotConfiguredReads.ToString(CultureInfo.InvariantCulture) + ".");
                        return new AutomaticInitializationAttempt
                        {
                            WaitReason = DescribeAcceptedPostWait(state, target, targetNow, after)
                        };
                    }
                    if (after == null || !after.IsAvailable)
                    {
                        TraceDecision("После POST HTTP 200 состояние ЛМ " + target +
                            " не прочитано (таймаут/нет ответа); это не ошибка, продолжаем опрос; " +
                            TraceKktCom(fresh) + ".");
                        return new AutomaticInitializationAttempt
                        {
                            WaitReason = DescribeAcceptedPostWait(state, target,
                                ReadAutomaticTargetElapsed(startup, state), after)
                        };
                    }
                }
                throw new InvalidOperationException(message);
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
            if (IsDisposed || Disposing) return;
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
