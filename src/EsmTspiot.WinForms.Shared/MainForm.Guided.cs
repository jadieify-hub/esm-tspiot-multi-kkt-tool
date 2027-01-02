using System;
using System.Collections.Generic;
using System.Drawing;
using System.Threading.Tasks;
using System.Windows.Forms;
using Button = EsmTspiot.WinForms.Shared.OperatorButton;
using EsmTspiot.Shared.Models;
using EsmTspiot.Shared.Services;
using EsmTspiot.Shared.Validation;

[assembly: System.Runtime.CompilerServices.InternalsVisibleTo("MultiKKT.WinFormsChecks")]

namespace EsmTspiot.WinForms.Shared
{
    public sealed partial class MainForm
    {
        private readonly AntdUI.Segmented _overviewMode = new OperatorSegments();
        private Control _guidedModulesOverview;
        private readonly ComboBox _guidedCash = new ComboBox { Name = "guided-cash", DropDownStyle = ComboBoxStyle.DropDownList };
        private readonly Label _guidedInventory = new Label { Name = "guided-esm-status" };
        private readonly Label _guidedSource = new Label();
        private readonly Label _guidedRegistration = new Label();
        private readonly Label _guidedNotice = new Label { Name = "guided-notice" };
        private readonly Button _guidedNext = new Button();
        private readonly Button _guidedRefresh = new Button();
        private readonly Button _guidedFrontol = new Button();
        private readonly Button _guidedManualEntry = new Button();
        private readonly CheckBox _guidedFmuMode = new CheckBox();
        private readonly GuidedStepStrip _guidedSteps = new GuidedStepStrip();
        private readonly Control[] _guidedPanels = new Control[7];
        private readonly Dictionary<string, LmGatewayDiscoveryIssue> _guidedUnavailable =
            new Dictionary<string, LmGatewayDiscoveryIssue>(StringComparer.Ordinal);
        private const string UnavailableKkt = "Не удалось подтвердить данные этой ККТ в ЕСМ. Обновите список.";
        private readonly Dictionary<string, KktInstanceInfo> _guidedInstances =
            new Dictionary<string, KktInstanceInfo>(StringComparer.Ordinal);
        private readonly Dictionary<string, int> _guidedPreviousSteps =
            new Dictionary<string, int>(StringComparer.Ordinal);
        private readonly Dictionary<string, string> _guidedMessages =
            new Dictionary<string, string>(StringComparer.Ordinal);
        private readonly Dictionary<string, TspiotFormInput> _guidedUnconfirmedDrafts =
            new Dictionary<string, TspiotFormInput>(StringComparer.Ordinal);
        private TspiotFormInput _guidedManualDraft;
        private Panel _guidedStageHost;
        private Label _guidedHeading;
        private Control _guidedRecovery;
        private int _guidedStep = 1;
        private bool _changingGuidedCash;
        private bool _guidedCashLoaded;
        private string _guidedRefreshedContext;

        private sealed class GuidedCashOption
        {
            internal string Serial;
            internal string Caption;
            public override string ToString() { return Caption; }
        }

