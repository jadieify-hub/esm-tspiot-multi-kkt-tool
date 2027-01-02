using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Button = EsmTspiot.WinForms.Shared.OperatorButton;
using EsmTspiot.Shared.Logging;
using EsmTspiot.Shared.Models;
using EsmTspiot.Shared.Services;

namespace EsmTspiot.WinForms.Shared
{
    // Выделенный компьютер под ЛМ ЧЗ: несколько экземпляров по номерам,
    // без ЕСМ и ККТ; кассы обращаются к ним по сети через свои контроллеры.
    public sealed partial class LmGatewayPage
    {
        private const uint ServiceRunningState = 4;

        public void ShowLocalModuleServer(IWin32Window owner)
        {
            if (_running || _hostBusy)
            {
                MessageBox.Show(
                    owner,
                    "Дождитесь завершения текущей операции.",
                    "Сервер ЛМ ЧЗ",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Information);
                return;
            }
            using (Form dialog = BuildLocalModuleServerWindow(ReadServerTable))
                dialog.ShowDialog(owner);
        }

        private Form BuildLocalModuleServerWindow(Func<CancellationToken, ListViewItem[]> readRows)
        {
            var dialog = new Form();
            dialog.Text = "Сервер ЛМ ЧЗ";
            dialog.Icon = OperatorTheme.AppIcon;
            dialog.StartPosition = FormStartPosition.CenterParent;
            dialog.FormBorderStyle = FormBorderStyle.Sizable;
            dialog.MinimizeBox = false;
            dialog.ShowInTaskbar = false;
            dialog.ClientSize = new Size(780, 480);
            dialog.MinimumSize = new Size(640, 400);
            dialog.Font = new Font("Segoe UI", 10F);
            dialog.ForeColor = OperatorTheme.Ink;
            dialog.BackColor = OperatorTheme.Surface;

            TableLayoutPanel layout = new TableLayoutPanel();
            layout.Dock = DockStyle.Fill;
            layout.Padding = new Padding(OperatorTheme.WorkspaceInset);
            layout.ColumnCount = 1;
            layout.RowCount = 6;
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            dialog.Controls.Add(layout);

            Label intro = new Label();
            intro.AutoSize = true;
            intro.Dock = DockStyle.Fill;
            intro.Margin = new Padding(0, 0, 0, OperatorTheme.SectionGap);
            intro.Text =
                "Этот компьютер держит ЛМ ЧЗ для касс. ИНН здесь не нужен: " +
                "экземпляры идут по номерам, ИНН ЛМ получит при " +
                "инициализации. На кассе укажите адрес нужного ЛМ из " +
                "таблицы. Правило брандмауэра открывает порт API для " +
                "локальной подсети во всех профилях сети.";
            layout.Controls.Add(intro, 0, 0);

            FlowLayoutPanel msiRow = CreateServerRow();
            Button selectMsi = new Button();
            selectMsi.AutoSize = true;
            selectMsi.Text = "Выбрать MSI ЛМ ЧЗ...";
            Label msiLabel = new Label();
            msiLabel.AutoSize = true;
            msiLabel.Margin = new Padding(0, OperatorTheme.SectionGap, 0, 0);
            msiRow.Controls.Add(selectMsi);
            msiRow.Controls.Add(msiLabel);
            layout.Controls.Add(msiRow, 0, 1);

            FlowLayoutPanel countRow = CreateServerRow();
            Label countLabel = new Label();
            countLabel.AutoSize = true;
            countLabel.Margin = new Padding(0, OperatorTheme.SectionGap, OperatorTheme.SectionGap, 0);
            countLabel.Text = "Сколько ЛМ нужно:";
            NumericUpDown count = new NumericUpDown();
            count.Minimum = 0;
            count.Maximum = LocalModuleServerKey.MaximumCount;
            count.Width = 60;
            count.Margin = new Padding(0, OperatorTheme.ControlGap, OperatorTheme.SectionGap, 0);
            Button apply = new Button();
            apply.AutoSize = true;
            apply.Text = "Установить / привести к числу";
            Button removeAll = new Button();
            removeAll.AutoSize = true;
            removeAll.Text = "Удалить все ЛМ сервера";
            countRow.Controls.Add(countLabel);
            countRow.Controls.Add(count);
            countRow.Controls.Add(apply);
            countRow.Controls.Add(removeAll);
            layout.Controls.Add(countRow, 0, 2);

            ListView table = new ListView();
            table.Dock = DockStyle.Fill;
            table.Margin = Padding.Empty;
            table.View = View.Details;
            table.FullRowSelect = true;
            table.GridLines = true;
            table.HideSelection = false;
            table.Columns.Add("№", 40);
            table.Columns.Add("Службы", 170);
            table.Columns.Add("Порт API", 80);
            table.Columns.Add("Адрес для касс", 200);
            table.Columns.Add("Состояние", 240);
            layout.Controls.Add(table, 0, 3);

            Label status = new Label();
            status.AutoSize = true;
            status.Dock = DockStyle.Fill;
            status.Margin = new Padding(0, OperatorTheme.ControlGap, 0, 0);
            layout.Controls.Add(status, 0, 4);

            Button close = new Button();
            close.AutoSize = true;
            close.Text = "Закрыть";
            close.DialogResult = DialogResult.Cancel;
            Button copy = new Button();
            copy.AutoSize = true;
            copy.Text = "Скопировать адреса";
            Button reload = new Button();
            reload.AutoSize = true;
            reload.Text = "Обновить";
            foreach (Button button in new[] { selectMsi, apply, removeAll, close, copy, reload })
            {
                OperatorTheme.Button(button, button == apply);
                button.Height = 29;
                button.Margin = new Padding(0, 0, OperatorTheme.SectionGap, OperatorTheme.ControlGap);
            }
            layout.Controls.Add(OperatorTheme.DialogActions(close, copy, reload), 0, 5);
            dialog.CancelButton = close;

            bool busy = false;
            Action showMsi = delegate
            {
                msiLabel.Text = _localModuleInstallerSelection == null
                    ? "Для установки и проверки служб выберите MSI ЛМ ЧЗ."
                    : _localModuleInstallerSelection.FileName +
                        " | версия " +
                        _localModuleInstallerSelection.ProductVersion;
            };
            var timer = new System.Windows.Forms.Timer { Interval = 5000 };
            var lifetime = new CancellationTokenSource();
            CancellationToken windowCancellation = lifetime.Token;
            DateTime? lastUpdated = null;
            string lastOutcome = null;
            string previousError = null;
            count.Enabled = apply.Enabled = copy.Enabled = removeAll.Enabled = false;
            status.Text = "Чтение списка ЛМ…";
            Func<Task> reloadTable = async delegate
            {
                try
                {
                    ListViewItem[] rows = await Task.Run(() => readRows(windowCancellation), windowCancellation);
                    if (windowCancellation.IsCancellationRequested || busy) return;
                    UpdateServerTable(table, rows);
                    if (!lastUpdated.HasValue) count.Value = Math.Min(rows.Length, count.Maximum);
                    lastUpdated = DateTime.Now;
                    previousError = null;
                    count.Enabled = apply.Enabled = true;
                    copy.Enabled = rows.Length > 0;
                    removeAll.Enabled = rows.Any(row => LocalModuleServerKey.IsServerKey(row.Name));
                    status.Text = (string.IsNullOrEmpty(lastOutcome) ? "" : lastOutcome + "\r\n") +
                        (rows.Length == 0 ? "ЛМ сервера не найдены." : "ЛМ в списке: " + rows.Length + ".") +
                        " Обновлено в " + lastUpdated.Value.ToString("HH:mm:ss") + ".";
                }
                catch (Exception ex)
                {
                    if (windowCancellation.IsCancellationRequested || busy) return;
                    if (!(ex is System.IO.IOException) && !(ex is System.IO.InvalidDataException) &&
                        !(ex is UnauthorizedAccessException) && !(ex is ArgumentException) &&
                        !(ex is System.ComponentModel.Win32Exception) &&
                        !(ex is System.Security.SecurityException)) throw;
                    apply.Enabled = removeAll.Enabled = false;
                    string error = "Не удалось обновить список ЛМ: " + SensitiveDataMasker.Mask(ex.Message);
                    status.Text = (string.IsNullOrEmpty(lastOutcome) ? "" : lastOutcome + "\r\n") + error +
                        (lastUpdated.HasValue ? " Данные на " + lastUpdated.Value.ToString("HH:mm:ss") + "." : "");
                    if (previousError != error) Log(error + "\r\n");
                    previousError = error;
                }
            };
            Task activeRead = Task.FromResult(0);
            Func<Task> requestRefresh = delegate
            {
                if (activeRead.IsCompleted && !busy && !windowCancellation.IsCancellationRequested) activeRead = reloadTable();
                return activeRead;
            };
            Func<int, Task> run = async delegate(int target)
            {
                if (busy) return;
                busy = true;
                string outcome = null;
                count.Enabled = copy.Enabled = false;
                apply.Enabled = removeAll.Enabled = selectMsi.Enabled =
                    reload.Enabled = close.Enabled = false;
                status.Text = "Выполняется; " + ElevationHint() + "...";
                try
                {
                    await activeRead;
                    await RunOperationAsync(
                        async delegate(CancellationToken cancellation)
                        {
                            outcome = await ApplyServerLocalModuleCountAsync(
                                dialog, target, cancellation);
                        },
                        "Сервер ЛМ ЧЗ: " + ElevationHint() + "...");
                }
                finally
                {
                    busy = false;
                    selectMsi.Enabled = reload.Enabled = close.Enabled = true;
                    count.Enabled = true;
                    RefreshServiceInventory();
                    count.Value = target;
                    lastOutcome = outcome ?? _statusLabel.Text;
                }
                await requestRefresh();
            };

            selectMsi.Click += delegate
            {
                SelectLocalModuleInstaller(dialog);
                showMsi();
            };
            apply.Click += async delegate
            {
                await run((int)count.Value);
            };
            removeAll.Click += async delegate
            {
                await run(0);
            };
            reload.Click += async delegate { await requestRefresh(); };
            copy.Click += delegate
            {
                string text = FormatServerAddresses(table.Items);
                if (text.Length == 0)
                {
                    status.Text = "Копировать нечего: ЛМ сервера не установлены.";
                    return;
                }
                Clipboard.SetText(text);
                status.Text = "Адреса скопированы.";
            };
            dialog.FormClosing += delegate(object sender, FormClosingEventArgs e)
            {
                if (busy) e.Cancel = true;
            };

            showMsi();
            timer.Tick += async delegate { if (activeRead.IsCompleted) await requestRefresh(); };
            dialog.Load += async delegate { timer.Start(); await requestRefresh(); };
            dialog.FormClosed += delegate { lifetime.Cancel(); timer.Stop(); };
            dialog.Disposed += delegate
            {
                if (!windowCancellation.IsCancellationRequested) lifetime.Cancel();
                timer.Dispose();
                lifetime.Dispose();
            };
            return dialog;
        }

