using System.Drawing;
using System.Windows.Forms;
using EsmTspiot.Shared.Models;
using Button = EsmTspiot.WinForms.Shared.OperatorButton;

namespace EsmTspiot.WinForms.Shared
{
    public sealed partial class LmGatewayPage
    {
        private void BuildLayout()
        {
            var root = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 5,
                Margin = Padding.Empty };
            root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 34F));
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));
            for (int index = 2; index < 5; index++) root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            var toolbar = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 3, RowCount = 1,
                Margin = Padding.Empty };
            toolbar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            toolbar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            toolbar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            toolbar.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));
            var refresh = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink, WrapContents = false, Margin = Padding.Empty };
            ConfigureButton(_refreshButton, "Обновить данные");
            ConfigureButton(_cancelButton, "Остановить");
            _refreshButton.Margin = _cancelButton.Margin = new Padding(0, 0, OperatorTheme.ControlGap, 0);
            _serviceToolTip.SetToolTip(_refreshButton, "Получить актуальные состояния ККТ и ЛМ ЧЗ из ЕСМ.");
            _serviceToolTip.SetToolTip(_cancelButton, "Остановить выполняемую операцию.");
            _refreshButton.Click += async delegate { await RefreshAsync(); };
            _cancelButton.Click += delegate { CancelCurrentOperation(); };
            _cancelButton.Visible = false;
            refresh.Controls.Add(_refreshButton);
            refresh.Controls.Add(_cancelButton);
            _statusLabel.Dock = DockStyle.Fill;
            _statusLabel.AutoEllipsis = true;
            _statusLabel.TextAlign = ContentAlignment.MiddleLeft;
            _statusLabel.Text = _inventorySummary = "Список ККТ обновляется автоматически.";
            _statusLabel.Margin = new Padding(OperatorTheme.ControlGap, 0, OperatorTheme.SectionGap, 0);
            _statusLabel.TextChanged += delegate
            {
                _serviceToolTip.SetToolTip(_statusLabel, _statusLabel.Text);
                if (SetupProgressChanged != null) SetupProgressChanged(_statusLabel.Text);
            };
            toolbar.Controls.Add(refresh, 0, 0);
            toolbar.Controls.Add(_statusLabel, 1, 0);
            ConfigureButton(_showServiceOperationsButton, "Служебные операции…");
            _serviceToolTip.SetToolTip(_showServiceOperationsButton, "Открыть окно привязки к ЕСМ, удаления и очистки комплектов.");
            _showServiceOperationsButton.Name = "service-operations";
            _showServiceOperationsButton.Click += delegate { ShowServiceOperations(); };
            _showServiceOperationsButton.Margin = Padding.Empty;
            toolbar.Controls.Add(_showServiceOperationsButton, 2, 0);
            root.Controls.Add(toolbar, 0, 0);
            ConfigureGrid();
            _grid.CurrentCellChanged += delegate
            {
                if (_loadingGrid) return;
                if (_diagnosing != null && !SameRegisteredKkt(_diagnosing.Kkt, SelectedKkt))
                    _diagnosing = null;
                if (_overviewEditTarget != null && !SameRegisteredKkt(_overviewEditTarget, SelectedKkt))
                    DisposeOverviewLmEditor();
                _selectionActionHintLabel.Text = string.Empty;
                UpdateActionState();
                if (KktSelectionChanged != null) KktSelectionChanged();
            };
            _grid.Margin = new Padding(0, OperatorTheme.SectionGap, 0, 0);
            root.Controls.Add(_grid, 0, 1);
            root.Controls.Add(BuildSelectionPanel(), 0, 2);

            _serviceOperationsWindow = BuildServiceOperationsWindow();

            var actions = _overviewActions = new FlowLayoutPanel {
                Dock = DockStyle.Fill, AutoSize = true, WrapContents = true, Margin = Padding.Empty
            };
            actions.Controls.Add(_installControllerButton);
            actions.Controls.Add(_readbackEsmButton);
            ConfigureButton(_initializeLmButton, "Инициализировать…");
            _serviceToolTip.SetToolTip(_initializeLmButton, "Запустить инициализацию ЛМ ЧЗ через ЕСМ выбранной ККТ.");
            _initializeLmButton.Click += async delegate { await InitializeSelectedLmAsync(); };
            actions.Controls.Add(_initializeLmButton);
            ConfigureButton(_checkGismtButton, "Проверить связь с ЧЗ");
            _serviceToolTip.SetToolTip(_checkGismtButton, "Проверить доступность ЧЗ для выбранной ККТ.");
            _checkGismtButton.Name = "check-gismt";
            _checkGismtButton.Click += async delegate
            {
                LmGatewayKkt kkt = SelectedKkt;
                if (kkt != null) await CheckGismtForKktAsync(kkt);
            };
            actions.Controls.Add(_checkGismtButton);
            ConfigureButton(_showDetailsButton, "Сведения…");
            _serviceToolTip.SetToolTip(_showDetailsButton, "Показать все данные выбранной строки отдельным окном.");
            _showDetailsButton.Click += delegate {
                using (Form dialog = BuildKktDetailsDialog())
                    if (dialog != null) dialog.ShowDialog(FindForm());
            };
            actions.Controls.Add(_showDetailsButton);
            ConfigureButton(_readbackEsmButton, "Диагностика ЛМ");
            _installControllerButton.Text = "Изменить ЛМ…";
            OperatorTheme.Button(_installControllerButton, true);
            _installControllerButton.Height = 29;
            foreach (Control button in actions.Controls)
                button.Margin = new Padding(0, 0, OperatorTheme.SectionGap, OperatorTheme.ControlGap);
            root.Controls.Add(actions, 0, 3);
            root.Controls.Add(BuildOverviewLmEditorHost(), 0, 4);
            Disposed += delegate { DisposeOverviewLmEditor(); };
            Controls.Add(root);
        }

        private Control BuildSelectionPanel()
        {
            var panel = new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 1,
                BackColor = OperatorTheme.Soft,
                Padding = new Padding(OperatorTheme.SectionGap, OperatorTheme.ControlGap,
                    OperatorTheme.SectionGap, OperatorTheme.ControlGap),
                Margin = new Padding(0, OperatorTheme.SectionGap, 0, OperatorTheme.SectionGap) };
            panel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));

            ConfigureButton(_showOverviewResult, "Подробности…");
            _showOverviewResult.Margin = new Padding(OperatorTheme.SectionGap, 0, 0, 0);
            _showOverviewResult.Visible = false;
            _showOverviewResult.Click += delegate {
                string report = _selectionReport.SelectedDetails;
                if (string.IsNullOrEmpty(report)) return;
                using (Form dialog = BuildOverviewTextDialog("Результат по ККТ", "kkt-operation-result", report))
                    dialog.ShowDialog(FindForm());
            };

            _selectionSummary.Dock = DockStyle.Fill;
            _selectionSummary.AutoEllipsis = true;
            _selectionSummary.TextAlign = ContentAlignment.MiddleLeft;
            _selectionSummary.Font = new Font(Font, FontStyle.Bold);
            _selectionSummary.Height = _showOverviewResult.Height;
            _selectionSummary.Margin = Padding.Empty;
            _selectionSummary.TextChanged += delegate {
                _serviceToolTip.SetToolTip(_selectionSummary, _selectionSummary.Text);
            };
            var header = new Panel { Dock = DockStyle.Fill, Height = _showOverviewResult.Height, Margin = Padding.Empty };
            _showOverviewResult.Dock = DockStyle.Right;
            header.Controls.Add(_selectionSummary);
            header.Controls.Add(_showOverviewResult);
            panel.Controls.Add(header, 0, 0);

            var route = new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 2,
                RowCount = 2, Margin = Padding.Empty };
            route.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 54F));
            route.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 46F));
            foreach (Label part in new[] { _chosenAddress, _observedAddress, _recordedAddress, _controllerAddress })
            {
                part.Dock = DockStyle.Fill;
                part.AutoEllipsis = true;
                part.UseMnemonic = false;
                part.Height = Font.Height + 3;
                part.Margin = Padding.Empty;
                part.TextChanged += delegate { _serviceToolTip.SetToolTip(part, part.Text); };
                route.Controls.Add(part);
            }
            panel.Controls.Add(route, 0, 1);

            var context = new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 2,
                Margin = Padding.Empty };
            context.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            context.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            _selectionCaption.AutoSize = true;
            _selectionCaption.Margin = new Padding(0, 0, OperatorTheme.SectionGap * 2, 0);
            _selectionCaption.ForeColor = OperatorTheme.Muted;
            _selectionActionHintLabel.AutoEllipsis = true;
            _selectionActionHintLabel.Dock = DockStyle.Fill;
            _selectionActionHintLabel.Height = Font.Height + 4;
            _selectionActionHintLabel.Margin = Padding.Empty;
            _selectionActionHintLabel.ForeColor = OperatorTheme.Muted;
            _selectionActionHintLabel.TextChanged += delegate {
                _serviceToolTip.SetToolTip(_selectionActionHintLabel, _selectionActionHintLabel.Text);
            };
            context.Controls.Add(_selectionCaption, 0, 0);
            context.Controls.Add(_selectionActionHintLabel, 1, 0);
            panel.Controls.Add(context, 0, 2);
            return panel;
        }

        private void ConfigureGrid()
        {
            _grid.Dock = DockStyle.Fill;
            _grid.ReadOnly = true;
            _grid.AllowUserToAddRows = false;
            _grid.AllowUserToDeleteRows = false;
            _grid.AllowUserToResizeRows = false;
            _grid.MultiSelect = false;
            _grid.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
            _grid.RowHeadersVisible = false;
            _grid.AutoGenerateColumns = false;
            _grid.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.None;
            _grid.ScrollBars = ScrollBars.Both;
            _grid.AutoSizeRowsMode = DataGridViewAutoSizeRowsMode.AllCells;
            OperatorTheme.Grid(_grid);
            _grid.AccessibleName = "Обзор ККТ и ЛМ ЧЗ";
            _grid.AccessibleDescription = "Таблица зарегистрированных касс и состояния локальных модулей ЧЗ.";
            _grid.ColumnHeadersHeight = 35;
            _grid.RowTemplate.Height = 29;
            _grid.DefaultCellStyle.Padding = new Padding(4, 3, 3, 3);
            AddColumn("KktOrdinal", "№", 34);
            AddColumn("KktSerial", "Серийный № ККТ", 130);
            AddColumn("Organization", "Организация", 153);
            AddColumn("LmState", "ЛМ на ПК", 115, wrap: true);
            AddColumn("LmObservedState", "Состояние ЛМ", 115, "Состояние последней диагностики или чтения после инициализации.", wrap: true);
            AddColumn("KktInn", "ИНН", 104);
            AddColumn("KktServicePort", "Порт ЕСМ", 65);
            AddColumn("KktSoftwarePort", "Порт ПО", 65, "softPort для Frontol или другой кассовой программы.");
            AddColumn("DesiredLmEndpoint", "ЛМ ЧЗ · выбранный адрес", 128, wrap: true);
            AddColumn("LmEndpoint", "Адрес ЛМ по данным программы", 148, wrap: true);
            AddColumn("LmTargetState", "Применение адреса ЛМ", 128, wrap: true);
            AddColumn("ControllerEndpoint", "Контроллер для ЕСМ", 126, wrap: true);
            AddColumn("EsmLinkState", "Привязка к ЕСМ", 120, wrap: true);
            AddColumn("LmRole", "Тип", 90, "Базовый поставщицкий ЛМ или независимый клон.");
            AddColumn("LmInstallRoot", "Каталог ЛМ", 220, "Фактический каталог установки ЛМ ЧЗ.");
            AddColumn("LmOwnership", "Владение", 180, "Создан программой или сохранён как поставщицкий компонент.");
        }

        private void AddColumn(string name, string header, int width, string hint = "", bool wrap = false)
        {
            var column = new DataGridViewTextBoxColumn
            {
                Name = name, HeaderText = header, Width = width, ToolTipText = hint,
                ReadOnly = true, SortMode = DataGridViewColumnSortMode.NotSortable
            };
            column.DefaultCellStyle.WrapMode = wrap ? DataGridViewTriState.True : DataGridViewTriState.False;
            column.DefaultCellStyle.NullValue = "—";
            _grid.Columns.Add(column);
        }

        private static void ConfigureButton(Button button, string text)
        {
            OperatorTheme.Button(button, false);
            button.Text = text;
            button.AutoSize = true;
            button.Height = 29;
            button.Margin = new Padding(0, 0, 6, 2);
            button.Padding = Padding.Empty;
        }

    }
}
