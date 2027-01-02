using System;
using System.Collections.Generic;
using System.Drawing;
using System.Net.Http;
using System.Reflection;
using System.Threading;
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
        CheckKktSelection();
        CheckDialog(new KktSelectionDialog(new[] { new DkktDeviceInfo { KktSerial = serial, KktInn = inn,
            FnSerial = "7300000000000001", ModelName = "АТОЛ 77Ф" } }), "kkt-selection", problems);
        CheckDialog(new KktDeletionConfirmationDialog(new KktInstanceInfo { Id = serial, Port = "50401", SoftPort = "51401" },
            true), "kkt-deletion", problems);
        CheckDialog(Create("LmGatewayBindingDialog", serial, inn, "127.0.0.1:50063"), "lm-binding", problems);
        CheckDialog(Create("LmGatewayBindingDialog", serial, inn, "127.0.0.1:5995", true), "lm-credentials", problems);
        CheckRemoval();
        CheckServerRemoval();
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
            CheckServerInventory();
            CheckServerWindow(page, problems);

            var report = (Form)page.GetType().GetMethod("BuildOverviewTextDialog", Private).Invoke(page,
                new object[] { "Результат по ККТ", "small-report", "Результат тестовой диагностики." });
            CheckDialog(report, "report", problems);
        }

        if (problems.Count != 0) throw new Exception(string.Join(Environment.NewLine, problems));
    }

    public static void CheckKktSelection()
    {
        var device = new DkktDeviceInfo { KktSerial = "00105700000001" };
        using (var dialog = new KktSelectionDialog(new[] { device }))
        {
            var grid = (DataGridView)Field(dialog, "_grid");
            grid.Rows[0].Selected = true;
            var click = typeof(DataGridView).GetMethod("OnCellDoubleClick", Private);
            click.Invoke(grid, new object[] { new DataGridViewCellEventArgs(0, -1) });
            if (dialog.DialogResult == DialogResult.OK)
                throw new Exception("A column header must not confirm the selected KKT.");
            click.Invoke(grid, new object[] { new DataGridViewCellEventArgs(0, 0) });
            if (dialog.DialogResult != DialogResult.OK)
                throw new Exception("A data row must confirm the selected KKT.");
        }
    }

    public static IList<LocalModuleMsiInventoryItem> CheckServerInventory()
    {
        var pageType = typeof(LmGatewayPage);
        var snapshotType = pageType.Assembly.GetType(
            "EsmTspiot.WinForms.Shared.LocalModuleMsiOperatorInventorySnapshot", true);
        var snapshot = Activator.CreateInstance(snapshotType, true);
        snapshotType.GetProperty("BaseInventory", Private).SetValue(snapshot,
            new LocalModuleBaseInventory { IsInstalled = true, ApiPort = 5995 }, null);
        const BindingFlags serverMethods = BindingFlags.Static | BindingFlags.NonPublic;
        var display = (IList<LocalModuleMsiInventoryItem>)pageType
            .GetMethod("GetServerDisplayModules", serverMethods).Invoke(null, new[] { snapshot });
        var removable = (IList<LocalModuleMsiInventoryItem>)pageType
            .GetMethod("SelectServerLocalModules", serverMethods).Invoke(null, new[] { snapshot });
        if (display.Count != 1 || display[0].ApiPort != 5995 || removable.Count != 0)
            throw new Exception("A standalone base LM must appear in the server table without becoming removable.");
        return display;
    }

    private static void CheckServerWindow(LmGatewayPage page, List<string> problems)
    {
        int calls = 0;
        int uiThread = Thread.CurrentThread.ManagedThreadId;
        Func<CancellationToken, ListViewItem[]> read = delegate(CancellationToken token)
        {
            if (Thread.CurrentThread.ManagedThreadId == uiThread)
                throw new Exception("Server inventory read blocked the UI thread.");
            if (Interlocked.Increment(ref calls) == 2) throw new System.IO.IOException("test read error");
            return new[] { new ListViewItem(new[] { "—", "regime", "5995", "192.0.2.1:5995", "службы работают" }) { Name = "base" } };
        };
        using (var dialog = (Form)page.GetType().GetMethod("BuildLocalModuleServerWindow", Private)
            .Invoke(page, new object[] { read }))
        {
            dialog.Show();
            var layout = (TableLayoutPanel)dialog.Controls[0];
            var table = (ListView)layout.GetControlFromPosition(0, 3);
            var status = (Label)layout.GetControlFromPosition(0, 4);
            var countRow = (FlowLayoutPanel)layout.GetControlFromPosition(0, 2);
            var count = (NumericUpDown)countRow.Controls[1];
            WaitForServer(delegate { return table.Items.Count == 1; });
            table.Items[0].Selected = true;
            count.Value = 3;
            WaitForServer(delegate { return status.Text.Contains("test read error"); });
            if (!status.Text.Contains("Данные на") || table.SelectedItems.Count != 1 || count.Value != 3)
                throw new Exception("Failed inventory read lost its timestamp, selected row or requested count.");
            CheckDialog(dialog, "lm-server", problems);
        }
    }

    private static void WaitForServer(Func<bool> ready)
    {
        DateTime deadline = DateTime.UtcNow.AddSeconds(12);
        while (!ready() && DateTime.UtcNow < deadline)
        {
            Application.DoEvents();
            Thread.Sleep(10);
        }
        if (!ready()) throw new Exception("Server window refresh timed out.");
    }

    public static void CheckServerRemoval()
    {
        var removing = new[] { new LocalModuleMsiInventoryItem { Inn = LocalModuleServerKey.Format(3),
            CloneOrdinal = 0, ApiPort = 5995, InstalledByApplication = true } };
        var other = new[] { new LocalModuleMsiInventoryItem { Inn = "1234567894", CloneOrdinal = 1, ApiPort = 6995 } };
        var kkts = new[] { new LmGatewayKkt { KktInn = other[0].Inn, KktSerial = "00105700000001" },
            new LmGatewayKkt { KktInn = other[0].Inn, KktSerial = "00105700000002" } };
        var links = new[] { new LmCatalogReference { Endpoint = "localhost:6995", KktSerial = kkts[0].KktSerial } };
        string text = LmGatewayPage.DescribeServerRemoval(removing, other, links, kkts);
        foreach (string value in new[] { "№3", "regime1", "yenisei1", "6995", "EPMD", kkts[0].KktSerial, kkts[1].KktSerial })
            if (!text.Contains(value)) throw new Exception("Missing dependency in the server removal plan: " + value);
        using (var dialog = LmGatewayPage.ServerRemovalDialog(text, true))
        {
            dialog.Show();
            Application.DoEvents();
            AssertActions(dialog);
            Capture(dialog, "server-removal");
            if (!((Button)dialog.CancelButton).Focused || dialog.AcceptButton != null)
                throw new Exception("Server removal must not be the default action.");
            dialog.Size = dialog.MinimumSize;
            Application.DoEvents();
            AssertActions(dialog);
            ((Button)dialog.CancelButton).PerformClick();
            if (dialog.DialogResult != DialogResult.Cancel) throw new Exception("Cancellation failed.");
        }
    }

    public static void CheckRemoval()
    {
        const string serial = "00105700000002", inn = "1234567894", first = "00105700000001";
        var module = new ManagedLocalModuleInventoryItem
        {
            KktSerial = serial, Inn = inn, Endpoint = "127.0.0.1:6995",
            ApiServiceName = "regime1", DatabaseServiceName = "yenisei1",
            ManagedStateFingerprint = new LmManifestFingerprint { Sha256 = new string('b', 64) },
            KktAssignment = new ManagedKktAssignment { RestPort = 15002, GrpcPort = 45002 },
            References = new List<string> { serial, first }
        };
        var item = new LmServiceInventoryItem { KktSerial = serial, Role = LmServiceRole.Managed,
            ServiceName = LmServiceIdentity.CreateName(serial), Ports = new LmGatewayPorts(45002, 15002),
            Target = new LmGatewayTarget("localhost", 6995), ManagedStateFingerprint = module.ManagedStateFingerprint,
            ManifestFingerprint = new LmManifestFingerprint { Sha256 = new string('a', 64) } };
        foreach (string action in new[] { "enter", "esc", "close", "shared", "single", "conflict", "long" })
        {
            if (action == "single") module.References.Remove(first);
            if (action == "long")
                for (int i = 3; i <= 32; i++) module.References.Add(i.ToString("D14"));
            item.RemovalScopeSha256 = module.RemovalScopeSha256 =
                CanonicalLmPlanHasher.ComputeRemovalScope(new string('e', 64), module.References);
            using (var dialog = new LmGatewayRemovalDialog(item, action == "conflict" ? "7701234560" : inn, module))
            {
                dialog.Show();
                dialog.Size = new Size(520, 320);
                Application.DoEvents();
                var cancel = (Button)dialog.CancelButton;
                var remove = (Button)cancel.Parent.Controls[1];
                if (!cancel.Focused || dialog.AcceptButton != null || dialog.Confirmation != null ||
                    remove.Text != "Удалить комплект" || ContainsInput(dialog))
                    throw new Exception("Removal must require one explicit action, with Cancel initially focused.");
                if (action == "enter" || action == "esc")
                    typeof(Form).GetMethod("ProcessDialogKey", Private).Invoke(dialog,
                        new object[] { action == "enter" ? Keys.Enter : Keys.Escape });
                else if (action == "close") dialog.Close();
                else if (action == "conflict")
                {
                    if (remove.Enabled) throw new Exception("Conflicting INN must block removal.");
                }
                else
                {
                    WaitForServer(delegate { return remove.Enabled; });
                    var details = (Panel)Field(dialog, "_details");
                    string text = details.Controls[0].Text;
                    if ((action == "shared" && (!text.Contains(first) || !text.Contains("сохранятся"))) ||
                        (action == "single" && !text.Contains("удалятся ЛМ")))
                        throw new Exception("Scope of LM removal was not shown.");
                    if (action == "long")
                    {
                        for (int i = 0; i < 12; i++)
                            dialog.GetType().GetMethod("ProcessCmdKey", Private).Invoke(dialog,
                                new object[] { new Message(), Keys.PageDown });
                        if (details.Controls[0].Bottom > details.ClientSize.Height || details.HorizontalScroll.Visible)
                            throw new Exception("Last neighbour must be reachable by keyboard.");
                    }
                    AssertActions(dialog);
                    Capture(dialog, action == "shared" ? "lm-removal" : "lm-removal-" + action);
                    remove.PerformClick();
                    var plan = dialog.Confirmation;
                    remove.PerformClick();
                    if (dialog.DialogResult != DialogResult.OK || plan == null ||
                        plan != dialog.Confirmation || !LmGatewayRemovalWorkflow.MatchesConfirmation(item, plan))
                        throw new Exception("Removal did not yield exactly one matching confirmation.");
                    continue;
                }
                if (dialog.Confirmation != null) throw new Exception("Unintended confirmation by " + action);
            }
        }
    }

    private static bool ContainsInput(Control parent)
    {
        foreach (Control child in parent.Controls)
            if (child is TextBoxBase || child is CheckBox || ContainsInput(child)) return true;
        return false;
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
            Capture(dialog, key);
        }
    }

    private static void Capture(Form dialog, string key)
    {
        string directory = Environment.GetEnvironmentVariable("MULTIKKT_UI_SCREENSHOT_DIR");
        if (!string.IsNullOrEmpty(directory))
            using (var bitmap = new Bitmap(dialog.Width, dialog.Height))
            {
                dialog.DrawToBitmap(bitmap, new Rectangle(Point.Empty, dialog.Size));
                bitmap.Save(System.IO.Path.Combine(directory, "small-" + key + ".png"));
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