        private static FlowLayoutPanel CreateServerRow()
        {
            FlowLayoutPanel row = new FlowLayoutPanel();
            row.AutoSize = true;
            row.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            row.WrapContents = true;
            row.Dock = DockStyle.Fill;
            row.Margin = new Padding(0, 0, 0, OperatorTheme.ControlGap);
            return row;
        }

        private async Task<string> ApplyServerLocalModuleCountAsync(
            IWin32Window owner,
            int target,
            CancellationToken cancellation)
        {
            TraceEnvironmentOnce();
            LocalModuleMsiOperatorInventorySnapshot inventory =
                await Task.Run(() => CreateLocalModuleInventoryReader().Read(), cancellation);
            List<LocalModuleMsiInventoryItem> current =
                SelectServerLocalModules(inventory);
            TraceDecision("Сервер ЛМ ЧЗ: старт; целевое число " + target +
                " · текущих ЛМ сервера " + current.Count +
                " · " + TraceMsiSelection() + ".");
            IList<LmGatewayKkt> input = LocalModuleServerKey.CreatePlanInput(target,
                current.Select(item => item.Inn));
            var retained = new HashSet<string>(input.Select(kkt => kkt.KktInn), StringComparer.Ordinal);
            var extra = current.Where(item => !retained.Contains(item.Inn)).ToList();
            if (extra.Count > 0)
            {
                var removalItems = CreateMsiRemovalItems(extra);
                var dependents = extra.Any(item => item.CloneOrdinal == 0 && item.InstalledByApplication && !item.PreExisting)
                    ? inventory.Items.Where(item => item.CloneOrdinal > 0 && !extra.Contains(item)).ToList()
                    : new List<LocalModuleMsiInventoryItem>();
                if (dependents.Count > 0)
                    removalItems.Single(item => item.CloneOrdinal == 0).DependentClonesSha256 =
                        CanonicalLmPlanHasher.ComputeDependentClones(dependents.Select(item => item.ManifestSha256));
                string removalText = DescribeServerRemoval(extra, dependents, CatalogLinks().ToList(), CopyRegisteredSessionKkts());
                cancellation.ThrowIfCancellationRequested();
                using (var confirmation = ServerRemovalDialog(removalText, true))
                    if (confirmation.ShowDialog(owner) != DialogResult.OK)
                    {
                        TraceDecision("Сервер ЛМ ЧЗ: удаление отменено оператором.");
                        return "Удаление ЛМ отменено.";
                    }
                cancellation.ThrowIfCancellationRequested();
                TraceDecision("Сервер ЛМ ЧЗ. " + SensitiveDataMasker.Mask(removalText));
                var removed = await WithHeartbeatAsync(
                    "Удаление ЛМ сервера",
                    _localModuleMsiProvisioner.RunAsync(
                        CreateMsiMutationRequest(LmServiceOperation.RemoveAllMsiLocalModules, removalItems),
                        cancellation)).ConfigureAwait(true);
                string removedSummary = ServerOperationSummary(removed, "удаление");
                TraceDecision("Сервер ЛМ ЧЗ: итог удаления — " + SensitiveDataMasker.Mask(removedSummary));
                if (dependents.Count > 0 || removed.LocalModuleMsiItems.Any(item =>
                    item.Status != LmServiceProvisioningStatus.RemovedLocalArtifactsBindingRetained))
                {
                    var lines = removed.LocalModuleMsiItems.Select(item => DescribeServerResult(item, "удаление"));
                    using (var details = ServerRemovalDialog(string.Join("\r\n\r\n", lines), false))
                        details.ShowDialog(owner);
                }
                return removedSummary;
            }

            if (target == 0) return "ЛМ сервера не найдены.";
            LocalModuleMsiPlan plan = BuildServerPlan(input, inventory, null);
            string volume = ResolveInstallVolume(plan, inventory);
            if (!string.IsNullOrEmpty(volume))
                plan = BuildServerPlan(input, inventory, volume);
            var planText = new StringBuilder("ЛМ ЧЗ на сервере: ").Append(target).AppendLine().AppendLine();
            foreach (LocalModuleMsiAssignment item in plan.Assignments)
            {
                int number;
                LocalModuleServerKey.TryGetNumber(item.Inn, out number);
                planText.Append("№").Append(number).Append(" · порт API ").Append(item.ApiPort)
                    .AppendLine(IsModuleAlreadyInstalled(item, inventory) ? " · проверить и запустить" : " · установить");
            }
            planText.AppendLine().Append("Будет включён автозапуск.");
            bool installationApproved = RequiresLocalModuleInstallation(plan, inventory);
            bool installerConfirmed = installationApproved
                ? ConfirmLocalModuleInstallerForInstallation(owner, planText.ToString())
                : RequireLocalModuleInstaller(owner);
            if (!installerConfirmed)
            {
                TraceDecision("Сервер ЛМ ЧЗ: установка отложена — MSI не подтверждён; " + TraceMsiSelection() + ".");
                return "Установка ЛМ сервера отложена.";
            }
            cancellation.ThrowIfCancellationRequested();
            TraceDecision("Сервер ЛМ ЧЗ: установка/проверка; назначений " + plan.Assignments.Count +
                " · установка требуется=" + installationApproved + ".");
            LmServiceProvisioningBatchResult result =
                await WithHeartbeatAsync(
                    "ЛМ сервера",
                    _localModuleMsiProvisioner.RunEnsureAsync(
                        CreateMsiEnsureRequest(plan, inventory, installationApproved),
                        cancellation)).ConfigureAwait(true);
            string summary = ServerOperationSummary(result, "установка");
            TraceDecision("Сервер ЛМ ЧЗ: итог установки — " + SensitiveDataMasker.Mask(summary));
            return summary;
        }

