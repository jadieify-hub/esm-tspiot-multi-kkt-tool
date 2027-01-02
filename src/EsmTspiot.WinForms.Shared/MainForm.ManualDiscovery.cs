using System;
using System.Collections.Generic;
using System.Drawing;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Button = EsmTspiot.WinForms.Shared.OperatorButton;
using EsmTspiot.Shared.Models;
using EsmTspiot.Shared.Services;
using EsmTspiot.Shared.Validation;

namespace EsmTspiot.WinForms.Shared
{
    public sealed partial class MainForm
    {
        private readonly DataGridView _discoveredKktsGrid = new DataGridView();
        private KktOrganizationStore _organizations = KktOrganizationStore.CreateDefault();
        private readonly Button _findKktsButton = new Button();
        private readonly Button _setupSelectedButton = new Button();
        private readonly Button _manualStopButton = new Button();
        private readonly Dictionary<string, TspiotFormInput> _manualInputs =
            new Dictionary<string, TspiotFormInput>(StringComparer.Ordinal);
        private readonly HashSet<string> _manualRegistered = new HashSet<string>(StringComparer.Ordinal);
        private KktCandidateScan _manualScan;
        private string _manualSelectedSerial;

        private sealed class KktCandidateScan
        {
            internal BulkRegistrationDiscovery Discovery;
            internal IList<LmGatewayKkt> Registered;
            internal SequentialKktDiscovery Sequential;
            internal SequentialKktRegistrationCoordinator Coordinator;
        }

        private Control BuildDiscoveredKktsPanel()
        {
            _discoveredKktsGrid.Dock = DockStyle.Fill;
            _discoveredKktsGrid.ReadOnly = true;
            _discoveredKktsGrid.AllowUserToAddRows = false;
            _discoveredKktsGrid.AllowUserToDeleteRows = false;
            _discoveredKktsGrid.RowHeadersVisible = false;
            _discoveredKktsGrid.MultiSelect = false;
            _discoveredKktsGrid.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
            _discoveredKktsGrid.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill;
            _discoveredKktsGrid.BackgroundColor = SystemColors.Window;
            foreach (string heading in new[] { "ККТ", "ФН", "ИНН", "COM", "Порт ЕСМ", "Порт ПО", "Состояние", "ЛМ ЧЗ" })
                _discoveredKktsGrid.Columns.Add(heading, heading);
            _discoveredKktsGrid.Columns["Состояние"].HeaderText = "Регистрация";
            int[] columnWeights = { 145, 150, 115, 60, 80, 80, 160, 180 };
            for (int index = 0; index < columnWeights.Length; index++)
            {
                _discoveredKktsGrid.Columns[index].FillWeight = columnWeights[index];
                _discoveredKktsGrid.Columns[index].MinimumWidth = 45;
                _discoveredKktsGrid.Columns[index].SortMode = DataGridViewColumnSortMode.NotSortable;
            }
            _discoveredKktsGrid.Columns["Состояние"].DefaultCellStyle.WrapMode = DataGridViewTriState.True;
            _discoveredKktsGrid.Columns["ЛМ ЧЗ"].DefaultCellStyle.WrapMode = DataGridViewTriState.True;
            OperatorTheme.Grid(_discoveredKktsGrid);
            _discoveredKktsGrid.ColumnHeadersHeight = 29;
            _discoveredKktsGrid.AutoSizeRowsMode = DataGridViewAutoSizeRowsMode.None;
            _discoveredKktsGrid.RowTemplate.Height = _discoveredKktsGrid.DefaultCellStyle.Font.Height * 2 + 8;
            _discoveredKktsGrid.DefaultCellStyle.Padding = new Padding(4, 1, 3, 1);
            _discoveredKktsGrid.CellFormatting += FormatWizardCell;
            _discoveredKktsGrid.Columns.Add("Organization", "Организация");
            _discoveredKktsGrid.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.None;
            string[] columnOrder = { "ККТ", "Organization", "COM", "Состояние", "ЛМ ЧЗ", "ИНН", "ФН", "Порт ЕСМ", "Порт ПО" };
            int[] widths = { 121, 106, 57, 134, 310, 97, 138, 50, 65 };
            for (int index = 0; index < columnOrder.Length; index++)
            {
                var column = _discoveredKktsGrid.Columns[columnOrder[index]];
                column.AutoSizeMode = DataGridViewAutoSizeColumnMode.None;
                column.DisplayIndex = index;
                column.Width = widths[index];
            }
            _discoveredKktsGrid.Columns["ККТ"].HeaderText = "Серийный №";
            _discoveredKktsGrid.Columns["ККТ"].MinimumWidth = 116;
            _discoveredKktsGrid.Columns["Порт ЕСМ"].HeaderText = "ЕСМ";
            _discoveredKktsGrid.Columns["Порт ЕСМ"].ToolTipText = "Порт службы экземпляра ЕСМ";
            _discoveredKktsGrid.Columns["Порт ПО"].HeaderText = "ПО";
            _discoveredKktsGrid.Columns["Порт ПО"].ToolTipText = "Порт для Frontol или другого кассового ПО";
            _discoveredKktsGrid.ColumnHeadersDefaultCellStyle.WrapMode = DataGridViewTriState.False;
            _discoveredKktsGrid.Columns["ККТ"].FillWeight = 230;
            _discoveredKktsGrid.Columns["ИНН"].AutoSizeMode = DataGridViewAutoSizeColumnMode.None;
            _discoveredKktsGrid.Columns["ИНН"].Width = 94;
            _discoveredKktsGrid.Columns["COM"].AutoSizeMode = DataGridViewAutoSizeColumnMode.None;
            _discoveredKktsGrid.Columns["COM"].Width = 57;
            foreach (string valueColumn in new[] { "ККТ", "ФН", "COM", "Порт ЕСМ", "Порт ПО" })
                _discoveredKktsGrid.Columns[valueColumn].DefaultCellStyle.Padding = new Padding(3, 0, 1, 0);
            _discoveredKktsGrid.Columns["Порт ПО"].HeaderCell.Style.Padding = new Padding(3, 0, 1, 0);
            _discoveredKktsGrid.Columns["COM"].HeaderCell.Style.Padding = new Padding(3, 0, 1, 0);
            _discoveredKktsGrid.Columns["COM"].DefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleCenter;
            _discoveredKktsGrid.CurrentCellChanged += delegate { if (!_busy) UpdateWizardActions(); };
            _discoveredKktsGrid.Margin = Padding.Empty;
            return _discoveredKktsGrid;
        }

