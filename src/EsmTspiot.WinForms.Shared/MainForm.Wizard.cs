using System;
using System.Collections.Generic;
using System.Drawing;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Button = EsmTspiot.WinForms.Shared.OperatorButton;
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
        private string _wizardResult = string.Empty;
        private readonly Button _wizardApply = new Button();
        private readonly Button _wizardDefer = new Button();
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
        private KktCandidateScan _wizardVcomRetry;
        private string _wizardPendingDestination = string.Empty;
        private string _wizardDestination = string.Empty;
        private string _wizardRegistrationWarning = string.Empty;
        private string _wizardExclusions = string.Empty;
        private int? _wizardFound;
        private int _wizardUnidentified;
        private bool _wizardWaiting;
        private bool _wizardWaitStopped;
        private bool _wizardFailurePresented;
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
                if (!_wizardLmEditing)
                    ShowWizardStage(1, _fmuApiCheckBox.Checked ? "Подготовка для FMU-API" : "Настройка всех подключённых касс",
                        _fmuApiCheckBox.Checked ? "Подготовим ККТ и ЛМ. Пропустим контроллеры и привязку к ЕСМ. FMU-API настройте отдельно."
                            : "Для установки выберите MSI. Программа зарегистрирует кассы, настроит ЛМ и проверит привязку.");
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
                using (var dialog = _lmGatewayPage.BuildOverviewTextDialog("Итог настройки", "wizard-result", _wizardResult))
                    dialog.ShowDialog(this);
            };
            ConfigureButton(_configureFrontolButton, "Настроить Frontol…", ConfigureFrontolAsync);
            _configureFrontolButton.Tag = "ConfigureFrontol";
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
                _configureFrontolButton, _wizardRefreshEsm, _automaticStopButton })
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
            _wizardWaitStopped = false;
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
            _wizardVcomRetry = null;
            ResetWizardRun();
            _wizardRegistrationRecovery = null;
            _wizardKnownKkts.Clear();
            _lmGatewayPage.InvalidateDestination();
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
                if (!automatic) SetWizardResult(null);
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
                {
                    string selected = WizardGridSerial();
                    foreach (DataGridViewRow row in _wizardLmGroups.Rows)
                        if ((string)row.Tag == selected) { _wizardLmGroups.CurrentCell = row.Cells[0]; break; }
                    if (_wizardLmGroups.CurrentCell == null) _wizardLmGroups.CurrentCell = _wizardLmGroups.Rows[0].Cells[0];
                }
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
                _baseUrlTextBox.Text.Trim(), cancellation, checkDriver: _wizardVcomRetry == null);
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

        private HashSet<string> CountWizardDiscovery(KktCandidateScan scan, IList<LmGatewayKkt> candidates,
            IList<BulkKktRegistrationResult> results)
        {
            var serials = new HashSet<string>(StringComparer.Ordinal);
            foreach (var kkt in candidates) serials.Add(kkt.KktSerial.Trim());
            foreach (var kkt in scan.Registered)
                if (!string.IsNullOrWhiteSpace(kkt.KktSerial)) serials.Add(kkt.KktSerial.Trim());
            int unnamed = 0, invalid = 0;
            foreach (var device in scan.Discovery.ObservedDevices)
                if (string.IsNullOrWhiteSpace(device.KktSerial)) unnamed++;
                else serials.Add(device.KktSerial.Trim());
            foreach (var item in results)
                if (string.IsNullOrWhiteSpace(item.KktSerial)) invalid++;
                else serials.Add(item.KktSerial.Trim());
            // Unidentified records may occur in both lists. They are not confirmed distinct cash registers.
            _wizardUnidentified = Math.Max(unnamed, invalid);
            _wizardFound = serials.Count;
            return serials;
        }

        private string WizardExclusions(int admitted, IList<BulkKktRegistrationResult> results, string unconfirmed)
        {
            var reasons = new System.Text.StringBuilder();
            foreach (var item in results)
                if (item.Status != BulkKktRegistrationStatus.Registered &&
                    item.Status != BulkKktRegistrationStatus.AlreadyExists &&
                    item.Status != BulkKktRegistrationStatus.RecoveredRegistration)
                    reasons.AppendLine(SensitiveDataMasker.Mask(item.FormatLogLine()));
            if (!string.IsNullOrEmpty(unconfirmed)) reasons.AppendLine(unconfirmed);
            if (_wizardUnidentified > 0) reasons.AppendLine("Записей без серийного номера: " + _wizardUnidentified + ".");
            if (reasons.Length == 0 && admitted == _wizardFound && admitted > 0) return string.Empty;
            return ("Подтверждено регистраций: " + admitted + " из " + _wizardFound +
                ". Исключено: " + (_wizardFound - admitted) + ".\r\n" + reasons).TrimEnd();
        }

        private static string DescribeWizardVcomMismatch(SequentialKktDiscovery scan)
        {
            return scan.VisibleAtFinalCheck.HasValue
                ? "Состав не совпал. В списке ДККТ: " + scan.VisibleAtFinalCheck + ", ожидалось: " + scan.Targets.Count + "."
                : "Состав ККТ по ДККТ не подтверждён.";
        }

        private async Task RecheckWizardVcomAsync()
        {
            var scan = _wizardVcomRetry;
            if (scan != _manualScan || _wizardPendingDestination != WizardDestination())
                throw new InvalidOperationException("Состав касс или адрес ЕСМ изменился. Повторите автоматический поиск.");
            _automaticCancellation = new CancellationTokenSource();
            _automaticStopButton.Enabled = true;
            try
            {
                var token = _automaticCancellation.Token;
                ShowWizardStage(2, "Проверка VCOM", "Проверяем подключения без записи настроек.");
                bool visible = await scan.Coordinator.VerifyAllAsync(_baseUrlTextBox.Text.Trim(), scan.Sequential,
                    HandleBulkProgress, token, async delegate { await ValidatePendingWizardTargetsAsync(token); },
                    _lmGatewayPage.KeepKktConnected);
                if (!visible)
                    throw new InvalidOperationException(DescribeWizardVcomMismatch(scan.Sequential) + " Повторите проверку VCOM.");
                _wizardVcomRetry = null;
                _wizardRegistrationWarning = _wizardExclusions;
                string verified = "Подключения VCOM подтверждены. К настройке ЛМ допущено ККТ: " +
                    _wizardPending.Count + ". Проверьте список касс и назначения.";
                _automationStatusLabel.Text = "Подключения проверены";
                SetWizardResult((verified + "\r\n" + _wizardExclusions).TrimEnd());
                ShowWizardStage(3, "Подключения проверены", verified);
            }
            finally
            {
                _automaticStopButton.Enabled = false;
                _automaticCancellation.Dispose();
                _automaticCancellation = null;
            }
        }

        private async Task ApplyWizardLmAsync()
        {
            RequireFreshEsmData();
            if (_wizardVcomRetry != null)
            {
                await RecheckWizardVcomAsync();
                return;
            }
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
                _wizardWaitStopped = false;
                if (automaticScope)
                {
                    SetWizardResult(_wizardRegistrationWarning);
                    foreach (var kkt in _wizardPending)
                    {
                        _wizardKktResults.Remove(kkt.KktSerial);
                        SetWizardLmRowStatus(kkt.KktSerial, "Не проверялся");
                    }
                }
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
                    if (IsDisposed || Disposing || _lmGatewayPage.IsDisposed) throw;
                    ShowAutomaticSetupFailureIfEligible(automaticScope, kkts, error);
                    throw;
                }
                if (IsDisposed || Disposing || _lmGatewayPage.IsDisposed) return;
                if (outcome.InstallerDeferred)
                {
                    foreach (var kkt in kkts) SetWizardLmRowStatus(kkt.KktSerial, "Установка ЛМ отложена");
                    ShowWizardStage(3, "Установка ЛМ ЧЗ отложена", "Регистрация сохранена. Можно продолжить настройку.");
                    return;
                }
                string registrationWarning = automaticScope ? _wizardRegistrationWarning : string.Empty;
                PresentWizardOutcome(kkts, outcome, registrationWarning, automaticScope);
                _wizardLmEditing = false;
                ClearWizardLmDrafts();
                bool complete = outcome.Complete && !outcome.Cancelled && !_automaticCancellation.IsCancellationRequested &&
                    string.IsNullOrEmpty(registrationWarning);
                bool initializing = complete && outcome.EsmLocalModulePendingCount > 0;
                int readyCount = 0;
                foreach (string state in outcome.KktStates.Values) if (state == "ЛМ готов") readyCount++;
                string readiness = "ЛМ готовы для " + readyCount + " из " + (automaticScope ? _wizardFound ?? kkts.Count : kkts.Count) + " касс. ";
                ShowWizardStage(complete ? 4 : 3,
                    outcome.Cancelled ? "Настройка остановлена" : initializing ? "Идёт инициализация ЛМ" :
                    complete ? outcome.FmuApiMode ? "Подготовка для FMU-API завершена" : "Настройка завершена" : "Настройка завершена не полностью",
                    outcome.Cancelled ? "Подтверждённые действия сохранены. Сверьте результат перед продолжением."
                    : outcome.FmuApiMode ? "Контроллеры и привязка пропущены. FMU-API и инициализация ЛМ — отдельно."
                    : !string.IsNullOrEmpty(registrationWarning) && !outcome.Cancelled
                        ? readiness + "Исключённые кассы и причины — в результате."
                        : initializing ? readiness + "Дождитесь завершения инициализации в обзоре касс."
                    : complete ? readiness + "Привязки подтверждены."
                    : readiness + "Проверьте строки с ошибками.", !complete);
                ShowAutomaticSetupResultIfEligible(automaticScope, kkts, outcome, registrationWarning);
            }
            catch
            {
                if (IsDisposed || Disposing || _lmGatewayPage.IsDisposed) throw;
                _wizardLmIssueSerial = _wizardFailurePresented ? _lmGatewayPage.AutomaticIssueSerial : null;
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

        private void ResetWizardRun()
        {
            _wizardKktResults.Clear();
            _wizardFound = null;
            _wizardUnidentified = 0;
            _wizardFailurePresented = _wizardWaitStopped = false;
            _wizardExclusions = _wizardRegistrationWarning = string.Empty;
            foreach (DataGridViewRow row in _discoveredKktsGrid.Rows)
            {
                var cell = row.Cells["ЛМ ЧЗ"];
                cell.Tag = null;
                cell.ToolTipText = string.Empty;
                cell.Value = "Не проверялся";
            }
        }

        private void UpdateAutomaticWait(bool waiting, FullAutomaticLocalSetupOutcome stopped)
        {
            if (IsDisposed || Disposing || !_mainOperationRunning || !WizardAutomatic) return;
            _wizardWaiting = waiting;
            _automaticStopButton.Text = waiting ? "Остановить ожидание" : "Остановить";
            if (waiting)
                ShowWizardStage(3, "Проверяем готовность ЛМ", "Остановка ожидания не отменяет отправленный запрос в ЕСМ.");
            if (stopped == null) return;
            _wizardWaitStopped = true;
            PresentWizardOutcome(_wizardPending, stopped, _wizardRegistrationWarning, true);
            AppendLog(_wizardResult + "\r\n\r\n");
        }

        private void PresentWizardOutcome(IList<LmGatewayKkt> kkts, FullAutomaticLocalSetupOutcome outcome,
            string warning, bool automatic)
        {
            SetWizardResult(FormatAutomaticSetupResultSummary(kkts, outcome, warning,
                automatic ? _wizardFound : null, automatic ? _wizardUnidentified : 0));
            foreach (var kkt in kkts)
            {
                string state;
                if (!outcome.KktStates.TryGetValue(kkt.KktSerial, out state)) state = "Результат не получен";
                _wizardKktResults[kkt.KktSerial] = state;
                SetManualRowStatus(kkt.KktSerial, "Зарегистрирована");
                SetWizardProgressRow(kkt.KktSerial, state, null, outcome);
            }
        }

        private void FormatWizardCell(object sender, DataGridViewCellFormattingEventArgs e)
        {
            if (e.RowIndex < 0 || e.ColumnIndex < 0) return;
            string column = _discoveredKktsGrid.Columns[e.ColumnIndex].Name;
            if (column == "ЛМ ЧЗ")
            {
                var cell = _discoveredKktsGrid.Rows[e.RowIndex].Cells[e.ColumnIndex];
                if (cell.Tag is string) e.Value = cell.Tag;
            }
            else if (column == "Состояние")
            {
                string text = Convert.ToString(e.Value);
                if (text == "Результат записи неизвестен") e.Value = "Исход записи\nнеизвестен";
                else if (text == "Итоговая регистрация не подтверждена" || text == "Регистрация не подтверждена")
                    e.Value = "Не подтверждена";
                else if (text.Length > 28 || text.Contains("\n")) e.Value = "Проверьте\nрегистрацию";
            }
        }

        private static string ShortWizardState(string state)
        {
            if (state.StartsWith("Адрес ЛМ учтён", StringComparison.Ordinal)) return "Адрес ЛМ учтён";
            if (state.StartsWith("ЛМ подготовлен", StringComparison.Ordinal)) return "ЛМ подготовлен";
            if (state.Contains("перезагруз")) return "Нужна перезагрузка";
            if (state.Contains("Исход запроса неизвестен") || state.Contains("Ответ ЕСМ не получен")) return "Нет ответа ЕСМ";
            if (state.Contains("Готовность не подтверждена")) return "Ожидание остановлено";
            if (state.StartsWith("За 3 минуты", StringComparison.Ordinal)) return "Готовность не подтверждена";
            if (state == "Настройка ЛМ не запускалась") return "Исключена из настройки";
            if (state == "Контроллеры не настраивались") return "Нет настройки контроллера";
            if (state == "Применение привязки не подтверждено") return "Привязка не подтверждена";
            if (state.StartsWith("Контроллер настроен;", StringComparison.Ordinal)) return "Нет привязки";
            if (state.StartsWith("ЛМ установлен;", StringComparison.Ordinal)) return "ЛМ установлен";
            return state.Length <= 26 && !state.Contains("\n") ? state : "Требуется внимание";
        }

        private static string WizardNextAction(string state, FullAutomaticLocalSetupOutcome outcome, string serial)
        {
            if (state == "ЛМ готов") return "Проверьте связь с ЧЗ";
            if (state == "Идёт инициализация" || state == "Инициализация началась" || state == "Параметры применены" ||
                state.Contains("Готовность не подтверждена") || state.Contains("Ответ ЕСМ не получен"))
                return "Проверьте ЛМ в обзоре касс";
            if (state.Contains("перезагруз")) return "После перезапуска проверьте ЛМ";
            if (state.StartsWith("ЛМ установлен;", StringComparison.Ordinal) || state == "Контроллеры не настраивались")
                return "Проверьте контроллер";
            if (state == "Результат не получен") return "Проверьте состояние в обзоре";
            if (state == "Настройка заблокирована" || state == "Настройка ЛМ не запускалась") return "Проверьте регистрацию";
            if (outcome != null)
            {
                if (outcome.FmuApiMode && WizardParametersApplied(state)) return "Настройте FMU-API отдельно";
                int step;
                if (outcome.RecoverySteps.TryGetValue(serial, out step))
                    return step == 4 ? "Проверьте контроллер" : step == 5 ? "Проверьте привязку к ЕСМ" :
                        step == 6 ? "Повторите диагностику ЛМ" : "Проверьте размещение ЛМ";
            }
            return "Проверьте итог настройки";
        }

        private void SetWizardLmRowStatus(string serial, string status)
        {
            SetWizardProgressRow(serial, status, null, null);
        }

        private void SetWizardProgressRow(string serial, string phase, string next, FullAutomaticLocalSetupOutcome outcome)
        {
            foreach (DataGridViewRow row in _discoveredKktsGrid.Rows)
            {
                if ((string)row.Tag != serial) continue;
                var cell = row.Cells["ЛМ ЧЗ"];
                bool idle = phase == "Не проверялся";
                string action = next ?? WizardNextAction(phase, outcome, serial);
                string shortPhase = next == null ? ShortWizardState(phase) :
                    phase.Length > 28 ? phase.Substring(0, 27) + "…" : phase;
                string previous = cell.Tag as string;
                string time = Equals(cell.Value, phase) && previous != null && previous.Length >= 8 && previous[2] == ':'
                    ? previous.Substring(0, 8) : DateTime.Now.ToString("HH:mm:ss");
                cell.Tag = idle ? null : time + " · " + shortPhase + "\n" + action;
                cell.ToolTipText = idle ? string.Empty : time + " · " + phase + "\r\n" + action;
                cell.Value = phase;
                _discoveredKktsGrid.InvalidateCell(cell);
                break;
            }
        }

        private void UpdateWizardActions()
        {
            if (!_wizardBuilt || _updatingWizard || IsDisposed || Disposing) return;
            LmGatewayKkt selectedKkt = GetWizardSelectedKkt();
            bool confirmed = selectedKkt != null && selectedKkt.RegistrationConfirmed;
            bool hasPending = _wizardPending.Count > 0;
            bool editing = hasPending && _wizardLmEditing;
            bool pendingChanged = editing && !WizardTargetsCurrent(_wizardPending);
            bool showGroups = editing && !_busy && !_wizardWaitStopped;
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
            string gridSerial = WizardGridSerial();
            _wizardContext.Visible = !showGroups && gridSerial != null && !_busy;
            _wizardContext.Text = gridSerial == null ? string.Empty : "ККТ " + gridSerial +
                (confirmed ? " · ИНН " + selectedKkt.KktInn : " · Проверьте регистрацию");
            _wizardEditorsPanel.Enabled = !_busy;
            _wizardProgress.Visible = _busy;
            _bulkRegisterButton.Visible = !editing && !_busy;
            _bulkRegisterButton.Enabled = !_busy && !_esmDataStale;
            _wizardApply.Visible = editing && !_busy;
            _wizardDefer.Visible = editing && !_busy;
            bool recheck = _wizardVcomRetry != null;
            _wizardApply.Text = recheck ? "Повторить проверку VCOM" : "Настроить ЛМ для " + _wizardPending.Count + " ККТ";
            _wizardEditLm.Visible = !_busy && !showGroups && _wizardAutomaticPending.Count > 0;
            _wizardEditLm.Enabled = WizardTargetsCurrent(_wizardAutomaticPending);
            _wizardEditLm.Text = _wizardWaitStopped ? "Изменить выбор ЛМ" :
                recheck ? "Вернуться к проверке VCOM" : "Выбрать ЛМ для " + _wizardAutomaticPending.Count + " ККТ";
            string commandSerial = WizardCommandSerial();
            _wizardContinueSelected.Visible = !_busy && !string.IsNullOrEmpty(commandSerial);
            string result;
            bool configured = confirmed && _wizardKktResults.TryGetValue(selectedKkt.KktSerial, out result) &&
                WizardParametersApplied(result);
            _wizardContinueSelected.Text = showGroups && _wizardRegistrationRecovery != null ?
                "Разобраться · " + commandSerial : !showGroups && configured ? "Открыть кассу" : "Разобраться";
            _wizardContinueSelected.AccessibleDescription = "Открыть ККТ " + commandSerial;
            IDictionary<string, string> endpoints;
            IDictionary<string, LmGatewayCredentials> credentials;
            string problem;
            if (editing && !_busy)
            {
                bool valid = TryReadWizardValues(out endpoints, out credentials, out problem);
                LmSetupEditor.ClearCredentials(credentials);
                _wizardApply.Enabled = !_busy && !_esmDataStale && !pendingChanged && (recheck || valid);
                if (!recheck && !valid && !string.IsNullOrEmpty(problem))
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
            _showWizardDetails.Visible = !_busy && _wizardResult.Length > 0;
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
            bool waiting = _wizardWaiting;
            if (_automaticCancellation != null) _automaticCancellation.Cancel();
            _lmGatewayPage.RequestCancellation();
            _automaticStopButton.Enabled = false;
            _manualStopButton.Enabled = false;
            if (WizardManual)
            {
                SetGuidedNotice("Останавливаем. Дождитесь завершения текущей операции.");
                return;
            }
            if (_wizardWaitStopped) return;
            _wizardHeading.Text = waiting ? "Останавливаем ожидание…" : "Останавливаем…";
            _wizardMessage.Text = waiting ? "Отправленный запрос не отменяется. Проверьте ЛМ в обзоре касс."
                : "Дождитесь безопасного завершения текущей операции. Выполненные действия сохраняются.";
        }

        private void SetWizardResult(string details)
        {
            _wizardResult = details ?? string.Empty;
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
            if (cancelled && _wizardWaitStopped)
            {
                ShowWizardStage(3, "Ожидание остановлено", "Отправленный запрос не отменён. Проверьте ЛМ в обзоре касс.", true);
                UpdateWizardActions();
                return;
            }
            if (WizardAutomatic && !string.IsNullOrEmpty(_wizardRegistrationWarning))
                detail = _wizardRegistrationWarning + "\r\n\r\n" + detail;
            if (!_wizardFailurePresented) SetWizardResult(detail);
            _wizardFailurePresented = false;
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
                    FormatAutomaticSetupResultSummary(kkts, outcome, registrationWarning, _wizardFound, _wizardUnidentified));
            }
        }

        internal void ShowAutomaticSetupFailureIfEligible(bool automaticScope,
            IList<LmGatewayKkt> kkts, Exception error)
        {
            if (!automaticScope || error == null || error is OperationCanceledException) return;
            try
            {
                var outcome = BuildAutomaticSetupFailureOutcome(kkts, error.Message,
                    _lmGatewayPage.FmuApiMode, _lmGatewayPage.AutomaticIssueSerial);
                string warning = ("Не удалось выполнить автоматическую настройку.\r\n" + _wizardRegistrationWarning).TrimEnd();
                PresentWizardOutcome(kkts, outcome, warning, true);
                _wizardFailurePresented = true;
                ShowAutomaticSetupResultIfEligible(true, kkts, outcome, warning);
            }
            catch (Exception displayError)
            {
                AppendDetailToFile("Не удалось показать итог ошибки автоматической настройки:\r\n" + displayError + "\r\n\r\n");
            }
        }

        internal static string FormatAutomaticSetupFailureSummary(IList<LmGatewayKkt> kkts, string errorMessage,
            bool fmu = false, string serial = null)
        {
            return FormatAutomaticSetupResultSummary(kkts,
                BuildAutomaticSetupFailureOutcome(kkts, errorMessage, fmu, serial), "Не удалось выполнить автоматическую настройку.");
        }

        private static FullAutomaticLocalSetupOutcome BuildAutomaticSetupFailureOutcome(
            IList<LmGatewayKkt> kkts, string errorMessage, bool fmu, string serial)
        {
            string message = SensitiveDataMasker.Mask(errorMessage ?? string.Empty).Trim();
            if (message.Length == 0) message = "неизвестная ошибка";
            var outcome = new FullAutomaticLocalSetupOutcome { FmuApiMode = fmu };
            bool specific = false;
            if (kkts != null)
                foreach (var kkt in kkts)
                    if (kkt != null && !string.IsNullOrEmpty(kkt.KktSerial))
                    {
                        if (kkt.KktSerial == serial) specific = true;
                        outcome.KktStates[kkt.KktSerial] = kkt.KktSerial == serial
                            ? "Ошибка настройки ЛМ ЧЗ: " + message : "Результат не получен";
                    }
            if (!specific) outcome.IncompleteReason = message;
            return outcome;
        }

        internal static string FormatAutomaticSetupResultSummary(IList<LmGatewayKkt> kkts,
            FullAutomaticLocalSetupOutcome outcome, string registrationWarning, int? found = null, int unidentified = 0)
        {
            var summary = new System.Text.StringBuilder();
            int count = kkts == null ? 0 : kkts.Count;
            int total = found ?? count;
            bool issues = outcome == null || !outcome.Complete || !string.IsNullOrEmpty(registrationWarning) ||
                total != count || unidentified > 0;
            if (outcome != null && outcome.Cancelled) summary.AppendLine("Операция остановлена.");
            else if (issues) summary.AppendLine("Настройка завершена не полностью.");
            else if (outcome.FmuApiMode) summary.AppendLine("Подготовка для FMU-API завершена.");
            else if (outcome.EsmLocalModulePendingCount > 0) summary.AppendLine("Идёт инициализация.");
            else summary.AppendLine("Настройка завершена.");
            summary.AppendLine("Найдено ККТ: " + total + ". Подтверждено: " + count + ". Исключено: " + (total - count) + ".");
            if (unidentified > 0) summary.AppendLine("Дополнительно без серийного номера: " + unidentified + ".");
            if (outcome == null) return (summary.ToString() + registrationWarning).TrimEnd();
            var problems = new System.Text.StringBuilder();
            var completed = new System.Text.StringBuilder();
            int ready = 0;
            if (kkts != null)
                foreach (var kkt in kkts)
                {
                    if (kkt == null) continue;
                    string state;
                    if (!outcome.KktStates.TryGetValue(kkt.KktSerial, out state) ||
                        string.IsNullOrWhiteSpace(state)) state = "Результат не получен";
                    if (state == "ЛМ готов") ready++;
                    var list = WizardParametersApplied(state) ? completed : problems;
                    list.AppendLine("ККТ " + kkt.KktSerial + " · " + state);
                    list.AppendLine(WizardNextAction(state, outcome, kkt.KktSerial) + ".");
                }
            if (!outcome.FmuApiMode)
                summary.AppendLine("ЛМ готовы для " + ready + " из " + total + " касс.");
            else
                summary.AppendLine("Готовность ЛМ не проверялась. Настройте FMU-API и инициализацию ЛМ отдельно.");
            if (issues || problems.Length > 0)
            {
                summary.AppendLine().AppendLine("Проблемы и дальнейшие действия");
                if (!string.IsNullOrEmpty(registrationWarning)) summary.AppendLine(registrationWarning.TrimEnd());
                if (outcome.WaitStopped) summary.AppendLine("Остановка ожидания не отменяет отправленный запрос.");
                if (!string.IsNullOrEmpty(outcome.IncompleteReason) && outcome.Controllers == null &&
                    outcome.LocalModuleLines.Count == 0 && outcome.EsmLines.Count == 0)
                    summary.AppendLine(outcome.IncompleteReason);
                summary.Append(problems);
            }
            if (completed.Length > 0) summary.AppendLine().AppendLine("Итог по ККТ").Append(completed);
            if (outcome.LocalModuleLines.Count > 0 || outcome.EsmLines.Count > 0 || outcome.Controllers != null)
                summary.AppendLine().AppendLine(outcome.FormatSummary().TrimEnd());
            return SensitiveDataMasker.Mask(summary.ToString().TrimEnd());
        }

        private string WizardGridSerial()
        {
            var row = _discoveredKktsGrid.CurrentRow;
            return row == null ? null : row.Tag as string;
        }

        private string WizardCommandSerial()
        {
            return _wizardLmEditing && !_wizardWaitStopped ? _wizardRegistrationRecovery ??
                (_wizardLmGroups.CurrentRow == null ? null : _wizardLmGroups.CurrentRow.Tag as string)
                : WizardGridSerial();
        }

        private void OpenWizardResultCash()
        {
            string serial = WizardCommandSerial();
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

        private void RevealWizardSelection()
        {
            if (IsDisposed || Disposing || _busy || !WizardAutomatic) return;
            var grid = _wizardLmGroups.Visible ? _wizardLmGroups : _discoveredKktsGrid;
            var row = grid.CurrentRow;
            if (!grid.Visible || row == null || !row.Visible) return;
            int visible = grid.DisplayedRowCount(false);
            if (visible < 1) return;
            if (row.Index < grid.FirstDisplayedScrollingRowIndex) grid.FirstDisplayedScrollingRowIndex = row.Index;
            else if (row.Index >= grid.FirstDisplayedScrollingRowIndex + visible)
                grid.FirstDisplayedScrollingRowIndex = Math.Max(0, row.Index - visible + 1);
        }

        private void SelectWizardRow(string serial)
        {
            foreach (DataGridViewRow row in _discoveredKktsGrid.Rows)
                if ((string)row.Tag == serial) { _discoveredKktsGrid.CurrentCell = row.Cells[0]; break; }
        }

        private LmGatewayKkt GetWizardSelectedKkt()
        {
            string serial = WizardGridSerial();
            LmGatewayKkt kkt;
            return serial != null && _wizardKnownKkts.TryGetValue(serial, out kkt) ? kkt : null;
        }

        private static bool WizardParametersApplied(string state)
        {
            return state == "ЛМ готов" || state == "Идёт инициализация" || state == "Инициализация началась" || state == "Параметры применены" || state == "ЛМ подготовлен; контроллеры пропущены" ||
                state == "Адрес ЛМ учтён; контроллеры пропущены";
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
            _wizardFound = null;
            _wizardUnidentified = 0;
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