        private Control BuildGuidedOverview()
        {
            var root = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2,
                Margin = Padding.Empty };
            root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));
            var header = new Panel { Dock = DockStyle.Top, Height = 33, Margin = new Padding(0, 0, 0, 8) };
            OperatorTheme.Segments(_overviewMode, "Кассы", "Локальные модули");
            _overviewMode.Name = "overview-mode";
            _overviewMode.Dock = DockStyle.Left;
            _overviewMode.Width = 280;
            _overviewMode.SelectIndexChanged += delegate { RefreshVisibleOverview(); UpdateDeleteButtonState(); };
            header.Controls.Add(_overviewMode);
            root.Controls.Add(header, 0, 0);
            var view = new Panel { Dock = DockStyle.Fill, Margin = Padding.Empty };
            _guidedModulesOverview = _lmGatewayPage.BuildGuidedModulesOverview();
            _guidedModulesOverview.Dock = DockStyle.Fill;
            _guidedModulesOverview.Visible = false;
            view.Controls.Add(_guidedModulesOverview);
            view.Controls.Add(_lmGatewayPage);
            root.Controls.Add(view, 0, 1);
            return root;
        }

        private void RefreshVisibleOverview()
        {
            bool modules = _overviewMode.SelectIndex == 1;
            _lmGatewayPage.Visible = !modules;
            _guidedModulesOverview.Visible = modules;
            if (modules && _workspaceTabs.SelectedTab == _instancesTab)
                _lmGatewayPage.RefreshGuidedModulesOverview();
        }

        private Control BuildGuidedPage()
        {
            var root = new TableLayoutPanel { Dock = DockStyle.Fill, Margin = Padding.Empty, ColumnCount = 1, RowCount = 2,
                BackColor = OperatorTheme.Surface };
            root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));
            var context = new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 4,
                Margin = new Padding(0, 0, 0, OperatorTheme.SectionGap) };
            context.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            context.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            context.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            context.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            _guidedCash.Dock = DockStyle.Fill;
            _guidedCash.Margin = new Padding(8, 3, 8, 3);
            _guidedCash.AccessibleName = "Выбрать ККТ";
            _guidedCash.DropDownWidth = 570;
            _guidedCash.SelectedIndexChanged += delegate
            {
                if (_changingGuidedCash || _busy) return;
                var option = _guidedCash.SelectedItem as GuidedCashOption;
                LoadGuidedCash(option == null ? null : option.Serial, 0);
            };
            ConfigureButton(_guidedRefresh, "Обновить", async delegate
            {
                _guidedRefreshedContext = null;
                await _lmGatewayPage.RefreshFromHostAsync(true);
                UpdateGuidedState();
            });
            _guidedRefresh.Name = "guided-refresh";
            var cashLabel = new Label { Text = "ККТ", AutoSize = true, Anchor = AnchorStyles.Left };
            context.Controls.Add(_guidedSteps.Picker, 0, 0);
            context.Controls.Add(cashLabel, 1, 0);
            context.Controls.Add(_guidedCash, 2, 0);
            context.Controls.Add(_guidedRefresh, 3, 0);
            _guidedInventory.Anchor = AnchorStyles.Left;
            _guidedInventory.AutoSize = true;
            _guidedInventory.Margin = new Padding(8, 0, 0, 2);
            context.Controls.Add(_guidedInventory, 2, 1);
            root.Controls.Add(context, 0, 0);

            var content = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, Margin = Padding.Empty };
            content.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 202));
            content.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            _guidedSteps.StepSelected += ShowGuidedStep;
            content.Controls.Add(_guidedSteps, 0, 0);

            var article = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 4,
                Padding = new Padding(14, 0, 0, 0), Margin = Padding.Empty };
            article.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            article.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            article.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            article.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));
            article.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            _guidedHeading = new Label { Font = new Font("Segoe UI", 17F, FontStyle.Bold), AutoSize = true,
                Margin = new Padding(0, 0, 0, 10), AccessibleName = "Текущий шаг" };
            article.Controls.Add(_guidedHeading, 0, 0);
            StyleGuidedText(_guidedNotice);
            _guidedNotice.ForeColor = OperatorTheme.Warning;
            _guidedNotice.BackColor = OperatorTheme.GuidedSurface;
            _guidedNotice.Padding = new Padding(8);
            article.Controls.Add(_guidedNotice, 0, 1);

            _guidedStageHost = new Panel { Dock = DockStyle.Fill, Margin = Padding.Empty };
            _guidedPanels[1] = BuildGuidedConnection();
            _guidedPanels[2] = BuildGuidedRegistration();
            for (int step = 3; step <= 6; step++)
                _guidedPanels[step] = _lmGatewayPage.BuildGuidedStepPanel(step, GetGuidedConfirmedKkt,
                    delegate { return !_esmDataStale && _lastEsmInventoryTime.HasValue; }, () => ShowGuidedStep(2));
            for (int step = 1; step <= 6; step++)
            {
                _guidedPanels[step].Dock = DockStyle.Fill;
                _guidedPanels[step].Visible = false;
                _guidedStageHost.Controls.Add(_guidedPanels[step]);
            }
            article.Controls.Add(_guidedStageHost, 0, 2);

            _guidedNext.Name = "guided-next";
            OperatorTheme.Button(_guidedNext, true);
            _guidedNext.Click += delegate { ShowGuidedStep(_guidedStep + 1); };
            ConfigureButton(_guidedFrontol, "Настроить Frontol…", ConfigureFrontolAsync);
            _manualStopButton.Text = "Остановить";
            OperatorTheme.Button(_manualStopButton, false);
            _manualStopButton.Click += delegate { RequestWizardStop(); };
            article.Controls.Add(OperatorTheme.DialogActions(_guidedNext, _guidedFrontol, _manualStopButton), 0, 3);
            content.Controls.Add(article, 1, 0);
            content.SizeChanged += delegate
            {
                bool compact = content.ClientSize.Height < _guidedSteps.RequiredHeight;
                if (compact == (content.ColumnStyles[0].Width == 0)) return;
                bool moveFocus = _guidedSteps.ContainsFocus || _guidedSteps.Picker.Focused;
                content.ColumnStyles[0].Width = compact ? 0 : 202;
                _guidedSteps.Picker.Visible = compact;
                cashLabel.Visible = _guidedSteps.Visible = _guidedHeading.Visible = !compact;
                article.Padding = compact ? Padding.Empty : new Padding(14, 0, 0, 0);
                if (moveFocus && !_busy)
                {
                    if (compact) _guidedSteps.Picker.Focus();
                    else _guidedSteps.Controls[_guidedStep - 1].Focus();
                }
            };
            root.Controls.Add(content, 0, 1);
            article.SizeChanged += delegate
            {
                Size width = new Size(Math.Max(180, article.ClientSize.Width - 36), 0);
                _guidedNotice.MaximumSize = _guidedSource.MaximumSize = _guidedRegistration.MaximumSize =
                    _atolConfirmedCheckBox.MaximumSize = _recoveryLabel.MaximumSize = width;
            };
            foreach (TextBox identity in new[] { _kktSerialTextBox, _fnSerialTextBox, _kktInnTextBox })
                identity.TextChanged += delegate { _atolConfirmedCheckBox.Checked = false; };
            _kktSerialTextBox.TextChanged += delegate { if (_manualSelectedSerial == null) UpdateGuidedState(); };
            ShowGuidedStep(1);
            return root;
        }

        private Control BuildGuidedConnection()
        {
            var form = BuildGuidedForm();
            StyleGuidedText(_guidedSource);
            form.Controls.Add(_guidedSource, 0, 0);
            var fields = BuildGuidedFields();
            AddWizardField(fields, 0, 0, "Заводской №", _kktSerialTextBox);
            AddWizardField(fields, 0, 1, "ФН", _fnSerialTextBox);
            AddWizardField(fields, 0, 2, "ИНН", _kktInnTextBox);
            form.Controls.Add(fields, 0, 1);
            ConfigureButton(_findKktsButton, "Найти ККТ", ScanKktsAsync);
            _findKktsButton.Tag = "ScanPhysicalKkts";
            OperatorTheme.Button(_findKktsButton, true);
            _guidedManualEntry.Text = "Ввести ККТ вручную";
            OperatorTheme.Button(_guidedManualEntry, false);
            _guidedManualEntry.Click += delegate { LoadGuidedCash(null, 1); _kktSerialTextBox.Focus(); };
            var actions = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, WrapContents = true,
                Margin = new Padding(0, 8, 0, 0) };
            actions.Controls.Add(_findKktsButton);
            actions.Controls.Add(_guidedManualEntry);
            ConfigureButton(_loadDkktButton, "Выбрать через ЕСМ…", LoadDkktDataAsync);
            actions.Controls.Add(_loadDkktButton);
            form.Controls.Add(actions, 0, 2);
            return WrapGuidedForm(form);
        }

        private Control BuildGuidedRegistration()
        {
            var form = BuildGuidedForm();
            StyleGuidedText(_guidedRegistration);
            form.Controls.Add(_guidedRegistration, 0, 0);
            var fields = BuildGuidedFields();
            AddWizardField(fields, 0, 0, "Порт ЕСМ", _portTextBox);
            AddWizardField(fields, 0, 1, "Порт кассового ПО", _softPortTextBox);
            form.Controls.Add(fields, 0, 1);
            _atolConfirmedCheckBox.Text = "Подтверждаю связь драйвера АТОЛ с этой физической ККТ";
            _atolConfirmedCheckBox.AutoSize = true;
            _atolConfirmedCheckBox.Margin = new Padding(0, 5, 0, 5);
            form.Controls.Add(_atolConfirmedCheckBox, 0, 2);
            ConfigureButton(_setupSelectedButton, "Зарегистрировать ККТ", SetupManualSelectionAsync);
            _setupSelectedButton.Tag = "SetupSelectedKkt";
            ConfigureButton(_addButton, "Создать экземпляр", AddGuidedInstanceAsync);
            ConfigureButton(_registerButton, "Завершить регистрацию", RegisterGuidedInputAsync);
            foreach (Button button in new[] { _setupSelectedButton, _addButton, _registerButton })
                OperatorTheme.Button(button, true);
            var actions = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true,
                WrapContents = true, Margin = Padding.Empty };
            actions.Controls.Add(_setupSelectedButton);
            actions.Controls.Add(_addButton);
            actions.Controls.Add(_registerButton);
            form.Controls.Add(actions, 0, 3);
            _guidedFmuMode.Text = "Режим FMU-API (пропустить контроллер и привязку)";
            _guidedFmuMode.AutoSize = true;
            _guidedFmuMode.Margin = new Padding(0, 8, 0, 4);
            _guidedFmuMode.CheckedChanged += delegate
            {
                if (_guidedFmuMode.Checked != _fmuApiCheckBox.Checked)
                    _fmuApiCheckBox.Checked = _guidedFmuMode.Checked;
            };
            form.Controls.Add(_guidedFmuMode, 0, 4);
            _guidedRecovery = BuildRecoveryGroup();
            form.Controls.Add(_guidedRecovery, 0, 5);
            var showPorts = new CheckBox { Name = "guided-show-ports", Text = "Показать занятые порты ЕСМ", AutoSize = true };
            form.Controls.Add(showPorts, 0, 6);
            Control ports = BuildManualInstancesGroup();
            ports.Visible = false;
            showPorts.CheckedChanged += delegate { ports.Visible = showPorts.Checked; UpdateDeleteButtonState(); };
            form.Controls.Add(ports, 0, 7);
            return WrapGuidedForm(form);
        }

        private static TableLayoutPanel BuildGuidedForm()
        {
            var form = new TableLayoutPanel { AutoSize = true, Dock = DockStyle.Top, ColumnCount = 1,
                Margin = Padding.Empty };
            form.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            return form;
        }

        private static TableLayoutPanel BuildGuidedFields()
        {
            var fields = BuildGuidedForm();
            fields.ColumnCount = 2;
            fields.ColumnStyles.Clear();
            fields.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 150));
            fields.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            return fields;
        }

        private static Control WrapGuidedForm(Control form)
        {
            var scroll = new Panel { Dock = DockStyle.Fill, AutoScroll = true };
            scroll.Controls.Add(form);
            return scroll;
        }

        private static void StyleGuidedText(Label label)
        {
            label.AutoSize = true;
            label.Dock = DockStyle.Top;
            label.ForeColor = OperatorTheme.Muted;
            label.Margin = new Padding(0, 0, 0, 8);
        }

        private void OpenGuidedCash(string serial, int step)
        {
            if (_busy || string.IsNullOrEmpty(serial)) return;
            LoadGuidedCash(serial, step);
            _workspaceTabs.SelectedTab = _manualKktTab;
        }

        private bool _finishGuided;

        private void ShowGuidedStep(int step)
        {
            if (_busy || step < 1 || step >= _guidedPanels.Length) return;
            _guidedStep = step;
            if (_guidedStageHost != null)
            {
                _guidedStageHost.SuspendLayout();
                for (int index = 1; index < _guidedPanels.Length; index++)
                    _guidedPanels[index].Visible = index == step;
                _guidedStageHost.ResumeLayout();
            }
            _guidedHeading.Text = step == 3 ? "Какой ЛМ использовать для этой кассы?" : GuidedStepStrip.Titles[step - 1];
            _guidedRefreshedContext = null;
            UpdateGuidedState();
        }

        private void RefreshGuidedCashChoices()
        {
            var serials = new SortedSet<string>(_guidedInstances.Keys, StringComparer.Ordinal);
            serials.UnionWith(_wizardKnownKkts.Keys);
            foreach (DataGridViewRow row in _discoveredKktsGrid.Rows)
                if (row.Tag is string) serials.Add((string)row.Tag);
            if (_manualSelectedSerial != null) serials.Add(_manualSelectedSerial);

            var options = new List<GuidedCashOption>();
            options.Add(new GuidedCashOption { Caption = "Ручной ввод / новая касса" });
            foreach (string serial in serials)
            {
                LmGatewayKkt kkt;
                TspiotFormInput draft;
                string inn = _wizardKnownKkts.TryGetValue(serial, out kkt) ? kkt.KktInn
                    : _manualInputs.TryGetValue(serial, out draft) ? draft.KktInn : null;
                LmGatewayDiscoveryIssue issue;
                _guidedUnavailable.TryGetValue(serial, out issue);
                if (issue != null && issue.LastKnown != null && string.IsNullOrEmpty(inn)) inn = issue.LastKnown.Inn;
                string org = _organizations.GetName(serial, inn);
                options.Add(new GuidedCashOption { Serial = serial,
                    Caption = (string.IsNullOrWhiteSpace(org) ? "" : org + " · ") +
                        serial + (string.IsNullOrWhiteSpace(inn) ? "" : " · ИНН " + inn) +
                        (issue == null ? "" : !issue.DkktUnavailable ? " · нет данных ЕСМ" :
                            issue.LastKnown != null && issue.LastKnown.ConfirmedAt.HasValue
                                ? " · " + issue.LastKnown.Source + " · ДККТ 2003" : " · ДККТ 2003") });
            }
            bool same = options.Count == _guidedCash.Items.Count;
            for (int index = 0; same && index < options.Count; index++)
                same = options[index].Caption == _guidedCash.Items[index].ToString();
            _changingGuidedCash = true;
            try
            {
                if (!same)
                {
                    _guidedCash.BeginUpdate();
                    try
                    {
                        _guidedCash.Items.Clear();
                        _guidedCash.Items.AddRange(options.ToArray());
                    }
                    finally { _guidedCash.EndUpdate(); }
                }
                int selected = options.FindIndex(option => option.Serial == _manualSelectedSerial);
                if (_guidedCash.SelectedIndex != selected) _guidedCash.SelectedIndex = selected;
            }
            finally { _changingGuidedCash = false; }
        }

        private void EnterGuidedPage()
        {
            RefreshGuidedCashChoices();
            if (!_guidedCashLoaded)
            {
                string serial = _discoveredKktsGrid.CurrentRow == null ? null : _discoveredKktsGrid.CurrentRow.Tag as string;
                if (serial == null && _guidedCash.Items.Count > 1)
                    serial = ((GuidedCashOption)_guidedCash.Items[1]).Serial;
                // Keep first entry eligible to pick the first actual cash register when ESM responds.
                if (serial != null) LoadGuidedCash(serial, 0);
            }
            _guidedRefreshedContext = null;
            UpdateGuidedState();
        }

        private void LoadGuidedCash(string serial, int step)
        {
            SaveGuidedCashDraft();
            if (_manualSelectedSerial != null) _guidedPreviousSteps[_manualSelectedSerial] = _guidedStep;
            if (_manualSelectedSerial != serial)
            {
                _guidedRecovery.Visible = false;
                _atolConfirmedCheckBox.Checked = false;
            }
            _manualSelectedSerial = serial;
            _guidedCashLoaded = true;
            LoadGuidedFields();
            if (step <= 0)
            {
                int previousStep;
                step = serial != null && _guidedPreviousSteps.TryGetValue(serial, out previousStep) ? previousStep : 1;
            }
            RefreshGuidedCashChoices();
            ShowGuidedStep(step);
        }

        private void SaveGuidedCashDraft()
        {
            if (_manualSelectedSerial == null) _guidedManualDraft = ReadInput();
            else if (!GuidedUsesDriver && GetGuidedConfirmedKkt() == null)
                _guidedUnconfirmedDrafts[_manualSelectedSerial] = ReadInput();
            else SaveSelectedManualInput();
        }

        private void LoadGuidedFields()
        {
            TspiotFormInput input;
            LmGatewayKkt kkt = GetGuidedConfirmedKkt();
            KktInstanceInfo instance;
            if (_manualSelectedSerial == null) input = _guidedManualDraft ?? new TspiotFormInput();
            else if (kkt != null)
                input = new TspiotFormInput { KktSerial = kkt.KktSerial, KktInn = kkt.KktInn, FnSerial = kkt.FnSerial,
                    Port = kkt.Port, SoftPort = kkt.SoftPort };
            else if (!(GuidedUsesDriver && _manualInputs.TryGetValue(_manualSelectedSerial, out input)) &&
                     !_guidedUnconfirmedDrafts.TryGetValue(_manualSelectedSerial, out input) &&
                     !_manualInputs.TryGetValue(_manualSelectedSerial, out input))
                input = new TspiotFormInput { KktSerial = _manualSelectedSerial };
            if (kkt == null && _manualSelectedSerial != null && _guidedInstances.TryGetValue(_manualSelectedSerial, out instance))
            {
                _portTextBox.Text = instance.Port ?? string.Empty;
                _softPortTextBox.Text = instance.SoftPort ?? string.Empty;
            }
            else
            {
                _portTextBox.Text = input.Port ?? TspiotDefaults.Port;
                _softPortTextBox.Text = input.SoftPort ?? TspiotDefaults.SoftPort;
            }
            _kktSerialTextBox.Text = input.KktSerial ?? string.Empty;
            _fnSerialTextBox.Text = input.FnSerial ?? string.Empty;
            _kktInnTextBox.Text = input.KktInn ?? string.Empty;
        }

        private bool GuidedUsesDriver
        {
            get { return _manualSelectedSerial != null && _manualScan != null && _manualScan.Sequential != null &&
                _manualScan.Sequential.FindBySerial(_manualSelectedSerial) != null; }
        }

        private LmGatewayKkt GetGuidedConfirmedKkt()
        {
            LmGatewayKkt kkt;
            return _manualSelectedSerial != null && _wizardKnownKkts.TryGetValue(_manualSelectedSerial, out kkt) &&
                kkt.RegistrationConfirmed && ManualRegistrationBlock(_manualSelectedSerial) == null ? kkt : null;
        }

        private bool GuidedHasInstance
        {
            get
            {
                string serial = _manualSelectedSerial ?? _kktSerialTextBox.Text.Trim();
                return _guidedInstances.ContainsKey(serial) ||
                    (_manualSelectedSerial != null && ManualPortsAreFixed(serial));
            }
        }

        private void UpdateGuidedState()
        {
            if (_guidedHeading == null) return;
            LmGatewayKkt kkt = GetGuidedConfirmedKkt();
            bool instance = GuidedHasInstance;
            bool driver = GuidedUsesDriver;
            bool fresh = !_esmDataStale && _lastEsmInventoryTime.HasValue;
            bool fmu = _lmGatewayPage.FmuApiMode;
            BulkKktRegistrationResult block = _manualSelectedSerial == null ? null : ManualRegistrationBlock(_manualSelectedSerial);
            LmGatewayDiscoveryIssue issue;
            bool unavailable = _guidedUnavailable.TryGetValue(_manualSelectedSerial ?? _kktSerialTextBox.Text.Trim(), out issue);
            string reason = unavailable && issue.DkktUnavailable ? LmGatewayPage.DkktHint(issue) : UnavailableKkt;
            bool canWriteRegistration = !unavailable && !_busy && !_esmDataStale && kkt == null && block == null;
            _guidedCash.Enabled = _guidedSteps.Enabled = _guidedSteps.Picker.Enabled = _guidedManualEntry.Enabled = !_busy;
            _guidedFmuMode.Enabled = _overviewMode.Enabled = !_busy;
            _loadDkktButton.Visible = _manualSelectedSerial == null;
            _guidedFmuMode.Checked = fmu;
            _guidedInventory.Text = _esmDataStale ? "Данные ЕСМ устарели" :
                fresh ? "ЕСМ на связи" : "Список ЕСМ ещё не обновлён";
            if (_lastEsmInventoryTime.HasValue)
                _guidedInventory.Text += " · " + _lastEsmInventoryTime.Value.ToString("HH:mm:ss");
            _guidedInventory.ForeColor = _esmDataStale ? OperatorTheme.Warning : fresh ? OperatorTheme.Green : OperatorTheme.Muted;

            _guidedSource.Text = block != null ? block.Details : unavailable ? reason :
                driver ? "Физическая ККТ проверена · " + _manualScan.Sequential.FindBySerial(_manualSelectedSerial).Port.PortName +
                    (kkt == null ? "" : " · регистрация подтверждена ЕСМ") :
                kkt != null ? "Источник реквизитов — ЕСМ. Связь с драйвером не проверялась." :
                instance ? "Экземпляр в ЕСМ найден. Укажите реквизиты кассы или проверьте её через драйвер." :
                "Найдите кассу через драйвер или введите заводской номер, ФН и ИНН.";
            _guidedRegistration.Text = block != null ? block.Details : unavailable ? reason :
                kkt != null ? "ЕСМ подтвердил регистрацию ККТ " + kkt.KktSerial + "." :
                instance ? "Экземпляр найден. Завершите регистрацию для выбранной кассы." :
                "Укажите порты. Для ручной регистрации сначала создайте экземпляр в ЕСМ.";
            _kktSerialTextBox.ReadOnly = _manualSelectedSerial != null;
            _fnSerialTextBox.ReadOnly = _kktInnTextBox.ReadOnly = kkt != null || driver;
            _portTextBox.ReadOnly = _softPortTextBox.ReadOnly = kkt != null || instance;
            _atolConfirmedCheckBox.Enabled = !_busy;
            _atolConfirmedCheckBox.Visible = kkt == null && !driver;
            _setupSelectedButton.Visible = kkt == null && driver;
            _setupSelectedButton.Enabled = canWriteRegistration;
            _setupSelectedButton.Text = instance ? "Завершить регистрацию ККТ" : "Создать и зарегистрировать ККТ";
            _addButton.Visible = kkt == null && !driver && !instance;
            _registerButton.Visible = kkt == null && !driver && instance;
            _addButton.Enabled = _registerButton.Enabled = canWriteRegistration;

            _guidedNext.Visible = !_busy && (_guidedStep == 1 || (_guidedStep == 2 && kkt != null));
            _guidedNext.Text = _guidedStep == 1 ? "К регистрации" : "К выбору ЛМ";
            _guidedFrontol.Visible = _guidedStep == 6;
            _guidedFrontol.Enabled = !_busy && !_esmDataStale;
            _manualStopButton.Visible = _busy && !_frontolWriteInProgress;
            _manualStopButton.Enabled = _manualStopButton.Visible &&
                (_automaticCancellation == null || !_automaticCancellation.IsCancellationRequested);

            string notice;
            _guidedMessages.TryGetValue(GuidedMessageKey(), out notice);
            if (_guidedNotice.Text != (notice ?? string.Empty)) _guidedNotice.Text = notice ?? string.Empty;
            _guidedNotice.Visible = _guidedNotice.Text.Length > 0;
            _guidedSteps.SetStep(_guidedStep, delegate(int step)
            {
                if (step == 1) return block != null ? "Требует внимания" : driver ? "Найдена" : null;
                if (step == 2) return unavailable ? (issue.DkktUnavailable ? "ДККТ 2003" : "Проверить") : kkt != null ? "Подтверждена" : instance ? "Экземпляр создан" : null;
                if (fmu && (step == 4 || step == 5)) return "Пропущен в FMU-API";
                return kkt == null ? null : _lmGatewayPage.GuidedStepStatus(kkt.KktSerial, step);
            });
            if (WizardManual && !_busy && _guidedStep >= 3 && !IsDisposed && !Disposing)
            {
                string context = _guidedStep + "|" + fresh + "|" + fmu + "|" + (kkt == null ? "" :
                    kkt.KktSerial + "|" + kkt.InstanceId + "|" + kkt.FnSerial + "|" + kkt.KktInn + "|" + kkt.Port + "|" + kkt.SoftPort);
                if (context != _guidedRefreshedContext)
                {
                    _guidedRefreshedContext = context;
                    _lmGatewayPage.RefreshGuidedStep(_guidedStep, kkt, fresh, _guidedStep == 6 && _finishGuided, checkDriver: _finishGuided);
                    _finishGuided = false;
                }
            }
        }

        private string GuidedMessageKey()
        {
            return (_manualSelectedSerial ?? string.Empty) + "|" + _guidedStep;
        }

        private void SetGuidedNotice(string text)
        {
            _guidedMessages[GuidedMessageKey()] = text;
            UpdateGuidedState();
        }

        private async Task AddGuidedInstanceAsync()
        {
            await AddSelectedInstanceAsync();
            await RefreshGuidedAfterRegistrationAsync();
        }

        private async Task RegisterGuidedInputAsync()
        {
            RequireFreshEsmData();
            TspiotFormInput input = ReadInput();
            RequireUnblockedRegistration(input.KktSerial.Trim());
            ValidationResult validation = TspiotInputValidator.ValidatePut(input, _atolConfirmedCheckBox.Checked);
            if (!ShowValidation(validation)) return;
            ApiResponse response = await _client.GetInstanceAsync(input.BaseUrl, input.KktSerial.Trim(),
                System.Threading.CancellationToken.None);
            KktInstanceDetails details;
            if (response == null || !response.IsSuccess || !InstanceDetailsParser.TryParse(response.ResponseBody, out details))
                throw new InvalidOperationException("ЕСМ не подтвердил данные экземпляра перед регистрацией.");
            KktRegistrationData data = details.RegistrationData;
            if (data != null &&
                ((!string.IsNullOrEmpty(data.KktSerial) && data.KktSerial != input.KktSerial.Trim()) ||
                 (!string.IsNullOrEmpty(data.FnSerial) && data.FnSerial != input.FnSerial.Trim()) ||
                 (!string.IsNullOrEmpty(data.KktInn) && data.KktInn != input.KktInn.Trim())))
                throw new InvalidOperationException("Реквизиты экземпляра ЕСМ отличаются от введённых. Проверьте ЗН, ФН и ИНН.");
            if (!details.IsRegistered) await RegisterSelectedKktAsync();
            await RefreshGuidedAfterRegistrationAsync();
        }

        private async Task RefreshGuidedAfterRegistrationAsync()
        {
            TspiotFormInput draft = ReadInput();
            string serial = draft.KktSerial.Trim();
            await _lmGatewayPage.RefreshFromHostAsync();
            if (_guidedInstances.ContainsKey(serial) || _wizardKnownKkts.ContainsKey(serial))
            {
                // Keep the freshly entered identity when the instance exists but registration is incomplete.
                if (_manualSelectedSerial == null) _guidedUnconfirmedDrafts[serial] = draft;
                GuideAfterOperation(serial, _wizardKnownKkts.ContainsKey(serial) ? 3 : 2);
            }
        }

        private void GuideAfterOperation(string serial, int step)
        {
            if (IsDisposed || Disposing) return;
            BeginInvoke(new Action(delegate { if (!_busy && WizardManual) LoadGuidedCash(serial, step); }));
        }

        private void ResetGuidedDestination()
        {
            _guidedUnavailable.Clear();
            _guidedInstances.Clear();
            _guidedUnconfirmedDrafts.Clear();
            _guidedPreviousSteps.Clear();
            _guidedMessages.Clear();
            _guidedCashLoaded = false;
            _guidedManualDraft = null;
            _guidedRefreshedContext = null;
            _guidedStep = 1;
            LoadGuidedFields();
            RefreshGuidedCashChoices();
            if (_busy)
                BeginInvoke(new Action(delegate { if (!_busy && _guidedStep == 1) ShowGuidedStep(1); }));
            else ShowGuidedStep(1);
        }
    }
}
