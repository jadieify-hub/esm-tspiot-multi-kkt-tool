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
        private readonly OperatorButton _showServiceOperationsButton = new OperatorButton();
        private readonly OperatorButton _showDetailsButton = new OperatorButton();
        private readonly OperatorButton _initializeLmButton = new OperatorButton();
        private readonly OperatorButton _checkGismtButton = new OperatorButton();
        private readonly OperatorButton _serviceCancelButton = new OperatorButton();
        private Form _serviceOperationsWindow;
        private readonly Panel _serviceOperations = new Panel();
        private readonly OperatorButton _showOverviewResult = new OperatorButton();
        private readonly OperatorButton _saveOverviewLm = new OperatorButton();
        private readonly OperatorButton _applyOverviewLm = new OperatorButton();
        private readonly TableLayoutPanel _overviewEditorHost = new TableLayoutPanel();
        private readonly Panel _overviewEditorPanel = new Panel();
        private FlowLayoutPanel _overviewActions;
        private LmSetupEditor _overviewLmEditor;
        private sealed class LmReading
        {
            internal LmGatewayKkt Kkt;
            internal string Context;
            internal string Target;
            internal string Controller;
            internal string State;
        }

        private readonly Dictionary<string, LmReading> _lastLmStates =
            new Dictionary<string, LmReading>(StringComparer.Ordinal);
        private LmReading _diagnosing;
        private LmGatewayKkt _overviewEditTarget;
        private string _overviewEditUrl;
        private readonly Label _selectionSummary = new Label();
        private readonly Label _selectionCaption = new Label();
        private readonly Label _chosenAddress = new Label();
        private readonly Label _recordedAddress = new Label();
        private readonly Label _controllerAddress = new Label();
        private readonly Label _observedAddress = new Label();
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
            ReleaseKktConnections();
            DisposeOverviewLmEditor();
            _lastInventoryRead = null;
            _serviceFreshness.Text = string.Empty;
            _lastLmStates.Clear();
            _diagnosing = null;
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
            _markContexts.Clear();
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
            var close = new OperatorButton { Name = "overview-lm-close" };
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
            _selectionActionHintLabel.Text = problem ?? "Выбор применится при следующей автонастройке.";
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
                    TraceDecision("Изменение ЛМ в обзоре: " + TraceKktCom(expected) +
                        " · " + (apply ? "сохранить и применить" : "сохранить без установки") +
                        " · " + (create != null ? "новый ЛМ на этом ПК" :
                            string.IsNullOrEmpty(endpoints[key]) ? "автоматически" : endpoints[key]) + ".");
                    SaveKktTargets(new[] { expected }, endpoints, credentials, newModules: create);
                    DisposeOverviewLmEditor();
                    _statusLabel.Text = "ККТ " + expected.KktSerial + " · выбор ЛМ сохранён до закрытия MultiKKT.";
                    _selectionReport.Record(expected.KktSerial, "Выбор ЛМ", "Выбор сохранён до закрытия MultiKKT",
                        "ККТ " + expected.KktSerial + " · " + (create != null ? "Новый ЛМ на этом ПК"
                            : string.IsNullOrEmpty(endpoints[key]) ? "Авто" : endpoints[key]));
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
                var request = new LmReading { Kkt = SelectedKkt };
                request.Context = MarkContext(request.Kkt);
                _diagnosing = request;
                LmGatewayKkt selected = await ReadDiagnosticKktAsync(baseUrl, serial, cancellation);
                RequireCurrentDiagnosis(request, selected);
                LmGatewayTarget expected;
                _appliedLmTargets.TryGetValue(serial, out expected);
                string expectedTarget = expected == null ? GuidedTarget(selected)
                    : LocalModuleTargetAddress.Key(expected.Address, expected.Port);
                TraceEnvironmentOnce();
                TraceDecision("Диагностика ККТ: старт; " + TraceKktCom(selected) +
                    " · ЕСМ " + (selected.EsmVersion ?? string.Empty) +
                    " · ожидаемый ЛМ " + expectedTarget + ".");
                LmGatewayReadbackObservation observation = await ReadDisplayedModuleAsync(baseUrl, selected,
                    expectedTarget,
                    cancellation);
                cancellation.ThrowIfCancellationRequested();
                if (IsDisposed || Disposing) return;
                RequireCurrentDiagnosis(request, selected);
                TraceDecision("Диагностика ККТ: итог; " + TraceKktCom(selected) +
                    " · ожидался ЛМ " + expectedTarget +
                    " · фактически ЛМ " + (observation.LmAddress ?? string.Empty) + ":" + (observation.LmPort ?? string.Empty) +
                    " · состояние " + ObservedModuleState(observation) +
                    (string.IsNullOrEmpty(observation.LmVersion) ? string.Empty : " · версия " + observation.LmVersion) +
                    " · ответ ЕСМ доступен=" + observation.IsAvailable +
                    " · личность совпала=" + observation.IdentityMatches +
                    " · конфигурация ЛМ=" + observation.HasLmConfiguration +
                    " · " + SensitiveDataMasker.Mask(observation.Details));
                var text = new StringBuilder();
                text.AppendLine("ККТ " + serial + " · ФН " + selected.FnSerial + " · ИНН " + selected.KktInn);
                text.AppendLine("ЕСМ доступен. ККТ зарегистрирована.");
                string saved;
                if (ControllerDiffers(serial, observation.VerifiedController, out saved))
                    text.AppendLine("Контроллер отличается. Сверьте адрес в ЕСМ.");
                if (!string.IsNullOrEmpty(saved))
                    text.AppendLine("Контроллер по учёту: " + saved);
                if (!string.IsNullOrEmpty(observation.VerifiedController))
                    text.AppendLine("Проверен контроллер: " + observation.VerifiedController);
                text.AppendLine(SensitiveDataMasker.Mask(observation.Details));
                report = text.ToString();
                RecordGuidedCheck(selected, observation);
                RecordLmState(selected, observation, expectedTarget);
                _selectionReport.Record(serial, "Диагностика ЛМ", ObservedModuleState(observation), report,
                    checkedTarget: _lastLmStates[serial].Target);
                _statusLabel.Text = "Диагностика ККТ " + serial + " завершена.";
                Log(report + Environment.NewLine);
            }, "Диагностика выбранной ККТ " + serial + "...");
            _diagnosing = null;
            return report ?? (IsDisposed || Disposing ? null : _statusLabel.Text);
        }

        private void RequireCurrentDiagnosis(LmReading request, LmGatewayKkt fresh)
        {
            if (_diagnosing == request && SameRegisteredKkt(request.Kkt, fresh) &&
                SameRegisteredKkt(request.Kkt, SelectedKkt) && request.Context == MarkContext(fresh)) return;
            InvalidateLmReading(request.Kkt.KktSerial);
            throw new InvalidOperationException("Касса или маршрут изменились. Обновите список и повторите диагностику ЛМ.");
        }

        private async Task RefreshLmStatesAsync(string url, LmGatewayDiscovery discovery,
            CancellationToken cancellation, bool background)
        {
            if (FmuApiMode) return;
            var reads = new List<Task<LmGatewayReadbackObservation>>();
            var requests = new List<LmReading>();
            foreach (var kkt in discovery.Items)
            {
                if (!kkt.RegistrationConfirmed) continue;
                string target = GuidedTarget(kkt);
                requests.Add(new LmReading { Kkt = kkt, Target = target, Context = MarkContext(kkt) });
                reads.Add(ReadDisplayedModuleAsync(url, kkt, target, cancellation));
            }
            var observations = await Task.WhenAll(reads);
            cancellation.ThrowIfCancellationRequested();
            if (IsDisposed || Disposing || (background && LiveReadInterrupted()) ||
                url != (_baseUrlProvider() ?? string.Empty).Trim()) return;
            for (int i = 0; i < requests.Count; i++)
                if (requests[i].Context == MarkContext(requests[i].Kkt))
                    RecordLmState(requests[i].Kkt, observations[i], requests[i].Target, false);
        }

        private async Task<LmGatewayReadbackObservation> ReadDisplayedModuleAsync(string url, LmGatewayKkt kkt,
            string target, CancellationToken cancellation, GuidedControllerProof proof = null)
        {
            if (string.IsNullOrEmpty(target) || FmuApiMode)
                return await _readbackWorkflow.ReadStatusAsync(url, kkt, null, cancellation);
            try
            {
                return await ReadBoundModuleAsync(url, kkt, target, cancellation, proof);
            }
            catch (System.IO.InvalidDataException ex)
            {
                return new LmGatewayReadbackObservation { Details = ex.Message };
            }
        }

        private static string ObservedModuleState(LmGatewayReadbackObservation observation)
        {
            string state = observation.IdentityMatches && !string.IsNullOrWhiteSpace(observation.LmStatus)
                ? observation.LmStatus : "Не подтверждено";
            if (string.Equals(state, "not_configured", StringComparison.OrdinalIgnoreCase))
                state = observation.HasLmConfiguration ? "Не инициализирован" : "Нет связи с ЛМ";
            if (string.Equals(state, "initialization", StringComparison.OrdinalIgnoreCase))
                state = "Идёт инициализация";
            if (string.Equals(state, "ready", StringComparison.OrdinalIgnoreCase)) state = "Готов";
            if (string.Equals(state, "initialization_failed", StringComparison.OrdinalIgnoreCase)) return "Ошибка инициализации";
            if (string.Equals(state, "not_initialized", StringComparison.OrdinalIgnoreCase)) return "Не инициализирован";
            return state;
        }

        private void RecordLmState(LmGatewayKkt kkt, LmGatewayReadbackObservation observation,
            string target = null, bool updateRow = true)
        {
            if (string.IsNullOrEmpty(target) && observation.IdentityMatches && !string.IsNullOrEmpty(observation.LmAddress))
                target = observation.LmAddress + ":" + observation.LmPort;
            string state = ObservedModuleState(observation) + " · " + DateTime.Now.ToString("HH:mm:ss");
            _lastLmStates[kkt.KktSerial] = new LmReading {
                Kkt = CopyKktForPlanning(kkt), State = state, Target = string.IsNullOrEmpty(target) ? "через ЕСМ" : target,
                Controller = observation.VerifiedController,
                Context = updateRow ? MarkContext(kkt) : null
            };
            if (!updateRow) return;
            foreach (DataGridViewRow row in _grid.Rows)
            {
                var item = row.Tag as LmGatewayGridRow;
                if (item != null && item.SessionRow != null && SameRegisteredKkt(kkt, item.SessionRow.Kkt))
                    row.Cells["LmObservedState"].Value = state;
            }
        }

        private string LastObservedLmState(LmGatewayKkt kkt)
        {
            LmReading last;
            return _lastLmStates.TryGetValue(kkt.KktSerial, out last) && SameRegisteredKkt(last.Kkt, kkt)
                ? last.State : "Не проверено";
        }

        private void InvalidateLmReading(string serial)
        {
            if (_diagnosing != null && _diagnosing.Kkt.KktSerial == serial) _diagnosing = null;
            _selectionReport.InvalidateDiagnosis(serial);
            if (!_lastLmStates.Remove(serial)) return;
            foreach (DataGridViewRow row in _grid.Rows)
            {
                var item = row.Tag as LmGatewayGridRow;
                if (item != null && item.SessionRow != null && item.SessionRow.Kkt.KktSerial == serial)
                    row.Cells["LmObservedState"].Value = "Не проверено";
            }
            UpdateSelectionSummary();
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
                    TraceEnvironmentOnce();
                    TraceDecision("Прямая проверка ЛМ: старт; ККТ " + (issue.InstanceId ?? string.Empty) +
                        " · адрес " + address + ".");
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
                    TraceDecision("Прямая проверка ЛМ: итог; ККТ " + (issue.InstanceId ?? string.Empty) +
                        " · адрес " + address + " · состояние " + SensitiveDataMasker.Mask(state) +
                        " · привязка через ЕСМ не проверялась.");
                    string report = "API ЛМ " + address + " · " + state + ". Привязка через ЕСМ не проверялась.";
                    if (_grid.CurrentRow == null || _grid.CurrentRow.Tag != issue || DirectCheckAddress(issue) != address)
                        throw new InvalidOperationException("Касса или адрес изменились. Повторите проверку.");
                    _selectionReport.Record(issue.InstanceId, "Прямая проверка ЛМ", report, report,
                        checkedTarget: address);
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
            TraceEnvironmentOnce();
            if (MessageBox.Show(this,
                "Запустить инициализацию ЛМ ЧЗ через ЕСМ кассы " + kkt.KktSerial +
                " (ИНН " + kkt.KktInn + ")?" + affected,
                title, MessageBoxButtons.YesNo, MessageBoxIcon.Question,
                MessageBoxDefaultButton.Button2) != DialogResult.Yes)
            {
                TraceDecision("Ручная инициализация ЛМ: отменена оператором; " + TraceKktCom(kkt) +
                    " · ЛМ " + (target ?? string.Empty) + ".");
                return;
            }
            TraceDecision("Ручная инициализация ЛМ: старт; " + TraceKktCom(kkt) +
                " · ЛМ " + (target ?? string.Empty) +
                " · ЕСМ " + (kkt.EsmVersion ?? string.Empty) + ".");

            ++_guidedRevision;
            ApiResponse initResponse = null;
            string summary = null;
            await RunOperationAsync(async delegate(CancellationToken cancellation)
            {
                string baseUrl = ValidateAndReadBaseUrl();
                string result = await WithConnectedKktAsync(baseUrl, kkt, cancellation, async selected =>
                {
                    if (expected != null && GuidedTarget(selected) != target)
                        throw new InvalidOperationException("Маршрут изменился. Проверьте привязку.");
                    if (string.IsNullOrEmpty(target)) target = GuidedTarget(selected);
                    if (string.IsNullOrEmpty(target))
                        throw new InvalidOperationException("Не подтверждён адрес ЛМ для этой кассы. Проверьте привязку к ЕСМ.");
                    string conflict = await CheckOtherLmRoutesAsync(baseUrl, selected, target,
                        CopyRegisteredSessionKkts(), null, cancellation);
                    if (conflict != null)
                    {
                        TraceDecision("Ручная инициализация ЛМ остановлена: " + TraceKktCom(selected) +
                            " · ЛМ " + target + " · " + SensitiveDataMasker.Mask(conflict));
                        throw new InvalidOperationException("Инициализация остановлена. " + conflict);
                    }
                    string expectedController = await RequireUnconfiguredLmAsync(baseUrl, selected, target, cancellation);
                    TraceDecision("Ручная инициализация ЛМ: предусловия пройдены; " + TraceKktCom(selected) +
                        " · ЛМ " + target + " ненастроен; отправка запроса в ЕСМ.");
                    initResponse = await _apiClient.InitializeLmAsync(baseUrl, selected.InstanceId, cancellation,
                        expectedController);
                    LmGatewayReadbackObservation observation = null;
                    string message = await _readbackWorkflow.ReadInitializationResultAsync(
                        baseUrl, selected, initResponse, cancellation,
                        delegate(LmGatewayReadbackObservation observed) { observation = observed; });
                    cancellation.ThrowIfCancellationRequested();
                    if (observation != null)
                    {
                        observation = await ReadBoundModuleAsync(baseUrl, selected, target, cancellation, esm: observation);
                        RecordLmState(selected, observation, target);
                        RecordGuidedCheck(selected, observation);
                        message = "ЕСМ принял запрос. " + observation.Details;
                    }
                    TraceDecision("Ручная инициализация ЛМ: ответ ЕСМ; " + TraceKktCom(selected) +
                        " · ЛМ " + target +
                        " · HTTP " + (initResponse == null ? "нет ответа" : initResponse.StatusCode.ToString()) +
                        " · " + InitializationSummary(initResponse) +
                        " · фактически ЛМ " + (observation == null ? "не прочитан" :
                            (observation.LmAddress ?? string.Empty) + ":" + (observation.LmPort ?? string.Empty) +
                            " " + ObservedModuleState(observation) +
                            (string.IsNullOrEmpty(observation.LmVersion) ? string.Empty : " версия " + observation.LmVersion)) +
                        " · " + SensitiveDataMasker.Mask(message) + ".");
                    return message;
                });
                string report = title + " · ККТ " + kkt.KktSerial + Environment.NewLine + result;
                summary = InitializationSummary(initResponse);
                _selectionReport.Record(kkt.KktSerial, title, summary, report, checkedTarget: target);
                _statusLabel.Text = "ККТ " + kkt.KktSerial + " · " + result;
                Log(report + Environment.NewLine);
            }, title + " · ККТ " + kkt.KktSerial + "…");
            GuidedCheck check;
            if (!IsDisposed && _guidedChecks.TryGetValue(kkt.KktSerial, out check) && SameRegisteredKkt(kkt, check.Kkt))
            {
                bool accepted = initResponse != null && (initResponse.IsSuccess ||
                    (initResponse.StatusCode == 409 && TspiotErrorDecoder.ContainsErrorCode(initResponse.ResponseBody, 2073)));
                check.InitError = accepted ? null : summary ?? "Откройте подробности и проверьте соединение.";
                check.InitNote = DateTime.Now.ToString("HH:mm:ss") + "   " +
                    (accepted ? "Запрос принят ЕСМ" : "Запуск не подтверждён");
                check.InitDetails = "\r\n\r\n" + check.InitNote + "\r\n" + _statusLabel.Text;
                check.InitPending = accepted &&
                    (check.Observation == null || !check.Observation.IdentityMatches ||
                     string.Equals(check.Observation.LmStatus, "not_configured", StringComparison.OrdinalIgnoreCase));
            }
            if (!IsDisposed && !Disposing)
            {
                TraceDecision("Ручная инициализация ЛМ: завершение; " + TraceKktCom(kkt) +
                    " · ЛМ " + (target ?? string.Empty) +
                    " · " + (summary ?? "статус: " + SensitiveDataMasker.Mask(_statusLabel.Text)) +
                    " · " + (_statusLabel.Text ?? string.Empty) + ".");
            }
        }

        private static string InitializationSummary(ApiResponse response)
        {
            if (response == null || response.IsConnectionFailure) return "Нет ответа ЕСМ. Проверьте состояние ЛМ.";
            if (response.IsSuccess) return "ЕСМ принял запрос инициализации.";
            if (response.StatusCode == 409 && TspiotErrorDecoder.ContainsErrorCode(response.ResponseBody, 2073))
                return "Инициализация уже идёт.";
            if (TspiotErrorDecoder.ContainsErrorCode(response.ResponseBody, 2021))
                return "Ошибка 2021. Проверьте связь с кассой.";
            return "ЕСМ отклонил запрос (HTTP " + response.StatusCode + "). Откройте подробности.";
        }

        private readonly Dictionary<string, string> _markContexts = new Dictionary<string, string>(StringComparer.Ordinal);

        private string MarkContext(LmGatewayKkt kkt)
        {
            string serial = kkt.KktSerial;
            string controller;
            _savedControllerEndpoints.TryGetValue(serial, out controller);
            string selected = null;
            foreach (DataGridViewRow row in _grid.Rows)
            {
                var context = row.Tag as LmGatewayGridRow;
                if (context == null || context.SessionRow == null || context.SessionRow.Kkt.KktSerial != serial) continue;
                selected = Convert.ToString(row.Cells["DesiredLmEndpoint"].Value);
                break;
            }
            return "ФН: " + kkt.FnSerial + " · ИНН: " + kkt.KktInn + "\r\nID: " + kkt.InstanceId +
                " · ЕСМ: " + (_baseUrlProvider() ?? "").Trim().TrimEnd('/') +
                "\r\nПорты ЕСМ / ПО / ДККТ: " + kkt.Port + " / " + kkt.SoftPort + " / " + kkt.DkktPort +
                "\r\nВыбранный ЛМ: " + selected + "\r\nПрименённый ЛМ: " + DescribeAppliedLmTarget(serial) +
                "\r\nКонтроллер: " + (controller ?? "Не подтверждён");
        }

        private void InvalidateMark(string serial)
        {
            if (!_markContexts.Remove(serial)) return;
            _selectionReport.InvalidateMark(serial);
            GuidedCheck check;
            if (_guidedChecks.TryGetValue(serial, out check))
            {
                check.Mark = check.MarkDetails = null;
                check.MarkFailed = false;
            }
            if (_statusLabel.Text.StartsWith("ККТ " + serial + " · связь с ЧЗ", StringComparison.Ordinal))
                _statusLabel.Text = "ККТ " + serial + " · результат неактуален. Проверьте марку заново.";
        }

        private void CheckMarkContexts(LmGatewayDiscovery discovery)
        {
            if (discovery == null) return;
            var serials = new HashSet<string>(_markContexts.Keys, StringComparer.Ordinal);
            serials.UnionWith(_lastLmStates.Keys);
            if (_diagnosing != null) serials.Add(_diagnosing.Kkt.KktSerial);
            foreach (string serial in serials)
            {
                LmGatewayKkt found = null;
                foreach (var kkt in discovery.Items)
                    if (kkt.RegistrationConfirmed && kkt.KktSerial == serial)
                    {
                        if (found != null) { found = null; break; }
                        found = kkt;
                    }
                string context = found == null ? null : MarkContext(found);
                string mark;
                if (_markContexts.TryGetValue(serial, out mark) && context != mark) InvalidateMark(serial);
                LmReading last;
                if (_diagnosing != null && _diagnosing.Kkt.KktSerial == serial && _diagnosing.Context != context)
                    _diagnosing = null;
                if (!_lastLmStates.TryGetValue(serial, out last)) continue;
                if (!SameRegisteredKkt(last.Kkt, found) || last.Context != null && last.Context != context)
                    InvalidateLmReading(serial);
                else last.Context = context;
            }
        }

        private Task CheckGismtForKktAsync(LmGatewayKkt selected)
        {
            if (_running || _hostBusy) return Task.FromResult(0);
            ++_guidedRevision;
            string serial = selected.KktSerial;
            TraceEnvironmentOnce();
            TraceDecision("Проверка марки: старт; " + TraceKktCom(selected) +
                " · ЕСМ " + (selected.EsmVersion ?? string.Empty) + ".");
            return RunOperationAsync(async delegate(CancellationToken cancellation)
            {
                string baseUrl = ValidateAndReadBaseUrl();
                string destination = MarkContext(selected);
                _markContexts[serial] = destination;
                string result;
                try
                {
                    result = await WithConnectedKktAsync(baseUrl, selected, cancellation, fresh =>
                    {
                        _statusLabel.Text = "Проверяем марку через ККТ " + serial + "…";
                        string checksum = LmServiceInventoryReader.ComputeSha256(Application.ExecutablePath);
                        return _apiClient.CheckGismtAsync(baseUrl, fresh.Port, fresh.SoftPort, checksum, cancellation);
                    });
                }
                catch (InvalidOperationException ex)
                {
                    result = "Проверка не выполнена. " + SensitiveDataMasker.Mask(ex.Message);
                    TraceDecision("Проверка марки: ошибка подключения/выполнения; " + TraceKktCom(selected) +
                        " · " + SensitiveDataMasker.Mask(ex.Message));
                }
                if (IsDisposed || Disposing) return;
                string report = "Проверка связи с ЧЗ · ККТ " + serial + Environment.NewLine + result +
                    Environment.NewLine + destination;
                TraceDecision("Проверка марки: итог; " + TraceKktCom(selected) +
                    " · " + (result.StartsWith("ЕСМ вернул онлайн-ответ ГИС МТ.", StringComparison.Ordinal)
                        ? "получен онлайн-ответ ГИС МТ"
                        : result.Contains("(514)") ? "нет ответа (514)"
                        : result.Contains("(офлайн)") ? "ответил только ЛМ"
                        : "связь не подтверждена") +
                    " · " + SensitiveDataMasker.Mask(result) + ".");
                Log("Проверка связи с ЧЗ · ККТ " + serial + Environment.NewLine + result + Environment.NewLine);
                CheckMarkContexts(_currentDiscovery);
                if (!_markContexts.ContainsKey(serial) || destination != MarkContext(selected))
                {
                    InvalidateMark(serial);
                    _statusLabel.Text = "ККТ " + serial + " · результат неактуален. Проверьте марку заново.";
                    return;
                }
                GuidedCheck check;
                if (_guidedChecks.TryGetValue(serial, out check) && SameRegisteredKkt(selected, check.Kkt))
                {
                    check.MarkFailed = !result.StartsWith("ЕСМ вернул онлайн-ответ ГИС МТ.", StringComparison.Ordinal);
                    check.Mark = (!check.MarkFailed ? "Получен ответ ЧЗ" : result.Contains("(514)") ? "Нет ответа (514)"
                        : result.Contains("(офлайн)") ? "Ответил только ЛМ" : "Связь не подтверждена") +
                        "   ·   " + DateTime.Now.ToString("HH:mm:ss");
                    check.MarkDetails = "\r\n\r\n" + check.Mark + "\r\n" + report;
                }
                _selectionReport.Record(serial, "Проверка связи с ЧЗ", result, report, true);
                _statusLabel.Text = "ККТ " + serial + " · связь с ЧЗ · " + SensitiveDataMasker.Mask(result);
            }, "Проверка связи с ЧЗ для ККТ " + serial + "...");
        }

        private async Task<string> WithConnectedKktAsync(string baseUrl, LmGatewayKkt selected,
            CancellationToken cancellation, Func<LmGatewayKkt, Task<string>> action)
        {
            LmGatewayKkt fresh = null;
            if (new Uri(baseUrl).IsLoopback)
            {
                var response = await _apiClient.GetDkktListAsync(baseUrl, cancellation);
                IList<DkktDeviceInfo> devices;
                if (response == null || !response.IsSuccess || !DkktListParser.TryParse(response, out devices))
                    throw new InvalidOperationException("Не удалось проверить подключённые ККТ через ДККТ.");
                var matches = new List<DkktDeviceInfo>(devices).FindAll(d => d.KktSerial == selected.KktSerial);
                if (matches.Count > 1)
                    throw new InvalidOperationException("ДККТ вернул несколько касс с одним заводским номером.");
                if (matches.Count == 1)
                {
                    ValidateConnectedKkt(selected, matches[0]);
                    TraceDecision("VCOM: " + (_connectedKkts.ContainsKey(selected.KktSerial)
                        ? "ККТ уже удерживается и подтверждена через dkktList; "
                        : "ККТ работает через существующее подключение, VCOM не открываем; ") +
                        TraceKktCom(selected) + ".");
                }
                else
                {
                    TraceDecision("VCOM: ККТ не найдена в dkktList; " + TraceKktCom(selected) +
                        " · требуется повторное подключение.");
                    cancellation.ThrowIfCancellationRequested();
                    ReleaseKktConnection(selected.KktSerial ?? string.Empty);
                    TraceDecision("VCOM: ККТ не удерживается — поиск через драйвер АТОЛ; " +
                        TraceKktCom(selected) + ".");
                    _statusLabel.Text = "Подключаем ККТ " + selected.KktSerial + " через драйвер АТОЛ…";
                    var coordinator = new SequentialKktRegistrationCoordinator(_apiClient, KktConnections);
                    var scan = await coordinator.DiscoverAsync(baseUrl, progress =>
                    {
                        if (!progress.CountsAttempts)
                            Log("ККТ " + progress.KktSerial + " · " + progress.Stage + " · " + progress.Message + Environment.NewLine);
                    }, cancellation, async device =>
                    {
                        ValidateConnectedKkt(selected, device);
                        fresh = await ConfirmConnectedKktAsync(baseUrl, selected, cancellation);
                    }, selected.KktSerial, KeepKktConnected, _connectedKkts.Values);
                    if (!scan.IsValid)
                    {
                        TraceDecision("VCOM: не удалось подключить ККТ " + selected.KktSerial +
                            " · " + SensitiveDataMasker.Mask(scan.ErrorMessage));
                        throw new InvalidOperationException(scan.ErrorMessage);
                    }
                }
            }

            if (fresh == null) fresh = await ConfirmConnectedKktAsync(baseUrl, selected, cancellation);
            cancellation.ThrowIfCancellationRequested();
            return await action(fresh);
        }

        private async Task<LmGatewayKkt> ConfirmConnectedKktAsync(string baseUrl, LmGatewayKkt selected,
            CancellationToken cancellation)
        {
            var fresh = await ReadDiagnosticKktAsync(baseUrl, selected.KktSerial, cancellation, recoverDriver: false);
            if (!SameRegisteredKkt(selected, fresh))
                throw new InvalidOperationException("Данные ККТ изменились. Обновите список касс.");
            return fresh;
        }

        private static void ValidateConnectedKkt(LmGatewayKkt selected, DkktDeviceInfo device)
        {
            if (string.IsNullOrWhiteSpace(device.FnSerial) || string.IsNullOrWhiteSpace(device.KktInn) ||
                device.FnSerial != selected.FnSerial || device.KktInn != selected.KktInn)
                throw new InvalidOperationException("ФН или ИНН не совпадает с выбранной ККТ.");
        }

        private async Task<LmGatewayKkt> ReadDiagnosticKktAsync(string baseUrl, string serial,
            CancellationToken cancellation, bool recoverDriver = true)
        {
            LmGatewayDiscovery discovery = await DiscoverKktsAsync(baseUrl, null, cancellation, serial);
            if (!discovery.IsSuccessful) throw new InvalidOperationException(discovery.ErrorMessage);
            if (recoverDriver) await ReadUnavailableCardsAsync(baseUrl, discovery, cancellation);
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

        private bool ControllerDiffers(string serial, string verified, out string saved)
        {
            return _savedControllerEndpoints.TryGetValue(serial, out saved) &&
                !string.IsNullOrEmpty(saved) && !string.IsNullOrEmpty(verified) &&
                !string.Equals(verified, saved, StringComparison.OrdinalIgnoreCase);
        }

        private void UpdateSelectionSummary()
        {
            var selected = GetSelectedSessionRow();
            var row = _grid.CurrentRow;
            var issue = row == null ? null : row.Tag as LmGatewayDiscoveryIssue;
            string serial = issue != null ? issue.InstanceId : selected == null ? null : selected.Kkt.KktSerial;
            string chosen = row == null ? null : Convert.ToString(row.Cells["DesiredLmEndpoint"].Value);
            string controller = row == null ? null : Convert.ToString(row.Cells["ControllerEndpoint"].Value);
            var item = row == null ? null : row.Tag as LmGatewayGridRow;
            bool? same = item == null ? null : item.MatchesSaved;
            bool stale = _esmDataStale || _serviceInventoryStale;
            string title = null;
            _selectionSummary.ForeColor = OperatorTheme.Ink;
            if (string.IsNullOrEmpty(serial))
            {
                _chosenAddress.Text = _recordedAddress.Text = _observedAddress.Text = _controllerAddress.Text = "";
            }
            else
            {
                string fn = selected != null ? selected.Kkt.FnSerial :
                    issue.LastKnown == null ? null : issue.LastKnown.Fn;
                LmReading last = null;
                bool observed = selected != null && !FmuApiMode && _lastLmStates.TryGetValue(serial, out last) &&
                    SameRegisteredKkt(last.Kkt, selected.Kkt);
                string verified = observed ? last.Controller : null;
                string saved;
                bool different = ControllerDiffers(serial, verified, out saved);
                string status = stale ? "Данные устарели" : issue != null ? "Регистрация не подтверждена" :
                    FmuApiMode ? "Режим FMU-API" : same == false ? "Адреса ЛМ различаются" :
                    different ? "Контроллер отличается" :
                    same == true ? "Адрес ЛМ совпадает" : "Адрес ЛМ не подтверждён";
                title = status + " · ККТ " + serial + (string.IsNullOrEmpty(fn) ? "" :
                    (issue == null ? " · ФН " : " · ранее ФН ") + fn);
                if (same == false || different || issue != null || stale) _selectionSummary.ForeColor = OperatorTheme.Warning;
                _chosenAddress.Text = "Выбрано   " + (string.IsNullOrEmpty(chosen) ? "не указано" : chosen);
                _recordedAddress.Text = "В учёте   " + (FmuApiMode ? "не применяется" : DescribeAppliedLmTarget(serial));
                _controllerAddress.ForeColor = different ? OperatorTheme.Warning : OperatorTheme.Ink;
                _controllerAddress.Text = FmuApiMode ? "Контроллер не применяется" :
                    !string.IsNullOrEmpty(verified) ? (stale ? "Ранее" : "Проверен") + " контроллер   " + verified :
                    "Контроллер по учёту   " + (string.IsNullOrEmpty(controller) ? "не подтверждён" : controller);
                if (issue != null)
                    _observedAddress.Text = issue.DkktUnavailable ? "ДККТ недоступен (2003)" : "Связь не проверена";
                else if (FmuApiMode) _observedAddress.Text = "Готовность ЛМ проверяется отдельно";
                else if (observed)
                    _observedAddress.Text = (stale ? "Ранее · " : "") + last.State + " · " + last.Target;
                else _observedAddress.Text = "Состояние ЛМ не проверено";
                if (!_running && !_hostBusy && !FmuApiMode && !stale)
                {
                    if (different) _selectionActionHintLabel.Text = "Сверьте контроллер. В учёте " + saved + ".";
                    else if (same == false) _selectionActionHintLabel.Text = "«Диагностика ЛМ» проверит адрес из учёта.";
                }
            }
            _selectionReport.Select(serial, chosen, controller, title);
        }

        internal string DescribeAppliedLmTarget(string serial)
        {
            LmGatewayTarget target;
            return _appliedLmTargets.TryGetValue(serial, out target)
                ? target.Address + ":" + target.Port : "Не проверен";
        }
    }
}
