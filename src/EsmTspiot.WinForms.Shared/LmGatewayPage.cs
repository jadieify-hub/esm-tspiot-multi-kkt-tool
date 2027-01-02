using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Button = EsmTspiot.WinForms.Shared.OperatorButton;
using EsmTspiot.Shared.Logging;
using EsmTspiot.Shared.Models;
using EsmTspiot.Shared.Services;
using EsmTspiot.Shared.Validation;

namespace EsmTspiot.WinForms.Shared
{
    public sealed partial class LmGatewayPage : UserControl
    {
        private readonly Func<string> _baseUrlProvider;
        private readonly Action<string> _logger;
        private readonly ITspiotApiClient _apiClient;
        private readonly LmGatewayDiscoveryWorkflow _discoveryWorkflow;
        private readonly LmGatewayReadbackWorkflow _readbackWorkflow;
        private readonly LmGatewayBindingSession _session = new LmGatewayBindingSession();
        private readonly DataGridView _grid = new DataGridView();
        private readonly Button _refreshButton = new Button();
        private readonly Button _cancelButton = new Button();
        private readonly Label _statusLabel = new Label();
        private readonly Label _selectionActionHintLabel = new Label();
        private readonly Label _officialControllerStatusLabel = new Label();
        private CancellationTokenSource _cancellation;
        private bool _running;
        private bool _hostBusy;
        private bool _loadingGrid;
        private bool _hasLoaded;
        private bool _fmuApiMode;
        private const string FmuControllerNotApplicable =
            "FMU-API: контроллеры и привязка к ЕСМ не применяются.";
        public LmGatewayPage(
            Func<string> baseUrlProvider,
            ITspiotApiClient apiClient,
            Action<string> logger)
        {
            if (baseUrlProvider == null)
            {
                throw new ArgumentNullException("baseUrlProvider");
            }
            if (apiClient == null)
            {
                throw new ArgumentNullException("apiClient");
            }

            _baseUrlProvider = baseUrlProvider;
            _logger = logger;
            _apiClient = apiClient;
            _discoveryWorkflow = new LmGatewayDiscoveryWorkflow(apiClient);
            _bindingWorkflow = new LmGatewayBindingWorkflow(apiClient);
            _readbackWorkflow = new LmGatewayReadbackWorkflow(apiClient);
            _selectionReport = new KktSelectionReport(_selectionSummary, _selectionCaption);
            InitializeServiceFeatures();

            Dock = DockStyle.Fill;
            Font = new Font("Segoe UI", 10F);
            ForeColor = OperatorTheme.Ink;
            BackColor = OperatorTheme.Surface;
            AutoScroll = false;
            _grid.CellDoubleClick += delegate(object sender, DataGridViewCellEventArgs e)
            {
                LmGatewayKkt selected = SelectedKkt;
                if (e.RowIndex >= 0 && selected != null && GuidedStepRequested != null && !_running && !_hostBusy)
                {
                    int step = GetGuidedRecoveryStep(selected.KktSerial);
                    GuidedStepRequested(selected.KktSerial, step != 0 ? step : selected.RegistrationConfirmed ? 3 : 2);
                }
            };
            BuildLayout();
            RestoreInstallerSelection();
            FillRows(null);
            UpdateActionState();
        }

        internal event Action<bool> EsmReachabilityChanged;
        internal event Action EsmInventoryLoaded;
        internal event Action<LmGatewayDiscovery> LiveDiscoveryChanged;
        private DateTime? _lastInventoryRead;
        private DateTime? _lastServicesRead;
        private DateTime? _lastLocalRead;
        private readonly Label _serviceFreshness = new Label();

        public async Task RefreshLiveStatusAsync(CancellationToken cancellation)
        {
            if (LiveReadInterrupted()) return;
            string url = (_baseUrlProvider() ?? string.Empty).Trim();
            ValidationResult validation = TspiotInputValidator.ValidateForCheck(new TspiotFormInput { BaseUrl = url });
            if (!validation.IsValid) return;

            LmGatewayDiscovery discovery = null;
            try
            {
                discovery = await _discoveryWorkflow.DiscoverAsync(url, null, cancellation);
            }
            catch (Exception)
            {
                cancellation.ThrowIfCancellationRequested();
                // Transport failures leave the last accepted snapshot visible.
            }
            cancellation.ThrowIfCancellationRequested();
            if (LiveReadInterrupted() || url != (_baseUrlProvider() ?? string.Empty).Trim()) return;

            bool fresh = discovery != null && discovery.IsSuccessful;
            if (fresh) CheckMarkContexts(discovery);
            if (_grid.Visible && fresh)
            {
                await RefreshLmStatesAsync(url, discovery, cancellation, true);
                if (LiveReadInterrupted() || url != (_baseUrlProvider() ?? string.Empty).Trim()) return;
            }
            bool serviceWindowOpen = _serviceOperationsWindow.Visible;
            bool readLocal = Visible || serviceWindowOpen;
            var local = readLocal ? await ReadLiveServicesAsync(serviceWindowOpen, discovery == null || !discovery.IsSuccessful
                ? CopyRegisteredSessionKkts() : discovery.Items, cancellation) : null;
            cancellation.ThrowIfCancellationRequested();
            if (LiveReadInterrupted() || url != (_baseUrlProvider() ?? string.Empty).Trim()) return;
            if (local != null)
            {
                if (serviceWindowOpen) _directControllerStates = local.ControllerStates;
                if (local.Services != null)
                {
                    _serviceInventory.Clear();
                    _serviceInventory.AddRange(local.Services);
                    _serviceInventoryWarning = string.Empty;
                    _helperAvailable = local.HelperAvailable;
                    _helperUnavailableReason = local.HelperReason;
                    _lastServicesRead = DateTime.Now;
                    UpdateOfficialControllerStatus();
                }
                if (local.Managed != null) _managedLocalModuleInventory = local.Managed;
                _localModuleMsiInventory = local.Msi;
                ApplyControllerInventory(local.Controllers);
                _moduleServiceStates = local.ModuleStates;
                _lastLocalRead = DateTime.Now;
            }

            if (fresh)
            {
                AcceptInventory(discovery);
                foreach (var kkt in discovery.Items)
                {
                    LmGatewayDraft draft;
                    if (!_serviceDrafts.TryGetValue(kkt.KktSerial, out draft) || draft.KktInn != kkt.KktInn)
                    {
                        MergeServiceDrafts(false);
                        break;
                    }
                }
                _hasLoaded = true;
                _lastInventoryRead = DateTime.Now;
            }
            if (readLocal) _serviceInventoryStale = local == null;
            if (serviceWindowOpen) _legacyInventoryStale = local == null || local.Services == null;
            SetEsmDataStale(!fresh);
            if (local != null) _newModules = local.NewModules;
            if (fresh || local != null) RenderRows(null, local == null ? _lastRemoteEndpoints : local.Remote);
            else UpdateActionState();
            UpdateServiceCapabilityStatus();
            if (serviceWindowOpen) _serviceFreshness.Text = FreshnessText("Кассы ЕСМ", fresh, _lastInventoryRead) + "   " +
                FreshnessText("Службы", !_legacyInventoryStale, _lastServicesRead);
            if (EsmReachabilityChanged != null) EsmReachabilityChanged(discovery != null && discovery.EsmReachable);
            if (fresh) NotifyInventoryLoaded(discovery);
            else if (EsmInventoryUnavailable != null) EsmInventoryUnavailable();

            if (!fresh || FmuApiMode || SuppressGuidedDiscovery || LiveReadInterrupted()) return;
            for (int step = 4; step <= 6; step++)
            {
                if (_guidedReports[step] == null || !_guidedReports[step].Visible || !_guidedActions[step].Enabled) continue;
                var selected = _guidedSelected();
                if (selected != null && _guidedFresh())
                    await ReadGuidedStepAsync(step, selected, true, false, false, true, cancellation);
                break;
            }
        }

