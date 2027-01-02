using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using EsmTspiot.Shared.Models;

namespace EsmTspiot.WinForms.Shared
{
    internal sealed partial class LmCatalogControl : UserControl
    {
        private readonly bool _selectionMode;
        private readonly LmCatalogAddressStore _store = LmCatalogAddressStore.CreateDefault();
        private readonly LmCatalogDiscovery _discovery;
        private readonly Dictionary<string, LmGatewayCredentials> _credentials =
            new Dictionary<string, LmGatewayCredentials>(StringComparer.Ordinal);
        private readonly Dictionary<string, string> _selectedByContext = new Dictionary<string, string>(StringComparer.Ordinal);
        private readonly DataGridView _grid = new DataGridView();
        private readonly Label _status = new Label();
        private readonly Button _use;
        private readonly Button _details;
        private readonly Button _access;
        private LmCatalogReference[] _references = new LmCatalogReference[0];
        private LmCatalogResult _result = new LmCatalogResult
        {
            Entries = new LmCatalogEntry[0],
            Issues = new string[0]
        };
        private CancellationTokenSource _refresh;
        private string _currentEndpoint = string.Empty;
        private string _selectionContext;
        private string _inn = string.Empty;
        private string _pendingSelection;
        private bool _rendering;
        private bool _loading;
        private bool _hasResult;
        private bool _awaitingRefresh;


        internal Func<bool, Task> ApplyRequested;
        internal Func<Task> PlanRequested;
        internal Func<string, LmGatewayCredentials> CredentialsForEndpoint { get; set; }
        internal IList<LmCatalogEntry> Entries { get { return _result.Entries; } }
        internal bool DiscoveryIncomplete { get { return !_hasResult || _loading || _result.IsIncomplete; } }

        internal LmCatalogEntry SelectedModule
        {
            get { return _mode == Page.Address ? _checkedAddress : GridEntry; }
        }

        internal bool CanUseSelectedModule
        {
            get
            {
                LmCatalogEntry selected = SelectedModule;
                return !_loading && _selectionMode && _mode != Page.Install && selected != null &&
                    (selected.CanUseFor(_inn) || (LmCatalog.IsRealInn(_inn) && selected.IsUnconfigured &&
                        (!LmCatalog.IsRealInn(selected.InventoryInn) || selected.InventoryInn == _inn)));
            }
        }

