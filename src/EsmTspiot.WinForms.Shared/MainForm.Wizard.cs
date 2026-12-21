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
        private readonly SetupStepStrip _wizardSteps = new SetupStepStrip();
        private bool WizardAutomatic { get { return _workspaceTabs.SelectedTab == _automationTab; } }
        private bool WizardManual { get { return _workspaceTabs.SelectedTab == _manualKktTab; } }
        private readonly Label _wizardHeading = new Label();
        private readonly Label _wizardMessage = new Label();
        private readonly Label _wizardLiveNotice = new Label();
        private readonly Label _wizardContext = new Label();
        private readonly ProgressBar _wizardProgress = new ProgressBar();
        private readonly TableLayoutPanel _wizardEditorsPanel = new TableLayoutPanel();
        private string _wizardLmIssueSerial;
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
        private readonly Dictionary<string, LmSetupEditor> _wizardEditors =
            new Dictionary<string, LmSetupEditor>(StringComparer.Ordinal);
        private readonly Dictionary<string, LmGatewayKkt> _wizardKnownKkts =
            new Dictionary<string, LmGatewayKkt>(StringComparer.Ordinal);
        private readonly Dictionary<string, string> _wizardKktResults =
            new Dictionary<string, string>(StringComparer.Ordinal);
        private readonly List<LmGatewayKkt> _wizardPending = new List<LmGatewayKkt>();
        private readonly List<LmGatewayKkt> _wizardAutomaticPending = new List<LmGatewayKkt>();
        private string _wizardPendingDestination = string.Empty;
        private string _wizardDestination = string.Empty;
        private string _wizardRegistrationWarning = string.Empty;
        private string _wizardRegistrationRecovery;
        private bool _wizardBuilt;
        private bool _updatingWizard;
        private bool _mainOperationRunning;
        private bool _lmOperationRunning;
        private bool _closeAfterOperation;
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
            _fmuApiCheckBox.Text = "Пропустить контроллеры ЛМ ЧЗ (для FMU-API)";
            _fmuApiCheckBox.Tag = "FmuApiMode";
            _lmGatewayPage.KktTargetSaved += delegate(LmGatewayKkt kkt, string endpoint, bool create)
            {
                LmSetupEditor editor;
                if (_wizardEditors.TryGetValue(WizardEditorKey(kkt), out editor))
                    editor.RestoreChoice(endpoint, create);
            };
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
                UpdateGuidedState();
            };
            _automaticToolTip.SetToolTip(_fmuApiCheckBox,
                "Регистрация и ЛМ сохраняются. FMU-API устанавливается и настраивается отдельно.");
            var pickInstaller = new Button { Name = "automatic-msi" };
            OperatorTheme.Button(pickInstaller, false);
            pickInstaller.Click += delegate { if (!_busy) _lmGatewayPage.SelectLocalModuleInstaller(this); };
            Action updateInstaller = delegate
            {
                string path = _lmGatewayPage.SelectedLocalModuleInstallerPath;
                pickInstaller.Text = string.IsNullOrEmpty(path) ? "Выбрать MSI ЛМ ЧЗ…" : System.IO.Path.GetFileName(path);
                _automaticToolTip.SetToolTip(pickInstaller, string.IsNullOrEmpty(path)
                    ? "Для новой установки выберите официальный MSI. Для готового ЛМ файл не нужен." : path);
            };
            _lmGatewayPage.InstallerSelectionChanged += updateInstaller;
            updateInstaller();
            mode.Controls.Add(pickInstaller);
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

            _wizardEmptyState.Text = "Подключите ККТ по USB/VCOM. Закройте 1С, Frontol, тест драйвера АТОЛ и другие программы, занявшие кассы.";
            _wizardEmptyState.AutoSize = true;
            _wizardEmptyState.ForeColor = OperatorTheme.Ink;
            _wizardEmptyState.Margin = new Padding(0, OperatorTheme.SectionGap, 0, 0);
            root.Controls.Add(_wizardEmptyState, 0, 2);

            var tableHost = new Panel { Dock = DockStyle.Fill,
                Margin = new Padding(0, OperatorTheme.SectionGap, 0, 0) };
            tableHost.Controls.Add(BuildDiscoveredKktsPanel());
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
            root.Controls.Add(content, 0, 4);

            var actions = _wizardActions = new FlowLayoutPanel {
                Dock = DockStyle.Fill, AutoSize = true, WrapContents = true,
                Margin = new Padding(0, OperatorTheme.SectionGap, 0, 0)
            };
            ConfigureButton(_wizardRefreshEsm, "Обновить данные ЕСМ", CheckCurrentInstancesAsync);
            ConfigureButton(_bulkRegisterButton, "Настроить автоматически", ConfigureAllKktsAutomaticallyAsync);
            _bulkRegisterButton.Tag = "EndToEndAutomaticSetup";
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
            _wizardLog.Text = "Открыть журнал";
            _wizardLog.AutoSize = true;
            _wizardLog.Click += delegate { ShowJournal(); };
            _wizardEditLm.AutoSize = true;
            _wizardEditLm.Click += delegate
            {
                if (!_busy && _wizardAutomaticPending.Count > 0)
                    ShowWizardLmStep(_wizardAutomaticPending, true);
            };
            _wizardContinueSelected.AutoSize = true;
            _wizardContinueSelected.Text = "Разобраться";
            _wizardContinueSelected.Click += delegate { OpenWizardResultCash(); };
            _discoveredKktsGrid.CellDoubleClick += delegate(object sender, DataGridViewCellEventArgs args)
            {
                if (args.RowIndex >= 0 && !_wizardLmEditing) OpenWizardResultCash();
            };
            _automaticStopButton.Text = "Остановить";
            _automaticStopButton.Tag = "CancelEndToEndAutomaticSetup";
            _automaticStopButton.AutoSize = true;
            _automaticStopButton.Click += delegate { RequestWizardStop(); };
            foreach (Button button in new[] { _bulkRegisterButton, _wizardApply,
                _wizardDefer, _wizardEditLm, _wizardContinueSelected, _showWizardDetails,
                _configureFrontolButton, _wizardLog, _wizardRefreshEsm, _automaticStopButton })
            {
                OperatorTheme.Button(button, false);
                button.Height = 29;
                button.Padding = Padding.Empty;
                actions.Controls.Add(button);
            }
            foreach (Button primary in new[] { _bulkRegisterButton, _wizardApply })
            {
                OperatorTheme.Button(primary, true);
                primary.Height = 29;
            }
            root.Controls.Add(actions, 0, 5);
            _automationStatusLabel.TextChanged += delegate
            {
                if (_busy && WizardAutomatic) _wizardMessage.Text = _automationStatusLabel.Text;
            };
            _wizardDestination = WizardDestination();
            _baseUrlTextBox.TextChanged += delegate { InvalidateWizardDestination(); };
            _dkktPortTextBox.TextChanged += delegate { InvalidateWizardDestination(); };
            root.SizeChanged += delegate
            {
                Size wrap = new Size(Math.Max(260, root.ClientSize.Width - OperatorTheme.SectionGap), 0);
                _wizardHeading.MaximumSize = _wizardContext.MaximumSize = _wizardEmptyState.MaximumSize = wrap;
            };
            ShowWizardStage(1, "Настройка всех подключённых касс",
                "Для установки выберите MSI. Программа зарегистрирует кассы, настроит ЛМ и проверит привязку.");
            UpdateWizardActions();
            return root;
        }

        private string WizardDestination()
        {
            return _baseUrlTextBox.Text.Trim() + "\n" + _dkktPortTextBox.Text.Trim();
        }

        private void ShowWizardStage(int stage, string heading, string message, bool attention = false)
        {
            if (WizardManual)
            {
                SetGuidedNotice(heading + " · " + message);
                return;
            }
            _wizardHeading.Text = heading;
            _automaticToolTip.SetToolTip(_wizardMessage, message);
            _wizardMessage.Text = message;
            _wizardMessage.ForeColor = attention ? OperatorTheme.Error : OperatorTheme.Ink;
            _wizardSteps.SetStage(stage, attention);
        }

        private void ClearWizardPending()
        {
            _wizardPending.Clear();
            _wizardLmIssueSerial = null;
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
            SetWizardResult(null);
            _connectionStatusLabel.AccessibleName = "Подключение ЕСМ";
            _connectionStatusLabel.ForeColor = SystemColors.ControlText;
            _wizardAutomaticPending.Clear();
            _wizardRegistrationWarning = string.Empty;
            _wizardRegistrationRecovery = null;
            _wizardKnownKkts.Clear();
            _lmGatewayPage.InvalidateDestination();
            _wizardKktResults.Clear();
            _manualRegistered.Clear();
            _manualInputs.Clear();
            _manualSelectedSerial = null;
            _manualScan = null;
            _lastEsmInventoryTime = null;
            _discoveredKktsGrid.Rows.Clear();
            ResetGuidedDestination();
            _instancesGrid.Rows.Clear();
            _manualInstancesGrid.Rows.Clear();
            _manualInstancesSummaryLabel.Text = "Адрес ЕСМ изменён. Обновите список экземпляров.";
            _nextPortPairLabel.Text = "Следующая свободная пара: обновите данные";
            ShowWizardStage(1, "Параметры подключения изменены", "Проверьте связь и повторите поиск ККТ.");
            UpdateWizardActions();
        }

        private string WizardEditorKey(LmGatewayKkt kkt)
        {
            return WizardDestination() + "\n" + kkt.KktSerial + "\n" + kkt.KktInn + "\n" + kkt.FnSerial;
        }

        private void ShowWizardLmStep(IList<LmGatewayKkt> kkts, bool automatic)
        {
            _updatingWizard = true;
            try
            {
                ClearWizardPending();
                var bySerial = new SortedDictionary<string, LmGatewayKkt>(StringComparer.Ordinal);
                foreach (LmGatewayKkt source in new List<LmGatewayKkt>(kkts))
                {
                    if (source == null || !source.RegistrationConfirmed || ManualRegistrationBlock(source.KktSerial) != null) continue;
                    LmGatewayKkt kkt = CopyWizardKkt(source);
                    _wizardPending.Add(kkt);
                    RememberWizardKkt(kkt);
                    bySerial.Add(kkt.KktSerial, kkt);
                }
                _wizardPendingDestination = WizardDestination();
                SetWizardResult(automatic ? _wizardRegistrationWarning : null);
                if (automatic)
                {
                    _wizardAutomaticPending.Clear();
                    foreach (LmGatewayKkt kkt in _wizardPending) _wizardAutomaticPending.Add(CopyWizardKkt(kkt));
                }
                _wizardLmGroups.Rows.Clear();
                var inns = new SortedSet<string>(StringComparer.Ordinal);
                foreach (var known in _wizardKnownKkts.Values)
                    if (known.RegistrationConfirmed) inns.Add(known.KktInn);
                foreach (var kkt in bySerial.Values)
                {
                    string key = WizardEditorKey(kkt);
                    var scoped = new[] { kkt };
                    LmSetupEditor editor;
                    if (!_wizardEditors.TryGetValue(key, out editor))
                    {
                        int ordinal = 0;
                        foreach (string inn in inns)
                        {
                            if (StringComparer.Ordinal.Compare(inn, kkt.KktInn) >= 0) break;
                            ordinal++;
                        }
                        editor = _lmGatewayPage.CreateLmSetupEditor(scoped, ordinal);
                        editor.InputsChanged += delegate
                        {
                            if (_wizardLmIssueSerial == kkt.KktSerial) _wizardLmIssueSerial = null;
                            UpdateWizardActions();
                        };
                        _wizardEditors.Add(key, editor);
                    }
                    editor.FmuApiMode = _lmGatewayPage.FmuApiMode;
                    editor.UpdateKktSummary(scoped, _organizations.GetName);
                    _wizardActiveEditors.Add(kkt.KktSerial, editor);
                    if (automatic)
                    {
                        string organization = _organizations.GetName(kkt.KktSerial, kkt.KktInn);
                        int index = _wizardLmGroups.Rows.Add(string.IsNullOrEmpty(organization) ? "Не получено" : organization,
                            kkt.KktInn, kkt.KktSerial, "", "", "");
                        _wizardLmGroups.Rows[index].Tag = kkt.KktSerial;
                    }
                }
                _wizardLmEditing = true;
                if (automatic && _wizardLmGroups.Rows.Count > 0)
                    _wizardLmGroups.CurrentCell = _wizardLmGroups.Rows[0].Cells[0];
                ShowSelectedWizardEditor();
                _wizardContext.Text = automatic ? "Зарегистрировано ККТ: " + _wizardPending.Count + ". Проверьте назначение каждой кассы."
                    : _wizardPending.Count == 0 ? string.Empty
                    : "Выбрана ККТ " + _wizardPending[0].KktSerial + " · ИНН " + _wizardPending[0].KktInn +
                        " · ЕСМ " + _wizardPending[0].Port + " · ПО " + _wizardPending[0].SoftPort;
                ShowWizardStage(3, "Настройка ЛМ ЧЗ",
                    automatic ? "Регистрация сохранена. Подбираем модули для касс."
                        : "ККТ уже зарегистрирована. Привязка выполняется для выбранной ККТ.");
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
                _wizardLmGroups.Columns[index].FillWeight = text == "ККТ" ? 126 : 100;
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
                if (!endpoints.TryGetValue((string)row.Cells["ИНН"].Value, out target)) target = null;
                row.Cells["Размещение"].Value = editor.NewModule ? "Новый на этом ПК" : target == string.Empty ? "Авто" :
                    target == null ? "—" : "Готовый ЛМ";
                row.Cells["Адрес ЛМ"].Value = target == string.Empty ? "По плану" : target;
                bool failed = _wizardLmIssueSerial == (string)row.Tag;
                row.Cells["Состояние"].Value = !valid ? "Проверьте параметры" : failed ? "Ошибка настройки" : "К настройке";
                row.Cells["Состояние"].Style.ForeColor = valid && !failed ? OperatorTheme.Muted : OperatorTheme.Error;
                row.Cells["Состояние"].ToolTipText = problem ?? string.Empty;
            }
        }

        private static LmGatewayKkt CopyWizardKkt(LmGatewayKkt source)
        {
            return new LmGatewayKkt { InstanceId = source.InstanceId, KktSerial = source.KktSerial,
                FnSerial = source.FnSerial, KktInn = source.KktInn, Port = source.Port,
                SoftPort = source.SoftPort, DkktPort = source.DkktPort,
                EsmVersion = source.EsmVersion, ServiceState = source.ServiceState, RegistrationConfirmed = source.RegistrationConfirmed };
        }

        private bool WizardTargetsCurrent(IList<LmGatewayKkt> targets)
        {
            foreach (LmGatewayKkt expected in targets)
            {
                LmGatewayKkt current;
                if (_wizardKnownKkts.TryGetValue(expected.KktSerial, out current))
                {
                    if (!LmGatewayPage.SameRegisteredKkt(expected, current)) return false;
                    continue;
                }
                // A closed VCOM must not discard the plan. Apply rechecks the live identity before writing.
                LmGatewayDiscoveryIssue issue;
                if (!_guidedUnavailable.TryGetValue(expected.KktSerial, out issue) || !issue.DkktUnavailable ||
                    issue.LastKnown == null || !issue.LastKnown.ConfirmedAt.HasValue ||
                    issue.LastKnown.Inn != expected.KktInn || issue.LastKnown.Fn != expected.FnSerial ||
                    issue.Instance == null || issue.Instance.Port != expected.Port) return false;
            }
            return true;
        }

        private async Task<IList<LmGatewayKkt>> ValidatePendingWizardTargetsAsync(CancellationToken cancellation)
        {
            if (_wizardPending.Count == 0 || _wizardPendingDestination != WizardDestination())
                throw new InvalidOperationException("Адрес ЕСМ изменён или касса не выбрана. Повторите поиск и выбор ККТ.");
            var snapshot = new List<LmGatewayKkt>(_wizardPending);
            IList<LmGatewayKkt> fresh = await _lmGatewayPage.DiscoverRegisteredKktsForAutomaticPlanAsync(
                _baseUrlTextBox.Text.Trim(), cancellation, checkDriver: true);
            var matched = new List<LmGatewayKkt>();
            foreach (LmGatewayKkt expected in snapshot)
            {
                RequireUnblockedRegistration(expected.KktSerial, recheckingDkkt: true);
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
            foreach (var kkt in _wizardPending)
            {
                LmSetupEditor editor;
                if (!_wizardActiveEditors.TryGetValue(kkt.KktSerial, out editor))
                {
                    problem = "Повторно выберите ЛМ для ККТ " + kkt.KktSerial;
                    LmSetupEditor.ClearCredentials(credentials);
                    return false;
                }
                IDictionary<string, string> groupEndpoints;
                IDictionary<string, LmGatewayCredentials> groupCredentials;
                if (!editor.TryReadValues(out groupEndpoints, out groupCredentials, out problem))
                { LmSetupEditor.ClearCredentials(credentials); return false; }
                string key = KktLmStore.Key(kkt);
                endpoints.Add(key, groupEndpoints[kkt.KktInn]);
                credentials.Add(key, groupCredentials[kkt.KktInn]);
            }
            return endpoints.Count > 0;
        }

        private async Task ApplyWizardLmAsync()
        {
            RequireFreshEsmData();
            _wizardLmIssueSerial = null;
            bool automaticScope = WizardAutomatic;
            bool continuing = _automaticCancellation != null;
            IDictionary<string, string> endpoints;
            IDictionary<string, LmGatewayCredentials> credentials;
            string problem;
            if (!TryReadWizardValues(out endpoints, out credentials, out problem))
                throw new InvalidOperationException(problem ?? "Выберите зарегистрированную ККТ.");
            try
            {
                if (!continuing) _automaticCancellation = new CancellationTokenSource();
                _automaticStopButton.Enabled = true;
                IList<LmGatewayKkt> kkts = await ValidatePendingWizardTargetsAsync(_automaticCancellation.Token);
                ShowWizardStage(3, "Настройка ЛМ ЧЗ", "Проверяем состав и параметры установки.");
                var newModules = new HashSet<string>();
                foreach (var kkt in kkts)
                    if (_wizardActiveEditors[kkt.KktSerial].NewModule) newModules.Add(KktLmStore.Key(kkt));
                FullAutomaticLocalSetupOutcome outcome;
                try
                {
                    outcome = await _lmGatewayPage.RunFullAutomaticLocalSetupFromHostAsync(
                        kkts, _automaticCancellation.Token, endpoints, async delegate(CancellationToken token, IDictionary<string, string> moduleIds)
                        {
                            await ValidatePendingWizardTargetsAsync(token);
                            _lmGatewayPage.SaveKktTargets(kkts, endpoints, credentials, moduleIds);
                            ShowWizardStage(3, "Применяем настройки ЛМ ЧЗ", "Настраиваем подтверждённый набор ККТ.");
                        }, credentials, newModules, automaticScope);
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception error)
                {
                    ShowAutomaticSetupFailureIfEligible(automaticScope, kkts, error);
                    throw;
                }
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
                bool complete = outcome.Complete && !outcome.Cancelled && !_automaticCancellation.IsCancellationRequested &&
                    string.IsNullOrEmpty(registrationWarning);
                bool initializing = complete && outcome.EsmLocalModulePendingCount > 0;
                int readyCount = 0;
                foreach (string state in outcome.KktStates.Values) if (state == "ЛМ готов") readyCount++;
                string readiness = "ЛМ готовы для " + readyCount + " из " + kkts.Count + " касс. ";
                ShowWizardStage(complete ? 4 : 3,
                    outcome.Cancelled ? "Настройка остановлена" : initializing ? "Идёт инициализация ЛМ" :
                    complete ? "Настройка завершена" : "Настройка завершена не полностью",
                    !string.IsNullOrEmpty(registrationWarning) && outcome.Complete && !outcome.Cancelled
                        ? "Подтверждённые кассы настроены. Для проблемной ККТ нажмите «Разобраться»."
                        : initializing ? readiness + "Дождитесь завершения инициализации в обзоре касс."
                        : complete ? outcome.FmuApiMode ? "Инициализация ЛМ выполняется отдельно." : readiness + "Привязки подтверждены."
                        : (outcome.FmuApiMode ? "" : readiness) + "Проверьте строки с ошибками.", !complete);
                ShowAutomaticSetupResultIfEligible(automaticScope, kkts, outcome, registrationWarning);
            }
            catch
            {
                string serial = _lmGatewayPage.AutomaticIssueSerial;
                _wizardLmIssueSerial = serial;
                if (serial != null)
                {
                    foreach (DataGridViewRow row in _wizardLmGroups.Rows)
                        if (serial == row.Tag as string) _wizardLmGroups.CurrentCell = row.Cells[0];
                    SelectWizardRow(serial);
                }
                throw;
            }
            finally
            {
                LmSetupEditor.ClearCredentials(credentials);
                if (!continuing && _automaticCancellation != null) { _automaticCancellation.Dispose(); _automaticCancellation = null; }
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
            LmGatewayKkt selectedKkt = GetWizardSelectedKkt();
            bool confirmed = selectedKkt != null && selectedKkt.RegistrationConfirmed;
            bool hasPending = _wizardPending.Count > 0;
            bool editing = hasPending && _wizardLmEditing;
            bool pendingChanged = editing && !WizardTargetsCurrent(_wizardPending);
            bool showGroups = editing && !_busy;
            bool empty = _discoveredKktsGrid.Rows.Count == 0;
            bool showTable = showGroups || !empty;
            _wizardTableRow.SizeType = showTable ? SizeType.Percent : SizeType.Absolute;
            _wizardTableRow.Height = showTable ? 100 : 0;
            _wizardEmptySpaceRow.SizeType = showTable ? SizeType.Absolute : SizeType.Percent;
            _wizardEmptySpaceRow.Height = showTable ? 0 : 100;
            _wizardActions.FlowDirection = showTable ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
            _wizardEmptyState.Visible = !showTable && !_busy;
            _wizardEditorsPanel.Visible = showGroups;
            _wizardModeBar.Visible = !editing;
            _wizardModeBar.Enabled = !_busy;
            _wizardLmGroups.Visible = showGroups;
            _discoveredKktsGrid.Visible = !empty && !showGroups;
            if (showGroups) UpdateWizardGroupStatus();
            _wizardContext.Visible = !editing && confirmed;
            _wizardContext.Text = !confirmed ? string.Empty : "ККТ " + selectedKkt.KktSerial +
                " · ИНН " + selectedKkt.KktInn;
            _wizardEditorsPanel.Enabled = _discoveredKktsGrid.Enabled = !_busy;
            _wizardProgress.Visible = _busy;
            _bulkRegisterButton.Visible = !editing && !_busy;
            _bulkRegisterButton.Enabled = !_busy && !_esmDataStale;
            _wizardApply.Visible = editing && !_busy;
            _wizardDefer.Visible = editing && !_busy;
            _wizardApply.Text = "Настроить ЛМ для " + _wizardPending.Count + " ККТ";
            _wizardEditLm.Visible = !_busy && !editing && _wizardAutomaticPending.Count > 0;
            _wizardEditLm.Enabled = WizardTargetsCurrent(_wizardAutomaticPending);
            _wizardEditLm.Text = "Настроить ЛМ для зарегистрированных ККТ";
            DataGridViewRow row = _discoveredKktsGrid.CurrentRow;
            _wizardContinueSelected.Visible = !_busy && (editing ? _wizardRegistrationRecovery != null || _wizardLmGroups.CurrentRow != null :
                row != null && row.Tag is string);
            string result;
            bool configured = confirmed && _wizardKktResults.TryGetValue(selectedKkt.KktSerial, out result) &&
                WizardParametersApplied(result);
            _wizardContinueSelected.Text = !editing && configured ? "Открыть кассу" : "Разобраться";
            _wizardContinueSelected.AccessibleDescription = editing && _wizardRegistrationRecovery != null ?
                "Открыть ККТ " + _wizardRegistrationRecovery : string.Empty;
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
                : pendingChanged || (!editing && _wizardAutomaticPending.Count > 0 && !_wizardEditLm.Enabled)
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
            _manualStopButton.Enabled = false;
            if (WizardManual)
            {
                SetGuidedNotice("Останавливаем. Дождитесь завершения текущей операции.");
                return;
            }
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
            if (WizardManual)
            {
                SetGuidedNotice(cancelled ? "Операция остановлена. Выполненные действия сохранены." : message);
                return;
            }
            string detail = cancelled ? "Уже выполненные действия сохранены. Регистрация не откатывается." : message;
            if (WizardAutomatic && _wizardLmEditing && !string.IsNullOrEmpty(_wizardRegistrationWarning))
                detail = _wizardRegistrationWarning + "\r\n\r\n" + detail;
            SetWizardResult(detail, true);
            if (!cancelled && _workspaceTabs.SelectedTab != _automationTab)
                MessageBox.Show(this, message, "Не удалось завершить операцию",
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
            ShowWizardStage(_wizardPending.Count > 0 ? 3 : _discoveredKktsGrid.Rows.Count > 0 ? 2 : 1,
                cancelled ? "Настройка остановлена" : "Не удалось завершить операцию",
                cancelled ? "Можно продолжить после проверки текущего состояния." : message, !cancelled);
            UpdateWizardActions();
        }

        internal void ShowAutomaticSetupResultIfEligible(bool automaticScope,
            IList<LmGatewayKkt> kkts, FullAutomaticLocalSetupOutcome outcome, string registrationWarning)
        {
            if (automaticScope && !outcome.Cancelled &&
                (_automaticCancellation == null || !_automaticCancellation.IsCancellationRequested) &&
                !_closeAfterOperation && !IsDisposed && !Disposing)
            {
                SupportDevelopmentDialog.ShowResult(this,
                    FormatAutomaticSetupResultSummary(kkts, outcome, registrationWarning));
            }
        }

        internal void ShowAutomaticSetupFailureIfEligible(bool automaticScope,
            IList<LmGatewayKkt> kkts, Exception error)
        {
            if (error == null || error is OperationCanceledException) return;
            try
            {
                ShowAutomaticSetupResultIfEligible(automaticScope, kkts,
                    BuildAutomaticSetupFailureOutcome(kkts, error.Message), "Не удалось выполнить автоматическую настройку.");
            }
            catch (Exception displayError)
            {
                AppendDetailToFile("Не удалось показать итог ошибки автоматической настройки:\r\n" + displayError + "\r\n\r\n");
            }
        }

        internal static string FormatAutomaticSetupFailureSummary(IList<LmGatewayKkt> kkts, string errorMessage)
        {
            return FormatAutomaticSetupResultSummary(kkts,
                BuildAutomaticSetupFailureOutcome(kkts, errorMessage), "Не удалось выполнить автоматическую настройку.");
        }

        private static FullAutomaticLocalSetupOutcome BuildAutomaticSetupFailureOutcome(
            IList<LmGatewayKkt> kkts, string errorMessage)
        {
            string message = SensitiveDataMasker.Mask(errorMessage ?? string.Empty)
                .Replace("\r", " ").Replace("\n", " ").Trim();
            if (message.Length == 0) message = "неизвестная ошибка";
            var outcome = new FullAutomaticLocalSetupOutcome
            {
                Complete = false,
                IncompleteReason = "ошибка запуска настройки ЛМ ЧЗ"
            };
            string state = "Ошибка запуска настройки ЛМ ЧЗ: " + message;
            if (kkts != null)
                foreach (LmGatewayKkt kkt in kkts)
                    if (kkt != null && !string.IsNullOrEmpty(kkt.KktSerial))
                        outcome.KktStates[kkt.KktSerial] = state;
            return outcome;
        }

        internal static string FormatAutomaticSetupResultSummary(IList<LmGatewayKkt> kkts,
            FullAutomaticLocalSetupOutcome outcome, string registrationWarning)
        {
            var summary = new System.Text.StringBuilder();
            int count = kkts == null ? 0 : kkts.Count;
            summary.AppendLine("Зарегистрировано касс: " + count + ".");
            if (!string.IsNullOrEmpty(registrationWarning))
                summary.AppendLine(registrationWarning.TrimEnd());
            if (outcome == null) return summary.ToString().TrimEnd();
            string outcomeSummary = outcome.FormatSummary();
            if (!string.IsNullOrWhiteSpace(outcomeSummary))
                summary.AppendLine(outcomeSummary.TrimEnd());
            if (!outcome.FmuApiMode)
            {
                int readyCount = 0;
                if (kkts != null)
                    foreach (LmGatewayKkt kkt in kkts)
                    {
                        string state;
                        if (kkt != null && outcome.KktStates.TryGetValue(kkt.KktSerial, out state) &&
                            state == "ЛМ готов") readyCount++;
                    }
                string readiness = "ЛМ готовы для " + readyCount + " из " + count + " касс.";
                if (!outcome.Complete) readiness += " Настройка завершена не полностью.";
                if (outcome.EsmLocalModulePendingCount > 0) readiness += " Идёт инициализация.";
                summary.AppendLine(readiness);
            }
            summary.AppendLine("Итог по ККТ:");
            if (kkts != null)
                foreach (LmGatewayKkt kkt in kkts)
                {
                    if (kkt == null) continue;
                    string state;
                    if (!outcome.KktStates.TryGetValue(kkt.KktSerial, out state) ||
                        string.IsNullOrWhiteSpace(state)) state = "Требуется внимание";
                    summary.AppendLine("ККТ " + kkt.KktSerial + " · " + state);
                }
            return summary.ToString().TrimEnd();
        }

        private void OpenWizardResultCash()
        {
            DataGridViewRow row = _discoveredKktsGrid.CurrentRow;
            string serial = _wizardLmEditing ? _wizardRegistrationRecovery ??
                (_wizardLmGroups.CurrentRow == null ? null : _wizardLmGroups.CurrentRow.Tag as string)
                : row == null ? null : row.Tag as string;
            if (_busy || string.IsNullOrEmpty(serial)) return;
            LmGatewayKkt kkt;
            _wizardKnownKkts.TryGetValue(serial, out kkt);
            int step = _lmGatewayPage.GetGuidedRecoveryStep(serial);
            string result;
            if (ManualRegistrationBlock(serial) != null) step = 1;
            else if (kkt == null || !kkt.RegistrationConfirmed) step = 2;
            else if (step < 3 || step > 6)
                step = _wizardKktResults.TryGetValue(serial, out result) && WizardParametersApplied(result) ? 6 : 3;
            OpenGuidedCash(serial, step);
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
            return state == "ЛМ готов" || state == "Идёт инициализация" || state == "Инициализация началась" || state == "Параметры применены" || state == "ЛМ подготовлен; контроллеры пропущены" ||
                state == "Адрес готового ЛМ учтён; контроллеры пропущены";
        }

        private void RememberWizardKkt(LmGatewayKkt kkt)
        {
            LmGatewayKkt previous;
            if (_wizardKnownKkts.TryGetValue(kkt.KktSerial, out previous) &&
                (previous.InstanceId != kkt.InstanceId || previous.FnSerial != kkt.FnSerial || previous.KktInn != kkt.KktInn))
                _wizardKktResults.Remove(kkt.KktSerial);
            _wizardKnownKkts[kkt.KktSerial] = CopyWizardKkt(kkt);
            _lmGatewayPage.RememberConfirmedKkt(kkt);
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
            _guidedInstances.Remove(serial);
            _guidedUnconfirmedDrafts.Remove(serial);
            _guidedPreviousSteps.Remove(serial);
            if (_manualSelectedSerial == serial) LoadGuidedCash(null, 1);
            RefreshGuidedCashChoices();
            UpdateWizardActions();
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
                if (_journalWindow != null) _journalWindow.Dispose();
                else _logTextBox.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
