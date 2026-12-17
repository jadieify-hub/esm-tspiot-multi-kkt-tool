using System;
using System.Drawing;
using System.Windows.Forms;

namespace EsmTspiot.WinForms.Shared
{
    internal sealed class GuidedReport : Panel
    {
        private readonly TableLayoutPanel _body = new TableLayoutPanel();
        private readonly Label _title;
        private readonly Label _hint;
        private readonly Label _time;
        private readonly Label[] _values;
        private readonly Label[] _names;
        private readonly LinkLabel _toggle;
        private readonly TextBox _details;
        private readonly Timer _highlight = new Timer { Interval = 4000 };
        private string _key;

        internal GuidedReport(int step)
        {
            Dock = DockStyle.Fill;
            Margin = new Padding(0, 0, 0, 6);
            AutoScroll = true;
            Name = "guided-report-" + step;
            BackColor = OperatorTheme.Surface;
            _body.Dock = DockStyle.Top;
            _body.AutoSize = true;
            _body.ColumnCount = 2;
            _body.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            _body.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            Controls.Add(_body);
            _title = Line("state", 0, 0, new Padding(12, 8, 12, 0));
            _title.Font = new Font("Segoe UI", 13F, FontStyle.Bold);
            _title.BackColor = OperatorTheme.GuidedSurface;
            _hint = Line("next", 0, 1, new Padding(12, 3, 12, 9));
            _hint.BackColor = OperatorTheme.GuidedSurface;
            _body.SetColumnSpan(_title, 2);
            _body.SetColumnSpan(_hint, 2);
            var names = new[] { "Выбранный ЛМ", "Контроллер", "Привязка к ЕСМ", "Состояние ЛМ", "Связь с ЧЗ" };
            _values = new Label[step == 6 ? 5 : step - 2];
            _names = new Label[_values.Length];
            for (int i = 0; i < _values.Length; i++)
            {
                var inset = new Padding(12, i == 0 ? 8 : 3, 12, 3);
                var caption = _names[i] = Line("caption-" + i, 0, i + 2, inset);
                caption.Text = names[i];
                caption.ForeColor = OperatorTheme.Muted;
                var value = _values[i] = Line("value-" + i, 1, i + 2, inset);
                value.AccessibleName = names[i];
                value.Font = new Font("Segoe UI", 10F, FontStyle.Bold);
            }
            int footer = 2 + _values.Length;
            _toggle = new LinkLabel { Name = "technical-details", Text = "Подробности", AutoSize = true,
                LinkColor = OperatorTheme.Blue, ActiveLinkColor = OperatorTheme.Ink,
                Margin = new Padding(12, 8, 12, 6) };
            _body.Controls.Add(_toggle, 0, footer);
            _time = Line("checked-at", 1, footer, new Padding(12, 8, 12, 6));
            _time.ForeColor = OperatorTheme.Muted;
            _details = new TextBox { Name = "diagnostics", AccessibleName = "Технические сведения", ReadOnly = true,
                Multiline = true, ScrollBars = ScrollBars.Vertical, Height = 190, Dock = DockStyle.Top,
                BackColor = OperatorTheme.GuidedSurface, ForeColor = OperatorTheme.Ink, BorderStyle = BorderStyle.None,
                Visible = false, Margin = new Padding(12, 2, 12, 8) };
            _body.Controls.Add(_details, 0, footer + 1);
            _body.SetColumnSpan(_details, 2);
            _toggle.LinkClicked += delegate
            {
                _details.Visible = !_details.Visible;
                _toggle.Text = _details.Visible ? "Скрыть детали" : "Подробности";
                if (_details.Visible) ScrollControlIntoView(_details);
                else AutoScrollPosition = Point.Empty;
            };
            _highlight.Tick += delegate { ResetHighlight(); };
            Disposed += delegate { _highlight.Dispose(); };
        }

        private Label Line(string name, int col, int row, Padding inset)
        {
            var label = new Label { Name = name, AutoSize = true, Dock = DockStyle.Fill,
                Margin = Padding.Empty, Padding = inset, UseMnemonic = false, ForeColor = OperatorTheme.Ink };
            _body.Controls.Add(label, col, row);
            return label;
        }

        internal void Emphasize(Color module, Color mark)
        {
            _values[3].ForeColor = module;
            _values[4].ForeColor = mark;
        }

        private void ResetHighlight()
        {
            _highlight.Stop();
            foreach (var value in _values) value.BackColor = OperatorTheme.Surface;
        }

        internal void Message(string title, string hint, string details = "")
        {
            Present("", title, hint, OperatorTheme.Warning, "", details, new string[0]);
        }

        internal void Present(string key, string title, string hint, Color tone, string time, string details,
            params string[] values)
        {
            bool changedCash = key != _key;
            _body.SuspendLayout();
            if (changedCash)
            {
                ResetHighlight();
                _details.Visible = false;
                _toggle.Text = "Подробности";
                AutoScrollPosition = Point.Empty;
                _key = key;
            }
            _title.Text = title;
            _title.ForeColor = tone;
            _hint.Text = hint;
            _time.Text = time;
            _time.Visible = time.Length != 0;
            _toggle.Visible = details.Length != 0;
            if (!_toggle.Visible) _details.Visible = false;
            if ((changedCash || !_details.Focused) && _details.Text != details) _details.Text = details;
            for (int i = 0; i < _values.Length; i++)
            {
                var value = _values[i];
                _names[i].Visible = value.Visible = i < values.Length;
                if (i >= values.Length || value.Text == values[i]) continue;
                value.Text = values[i];
                if (changedCash) continue;
                value.BackColor = OperatorTheme.Selection;
                _highlight.Stop();
                _highlight.Start();
            }
            _body.ResumeLayout(true);
        }
    }
}