        private async Task<KktCandidateScan> DiscoverKktCandidatesAsync(
            string baseUrl, string dkktPort, CancellationToken cancellation, bool requirePhysicalScan = false)
        {
            _lmGatewayPage.ReleaseKktConnections();
            var scan = new KktCandidateScan();
            var connectedReads = new Dictionary<string, ApiResponse>(StringComparer.Ordinal);
            scan.Discovery = await _bulkWorkflow.DiscoverAsync(baseUrl, dkktPort, HandleBulkProgress, cancellation);
            if (!scan.Discovery.IsValid) throw new InvalidOperationException(scan.Discovery.ErrorMessage);
            if (requirePhysicalScan || AutomaticRegistrationModeSelector.Select(scan.Discovery) == AutomaticRegistrationMode.SequentialVcom)
            {
                scan.Coordinator = new SequentialKktRegistrationCoordinator(_client, _kktConnections);
                // Only this scan may reuse the card read while its exact VCOM was open.
                scan.Sequential = await DiscoverSequentialKktsWithRetryAsync(scan.Coordinator, baseUrl, cancellation,
                    async device => {
                        foreach (var instance in scan.Discovery.Instances)
                        {
                            if (instance.Id != device.KktSerial) continue;
                            var response = await _client.GetInstanceAsync(baseUrl, device.KktSerial, cancellation);
                            if (response.IsSuccess) connectedReads[device.KktSerial] = response;
                            break;
                        }
                    });
                if (scan.Sequential == null) throw new OperationCanceledException();
                scan.Discovery = await _bulkWorkflow.DiscoverFromDevicesAsync(baseUrl, dkktPort,
                    CopySequentialDevices(scan.Sequential), HandleBulkProgress, cancellation, connectedReads);
                if (!scan.Discovery.IsValid) throw new InvalidOperationException(scan.Discovery.ErrorMessage);
            }
            if (scan.Sequential != null)
            {
                bool changed = false;
                foreach (var target in scan.Sequential.Targets)
                    if (target.Identity != null && target.Device != null &&
                        target.Identity.OrganizationInn == target.Device.KktInn)
                        changed |= _organizations.Remember(target.Identity.KktSerial,
                            target.Device.KktInn, target.Identity.OrganizationName);
                if (changed)
                    try { _organizations.Save(); }
                    catch (Exception error) { AppendLog("Название организации не сохранено: " + error.Message + "\r\n"); }
            }
            var registered = new List<LmGatewayKkt>(
                await _lmGatewayPage.DiscoverRegisteredKktsForAutomaticPlanAsync(baseUrl, cancellation, connectedReads));
            foreach (LmGatewayKkt kkt in registered)
            {
                if (scan.Discovery.FindInspectionFailure(kkt.KktSerial) != null) continue;
                foreach (DkktDeviceInfo physical in scan.Discovery.ObservedDevices)
                {
                    if (physical.KktSerial != kkt.KktSerial) continue;
                    BulkKktRegistrationResult conflict = BulkKktRegistrationResult.CheckIdentity(
                        physical.KktSerial, physical.FnSerial, physical.KktInn, kkt.KktSerial, kkt.FnSerial, kkt.KktInn);
                    if (conflict != null) scan.Discovery.BlockRegistration(conflict);
                }
            }
            foreach (BulkKktRegistrationResult result in scan.Discovery.InitialResults)
                if (result.Status == BulkKktRegistrationStatus.InspectionFailed)
                    registered.RemoveAll(kkt => kkt.KktSerial == result.KktSerial);
            scan.Registered = registered;
            return scan;
        }

