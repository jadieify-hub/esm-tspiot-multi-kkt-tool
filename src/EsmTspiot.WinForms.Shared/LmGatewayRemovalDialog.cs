using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;
using EsmTspiot.Shared.Models;
using EsmTspiot.Shared.Services;

namespace EsmTspiot.WinForms.Shared
{
    internal sealed class LmGatewayRemovalDialog : Form
    {
        private readonly Panel _details = new Panel { Dock = DockStyle.Fill, AutoScroll = true };

        internal LmGatewayRemovalDialog(LmServiceInventoryItem item, string inn,
            ManagedLocalModuleInventoryItem module)
        {
            if (item == null) throw new ArgumentNullException("item");
            Text = "Удаление комплекта ККТ";
            StartPosition = FormStartPosition.CenterParent;
            Size = new Size(590, 360);
            MinimumSize = new Size(520, 320);
            MinimizeBox = MaximizeBox = false;
            Font = new Font("Segoe UI", 10F);
            ForeColor = OperatorTheme.Ink;
            Icon = OperatorTheme.AppIcon;
            BackColor = OperatorTheme.Surface;

            var plan = CreateConfirmation(item, inn, module);
            var root = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 4,
                Padding = new Padding(OperatorTheme.WorkspaceInset) };
            root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            string shownInn = module == null ? inn : module.Inn;
            root.Controls.Add(new Label { AutoSize = true, Margin = Padding.Empty,
                Font = new Font(Font, FontStyle.Bold), Text = "ККТ " + item.KktSerial +
                "     ИНН " + (string.IsNullOrEmpty(shownInn) ? "не указан" : shownInn) }, 0, 0);

            _details.Margin = new Padding(0, OperatorTheme.SectionGap, 0, OperatorTheme.SectionGap);
            var summary = new Label { AutoSize = true, UseMnemonic = false, Margin = Padding.Empty,
                Text = plan == null ? "Не удалось подтвердить состав комплекта. Обновите список и проверьте назначение ЛМ."
                    : Describe(item, module) };
            _details.SizeChanged += delegate
            {
                summary.MaximumSize = new Size(Math.Max(1, _details.ClientSize.Width -
                    SystemInformation.VerticalScrollBarWidth - 2), 0);
            };
            _details.Controls.Add(summary);
            root.Controls.Add(_details, 0, 1);
            root.Controls.Add(new Label { AutoSize = true, Dock = DockStyle.Fill, Margin = Padding.Empty,
                Text = "Адрес в ЕСМ останется. Перед продажей проверьте привязку." }, 0, 2);

            var cancel = new Button { Text = "Отмена", AutoSize = true, DialogResult = DialogResult.Cancel };
            var remove = new Button { Text = "Удалить комплект", AutoSize = true, Enabled = plan != null };
            remove.Click += delegate
            {
                if (plan == null || Confirmation != null) return;
                remove.Enabled = false;
                Confirmation = plan;
                DialogResult = DialogResult.OK;
            };
            root.Controls.Add(OperatorTheme.DialogActions(cancel, remove), 0, 3);
            CancelButton = cancel;
            Controls.Add(root);
            Shown += delegate
            {
                OperatorTheme.Dialog(this);
                remove.ForeColor = OperatorTheme.Error;
                cancel.Select();
                // Второй щелчок по команде вызова может попасть на кнопку нового окна.
                if (remove.Enabled && remove.ClientRectangle.Contains(remove.PointToClient(MousePosition)))
                {
                    remove.Enabled = false;
                    var delay = new Timer { Interval = SystemInformation.DoubleClickTime };
                    delay.Tick += delegate { delay.Stop(); remove.Enabled = true; };
                    FormClosed += delegate { delay.Dispose(); };
                    delay.Start();
                }
            };
        }

        internal LmRemovalConfirmation Confirmation { get; private set; }

        private static LmManifestFingerprint Copy(LmManifestFingerprint value)
        {
            return value == null ? null : new LmManifestFingerprint { Sha256 = value.Sha256 };
        }

        private static LmRemovalConfirmation CreateConfirmation(LmServiceInventoryItem item,
            string inn, ManagedLocalModuleInventoryItem module)
        {
            string serial;
            if (!LmServiceIdentity.TryParseName(item.ServiceName, out serial) || serial != item.KktSerial ||
                item.Ports == null ||
                (item.ManifestFingerprint == null && item.ManagedStateFingerprint == null) ||
                !CanonicalLmPlanHasher.IsWellFormedSha256(item.RemovalScopeSha256) ||
                (module == null) != (item.ManagedStateFingerprint == null)) return null;
            if (module != null && (module.CleanupPending || module.KktSerial != serial ||
                module.ManagedStateFingerprint == null || !CanonicalLmPlanHasher.FixedTimeEqualsHex(
                    module.ManagedStateFingerprint.Sha256, item.ManagedStateFingerprint.Sha256) ||
                string.IsNullOrEmpty(module.ApiServiceName) || string.IsNullOrEmpty(module.DatabaseServiceName) ||
                (!string.IsNullOrEmpty(inn) && inn != module.Inn) || module.KktAssignment == null ||
                module.KktAssignment.GrpcPort != item.Ports.GrpcPort ||
                module.KktAssignment.RestPort != item.Ports.RestPort ||
                module.References == null || !module.References.Contains(serial) ||
                module.RemovalScopeSha256 != item.RemovalScopeSha256 ||
                (item.Target != null && LocalModuleTargetAddress.Key(item.Target.Address, item.Target.Port) !=
                    module.Endpoint))) return null;
            var plan = new LmRemovalConfirmation
            {
                KktSerial = serial, GrpcPort = item.Ports.GrpcPort, RestPort = item.Ports.RestPort,
                ManifestFingerprint = Copy(item.ManifestFingerprint),
                ManagedStateFingerprint = Copy(item.ManagedStateFingerprint),
                RemovalScopeSha256 = item.RemovalScopeSha256, RetainedEsmWarningAccepted = true
            };
            return LmGatewayRemovalWorkflow.MatchesConfirmation(item, plan) ? plan : null;
        }

        private static string Describe(LmServiceInventoryItem item, ManagedLocalModuleInventoryItem module)
        {
            string text = (item.ManifestFingerprint == null ? "Будет удалена локальная запись комплекта" :
                "Будут удалены служба " + item.ServiceName + " и её профиль") +
                " (порты " + item.Ports.GrpcPort + " и " + item.Ports.RestPort + ").";
            if (module == null) return text + "\r\n\r\nЛМ и другие кассы сохранятся.";
            string services = module.ApiServiceName + " и " + module.DatabaseServiceName;
            if (module.References.Count == 1)
                return text + "\r\nТакже удалятся ЛМ " + module.Endpoint + ", его данные и службы " +
                    services + ".\r\nОбщие файлы среды останутся, пока нужны другим ЛМ.";
            var others = new List<string>(module.References);
            others.Remove(item.KktSerial);
            return text + "\r\n\r\nОбщий ЛМ " + module.Endpoint + ", его данные и службы " + services +
                " сохранятся для ККТ " + string.Join(", ", others) + ".";
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (keyData != Keys.PageDown && keyData != Keys.PageUp)
                return base.ProcessCmdKey(ref msg, keyData);
            int step = Math.Max(1, _details.ClientSize.Height - Font.Height);
            _details.AutoScrollPosition = new Point(0,
                Math.Max(0, -_details.AutoScrollPosition.Y + (keyData == Keys.PageDown ? step : -step)));
            return true;
        }
    }
}
