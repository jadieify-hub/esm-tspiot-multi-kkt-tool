using System;
using System.Net.Http;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;
using EsmTspiot.Shared.Logging;
using EsmTspiot.Shared.Services;
using EsmTspiot.WinForms.Shared;

public static class AntdWorkingCheck
{
    public static void Run()
    {
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        var ports = new SetupFlowCheck.Connections();
        using (var form = new MainForm(new TspiotApiClient(new HttpClient(new SetupFlowCheck.Transport(ports))), ports))
        {
            form.Show();
            var log = (TextBox)typeof(MainForm).GetField("_logTextBox", flags).GetValue(form);
            var copy = (Control)typeof(MainForm).GetField("_copyDiagnosticsButton", flags).GetValue(form);
            typeof(MainForm).GetMethod("ShowJournal", flags).Invoke(form, null);
            var journal = (Form)typeof(MainForm).GetField("_journalWindow", flags).GetValue(form);
            Application.DoEvents();
            var copyFull = FindControl(journal, "copy-full-journal-button");
            var collect = FindControl(journal, "collect-diagnostics-button");
            CheckJournalLayout(journal, log, copy, copyFull, collect);
            journal.Size = journal.MinimumSize;
            journal.PerformLayout();
            Application.DoEvents();
            CheckJournalLayout(journal, log, copy, copyFull, collect);
            if (IsGitHubHostedCi())
                CheckFullJournalCopy(copyFull);
            journal.Close();
            FieldInfo modeField = typeof(MainForm).GetField("_navigation", flags);
            if (modeField == null || !(modeField.GetValue(form) is AntdUI.Segmented))
                throw new Exception("The working wizard must use the approved segmented mode selector.");
            var mode = (AntdUI.Segmented)modeField.GetValue(form);
            if (!mode.TabStop || !mode.CanSelect)
                throw new Exception("The operator must be able to focus the mode selector with Tab.");
            PressKey(mode, Keys.Right);
            if (mode.SelectIndex != 1)
                throw new Exception("The real mode selector must accept keyboard arrows.");
            typeof(MainForm).GetMethod("SetBusy", flags).Invoke(form, new object[] { true });
            PressKey(mode, Keys.Left);
            mode.GetType().GetMethod("OnMouseClick", flags).Invoke(mode, new object[] {
                new MouseEventArgs(MouseButtons.Left, 1, mode.Width / 6, mode.Height / 2, 0) });
            if (mode.SelectIndex != 1 || !mode.Enabled || mode.TabStop)
                throw new Exception("Busy navigation must keep normal colors and ignore mouse and keyboard input.");
            typeof(MainForm).GetMethod("SetBusy", flags).Invoke(form, new object[] { false });
            PressKey(mode, Keys.Home);
            if (mode.SelectIndex != 0)
                throw new Exception("Home must select the first mode.");
            var tabs = (TabControl)typeof(MainForm).GetField("_workspaceTabs", flags).GetValue(form);
            var inventory = (Control)typeof(MainForm).GetField("_lmGatewayPage", flags).GetValue(form);
            var wizardGrid = (Control)typeof(MainForm).GetField("_discoveredKktsGrid", flags).GetValue(form);
            if (tabs.TabPages.Count != 3 || !tabs.TabPages[2].Contains(inventory) ||
                tabs.TabPages[2].Contains(wizardGrid))
                throw new Exception("The working inventory must be a distinct real page, not the setup form with a different heading.");
            var navigation = (Control)typeof(MainForm).GetField("_navigation", flags).GetValue(form);
            navigation.GetType().GetProperty("SelectIndex").SetValue(navigation, 2, null);
            Application.DoEvents();
            if (tabs.SelectedTab != tabs.TabPages[2] || !inventory.Visible || wizardGrid.Visible)
                throw new Exception("Selecting inventory must display only the real inventory page.");
            tabs.SelectedTab = tabs.TabPages[0];
            Application.DoEvents();
            if ((int)navigation.GetType().GetProperty("SelectIndex").GetValue(navigation, null) != 0)
                throw new Exception("Workflow-driven navigation must update the visible selector too.");
        }
        CheckScaledSteps();
    }

    private static Control FindControl(Control parent, string name)
    {
        Control[] matches = parent.Controls.Find(name, true);
        if (matches.Length != 1)
            throw new Exception("Journal control is missing: " + name);
        return matches[0];
    }

    private static void CheckJournalLayout(Form journal, TextBox log, Control copy,
        Control copyFull, Control collect)
    {
        if (copy.Bottom > copy.Parent.ClientSize.Height ||
            copy.RectangleToScreen(copy.ClientRectangle).IntersectsWith(log.RectangleToScreen(log.ClientRectangle)))
            throw new Exception("Log toolbar buttons must fit above the log without overlap.");
        AssertJournalButtonVisible(journal, log, copyFull);
        AssertJournalButtonVisible(journal, log, collect);
    }