        private async Task ScanKktsAsync()
        {
            _automaticCancellation = new CancellationTokenSource();
            _manualStopButton.Enabled = true;
            try { await ScanKktsCoreAsync(_automaticCancellation.Token); }
            finally { _manualStopButton.Enabled = false; _automaticCancellation.Dispose(); _automaticCancellation = null; }
        }

        private async Task ScanKktsCoreAsync(CancellationToken cancellation)
        {
            ShowWizardStage(1, "Ищем подключённые ККТ", "Поиск не выполняет регистрацию. Дождитесь завершения опроса.");
            ValidationResult validation = TspiotInputValidator.ValidateBulkSettings(
                _baseUrlTextBox.Text, _dkktPortTextBox.Text);
            if (!validation.IsValid) throw new InvalidOperationException(validation.JoinMessages());
            SaveGuidedCashDraft();
            KktCandidateScan scan = await DiscoverKktCandidatesAsync(
                _baseUrlTextBox.Text.Trim(), _dkktPortTextBox.Text.Trim(), cancellation, true);
            AppendBulkDiscovery(scan.Discovery);
            _manualScan = scan;
            FillDiscoveredKkts(scan);
            string serial = _manualSelectedSerial;
            if (serial == null || (!_guidedInstances.ContainsKey(serial) && !IsCurrentScanCash(scan, serial)))
            {
                serial = null;
                foreach (BulkRegistrationWorkItem work in scan.Discovery.Items)
                {
                    serial = work.Item.Input.KktSerial;
                    break;
                }
                if (serial == null)
                    foreach (DataGridViewRow row in _discoveredKktsGrid.Rows)
                    {
                        serial = row.Tag as string;
                        if (serial != null) break;
                    }
            }
            SetGuidedNotice(scan.Discovery.ObservedDevices.Count == 0
                ? "Физические ККТ не найдены. Можно использовать запись из ЕСМ или ручной ввод."
                : "Поиск завершён. Выберите ККТ и проверьте её реквизиты.");
            GuideAfterOperation(serial, 1);
        }

        private static bool IsCurrentScanCash(KktCandidateScan scan, string serial)
        {
            foreach (LmGatewayKkt kkt in scan.Registered)
                if (kkt.KktSerial == serial) return true;
            foreach (DkktDeviceInfo device in scan.Discovery.ObservedDevices)
                if (device.KktSerial == serial) return true;
            return false;
        }

