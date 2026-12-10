using System;
using System.Collections.Generic;
using System.Drawing;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Button = AntdUI.Button;
using EsmTspiot.Shared.Logging;
using EsmTspiot.Shared.Models;
using EsmTspiot.Shared.Services;

namespace EsmTspiot.WinForms.Shared
{
    public sealed partial class MainForm
    {
        private readonly AntdUI.Segmented _wizardMode = new OperatorSegments();
        private readonly SetupStepStrip _wizardSteps = new SetupStepStrip();
        private bool WizardAutomatic { get { return _wizardMode.SelectIndex == 0; } }
        private bool WizardManual { get { return _wizardMode.SelectIndex == 1; } }
        private readonly Label _wizardHeading = new Label();
        private readonly Label _wizardMessage = new Label();
        private readonly Label _wizardLiveNotice = new Label();
        private readonly Label _wizardContext = new Label();
        private readonly ProgressBar _wizardProgress = new ProgressBar();
        private readonly TableLayoutPanel _wizardEditorsPanel = new TableLayoutPanel();
        private readonly DataGridView _wizardLmGroups = new DataGridView();
        private readonly SortedDictionary<string, LmSetupEditor> _wizardActiveEditors =
            new SortedDictionary<string, LmSetupEditor>(StringComparer.Ordinal);
        private readonly Button _showWizardDetails = new Button();
        private readonly Button _wizardRefreshEsm = new Button();
        private FlowLayoutPanel _wizardModeBar;
        private FlowLayoutPanel _wizardActions;
        private RowStyle _wizardTableRow;
        private RowStyle _wizardEmptySpaceRow;
        private readonly Label _wizardEmptyState = new Label();
        private readonly TextBox _wizardResult = new TextBox();
        private readonly TableLayoutPanel _wizardResultPanel = new TableLayoutPanel();
        private readonly Button _hideWizardDetails = new Button();
        private readonly Button _wizardApply = new Button();
        private readonly Button _wizardDefer = new Button();
        private readonly Button _wizardLog = new Button();
        private readonly Button _wizardEditLm = new Button();
        private readonly Button _wizardContinueSelected = new Button();
        private readonly Button _wizardDiagnose = new Button();
        private readonly Dictionary<string, LmSetupEditor> _wizardEditors =
            new Dictionary<string, LmSetupEditor>(StringComparer.Ordinal);
        private readonly Dictionary<string, LmGatewayKkt> _wizardKnownKkts =
            new Dictionary<string, LmGatewayKkt>(StringComparer.Ordinal);
        private readonly Dictionary<string, string> _wizardKktResults =
            new Dictionary<string, string>(StringComparer.Ordinal);
        private readonly List<LmGatewayKkt> _wizardPending = new List<LmGatewayKkt>();
        private readonly List<LmGatewayKkt> _wizardAutomaticPending = new List<LmGatewayKkt>();
        private Control _wizardManualDetails;
        private Control _wizardGridPanel;
        private Control _wizardFallback;
        private string _wizardPendingDestination = string.Empty;
        private string _wizardAutomaticDestination = string.Empty;
        private string _wizardDestination = string.Empty;
        private string _wizardRegistrationWarning = string.Empty;
        private bool _wizardBuilt;
        private bool _updatingWizard;
        private bool _mainOperationRunning;
        private bool _lmOperationRunning;
        private bool _closeAfterOperation;
        private bool _wizardPartialSetup;
        private bool _wizardLmEditing;
        private string _wizardValidationProblem;

        private Control BuildWizardPage()
        {
            var root = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 7,
                Margin = Padding.Empty };
            root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.RowStyles.Add(_wizardTableRow = new RowStyle(SizeType.Absolute, 0));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.RowStyles.Add(_wizardEmptySpaceRow = new RowStyle(SizeType.Percent, 100F));
            var mode = _wizardModeBar = new FlowLayoutPanel {
                Dock = DockStyle.Fill, AutoSize = true, WrapContents = true,
                Margin = new Padding(0, OperatorTheme.SectionGap, 0, 0)
            };
            OperatorTheme.Segments(_wizardMode, "Автоматически", "По одной кассе");
            _wizardMode.Name = "wizard-mode";
            _wizardMode.Size = new Size(265, 29);
            _wizardMode.Margin = new Padding(0, 0, OperatorTheme.SectionGap, 0);
            mode.Controls.Add(_wizardMode);
            _fmuApiCheckBox.Text = "Пропустить контроллеры ЛМ ЧЗ (для FMU-API)";
            _fmuApiCheckBox.Tag = "FmuApiMode";
            _fmuApiCheckBox.AutoSize = true;
            _fmuApiCheckBox.Margin = new Padding(0, 5, 0, 1);
            _fmuApiCheckBox.CheckedChanged += delegate
            {
                if (_busy)
                {
                    _fmuApiCheckBox.Checked = _lmGatewayPage.FmuApiMode;
                    return;
                }
                _lmGatewayPage.FmuApiMode = _fmuApiCheckBox.Checked;
                foreach (LmSetupEditor editor in _wizardEditors.Values)
                    editor.FmuApiMode = _lmGatewayPage.FmuApiMode;
                UpdateWizardActions();
            };
            _automaticToolTip.SetToolTip(_fmuApiCheckBox,
                "Регистрация и ЛМ сохраняются. FMU-API устанавливается и настраивается отдельно.");
            mode.Controls.Add(_fmuApiCheckBox);
            root.Controls.Add(mode, 0, 1);
            var headings = new TableLayoutPanel {
                Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 1, Margin = Padding.Empty
            };
            var title = new FlowLayoutPanel {
                Dock = DockStyle.Fill, AutoSize = true, WrapContents = false, Margin = Padding.Empty
            };
            _wizardHeading.AutoSize = true;
            _wizardHeading.Font = new Font("Segoe UI", 13F, FontStyle.Bold);
            _wizardHeading.ForeColor = OperatorTheme.Ink;
            _wizardHeading.Margin = new Padding(0, 0, OperatorTheme.SectionGap, 0);
            title.Controls.Add(_wizardHeading);
            title.Controls.Add(_wizardSteps);
            headings.Controls.Add(title, 0, 0);
            _wizardMessage.AutoSize = false;
            _wizardMessage.AutoEllipsis = true;
            _wizardMessage.Dock = DockStyle.Fill;
            _wizardMessage.Height = _wizardMessage.Font.Height + 4;
            _wizardMessage.ForeColor = OperatorTheme.Muted;
            _wizardMessage.Margin = new Padding(0, OperatorTheme.ControlGap, 0, 0);
            headings.Controls.Add(_wizardMessage, 0, 1);
            _wizardProgress.Dock = DockStyle.Top;
            _wizardProgress.Height = 5;
            _wizardProgress.Margin = new Padding(0, OperatorTheme.ControlGap, 0, 0);
            _wizardProgress.Style = ProgressBarStyle.Marquee;
            _wizardProgress.Visible = false;
            headings.Controls.Add(_wizardProgress, 0, 2);
            _wizardLiveNotice.AutoSize = true;
            _wizardLiveNotice.ForeColor = OperatorTheme.Warning;
            _wizardLiveNotice.Visible = false;
            headings.Controls.Add(_wizardLiveNotice, 0, 3);
            root.Controls.Add(headings, 0, 0);