        private readonly Dictionary<string, KktDisplayInfo> _lastConfirmed =
            new Dictionary<string, KktDisplayInfo>(StringComparer.Ordinal);
        private string _inventorySummary;

        internal void RememberConfirmedKkt(LmGatewayKkt kkt)
        {
            if (!kkt.RegistrationConfirmed || kkt.InstanceId != kkt.KktSerial) return;
            _lastConfirmed[kkt.KktSerial] = new KktDisplayInfo {
                Inn = kkt.KktInn, Fn = kkt.FnSerial, SoftwarePort = kkt.SoftPort, ConfirmedAt = DateTime.Now
            };
        }

        internal static string DkktHint(LmGatewayDiscoveryIssue issue)
        {
            var known = issue.LastKnown;
            string source = known == null ? "" : known.Source + " · ИНН " + known.Inn +
                (string.IsNullOrEmpty(known.Fn) ? "" : " · ФН " + known.Fn) + ". ";
            if (known != null && known.ConfirmedAt.HasValue)
                return "Последнее подтверждение " + source + "ДККТ сейчас недоступен (2003). Обновите данные для повторной проверки.";
            return source + "ЕСМ не получил данные от ДККТ (2003). Закройте кассовое ПО и тест драйвера, затем обновите список.";
        }

        private void AcceptInventory(LmGatewayDiscovery discovery)
        {
            _session.ReplaceDiscovery(discovery);
            _currentDiscovery = discovery;
            var present = new HashSet<string>(StringComparer.Ordinal);
            foreach (var item in discovery.Items)
                if (item.RegistrationConfirmed)
                {
                    present.Add(item.KktSerial);
                    RememberConfirmedKkt(item);
                }
            foreach (var issue in discovery.Issues)
            {
                if (!issue.DkktUnavailable) continue;
                present.Add(issue.InstanceId);
                KktDisplayInfo last;
                if (_lastConfirmed.TryGetValue(issue.InstanceId, out last)) issue.LastKnown = last;
            }
            foreach (string serial in new List<string>(_lastConfirmed.Keys))
                if (!present.Contains(serial)) _lastConfirmed.Remove(serial);
            try { KktLmStore.CreateDefault(_baseUrlProvider()).AddDisplayHints(discovery.Issues); }
            catch (Exception ex)
            {
                if (!LmCatalogDiscovery.IsSourceError(ex)) throw;
                // A missing or unreadable local assignment must not invalidate the ESM list.
            }
            if (_statusLabel.Text == _inventorySummary || _statusLabel.Text.Length == 0)
                ShowInventorySummary(discovery);
        }

        private void ShowInventorySummary(LmGatewayDiscovery discovery)
        {
            int count = discovery.Items.Count + discovery.Issues.Count;
            int dkkt = 0;
            foreach (var issue in discovery.Issues) if (issue.DkktUnavailable) dkkt++;
            int other = discovery.Issues.Count - dkkt;
            _inventorySummary = count == 0 ? "Экземпляры ККТ в ЕСМ не найдены." :
                "Загружено ККТ: " + count + ". " +
                (dkkt == 0 ? "" : "Нет связи с ДККТ (2003): " + dkkt + ". ") +
                (other == 0 ? "" : "Регистрация не подтверждена: " + other + ". ") +
                (FmuApiMode ? FmuControllerNotApplicable : "");
            if (_statusLabel.Text != _inventorySummary) _statusLabel.Text = _inventorySummary;
        }

        private void NotifyInventoryLoaded(LmGatewayDiscovery discovery)
        {
            if (LiveDiscoveryChanged != null) LiveDiscoveryChanged(discovery);
            if (!SuppressGuidedDiscovery && _catalogOverview != null && _catalogOverview.Visible)
                RefreshGuidedModulesOverview();
            if (EsmInventoryLoaded != null) EsmInventoryLoaded();
        }

        private bool LiveReadInterrupted()
        {
            if (_running || _hostBusy || IsDisposed || Disposing) return true;
            Form owner = FindForm();
            return (owner != null && !owner.Enabled) ||
                (_serviceOperationsWindow.Visible && !_serviceOperationsWindow.Enabled);
        }

        private static string FreshnessText(string source, bool fresh, DateTime? lastRead)
        {
            return source + (fresh ? " · " : " · данные устарели · ") +
                (lastRead.HasValue ? lastRead.Value.ToString("HH:mm:ss") : "ещё не получены");
        }
        internal event Action EsmInventoryUnavailable;
        private bool _esmDataStale;

        internal void SetEsmDataStale(bool value)
        {
            if (_esmDataStale == value) return;
            _esmDataStale = value;
            UpdateActionState();
        }
        public event Action<bool> OperationStateChanged;
        public event Action InstallerSelectionChanged;
        internal Func<string, string, string> OrganizationNameProvider { get; set; }
        internal event Action<string> SetupProgressChanged;

        internal void RequestCancellation()
        {
            CancelCurrentOperation();
        }

        public bool HasLocalModuleInstallerSelection
        {
            get { return _localModuleInstallerSelection != null; }
        }