        internal LmCatalogControl(bool selectionMode)
        {
            _selectionMode = selectionMode;
            _discovery = new LmCatalogDiscovery(_store);
            Dock = DockStyle.Fill;

            var layout = new TableLayoutPanel { Dock = DockStyle.Fill, RowCount = 3, ColumnCount = 1 };
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 36F));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));

            _status.Dock = DockStyle.Fill;
            _status.AutoEllipsis = true;
            _status.TextAlign = ContentAlignment.MiddleLeft;
            _status.Text = "Поиск ЛМ ЧЗ";
            layout.Controls.Add(_status, 0, 0);

            _grid.Name = "lm-grid";
            _grid.Dock = DockStyle.Fill;
            _grid.RowHeadersVisible = false;
            _grid.AllowUserToAddRows = false;
            _grid.AllowUserToDeleteRows = false;
            _grid.AllowUserToResizeRows = false;
            _grid.BackgroundColor = SystemColors.Window;
            _grid.ReadOnly = true;
            _grid.MultiSelect = false;
            _grid.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
            _grid.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill;
            _grid.AutoGenerateColumns = false;
            OperatorTheme.Grid(_grid);
            _grid.DefaultCellStyle.SelectionBackColor = OperatorTheme.Blue;
            _grid.DefaultCellStyle.SelectionForeColor = Color.White;
            _grid.AccessibleName = "Известные локальные модули";
            _grid.SizeChanged += delegate { RevealSelectedModule(); };
            _grid.VisibleChanged += delegate { RevealSelectedModule(); };
            AddColumn("Модуль", 168);
            AddColumn("ИНН по ЛМ", 105);
            AddColumn("Состояние", 150);
            if (selectionMode) ConfigureSelectionGrid();
            else
            {
                AddColumn("Версия", 75);
                AddColumn("Синхронизация", 95);
                AddColumn("Кассы", 45);
            }
            _grid.CurrentCellChanged += delegate
            {
                if (_rendering) return;
                if (_selectionContext != null && SelectedModule != null)
                    _selectedByContext[_selectionContext] = RowKey(SelectedModule);
                UpdateSelection();
            };
            _grid.CellDoubleClick += delegate(object sender, DataGridViewCellEventArgs args)
            {
                if (args.RowIndex >= 0 && (!_selectionMode || args.ColumnIndex != 3)) ShowDetails();
            };
            layout.Controls.Add(_grid, 0, 1);
            if (selectionMode)
            {
                _use = BuildPicker(layout);
                UpdateSelection();
                return;
            }

            var actions = new FlowLayoutPanel
            {
                Dock = DockStyle.Fill,
                WrapContents = true,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                Padding = new Padding(0, 0, 0, 3),
                Margin = Padding.Empty
            };
            SizeChanged += delegate { actions.MaximumSize = new Size(Math.Max(1, ClientSize.Width), 0); };
            AddButton(actions, "Добавить по адресу", AddAddress);
            AddButton(actions, "Обновить", async delegate { await RefreshAsync(); });
            _access = AddButton(actions, "Доступ…", EditCredentials);
            _details = AddButton(actions, "Связанные кассы…", ShowDetails);
            layout.Controls.Add(actions, 0, 2);
            Controls.Add(layout);
            UpdateSelection();
        }

        internal void ShowUnavailable(string reason)
        {
            if (!_selectionMode) { Enabled = false; _status.Text = reason; return; }
            _unavailable = reason;
            _checkedAddress = null;
            foreach (var tab in _tabs) tab.Enabled = false;
            foreach (var view in _views) view.Visible = false;
            UpdateSelection();
        }

        internal void SetContext(string inn, string currentEndpoint, IEnumerable<LmCatalogReference> references,
            string selectionContext = null, string applied = null, string confirmed = null, bool planned = false)
        {
            string normalizedInn = (inn ?? string.Empty).Trim();
            string endpoint = LmCatalog.Normalize(currentEndpoint);
            bool contextChanged = !string.Equals(selectionContext, _selectionContext, StringComparison.Ordinal);
            bool selectionChanged = contextChanged || normalizedInn != _inn || endpoint != _currentEndpoint;
            bool assignmentChanged = endpoint != _currentEndpoint;
            _selectionContext = selectionContext;
            _inn = normalizedInn;
            if (_selectionMode)
            {
                _applied = LmCatalog.Normalize(confirmed);
                bool verified = _applied.Length > 0;
                if (!verified) _applied = LmCatalog.Normalize(applied);
                _connectionText = _applied.Length == 0 ? "Подключение ЛМ не подтверждено" :
                    (verified ? "ЕСМ подтвердил ЛМ " + _applied : "Контроллер настроен на " + _applied + " · ЕСМ не подтвердил адрес");
                _planned = planned;
                if (_unavailable != null)
                {
                    _unavailable = null;
                    foreach (var tab in _tabs) tab.Enabled = true;
                    SelectMode((int)_mode);
                }
                if (contextChanged)
                {
                    _host.Clear();
                    _port.Text = "5995";
                    _later.Checked = true;
                    SelectMode(planned ? 2 : 0);
                }
            }
            _currentEndpoint = endpoint;
            _references = references == null ? new LmCatalogReference[0] : references.ToArray();
            if (endpoint.Length > 0 && !_references.Any(reference => LmCatalog.Normalize(reference.Endpoint) == endpoint))
                _references = _references.Concat(new[] { new LmCatalogReference { Endpoint = endpoint } }).ToArray();
            if (selectionChanged)
            {
                if (_loading) _awaitingRefresh = true;
                string draft;
                _pendingSelection = contextChanged && selectionContext != null &&
                    _selectedByContext.TryGetValue(selectionContext, out draft) ? draft : endpoint;
                if (assignmentChanged && !contextChanged && selectionContext != null)
                    _selectedByContext.Remove(selectionContext);
                Render(_pendingSelection, true);
            }
            else if (_selectionMode) UpdateSelection();
        }

        internal LmGatewayCredentials GetCredentials(string endpoint)
        {
            LmGatewayCredentials value;
            string normalized = LmCatalog.Normalize(endpoint);
            if (!_credentials.TryGetValue(normalized, out value))
                value = CredentialsForEndpoint == null ? null : CredentialsForEndpoint(normalized);
            return value == null ? null : new LmGatewayCredentials { Login = value.Login, Password = value.Password };
        }

        internal async Task RefreshAsync()
        {
            if (_loading || IsDisposed) return;
            _loading = true;

            LmCatalogEntry[] previousEntries = _result.Entries.ToArray();
            var cancellation = new CancellationTokenSource();
            _refresh = cancellation;
            var progress = new Progress<LmCatalogResult>(partial =>
            {
                if (!ReferenceEquals(_refresh, cancellation) || IsDisposed) return;
                _result = partial;
                RetainLastStatus(previousEntries);
                Render(_pendingSelection);
            });
            UpdateSelection();
            try
            {
                LmCatalogResult fresh = await _discovery.DiscoverAsync(_references, GetCredentials, cancellation.Token, progress);
                if (IsDisposed) return;
                _result = fresh;
                _hasResult = true;
                RetainLastStatus(previousEntries);
            }
            catch (OperationCanceledException)
            {
                if (!cancellation.IsCancellationRequested) throw;
            }
            finally
            {
                _refresh = null;
                _loading = false;
                cancellation.Dispose();
                if (!IsDisposed)
                {
                    Render(_pendingSelection);
                    if (!_awaitingRefresh) _pendingSelection = null;
                }
            }
            if (_awaitingRefresh && !IsDisposed)
            {
                _awaitingRefresh = false;
                await RefreshAsync();
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && _refresh != null) _refresh.Cancel();
            base.Dispose(disposing);
        }

        private void RetainLastStatus(IEnumerable<LmCatalogEntry> previous)
        {
            var known = previous.Where(item => !string.IsNullOrEmpty(item.Endpoint) && item.ObservedAt.HasValue)
                .ToDictionary(item => item.Endpoint, StringComparer.Ordinal);
            foreach (LmCatalogEntry item in _result.Entries)
            {
                LmCatalogEntry old;
                if (item.IsAvailable || string.IsNullOrEmpty(item.Endpoint) ||
                    !known.TryGetValue(item.Endpoint, out old) || item.InstanceId != old.InstanceId) continue;
                item.Inn = old.Inn;
                item.Version = old.Version;
                item.ApiState = old.ApiState;
                item.LastSync = old.LastSync;
                item.ObservedAt = old.ObservedAt;
                item.ApiInstanceId = old.ApiInstanceId;
            }
        }

        private void Render(string requested, bool resetSelection = false)
        {
            LmCatalogEntry existing = GridEntry;
            string selected = resetSelection || !string.IsNullOrEmpty(requested) ? requested :
                existing != null ? RowKey(existing) : _currentEndpoint;
            int scroll = _grid.FirstDisplayedScrollingRowIndex;
            var sorted = Entries.OrderByDescending(item => item.CanUseFor(_inn))
                .ThenByDescending(item => item.IsAvailable && item.Inn == _inn)
                .ThenByDescending(item => item.IsUnconfigured && LmCatalog.IsRealInn(_inn))
                .ThenByDescending(item => item.IsAvailable)
                .ThenBy(item => item.Endpoint, StringComparer.Ordinal);
            var proposed = Entries.Where(item => item.CanUseFor(_inn)).Take(2).ToList();
            _rendering = true;
            try
            {
                _grid.Rows.Clear();
                int selectedIndex = -1;
                foreach (LmCatalogEntry item in sorted)
                {
                    string caption = Value(item.Endpoint);
                    if (_selectionMode && _applied.Length > 0 && item.Endpoint == _applied)
                        caption += " · у кассы";
                    else if (item.Endpoint == _currentEndpoint && _currentEndpoint.Length > 0)
                        caption += " · сохранён";
                    else if (_selectionMode && proposed.Count == 1 && proposed[0] == item)
                        caption += " · подходит";
                    if (!string.IsNullOrEmpty(item.ServiceName) && string.IsNullOrEmpty(item.Endpoint))
                        caption = item.ServiceName + " · порт неизвестен";

                    string inn = Value(item.Inn);
                    if (item.IsUnconfigured) inn = "Не задан";
                    else if (!item.IsAvailable) inn = "Нет ответа";
                    else if (item.ObservedAt.HasValue && !item.IsAvailable && !string.IsNullOrEmpty(item.Inn))
                        inn += " *";

                    int index = _selectionMode ? _grid.Rows.Add(caption, inn, item.RequiresCredentials ? "Нужен пароль" : State(item)) :
                        _grid.Rows.Add(caption, inn, State(item), Value(item.Version), FormatDate(item.LastSync), CountKkts(item));
                    DataGridViewRow row = _grid.Rows[index];
                    row.Tag = item;
                    if (LmCatalog.IsRealInn(_inn) && !string.IsNullOrEmpty(item.Inn) && item.Inn != _inn)
                    {
                        row.Cells[1].Style.ForeColor = row.Cells[1].Style.SelectionForeColor = OperatorTheme.Error;
                        row.Cells[1].ToolTipText = "ИНН кассы " + _inn + " не совпадает с ИНН модуля.";
                    }
                    else row.Cells[1].ToolTipText = item.IsUnconfigured && !string.IsNullOrEmpty(item.InventoryInn)
                        ? "План MultiKKT для ИНН " + item.InventoryInn + ". Сам ЛМ ещё не сообщил ИНН." : "";
                    row.Cells[2].Style.ForeColor = !item.IsAvailable ? OperatorTheme.Warning :
                        item.CanUseFor(_inn) ? OperatorTheme.Green : OperatorTheme.Ink;
                    row.Cells[0].ToolTipText = item.Origin + " · " + Value(item.ServiceName);
                    row.Cells[2].ToolTipText = SelectionReason(item, _inn);
                    if (RowKey(item) == selected) selectedIndex = index;
                }
                if (_grid.Rows.Count > 0)
                {
                    _grid.CurrentCell = _grid.Rows[selectedIndex >= 0 ? selectedIndex : 0].Cells[0];
                    if (scroll >= 0 && scroll < _grid.Rows.Count)
                        _grid.FirstDisplayedScrollingRowIndex = scroll;
                }
            }
            finally { _rendering = false; }
            RevealSelectedModule();
            UpdateSelection();
        }

        private void RevealSelectedModule()
        {
            if (_rendering || !_grid.Visible || _grid.CurrentRow == null || _grid.IsDisposed) return;
            int current = _grid.CurrentRow.Index;
            int first = _grid.FirstDisplayedScrollingRowIndex;
            int count = _grid.DisplayedRowCount(false);
            if (first < 0 || count == 0) return;
            if (current < first) _grid.FirstDisplayedScrollingRowIndex = current;
            else if (current >= first + count) _grid.FirstDisplayedScrollingRowIndex = current - count + 1;
        }

        private void UpdateSelection()
        {
            LmCatalogEntry selected = SelectedModule;
            if (_selectionMode)
            {
                UpdatePicker(selected);
                return;
            }
            _details.Enabled = selected != null || _result.IsIncomplete;
            _access.Enabled = selected != null && !string.IsNullOrEmpty(selected.Endpoint);
            string selection = selected == null ? "" : SelectionReason(selected, _inn);
            _status.Text = (_loading ? "Обновляем список и состояние ЛМ…" :
                _result.IsIncomplete ? "Поиск завершён частично. Причины в подробностях." :
                selected == null ? (_hasResult ? "ЛМ не найдены. Можно добавить адрес." : "Поиск ЛМ ЧЗ") :
                selection);
        }

        private static string SelectionReason(LmCatalogEntry item, string inn)
        {
            if (item.CanUseFor(inn)) return "Совпадает ИНН, ЛМ готов.";
            if (item.IsUnconfigured)
                return LmCatalog.IsRealInn(inn) && LmCatalog.IsRealInn(item.InventoryInn) && item.InventoryInn != inn
                    ? "По инвентарю ЛМ выделен другому ИНН."
                    : "ЛМ требует первоначальной настройки.";
            if (item.IsAvailable && LmCatalog.IsRealInn(inn) &&
                !string.IsNullOrEmpty(item.Inn) && item.Inn != inn)
                return "ЛМ обслуживает другой ИНН.";
            if (item.IsAvailable && string.IsNullOrEmpty(item.Inn)) return "ИНН ЛМ не подтверждён.";
            return State(item);
        }

        internal static string State(LmCatalogEntry item)
        {
            if (!item.IsAvailable)
                return (item.CheckIssue ?? item.ServiceState ?? "Нет сведений") +
                    (item.ObservedAt.HasValue ? " *" : "");
            switch (item.ApiState)
            {
                case "ready": return "Готов к работе";
                case "initialization": return "Идёт инициализация";
                case "sync_error": return "Ошибка синхронизации";
                case "not_configured": return "Не инициализирован";
                default: return "Состояние API неизвестно";
            }
        }

        private static string Value(string text)
        {
            return string.IsNullOrWhiteSpace(text) ? "Нет сведений" : text;
        }

        private static string FormatDate(DateTimeOffset? date)
        {
            return date.HasValue ? date.Value.ToLocalTime().ToString("g") : "Нет сведений";
        }

        private static int CountKkts(LmCatalogEntry item)
        {
            return item.RelatedKkts == null ? 0 : item.RelatedKkts.Select(link => link.KktSerial).Distinct().Count();
        }

        private static string RowKey(LmCatalogEntry item)
        {
            return string.IsNullOrEmpty(item.Endpoint) ? item.ServiceName : item.Endpoint;
        }

        private void AddColumn(string caption, int weight)
        {
            _grid.Columns.Add(new DataGridViewTextBoxColumn
            {
                HeaderText = caption,
                FillWeight = weight,
                SortMode = DataGridViewColumnSortMode.NotSortable
            });
        }

        private static Button AddButton(FlowLayoutPanel panel, string caption, Action clicked)
        {
            var button = new Button { Text = caption, AutoSize = true, Margin = new Padding(0, 3, 5, 0),
                FlatStyle = FlatStyle.Flat, BackColor = Color.White, ForeColor = OperatorTheme.Ink,
                Padding = new Padding(2, 1, 2, 1) };
            button.FlatAppearance.BorderColor = OperatorTheme.Line;
            button.FlatAppearance.MouseOverBackColor = OperatorTheme.Selection;
            button.Click += delegate { clicked(); };
            panel.Controls.Add(button);
            return button;
        }

        private async void AddAddress()
        {
            using (var dialog = new LmCatalogInputDialog("Добавить ЛМ по адресу", "Имя узла или IPv4", "Порт API", false))
            {
                dialog.SecondValue = "5995";
                dialog.ValidateValues = (host, port) => LmCatalog.Normalize(host.Trim() + ":" + port.Trim()).Length > 0
                    ? null : "Проверьте имя узла и порт API (1024–65535).";
                if (dialog.ShowDialog(this) != DialogResult.OK) return;
                string endpoint = dialog.FirstValue.Trim() + ":" + dialog.SecondValue.Trim();
                try
                {
                    _pendingSelection = await Task.Run(() => _store.Add(endpoint));
                }
                catch (Exception ex)
                {
                    if (!LmCatalogDiscovery.IsSourceError(ex)) throw;
                    MessageBox.Show(this, "Не удалось сохранить адрес ЛМ. Проверьте доступ к файлу адресов.",
                        "Добавление ЛМ", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return;
                }
            }
            if (_loading)
            {
                _awaitingRefresh = true;
                return;
            }
            await RefreshAsync();
        }



        private async void EditCredentials()
        {
            var item = SelectedModule;
            string endpoint = _mode == Page.Address ? EnteredAddress() : item == null ? "" : item.Endpoint;
            if (string.IsNullOrEmpty(endpoint)) return;
            using (var dialog = new LmCatalogInputDialog("Доступ к ЛМ " + endpoint, "Логин", "Пароль", true))
            {
                LmGatewayCredentials current = GetCredentials(endpoint);
                if (current != null) dialog.FirstValue = current.Login;
                dialog.ValidateValues = (login, password) =>
                    string.IsNullOrWhiteSpace(login) || login.Contains(":") || string.IsNullOrEmpty(password) ?
                    "Введите логин и пароль для проверки ЛМ." : null;
                if (dialog.ShowDialog(this) != DialogResult.OK) return;
                _credentials[endpoint] = new LmGatewayCredentials
                {
                    Login = dialog.FirstValue.Trim(),
                    Password = dialog.SecondValue
                };
            }
            if (_mode == Page.Address) { await CheckAddressAsync(); return; }
            if (_loading)
            {
                _awaitingRefresh = true;
                return;
            }
            await RefreshAsync();
        }

        private void ShowDetails()
        {
            LmCatalogEntry item = SelectedModule;
            var lines = new List<string>();
            if (item != null)
            {
                lines.Add("Адрес  " + Value(item.Endpoint));
                lines.Add("Источник  " + item.Origin);
                lines.Add("Служба  " + Value(item.ServiceName));
                lines.Add("ИНН по API  " + Value(item.Inn));
                lines.Add("ИНН по учёту  " + Value(item.InventoryInn));
                lines.Add("Версия  " + Value(item.Version));
                lines.Add("Состояние  " + State(item));
                lines.Add("Последняя синхронизация  " + FormatDate(item.LastSync));
                lines.Add("Ответ API получен  " + FormatDate(item.ObservedAt));
                if (!item.IsAvailable && item.ObservedAt.HasValue) lines.Add("* Показаны последние известные данные.");
                lines.Add("");
                lines.Add("Назначения в программе");
                AddRelatedKkts(lines, item, false);
                lines.Add("");
                lines.Add("Подтверждённые подключения");
                AddRelatedKkts(lines, item, true);
            }
            if (_result.IsIncomplete)
            {
                lines.Add("");
                lines.Add("Источники с ошибками чтения");
                lines.AddRange(_result.Issues);
                lines.Add("Обновите список или добавьте ЛМ по известному адресу.");
            }
            using (var dialog = new Form
            {
                Text = "Сведения о локальном модуле",
                StartPosition = FormStartPosition.CenterParent,
                ClientSize = new Size(490, 355),
                ShowInTaskbar = false,
                MinimizeBox = false,
                MaximizeBox = false
            })
            {
                var text = new TextBox
                {
                    Dock = DockStyle.Fill,
                    ReadOnly = true,
                    Multiline = true,
                    ScrollBars = ScrollBars.Vertical,
                    Text = string.Join(Environment.NewLine, lines.ToArray())
                };
                var close = new Button { Text = "Закрыть", Dock = DockStyle.Bottom, DialogResult = DialogResult.OK };
                dialog.Controls.Add(text);
                dialog.Controls.Add(close);
                dialog.CancelButton = close;
                dialog.ShowDialog(this);
            }
        }

        private static void AddRelatedKkts(List<string> lines, LmCatalogEntry item, bool confirmed)
        {
            string[] kkts = item.RelatedKkts == null ? new string[0] :
                item.RelatedKkts.Where(link => link.IsConfirmed == confirmed).Select(link => link.KktSerial).ToArray();
            lines.AddRange(kkts.Length == 0 ? new[] { "Нет сведений" } : kkts);
        }
    }

    internal sealed class LmCatalogInputDialog : Form
    {
        private readonly TextBox _first = new TextBox { Dock = DockStyle.Fill };
        private readonly TextBox _second = new TextBox { Dock = DockStyle.Fill };
        private readonly Label _error = new Label { Dock = DockStyle.Fill, ForeColor = Color.Firebrick };
        internal string FirstValue { get { return _first.Text; } set { _first.Text = value; } }
        internal string SecondValue { get { return _second.Text; } set { _second.Text = value; } }
        internal Func<string, string, string> ValidateValues { get; set; }

        internal LmCatalogInputDialog(string caption, string firstLabel, string secondLabel, bool password)
        {
            Text = caption;
            StartPosition = FormStartPosition.CenterParent;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            ShowInTaskbar = false;
            AutoScaleMode = AutoScaleMode.Font;
            ClientSize = new Size(355, 138);
            _second.UseSystemPasswordChar = password;
            _first.AccessibleName = firstLabel;
            _second.AccessibleName = secondLabel;
            var layout = new TableLayoutPanel
            {
                Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 4, Padding = new Padding(9)
            };
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 120));
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 28));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 28));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 29));
            layout.Controls.Add(new Label { Text = firstLabel, AutoSize = true }, 0, 0);
            layout.Controls.Add(_first, 1, 0);
            layout.Controls.Add(new Label { Text = secondLabel, AutoSize = true }, 0, 1);
            layout.Controls.Add(_second, 1, 1);
            layout.Controls.Add(_error, 0, 2);
            layout.SetColumnSpan(_error, 2);
            var actions = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.RightToLeft };
            var cancel = new Button { Text = "Отмена", DialogResult = DialogResult.Cancel };
            var confirm = new Button { Text = password ? "Проверить" : "Сохранить" };
            confirm.Click += delegate
            {
                string error = ValidateValues == null ? null : ValidateValues(FirstValue, SecondValue);
                if (error == null) DialogResult = DialogResult.OK;
                else _error.Text = error;
            };
            actions.Controls.Add(cancel);
            actions.Controls.Add(confirm);
            layout.Controls.Add(actions, 0, 3);
            layout.SetColumnSpan(actions, 2);
            Controls.Add(layout);
            AcceptButton = confirm;
            CancelButton = cancel;
        }
    }
}