        internal static string DescribeServerRemoval(IList<LocalModuleMsiInventoryItem> removing,
            IList<LocalModuleMsiInventoryItem> dependents, IList<LmCatalogReference> links, IList<LmGatewayKkt> kkts)
        {
            var text = new StringBuilder("Снять серверные назначения?").AppendLine();
            foreach (var item in removing)
            {
                text.AppendLine().AppendLine(ServerRemovalLabel(item));
                text.AppendLine(item.PreExisting ? "Установленный ранее ЛМ сохранится. Снимается только назначение и правило сервера."
                    : "Будут удалены службы, данные ЛМ и его сетевое правило.");
            }
            if (dependents.Count == 0) return text.ToString();
            text.AppendLine().AppendLine("Временная остановка других ЛМ")
                .AppendLine("Установщику нужен общий процесс EPMD. Закончите продажи на связанных кассах.")
                .AppendLine("Данные сохранятся. После снятия программа попробует запустить работавшие службы.");
            foreach (var item in dependents)
            {
                string endpoint = LocalModuleTargetAddress.Key(LocalModuleTargetAddress.Local, item.ApiPort);
                var matching = links.Where(x => LmCatalog.Normalize(x.Endpoint) == endpoint)
                    .Select(x => x.KktSerial).Distinct().ToList();
                text.AppendLine().AppendLine(ServerRemovalLabel(item));
                if (matching.Count > 0) text.AppendLine("ККТ по адресу ЛМ — " + string.Join(", ", matching));
                if (!LocalModuleServerKey.IsServerKey(item.Inn))
                {
                    var possible = kkts.Where(k => k.KktInn == item.Inn && !matching.Contains(k.KktSerial))
                        .Select(k => k.KktSerial).Distinct().ToList();
                    if (possible.Count > 0) text.AppendLine("Проверьте также ККТ этого ИНН — " + string.Join(", ", possible));
                }
            }
            return text.AppendLine().Append("Показаны только известные кассы. Проверьте подключения с других компьютеров.").ToString();
        }