        private void FillDiscoveredKkts(KktCandidateScan scan, bool preserveInputs = true)
        {
            if (!WizardManual) SaveGuidedCashDraft();
            var found = new SortedDictionary<string, TspiotFormInput>(StringComparer.Ordinal);
            _manualRegistered.Clear();
            foreach (BulkRegistrationWorkItem work in scan.Discovery.Items)
            {
                TspiotFormInput input = work.Item.Input;
                TspiotFormInput previous;
                if (preserveInputs && work.RequiresAdd && _manualInputs.TryGetValue(input.KktSerial, out previous) &&
                    previous.KktInn == input.KktInn && previous.FnSerial == input.FnSerial)
                { input.Port = previous.Port; input.SoftPort = previous.SoftPort; }
                found[input.KktSerial] = input;
            }
            foreach (LmGatewayKkt kkt in scan.Registered)
            {
                if (!kkt.RegistrationConfirmed) continue;
                found[kkt.KktSerial] = new TspiotFormInput { BaseUrl = _baseUrlTextBox.Text.Trim(),
                    DkktPort = _dkktPortTextBox.Text.Trim(), KktSerial = kkt.KktSerial,
                    FnSerial = kkt.FnSerial, KktInn = kkt.KktInn, Port = kkt.Port, SoftPort = kkt.SoftPort };
                _manualRegistered.Add(kkt.KktSerial);
                _guidedUnavailable.Remove(kkt.KktSerial);
                RememberWizardKkt(kkt);
            }
            foreach (DkktDeviceInfo physical in scan.Discovery.ObservedDevices)
            {
                string serial = physical.KktSerial;
                if (scan.Discovery.FindInspectionFailure(serial) == null) continue;
                found[serial] = new TspiotFormInput { BaseUrl = _baseUrlTextBox.Text.Trim(), DkktPort = _dkktPortTextBox.Text.Trim(),
                    KktSerial = serial, FnSerial = physical.FnSerial, KktInn = physical.KktInn };
                ClearBlockedWizardKkt(serial);
            }
            foreach (string serial in new List<string>(_wizardKnownKkts.Keys))
                if (!_manualRegistered.Contains(serial))
                { _wizardKnownKkts.Remove(serial); _wizardKktResults.Remove(serial); }
            string priorSelection = _discoveredKktsGrid.CurrentRow == null ? null : _discoveredKktsGrid.CurrentRow.Tag as string;
            _discoveredKktsGrid.Rows.Clear();
            foreach (var pair in found)
            {
                _manualInputs[pair.Key] = pair.Value;
                SequentialKktRegistrationTarget target = scan.Sequential == null ? null : scan.Sequential.FindBySerial(pair.Key);
                BulkKktRegistrationResult block = scan.Discovery.FindInspectionFailure(pair.Key);
                string lmResult;
                if (!_wizardKktResults.TryGetValue(pair.Key, out lmResult)) lmResult = "Не проверялся";
                int index = _discoveredKktsGrid.Rows.Add(pair.Key, pair.Value.FnSerial, pair.Value.KktInn,
                    target == null ? "—" : target.Port.PortName, pair.Value.Port, pair.Value.SoftPort,
                    block != null ? block.Details : _manualRegistered.Contains(pair.Key) ? "Зарегистрирована" :
                    ManualPortsAreFixed(pair.Key) ? "Экземпляр создан" : "Не зарегистрирована",
                    block != null ? "Настройка заблокирована" : lmResult);
                DataGridViewRow row = _discoveredKktsGrid.Rows[index];
                row.Tag = pair.Key;
                if (block != null) row.Cells["Состояние"].ToolTipText = block.Details;
                if (preserveInputs && _wizardKktResults.ContainsKey(pair.Key) && block == null)
                    row.Cells["ЛМ ЧЗ"].Tag = "Ранее · " + ShortWizardState(lmResult);
                OperatorTheme.SetOrganizationCell(row, _organizations.GetName(pair.Key, pair.Value.KktInn));
            }
            if (priorSelection != null) SelectWizardRow(priorSelection);
            if (_discoveredKktsGrid.CurrentCell == null && _discoveredKktsGrid.Rows.Count > 0)
                _discoveredKktsGrid.CurrentCell = _discoveredKktsGrid.Rows[0].Cells[0];
            RefreshGuidedCashChoices();
            UpdateWizardActions();
        }

