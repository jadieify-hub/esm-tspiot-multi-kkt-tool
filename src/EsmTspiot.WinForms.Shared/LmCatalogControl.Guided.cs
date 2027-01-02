using System;
using System.Drawing;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace EsmTspiot.WinForms.Shared
{
    internal sealed partial class LmCatalogControl
    {
        private enum Page { Found, Address, Install }
        private Page _mode;
        private string _applied = "";
        private Label _connection, _decision, _hint;
        private Button _refreshList;
        private RadioButton _later;
        private TextBox _host, _port;
        private Control[] _views;
        private Button[] _tabs;
        private LmCatalogEntry _checkedAddress;
        private Button _addressAccess;
        private bool _checking;
        private bool _planned;
        private string _connectionText = "Подключение ЛМ не подтверждено";
        private string _unavailable;
        internal Action BackRequested;

        private LmCatalogEntry GridEntry
        {
            get { return _grid.CurrentRow == null ? null : _grid.CurrentRow.Tag as LmCatalogEntry; }
        }

        private void ConfigureSelectionGrid()
        {
            _grid.DefaultCellStyle.SelectionBackColor = OperatorTheme.Selection;
            _grid.DefaultCellStyle.SelectionForeColor = OperatorTheme.Ink;
            _grid.Columns[0].HeaderText = "Адрес ЛМ";
            _grid.Columns[0].FillWeight = 198;
            _grid.Columns[1].FillWeight = 110;
            _grid.Columns.Add(new DataGridViewLinkColumn {
                HeaderText = "", Text = "Сведения", UseColumnTextForLinkValue = true,
                AutoSizeMode = DataGridViewAutoSizeColumnMode.None, Width = 90, LinkColor = OperatorTheme.Blue,
                ActiveLinkColor = OperatorTheme.Blue, TrackVisitedState = false,
                LinkBehavior = LinkBehavior.HoverUnderline });
            _grid.CellContentClick += delegate(object sender, DataGridViewCellEventArgs e)
            {
                if (e.RowIndex >= 0 && e.ColumnIndex == 3) ShowDetails();
            };
            _grid.CellPainting += delegate(object sender, DataGridViewCellPaintingEventArgs e)
            {
                if (e.RowIndex < 0 || e.ColumnIndex != 0) return;
                e.Paint(e.ClipBounds, e.PaintParts);
                bool selected = e.RowIndex == _grid.CurrentCellAddress.Y;
                var circle = new Rectangle(e.CellBounds.Left + 5, e.CellBounds.Top + (e.CellBounds.Height - 14) / 2, 13, 13);
                using (var pen = new Pen(selected ? OperatorTheme.Blue : SystemColors.GrayText))
                {
                    e.Graphics.DrawEllipse(pen, circle);
                    circle.Inflate(-3, -3);
                    if (selected) e.Graphics.FillEllipse(pen.Brush, circle);
                }
                e.Handled = true;
            };
            _grid.Columns[0].DefaultCellStyle.Padding = new Padding(21, 2, 1, 2);
        }

        private static Label Caption(string text, bool strong = false)
        {
            var label = new Label { Text = text, AutoEllipsis = true, Dock = DockStyle.Fill,
                TextAlign = ContentAlignment.MiddleLeft, ForeColor = OperatorTheme.Ink, Margin = Padding.Empty };
            if (strong) label.Font = new Font("Segoe UI", 10F, FontStyle.Bold);
            return label;
        }

        private static Button PickerButton(string name, string text, Action action)
        {
            var button = new Button { Name = name, Text = text, FlatStyle = FlatStyle.Flat,
                ForeColor = OperatorTheme.Blue, BackColor = Color.White, Dock = DockStyle.Fill,
                Margin = Padding.Empty, UseVisualStyleBackColor = false };
            button.FlatAppearance.BorderSize = 0;
            button.FlatAppearance.MouseOverBackColor = OperatorTheme.Selection;
            button.Click += delegate { action(); };
            return button;
        }

        private Button BuildPicker(TableLayoutPanel found)
        {
            var root = new TableLayoutPanel { Dock = DockStyle.Fill, Margin = Padding.Empty, ColumnCount = 1, RowCount = 6 };
            root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            foreach (int height in new[] { 20, 31, 0, 22, 20, 35 })
                root.RowStyles.Add(height == 0 ? new RowStyle(SizeType.Percent, 100) : new RowStyle(SizeType.Absolute, height));
            _connection = Caption("Подключение ЛМ не подтверждено");
            root.Controls.Add(_connection, 0, 0);
            var tabs = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 3, Margin = Padding.Empty };
            _tabs = new Button[3];
            string[] names = { "Найденные ЛМ", "Ввести адрес", "Установить новый" };
            for (int i = 0; i < names.Length; i++)
            {
                int index = i;
                tabs.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 33.33F));
                var tab = _tabs[i] = PickerButton("lm-mode-" + i, names[i], () => SelectMode(index));
                tab.Paint += delegate(object sender, PaintEventArgs e)
                {
                    if ((int)_mode != index) return;
                    using (var brush = new SolidBrush(OperatorTheme.Blue))
                        e.Graphics.FillRectangle(brush, 0, tab.Height - 3, tab.Width, 3);
                };
                tabs.Controls.Add(tab, i, 0);
            }
            root.Controls.Add(tabs, 0, 1);
            found.Margin = Padding.Empty;
            found.RowStyles[0].Height = 27;
            _grid.Margin = Padding.Empty;
            _grid.ColumnHeadersHeight = _grid.RowTemplate.Height = Math.Max(25, _grid.DefaultCellStyle.Font.Height + 7);
            _grid.DefaultCellStyle.Padding = new Padding(6, 2, 6, 2);
            found.ColumnCount = 2;
            found.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 142));
            found.SetColumnSpan(_grid, 2);
            _refreshList = PickerButton("lm-refresh-list", "Обновить список", async delegate { await RefreshAsync(); });
            found.Controls.Add(_refreshList, 1, 0);
            var body = new Panel { Dock = DockStyle.Fill, Margin = Padding.Empty };
            _views = new Control[] { found, AddressView(), InstallView() };
            body.Controls.AddRange(_views);
            root.Controls.Add(body, 0, 2);
            _decision = Caption("", true);
            _hint = Caption("");
            root.Controls.Add(_decision, 0, 3);
            root.Controls.Add(_hint, 0, 4);
            var buttons = new TableLayoutPanel { Dock = DockStyle.Fill, Margin = new Padding(0, 4, 0, 0), ColumnCount = 3 };
            buttons.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 84));
            buttons.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            buttons.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 242));
            var back = PickerButton("lm-back", "Назад", delegate { if (BackRequested != null) BackRequested(); });
            back.FlatAppearance.BorderSize = 1;
            back.FlatAppearance.BorderColor = OperatorTheme.Line;
            buttons.Controls.Add(back, 0, 0);
            var primary = PickerButton("lm-continue", "", ContinuePicker);
            primary.Font = new Font("Segoe UI", 10F, FontStyle.Bold);
            primary.ForeColor = Color.White;
            primary.FlatAppearance.MouseOverBackColor = OperatorTheme.Navigation;
            primary.FlatAppearance.MouseDownBackColor = OperatorTheme.Navigation;
            buttons.Controls.Add(primary, 2, 0);
            root.Controls.Add(buttons, 0, 5);
            Controls.Add(root);
            SelectMode(0);
            return primary;
        }

        private Control AddressView()
        {
            var box = new TableLayoutPanel { Dock = DockStyle.Fill, AutoScroll = true, ColumnCount = 2, Margin = Padding.Empty };
            box.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 70));
            box.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 30));
            foreach (int height in new[] { 38, 26, 34, 36 }) box.RowStyles.Add(new RowStyle(SizeType.Absolute, height));
            var label = Caption("Укажите адрес ЛМ на этом ПК или на сервере.");
            box.Controls.Add(label, 0, 0);
            box.SetColumnSpan(label, 2);
            box.Controls.Add(Caption("IP-адрес или имя сервера"), 0, 1);
            box.Controls.Add(Caption("Порт API"), 1, 1);
            _host = new TextBox { Dock = DockStyle.Fill, Name = "lm-address-host", AccessibleName = "IP-адрес или имя сервера" };
            _port = new TextBox { Dock = DockStyle.Fill, Name = "lm-address-port", Text = "5995", AccessibleName = "Порт API" };
            box.Controls.Add(_host, 0, 2);
            box.Controls.Add(_port, 1, 2);
            _host.TextChanged += AddressChanged;
            _port.TextChanged += AddressChanged;
            _addressAccess = PickerButton("lm-address-access", "Логин и пароль для подключения…", EditCredentials);
            _addressAccess.TextAlign = ContentAlignment.MiddleLeft;
            box.Controls.Add(_addressAccess, 0, 3);
            box.SetColumnSpan(_addressAccess, 2);
            return box;
        }

        private Control InstallView()
        {
            var box = new TableLayoutPanel { Dock = DockStyle.Fill, AutoScroll = true, ColumnCount = 1, Margin = Padding.Empty };
            box.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            foreach (int height in new[] { 38, 32, 30, 32, 30 }) box.RowStyles.Add(new RowStyle(SizeType.Absolute, height));
            box.Controls.Add(Caption("Когда установить новый ЛМ на этом компьютере?", true), 0, 0);
            _later = new RadioButton { Checked = true, Text = "При следующей автоматической настройке",
                Dock = DockStyle.Fill, Name = "lm-install-later" };
            var now = new RadioButton { Text = "Сейчас", Dock = DockStyle.Fill, Name = "lm-install-now" };
            _later.CheckedChanged += delegate { UpdateSelection(); };
            box.Controls.Add(_later, 0, 1);
            box.Controls.Add(Caption("     Сохраним выбор для этой кассы. Установщик пока не нужен."), 0, 2);
            box.Controls.Add(now, 0, 3);
            box.Controls.Add(Caption("     Понадобится официальный файл MSI ЛМ ЧЗ."), 0, 4);
            return box;
        }

        private void SelectMode(int index)
        {
            _mode = (Page)index;
            for (int i = 0; i < _views.Length; i++)
            {
                _views[i].Visible = i == index;
                _tabs[i].BackColor = i == index ? OperatorTheme.GuidedSurface : Color.White;
                _tabs[i].ForeColor = i == index ? OperatorTheme.Blue : OperatorTheme.Ink;
                _tabs[i].Invalidate();
            }
            if (_use != null) UpdateSelection();
        }

        private void AddressChanged(object sender, EventArgs e)
        {
            _checkedAddress = null;
            UpdateSelection();
        }

        private string EnteredAddress()
        {
            return LmCatalog.Normalize(_host.Text.Trim() + ":" + _port.Text.Trim());
        }

        internal void MarkInstallPlanned()
        {
            _planned = true;
            _currentEndpoint = "";
            Render(null);
        }

        private async Task CheckAddressAsync()
        {
            string address = EnteredAddress();
            if (_checking || address.Length == 0) return;
            _checking = true;
            _checkedAddress = null;
            string context = _selectionContext;
            UpdateSelection();
            try
            {
                var link = new LmCatalogReference { Endpoint = address };
                var result = await _discovery.DiscoverAsync(new[] { link }, GetCredentials, CancellationToken.None,
                    onlyEndpoint: address);
                if (IsDisposed || context != _selectionContext || address != EnteredAddress()) return;
                _checkedAddress = result.Entries.FirstOrDefault(e => e.Endpoint == address);
                if (_checkedAddress == null) _checkedAddress = new LmCatalogEntry { Endpoint = address, CheckIssue = "ЛМ не найден" };
            }
            catch (Exception ex)
            {
                if (!LmCatalogDiscovery.IsSourceError(ex)) throw;
                if (!IsDisposed && context == _selectionContext && address == EnteredAddress())
                    _checkedAddress = new LmCatalogEntry { Endpoint = address, CheckIssue = "Не удалось проверить ЛМ. Проверьте адрес и доступ." };
            }
            finally
            {
                _checking = false;
                if (!IsDisposed) UpdateSelection();
            }
        }

        private async void ContinuePicker()
        {
            if (_mode == Page.Install)
            {
                if (_later.Checked) await PlanRequested();
                else await ApplyRequested(true);
                return;
            }
            if (_mode == Page.Found && SelectedModule == null) { SelectMode(1); return; }
            if (SelectedModule != null && SelectedModule.RequiresCredentials) { EditCredentials(); return; }
            if (_mode == Page.Address && !CanUseSelectedModule) { await CheckAddressAsync(); return; }
            if (CanUseSelectedModule) await ApplyRequested(false);
        }

        private void UpdatePicker(LmCatalogEntry item)
        {
            _connection.Text = _unavailable ?? (_connectionText + (_planned ? "  ·  Запланирован новый ЛМ" : ""));
            if (_unavailable != null)
            {
                _decision.Text = _hint.Text = "";
                _use.Enabled = false;
                _use.BackColor = OperatorTheme.Background;
                return;
            }
            _refreshList.Enabled = !_loading;
            _addressAccess.Enabled = !_checking && EnteredAddress().Length > 0;
            _status.Text = _loading ? "Обновляем список…" : _result.IsIncomplete ? "Найдены не все ЛМ" :
                Entries.Count == 0 ? "Модули не найдены" : "Найдено ЛМ: " + Entries.Count;
            if (!_loading && _mode == Page.Found && item != null && !string.IsNullOrEmpty(item.Endpoint))
                _status.Text += " · выбран " + item.Endpoint;
            string title, hint, action;
            bool enabled;
            if (_mode == Page.Install)
            {
                bool saved = _later.Checked && _planned;
                title = saved ? "Новый ЛМ запланирован для этой кассы" :
                    _later.Checked ? "Установка при следующей автонастройке" : "Установка нового ЛМ на этом ПК";
                hint = saved ? "Для установки откройте «Автоматически» и запустите настройку." :
                    _later.Checked ? "Текущая привязка сохранится до применения настройки." :
                    _loading ? "Ищем локальные модули…" :
                    DiscoveryIncomplete ? "Поиск не завершён. Обновите список на вкладке «Найденные ЛМ»." : "Выберите MSI и подтвердите установку.";
                action = saved ? "Выбор сохранён" : _later.Checked ? "Сохранить без установки" : "Установить сейчас…";
                enabled = !saved && (_later.Checked || !DiscoveryIncomplete);
            }
            else if (_mode == Page.Address && item == null)
            {
                title = _checking ? "Проверяем подключение…" : "Проверка не изменит подключение кассы";
                hint = EnteredAddress().Length > 0 || _host.TextLength == 0 ?
                    "Проверим связь с модулем и сверим ИНН кассы." : "Проверьте адрес и порт API (1024–65535).";
                action = "Проверить подключение";
                enabled = !_checking && EnteredAddress().Length > 0;
            }
            else if (item == null)
            {
                title = _loading ? "Ищем локальные модули…" : "Нет доступных модулей";
                hint = "Введите адрес установленного ЛМ или установите новый.";
                action = "Ввести адрес";
                enabled = !_loading;
            }
            else
            {
                title = (_mode == Page.Address ? "ЛМ " : "Выбран ЛМ ") + item.Endpoint +
                    (string.IsNullOrEmpty(item.Inn) ? "" : "  ·  ИНН " + item.Inn);
                hint = item.RequiresCredentials ? "ЛМ запросил логин и пароль. Проверьте данные для подключения." :
                    CanUseSelectedModule && !item.IsUnconfigured ? "Сохраним выбор и перейдём к следующему шагу." : SelectionReason(item, _inn);
                action = item.RequiresCredentials ? "Ввести логин и пароль…" :
                    _mode == Page.Address && !CanUseSelectedModule ? "Проверить ещё раз" : "Выбрать ЛМ и продолжить";
                enabled = !_loading && (item.RequiresCredentials || CanUseSelectedModule || _mode == Page.Address);
            }
            bool warning = false;
            if (_mode == Page.Found && item != null && !_loading)
            {
                var other = Entries.FirstOrDefault(e => e.Endpoint != item.Endpoint && e.IsAvailable &&
                    e.Inn == _inn && (e.ApiState == "initialization" || e.ApiState == "ready"));
                if (item.IsAvailable && !string.IsNullOrEmpty(item.Inn) && item.Inn != _inn)
                {
                    title = "Другой ИНН · " + item.Endpoint;
                    hint = "Касса " + _inn + " · ЛМ " + item.Inn + ". Для этой кассы модуль не подходит.";
                    warning = true;
                }
                else if (item.IsUnconfigured && other != null)
                {
                    title = "Для ИНН кассы уже есть ЛМ " + other.Endpoint;
                    hint = State(other) + ". ЛМ " + item.Endpoint + " ещё не инициализирован.";
                    warning = true;
                }
                else if (item.ApiState == "initialization" && item.IsAvailable)
                {
                    title = "Идёт инициализация ЛМ " + item.Endpoint;
                    hint = "Дождитесь готовности. Повторно запускать инициализацию не нужно.";
                }
            }
            _decision.ForeColor = warning ? OperatorTheme.Error :
                _mode == Page.Install && _later.Checked && _planned ? OperatorTheme.Green : OperatorTheme.Ink;
            _decision.Text = title;
            _hint.Text = hint;
            _use.Text = action;
            _use.Enabled = enabled;
            _use.BackColor = enabled ? OperatorTheme.Blue : OperatorTheme.Background;
        }
    }
}
