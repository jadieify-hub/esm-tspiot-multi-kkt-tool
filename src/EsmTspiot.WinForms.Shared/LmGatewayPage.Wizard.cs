using System;
using System.Collections.Generic;
using System.Drawing;
using System.Text;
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
        private readonly AntdUI.Button _showServiceOperationsButton = new AntdUI.Button();
        private readonly AntdUI.Button _showDetailsButton = new AntdUI.Button();
        private readonly AntdUI.Button _initializeLmButton = new AntdUI.Button();
        private readonly AntdUI.Button _checkGismtButton = new AntdUI.Button();
        private readonly AntdUI.Button _serviceCancelButton = new AntdUI.Button();
        private Form _serviceOperationsWindow;
        private readonly Panel _serviceOperations = new Panel();
        private readonly AntdUI.Button _showOverviewResult = new AntdUI.Button();
        private readonly AntdUI.Button _saveOverviewLm = new AntdUI.Button();
        private readonly AntdUI.Button _applyOverviewLm = new AntdUI.Button();
        private readonly TableLayoutPanel _overviewEditorHost = new TableLayoutPanel();
        private readonly Panel _overviewEditorPanel = new Panel();
        private FlowLayoutPanel _overviewActions;
        private LmSetupEditor _overviewLmEditor;
        private readonly Dictionary<string, KeyValuePair<LmGatewayKkt, string>> _lastLmStates =
            new Dictionary<string, KeyValuePair<LmGatewayKkt, string>>(StringComparer.Ordinal);
        private LmGatewayKkt _overviewEditTarget;
        private string _overviewEditUrl;
        private readonly Label _selectionSummary = new Label();
        private readonly Label _selectionCaption = new Label();
        private readonly KktSelectionReport _selectionReport;
        internal event Action KktSelectionChanged;

        internal LmGatewayKkt SelectedKkt
        {
            get
            {
                LmGatewayBindingSessionRow row = GetSelectedSessionRow();
                return row == null || row.Kkt == null ? null : CopyKktForPlanning(row.Kkt);
            }
        }

        internal void ShowServiceOperations()
        {
            var window = _serviceOperationsWindow;
            if (window.Visible)
            {
                window.Activate();
                return;
            }
            Form owner = FindForm();
            Rectangle area = Screen.FromControl(owner ?? (Control)this).WorkingArea;
            Rectangle bounds = owner == null ? area : owner.Bounds;
            window.Size = new Size(Math.Min(window.Width, area.Width), Math.Min(window.Height, area.Height));
            int x = bounds.Left + (bounds.Width - window.Width) / 2;
            int y = bounds.Top + (bounds.Height - window.Height) / 2;
            window.Location = new Point(Math.Max(area.Left, Math.Min(x, area.Right - window.Width)),
                Math.Max(area.Top, Math.Min(y, area.Bottom - window.Height)));
            window.Show(owner);
        }

        internal void InvalidateDestination()
        {
            DisposeOverviewLmEditor();
            _lastInventoryRead = null;
            _serviceFreshness.Text = string.Empty;
            _lastLmStates.Clear();
            _lastConfirmed.Clear();
            _guidedChecks.Clear();
            ++_guidedRevision;
            _appliedLmTargets.Clear();
            _savedControllerEndpoints.Clear();
            _newModules.Clear();
            _shownGuidedResult = null;
            _lastRemoteEndpoints.Clear();
            _lmSetupCredentials.Clear();
            _session.ReplaceDiscovery(null);
            _currentDiscovery = null;
            _hasLoaded = false;
            _selectionReport.Clear();
            _grid.Rows.Clear();
            _statusLabel.Text = "Адрес ЕСМ изменён. Обновите данные касс.";
            UpdateActionState();
        }

        private Control BuildOverviewLmEditorHost()
        {
            _overviewEditorHost.Dock = DockStyle.Top;
            _overviewEditorHost.AutoSize = true;
            _overviewEditorHost.ColumnCount = 1;
            _overviewEditorHost.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            _overviewEditorHost.Margin = Padding.Empty;
            _overviewEditorPanel.Dock = DockStyle.Top;
            _overviewEditorPanel.AutoSize = true;
            _overviewEditorPanel.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            _overviewEditorPanel.Margin = Padding.Empty;
            _overviewEditorHost.Controls.Add(_overviewEditorPanel, 0, 0);
            var actions = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true,
                FlowDirection = FlowDirection.RightToLeft, Margin = Padding.Empty };
            ConfigureButton(_saveOverviewLm, "Сохранить без установки");
            OperatorTheme.Button(_saveOverviewLm, true);
            _saveOverviewLm.Name = "overview-lm-save";
            _saveOverviewLm.Height = 29;
            _saveOverviewLm.Click += async delegate { await ApplyOverviewLmAsync(false); };
            ConfigureButton(_applyOverviewLm, "Сохранить и применить");
            _applyOverviewLm.Height = 29;
            _applyOverviewLm.Name = "overview-lm-apply";
            _applyOverviewLm.Click += async delegate { await ApplyOverviewLmAsync(true); };
            var close = new AntdUI.Button { Name = "overview-lm-close" };
            ConfigureButton(close, "Закрыть");
            close.Click += delegate { DisposeOverviewLmEditor(); UpdateActionState(); };
            actions.Controls.Add(_saveOverviewLm);
            actions.Controls.Add(_applyOverviewLm);
            actions.Controls.Add(close);
            _overviewEditorHost.Controls.Add(actions, 0, 1);
            _overviewEditorHost.Visible = false;
            return _overviewEditorHost;
        }

        private void OpenOverviewLmEditor()
        {
            LmGatewayKkt selected = SelectedKkt;
            if (_running || _hostBusy || selected == null || !selected.RegistrationConfirmed) return;
            DisposeOverviewLmEditor();
            _overviewEditTarget = selected;
            _overviewEditUrl = ValidateAndReadBaseUrl();
            var inns = new SortedSet<string>(StringComparer.Ordinal);
            foreach (LmGatewayBindingSessionRow row in _session.Rows)
                if (row.Kkt.RegistrationConfirmed) inns.Add(row.Kkt.KktInn);
            int ordinal = 0;
            foreach (string inn in inns)
            {
                if (StringComparer.Ordinal.Compare(inn, selected.KktInn) >= 0) break;
                ordinal++;
            }
            var scoped = new[] { selected };
            try { _overviewLmEditor = CreateLmSetupEditor(scoped, ordinal, restorePlacement: true); }
            catch (System.IO.InvalidDataException ex)
            {
                _statusLabel.Text = ex.Message;
                if (GuidedStepRequested != null) GuidedStepRequested(selected.KktSerial, 3);
                return;
            }
            _overviewLmEditor.UpdateKktSummary(scoped, OrganizationNameProvider);
            _overviewLmEditor.InputsChanged += UpdateOverviewLmEditor;
            _overviewEditorPanel.Controls.Add(_overviewLmEditor);
            UpdateOverviewLmEditor();
        }

        private void DisposeOverviewLmEditor()
        {
            if (_overviewLmEditor != null) _overviewLmEditor.Dispose();
            _overviewLmEditor = null;
            _overviewEditTarget = null;
            _overviewEditUrl = null;
        }

        private void UpdateOverviewLmEditor()
        {
            if (_overviewActions == null) return;
            bool sameTarget = _overviewEditTarget == null || SameRegisteredKkt(_overviewEditTarget, SelectedKkt);
            bool editing = _overviewLmEditor != null;
            _overviewActions.Visible = !editing;
            _showOverviewResult.Visible = !editing && _selectionReport.HasResult;
            _overviewEditorHost.Visible = editing;
            _overviewEditorHost.Enabled = !_running && !_hostBusy;
            if (!editing) return;
            _saveOverviewLm.Enabled = _applyOverviewLm.Enabled = false;
            if (!_overviewEditorHost.Enabled || _esmDataStale) return;
            if (!sameTarget)
            {
                _selectionActionHintLabel.Text = "Выбранная ККТ изменилась. Закройте редактор и выберите кассу заново.";
                return;
            }
            if (_overviewLmEditor.FmuApiMode != FmuApiMode)
                _overviewLmEditor.FmuApiMode = FmuApiMode;
            IDictionary<string, string> endpoints;
            IDictionary<string, LmGatewayCredentials> credentials;
            string problem;
            _saveOverviewLm.Enabled = _applyOverviewLm.Enabled = _overviewLmEditor.TryReadValues(out endpoints, out credentials, out problem);
            LmSetupEditor.ClearCredentials(credentials);
            _selectionActionHintLabel.Text = problem ?? "Сохранённый выбор применится при следующей автоматической настройке.";
        }

        private async Task ApplyOverviewLmAsync(bool apply)
        {
            LmGatewayKkt expected = _overviewEditTarget;
            string destination = _overviewEditUrl;
            if (_overviewLmEditor == null || !SameRegisteredKkt(expected, SelectedKkt) || _running || _hostBusy || _esmDataStale) return;
            IDictionary<string, string> endpoints;
            IDictionary<string, LmGatewayCredentials> credentials;
            string problem;
            if (!_overviewLmEditor.TryReadValues(out endpoints, out credentials, out problem)) return;
            string key = KktLmStore.Key(expected);
            endpoints = new Dictionary<string, string> { { key, endpoints[expected.KktInn] } };
            credentials = new Dictionary<string, LmGatewayCredentials> { { key, credentials[expected.KktInn] } };
            try
            {
                await RunOperationAsync(async delegate(CancellationToken cancellation)
                {
                    if (!string.Equals(destination, ValidateAndReadBaseUrl(), StringComparison.Ordinal))
                        throw new InvalidOperationException("Адрес ЕСМ изменён. Обновите список ККТ.");
                    var create = _overviewLmEditor.NewModule ? new HashSet<string> { key } : null;
                    SaveKktTargets(new[] { expected }, endpoints, credentials, newModules: create);
                    DisposeOverviewLmEditor();
                    _statusLabel.Text = "ККТ " + expected.KktSerial + " · выбор ЛМ сохранён для автоматической настройки.";
                    _selectionReport.Record(expected.KktSerial, "Выбор ЛМ", "Выбор сохранён для автоматической настройки",
                        "ККТ " + expected.KktSerial + " · " + (create != null ? "Новый ЛМ на этом ПК"
                            : endpoints[key].Length == 0 ? "Авто" : endpoints[key]));
                    if (!apply) return;
                    LmGatewayKkt actual = await ReadDiagnosticKktAsync(destination, expected.KktSerial, cancellation);
                    if (!SameRegisteredKkt(expected, actual))
                        throw new InvalidOperationException("Данные ККТ изменились. Обновите список перед записью.");
                    FullAutomaticLocalSetupOutcome outcome = await RunFullAutomaticLocalSetupFromHostAsync(
                        new[] { actual }, cancellation, endpoints, async delegate(CancellationToken beforeWrite, IDictionary<string, string> moduleIds)
                        {
                            LmGatewayKkt fresh = await ReadDiagnosticKktAsync(destination, expected.KktSerial, beforeWrite);
                            if (!SameRegisteredKkt(expected, fresh))
                                throw new InvalidOperationException("Данные ККТ изменились. Обновите список перед записью.");
                            SaveKktTargets(new[] { fresh }, endpoints, credentials, moduleIds);
                        }, credentials, create);
                    if (outcome.InstallerDeferred) return;
                    string report = outcome.FormatSummary();
                    _selectionReport.Record(expected.KktSerial, "Настройка ЛМ ЧЗ",
                        outcome.Complete ? "Настройки применены" : "Настройка завершена не полностью", report);
                }, (apply ? "Настройка ЛМ · ККТ " : "Сохранение выбора ЛМ · ККТ ") + expected.KktSerial);
            }
            finally { LmSetupEditor.ClearCredentials(credentials); }
        }

        internal static bool SameRegisteredKkt(LmGatewayKkt expected, LmGatewayKkt found)
        {
            return expected != null && found != null && found.RegistrationConfirmed &&
                expected.KktSerial == found.KktSerial && expected.InstanceId == found.InstanceId &&
                expected.FnSerial == found.FnSerial && expected.KktInn == found.KktInn &&
                expected.Port == found.Port && expected.SoftPort == found.SoftPort && expected.DkktPort == found.DkktPort;
        }

        internal async Task<string> DiagnoseKktAsync(string serial)
        {
            if (_running || _hostBusy || FmuApiMode) return null;
            string report = null;
            await RunOperationAsync(async delegate(CancellationToken cancellation)
            {
                string baseUrl = ValidateAndReadBaseUrl();
                if (!SelectOverviewKkt(serial))
                {
                    // Диагностика из мастера может открыться до первого обновления обзора.
                    await RefreshCoreAsync(cancellation);
                    if (!SelectOverviewKkt(serial))
                        throw new InvalidOperationException("ККТ " + serial + " отсутствует в обзоре или её регистрация не подтверждена.");
                }
                LmGatewayKkt selected = await ReadDiagnosticKktAsync(baseUrl, serial, cancellation);
                LmGatewayTarget expected;
                _appliedLmTargets.TryGetValue(serial, out expected);
                LmGatewayReadbackObservation observation = await _readbackWorkflow.ReadAsync(
                    baseUrl, selected, expected == null ? null : expected.Address,
                    expected == null ? null : expected.Port.ToString(), cancellation);
                var text = new StringBuilder();
                text.AppendLine("ККТ " + serial + " · ИНН " + selected.KktInn);
                text.AppendLine("ЕСМ доступен. ККТ зарегистрирована.");
                text.AppendLine(SensitiveDataMasker.Mask(observation.Details));
                string observed = observation.Details;
                if (observation.IdentityMatches && !string.IsNullOrWhiteSpace(observation.LmStatus))
                    observed = observation.LmStatus + (string.IsNullOrEmpty(observation.LmAddress)
                        ? string.Empty : " · " + observation.LmAddress + ":" + observation.LmPort);
                report = text.ToString();
                RecordGuidedCheck(selected, observation);
                RecordLmState(selected, observation);
                _selectionReport.Record(serial, "Диагностика ЛМ", observed, report);
                _statusLabel.Text = "Диагностика ККТ " + serial + " завершена.";
                Log(report + Environment.NewLine);
            }, "Диагностика выбранной ККТ " + serial + "...");
            return report ?? (IsDisposed || Disposing ? null : _statusLabel.Text);
        }

        private void RecordLmState(LmGatewayKkt kkt, LmGatewayReadbackObservation observation)
        {
            if (!observation.IdentityMatches || string.IsNullOrWhiteSpace(observation.LmStatus)) return;
            string state = observation.LmStatus;
            if (string.Equals(state, "initialization", StringComparison.OrdinalIgnoreCase))
                state = "Идёт инициализация";
            if (string.Equals(state, "ready", StringComparison.OrdinalIgnoreCase)) state = "Ready";
            state += " · проверено в " + DateTime.Now.ToString("HH:mm:ss");
            _lastLmStates[kkt.KktSerial] = new KeyValuePair<LmGatewayKkt, string>(kkt, state);
            foreach (DataGridViewRow row in _grid.Rows)
                if (string.Equals(Convert.ToString(row.Cells["KktSerial"].Value), kkt.KktSerial, StringComparison.Ordinal))
                    row.Cells["LmObservedState"].Value = state;
        }

        private string LastObservedLmState(LmGatewayKkt kkt)
        {
            KeyValuePair<LmGatewayKkt, string> last;
            return _lastLmStates.TryGetValue(kkt.KktSerial, out last) && SameRegisteredKkt(last.Key, kkt)
                ? last.Value : "Не проверено";
        }

        private string DirectCheckAddress(LmGatewayDiscoveryIssue issue)
        {
            if (issue == null || !issue.DkktUnavailable || _serviceInventoryStale) return null;
            Uri esm;
            if (!Uri.TryCreate(_baseUrlProvider(), UriKind.Absolute, out esm) || !esm.IsLoopback) return null;
            LmGatewayTarget applied;
            string endpoint = _appliedLmTargets.TryGetValue(issue.InstanceId, out applied)
                ? LocalModuleTargetAddress.Key(applied.Address, applied.Port) : issue.SavedEndpoint;
            string normalized = LmCatalog.Normalize(endpoint);
            return normalized.Length == 0 ? null : normalized;
        }

        private Task DiagnoseSelectedKktAsync()
        {
            var issue = _grid.CurrentRow == null ? null : _grid.CurrentRow.Tag as LmGatewayDiscoveryIssue;
            string address = DirectCheckAddress(issue);
            if (!string.IsNullOrEmpty(address))
                return RunOperationAsync(async delegate(CancellationToken cancellation)
                {
                    var link = new LmCatalogReference { KktSerial = issue.InstanceId, Endpoint = address };
                    var result = await new LmCatalogDiscovery().DiscoverAsync(new[] { link },
                        ep => _guidedCatalog == null ? null : _guidedCatalog.GetCredentials(ep),
                        cancellation, onlyEndpoint: address);
                    cancellation.ThrowIfCancellationRequested();
                    string state = "Нет данных";
                    foreach (var item in result.Entries)
                        if (item.Endpoint == address)
                        {
                            state = LmCatalogControl.State(item);
                            if (!string.IsNullOrEmpty(item.Inn)) state += " · ИНН " + item.Inn;
                            if (issue.LastKnown != null && !string.IsNullOrEmpty(item.Inn) && item.Inn != issue.LastKnown.Inn)
                                state += " · отличается от сохранённого ИНН ККТ";
                        }
                    string report = "API ЛМ " + address + " · " + state + ". Привязка через ЕСМ не проверялась.";
                    _selectionReport.Record(issue.InstanceId, "Прямая проверка ЛМ", report, report);
                    _statusLabel.Text = report;
                    Log(report + Environment.NewLine);
                }, "Проверяем ЛМ " + address + "…");
            LmGatewayKkt kkt = SelectedKkt;
            if (kkt == null) return Task.FromResult(0);
            return DiagnoseKktAsync(kkt.KktSerial);
        }

        private async Task InitializeSelectedLmAsync(LmGatewayKkt expected = null, string target = null)
        {
            LmGatewayKkt kkt = expected ?? SelectedKkt;
            if (_running || _hostBusy || FmuApiMode || kkt == null || !kkt.RegistrationConfirmed)
                return;

            string title = "Инициализация ЛМ ЧЗ";
            if (target == null)
            {
                LmGatewayTarget applied;
                if (_appliedLmTargets.TryGetValue(kkt.KktSerial, out applied))
                    target = LmCatalog.Normalize(LocalModuleTargetAddress.Key(applied.Address, applied.Port));
            }
            var related = new SortedSet<string>();
            foreach (var link in CatalogLinks())
                if (!string.IsNullOrEmpty(target) && link.KktSerial != kkt.KktSerial &&
                    LmCatalog.Normalize(link.Endpoint) == target)
                    related.Add(link.KktSerial);
            string affected = related.Count > 0 ? "\r\nДругие кассы с этим ЛМ — " + string.Join(", ", related) : "";
            if (MessageBox.Show(this,
                "Запустить инициализацию ЛМ ЧЗ через ЕСМ кассы " + kkt.KktSerial +
                " (ИНН " + kkt.KktInn + ")?" + affected,
                title, MessageBoxButtons.YesNo, MessageBoxIcon.Question,
                MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;

            await RunOperationAsync(async delegate(CancellationToken cancellation)
            {
                string baseUrl = ValidateAndReadBaseUrl();
                LmGatewayKkt selected = await ReadDiagnosticKktAsync(baseUrl, kkt.KktSerial, cancellation);
                if (!SameRegisteredKkt(kkt, selected))
                    throw new InvalidOperationException("Реквизиты кассы изменились. Обновите список ККТ.");
                if (expected != null)
                {
                    var proof = await ReadGuidedProofAsync(selected, cancellation);
                    if (GuidedTarget(selected) != target || !ControllerMatches(proof, target) ||
                        proof.ExpectedController != proof.EsmController)
                        throw new InvalidOperationException("Маршрут изменился. Проверьте привязку.");
                    var module = await CheckGuidedTargetAsync(selected, target, KktLmStore.CreateDefault(baseUrl)
                        .ModuleId(selected, target), GetLmCredentialsForEndpoint(kkt.KktInn, target), cancellation);
                    if (!module.IsUnconfigured) throw new InvalidOperationException("Повторная инициализация не требуется.");
                }
                ApiResponse response = await _apiClient.InitializeLmAsync(baseUrl, selected.InstanceId, cancellation);
                LmGatewayReadbackObservation observation = null;
                string result = await _readbackWorkflow.ReadInitializationResultAsync(
                    baseUrl, selected, response, cancellation,
                    delegate(LmGatewayReadbackObservation observed) { observation = observed; });
                cancellation.ThrowIfCancellationRequested();
                if (observation != null) { RecordLmState(selected, observation); RecordGuidedCheck(selected, observation); }
                string report = title + " · ККТ " + selected.KktSerial + Environment.NewLine + result;
                _selectionReport.Record(selected.KktSerial, title, result, report);
                _statusLabel.Text = "ККТ " + selected.KktSerial + " · " + result;
                Log(report + Environment.NewLine);
            }, title + " · ККТ " + kkt.KktSerial + "…");
        }

        private Task CheckGismtForKktAsync(string serial)
        {
            return RunOperationAsync(async delegate(CancellationToken cancellation)
            {
                string baseUrl = ValidateAndReadBaseUrl();
                LmGatewayKkt selected = await ReadDiagnosticKktAsync(baseUrl, serial, cancellation);
                string checksum = LmServiceInventoryReader.ComputeSha256(Application.ExecutablePath);
                string result = await _apiClient.CheckGismtAsync(
                    baseUrl, selected.Port, selected.SoftPort, checksum, cancellation);
                string report = "Проверка связи с ЧЗ · ККТ " + serial + Environment.NewLine + result;
                _selectionReport.Record(serial, "Проверка связи с ЧЗ", result, report);
                _statusLabel.Text = "Связь с ЧЗ · " + SensitiveDataMasker.Mask(result);
                Log(report + Environment.NewLine);
            }, "Проверка связи с ЧЗ для ККТ " + serial + "...");
        }

        private async Task<LmGatewayKkt> ReadDiagnosticKktAsync(string baseUrl, string serial,
            CancellationToken cancellation)
        {
            LmGatewayDiscovery discovery = await DiscoverKktsAsync(baseUrl, null, cancellation, serial);
            if (!discovery.IsSuccessful) throw new InvalidOperationException(discovery.ErrorMessage);
            await ReadUnavailableCardsAsync(baseUrl, discovery, cancellation);
            foreach (LmGatewayKkt kkt in discovery.Items)
                if (kkt.KktSerial == serial && kkt.RegistrationConfirmed) return kkt;
            throw new InvalidOperationException("Регистрация выбранной ККТ не подтверждена. Обновите список.");
        }

        private bool SelectOverviewKkt(string serial)
        {
            foreach (DataGridViewRow row in _grid.Rows)
            {
                var context = row.Tag as LmGatewayGridRow;
                var kkt = context == null || context.SessionRow == null ? null : context.SessionRow.Kkt;
                if (kkt == null || !kkt.RegistrationConfirmed || kkt.KktSerial != serial) continue;
                _grid.CurrentCell = row.Cells["KktSerial"];
                return true;
            }
            return false;
        }

        private void UpdateSelectionSummary()
        {
            var selected = GetSelectedSessionRow();
            var row = _grid.CurrentRow;
            var issue = row == null ? null : row.Tag as LmGatewayDiscoveryIssue;
            _selectionReport.Select(issue != null ? issue.InstanceId : selected == null ? null : selected.Kkt.KktSerial,
                row == null ? null : Convert.ToString(row.Cells["DesiredLmEndpoint"].Value),
                row == null ? null : Convert.ToString(row.Cells["ControllerEndpoint"].Value));
        }

        internal string DescribeAppliedLmTarget(string serial)
        {
            LmGatewayTarget target;
            return _appliedLmTargets.TryGetValue(serial, out target)
                ? target.Address + ":" + target.Port : "Не проверен";
        }
    }
}