        private void ApplyWizardLiveDiscovery(LmGatewayDiscovery snapshot)
        {
            if (!_wizardBuilt || !snapshot.IsSuccessful) return;
            LmGatewayKkt previous = GetGuidedConfirmedKkt();
            bool instanceBefore = GuidedHasInstance;
            _guidedInstances.Clear();
            foreach (KktInstanceInfo instance in snapshot.Instances)
                if (!string.IsNullOrEmpty(instance.Id)) _guidedInstances[instance.Id] = instance;

            var issues = new Dictionary<string, string>(StringComparer.Ordinal);
            _guidedUnavailable.Clear();
            foreach (LmGatewayDiscoveryIssue issue in snapshot.Issues)
            {
                issues[issue.InstanceId] = issue.Message;
                if (!issue.CanCompleteRegistration) _guidedUnavailable[issue.InstanceId] = issue;
            }
            var items = new Dictionary<string, LmGatewayKkt>(StringComparer.Ordinal);
            foreach (LmGatewayKkt kkt in snapshot.Items)
            {
                items[kkt.KktSerial] = kkt;
                TspiotFormInput physical;
                bool conflict = _manualScan != null && _manualScan.Sequential != null &&
                    _manualScan.Sequential.FindBySerial(kkt.KktSerial) != null &&
                    _manualInputs.TryGetValue(kkt.KktSerial, out physical) &&
                    BulkKktRegistrationResult.CheckIdentity(kkt.KktSerial, physical.FnSerial, physical.KktInn,
                        kkt.KktSerial, kkt.FnSerial, kkt.KktInn) != null;
                if (conflict)
                    issues[kkt.KktSerial] = "Реквизиты ЕСМ отличаются от данных драйвера. Повторите поиск ККТ.";
                else if (kkt.RegistrationConfirmed && ManualRegistrationBlock(kkt.KktSerial) == null)
                {
                    RememberWizardKkt(kkt);
                    _manualRegistered.Add(kkt.KktSerial);
                }
            }
            foreach (string serial in new List<string>(_wizardKnownKkts.Keys))
                if (!items.ContainsKey(serial) || !items[serial].RegistrationConfirmed ||
                    issues.ContainsKey(serial) || ManualRegistrationBlock(serial) != null)
                {
                    _wizardKnownKkts.Remove(serial);
                    _manualRegistered.Remove(serial);
                    _wizardKktResults.Remove(serial);
                }
            foreach (DataGridViewRow row in _discoveredKktsGrid.Rows)
            {
                string serial = row.Tag as string;
                if (serial == null) continue;
                BulkKktRegistrationResult block = ManualRegistrationBlock(serial);
                string detail;
                issues.TryGetValue(serial, out detail);
                var cell = row.Cells["Состояние"];
                string status = block != null ? block.Details :
                    _manualRegistered.Contains(serial) ? "Зарегистрирована" :
                    _guidedInstances.ContainsKey(serial) ? "Регистрация не подтверждена" : "Не зарегистрирована";
                if (!Equals(cell.Value, status)) cell.Value = status;
                cell.ToolTipText = detail ?? status;
                if (!_busy && !_wizardKktResults.ContainsKey(serial) && block == null &&
                    !string.IsNullOrEmpty(row.Cells["ЛМ ЧЗ"].Tag as string) &&
                    !Equals(row.Cells["ЛМ ЧЗ"].Value, "Настройка ЛМ не запускалась") &&
                    !Equals(row.Cells["ЛМ ЧЗ"].Value, "Настройка отложена") &&
                    !Equals(row.Cells["ЛМ ЧЗ"].Value, "Установка ЛМ отложена"))
                {
                    row.Cells["ЛМ ЧЗ"].Tag = null;
                    row.Cells["ЛМ ЧЗ"].ToolTipText = string.Empty;
                    row.Cells["ЛМ ЧЗ"].Value = "Не проверялся";
                }
            }
            LmGatewayKkt current = GetGuidedConfirmedKkt();
            RefreshGuidedCashChoices();
            if (!_busy && WizardManual && !_guidedCashLoaded && _guidedCash.Items.Count > 1) EnterGuidedPage();
            else if ((previous == null) != (current == null) ||
                (previous != null && current != null && (previous.FnSerial != current.FnSerial ||
                previous.KktInn != current.KktInn || previous.Port != current.Port || previous.SoftPort != current.SoftPort)))
            {
                if (_manualSelectedSerial != null)
                {
                    _guidedUnconfirmedDrafts.Remove(_manualSelectedSerial);
                    for (int step = 1; step <= 6; step++) _guidedMessages.Remove(_manualSelectedSerial + "|" + step);
                }
                LoadGuidedFields();
            }
            else if (!instanceBefore && GuidedHasInstance && _manualSelectedSerial == null)
            {
                KktInstanceInfo newlyCreated;
                if (_guidedInstances.TryGetValue(_kktSerialTextBox.Text.Trim(), out newlyCreated))
                {
                    _portTextBox.Text = newlyCreated.Port;
                    _softPortTextBox.Text = newlyCreated.SoftPort;
                }
            }
            UpdateGuidedState();
            UpdateWizardActions();
        }

