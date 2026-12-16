using System;
using System.Drawing;
using System.IO;
using System.Windows.Forms;
using Button = AntdUI.Button;

namespace EsmTspiot.WinForms.Shared
{
    public sealed partial class MainForm
    {
        internal void ShowQuickStartIfNew(string markerPath)
        {
            if (File.Exists(markerPath)) return;
            ShowQuickStart();

            string problem;
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(markerPath));
                using (File.Open(markerPath, FileMode.CreateNew, FileAccess.Write, FileShare.Read)) { }
                return;
            }
            catch (IOException error) { problem = error.Message; }
            catch (UnauthorizedAccessException error) { problem = error.Message; }
            AppendLog("Быстрый старт: не удалось сохранить отметку о просмотре. " + problem + "\r\n");
        }

        private void ShowQuickStart()
        {
            using (var dialog = new Form {
                Name = "quick-start", Text = "Быстрый старт", Icon = OperatorTheme.AppIcon,
                ClientSize = new Size(640, 400), StartPosition = FormStartPosition.CenterParent,
                FormBorderStyle = FormBorderStyle.FixedDialog, MaximizeBox = false, MinimizeBox = false,
                ShowInTaskbar = false, Font = Font, BackColor = OperatorTheme.Surface, ForeColor = OperatorTheme.Ink })
            using (var headingFont = new Font(Font, FontStyle.Bold))
            {
                var steps = new TableLayoutPanel { Dock = DockStyle.Fill, AutoScroll = true,
                    Margin = Padding.Empty, ColumnCount = 1 };
                steps.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
                AddQuickStartStep(steps, headingFont, "1. Подготовьте кассы",
                    "Установите штатные ЕСМ/ТС ПИоТ и драйвер АТОЛ. Подключите кассы по USB/VCOM. " +
                    "Закройте 1С, Frontol и тест драйвера, если они занимают кассу.");
                AddQuickStartStep(steps, headingFont, "2. Запустите настройку",
                    "Для новой установки выберите MSI и нажмите «Настроить автоматически». Для одной кассы " +
                    "откройте «Пошаговая настройка» и выберите ККТ из списка или найдите её через драйвер.");
                AddQuickStartStep(steps, headingFont, "3. Как изменить выбор ЛМ",
                    "В «Обзоре касс» нажмите «Изменить ЛМ…». Чтобы отложить установку, сохраните выбор. Для готового ЛМ " +
                    "укажите его адрес и порт. В режиме FMU-API контроллеры пропускаются.");
                AddQuickStartStep(steps, headingFont, "4. Проверьте результат",
                    "Если автомат остановился на отдельной кассе, выберите её строку и нажмите «Разобраться». " +
                    "Кассы и модули доступны в «Обзоре касс», подробности операций — в «Журнале».");

                var done = new Button { Text = "Понятно", DialogResult = DialogResult.OK };
                var instruction = new Button { Text = "Открыть инструкцию", DialogResult = DialogResult.Yes };
                OperatorTheme.Button(done, true);
                OperatorTheme.Button(instruction, false);
                var root = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2,
                    Padding = new Padding(OperatorTheme.WorkspaceInset) };
                root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
                root.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));
                root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
                root.Controls.Add(steps, 0, 0);
                root.Controls.Add(OperatorTheme.DialogActions(done, instruction), 0, 1);
                dialog.Controls.Add(root);
                dialog.AcceptButton = done;
                dialog.ActiveControl = done;
                if (dialog.ShowDialog(this) == DialogResult.Yes) OpenInstruction();
            }
        }

        private static void AddQuickStartStep(TableLayoutPanel steps, Font headingFont, string title, string body)
        {
            int row = steps.RowCount;
            steps.RowCount += 2;
            steps.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            steps.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            steps.Controls.Add(new Label { Text = title, Font = headingFont, AutoSize = true,
                Dock = DockStyle.Top, ForeColor = OperatorTheme.Blue, Margin = new Padding(0, 4, 0, 2) }, 0, row);
            steps.Controls.Add(new Label { Text = body, AutoSize = true, Dock = DockStyle.Top,
                Margin = new Padding(0, 0, 0, 8) }, 0, row + 1);
        }
    }
}
