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
}