        private void SaveSelectedManualInput()
        {
            TspiotFormInput input;
            if (_manualSelectedSerial == null || !_manualInputs.TryGetValue(_manualSelectedSerial, out input)) return;
            if (!ManualPortsAreFixed(_manualSelectedSerial))
            {
                input.Port = _portTextBox.Text.Trim(); input.SoftPort = _softPortTextBox.Text.Trim();
                foreach (DataGridViewRow row in _discoveredKktsGrid.Rows)
                    if ((string)row.Tag == _manualSelectedSerial)
                    { row.Cells["Порт ЕСМ"].Value = input.Port; row.Cells["Порт ПО"].Value = input.SoftPort; }
            }
        }

        private BulkKktRegistrationResult ManualRegistrationBlock(string serial)
        {
            return _manualScan == null ? null : _manualScan.Discovery.FindInspectionFailure(serial);
        }

        private void ClearBlockedWizardKkt(string serial)
        {
            _manualRegistered.Remove(serial);
            _wizardKnownKkts.Remove(serial);
            _wizardKktResults.Remove(serial);
            _wizardAutomaticPending.RemoveAll(kkt => kkt.KktSerial == serial);
            if (_wizardPending.Exists(kkt => kkt.KktSerial == serial)) ClearWizardPending();
        }

        private void BlockScannedKkt(BulkKktRegistrationResult result)
        {
            if (_manualScan != null) _manualScan.Discovery.BlockRegistration(result);
            ClearBlockedWizardKkt(result.KktSerial);
            SetManualRowStatus(result.KktSerial, result.Details);
            SetWizardLmRowStatus(result.KktSerial, "Настройка заблокирована");
        }

        private void RequireUnblockedRegistration(string serial, bool recheckingDkkt = false)
        {
            LmGatewayDiscoveryIssue issue;
            if (_guidedUnavailable.TryGetValue(serial, out issue) && !(recheckingDkkt && issue.DkktUnavailable))
                throw new InvalidOperationException(issue.DkktUnavailable ? LmGatewayPage.DkktHint(issue) : UnavailableKkt);
            BulkKktRegistrationResult block = ManualRegistrationBlock(serial);
            if (block != null) throw new InvalidOperationException(block.FormatLogLine() + " Повторите поиск после проверки ККТ.");
        }

        private bool ManualPortsAreFixed(string serial)
        {
            if (_manualRegistered.Contains(serial) || ManualRegistrationBlock(serial) != null) return true;
            if (_manualScan != null)
                foreach (BulkRegistrationWorkItem work in _manualScan.Discovery.Items)
                    if (work.Item.Input.KktSerial == serial && !work.RequiresAdd) return true;
            return false;
        }

