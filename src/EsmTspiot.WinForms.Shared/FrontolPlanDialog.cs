using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using EsmTspiot.Shared.Services;

namespace EsmTspiot.WinForms.Shared
{
    internal sealed class FrontolPlanDialog : Form
    {
        internal FrontolPlanDialog(FrontolSettings settings, IList<FrontolChange> plan, bool restore, bool revised = false)
        {
            Name = "frontol-plan";
            Text = restore ? "Откат настроек Frontol" : "Настройка Frontol";
            StartPosition = FormStartPosition.CenterParent;
            Icon = OperatorTheme.AppIcon;
            Font = new Font("Segoe UI", 10F);
            Size = new Size(748, 490);
            MinimumSize = new Size(560, 390);
            MinimizeBox = MaximizeBox = false;

            int changes = plan.Count(c => c.NeedsWrite);
            var root = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 6,
                Padding = new Padding(OperatorTheme.WorkspaceInset) };
            root.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            for (int i = 0; i < root.RowCount; i++)
                root.RowStyles.Add(new RowStyle(i == 3 ? SizeType.Percent : SizeType.AutoSize, i == 3 ? 100F : 0F));
            Controls.Add(root);

            var header = new Label { Name = "frontol-scope", AutoSize = true, Dock = DockStyle.Fill,
                Font = new Font(Font, FontStyle.Bold), ForeColor = revised ? OperatorTheme.Warning : OperatorTheme.Ink,
                Text = (revised ? "План изменился. " : "") + "Рабочее место " + settings.Workplace +
                    "     ·     ККТ: " + plan.Count + "     ·     " + (restore ? "К восстановлению: " : "Изменений: ") + changes };
            root.Controls.Add(header, 0, 0);
            root.SetColumnSpan(header, 2);
            AddPath(root, 1, "База", settings.Database);
            AddPath(root, 2, "Файл настроек", settings.IniPath);

            var grid = new DataGridView { Name = "frontol-devices", AccessibleName = "План по кассам",
                Dock = DockStyle.Fill, ReadOnly = true, RowHeadersVisible = false,
                AllowUserToAddRows = false, AllowUserToDeleteRows = false, AllowUserToResizeRows = false,
                MultiSelect = false, SelectionMode = DataGridViewSelectionMode.FullRowSelect,
                AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill,
                AutoSizeRowsMode = DataGridViewAutoSizeRowsMode.AllCells };
            grid.DefaultCellStyle.WrapMode = DataGridViewTriState.True;
            foreach (string column in new[] { "Касса и порт", "Серийный № ККТ", "Сейчас", "После записи" })
                grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = column, Name = column,
                    SortMode = DataGridViewColumnSortMode.NotSortable, MinimumWidth = 120 });
            foreach (var item in plan)
            {
                string before = Endpoint(item.OldHost, item.OldPort);
                string after = Endpoint(item.NewHost, item.NewPort);
                grid.Rows.Add(item.Device.Name + " · " + item.ComPort, item.KktSerial,
                    restore ? after : before, restore ? before : item.NeedsWrite ? after : "Без изменений");
            }
            root.Controls.Add(grid, 0, 3);
            root.SetColumnSpan(grid, 2);

            var note = new Label { Dock = DockStyle.Fill, AutoSize = true, Text = restore
                ? "Снимок JSON вернёт только адрес и порт ЕСМ у перечисленных касс. Остальные настройки останутся прежними."
                : changes == 0 ? "Настройки совпадают. Можно проверить их повторно без записи."
                : "Сохранится снимок JSON для отката адресов и портов ЕСМ. Перед записью сделайте отдельную копию базы." };
            root.Controls.Add(note, 0, 4);
            root.SetColumnSpan(note, 2);
            var cancel = new Button { Name = "frontol-cancel", Text = "Отмена", AutoSize = true, DialogResult = DialogResult.Cancel };
            var apply = new Button { Name = "frontol-apply", AutoSize = true, DialogResult = DialogResult.OK,
                Text = restore ? "Восстановить" : changes == 0 ? "Проверить" : "Записать изменения" };
            var actions = OperatorTheme.DialogActions(cancel, apply);
            root.Controls.Add(actions, 0, 5);
            root.SetColumnSpan(actions, 2);
            CancelButton = cancel;
            OperatorTheme.Dialog(this);
            Shown += delegate { cancel.Select(); };
        }

        private static string Endpoint(string host, int? port)
        {
            if (string.IsNullOrEmpty(host) && !port.HasValue) return "Не задано";
            return (string.IsNullOrEmpty(host) ? "—" : host) + ":" + (port.HasValue ? port.Value.ToString() : "—");
        }

        private static void AddPath(TableLayoutPanel root, int row, string label, string value)
        {
            root.Controls.Add(new Label { Text = label, AutoSize = true, Anchor = AnchorStyles.Left }, 0, row);
            var path = new TextBox { Name = row == 1 ? "frontol-database" : "frontol-ini", AccessibleName = label,
                ReadOnly = true, Dock = DockStyle.Fill, Text = value, BackColor = OperatorTheme.Surface };
            root.Controls.Add(path, 1, row);
            path.SizeChanged += delegate { path.Select(path.TextLength, 0); path.ScrollToCaret(); };
        }
    }
}