        public string SelectedLocalModuleInstallerPath
        {
            get
            {
                return _localModuleInstallerSelection == null
                    ? string.Empty
                    : _localModuleInstallerSelection.SourcePath;
            }
        }

        public string AutomaticSetupStatus
        {
            get { return _statusLabel.Text ?? string.Empty; }
        }

        public bool FmuApiMode
        {
            get { return _fmuApiMode; }
            set
            {
                if (_fmuApiMode == value) return;
                if (_running || _hostBusy)
                    throw new InvalidOperationException(
                        "Режим FMU-API нельзя менять во время операции.");
                _fmuApiMode = value;
                _hasLoaded = false;
                UpdateOfficialControllerStatus();
                FillRows(null);
                _statusLabel.Text = value
                    ? FmuControllerNotApplicable + " Установка FMU-API выполняется отдельно."
                    : "Список ККТ обновляется автоматически.";
            }
        }

        public void SetHostBusy(bool busy)
        {
            _hostBusy = busy;
            UpdateActionState();
        }

        public Task RefreshIfNeededAsync(bool checkDriver = false)
        {
            if (_hasLoaded) return Task.FromResult(0);
            return RunOperationAsync(cancellation => RefreshInventoryAsync(cancellation, checkDriver),
                "Получение зарегистрированных ККТ из ЕСМ...", false, true, false, CancellationToken.None);
        }

        internal IKktConnectionProvider KktConnections { get; set; }
        private readonly Dictionary<string, IKktConnectionLease> _connectedKkts =
            new Dictionary<string, IKktConnectionLease>(StringComparer.Ordinal);

        internal void KeepKktConnected(IKktConnectionLease lease)
        {
            if (IsDisposed || Disposing) throw new OperationCanceledException();
            _connectedKkts.Add(lease.Identity.KktSerial, lease);
            TraceDecision("VCOM удержан: ККТ " + (lease.Identity.KktSerial ?? string.Empty) +
                " · ИНН " + (lease.Identity.OrganizationInn ?? string.Empty) +
                " · COM " + (lease.Identity.PortName ?? string.Empty) +
                " · модель " + (lease.Identity.ModelName ?? string.Empty) +
                " · прошивка " + (lease.Identity.FirmwareVersion ?? string.Empty) + ".");
        }

        internal void ReleaseKktConnections()
        {
            foreach (var lease in _connectedKkts.Values) lease.Dispose();
            _connectedKkts.Clear();
        }

        public Task RefreshAsync()
        {
            return RunOperationAsync(cancellation => RefreshInventoryAsync(cancellation, true, true), "Получение зарегистрированных ККТ из ЕСМ...");
        }

        internal Task RefreshFromHostAsync(bool checkDriver = false)
        {
            return RunOperationAsync(cancellation => RefreshInventoryAsync(cancellation, checkDriver), "Обновление списка ККТ...",
                true, false, false, CancellationToken.None);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                if (_cancellation != null)
                {
                    _cancellation.Cancel();
                    _cancellation.Dispose();
                    _cancellation = null;
                }
                ReleaseKktConnections();
                ClearLocalModuleInstallerSelection();
                if (_serviceOperationsWindow != null) _serviceOperationsWindow.Dispose();
            }

            base.Dispose(disposing);
        }

        private async Task RunOperationAsync(
            Func<CancellationToken, Task> operation,
            string startMessage)
        {
            await RunOperationAsync(
                operation,
                startMessage,
                false,
                true,
                true,
                CancellationToken.None);
        }

        private async Task RunOperationAsync(
            Func<CancellationToken, Task> operation,
            string startMessage,
            bool allowHostBusy,
            bool raiseOperationState,
            bool showErrors,
            CancellationToken externalCancellation)
        {
            if (_running || (!allowHostBusy && _hostBusy) || operation == null)
            {
                return;
            }

            _running = true;
            _cancellation = externalCancellation.CanBeCanceled
                ? CancellationTokenSource.CreateLinkedTokenSource(externalCancellation)
                : new CancellationTokenSource();
            _statusLabel.Text = startMessage;
            if (raiseOperationState)
            {
                RaiseOperationStateChanged(true);
            }
            UpdateActionState();
            try
            {
                await operation(_cancellation.Token);
            }
            catch (OperationCanceledException)
            {
                if (!IsDisposed && !Disposing)
                {
                    _statusLabel.Text = "Операция отменена.";
                    TraceDecision("Операция отменена: " + (startMessage ?? string.Empty));
                    Log("Операция на вкладке ЛМ ЧЗ отменена.\r\n\r\n");
                }
            }
            catch (Exception ex)
            {
                if (!IsDisposed && !Disposing)
                {
                    string message = SensitiveDataMasker.Mask(ex.Message);
                    TraceDecision("Операция завершилась ошибкой: " + (startMessage ?? string.Empty) +
                        "; причина: " + message);
                    _statusLabel.Text = "Ошибка: " + message;
                    Log("Ошибка на вкладке ЛМ ЧЗ: " + message + "\r\n\r\n");
                    if (DetailLogger != null)
                        DetailLogger("Подробности ошибки на вкладке ЛМ ЧЗ:\r\n" +
                            ex + "\r\n\r\n");
                    if (showErrors)
                    {
                        MessageBox.Show(this, message, "Ошибка", MessageBoxButtons.OK, MessageBoxIcon.Error);
                    }
                }
            }
            finally
            {
                if (_cancellation != null)
                {
                    _cancellation.Dispose();
                    _cancellation = null;
                }
                _running = false;
                if (raiseOperationState && !IsDisposed && !Disposing)
                {
                    RaiseOperationStateChanged(false);
                }
                UpdateActionState();
            }
        }

        private async Task<LmGatewayDiscovery> DiscoverKktsAsync(string baseUrl,
            Action<LmGatewayProgress> progress, CancellationToken cancellation, string serial = null,
            IDictionary<string, ApiResponse> connectedReads = null)
        {
            var discovery = await _discoveryWorkflow.DiscoverAsync(baseUrl, progress, cancellation, serial, connectedReads);
            cancellation.ThrowIfCancellationRequested();
            if (!IsDisposed && !Disposing && EsmReachabilityChanged != null &&
                string.Equals(baseUrl.TrimEnd('/'), (_baseUrlProvider() ?? string.Empty).Trim().TrimEnd('/'),
                    StringComparison.Ordinal))
                EsmReachabilityChanged(discovery.EsmReachable);
            return discovery;
        }