        private async Task<LmGatewayKkt> RegisterManualSelectionCoreAsync(CancellationToken cancellation)
        {
            RequireFreshEsmData();
            _lmGatewayPage.ReleaseKktConnections();
            SaveSelectedManualInput();
            TspiotFormInput input;
            if (_manualSelectedSerial == null || !_manualInputs.TryGetValue(_manualSelectedSerial, out input))
                throw new InvalidOperationException("Нажмите «Найти ККТ» и выберите строку. Для ввода руками доступны отдельные операции.");
            RequireUnblockedRegistration(input.KktSerial);
            if (_kktSerialTextBox.Text.Trim() != input.KktSerial || _fnSerialTextBox.Text.Trim() != input.FnSerial ||
                _kktInnTextBox.Text.Trim() != input.KktInn)
                throw new InvalidOperationException("Данные формы отличаются от найденной физической ККТ. Повторите поиск.");
            if (input.BaseUrl != _baseUrlTextBox.Text.Trim() || input.DkktPort != _dkktPortTextBox.Text.Trim())
                throw new InvalidOperationException("Адрес ЕСМ или dkktPort изменён. Повторите поиск ККТ.");
            ValidationResult settings = TspiotInputValidator.ValidateBulkSettings(input.BaseUrl, input.DkktPort);
            if (!settings.IsValid) throw new InvalidOperationException(settings.JoinMessages());
            if (!ConfirmWarnings(settings)) throw new OperationCanceledException();
            var target = _manualScan == null || _manualScan.Sequential == null
                ? null : _manualScan.Sequential.FindBySerial(input.KktSerial);
            if (target == null)
                throw new InvalidOperationException("Для выбранной ККТ нет подтверждённой VCOM-карты. Повторите поиск либо используйте отдельные ручные операции.");
            if (!GuidedHasInstance)
                foreach (var other in _manualInputs.Values)
                    if (other.KktSerial != input.KktSerial && IsCurrentScanCash(_manualScan, other.KktSerial))
                        RequireSeparatePorts(input, other.Port, other.SoftPort);

            var result = await _manualScan.Coordinator.ExecuteWithTargetAsync(input.BaseUrl, target, async token =>
            {
                var fresh = await _bulkWorkflow.DiscoverFromDevicesAsync(input.BaseUrl,
                    input.DkktPort, new[] { target.Device }, HandleBulkProgress, token);
                if (!fresh.IsValid) throw new InvalidOperationException(fresh.ErrorMessage);
                if (fresh.InitialResults.Count != 0) return fresh.InitialResults[0];
                if (fresh.Items.Count != 1 || fresh.Items[0].Item.Input.KktSerial != input.KktSerial)
                    throw new InvalidOperationException("План не соответствует выбранной ККТ.");
                var work = fresh.Items[0];
                if (work.RequiresAdd)
                {
                    if (GuidedHasInstance)
                        throw new InvalidOperationException("Экземпляр исчез из ЕСМ. Повторите поиск ККТ.");
                    RequireFreePorts(input, fresh.Instances);
                    work.Item.Input.Port = input.Port;
                    work.Item.Input.SoftPort = input.SoftPort;
                    work.Item.Validation = TspiotInputValidator.ValidatePost(work.Item.Input);
                    ValidationResult put = TspiotInputValidator.ValidatePut(work.Item.Input, true);
                    if (!work.Item.Validation.IsValid || !put.IsValid)
                    {
                        FocusInvalidPort(input);
                        throw new InvalidOperationException(work.Item.Validation.JoinMessages() + " " + put.JoinMessages());
                    }
                }
                return await _bulkWorkflow.ExecuteItemAsync(work, 1, 1, HandleBulkProgress, token);
            }, HandleBulkProgress, cancellation);
            AppendBulkResult(result);
            if (result.Status == BulkKktRegistrationStatus.InspectionFailed) BlockScannedKkt(result);
            if (result.Status == BulkKktRegistrationStatus.UnknownWriteOutcome)
                SetManualRowStatus(result.KktSerial, "Результат записи неизвестен");
            if (result.Status == BulkKktRegistrationStatus.RegistrationFailed)
            {
                foreach (var original in _manualScan.Discovery.Items)
                    if (original.Item.Input.KktSerial == input.KktSerial) original.RequiresAdd = false;
                SetManualRowStatus(input.KktSerial, "Экземпляр создан. Завершите регистрацию.");
            }
            if (result.Status != BulkKktRegistrationStatus.Registered && result.Status != BulkKktRegistrationStatus.RecoveredRegistration &&
                result.Status != BulkKktRegistrationStatus.AlreadyExists)
                throw new InvalidOperationException(result.FormatLogLine());
            IList<LmGatewayKkt> registered = await _lmGatewayPage.DiscoverRegisteredKktsForAutomaticPlanAsync(input.BaseUrl, cancellation, checkDriver: true);
            foreach (LmGatewayKkt kkt in registered)
                if (kkt.RegistrationConfirmed && kkt.KktSerial == input.KktSerial)
                {
                    BulkKktRegistrationResult conflict = BulkKktRegistrationResult.CheckIdentity(input.KktSerial, input.FnSerial,
                        input.KktInn, kkt.KktSerial, kkt.FnSerial, kkt.KktInn);
                    if (conflict != null)
                    {
                        BlockScannedKkt(conflict);
                        throw new InvalidOperationException(conflict.FormatLogLine());
                    }
                    _manualRegistered.Add(kkt.KktSerial);
                    RememberWizardKkt(kkt);
                    _portTextBox.ReadOnly = _softPortTextBox.ReadOnly = true;
                    SetManualRowStatus(kkt.KktSerial, "Зарегистрирована");
                    return kkt;
                }
            throw new InvalidOperationException("ЕСМ не подтвердил регистрацию выбранной ККТ с ожидаемыми ИНН и ФН.");
        }