        private static string ServerRemovalLabel(LocalModuleMsiInventoryItem item)
        {
            int number;
            string title = LocalModuleServerKey.TryGetNumber(item.Inn, out number)
                ? "ЛМ сервера №" + number : "ЛМ для ИНН " + item.Inn;
            return title + " · " + LocalModuleMsiIdentity.ApiServiceName(item.CloneOrdinal) + " и " +
                LocalModuleMsiIdentity.DatabaseServiceName(item.CloneOrdinal) + " · порт " + item.ApiPort;
        }

        internal static Form ServerRemovalDialog(string text, bool confirm)
        {
            var dialog = new Form { Text = confirm ? "Снятие ЛМ сервера" : "Результат снятия ЛМ сервера",
                StartPosition = FormStartPosition.CenterParent, Icon = OperatorTheme.AppIcon,
                Size = new Size(640, 418), MinimumSize = new Size(480, 300),
                Font = new Font("Segoe UI", 10F), MinimizeBox = false, MaximizeBox = false };
            var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2,
                Padding = new Padding(OperatorTheme.WorkspaceInset) };
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.Controls.Add(new TextBox { ReadOnly = true, Dock = DockStyle.Fill, Multiline = true,
                BackColor = OperatorTheme.Surface, ScrollBars = ScrollBars.Vertical, WordWrap = true, Text = text,
                AccessibleName = dialog.Text }, 0, 0);
            var cancel = new System.Windows.Forms.Button { AutoSize = true, Text = confirm ? "Отмена" : "Закрыть",
                DialogResult = DialogResult.Cancel };
            var actions = OperatorTheme.DialogActions(cancel);
            if (confirm)
                actions.Controls.Add(new System.Windows.Forms.Button { AutoSize = true, Text = "Снять ЛМ",
                    DialogResult = DialogResult.OK, Margin = cancel.Margin });
            layout.Controls.Add(actions, 0, 1);
            dialog.CancelButton = cancel;
            dialog.Controls.Add(layout);
            OperatorTheme.Dialog(dialog);
            dialog.Shown += delegate { cancel.Select(); };
            return dialog;
        }