    private static void AssertJournalButtonVisible(Form journal, TextBox log, Control button)
    {
        if (!button.Visible)
            throw new Exception("Journal button must be visible: " + button.Name);
        System.Drawing.Rectangle screen = button.RectangleToScreen(button.ClientRectangle);
        if (!journal.RectangleToScreen(journal.ClientRectangle).Contains(screen))
            throw new Exception("Journal button is clipped by the journal: " + button.Name);
        for (Control parent = button.Parent; parent != null; parent = parent.Parent)
            if (!parent.RectangleToScreen(parent.ClientRectangle).Contains(screen))
                throw new Exception("Journal button is clipped by its container: " + button.Name);
        if (screen.IntersectsWith(log.RectangleToScreen(log.ClientRectangle)))
            throw new Exception("Journal button must not overlap the log: " + button.Name);
        foreach (Control sibling in button.Parent.Controls)
            if (sibling != button && sibling.Visible && sibling.Bounds.IntersectsWith(button.Bounds))
                throw new Exception("Journal buttons must not overlap: " + button.Name);
    }

    private static bool IsGitHubHostedCi()
    {
        return string.Equals(Environment.GetEnvironmentVariable("GITHUB_ACTIONS"), "true",
                StringComparison.Ordinal) &&
            string.Equals(Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT"), "github-hosted",
                StringComparison.Ordinal);
    }

    private static void CheckFullJournalCopy(Control button)
    {
        string marker = "UI-JOURNAL-MARKER-" + Guid.NewGuid().ToString("N");
        FieldTrace.Decision(marker);
        string httpMarker = "UI-HTTP-MARKER-" + Guid.NewGuid().ToString("N");
        long requestId = FieldTrace.BeginHttp("ui-journal-copy", null, "GET",
            "http://127.0.0.1/" + httpMarker, null);
        FieldTrace.EndHttp(requestId, 200, "OK",
            "{\"marker\":\"" + httpMarker + "\"}", "ok");
        ((AntdUI.Button)button).PerformClick();
        DateTime deadline = DateTime.UtcNow.AddSeconds(15);
        string text = null;
        while (DateTime.UtcNow < deadline)
        {
            Application.DoEvents();
            try { text = Clipboard.GetText(); }
            catch (ExternalException) { text = null; }
            if (text != null &&
                text.IndexOf(marker, StringComparison.Ordinal) >= 0 &&
                text.IndexOf("===== HTTP-журнал =====", StringComparison.Ordinal) >= 0 &&
                text.IndexOf(httpMarker, StringComparison.Ordinal) >= 0)
            {
                Console.WriteLine("FULL_JOURNAL_CLIPBOARD_OK");
                return;
            }
            Thread.Sleep(50);
        }
        throw new Exception("Copy full journal must put the log marker and HTTP heading into the clipboard.");
    }

    private static void CheckScaledSteps()
    {
        Type type = typeof(MainForm).Assembly.GetType("EsmTspiot.WinForms.Shared.SetupStepStrip", true);
        try
        {
            foreach (float factor in new[] { 1F, 1.25F, 1.5F })
            {
                AntdUI.Config.SetDpi(factor);
                using (var host = new Form())
                using (var steps = (Control)Activator.CreateInstance(type, true))
                {
                    var row = new FlowLayoutPanel { Dock = DockStyle.Fill };
                    host.Controls.Add(row);
                    row.Controls.Add(steps);
                    host.ClientSize = new System.Drawing.Size((int)(520 * factor), (int)(32 * factor));
                    steps.Font = new System.Drawing.Font(steps.Font.FontFamily, steps.Font.Size * factor);
                    host.Show();
                    Application.DoEvents();
                    var label = (Label)steps;
                    if (label.Text != "Шаг 1 из 3" || !row.ClientRectangle.Contains(label.Bounds) ||
                        label.PreferredSize.Width > label.ClientSize.Width || label.PreferredHeight > label.ClientSize.Height)
                        throw new Exception("The compact step label must fit at scale " + factor +
                            ": row " + row.ClientRectangle + ", label " + label.Bounds + ", text " + label.PreferredSize);
                    string directory = Environment.GetEnvironmentVariable("MULTIKKT_UI_SCREENSHOT_DIR");
                    if (!string.IsNullOrEmpty(directory))
                        using (var bitmap = new System.Drawing.Bitmap(host.Width, host.Height))
                        {
                            host.DrawToBitmap(bitmap, new System.Drawing.Rectangle(System.Drawing.Point.Empty, host.Size));
                            bitmap.Save(System.IO.Path.Combine(directory, "steps-geometry-" + (int)(factor * 100) + ".png"));
                        }
                }
            }
        }
        finally { AntdUI.Config.SetDpi(null); }
    }

    internal static void PressKey(Control control, Keys key)
    { SendMessage(control.Handle, 0x100, (IntPtr)key, IntPtr.Zero); }

    [DllImport("user32.dll")]
    private static extern IntPtr SendMessage(IntPtr handle, int message, IntPtr wparam, IntPtr lparam);
}