            _wizardEmptyState.Text = "Подключите ККТ по USB/VCOM. Закройте Frontol и тест драйвера АТОЛ.";
            _wizardEmptyState.AutoSize = true;
            _wizardEmptyState.ForeColor = OperatorTheme.Ink;
            _wizardEmptyState.Margin = new Padding(0, OperatorTheme.SectionGap, 0, 0);
            root.Controls.Add(_wizardEmptyState, 0, 2);

            var tableHost = new Panel { Dock = DockStyle.Fill,
                Margin = new Padding(0, OperatorTheme.SectionGap, 0, 0) };
            _wizardGridPanel = BuildDiscoveredKktsPanel();
            _wizardGridPanel.Dock = DockStyle.Fill;
            tableHost.Controls.Add(_wizardGridPanel);
            ConfigureWizardLmGroups();
            tableHost.Controls.Add(_wizardLmGroups);
            root.Controls.Add(tableHost, 0, 3);

            var content = new TableLayoutPanel {
                Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 1, Margin = Padding.Empty
            };
            content.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            _wizardContext.AutoSize = true;
            _wizardContext.Margin = new Padding(0, OperatorTheme.ControlGap, 0, 0);
            content.Controls.Add(_wizardContext, 0, 1);
            _wizardManualDetails = BuildWizardKktDetails();
            content.Controls.Add(_wizardManualDetails, 0, 2);
            _wizardEditorsPanel.Name = "wizard-lm-editors";
            _wizardEditorsPanel.Dock = DockStyle.Top;
            _wizardEditorsPanel.AutoSize = true;
            _wizardEditorsPanel.Margin = Padding.Empty;
            _wizardEditorsPanel.ColumnCount = 1;
            _wizardEditorsPanel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            content.Controls.Add(_wizardEditorsPanel, 0, 0);
            _wizardResult.Multiline = _wizardResult.ReadOnly = true;
            _wizardResult.Dock = DockStyle.Top;
            _wizardResult.Height = 130;
            _wizardResult.Margin = Padding.Empty;
            _wizardResult.ScrollBars = ScrollBars.Vertical;
            _wizardResult.BackColor = SystemColors.Window;
            _wizardResult.BorderStyle = BorderStyle.FixedSingle;
            _wizardResultPanel.Dock = DockStyle.Top;
            _wizardResultPanel.AutoSize = true;
            _wizardResultPanel.Margin = new Padding(0, OperatorTheme.SectionGap, 0, 0);
            _wizardResultPanel.ColumnCount = 2;
            _wizardResultPanel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            _wizardResultPanel.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            _wizardResultPanel.Controls.Add(_wizardResult, 0, 0);
            _hideWizardDetails.Name = "hide-wizard-details";
            _hideWizardDetails.Text = "Скрыть";
            _hideWizardDetails.AccessibleName = "Скрыть подробности операции";
            OperatorTheme.Button(_hideWizardDetails, false);
            _hideWizardDetails.Click += delegate { _wizardResultPanel.Visible = false; UpdateWizardActions(); };
            _wizardResultPanel.Controls.Add(_hideWizardDetails, 1, 0);
            _wizardResultPanel.Visible = false;
            content.Controls.Add(_wizardResultPanel, 0, 3);
            _wizardFallback = BuildManualFallbackPanel();
            content.Controls.Add(_wizardFallback, 0, 4);
            content.Controls.Add(BuildRecoveryGroup(), 0, 5);
            root.Controls.Add(content, 0, 4);