        private async Task SetupManualSelectionAsync()
        {
            _automaticCancellation = new CancellationTokenSource();
            _manualStopButton.Enabled = true;
            try
            {
                ShowWizardStage(2, "Регистрируем выбранную ККТ", "Другие кассы не изменяются.");
                LmGatewayKkt kkt = await RegisterManualSelectionCoreAsync(_automaticCancellation.Token);
                SetGuidedNotice("ЕСМ подтвердил регистрацию ККТ " + kkt.KktSerial + ".");
                GuideAfterOperation(kkt.KktSerial, 3);
            }
            finally { _manualStopButton.Enabled = false; _automaticCancellation.Dispose(); _automaticCancellation = null; }
        }

        private void SetManualRowStatus(string serial, string status)
        {
            foreach (DataGridViewRow row in _discoveredKktsGrid.Rows)
                if ((string)row.Tag == serial) row.Cells["Состояние"].Value = status;
        }

        private void SetManualRowDetails(string serial, string detail)
        {
            if (string.IsNullOrEmpty(detail)) return;
            foreach (DataGridViewRow row in _discoveredKktsGrid.Rows)
                if ((string)row.Tag == serial) row.Cells["Состояние"].ToolTipText = detail;
        }

        private void RequireFreePorts(TspiotFormInput input, IList<KktInstanceInfo> instances)
        {
            foreach (var instance in instances)
                if (instance.Id != input.KktSerial.Trim())
                    RequireSeparatePorts(input, instance.Port, instance.SoftPort);
        }

        private void RequireSeparatePorts(TspiotFormInput input, string otherPort, string otherSoftPort)
        {
            int port, soft, occupied;
            int.TryParse(input.Port, out port);
            int.TryParse(input.SoftPort, out soft);
            foreach (var text in new[] { otherPort, otherSoftPort })
            {
                if (!int.TryParse(text, out occupied) || occupied <= 0 || (occupied != port && occupied != soft)) continue;
                FocusPort(occupied == port ? _portTextBox : _softPortTextBox);
                throw new InvalidOperationException("Порт " + occupied + " занят другой ККТ. Укажите свободный порт.");
            }
        }

        private void FocusInvalidPort(TspiotFormInput input)
        {
            int port, soft, dkkt;
            int.TryParse(input.DkktPort, out dkkt);
            if (!int.TryParse(input.Port, out port) || port < 1 || port > 65535 || port == dkkt)
                FocusPort(_portTextBox);
            else if (!int.TryParse(input.SoftPort, out soft) || soft < 1 || soft > 65535 || soft == dkkt || soft == port)
                FocusPort(_softPortTextBox);
        }

        private void FocusPort(TextBox field)
        {
            BeginInvoke(new Action(delegate
            {
                if (!IsDisposed && !_busy && field.CanFocus) { field.Focus(); field.SelectAll(); }
            }));
        }
    }
}
