using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using EsmTspiot.Shared.Logging;
using EsmTspiot.Shared.Models;
using EsmTspiot.Shared.Services;
using EsmTspiot.Shared.Validation;
using System.Drawing;
using System.Windows.Forms;

namespace EsmTspiot.WinForms.Shared
{
    public sealed partial class MainForm
    {
        private readonly OperatorSegments _navigation = new OperatorSegments();
        private bool _updatingNavigation;
        private Form _connectionDialog;
        private Form _journalWindow;
        private readonly TextBox _connectionUrlDraft = new TextBox { Name = "connection-url" };
        private readonly TextBox _connectionPortDraft = new TextBox { Name = "connection-dkkt-port" };
        private readonly Label _connectionResult = new Label { Name = "connection-result" };
        private readonly Label _connectionLiveStatus = new Label { AutoSize = true, Dock = DockStyle.Top, Text = "ЕСМ: не проверено" };
        private bool _esmDataStale;

        private Control BuildWorkspaceNavigation()
        {
            OperatorTheme.Segments(_navigation, "Автоматически", "Пошаговая настройка", "Обзор касс");
            _navigation.Name = "workspace-navigation";
            _navigation.Width = 522;
            _navigation.Dock = DockStyle.Fill;
            _navigation.Margin = Padding.Empty;
            _navigation.BackColor = OperatorTheme.Navigation;
            _navigation.BackActive = OperatorTheme.Surface;
            _navigation.BackHover = Color.FromArgb(40, 84, 107);
            _navigation.ForeColor = Color.FromArgb(227, 239, 244);
            _navigation.ForeActive = OperatorTheme.Navigation;
            _navigation.ForeHover = Color.White;
            _navigation.SelectIndexChanged += delegate
            {
                if (_updatingNavigation || _busy || _navigation.SelectIndex < 0 ||
                    _navigation.SelectIndex >= _workspaceTabs.TabPages.Count) return;
                _workspaceTabs.SelectedIndex = _navigation.SelectIndex;
            };
            _workspaceTabs.SelectedIndexChanged += delegate
            {
                _updatingNavigation = true;
                try { _navigation.SelectIndex = _workspaceTabs.SelectedIndex; }
                finally { _updatingNavigation = false; }
            };
            var row = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 5, RowCount = 1,
                BackColor = OperatorTheme.Navigation, Padding = new Padding(12, 4, 8, 4), Margin = Padding.Empty };
            row.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            row.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, _navigation.Width));
            row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            row.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            row.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 36));
            row.Controls.Add(new Label { Text = "MultiKKT", Anchor = AnchorStyles.Left, AutoSize = true,
                Font = new Font("Segoe UI", 13F, FontStyle.Bold), ForeColor = Color.White,
                Margin = new Padding(0, 0, 12, 0) }, 0, 0);
            row.Controls.Add(_navigation, 1, 0);
            var journal = new OperatorButton { Name = "open-journal", Text = "Журнал", Anchor = AnchorStyles.Right };
            OperatorTheme.Button(journal, false);
            journal.Height = 30;
            journal.Click += delegate { ShowJournal(); };
            row.Controls.Add(journal, 3, 0);
            OperatorTheme.Button(_connectionStatusLabel, false);
            _connectionStatusLabel.AutoSize = false;
            _connectionStatusLabel.Dock = DockStyle.Fill;
            _connectionStatusLabel.Height = 30;
            _connectionStatusLabel.Name = "connection-settings";
            _connectionStatusLabel.Text = string.Empty;
            _connectionStatusLabel.AccessibleName = "Подключение ЕСМ";
            _connectionStatusLabel.IconSvg = "SettingOutlined";
            _connectionStatusLabel.Margin = new Padding(0, 3, 0, 3);
            _connectionStatusLabel.Click += delegate { ShowConnectionSettings(); };
            row.Controls.Add(_connectionStatusLabel, 4, 0);
            _connectionDialog = BuildConnectionSettings();
            _baseUrlTextBox.TextChanged += delegate {
                _automaticToolTip.SetToolTip(_connectionStatusLabel, "Подключение ЕСМ: " + _baseUrlTextBox.Text);
            };
            return row;
        }

        private void ShowJournal()
        {
            if (_journalWindow == null)
            {
                _journalWindow = new Form { Name = "operation-journal", Text = "Журнал MultiKKT",
                    Icon = OperatorTheme.AppIcon, Font = Font, ClientSize = new Size(740, 410),
                    MinimumSize = new Size(500, 360), StartPosition = FormStartPosition.CenterParent,
                    ShowInTaskbar = false, KeyPreview = true, Padding = new Padding(12) };
                _journalWindow.Controls.Add(BuildLogGroup());
                _journalWindow.FormClosing += delegate(object sender, FormClosingEventArgs args)
                {
                    if (args.CloseReason != CloseReason.UserClosing) return;
                    args.Cancel = true;
                    _journalWindow.Hide();
                };
                _journalWindow.KeyDown += delegate(object sender, KeyEventArgs args)
                {
                    if (args.KeyCode != Keys.Escape) return;
                    _journalWindow.Hide();
                    args.Handled = true;
                };
            }
            if (!_journalWindow.Visible) _journalWindow.Show(this);
            else _journalWindow.Activate();
        }

        private Form BuildConnectionSettings()
        {
            var dialog = new Form { Text = "Подключение к ЕСМ", Name = "connection-dialog",
                Icon = OperatorTheme.AppIcon,
                ClientSize = new Size(620, 240), FormBorderStyle = FormBorderStyle.FixedDialog,
                StartPosition = FormStartPosition.CenterParent, ShowInTaskbar = false,
                MaximizeBox = false, MinimizeBox = false, Font = Font,
                ForeColor = OperatorTheme.Ink, BackColor = OperatorTheme.Surface };
            var root = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(OperatorTheme.WorkspaceInset),
                ColumnCount = 2, RowCount = 5 };
            root.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            for (int index = 0; index < 3; index++) root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.Controls.Add(new Label { Text = "Адрес ЕСМ", AutoSize = true, Anchor = AnchorStyles.Left }, 0, 0);
            root.Controls.Add(OperatorTheme.Input(_connectionUrlDraft), 1, 0);
            root.Controls.Add(new Label { Text = "Порт ДККТ", AutoSize = true, Anchor = AnchorStyles.Left }, 0, 1);
            Control port = OperatorTheme.Input(_connectionPortDraft);
            port.Dock = DockStyle.Left;
            port.Width = 110;
            root.Controls.Add(port, 1, 1);
            var hint = new Label { AutoSize = true, MaximumSize = new Size(560, 0),
                Text = "Обычно порт ДККТ — 4042. Это не GRPC-порт 4041 теста драйвера АТОЛ.",
                ForeColor = OperatorTheme.Muted, Margin = new Padding(0, 10, 0, 8) };
            root.Controls.Add(hint, 0, 2);
            root.SetColumnSpan(hint, 2);
            _connectionResult.Dock = DockStyle.Fill;
            _connectionResult.Height = Font.Height * 2 + 5;
            _connectionResult.ForeColor = OperatorTheme.Muted;
            var statusPanel = new Panel { Dock = DockStyle.Fill };
            statusPanel.Controls.Add(_connectionResult);
            statusPanel.Controls.Add(_connectionLiveStatus);
            root.Controls.Add(statusPanel, 0, 3);
            root.SetColumnSpan(statusPanel, 2);
            var close = new OperatorButton { Text = "Закрыть" };
            OperatorTheme.Button(close, false);
            close.Click += delegate { dialog.Close(); };
            ConfigureButton(_checkButton, "Проверить и применить", CheckConnectionDraftAsync);
            OperatorTheme.Button(_checkButton, true);
            var actions = OperatorTheme.DialogActions(close, _checkButton);
            root.Controls.Add(actions, 0, 4);
            root.SetColumnSpan(actions, 2);
            dialog.Controls.Add(root);
            dialog.CancelButton = close;
            dialog.AcceptButton = _checkButton;
            dialog.FormClosing += delegate(object sender, FormClosingEventArgs e) {
                if (e.CloseReason == CloseReason.UserClosing) { e.Cancel = true; dialog.Hide(); }
            };
            return dialog;
        }

        private void ShowConnectionSettings()
        {
            if (_connectionDialog.Visible) _connectionDialog.Activate();
            else
            {
                _connectionUrlDraft.Text = _baseUrlTextBox.Text;
                _connectionPortDraft.Text = _dkktPortTextBox.Text;
                _connectionResult.Text = string.Empty;
                _connectionDialog.Show(this);
            }
        }

        private async Task CheckConnectionDraftAsync()
        {
            string url = _connectionUrlDraft.Text.Trim();
            string port = _connectionPortDraft.Text.Trim();
            ValidationResult validation = TspiotInputValidator.ValidateBulkSettings(url, port);
            if (!validation.IsValid)
            {
                _connectionResult.Text = validation.JoinMessages();
                return;
            }
            if (!ConfirmWarnings(validation)) return;

            _connectionUrlDraft.Enabled = _connectionPortDraft.Enabled = false;
            _connectionResult.Text = "Проверяем связь…";
            try
            {
                ApiResponse response = await _client.GetInstancesAsync(url);
                if (IsDisposed || Disposing) return;
                IList<KktInstanceInfo> instances;
                if (response == null || !response.IsSuccess || !InstanceInfoParser.TryParse(response, out instances))
                {
                    if (response != null) AppendLog(LogFormatter.Format(response));
                    SetEsmDataStale(true);
                    _connectionResult.Text = "Список ККТ не получен. Текущее подключение сохранено. Обновите данные ЕСМ перед записью.";
                    return;
                }

                _baseUrlTextBox.Text = url;
                _dkktPortTextBox.Text = port;
                InvalidateWizardDestination(allowDuringCheck: true);
                SetEsmDataStale(false);
                UpdateInstancesGrid(response);
                AppendResponse(response);
                _connectionResult.Text = "ЕСМ доступен. Экземпляров ККТ: " + instances.Count + ".";
            }
            finally
            {
                if (!IsDisposed && !Disposing)
                    _connectionUrlDraft.Enabled = _connectionPortDraft.Enabled = true;
            }
        }

        private void RequireFreshEsmData()
        {
            if (_esmDataStale)
                throw new InvalidOperationException("Обновите данные ЕСМ перед записью.");
        }

        private void SetEsmDataStale(bool stale)
        {
            bool changed = _esmDataStale != stale;
            _esmDataStale = stale;
            _lmGatewayPage.SetEsmDataStale(stale);
            if (stale) UpdateConnectionStatus(_lastEsmReachable);
            if (!changed) return;
            UpdateWizardActions();
            UpdateDeleteButtonState();
            UpdateGuidedState();
        }
    }
}