            var actions = _wizardActions = new FlowLayoutPanel {
                Dock = DockStyle.Fill, AutoSize = true, WrapContents = true,
                Margin = new Padding(0, OperatorTheme.SectionGap, 0, 0)
            };
            ConfigureButton(_wizardRefreshEsm, "Обновить данные ЕСМ", CheckCurrentInstancesAsync);
            ConfigureButton(_bulkRegisterButton, "Найти и зарегистрировать кассы", ConfigureAllKktsAutomaticallyAsync);
            _bulkRegisterButton.Tag = "EndToEndAutomaticSetup";
            ConfigureButton(_setupSelectedButton, "Зарегистрировать выбранную ККТ", SetupManualSelectionAsync);
            _setupSelectedButton.Tag = "SetupSelectedKkt";
            ConfigureButton(_wizardApply, "Настроить ЛМ ЧЗ", ApplyWizardLmAsync);
            _wizardApply.Name = "wizard-apply";
            _wizardDefer.Text = "Отложить";
            _wizardDefer.AutoSize = true;
            _wizardDefer.Click += delegate { DeferWizardLm(); };
            _showWizardDetails.Text = "Результат…";
            _showWizardDetails.Click += delegate
            {
                _wizardResultPanel.Visible = !_wizardResultPanel.Visible;
                UpdateWizardActions();
            };
            ConfigureButton(_configureFrontolButton, "Настроить Frontol…", ConfigureFrontolAsync);
            _configureFrontolButton.Tag = "ConfigureFrontol";
            ConfigureButton(_restoreFrontolButton, "Восстановить Frontol из снимка…", RestoreFrontolAsync);
            _restoreFrontolButton.Tag = "RestoreFrontol";
            _wizardLog.Text = "Открыть журнал";
            _wizardLog.AutoSize = true;
            _wizardLog.Click += delegate { _workspaceTabs.SelectedTab = _logTab; };
            _wizardEditLm.AutoSize = true;
            _wizardEditLm.Click += delegate
            {
                if (_busy) return;
                if (WizardAutomatic && _wizardAutomaticPending.Count > 0)
                    ShowWizardLmStep(_wizardAutomaticPending, true);
                else
                {
                    LmGatewayKkt selected = GetWizardSelectedKkt();
                    if (selected != null) ShowWizardLmStep(new[] { selected }, false);
                }
            };
            _wizardContinueSelected.AutoSize = true;
            _wizardContinueSelected.Text = "Продолжить настройку выбранной ККТ";
            _wizardContinueSelected.Click += delegate { ShowWizardForRegisteredKkt(GetWizardSelectedKkt()); };
            _wizardDiagnose.AutoSize = true;
            _wizardDiagnose.Text = "Диагностика ЛМ";
            _wizardDiagnose.Click += async delegate
            {
                LmGatewayKkt selected = GetWizardSelectedKkt();
                if (_busy || selected == null) return;
                string report = await _lmGatewayPage.DiagnoseKktAsync(selected.KktSerial);
                if (IsDisposed || Disposing) return;
                LmGatewayKkt current = GetWizardSelectedKkt();
                if (current != null && current.KktSerial == selected.KktSerial && !string.IsNullOrEmpty(report))
                {
                    SetWizardResult(report);
                    _wizardMessage.Text = "Диагностика ККТ завершена. Откройте «Результат…».";
                    _automaticToolTip.SetToolTip(_wizardMessage, _wizardMessage.Text);
                    UpdateWizardActions();
                }
            };
            _automaticStopButton.Text = "Остановить";
            _automaticStopButton.Tag = "CancelEndToEndAutomaticSetup";
            _automaticStopButton.AutoSize = true;
            _automaticStopButton.Click += delegate { RequestWizardStop(); };
            foreach (Button button in new[] { _bulkRegisterButton, _setupSelectedButton, _wizardApply,
                _findKktsButton, _wizardDefer, _wizardEditLm, _wizardContinueSelected, _wizardDiagnose, _showWizardDetails,
                _configureFrontolButton, _wizardLog, _wizardRefreshEsm, _automaticStopButton })
            {
                OperatorTheme.Button(button, false);
                button.Height = 29;
                button.Padding = Padding.Empty;
                actions.Controls.Add(button);
            }
            foreach (Button primary in new[] { _bulkRegisterButton, _setupSelectedButton, _wizardApply })
            {
                OperatorTheme.Button(primary, true);
                primary.Height = 29;
            }
            root.Controls.Add(actions, 0, 5);
            _wizardMode.SelectIndexChanged += delegate { WizardModeChanged(); };
            _automationStatusLabel.TextChanged += delegate
            {
                if (_busy) _wizardMessage.Text = _automationStatusLabel.Text;
            };
            _wizardMode.SelectIndex = 0;
            _wizardDestination = WizardDestination();
            _baseUrlTextBox.TextChanged += delegate { InvalidateWizardDestination(); };
            _dkktPortTextBox.TextChanged += delegate { InvalidateWizardDestination(); };
            root.SizeChanged += delegate
            {
                Size wrap = new Size(Math.Max(260, root.ClientSize.Width - OperatorTheme.SectionGap), 0);
                _wizardHeading.MaximumSize = _wizardContext.MaximumSize = _wizardEmptyState.MaximumSize = wrap;
            };
            ShowWizardStage(1, "Настройка всех подключённых касс",
                "Найдём и зарегистрируем кассы, затем предложим настроить ЛМ ЧЗ.");
            UpdateWizardActions();
            return root;
        }

        private string WizardDestination()
        {
            return _baseUrlTextBox.Text.Trim() + "\n" + _dkktPortTextBox.Text.Trim();
        }

        private void WizardModeChanged()
        {
            if (!_wizardBuilt || _busy) return;
            SaveSelectedManualInput();
            SetWizardResult(null);
            if (WizardAutomatic && _wizardAutomaticPending.Count > 0 &&
                _wizardAutomaticDestination == WizardDestination() && WizardTargetsCurrent(_wizardAutomaticPending))
                ShowWizardLmStep(_wizardAutomaticPending, true);
            else if (WizardManual) SelectManualDiscoveredKkt();
            else
            {
                ClearWizardPending();
                ShowWizardStage(1, "Настройка всех подключённых касс",
                    "Одна кнопка запускает поиск и регистрацию. Затем — выбор размещения ЛМ.");
            }
            UpdateWizardActions();
        }

        private void ShowWizardStage(int stage, string heading, string message, bool attention = false)
        {
            _wizardHeading.Text = heading;
            _automaticToolTip.SetToolTip(_wizardMessage, message);
            _wizardMessage.Text = message;
            _wizardMessage.ForeColor = attention ? OperatorTheme.Error : OperatorTheme.Ink;
            _wizardSteps.SetStage(stage, attention);
        }

        private void ClearWizardPending()
        {
            _wizardPending.Clear();
            _wizardLmEditing = false;
            _wizardActiveEditors.Clear();
            _wizardEditorsPanel.Controls.Clear();
            _wizardEditorsPanel.Visible = false;
            _wizardLmGroups.Rows.Clear();
            _wizardContext.Text = string.Empty;
        }

        private void ClearWizardLmDrafts()
        {
            _wizardEditorsPanel.Controls.Clear();
            foreach (LmSetupEditor editor in _wizardEditors.Values)
                editor.Dispose();
            _wizardEditors.Clear();
        }

        private void InvalidateWizardDestination(bool allowDuringCheck = false)
        {
            if (!_wizardBuilt || (_busy && !allowDuringCheck) || _wizardDestination == WizardDestination()) return;
            _wizardDestination = WizardDestination();
            ClearWizardPending();
            ClearWizardLmDrafts();
            _connectionStatusLabel.Text = "ЕСМ: не проверено";
            _connectionStatusLabel.ForeColor = SystemColors.ControlText;
            _wizardAutomaticPending.Clear();
            _wizardKnownKkts.Clear();
            _lmGatewayPage.InvalidateDestination();
            _wizardKktResults.Clear();
            _manualRegistered.Clear();
            _manualInputs.Clear();
            _manualSelectedSerial = null;
            _manualScan = null;
            _discoveredKktsGrid.Rows.Clear();
            _instancesGrid.Rows.Clear();
            _manualInstancesGrid.Rows.Clear();
            _manualInstancesSummaryLabel.Text = "Адрес ЕСМ изменён. Обновите список экземпляров.";
            _nextPortPairLabel.Text = "Следующая свободная пара: обновите данные";
            ShowWizardStage(1, "Параметры подключения изменены", "Проверьте связь и повторите поиск ККТ.");
            UpdateWizardActions();
        }

