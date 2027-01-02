using System;
using System.Drawing;
using System.Windows.Forms;

namespace EsmTspiot.WinForms.Shared
{
    internal sealed class SetupStepStrip : Label
    {
        internal SetupStepStrip()
        {
            Name = "wizard-step";
            AutoSize = true;
            Anchor = AnchorStyles.Left;
            Font = new Font("Segoe UI", 9F);
            Margin = Padding.Empty;
            SetStage(1, false);
        }

        internal void SetStage(int stage, bool attention)
        {
            Text = stage > 3 ? "Завершено" : "Шаг " + stage + " из 3";
            ForeColor = attention ? OperatorTheme.Warning : stage > 3 ? OperatorTheme.Green : OperatorTheme.Muted;
        }
    }


    internal sealed class GuidedStepStrip : TableLayoutPanel
    {
        internal static readonly string[] Titles = {
            "Подключение ККТ", "Регистрация в ЕСМ", "Локальный модуль",
            "Контроллер", "Привязка к ЕСМ", "Итоговая проверка"
        };
        private readonly Button[] _steps = new Button[Titles.Length];
        internal readonly ComboBox Picker = new ComboBox {
            Name = "guided-step-picker", AccessibleName = "Шаг настройки",
            DropDownStyle = ComboBoxStyle.DropDownList, Width = 218, DropDownWidth = 370,
            Anchor = AnchorStyles.Left, Margin = new Padding(0, 3, 0, 3), Visible = false
        };
        internal int RequiredHeight { get { return Padding.Vertical + _steps.Length * 55; } }
        internal event Action<int> StepSelected;

        internal GuidedStepStrip()
        {
            Name = "guided-step-strip";
            Picker.SelectionChangeCommitted += delegate
            {
                if (Picker.SelectedIndex >= 0 && StepSelected != null) StepSelected(Picker.SelectedIndex + 1);
            };
            Dock = DockStyle.Fill;
            ColumnCount = 1;
            RowCount = Titles.Length + 1;
            Padding = new Padding(6);
            Margin = Padding.Empty;
            BackColor = OperatorTheme.GuidedSurface;
            ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            for (int index = 0; index < _steps.Length; index++)
            {
                int step = index + 1;
                var button = new Button { Dock = DockStyle.Fill, Name = "guided-step-" + step,
                    FlatStyle = FlatStyle.Flat, TextAlign = ContentAlignment.MiddleLeft,
                    Margin = new Padding(0, 0, 0, 3), Padding = new Padding(5, 0, 2, 0) };
                button.FlatAppearance.MouseOverBackColor = OperatorTheme.Selection;
                button.Click += delegate { if (StepSelected != null) StepSelected(step); };
                _steps[index] = button;
                RowStyles.Add(new RowStyle(SizeType.Absolute, 55));
                Controls.Add(button, 0, index);
            }
            RowStyles.Add(new RowStyle(SizeType.Percent, 100F));
        }

        internal void SetStep(int current, Func<int, string> statusProvider)
        {
            for (int index = 0; index < _steps.Length; index++)
            {
                int step = index + 1;
                Button button = _steps[index];
                bool selected = step == current;
                string status = statusProvider(step);
                string option = step + ". " + Titles[index] + (string.IsNullOrEmpty(status) ? "" : " · " + status);
                if (index >= Picker.Items.Count) Picker.Items.Add(option);
                else if (!Picker.DroppedDown && (string)Picker.Items[index] != option) Picker.Items[index] = option;
                bool completed = status == "Готово" || status == "Подтверждена" || status == "Найдена" || status == "Выбран";
                bool attention = status == "Проверить" || status == "Требует внимания";
                string marker = completed ? "✓ " : attention ? "!  " : selected ? "›  " : "   ";
                string text = marker + step + ". " + Titles[index];
                if (!string.IsNullOrEmpty(status)) text += "\r\n     " + status;
                if (button.Text != text) button.Text = text;
                button.AccessibleName = Titles[index] + (selected ? ", текущий шаг" : "");
                button.AccessibleDescription = status ?? string.Empty;
                button.BackColor = selected ? OperatorTheme.Blue : OperatorTheme.GuidedSurface;
                button.FlatAppearance.MouseOverBackColor = selected ? OperatorTheme.Navigation : OperatorTheme.Selection;
                button.ForeColor = selected ? Color.White : attention ? OperatorTheme.Warning :
                    completed ? OperatorTheme.Green : OperatorTheme.Ink;
                button.FlatAppearance.BorderColor = selected ? OperatorTheme.Blue : OperatorTheme.GuidedSurface;
            }
            if (!Picker.DroppedDown && Picker.SelectedIndex != current - 1) Picker.SelectedIndex = current - 1;
        }
    }

}
