using System;
using System.Drawing;
using System.IO;
using System.Reflection;
using System.Windows.Forms;

namespace EsmTspiot.WinForms.Shared
{
    internal sealed class SupportDevelopmentDialog : Form
    {
        private const string SupportUrl =
            "https://pay.cloudtips.ru/p/53698013";
        private const string QrResourceName =
            "EsmTspiot.WinForms.Shared.Assets.support-cloudtips-qr.png";

        private readonly PictureBox _qrPictureBox = new PictureBox();
        private readonly TextBox _urlTextBox = new TextBox();
        private readonly Button _copyButton = new Button();
        private readonly Label _copyStatusLabel = new Label();
        private readonly Button _closeButton = new Button();
        private readonly Image _qrImage;

        public SupportDevelopmentDialog() : this(null) { }

        internal static void ShowResult(Form owner, string summary)
        {
            if (owner == null || owner.IsDisposed || owner.Disposing) return;
            using (var dialog = new SupportDevelopmentDialog(summary))
                dialog.ShowDialog(owner);
        }

        private SupportDevelopmentDialog(string summary)
        {
            Text = "Поддержать разработку";
            FormBorderStyle = FormBorderStyle.FixedDialog;
            StartPosition = FormStartPosition.CenterParent;
            MinimizeBox = false;
            MaximizeBox = false;
            ShowInTaskbar = false;
            AutoScaleMode = AutoScaleMode.None;
            ClientSize = new Size(420, 520);
            Font = new Font("Segoe UI", 10F);
            ForeColor = OperatorTheme.Ink;
            Icon = OperatorTheme.AppIcon;
            BackColor = OperatorTheme.Surface;
            Shown += delegate { OperatorTheme.Dialog(this); };

            _qrImage = LoadQrImage();
            _qrPictureBox.Image = _qrImage;
            _qrPictureBox.Size = new Size(296, 296);
            _qrPictureBox.SizeMode = PictureBoxSizeMode.Normal;
            _qrPictureBox.Anchor = AnchorStyles.Top;
            _qrPictureBox.Margin = new Padding(0, 0, 0, 10);
            _qrPictureBox.TabStop = false;

            _urlTextBox.Text = SupportUrl;
            _urlTextBox.ReadOnly = true;
            _urlTextBox.Dock = DockStyle.Fill;
            _urlTextBox.Margin = new Padding(0, 3, 8, 3);

            _copyButton.Text = "Скопировать ссылку";
            _copyButton.AutoSize = true;
            _copyButton.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            _copyButton.Click += delegate { CopySupportUrl(); };

            TableLayoutPanel linkRow = new TableLayoutPanel();
            linkRow.Dock = DockStyle.Fill;
            linkRow.AutoSize = true;
            linkRow.ColumnCount = 2;
            linkRow.RowCount = 1;
            linkRow.Margin = new Padding(0);
            linkRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            linkRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            linkRow.Controls.Add(_urlTextBox, 0, 0);
            linkRow.Controls.Add(_copyButton, 1, 0);

            _copyStatusLabel.AutoSize = false;
            _copyStatusLabel.Dock = DockStyle.Fill;
            _copyStatusLabel.Height = 22;
            _copyStatusLabel.TextAlign = ContentAlignment.MiddleLeft;
            _copyStatusLabel.ForeColor = OperatorTheme.Muted;
            _copyStatusLabel.Margin = new Padding(0, 0, 0, 4);

            Label offlineNotice = new Label();
            offlineNotice.Text =
                "Отсканируйте код телефоном. Программа при этом никуда " +
                "не обращается и ничего не передаёт.";
            offlineNotice.AutoSize = true;
            offlineNotice.Dock = DockStyle.Fill;
            offlineNotice.MaximumSize = new Size(360, 0);
            offlineNotice.TextAlign = ContentAlignment.MiddleCenter;
            offlineNotice.ForeColor = OperatorTheme.Muted;
            offlineNotice.Margin = new Padding(0, 0, 0, 10);

            _closeButton.Text = "Закрыть";
            _closeButton.AutoSize = true;
            _closeButton.DialogResult = DialogResult.Cancel;
            _closeButton.Anchor = AnchorStyles.Top | AnchorStyles.Right;

            TableLayoutPanel root = new TableLayoutPanel();
            root.Dock = DockStyle.Fill;
            root.Padding = new Padding(OperatorTheme.WorkspaceInset);
            root.ColumnCount = 1;
            root.RowCount = 5;
            root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 26F));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            if (summary == null)
            {
                root.Controls.Add(_qrPictureBox, 0, 0);
                root.Controls.Add(linkRow, 0, 1);
                root.Controls.Add(_copyStatusLabel, 0, 2);
                root.Controls.Add(offlineNotice, 0, 3);
                root.Controls.Add(OperatorTheme.DialogActions(_closeButton), 0, 4);
                Controls.Add(root);
            }
            else
            {
                Text = "Результат настройки";
                ClientSize = new Size(740, 498);
                offlineNotice.Text = "Поддержать разработку";
                offlineNotice.Anchor = AnchorStyles.Top;
                offlineNotice.Margin = new Padding(0, 0, 0, 6);
                root.Padding = new Padding(6, 12, 6, 4);
                root.RowCount = 6;
                root.RowStyles[2].SizeType = SizeType.AutoSize;
                root.RowStyles[4].SizeType = SizeType.Percent;
                root.RowStyles[4].Height = 100;
                root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
                _urlTextBox.Margin = Padding.Empty;
                _copyButton.Anchor = AnchorStyles.Top;
                _copyStatusLabel.TextAlign = ContentAlignment.MiddleCenter;
                root.Controls.Add(offlineNotice, 0, 0);
                root.Controls.Add(_qrPictureBox, 0, 1);
                root.Controls.Add(_urlTextBox, 0, 2);
                root.Controls.Add(_copyButton, 0, 3);
                root.Controls.Add(_copyStatusLabel, 0, 4);
                root.Controls.Add(OperatorTheme.DialogActions(_closeButton), 0, 5);
                linkRow.Dispose();
                var result = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1 };
                result.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
                result.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 324));
                var left = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 4,
                    Padding = new Padding(12, 14, 0, 4) };
                left.RowStyles.Add(new RowStyle(SizeType.AutoSize));
                left.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));
                left.RowStyles.Add(new RowStyle(SizeType.AutoSize));
                left.RowStyles.Add(new RowStyle(SizeType.AutoSize));
                left.Controls.Add(new Label { Text = "Итоги настройки", ForeColor = OperatorTheme.Ink,
                    AutoSize = true, Font = new Font(Font.FontFamily, 14F, FontStyle.Bold) }, 0, 0);
                var report = new TextBox { Name = "setup-summary", ReadOnly = true, Multiline = true,
                    Text = summary, AccessibleName = "Итоги по кассам", Dock = DockStyle.Fill,
                    BorderStyle = BorderStyle.None, BackColor = OperatorTheme.Surface, ForeColor = OperatorTheme.Ink,
                    ScrollBars = ScrollBars.Vertical, Margin = new Padding(4, 16, 0, 0) };
                left.Controls.Add(report, 0, 1);
                var copied = new Label { ForeColor = OperatorTheme.Muted, AutoSize = true, Margin = new Padding(4, 3, 0, 0) };
                var copy = new Button { Name = "copy-setup-result", Text = "Копировать итог", AutoSize = true };
                copy.Click += delegate {
                    try { Clipboard.SetText(report.Text); copied.Text = "Итог настройки скопирован."; }
                    catch (Exception) { copied.Text = "Не удалось скопировать итог. Повторите."; }
                };
                var actions = OperatorTheme.DialogActions(copy);
                actions.FlowDirection = FlowDirection.LeftToRight;
                copy.Margin = new Padding(0, 0, 6, 0);
                int issue = report.Text.IndexOf("Проблемы и дальнейшие действия", StringComparison.Ordinal);
                if (issue >= 0)
                {
                    var show = new Button { Name = "show-setup-issues", Text = "Показать проблемы", AutoSize = true };
                    show.Click += delegate {
                        report.Focus();
                        report.Select(issue, "Проблемы и дальнейшие действия".Length);
                        report.ScrollToCaret();
                    };
                    actions.Controls.Add(show);
                }
                left.Controls.Add(copied, 0, 2);
                left.Controls.Add(actions, 0, 3);
                result.Controls.Add(left, 0, 0);
                result.Controls.Add(root, 1, 0);
                Controls.Add(result);
                ActiveControl = _closeButton;
            }

            AcceptButton = _closeButton;
            CancelButton = _closeButton;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && _qrImage != null)
            {
                _qrPictureBox.Image = null;
                _qrImage.Dispose();
            }
            base.Dispose(disposing);
        }

        private void CopySupportUrl()
        {
            try
            {
                Clipboard.SetText(SupportUrl);
                _copyStatusLabel.Text = "Ссылка скопирована.";
            }
            catch (Exception)
            {
                _copyStatusLabel.Text = "Не удалось скопировать ссылку.";
            }
        }

        private static Image LoadQrImage()
        {
            Assembly assembly = typeof(SupportDevelopmentDialog).Assembly;
            using (Stream stream = assembly.GetManifestResourceStream(
                QrResourceName))
            {
                if (stream == null)
                {
                    throw new InvalidOperationException(
                        "Встроенный QR-код поддержки не найден.");
                }
                using (Image source = Image.FromStream(stream, true, true))
                {
                    if (source.Width != 296 || source.Height != 296)
                    {
                        throw new InvalidDataException(
                            "Встроенный QR-код поддержки имеет неверный размер.");
                    }
                    return new Bitmap(source);
                }
            }
        }
    }
}