        private void UpdateWizardSelection()
        {
            if (!_wizardBuilt || _updatingWizard || !WizardManual) return;
            SetWizardResult(null);
            BulkKktRegistrationResult block = ManualRegistrationBlock(_manualSelectedSerial);
            if (block != null)
            {
                ClearWizardPending();
                ShowWizardStage(2, "ККТ исключена из настройки", block.Details + ". После проверки повторите поиск.", true);
                UpdateWizardActions();
                return;
            }
            LmGatewayKkt registered;
            if (_manualSelectedSerial != null && _wizardKnownKkts.TryGetValue(_manualSelectedSerial, out registered) &&
                registered.RegistrationConfirmed)
            {
                string result;
                if (_wizardKktResults.TryGetValue(registered.KktSerial, out result) && WizardParametersApplied(result))
                {
                    ClearWizardPending();
                    SetWizardResult("ККТ " + registered.KktSerial + " · ИНН " + registered.KktInn +
                        "\r\nПорт ЕСМ: " + registered.Port + "; порт кассового ПО: " + registered.SoftPort +
                        "\r\nЛМ ЧЗ: " + _lmGatewayPage.DescribeAppliedLmTarget(registered.KktSerial) +
                        "\r\n" + result + ". Готовность ЛМ к продаже не проверялась.");
                    ShowWizardStage(4, "Параметры выбранной ККТ применены", "Для изменений нажмите «Изменить настройки ЛМ».");
                    UpdateWizardActions();
                    return;
                }
                ShowWizardLmStep(new[] { registered }, false);
                return;
            }
            ClearWizardPending();
            bool selected = _manualSelectedSerial != null;
            bool existing = selected && ManualPortsAreFixed(_manualSelectedSerial);
            ShowWizardStage(selected ? 2 : 1,
                selected ? existing ? "Завершите регистрацию выбранной ККТ" : "Зарегистрируйте выбранную кассу" : "Найдите подключённые кассы",
                selected ? "Изменится только выбранная ККТ. После регистрации откроется настройка ЛМ ЧЗ."
                    : "Нажмите «Найти ККТ». Поиск получает реквизиты и ничего не регистрирует.");
            UpdateWizardActions();
        }

        private void ShowWizardLmStep(IList<LmGatewayKkt> kkts, bool automatic)
        {
            _updatingWizard = true;
            try
            {
                ClearWizardPending();
                var byInn = new SortedDictionary<string, List<LmGatewayKkt>>(StringComparer.Ordinal);
                foreach (LmGatewayKkt source in new List<LmGatewayKkt>(kkts))
                {
                    if (source == null || !source.RegistrationConfirmed || ManualRegistrationBlock(source.KktSerial) != null) continue;
                    LmGatewayKkt kkt = CopyWizardKkt(source);
                    _wizardPending.Add(kkt);
                    RememberWizardKkt(kkt);
                    List<LmGatewayKkt> group;
                    if (!byInn.TryGetValue(kkt.KktInn, out group))
                    { group = new List<LmGatewayKkt>(); byInn.Add(kkt.KktInn, group); }
                    group.Add(kkt);
                }
                _wizardPendingDestination = WizardDestination();
                SetWizardResult(automatic ? _wizardRegistrationWarning : null);
                if (automatic)
                {
                    _wizardAutomaticPending.Clear();
                    foreach (LmGatewayKkt kkt in _wizardPending) _wizardAutomaticPending.Add(CopyWizardKkt(kkt));
                    _wizardAutomaticDestination = _wizardPendingDestination;
                }
                _wizardLmGroups.Rows.Clear();
                var manualInns = new SortedSet<string>(StringComparer.Ordinal);
                if (!automatic)
                    foreach (var known in _wizardKnownKkts.Values)
                        if (known.RegistrationConfirmed) manualInns.Add(known.KktInn);
                int row = 0;
                foreach (var pair in byInn)
                {
                    string key = _wizardPendingDestination + "\n" + pair.Key;
                    LmSetupEditor editor;
                    if (!_wizardEditors.TryGetValue(key, out editor))
                    {
                        int ordinal = row;
                        if (!automatic)
                            foreach (string inn in manualInns)
                            {
                                if (StringComparer.Ordinal.Compare(inn, pair.Key) >= 0) break;
                                ordinal++;
                            }
                        editor = _lmGatewayPage.CreateLmSetupEditor(pair.Value, ordinal);
                        editor.InputsChanged += delegate { UpdateWizardActions(); };
                        _wizardEditors.Add(key, editor);
                    }
                    editor.FmuApiMode = _lmGatewayPage.FmuApiMode;
                    editor.UpdateKktSummary(pair.Value, _organizations.GetName);
                    _wizardActiveEditors.Add(pair.Key, editor);
                    if (automatic)
                    {
                        LmGatewayKkt first = pair.Value[0];
                        string organization = _organizations.GetName(first.KktSerial, pair.Key);
                        int index = _wizardLmGroups.Rows.Add(string.IsNullOrEmpty(organization) ? "Не получено" : organization,
                            pair.Key, pair.Value.Count, "", "", "");
                        _wizardLmGroups.Rows[index].Tag = pair.Key;
                    }
                    row++;
                }
                _wizardLmEditing = true;
                if (automatic && _wizardLmGroups.Rows.Count > 0)
                    _wizardLmGroups.CurrentCell = _wizardLmGroups.Rows[0].Cells[0];
                ShowSelectedWizardEditor();
                _wizardContext.Text = automatic ? "Зарегистрировано ККТ: " + _wizardPending.Count + ". Один ЛМ на ИНН."
                    : _wizardPending.Count == 0 ? string.Empty
                    : "Выбрана ККТ " + _wizardPending[0].KktSerial + " · ИНН " + _wizardPending[0].KktInn +
                        " · ЕСМ " + _wizardPending[0].Port + " · ПО " + _wizardPending[0].SoftPort;
                ShowWizardStage(3, "Настройка ЛМ ЧЗ",
                    automatic ? "Выберите размещение для каждого ИНН. Регистрация уже сохранена."
                        : "ККТ уже зарегистрирована. Привязка выполняется для выбранной ККТ. ЛМ общий для касс этого ИНН.");
            }
            catch (Exception error)
            {
                ClearWizardPending();
                ShowWizardFailure(error);
            }
            finally { _updatingWizard = false; }
            UpdateWizardActions();
        }