        private string ServerOperationSummary(LmServiceProvisioningBatchResult result, string action)
        {
            var problems = new List<string>();
            foreach (var item in result.LocalModuleMsiItems)
            {
                string line = DescribeServerResult(item, action);
                Log(line + "\r\n");
                if (item.Status != LmServiceProvisioningStatus.Succeeded &&
                    item.Status != LmServiceProvisioningStatus.RemovedLocalArtifactsBindingRetained)
                    problems.Add(line);
            }
            if (problems.Count == 0) return "Операция завершена.";
            if (action == "удаление") return "Снятие ЛМ требует внимания. Подробности сохранены в журнале.";
            if (problems.Count == 1) return problems[0];
            return "Требуют внимания: " + problems.Count + ". " + problems[0] +
                " Остальные результаты — в журнале.";
        }

        private static LocalModuleMsiPlan BuildServerPlan(
            IList<LmGatewayKkt> input,
            LocalModuleMsiOperatorInventorySnapshot inventory,
            string volume)
        {
            LocalModuleMsiPlan plan = LocalModuleMsiPlanner.Build(
                input,
                inventory.Assignments,
                inventory.BaseInventory,
                volume,
                inventory.Listeners);
            if (!plan.IsValid)
                throw new InvalidOperationException(
                    "Не удалось построить план ЛМ сервера: " +
                    string.Join("; ", plan.ValidationMessages));
            return plan;
        }