        private KktConnectionIdentity ReleaseKktConnection(string serial)
        {
            IKktConnectionLease lease;
            if (!_connectedKkts.TryGetValue(serial, out lease)) return null;
            var identity = lease.Identity;
            _connectedKkts.Remove(serial);
            lease.Dispose();
            TraceDecision("VCOM освобождён точечно: ККТ " + serial + "; соседние подключения сохранены.");
            return identity;
        }

        private async Task ReadUnavailableCardsAsync(string url, LmGatewayDiscovery discovery,
            CancellationToken cancellation, bool refreshHeld = false)
        {
            bool targeted = _connectedKkts.Count != 0;
            if ((targeted && !refreshHeld) || KktConnections == null || !new Uri(url).IsLoopback) return;
            var missing = new Dictionary<string, LmGatewayDiscoveryIssue>(StringComparer.Ordinal);
            foreach (var issue in discovery.Issues)
                if (issue.DkktUnavailable && (!targeted || _connectedKkts.ContainsKey(issue.InstanceId)))
                    missing[issue.InstanceId] = issue;
            if (missing.Count == 0) return;

            _statusLabel.Text = "Проверяем ККТ через драйвер АТОЛ…";
            TraceDecision("VCOM-проверка недоступных ККТ (2003): " +
                string.Join(", ", new List<string>(missing.Keys).ToArray()));
            var coordinator = new SequentialKktRegistrationCoordinator(_apiClient, KktConnections);
            Func<DkktDeviceInfo, Task> confirm = async device =>
            {
                LmGatewayDiscoveryIssue issue;
                if (!missing.TryGetValue(device.KktSerial, out issue)) return;
                var read = await _discoveryWorkflow.DiscoverAsync(url, null, cancellation, device.KktSerial);
                var item = read.Items.Count == 1 ? read.Items[0] : null;
                if (item == null || !item.RegistrationConfirmed || item.KktSerial != device.KktSerial ||
                    item.KktInn != device.KktInn || item.FnSerial != device.FnSerial || item.Port != issue.Instance.Port ||
                    (targeted && (item.InstanceId != issue.InstanceId || item.SoftPort != issue.Instance.SoftPort ||
                        item.DkktPort != issue.Instance.DkktPort)))
                {
                    if (targeted) throw new InvalidOperationException("Регистрация ККТ изменилась. Повторите поиск.");
                    return;
                }
                discovery.Issues.Remove(issue);
                discovery.Items.Add(item);
                Log("ККТ " + device.KktSerial + " · регистрация подтверждена ЕСМ через VCOM.\r\n");
            };
            foreach (string serial in targeted ? new List<string>(missing.Keys) : new List<string> { null })
            {
                cancellation.ThrowIfCancellationRequested();
                var held = targeted ? ReleaseKktConnection(serial) : null;
                var scan = await coordinator.DiscoverAsync(url, null, cancellation, confirm, serial,
                    targeted ? (Action<IKktConnectionLease>)KeepKktConnected : null, _connectedKkts.Values,
                    held == null ? null : held.PortName);
                if (scan.IsValid) continue;
                TraceDecision("VCOM-проверка не подтвердила ККТ: " +
                    SensitiveDataMasker.Mask(scan.ErrorMessage));
                Log("Проверка VCOM: " + SensitiveDataMasker.Mask(scan.ErrorMessage) + "\r\n");
            }
        }

        private Task RefreshCoreAsync(CancellationToken cancellationToken)
        {
            return RefreshInventoryAsync(cancellationToken, false);
        }

