using System;
using System.Drawing;
using System.Text;
using System.Windows.Forms;
using Button = EsmTspiot.WinForms.Shared.OperatorButton;

namespace EsmTspiot.WinForms.Shared
{
    public sealed partial class LmGatewayPage
    {
        private Label _selectedServiceScopeLabel;

        private Form BuildServiceOperationsWindow()
        {
            var dialog = new Form { Text = "Служебные операции ЛМ ЧЗ", Name = "service-operations-window",
                Icon = OperatorTheme.AppIcon,
                ClientSize = new Size(940, 540), MinimumSize = new Size(760, 480),
                StartPosition = FormStartPosition.Manual, ShowInTaskbar = false,
                MinimizeBox = false, Font = Font, ForeColor = OperatorTheme.Ink, BackColor = OperatorTheme.Surface };
            var root = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(OperatorTheme.WorkspaceInset),
                ColumnCount = 1, RowCount = 2 };
            root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            var content = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 1, RowCount = 8,
                Margin = Padding.Empty };
            content.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            for (int row = 0; row < content.RowCount; row++)
                content.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            var status = new Label { AutoSize = true, Dock = DockStyle.Fill,
                ForeColor = OperatorTheme.Muted, Margin = new Padding(0, 0, 0, OperatorTheme.SectionGap) };
            _statusLabel.TextChanged += delegate { status.Text = _statusLabel.Text; };
            status.Text = _statusLabel.Text;
            content.Controls.Add(status, 0, 0);
            _serviceCapabilityStatusLabel.AutoSize = true;
            _serviceCapabilityStatusLabel.Dock = DockStyle.Fill;
            _serviceCapabilityStatusLabel.ForeColor = OperatorTheme.Warning;
            _serviceCapabilityStatusLabel.Margin = new Padding(0, 0, 0, OperatorTheme.SectionGap);
            _serviceCapabilityStatusLabel.Visible = false;
            content.Controls.Add(_serviceCapabilityStatusLabel, 0, 1);
            content.Controls.Add(BuildInstallerPanel(), 0, 2);
            content.Controls.Add(BuildOfficialControllerPanel(), 0, 3);
            var removal = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, WrapContents = true,
                Margin = Padding.Empty };
            ConfigureButton(_bindButton, "Привязать выбранную ККТ");
            _serviceToolTip.SetToolTip(_bindButton, "Привязать выбранный комплект к ЕСМ.");
            _bindButton.Tag = "BindSelectedEsm";
            ConfigureButton(_removeServiceButton, "Удалить выбранный комплект");
            _serviceToolTip.SetToolTip(_removeServiceButton, "Удалить выбранный комплект с этого ПК.");
            ConfigureButton(_removeAllServicesButton, "Удалить контроллеры и ЛМ…");
            _serviceToolTip.SetToolTip(_removeAllServicesButton, "Удалить все созданные контроллеры и ЛМ ЧЗ на этом ПК.");
            ConfigureButton(_resetControllersButton, "Сбросить контроллеры…");
            _serviceToolTip.SetToolTip(_resetControllersButton, "Сбросить контроллеры ЕСМ на этом ПК.");
            _resetControllersButton.Click += async delegate { await ConfirmAndResetControllersAsync(); };
            _removeAllServicesButton.Tag = "RemoveAllCreatedComponents";
            ConfigureButton(_cleanupButton, "Завершить очистку");
            _serviceToolTip.SetToolTip(_cleanupButton, "Завершить очистку служебных компонентов.");
            _bindButton.Click += async delegate { await BindSelectedAsync(); };
            _removeServiceButton.Click += async delegate { await ConfirmAndRemoveServiceAsync(); };
            _removeAllServicesButton.Click += async delegate { await ConfirmAndRemoveEverythingAsync(); };
            _cleanupButton.Click += async delegate { await ConfirmAndCleanupServiceAsync(); };
            var selectedActions = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, WrapContents = true,
                Margin = new Padding(0, 0, 0, OperatorTheme.SectionGap) };
            foreach (Button button in new[] { _bindButton, _removeServiceButton, _cleanupButton })
                selectedActions.Controls.Add(button);
            _selectedServiceScopeLabel = CreateServiceHeading();
            content.Controls.Add(_selectedServiceScopeLabel, 0, 4);
            content.Controls.Add(selectedActions, 0, 5);
            content.Controls.Add(CreateServiceHeading("Все созданные комплекты на этом ПК"), 0, 6);
            removal.Controls.Add(_resetControllersButton);
            removal.Controls.Add(_removeAllServicesButton);
            content.Controls.Add(removal, 0, 7);
            _serviceOperations.Dock = DockStyle.Fill;
            _serviceOperations.AutoScroll = true;
            _serviceOperations.Margin = Padding.Empty;
            _serviceOperations.Controls.Add(content);
            root.Controls.Add(_serviceOperations, 0, 0);
            var close = new Button();
            ConfigureButton(close, "Закрыть");
            close.Click += delegate { dialog.Close(); };
            ConfigureButton(_serviceCancelButton, "Остановить");
            _serviceCancelButton.Click += delegate { CancelCurrentOperation(); };
            var footer = new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true,
                ColumnCount = 2, RowCount = 1, Margin = Padding.Empty };
            footer.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            footer.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            _serviceFreshness.AutoSize = true;
            _serviceFreshness.Anchor = AnchorStyles.Left;
            _serviceFreshness.ForeColor = OperatorTheme.Muted;
            footer.Controls.Add(_serviceFreshness, 0, 0);
            footer.Controls.Add(OperatorTheme.DialogActions(close, _serviceCancelButton), 1, 0);
            root.Controls.Add(footer, 0, 1);
            dialog.Controls.Add(root);
            dialog.CancelButton = close;
            dialog.ActiveControl = close;
            dialog.AccessibleName = "Служебные операции ЛМ ЧЗ";
            dialog.AccessibleDescription = "Привязка к ЕСМ, удаление и очистка комплектов ЛМ ЧЗ.";
            dialog.FormClosing += delegate(object sender, FormClosingEventArgs e) {
                if (e.CloseReason == CloseReason.UserClosing) { e.Cancel = true; dialog.Hide(); }
            };
            return dialog;
        }

        private Label CreateServiceHeading(string text = "")
        {
            return new Label { Text = text, AutoSize = true, Font = new Font(Font, FontStyle.Bold),
                Dock = DockStyle.Fill, Margin = new Padding(0, 0, 0, OperatorTheme.ControlGap) };
        }

        private Form BuildKktDetailsDialog()
        {
            DataGridViewRow row = _grid.CurrentRow;
            if (row == null) return null;
            var text = new StringBuilder();
            foreach (DataGridViewColumn column in _grid.Columns)
            {
                object value = row.Cells[column.Index].Value;
                text.AppendLine(column.HeaderText.Replace("\r", " ").Replace("\n", " ") + ": " +
                    (value == null || string.IsNullOrEmpty(value.ToString()) ? "—" : value.ToString()));
                text.AppendLine();
            }
            return BuildOverviewTextDialog("Сведения о кассе", "kkt-details-dialog", text.ToString());
        }

        internal Form BuildOverviewTextDialog(string title, string name, string text)
        {
            var dialog = new Form { Text = title, Name = name,
                Icon = OperatorTheme.AppIcon,
                ClientSize = new Size(680, 430), MinimumSize = new Size(480, 300),
                StartPosition = FormStartPosition.CenterParent, ShowInTaskbar = false, MinimizeBox = false,
                Font = Font, ForeColor = OperatorTheme.Ink, BackColor = OperatorTheme.Surface };
            var root = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(OperatorTheme.WorkspaceInset),
                ColumnCount = 1, RowCount = 2 };
            root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.Controls.Add(new TextBox { Name = "kkt-details", Text = text, Multiline = true,
                ReadOnly = true, Dock = DockStyle.Fill, ScrollBars = ScrollBars.Vertical, Margin = Padding.Empty,
                BackColor = Color.White, BorderStyle = BorderStyle.None }, 0, 0);
            var close = new Button { Text = "Закрыть", Anchor = AnchorStyles.Right, DialogResult = DialogResult.Cancel };
            OperatorTheme.Button(close, false);
            root.Controls.Add(OperatorTheme.DialogActions(close), 0, 1);
            dialog.Controls.Add(root);
            dialog.AcceptButton = dialog.CancelButton = close;
            dialog.ActiveControl = close;
            dialog.AccessibleName = title;
            dialog.AccessibleDescription = name == "wizard-result" ? "Итог настройки и дальнейшие действия." :
                "Все поля выбранной строки обзора ККТ.";
            return dialog;
        }
    }
}