        private static string DescribeServerResult(
            LocalModuleMsiProvisioningItemResult item,
            string action)
        {
            int number;
            LocalModuleServerKey.TryGetNumber(item.Inn, out number);
            return "ЛМ сервера №" +
                number.ToString(CultureInfo.InvariantCulture) + ", API " +
                item.ApiPort.ToString(CultureInfo.InvariantCulture) + ": " +
                action + " " + item.Status.ToString() + "; " +
                SensitiveDataMasker.Mask(item.Message ?? string.Empty);
        }

        private static List<LocalModuleMsiInventoryItem> SelectServerLocalModules(
            LocalModuleMsiOperatorInventorySnapshot inventory)
        {
            List<LocalModuleMsiInventoryItem> result =
                new List<LocalModuleMsiInventoryItem>();
            for (int index = 0;
                inventory != null && index < inventory.Items.Count;
                index++)
                if (LocalModuleServerKey.IsServerKey(inventory.Items[index].Inn))
                    result.Add(inventory.Items[index]);
            result.Sort(delegate(
                LocalModuleMsiInventoryItem left,
                LocalModuleMsiInventoryItem right)
            {
                return string.CompareOrdinal(left.Inn, right.Inn);
            });
            return result;
        }

        private static List<LocalModuleMsiInventoryItem> GetServerDisplayModules(
            LocalModuleMsiOperatorInventorySnapshot inventory)
        {
            var items = SelectServerLocalModules(inventory);
            var baseModule = inventory.BaseInventory;
            if (baseModule != null && baseModule.IsInstalled &&
                string.IsNullOrEmpty(baseModule.AssignedInn))
            {
                // Эта строка нужна для просмотра. В операции удаления идут только записи учёта.
                items.Insert(0, new LocalModuleMsiInventoryItem { ApiPort = baseModule.ApiPort });
            }
            return items;
        }

        private static ListViewItem[] ReadServerTable(CancellationToken cancellation)
        {
            var items = GetServerDisplayModules(CreateLocalModuleInventoryReader().Read());
            cancellation.ThrowIfCancellationRequested();
            var rows = new ListViewItem[items.Count];
            string host = FirstLocalIPv4();
            ReadOnlyWindowsServiceReader services =
                new ReadOnlyWindowsServiceReader();
            for (int index = 0; index < items.Count; index++)
            {
                cancellation.ThrowIfCancellationRequested();
                LocalModuleMsiInventoryItem item = items[index];
                int number;
                bool numbered = LocalModuleServerKey.TryGetNumber(item.Inn, out number);
                string apiService =
                    LocalModuleMsiIdentity.ApiServiceName(item.CloneOrdinal);
                string databaseService =
                    LocalModuleMsiIdentity.DatabaseServiceName(item.CloneOrdinal);
                ListViewItem row = new ListViewItem(
                    numbered ? number.ToString(CultureInfo.InvariantCulture) : "—");
                row.SubItems.Add(apiService + ", " + databaseService);
                row.SubItems.Add(item.ApiPort.ToString(
                    CultureInfo.InvariantCulture));
                row.SubItems.Add(host + ":" + item.ApiPort.ToString(
                    CultureInfo.InvariantCulture));
                row.SubItems.Add((numbered ? "" : "Штатный ЛМ · ") +
                    DescribeServerServices(services, apiService, databaseService));
                row.Name = numbered ? item.Inn : "base";
                rows[index] = row;
            }
            return rows;
        }