        private void ConfigureWizardLmGroups()
        {
            _wizardLmGroups.Name = "wizard-lm-groups";
            _wizardLmGroups.Dock = DockStyle.Fill;
            _wizardLmGroups.AllowUserToAddRows = false;
            _wizardLmGroups.AllowUserToDeleteRows = false;
            _wizardLmGroups.AllowUserToResizeRows = false;
            _wizardLmGroups.ReadOnly = true;
            _wizardLmGroups.MultiSelect = false;
            _wizardLmGroups.RowHeadersVisible = false;
            _wizardLmGroups.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
            _wizardLmGroups.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill;
            OperatorTheme.Grid(_wizardLmGroups);
            foreach (string text in new[] { "Организация", "ИНН", "ККТ", "Размещение", "Адрес ЛМ", "Состояние" })
            {
                int index = _wizardLmGroups.Columns.Add(text, text);
                _wizardLmGroups.Columns[index].SortMode = DataGridViewColumnSortMode.NotSortable;
                _wizardLmGroups.Columns[index].FillWeight = text == "ККТ" ? 36 : 100;
            }
            _wizardLmGroups.CurrentCellChanged += delegate
            {
                if (!_updatingWizard && _wizardLmEditing && WizardAutomatic)
                    ShowSelectedWizardEditor();
            };
        }

        private void ShowSelectedWizardEditor()
        {
            LmSetupEditor editor = null;
            var row = _wizardLmGroups.CurrentRow;
            if (WizardAutomatic && row != null && row.Tag is string)
                _wizardActiveEditors.TryGetValue((string)row.Tag, out editor);
            if (editor == null)
                foreach (LmSetupEditor candidate in _wizardActiveEditors.Values)
                {
                    editor = candidate;
                    break;
                }
            if (editor == null || _wizardEditorsPanel.Controls.Contains(editor)) return;
            _wizardEditorsPanel.SuspendLayout();
            _wizardEditorsPanel.Controls.Clear();
            editor.Margin = new Padding(0, OperatorTheme.SectionGap, 0, 0);
            _wizardEditorsPanel.Controls.Add(editor, 0, 0);
            _wizardEditorsPanel.ResumeLayout(true);
        }

        private void UpdateWizardGroupStatus()
        {
            foreach (DataGridViewRow row in _wizardLmGroups.Rows)
            {
                var editor = _wizardActiveEditors[(string)row.Tag];
                IDictionary<string, string> endpoints;
                IDictionary<string, LmGatewayCredentials> credentials;
                string problem;
                bool valid = editor.TryReadValues(out endpoints, out credentials, out problem);
                LmSetupEditor.ClearCredentials(credentials);
                string target;
                if (!endpoints.TryGetValue((string)row.Tag, out target)) target = null;
                row.Cells["Размещение"].Value = target == string.Empty ? "На этом ПК" :
                    target == null ? "—" : "Готовый ЛМ";
                row.Cells["Адрес ЛМ"].Value = target == string.Empty ? "По плану" : target;
                row.Cells["Состояние"].Value = valid ? "Готово" : "Проверьте параметры";
                row.Cells["Состояние"].Style.ForeColor = valid ? OperatorTheme.Green : OperatorTheme.Error;
                row.Cells["Состояние"].ToolTipText = problem ?? string.Empty;
            }
        }

        private static LmGatewayKkt CopyWizardKkt(LmGatewayKkt source)
        {
            return new LmGatewayKkt { InstanceId = source.InstanceId, KktSerial = source.KktSerial,
                FnSerial = source.FnSerial, KktInn = source.KktInn, Port = source.Port,
                SoftPort = source.SoftPort, DkktPort = source.DkktPort,
                ServiceState = source.ServiceState, RegistrationConfirmed = source.RegistrationConfirmed };
        }

        private bool WizardTargetsCurrent(IList<LmGatewayKkt> targets)
        {
            foreach (LmGatewayKkt expected in targets)
            {
                LmGatewayKkt current;
                if (!_wizardKnownKkts.TryGetValue(expected.KktSerial, out current) ||
                    !LmGatewayPage.SameRegisteredKkt(expected, current)) return false;
            }
            return true;
        }

        private async Task<IList<LmGatewayKkt>> ValidatePendingWizardTargetsAsync(CancellationToken cancellation)
        {
            if (_wizardPending.Count == 0 || _wizardPendingDestination != WizardDestination())
                throw new InvalidOperationException("Адрес ЕСМ изменён или касса не выбрана. Повторите поиск и выбор ККТ.");
            var snapshot = new List<LmGatewayKkt>(_wizardPending);
            IList<LmGatewayKkt> fresh = await _lmGatewayPage.DiscoverRegisteredKktsForAutomaticPlanAsync(
                _baseUrlTextBox.Text.Trim(), cancellation);
            var matched = new List<LmGatewayKkt>();
            foreach (LmGatewayKkt expected in snapshot)
            {
                RequireUnblockedRegistration(expected.KktSerial);
                LmGatewayKkt found = null;
                foreach (LmGatewayKkt candidate in fresh)
                    if (candidate.KktSerial == expected.KktSerial) { found = candidate; break; }
                if (!LmGatewayPage.SameRegisteredKkt(expected, found))
                    throw new InvalidOperationException("Регистрация ККТ " + expected.KktSerial +
                        " изменилась или не подтверждена. Обновите данные. Настройки не записаны.");
                matched.Add(CopyWizardKkt(found));
            }
            return matched;
        }

        private IList<LmGatewayKkt> BoundWizardRegistrationTargets(IList<LmGatewayKkt> expectedKkts,
            IList<LmGatewayKkt> fresh, out string warning)
        {
            var bounded = new List<LmGatewayKkt>();
            var unconfirmed = new List<string>();
            foreach (LmGatewayKkt expected in expectedKkts)
            {
                if (ManualRegistrationBlock(expected.KktSerial) != null)
                {
                    unconfirmed.Add(expected.KktSerial);
                    continue;
                }
                LmGatewayKkt confirmed = null;
                foreach (LmGatewayKkt actual in fresh)
                    if (actual.KktSerial == expected.KktSerial && actual.RegistrationConfirmed &&
                        actual.FnSerial == expected.FnSerial && actual.KktInn == expected.KktInn)
                    { confirmed = actual; break; }
                if (confirmed != null) bounded.Add(confirmed);
                else
                {
                    unconfirmed.Add(expected.KktSerial);
                    _manualRegistered.Remove(expected.KktSerial);
                    _wizardKnownKkts.Remove(expected.KktSerial);
                    _wizardKktResults.Remove(expected.KktSerial);
                    SetManualRowStatus(expected.KktSerial, "Итоговая регистрация не подтверждена");
                    SetWizardLmRowStatus(expected.KktSerial, "Настройка ЛМ не запускалась");
                }
            }
            warning = unconfirmed.Count == 0 ? string.Empty : "Не подтверждены при итоговом чтении ЕСМ: " +
                string.Join(", ", unconfirmed.ToArray()) + ". Обновите данные и проверьте эти кассы.";
            return bounded;
        }