        private async Task RefreshInventoryAsync(CancellationToken cancellationToken, bool checkDriver,
            bool readLmStates = false)
        {
            string baseUrl = ValidateAndReadBaseUrl();
            LmGatewayDiscovery discovery = await DiscoverKktsAsync(
                baseUrl,
                ReportDiscoveryProgress,
                cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            if (IsDisposed || Disposing)
            {
                return;
            }
            if (!discovery.IsSuccessful)
            {
                SetEsmDataStale(true);
                if (EsmInventoryUnavailable != null) EsmInventoryUnavailable();
                throw new InvalidOperationException(discovery.ErrorMessage);
            }

            // A saved LM assignment may reject a changed registration before the rows can be rebuilt.
            CheckMarkContexts(discovery);
            if (checkDriver) await ReadUnavailableCardsAsync(baseUrl, discovery, cancellationToken, readLmStates);
            if (readLmStates) await RefreshLmStatesAsync(baseUrl, discovery, cancellationToken, false);
            cancellationToken.ThrowIfCancellationRequested();
            if (IsDisposed || Disposing) return;
            AcceptInventory(discovery);
            RefreshServiceInventory();
            await ProbeManagedServicesAsync(cancellationToken);
            MergeServiceDrafts();
            FillRows(null);
            _hasLoaded = true;
            _lastInventoryRead = DateTime.Now;
            SetEsmDataStale(false);
            NotifyInventoryLoaded(discovery);
            int instanceCount = discovery.Items.Count + discovery.Issues.Count;
            ShowInventorySummary(discovery);
            UpdateServiceCapabilityStatus();

            StringBuilder log = new StringBuilder();
            log.AppendLine(FmuApiMode
                ? "=== ККТ и ЛМ ЧЗ для подготовки FMU-API ==="
                : "=== ККТ, контроллеры и управляемые ЛМ ЧЗ ===");
            log.AppendLine("Экземпляров в ЕСМ: " + instanceCount.ToString() + ".");
            if (FmuApiMode) log.AppendLine(FmuControllerNotApplicable);
            for (int index = 0; index < discovery.Issues.Count; index++)
            {
                LmGatewayDiscoveryIssue issue = discovery.Issues[index];
                log.AppendLine("Экземпляр недоступен для настройки " + (issue.InstanceId ?? string.Empty) + ": " +
                    (issue.Message ?? string.Empty));
            }
            log.AppendLine();
            Log(log.ToString());
        }

        private string ValidateAndReadBaseUrl()
        {
            string baseUrl = (_baseUrlProvider() ?? string.Empty).Trim();
            ValidationResult validation = TspiotInputValidator.ValidateForCheck(
                new TspiotFormInput { BaseUrl = baseUrl });
            if (!validation.IsValid)
            {
                throw new InvalidOperationException(validation.JoinMessages());
            }
            if (validation.Warnings.Count > 0 && MessageBox.Show(this,
                validation.JoinWarnings() + "\r\n\r\nПродолжить?", "Проверьте адрес ЕСМ",
                MessageBoxButtons.YesNo, MessageBoxIcon.Warning,
                MessageBoxDefaultButton.Button2) != DialogResult.Yes)
            {
                throw new OperationCanceledException();
            }

            return baseUrl;
        }

        private SortedDictionary<string, string> _lastRemoteEndpoints = new SortedDictionary<string, string>(StringComparer.Ordinal);

        private HashSet<string> _newModules = new HashSet<string>();

        private void FillRows(string selectedSerial)
        {
            RenderRows(selectedSerial, null);
        }

        private void RenderRows(string selectedSerial, SortedDictionary<string, string> liveRemote)
        {
            if (_loadingGrid || IsDisposed || Disposing)
            {
                return;
            }

            if (string.IsNullOrEmpty(selectedSerial))
            {
                LmGatewayBindingSessionRow selected = GetSelectedSessionRow();
                selectedSerial = selected == null || selected.Kkt == null
                    ? string.Empty
                    : selected.Kkt.KktSerial;
                LmGatewayDiscoveryIssue issue = _grid.CurrentRow == null
                    ? null : _grid.CurrentRow.Tag as LmGatewayDiscoveryIssue;
                if (issue != null) selectedSerial = issue.InstanceId;
            }

            string selectedColumn = _grid.CurrentCell == null ? "KktSerial" : _grid.CurrentCell.OwningColumn.Name;
            if (_grid.CurrentRow != null && string.IsNullOrEmpty(selectedSerial))
                selectedSerial = Convert.ToString(_grid.CurrentRow.Cells["KktSerial"].Value);
            int top = _grid.FirstDisplayedScrollingRowIndex;
            int left = _grid.HorizontalScrollingOffset;
            int nextRow = 0;
            _loadingGrid = true;
            try
            {
                ManagedLocalModulePlan displayPlan = BuildCurrentManagedPlan();
                IList<LmServiceInventoryItem> removalInventory =
                    GetRemovableManagedItems(
                        _serviceInventory,
                        _managedLocalModuleInventory);
                HashSet<string> registeredSerials = new HashSet<string>(
                    StringComparer.Ordinal);
                if (liveRemote == null) _newModules.Clear();
                SortedDictionary<string, string> remoteLms = liveRemote ?? ReadRemoteLocalModules(_newModules);
                _lastRemoteEndpoints = remoteLms;
                int rowToSelect = -1;
                for (int index = 0; index < _session.Rows.Count; index++)
                {
                    LmGatewayBindingSessionRow item = _session.Rows[index];
                    registeredSerials.Add(item.Kkt.KktSerial);
                    LmServiceInventoryItem inventory = FindInventory(item.Kkt.KktSerial);
                    ManagedLocalModuleInventoryItem managedLm =
                        _managedLocalModuleInventory.Find(
                            item.Kkt.KktSerial);
                    LocalModuleMsiInventoryItem msiLm =
                        FindMsiInventoryByInn(item.Kkt.KktInn);
                    LmGatewayDraft draft = GetOrCreateServiceDraft(item.Kkt.KktSerial);
                    string remoteLm;
                    bool isRemoteLm = remoteLms.TryGetValue(
                        KktLmStore.Key(item.Kkt), out remoteLm) && !string.IsNullOrEmpty(remoteLm);
                    LmGatewayTarget appliedLm;
                    _appliedLmTargets.TryGetValue(item.Kkt.KktSerial, out appliedLm);
                    bool? matchesSaved = LocalModuleTargetAddress.MatchesSavedTarget(
                        appliedLm, remoteLm, msiLm == null ? 0 : msiLm.ApiPort);
                    int ordinal = GetCurrentKktOrdinal(
                        displayPlan,
                        item.Kkt,
                        index + 1);
                    DataGridViewRow targetRow = GetDisplayRow(nextRow++, item.Kkt.KktSerial, true, false);
                    int rowIndex = targetRow.Index;
                    targetRow.Cells["EsmLinkState"].Style.ForeColor = Color.Empty;
                    targetRow.Cells["KktOrdinal"].Value = ordinal.ToString();
                    targetRow.Cells["KktSerial"].Value = item.Kkt.KktSerial;
                    targetRow.Cells["KktInn"].Value = item.Kkt.KktInn;
                    targetRow.Cells["KktServicePort"].Value = item.Kkt.Port;
                    targetRow.Cells["KktSoftwarePort"].Value = item.Kkt.SoftPort;
                    targetRow.Cells["LmEndpoint"].Value = appliedLm != null
                        ? LocalModuleTargetAddress.Key(appliedLm.Address, appliedLm.Port)
                        : msiLm != null || managedLm != null
                            ? GetLmEndpointText(item, draft, inventory, managedLm, msiLm) : "Не подтверждён";
                    targetRow.Cells["LmState"].Value = isRemoteLm ? "Выбран по адресу" : GetLmStateText(inventory, managedLm, msiLm);
                    targetRow.Cells["LmObservedState"].Value = LastObservedLmState(item.Kkt);
                    targetRow.Cells["LmRole"].Value = isRemoteLm ? "По адресу" : GetMsiRoleText(msiLm);
                    targetRow.Cells["LmInstallRoot"].Value = msiLm == null ? string.Empty : msiLm.InstallRoot;
                    targetRow.Cells["LmOwnership"].Value = GetMsiOwnershipText(msiLm);
                    targetRow.Cells["EsmLinkState"].Value = GetEsmLinkStateText(item);
                    string organization = OrganizationNameProvider == null ? string.Empty
                        : OrganizationNameProvider(item.Kkt.KktSerial, item.Kkt.KktInn);
                    OperatorTheme.SetOrganizationCell(targetRow, organization);
                    targetRow.Cells["LmEndpoint"].ToolTipText =
                        "Адрес ЛМ из служебных данных программы. Фактический конфиг контроллера здесь не считывается.";
                    bool create = _newModules.Contains(KktLmStore.Key(item.Kkt));
                    if (create) matchesSaved = null;
                    targetRow.Cells["DesiredLmEndpoint"].Value = create ? "Новый ЛМ на этом ПК" : isRemoteLm ? remoteLm
                        : msiLm == null ? "Автоматически на этом ПК"
                        : LocalModuleTargetAddress.Key(LocalModuleTargetAddress.Local, msiLm.ApiPort);
                    targetRow.Cells["LmTargetState"].Value = create ? "Установка запланирована" : !matchesSaved.HasValue ? "Применение не подтверждено"
                        : matchesSaved.Value ? "Совпадает по данным программы" : "Параметры отличаются";
                    targetRow.Cells["LmTargetState"].ToolTipText =
                        "Сравниваются выбранный адрес и служебные данные программы. Статус Ready и фактическая готовность ЛМ проверяются отдельно.";
                    targetRow.Cells["LmTargetState"].Style.ForeColor = !matchesSaved.HasValue
                        ? OperatorTheme.Muted : matchesSaved.Value ? OperatorTheme.Ink : OperatorTheme.Warning;
                    string controllerEndpoint;
                    targetRow.Cells["ControllerEndpoint"].Value = _savedControllerEndpoints.TryGetValue(item.Kkt.KktSerial, out controllerEndpoint)
                            ? controllerEndpoint : "Не подтверждён";
                    targetRow.Cells["ControllerEndpoint"].ToolTipText =
                        "Адрес контроллера по служебным данным программы. Он может быть 127.0.0.1 и при сетевом ЛМ; фактическую привязку ЕСМ проверьте диагностикой.";
                    LmServiceInventoryItem removable = FindRemovalInventory(
                        removalInventory,
                        item.Kkt.KktSerial);
                    _grid.Rows[rowIndex].Tag = new LmGatewayGridRow(
                        item,
                        removable ?? inventory,
                        item.Kkt.KktInn, isRemoteLm, matchesSaved);
                    if (item.LastBindingStatus == LmGatewayBindingStatus.BindingVerified)
                    {
                        _grid.Rows[rowIndex].Cells["EsmLinkState"].Style.ForeColor = OperatorTheme.Green;
                    }
                    else if (item.LastBindingStatus == LmGatewayBindingStatus.BindingAccepted)
                    {
                        _grid.Rows[rowIndex].Cells["EsmLinkState"].Style.ForeColor = OperatorTheme.Blue;
                    }
                    else if (item.LastBindingStatus == LmGatewayBindingStatus.BindingObserved)
                    {
                        _grid.Rows[rowIndex].Cells["EsmLinkState"].Style.ForeColor = OperatorTheme.Blue;
                    }
                    else if (item.LastBindingStatus == LmGatewayBindingStatus.RequiresAttention)
                    {
                        _grid.Rows[rowIndex].Cells["EsmLinkState"].Style.ForeColor = OperatorTheme.Warning;
                    }
                    else if (item.LastBindingStatus.HasValue)
                    {
                        _grid.Rows[rowIndex].Cells["EsmLinkState"].Style.ForeColor = OperatorTheme.Error;
                    }
                    if (string.Equals(item.Kkt.KktSerial, selectedSerial, StringComparison.Ordinal))
                    {
                        rowToSelect = rowIndex;
                    }
                }

                if (_currentDiscovery != null)
                {
                    foreach (LmGatewayDiscoveryIssue issue in _currentDiscovery.Issues)
                    {
                        KktInstanceInfo instance = issue.Instance;
                        if (instance == null) continue;
                        registeredSerials.Add(issue.InstanceId);
                        string failure = (issue.DkktUnavailable ? "ДККТ 2003. " : "Регистрация не подтверждена. ") + issue.Message;
                        DataGridViewRow row = GetDisplayRow(nextRow++, issue.InstanceId, false, true);
                        row.Cells["KktOrdinal"].Value = "—";
                        row.Cells["KktSerial"].Value = issue.InstanceId;
                        RenderUnavailableCard(row, issue);
                        row.Cells["EsmLinkState"].Style.WrapMode = DataGridViewTriState.False;
                        row.Cells["EsmLinkState"].Value = failure;
                        row.Tag = issue;
                        row.Cells["KktServicePort"].Value = instance.Port;
                        row.Cells["KktSerial"].ToolTipText = "Идентификатор экземпляра ЕСМ. Данные регистрации недоступны.";
                        row.Cells["EsmLinkState"].ToolTipText = failure + " Состояние службы ЕСМ: " + instance.ServiceState;
                        row.Cells["EsmLinkState"].Style.ForeColor = OperatorTheme.Warning;
                        if (string.Equals(issue.InstanceId, selectedSerial, StringComparison.Ordinal))
                            rowToSelect = row.Index;
                    }
                }

                for (int index = 0; index < removalInventory.Count; index++)
                {
                    LmServiceInventoryItem inventory = removalInventory[index];
                    if (inventory == null ||
                        string.IsNullOrWhiteSpace(inventory.KktSerial) ||
                        registeredSerials.Contains(inventory.KktSerial))
                    {
                        continue;
                    }

                    ManagedLocalModuleInventoryItem managedLm =
                        _managedLocalModuleInventory.Find(inventory.KktSerial);
                    string inn = managedLm == null
                        ? string.Empty
                        : (managedLm.Inn ?? string.Empty);
                    string ordinal = managedLm != null && managedLm.KktOrdinal > 0
                        ? managedLm.KktOrdinal.ToString(CultureInfo.InvariantCulture)
                        : "—";
                    string softwarePort = managedLm != null &&
                        managedLm.SoftwarePort > 0
                            ? managedLm.SoftwarePort.ToString(
                                CultureInfo.InvariantCulture)
                            : string.Empty;
                    var orphan = GetDisplayRow(nextRow++, inventory.KktSerial, false, false);
                    int orphanRowIndex = orphan.Index;
                    orphan.Cells["KktOrdinal"].Value = ordinal;
                    orphan.Cells["KktSerial"].Value = inventory.KktSerial;
                    orphan.Cells["KktInn"].Value = inn;
                    orphan.Cells["KktSoftwarePort"].Value = softwarePort;
                    orphan.Cells["LmEndpoint"].Value = GetLmEndpointText(null, null, inventory, managedLm);
                    orphan.Cells["LmState"].Value = GetLmStateText(inventory, managedLm);
                    orphan.Cells["LmRole"].Value = "Старый комплект";
                    orphan.Cells["LmOwnership"].Value = "Старая схема";
                    orphan.Cells["EsmLinkState"].Value = "Нет в ЕСМ";
                    _grid.Rows[orphanRowIndex].Tag = new LmGatewayGridRow(
                        null,
                        inventory,
                        inn);
                    OperatorTheme.SetOrganizationCell(_grid.Rows[orphanRowIndex], OrganizationNameProvider == null
                        ? string.Empty : OrganizationNameProvider(inventory.KktSerial, inn));
                    _grid.Rows[orphanRowIndex].Cells["EsmLinkState"].Style.ForeColor = OperatorTheme.Warning;
                    if (string.Equals(
                        inventory.KktSerial,
                        selectedSerial,
                        StringComparison.Ordinal))
                    {
                        rowToSelect = orphanRowIndex;
                    }
                }

                while (_grid.Rows.Count > nextRow) _grid.Rows.RemoveAt(_grid.Rows.Count - 1);
                if (rowToSelect >= 0)
                {
                    _grid.Rows[rowToSelect].Selected = true;
                    _grid.CurrentCell = _grid.Rows[rowToSelect].Cells[selectedColumn];
                }
                else if (_grid.Rows.Count > 0)
                {
                    _grid.Rows[0].Selected = true;
                    _grid.CurrentCell = _grid.Rows[0].Cells["KktSerial"];
                }
                if (top >= 0 && _grid.Rows.Count > 0 && _grid.Visible)
                {
                    _grid.FirstDisplayedScrollingRowIndex = Math.Min(top, _grid.Rows.Count - 1);
                    if (rowToSelect >= 0 && !_grid.Rows[rowToSelect].Displayed)
                        _grid.FirstDisplayedScrollingRowIndex = rowToSelect;
                }
                if (left > 0 && _grid.Visible) _grid.HorizontalScrollingOffset = left;
            }
            finally
            {
                _loadingGrid = false;
            }

            CheckMarkContexts(_currentDiscovery);
            UpdateActionState();
        }

        private DataGridViewRow GetDisplayRow(int index, string serial, bool registered, bool issue)
        {
            if (index < _grid.Rows.Count)
            {
                DataGridViewRow previous = _grid.Rows[index];
                var context = previous.Tag as LmGatewayGridRow;
                if (Convert.ToString(previous.Cells["KktSerial"].Value) == serial &&
                    registered == (context != null && context.SessionRow != null) &&
                    issue == (previous.Tag is LmGatewayDiscoveryIssue))
                    return previous;
                // The rest of the table can move when a KKT is added, removed or changes kind.
                while (_grid.Rows.Count > index) _grid.Rows.RemoveAt(_grid.Rows.Count - 1);
            }
            return _grid.Rows[_grid.Rows.Add()];
        }

        private void RenderUnavailableCard(DataGridViewRow row, LmGatewayDiscoveryIssue issue)
        {
            var known = issue.LastKnown;
            string serial = issue.InstanceId;
            string port = issue.Instance.SoftPort;
            if (string.IsNullOrEmpty(port) || port == "0")
                port = known == null || string.IsNullOrEmpty(known.SoftwarePort) ? "—" : known.SoftwarePort + " *";
            row.Cells["KktSoftwarePort"].Value = port;
            row.Cells["KktInn"].Value = known == null ? null : known.Inn;
            row.Cells["KktInn"].ToolTipText = known == null ? "" : known.Source;
            OperatorTheme.SetOrganizationCell(row, known == null || OrganizationNameProvider == null ? "" :
                OrganizationNameProvider(serial, known.Inn));
            row.Cells["LmObservedState"].Value = issue.DkktUnavailable ? "ДККТ 2003" : "Нет данных";
            row.Cells["LmObservedState"].ToolTipText = known == null ? "" : known.Source;
            row.Cells["LmObservedState"].Style.ForeColor = OperatorTheme.Warning;
            row.Cells["LmTargetState"].Value = known == null ? null : known.Source;
            row.Cells["DesiredLmEndpoint"].Value = issue.SavedEndpoint;
            string controller;
            bool local = issue.DkktUnavailable && new Uri(_baseUrlProvider()).IsLoopback;
            row.Cells["ControllerEndpoint"].Value = local && _savedControllerEndpoints.TryGetValue(serial, out controller)
                ? controller : null;
            string address = local ? DescribeAppliedLmTarget(serial) : null;
            row.Cells["LmEndpoint"].Value = address;
            var msi = local && known != null ? FindMsiInventoryByInn(known.Inn) : null;
            row.Cells["LmState"].Value = msi != null && !_serviceInventoryStale &&
                address == LocalModuleTargetAddress.Key(LocalModuleTargetAddress.Local, msi.ApiPort)
                ? GetLmStateText(null, null, msi) : "Не проверен";
        }

        private LmGatewayBindingSessionRow GetSelectedSessionRow()
        {
            if (_grid.CurrentRow == null)
            {
                return null;
            }

            LmGatewayGridRow context = _grid.CurrentRow.Tag as LmGatewayGridRow;
            return context == null ? null : context.SessionRow;
        }

        private static LmServiceInventoryItem FindRemovalInventory(
            IList<LmServiceInventoryItem> inventory,
            string serial)
        {
            if (inventory == null) return null;
            for (int index = 0; index < inventory.Count; index++)
            {
                if (inventory[index] != null && string.Equals(
                    inventory[index].KktSerial,
                    serial,
                    StringComparison.Ordinal))
                {
                    return inventory[index];
                }
            }
            return null;
        }

        private void ReportDiscoveryProgress(LmGatewayProgress progress)
        {
            if (progress == null)
            {
                return;
            }

            PostToUi(delegate
            {
                _statusLabel.Text = progress.Stage + " " + progress.Current.ToString() + "/" +
                    progress.Total.ToString() + ": " + progress.InstanceId;
            });
        }

        private void CancelCurrentOperation()
        {
            if (_cancellation == null || _cancellation.IsCancellationRequested)
            {
                return;
            }

            _cancellation.Cancel();
            _statusLabel.Text = "Остановка запрошена. Текущая ККТ завершится безопасно; следующие не начнутся.";
        }

        private void UpdateActionState()
        {
            if (IsDisposed || Disposing)
            {
                return;
            }

            bool idle = !_running && !_hostBusy;
            bool hasKkts = _session.Rows.Count > 0;

            _refreshButton.Enabled = idle;
            UpdateServiceActionState(idle && !_esmDataStale, hasKkts);
            var issue = _grid.CurrentRow == null ? null : _grid.CurrentRow.Tag as LmGatewayDiscoveryIssue;
            if (idle && issue != null)
                _selectionActionHintLabel.Text = issue.DkktUnavailable ? DkktHint(issue) :
                    "Регистрация ККТ не подтверждена. Подробности — в разделе «Сведения».";
            _grid.Enabled = idle;
            _showServiceOperationsButton.Enabled = idle;
            _showDetailsButton.Enabled = idle && _grid.CurrentRow != null;
            if (idle && _esmDataStale)
                _selectionActionHintLabel.Text = "Список ККТ устарел. Перед записью нажмите «Обновить данные».";
            UpdateSelectionSummary();
            _showOverviewResult.Enabled = idle && _selectionReport.HasResult;
            UpdateOverviewLmEditor();
            if (idle && _serviceInventoryStale)
                _selectionActionHintLabel.Text = FreshnessText("Локальные службы", false, _lastLocalRead);
            _cancelButton.Visible = _running;
            _cancelButton.Enabled = _running && _cancellation != null && !_cancellation.IsCancellationRequested;
            _serviceCancelButton.Visible = _running;
            _serviceCancelButton.Enabled = _cancelButton.Enabled;
        }

        private void RaiseOperationStateChanged(bool busy)
        {
            Action<bool> handler = OperationStateChanged;
            if (handler != null)
            {
                handler(busy);
            }
        }

        private void PostToUi(Action action)
        {
            if (action == null || IsDisposed || Disposing)
            {
                return;
            }

            try
            {
                if (InvokeRequired)
                {
                    BeginInvoke(new Action(delegate
                    {
                        if (!IsDisposed && !Disposing) action();
                    }));
                }
                else
                {
                    action();
                }
            }
            catch (InvalidOperationException)
            {
            }
        }

        private void Log(string text)
        {
            if (_logger != null)
            {
                _logger(SensitiveDataMasker.Mask(text));
            }
        }

        private static int _traceEnvironmentState;

        private static void TraceDecision(string text)
        {
            if (string.IsNullOrEmpty(text)) return;
            try
            {
                FieldTrace.Decision(text);
            }
            catch
            {
            }
        }

        private static string TraceKktBasic(LmGatewayKkt kkt)
        {
            if (kkt == null) return "ККТ не указана";
            return "ККТ " + (kkt.KktSerial ?? string.Empty) +
                " · ИНН " + (kkt.KktInn ?? string.Empty) +
                " · порт ПО " + (kkt.SoftPort ?? string.Empty) +
                " · порт ЕСМ " + (kkt.Port ?? string.Empty);
        }

        private string TraceKktCom(LmGatewayKkt kkt)
        {
            string com = "не удерживается";
            if (kkt != null && !string.IsNullOrEmpty(kkt.KktSerial))
            {
                IKktConnectionLease lease;
                if (_connectedKkts.TryGetValue(kkt.KktSerial, out lease) &&
                    lease != null && lease.Identity != null &&
                    !string.IsNullOrWhiteSpace(lease.Identity.PortName))
                {
                    com = lease.Identity.PortName.Trim();
                }
            }
            return TraceKktBasic(kkt) + " · COM " + com;
        }

        private static void TraceEnvironmentOnce()
        {
            if (System.Threading.Interlocked.Exchange(ref _traceEnvironmentState, 1) != 0) return;
            string app = string.Empty;
            try { app = Application.ProductVersion; }
            catch { }
            string os = Environment.OSVersion == null ? string.Empty : Environment.OSVersion.VersionString;
            string runtime = Environment.Version == null ? string.Empty : Environment.Version.ToString();
            TraceDecision("Среда: MultiKKT " + app + ", ОС " + os + ", .NET " + runtime +
                ", " + (IntPtr.Size == 8 ? "x64" : "x86") + ".");
        }

        private string TraceMsiSelection()
        {
            if (_localModuleInstallerSelection == null) return "MSI не выбран";
            return "MSI " + (_localModuleInstallerSelection.FileName ?? string.Empty) +
                " версии " + (_localModuleInstallerSelection.ProductVersion ?? string.Empty);
        }

        private static string TraceCatalogEntry(LmCatalogEntry entry)
        {
            if (entry == null) return "ЛМ без данных";
            return (entry.Endpoint ?? string.Empty) +
                " (служба " + (entry.ServiceName ?? string.Empty) +
                ", ИНН ЛМ " + (entry.Inn ?? string.Empty) +
                ", ИНН учёта " + (entry.InventoryInn ?? string.Empty) +
                ", состояние " + (entry.ApiState ?? string.Empty) +
                ", версия " + (entry.Version ?? string.Empty) +
                ", доступен " + (entry.IsAvailable ? "да" : "нет") +
                (string.IsNullOrEmpty(entry.CheckIssue) ? string.Empty : ", причина " + entry.CheckIssue) + ")";
        }

        /// <summary>
        /// Приёмник подробностей сбоя (полное исключение со стеком), который
        /// хозяин формы направляет только в файл; маскирует он сам.
        /// </summary>
        internal Action<string> DetailLogger { get; set; }

        // Всё, что требует прав, выполняет отдельный elevated-помощник, и до
        // его ответа журнал молчит: со стороны это неотличимо от зависания.
        // Пока идёт ожидание, стадия сама отмечается в журнале.
        private const int HeartbeatMilliseconds = 20000;

        private static string ElevationHint()
        {
            return ProvisionerProcessLauncher.IsAlreadyElevated()
                ? "запрос UAC не потребуется"
                : "подтвердите UAC";
        }

        private async Task<T> WithHeartbeatAsync<T>(
            string stageName,
            Task<T> work)
        {
            if (work == null) throw new ArgumentNullException("work");
            DateTime started = DateTime.UtcNow;
            ProvisionerStepTrace.Restart(stageName);
            Log(stageName + ": начало операции.\r\n");
            string lastReported = string.Empty;
            while (true)
            {
                Task finished = await Task.WhenAny(
                    work,
                    Task.Delay(HeartbeatMilliseconds)).ConfigureAwait(true);
                if (ReferenceEquals(finished, work))
                {
                    break;
                }
                TimeSpan elapsed = DateTime.UtcNow - started;
                // Помощник пишет каждый свой шаг в общий след, поэтому окно
                // может назвать текущую операцию, а не только время ожидания.
                string step = ProvisionerStepTrace.ReadLastStep();
                // След начинается со времени начала шага: «сейчас: 17:06:35»
                // читалось как застывшие часы, хотя шаг просто длинный.
                string title = step.Length > 9 && step[2] == ':' && step[5] == ':' && step[8] == ' '
                    ? step.Substring(9) : step;
                if (title == "=== " + stageName + " ===") title = string.Empty;
                title = SensitiveDataMasker.Mask(title);
                _statusLabel.Text = stageName + ": прошло " +
                    ((int)elapsed.TotalMinutes).ToString() + " мин " +
                    elapsed.Seconds.ToString("00") + " с" +
                    (title.Length == 0 ? "." : ". " + title);
                if (title.Length != 0 && title != lastReported)
                {
                    Log(stageName + ": " + title + "\r\n");
                    lastReported = title;
                }
            }
            return await work.ConfigureAwait(true);
        }

    }
}
