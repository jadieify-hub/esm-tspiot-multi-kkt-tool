using System;
using System.Collections.Generic;
using System.Drawing;
using System.Net.Http;
using System.Reflection;
using System.Windows.Forms;
using EsmTspiot.Shared.Models;
using EsmTspiot.Shared.Services;
using EsmTspiot.WinForms.Shared;

public static class SmallWindowCheck
{
    private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
    private static readonly Size SmallWorkspace = new Size(920, 640);

    public static void Run()
    {
        const string serial = "00105700000001";
        const string inn = "1234567894";
        var kkt = new LmGatewayKkt { KktSerial = serial, KktInn = inn };
        var msi = new LocalModuleInstallerSelection { FileName = "regime-2.7.1-1.msi",
            ProductVersion = "2.7.1", SourcePath = @"C:\Installers\regime-2.7.1-1.msi" };
        var problems = new List<string>();
        CheckDialog(new KktSelectionDialog(new[] { new DkktDeviceInfo { KktSerial = serial, KktInn = inn,
            FnSerial = "7300000000000001", ModelName = "АТОЛ 77Ф" } }), "kkt-selection", problems);
        CheckDialog(new KktDeletionConfirmationDialog(new KktInstanceInfo { Id = serial, Port = "50401", SoftPort = "51401" },
            true), "kkt-deletion", problems);
        CheckDialog(Create("LmGatewayBindingDialog", serial, inn, "127.0.0.1:50063"), "lm-binding", problems);
        CheckDialog(Create("LmGatewayBindingDialog", serial, inn, "127.0.0.1:5995", true), "lm-credentials", problems);
        CheckDialog(Create("LmGatewayRemovalDialog", new LmServiceInventoryItem { KktSerial = serial }, inn),
            "lm-removal", problems);
        CheckDialog(Create("LmSetupDialog", new[] { kkt, new LmGatewayKkt { KktSerial = "00105700000002",
            KktInn = "7701234560" } }, new Dictionary<string, string> { { inn, "127.0.0.1:5995" } }, null, null),
            "lm-settings", problems);
        CheckDialog(Create("LocalModuleInstallerConfirmationDialog", msi), "msi", problems);
        CheckDialog(Create("LocalModuleInstallerConfirmationDialog", msi,
            "ККТ " + serial + " · ИНН " + inn + " · 127.0.0.1:5995"), "msi-plan", problems);
        CheckDialog(Create("SupportDevelopmentDialog"), "support", problems);

        var ports = new SetupFlowCheck.Connections();
        using (var form = new MainForm(new TspiotApiClient(new HttpClient(new SetupFlowCheck.Transport(ports))), ports))
        {
            form.Show();
            form.Size = SmallWorkspace;
            var tabs = (TabControl)Field(form, "_workspaceTabs");
            for (int i = 0; i < tabs.TabCount; i++)
            {
                tabs.SelectedIndex = i;
                Application.DoEvents();
                RecordProblems(form, tabs.SelectedTab.Text, problems);
            }
            var page = (LmGatewayPage)Field(form, "_lmGatewayPage");
            Func<IList<LocalModuleMsiInventoryItem>> readModules = delegate { return new LocalModuleMsiInventoryItem[0]; };
            CheckDialog((Form)page.GetType().GetMethod("BuildLocalModuleServerWindow", Private).Invoke(page,
                new object[] { readModules }), "lm-server", problems);

            var report = (Form)page.GetType().GetMethod("BuildOverviewTextDialog", Private).Invoke(page,
                new object[] { "Результат по ККТ", "small-report", "Результат тестовой диагностики." });
            CheckDialog(report, "report", problems);
        }

        if (problems.Count != 0) throw new Exception(string.Join(Environment.NewLine, problems));
    }

    private static Form Create(string type, params object[] args)
    {
        return (Form)Activator.CreateInstance(typeof(MainForm).Assembly.GetType("EsmTspiot.WinForms.Shared." + type, true),
            BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic, null, args, null);
    }

    private static object Field(object target, string name)
    {
        return target.GetType().GetField(name, Private).GetValue(target);
    }

    private static void CheckDialog(Form dialog, string key, List<string> problems)
    {
        using (dialog)
        {
            dialog.Show();
            if (dialog.FormBorderStyle == FormBorderStyle.Sizable && !dialog.MinimumSize.IsEmpty)
                dialog.Size = dialog.MinimumSize;
            Application.DoEvents();
            RecordProblems(dialog, dialog.Text, problems);
            string directory = Environment.GetEnvironmentVariable("MULTIKKT_UI_SCREENSHOT_DIR");
            if (!string.IsNullOrEmpty(directory))
                using (var bitmap = new Bitmap(dialog.Width, dialog.Height))
                {
                    dialog.DrawToBitmap(bitmap, new Rectangle(Point.Empty, dialog.Size));
                    bitmap.Save(System.IO.Path.Combine(directory, "small-" + key + ".png"));
                }
        }
    }

    internal static void AssertActions(Form form)
    {
        var problems = new List<string>();
        RecordProblems(form, form.Text, problems);
        if (problems.Count != 0) throw new Exception(string.Join(Environment.NewLine, problems));
    }

    private static void RecordProblems(Control parent, string title, List<string> problems)
    {
        foreach (Control child in parent.Controls)
        {
            if (!child.Visible) continue;
            if (child is IButtonControl || child is CheckBox)
            {
                Rectangle bounds = child.RectangleToScreen(child.ClientRectangle);
                for (Control ancestor = parent; ancestor != null; ancestor = ancestor.Parent)
                {
                    Rectangle viewport = ancestor.RectangleToScreen(ancestor.ClientRectangle);
                    if (viewport.Contains(bounds)) continue;
                    var scroll = ancestor as ScrollableControl;
                    if (scroll != null && scroll.VerticalScroll.Visible && bounds.Height <= viewport.Height &&
                        bounds.Left >= viewport.Left && bounds.Right <= viewport.Right) continue;
                    problems.Add(title + ": " + child.Text + " is clipped by " + ancestor.GetType().Name +
                        " " + ancestor.Bounds + ", button " + child.Bounds);
                    break;
                }
            }
            RecordProblems(child, title, problems);
        }
    }
}