        private bool TryReadWizardValues(out IDictionary<string, string> endpoints,
            out IDictionary<string, LmGatewayCredentials> credentials, out string problem)
        {
            endpoints = new Dictionary<string, string>(StringComparer.Ordinal);
            credentials = new Dictionary<string, LmGatewayCredentials>(StringComparer.Ordinal);
            problem = null;
            foreach (LmSetupEditor editor in _wizardActiveEditors.Values)
            {
                IDictionary<string, string> groupEndpoints;
                IDictionary<string, LmGatewayCredentials> groupCredentials;
                if (!editor.TryReadValues(out groupEndpoints, out groupCredentials, out problem))
                { LmSetupEditor.ClearCredentials(credentials); return false; }
                foreach (var pair in groupEndpoints) endpoints.Add(pair.Key, pair.Value);
                foreach (var pair in groupCredentials) credentials.Add(pair.Key, pair.Value);
            }
            return endpoints.Count > 0;
        }

        private async Task ApplyWizardLmAsync()
        {
            RequireFreshEsmData();
            bool automaticScope = WizardAutomatic;
            IDictionary<string, string> endpoints;
            IDictionary<string, LmGatewayCredentials> credentials;
            string problem;
            if (!TryReadWizardValues(out endpoints, out credentials, out problem))
                throw new InvalidOperationException(problem ?? "Выберите зарегистрированную ККТ.");
            try
            {
                _automaticCancellation = new CancellationTokenSource();
                _automaticStopButton.Enabled = true;
                IList<LmGatewayKkt> kkts = await ValidatePendingWizardTargetsAsync(_automaticCancellation.Token);
                ShowWizardStage(3, "Настройка ЛМ ЧЗ", "Проверяем состав и параметры установки.");
                FullAutomaticLocalSetupOutcome outcome = await _lmGatewayPage.RunFullAutomaticLocalSetupFromHostAsync(
                    kkts, _automaticCancellation.Token, endpoints, async delegate(CancellationToken token)
                    {
                        await ValidatePendingWizardTargetsAsync(token);
                        _lmGatewayPage.SaveLmSetup(endpoints, credentials);
                        ShowWizardStage(3, "Применяем настройки ЛМ ЧЗ", "Настраиваем подтверждённый набор ККТ.");
                    }, credentials);
                if (outcome.InstallerDeferred)
                {
                    ShowWizardStage(3, "Установка ЛМ ЧЗ отложена", "Регистрация сохранена. Можно продолжить настройку.");
                    return;
                }
                string registrationWarning = automaticScope ? _wizardRegistrationWarning : string.Empty;
                SetWizardResult(registrationWarning +
                    (string.IsNullOrEmpty(registrationWarning) ? string.Empty : "\r\n\r\n") + outcome.FormatSummary());
                _wizardLmEditing = false;
                ClearWizardLmDrafts();
                foreach (LmGatewayKkt kkt in kkts)
                {
                    string result;
                    if (!outcome.KktStates.TryGetValue(kkt.KktSerial, out result)) result = "Требуется внимание";
                    _wizardKktResults[kkt.KktSerial] = result;
                    SetManualRowStatus(kkt.KktSerial, "Зарегистрирована");
                    SetWizardLmRowStatus(kkt.KktSerial, result);
                }
                if (outcome.FailedSerials.Count > 0) SelectWizardRow(outcome.FailedSerials[0]);
                bool complete = outcome.Complete && string.IsNullOrEmpty(registrationWarning);
                _wizardPartialSetup = !outcome.Complete;
                ShowWizardStage(complete ? 4 : 3,
                    outcome.Cancelled ? "Настройка остановлена" : complete ? "Настройка завершена" : "Настройка завершена не полностью",
                    "Регистрация сохранена. Готовность ЛМ к продаже проверяется отдельно.", !complete);
            }
            finally
            {
                LmSetupEditor.ClearCredentials(credentials);
                if (_automaticCancellation != null) { _automaticCancellation.Dispose(); _automaticCancellation = null; }
            }
        }

        private void DeferWizardLm()
        {
            if (_busy) return;
            _wizardLmEditing = false;
            ShowWizardStage(3, "Настройка ЛМ ЧЗ отложена", "Регистрация сохранена. Выберите кассу в таблице, чтобы продолжить.");
            foreach (LmGatewayKkt kkt in _wizardPending)
                if (!_wizardKktResults.ContainsKey(kkt.KktSerial))
                    SetWizardLmRowStatus(kkt.KktSerial, "Настройка отложена");
            _wizardPending.Clear();
            ClearWizardLmDrafts();
            UpdateWizardActions();
        }

        private void SetWizardLmRowStatus(string serial, string status)
        {
            foreach (DataGridViewRow row in _discoveredKktsGrid.Rows)
                if ((string)row.Tag == serial) row.Cells["ЛМ ЧЗ"].Value = status;
        }