        private static void UpdateServerTable(ListView table, ListViewItem[] rows)
        {
            bool sameKeys = table.Items.Cast<ListViewItem>().Select(row => row.Name)
                .SequenceEqual(rows.Select(row => row.Name));
            if (sameKeys)
            {
                for (int i = 0; i < rows.Length; i++)
                    for (int j = 0; j < rows[i].SubItems.Count; j++)
                        if (table.Items[i].SubItems[j].Text != rows[i].SubItems[j].Text)
                            table.Items[i].SubItems[j].Text = rows[i].SubItems[j].Text;
                return;
            }

            var selected = new HashSet<string>(table.SelectedItems.Cast<ListViewItem>().Select(row => row.Name));
            var top = table.TopItem;
            int topIndex = top == null ? 0 : top.Index;
            table.BeginUpdate();
            try
            {
                table.Items.Clear();
                table.Items.AddRange(rows);
            }
            finally { table.EndUpdate(); }
            foreach (var row in rows) row.Selected = selected.Contains(row.Name);
            if (rows.Length > 0 && top != null)
                table.TopItem = table.Items[top.Name] ?? rows[Math.Min(topIndex, rows.Length - 1)];
        }

        private static string DescribeServerServices(
            ReadOnlyWindowsServiceReader services,
            string apiService,
            string databaseService)
        {
            ReadOnlyWindowsService api = services.Query(apiService);
            ReadOnlyWindowsService database = services.Query(databaseService);
            if (api == null || database == null) return "службы не найдены";
            return api.State == ServiceRunningState && database.State == ServiceRunningState
                ? "службы работают"
                : "службы остановлены; запустит кнопка установки";
        }

        private static string FormatServerAddresses(ListView.ListViewItemCollection rows)
        {
            StringBuilder text = new StringBuilder();
            foreach (ListViewItem row in rows)
                text.Append(row.Name == "base" ? "Штатный ЛМ" : "ЛМ №" + row.Text)
                    .Append(": ").AppendLine(row.SubItems[3].Text);
            return text.ToString();
        }

        // Адрес сети касс: адаптер в работе со шлюзом по умолчанию.
        // У виртуальных адаптеров (VirtualBox, Hyper-V) шлюза нет.
        // ponytail: при двух сетях со шлюзом берётся первая; оператор
        // сам проверяет адрес, видимый кассам.
        private static string FirstLocalIPv4()
        {
            try
            {
                NetworkInterface[] adapters = NetworkInterface.GetAllNetworkInterfaces();
                for (int index = 0; index < adapters.Length; index++)
                {
                    NetworkInterface adapter = adapters[index];
                    if (adapter.OperationalStatus != OperationalStatus.Up ||
                        adapter.NetworkInterfaceType == NetworkInterfaceType.Loopback ||
                        adapter.NetworkInterfaceType == NetworkInterfaceType.Tunnel)
                        continue;
                    IPInterfaceProperties properties = adapter.GetIPProperties();
                    if (!HasIPv4Gateway(properties)) continue;
                    foreach (UnicastIPAddressInformation unicast in properties.UnicastAddresses)
                        if (IsUsableIPv4(unicast.Address))
                            return unicast.Address.ToString();
                }
            }
            catch (NetworkInformationException)
            {
            }
            try
            {
                IPAddress[] addresses = Dns.GetHostAddresses(Dns.GetHostName());
                for (int index = 0; index < addresses.Length; index++)
                {
                    if (IsUsableIPv4(addresses[index]))
                        return addresses[index].ToString();
                }
            }
            catch (SocketException)
            {
            }
            return "<IP сервера>";
        }

        private static bool HasIPv4Gateway(IPInterfaceProperties properties)
        {
            foreach (GatewayIPAddressInformation gateway in properties.GatewayAddresses)
                if (gateway.Address.AddressFamily == AddressFamily.InterNetwork &&
                    !gateway.Address.Equals(IPAddress.Any))
                    return true;
            return false;
        }

        private static bool IsUsableIPv4(IPAddress address)
        {
            if (address.AddressFamily != AddressFamily.InterNetwork ||
                IPAddress.IsLoopback(address)) return false;
            byte[] bytes = address.GetAddressBytes();
            return !(bytes[0] == 169 && bytes[1] == 254);
        }
    }
}