        private void UpdateWizardActions()
        {
            if (!_wizardBuilt || _updatingWizard || IsDisposed || Disposing) return;
            bool manual = WizardManual;
            LmGatewayKkt selectedKkt = GetWizardSelectedKkt();
            bool confirmed = selectedKkt != null && selectedKkt.RegistrationConfirmed;
            bool hasPending = _wizardPending.Count > 0;
            bool editing = hasPending && _wizardLmEditing;
            bool pendingChanged = editing && !WizardTargetsCurrent(_wizardPending);
            bool showGroups = editing && !manual && !_busy;
            bool empty = _discoveredKktsGrid.Rows.Count == 0;
            bool showTable = showGroups || !empty;
            _wizardTableRow.SizeType = showTable ? SizeType.Percent : SizeType.Absolute;
            _wizardTableRow.Height = showTable ? 100 : 0;
            _wizardEmptySpaceRow.SizeType = showTable ? SizeType.Absolute : SizeType.Percent;
            _wizardEmptySpaceRow.Height = showTable ? 0 : 100;
            _wizardActions.FlowDirection = showTable ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
            _wizardEmptyState.Visible = !showTable && !_busy;
            _discoveredKktsGrid.Visible = !empty;
            _wizardEditorsPanel.Visible = editing;
            _wizardModeBar.Visible = !editing;
            _wizardLmGroups.Visible = showGroups;
            _wizardGridPanel.Visible = showTable && !showGroups;
            if (showGroups) UpdateWizardGroupStatus();
            _manualDiscoveryToolbar.Visible = false;
            _manualDiscoveryHint.Visible = false;
            _wizardContext.Visible = !editing && confirmed;
            if (_discoveredKktsGrid.Rows.Count == 0)
                _manualDiscoveryHint.Text = manual
                    ? "Список пуст. Нажмите «Найти ККТ» или раскройте ручные операции ниже."
                    : "Подключите ККТ по USB/VCOM и нажмите «Найти и зарегистрировать кассы».";
            _wizardMode.Enabled = !_busy;
            _wizardEditorsPanel.Enabled = _discoveredKktsGrid.Enabled = !_busy;
            _wizardProgress.Visible = _busy;
            _wizardManualDetails.Visible = manual && !editing &&
                ((_manualSelectedSerial != null && !confirmed) || _manualFallbackToggle.Checked);
            _wizardFallback.Visible = manual && !editing && !_busy;
            _findKktsButton.Visible = manual && !_busy;
            OperatorTheme.Button(_findKktsButton, empty);
            _findKktsButton.Height = 29;
            _findKktsButton.Text = empty ? "Найти ККТ" : "Повторить поиск";
            _manualStopButton.Visible = false;
            _bulkRegisterButton.Visible = !manual && !editing && !_busy;
            _bulkRegisterButton.Enabled = !_busy && !_esmDataStale;
            _setupSelectedButton.Visible = manual && !editing && !_busy && !confirmed && _manualSelectedSerial != null;
            _setupSelectedButton.Enabled = !_busy && !_esmDataStale && _manualSelectedSerial != null && ManualRegistrationBlock(_manualSelectedSerial) == null;
            _setupSelectedButton.Text = _manualSelectedSerial != null && ManualPortsAreFixed(_manualSelectedSerial) &&
                !_manualRegistered.Contains(_manualSelectedSerial)
                ? "Завершить регистрацию ККТ" : "Зарегистрировать выбранную ККТ";
            _wizardApply.Visible = editing && !_busy;
            _wizardDefer.Visible = editing && !_busy;
            _wizardApply.Text = manual ? "Применить"
                : "Настроить ЛМ для " + _wizardPending.Count + " ККТ";
            _wizardEditLm.Visible = !_busy && !editing && (manual ? confirmed : _wizardAutomaticPending.Count > 0);
            _wizardEditLm.Enabled = manual || WizardTargetsCurrent(_wizardAutomaticPending);
            _wizardEditLm.Text = manual ? "Изменить настройки ЛМ" : "Настроить ЛМ для зарегистрированных ККТ";
            _wizardContinueSelected.Visible = !_busy && !manual && !editing && confirmed && _wizardPartialSetup;
            _wizardDiagnose.Visible = !_busy && !editing && confirmed && !_lmGatewayPage.FmuApiMode;
            IDictionary<string, string> endpoints;
            IDictionary<string, LmGatewayCredentials> credentials;
            string problem;
            if (editing)
            {
                bool valid = TryReadWizardValues(out endpoints, out credentials, out problem);
                LmSetupEditor.ClearCredentials(credentials);
                _wizardApply.Enabled = !_busy && !_esmDataStale && !pendingChanged && valid;
                if (!valid && !string.IsNullOrEmpty(problem))
                {
                    _wizardValidationProblem = problem;
                    _wizardMessage.Text = problem;
                    _automaticToolTip.SetToolTip(_wizardMessage, problem);
                    _wizardMessage.ForeColor = OperatorTheme.Error;
                }
                else if (!string.IsNullOrEmpty(_wizardValidationProblem))
                {
                    _wizardValidationProblem = null;
                    _automaticToolTip.SetToolTip(_wizardMessage, null);
                    _wizardMessage.Text = "Параметры заполнены. Они будут применены после нажатия кнопки.";
                    _wizardMessage.ForeColor = SystemColors.ControlText;
                }
            }
            _configureFrontolButton.Visible = !_busy && !editing;
            _configureFrontolButton.Enabled = !_busy && !_esmDataStale;
            _wizardLog.Visible = !_busy && _wizardResultPanel.Visible;
            _showWizardDetails.Visible = !_busy && !editing && _wizardResult.Text.Length > 0 && !_wizardResultPanel.Visible;
            _wizardRefreshEsm.Visible = _esmDataStale && !_busy;
            _wizardLiveNotice.Text = _esmDataStale
                ? "Данные ЕСМ устарели. " + (_lastEsmInventoryTime.HasValue
                    ? "Последнее обновление в " + _lastEsmInventoryTime.Value.ToString("HH:mm:ss") + "."
                    : "Успешного обновления ещё не было.")
                : pendingChanged || (!manual && !editing && !_wizardEditLm.Enabled)
                    ? "Регистрация или порты выбранных ККТ изменились. Повторите поиск перед настройкой ЛМ."
                    : string.Empty;
            _wizardLiveNotice.Visible = !_busy && _wizardLiveNotice.Text.Length > 0;
            var actionMargin = showTable
                ? new Padding(OperatorTheme.SectionGap, 0, 0, OperatorTheme.ControlGap)
                : new Padding(0, 0, OperatorTheme.SectionGap, OperatorTheme.ControlGap);
            foreach (Control button in _wizardActions.Controls) button.Margin = actionMargin;
            _automaticStopButton.Visible = _busy && !_frontolWriteInProgress;
            _automaticStopButton.Enabled = _busy && !_frontolWriteInProgress && (_automaticCancellation == null || !_automaticCancellation.IsCancellationRequested);
        }

        private void RequestWizardStop()
        {
            if (_frontolWriteInProgress) return;
            if (_automaticCancellation != null) _automaticCancellation.Cancel();
            _lmGatewayPage.RequestCancellation();
            _automaticStopButton.Enabled = false;
            _wizardHeading.Text = "Останавливаем…";
            _wizardMessage.Text = "Дождитесь безопасного завершения текущей операции. Выполненные действия сохраняются.";
        }

        private void SetWizardResult(string details, bool failure = false)
        {
            _wizardResult.Text = details ?? string.Empty;
            _wizardResult.Height = failure ? 56 : 130;
            _wizardResultPanel.Visible = false;
        }

        private void ShowWizardFailure(Exception error)
        {
            if (!_wizardBuilt) return;
            bool cancelled = error is OperationCanceledException;
            string message = SensitiveDataMasker.Mask(error.Message);
            AppendLog((cancelled ? "Операция остановлена: " : "Ошибка операции: ") + message + "\r\n\r\n");
            SetWizardResult(cancelled ? "Уже выполненные действия сохранены. Регистрация не откатывается."
                : message, true);
            if (!cancelled && _workspaceTabs.SelectedTab != _automationTab)
                MessageBox.Show(this, message, "Не удалось завершить операцию",
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
            ShowWizardStage(_wizardPending.Count > 0 ? 3 : _discoveredKktsGrid.Rows.Count > 0 ? 2 : 1,
                cancelled ? "Настройка остановлена" : "Не удалось завершить операцию",
                cancelled ? "Можно продолжить после проверки текущего состояния." : message, !cancelled);
            UpdateWizardActions();
        }

        private void ShowWizardForRegisteredKkt(LmGatewayKkt kkt)
        {
            if (_busy || kkt == null || !kkt.RegistrationConfirmed) return;
            if (ManualRegistrationBlock(kkt.KktSerial) != null)
            {
                _wizardMode.SelectIndex = 1;
                _workspaceTabs.SelectedTab = _automationTab;
                SelectWizardRow(kkt.KktSerial);
                UpdateWizardSelection();
                return;
            }
            _wizardMode.SelectIndex = 1;
            _workspaceTabs.SelectedTab = _automationTab;
            RememberWizardKkt(kkt);
            _manualRegistered.Add(kkt.KktSerial);
            _manualInputs[kkt.KktSerial] = new TspiotFormInput {
                BaseUrl = _baseUrlTextBox.Text.Trim(), DkktPort = _dkktPortTextBox.Text.Trim(),
                KktSerial = kkt.KktSerial, KktInn = kkt.KktInn, FnSerial = kkt.FnSerial,
                Port = kkt.Port, SoftPort = kkt.SoftPort };
            DataGridViewRow selected = null;
            foreach (DataGridViewRow row in _discoveredKktsGrid.Rows)
                if ((string)row.Tag == kkt.KktSerial) selected = row;
            if (selected == null)
            {
                int index = _discoveredKktsGrid.Rows.Add(kkt.KktSerial, kkt.FnSerial, kkt.KktInn, "—",
                    kkt.Port, kkt.SoftPort, "Зарегистрирована", "Не проверялся");
                selected = _discoveredKktsGrid.Rows[index];
                selected.Tag = kkt.KktSerial;
            }
            _discoveredKktsGrid.CurrentCell = selected.Cells[0];
            OperatorTheme.SetOrganizationCell(selected, _organizations.GetName(kkt.KktSerial, kkt.KktInn));
            SelectManualDiscoveredKkt();
            ShowWizardLmStep(new[] { kkt }, false);
        }

        private void SelectWizardRow(string serial)
        {
            foreach (DataGridViewRow row in _discoveredKktsGrid.Rows)
                if ((string)row.Tag == serial) { _discoveredKktsGrid.CurrentCell = row.Cells[0]; break; }
        }

        private LmGatewayKkt GetWizardSelectedKkt()
        {
            string serial = _discoveredKktsGrid.CurrentRow == null ? null : _discoveredKktsGrid.CurrentRow.Tag as string;
            LmGatewayKkt kkt;
            return serial != null && _wizardKnownKkts.TryGetValue(serial, out kkt) ? kkt : null;
        }

        private static bool WizardParametersApplied(string state)
        {
            return state == "Параметры применены" || state == "ЛМ подготовлен; контроллеры пропущены" ||
                state == "Адрес готового ЛМ учтён; контроллеры пропущены";
        }

        private void RememberWizardKkt(LmGatewayKkt kkt)
        {
            LmGatewayKkt previous;
            if (_wizardKnownKkts.TryGetValue(kkt.KktSerial, out previous) &&
                (previous.InstanceId != kkt.InstanceId || previous.FnSerial != kkt.FnSerial || previous.KktInn != kkt.KktInn))
                _wizardKktResults.Remove(kkt.KktSerial);
            _wizardKnownKkts[kkt.KktSerial] = CopyWizardKkt(kkt);
        }

        private void ForgetWizardKkt(string serial)
        {
            _wizardKnownKkts.Remove(serial);
            _wizardKktResults.Remove(serial);
            _manualRegistered.Remove(serial);
            _manualInputs.Remove(serial);
            _wizardAutomaticPending.RemoveAll(delegate(LmGatewayKkt kkt) { return kkt.KktSerial == serial; });
            ClearWizardPending();
            for (int index = _discoveredKktsGrid.Rows.Count - 1; index >= 0; index--)
                if ((string)_discoveredKktsGrid.Rows[index].Tag == serial) _discoveredKktsGrid.Rows.RemoveAt(index);
            if (_manualSelectedSerial == serial) _manualSelectedSerial = null;
            UpdateWizardSelection();
        }

        private Control BuildWizardKktDetails()
        {
            var group = new GroupBox { Text = "Параметры выбранной ККТ", Dock = DockStyle.Top,
                AutoSize = true, Padding = new Padding(8), Margin = new Padding(0, 4, 0, 8) };
            var table = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 4, RowCount = 3 };
            for (int index = 0; index < 2; index++)
            {
                table.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
                table.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50F));
            }
            AddWizardField(table, 0, 0, "Серийный №", _kktSerialTextBox);
            AddWizardField(table, 2, 0, "ФН", _fnSerialTextBox);
            AddWizardField(table, 0, 1, "ИНН", _kktInnTextBox);
            AddWizardField(table, 2, 1, "Порт ЕСМ", _portTextBox);
            AddWizardField(table, 0, 2, "Порт ПО", _softPortTextBox);
            group.Controls.Add(table);
            return OperatorTheme.Card(group, true);
        }

        private static void AddWizardField(TableLayoutPanel table, int column, int row, string caption, TextBox input)
        {
            table.Controls.Add(new Label { Text = caption, AutoSize = true, Anchor = AnchorStyles.Left,
                Margin = new Padding(0, 5, 6, 5) }, column, row);
            input.Dock = DockStyle.Top;
            input.Margin = new Padding(0, 2, 10, 2);
            input.AccessibleName = caption;
            table.Controls.Add(OperatorTheme.Input(input), column + 1, row);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _updatingWizard = true;
                ClearWizardLmDrafts();
                if (_connectionDialog != null) _connectionDialog.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
