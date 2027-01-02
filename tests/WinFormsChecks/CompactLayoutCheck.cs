using System;
using System.Drawing;
using System.IO;
using System.Net.Http;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using EsmTspiot.Shared.Services;
using EsmTspiot.WinForms.Shared;

public static class CompactLayoutCheck
{
    private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;

    public static void Run()
    {
        CheckStartupBounds();
        CheckUpdates();
        var ports = new SetupFlowCheck.Connections();
        var transport = new SetupFlowCheck.Transport(ports);
        using (var form = new MainForm(new TspiotApiClient(new HttpClient(transport)), ports))
        {
            form.Show();
            CheckQuickStart(form);
            if (form.FormBorderStyle != FormBorderStyle.Sizable || !form.MaximizeBox)
                throw new Exception("The operator window must provide native edge resizing and maximize.");
            NativeRect bounds;
            if (!GetWindowRect(form.Handle, out bounds)) throw new Exception("The native window bounds are unavailable.");
            int corner = ((bounds.Bottom - 3) << 16) | ((bounds.Right - 3) & 0xffff);
            if (SendMessage(form.Handle, 0x84, IntPtr.Zero, (IntPtr)corner).ToInt32() != 17)
                throw new Exception("Windows must recognize the actual bottom-right resize corner.");
            if (((Control)Field(form, "_navigation")).Height > 48)
                throw new Exception("Navigation must fit its compact row without clipping.");
            var page = (LmGatewayPage)Field(form, "_lmGatewayPage");
            Await(page.RefreshAsync());
            ((TabControl)Field(form, "_workspaceTabs")).SelectedIndex = 2;
            form.Size = new Size(920, 640);
            Application.DoEvents();
            var grid = (DataGridView)Field(page, "_grid");
            Size smallClient = form.ClientSize;
            Size smallGrid = grid.Size;
            Capture(form, "compact-01-inventory-empty.png");
            form.Size = new Size(1000, 740);
            Application.DoEvents();
            Size clientGrowth = form.ClientSize - smallClient;
            Size gridGrowth = grid.Size - smallGrid;
            // Allow one scrollbar of layout variation, but require real growth on both axes.
            if (clientGrowth.Width <= SystemInformation.VerticalScrollBarWidth ||
                clientGrowth.Height <= SystemInformation.HorizontalScrollBarHeight ||
                gridGrowth.Width < clientGrowth.Width - SystemInformation.VerticalScrollBarWidth ||
                gridGrowth.Height < clientGrowth.Height - SystemInformation.HorizontalScrollBarHeight)
                throw new Exception("Resizing must expand the inventory. Client: " + smallClient + " -> " +
                    form.ClientSize + ", grid: " + smallGrid + " -> " + grid.Size);
            var stateColumn = grid.Columns["LmState"];
            var stateBounds = grid.GetColumnDisplayRectangle(stateColumn.Index, false);
            if (stateBounds.Width != stateColumn.Width || !grid.ClientRectangle.Contains(stateBounds))
                throw new Exception("The LM state must be fully visible at 1000 pixels without scrolling.");
            Capture(form, "compact-02-inventory-large.png");
            var activeUrl = (TextBox)Field(form, "_baseUrlTextBox");
            var url = (TextBox)Field(form, "_connectionUrlDraft");
            var driverPort = (TextBox)Field(form, "_connectionPortDraft");
            Invoke(form, "ShowConnectionSettings");
            var connection = (Form)Field(form, "_connectionDialog");
            AssertAppIcon(connection);
            if (url.FindForm() != connection || driverPort.FindForm() != connection || connection.Owner != form)
                throw new Exception("Connection drafts must live in the owned settings window.");
            SmallWindowCheck.AssertActions(connection);
            Capture(connection, "compact-03-connection.png");
            string original = activeUrl.Text;
            url.Text = "http://127.0.0.1:51078";
            if (activeUrl.Text != original)
                throw new Exception("Changing a draft must not invalidate the current endpoint or its rows.");
            transport.PendingInstances = new TaskCompletionSource<HttpResponseMessage>();
            transport.PendingInstances.SetResult(new HttpResponseMessage(System.Net.HttpStatusCode.ServiceUnavailable));
            Await((Task)Invoke(form, "CheckConnectionDraftAsync"));
            if (activeUrl.Text != original || !(bool)Field(form, "_esmDataStale"))
                throw new Exception("A failed connection trial must preserve the active endpoint and mark its data stale.");
            transport.PendingInstances = null;
            Await(page.RefreshAsync());
            connection.Close();
            if (connection.IsDisposed || url.IsDisposed)
                throw new Exception("Closing connection settings must preserve its controls.");
            Invoke(form, "ShowConnectionSettings");
            if (url.Text != original)
                throw new Exception("Reopening connection settings discards an unverified address.");
            Invoke(form, "SetBusy", true);
            if (url.Enabled || driverPort.Enabled || ((Control)Field(form, "_checkButton")).Enabled)
                throw new Exception("Connection fields must stay locked while an operation is running.");
            Invoke(form, "SetBusy", false);
            connection.Close();
            Size beforeService = grid.Size;
            Invoke(page, "ShowServiceOperations");
            var service = (Form)Field(page, "_serviceOperationsWindow");
            AssertAppIcon(service);
            AssertCentered(form, service);
            if (!service.Visible || service.Owner != form || grid.Size != beforeService)
                throw new Exception("Service operations must open separately without shrinking the inventory.");
            var installerPath = (TextBox)Field(page, "_localModuleInstallerPathTextBox");
            installerPath.Text = @"C:\Installers\regime-2.6.1-7.msi";
            var viewport = (Panel)Field(page, "_serviceOperations");
            var reset = (Control)Field(page, "_resetControllersButton");
            Size originalServiceSize = service.Size;
            foreach (Size size in new[] { originalServiceSize, service.MinimumSize })
            {
                service.Size = size;
                Application.DoEvents();
                foreach (string field in new[] { "_ensureLocalModulesButton", "_ensureControllersButton", "_bindAllEsmButton" })
                {
                    var action = (Control)Field(page, field);
                    AssertServiceControlVisible(action);
                }
                Capture(service, "service-operations-" + size.Width + "x" + size.Height + ".png");
                if (size == service.MinimumSize) viewport.ScrollControlIntoView(reset);
                AssertServiceControlVisible(reset);
                viewport.AutoScrollPosition = Point.Empty;
            }
            service.Size = originalServiceSize;
            Capture(service, "compact-04-service-operations.png");
            foreach (string name in new[] { "LmRole", "LmInstallRoot", "LmOwnership" })
                if (!grid.Columns[name].Visible)
                    throw new Exception("All existing technical columns must remain available in the inventory table.");
            Invoke(form, "SetBusy", true);
            if (((Control)Field(page, "_ensureLocalModulesButton")).Enabled)
                throw new Exception("The separate service window must share the operation lock.");
            Invoke(form, "SetBusy", false);
            transport.PendingInstances = new TaskCompletionSource<HttpResponseMessage>();
            Task pending = page.RefreshAsync();
            var stop = (AntdUI.Button)Field(page, "_serviceCancelButton");
            if (!stop.Visible || !stop.Enabled)
                throw new Exception("The service window must offer Stop for its running operation.");
            stop.PerformClick();
            if (!((CancellationTokenSource)Field(page, "_cancellation")).IsCancellationRequested)
                throw new Exception("The service Stop button must cancel the real shared operation.");
            transport.PendingInstances.SetCanceled();
            Await(pending);
            service.Close();
            if (service.IsDisposed)
                throw new Exception("Closing service operations must preserve its original controls.");
            form.Location = new Point(form.Left + 64, form.Top + 32);
            Rectangle workingArea = Screen.FromControl(form).WorkingArea;
            service.Height = workingArea.Height + 80;
            Invoke(page, "ShowServiceOperations");
            AssertCentered(form, service);
            if (!workingArea.Contains(service.Bounds))
                throw new Exception("Reopening the resized service window must fit the owner's working area.");
            Point opened = service.Location;
            form.Left += 24;
            Invoke(page, "ShowServiceOperations");
            if (service.Location != opened || service.Modal)
                throw new Exception("Activating a visible modeless service window must preserve its position.");
        }
    }

    private static void CheckStartupBounds()
    {
        var sizing = typeof(MainForm).GetMethod("StartupBounds", BindingFlags.Static | BindingFlags.NonPublic);
        var small = new Rectangle(-1366, 40, 1366, 728);
        var large = new Rectangle(0, 0, 1920, 1040);
        var compact = (Rectangle)sizing.Invoke(null, new object[] { small, 96 });
        var normal = (Rectangle)sizing.Invoke(null, new object[] { large, 96 });
        if (!small.Contains(compact) || !large.Contains(normal) ||
            compact.Width <= 1120 || compact.Height < 690 ||
            normal.Width <= compact.Width || normal.Height <= compact.Height)
            throw new Exception("Startup should make use of each screen's working area and remain centered.");
        foreach (int dpi in new[] { 120, 144 })
        {
            var scaled = (Rectangle)sizing.Invoke(null, new object[] { small, dpi });
            if (!small.Contains(scaled) || scaled.X != small.X + (small.Width - scaled.Width) / 2)
                throw new Exception("Startup must remain inside a scaled monitor with a taskbar.");
        }
    }

    private static void CheckQuickStart(MainForm form)
    {
        string directory = Path.Combine(Path.GetTempPath(), "MultiKKT-guide-" + Guid.NewGuid().ToString("N"));
        string marker = Path.Combine(directory, "seen");
        int shown = 0;
        bool fits = false, markedBeforeClose = false;
        System.Windows.Forms.MethodInvoker dismiss = delegate {
            foreach (Form dialog in Application.OpenForms)
            {
                if (!dialog.Modal) continue;
                shown++;
                try
                {
                    if (shown == 1)
                    {
                        markedBeforeClose = File.Exists(marker);
                        fits = dialog.Owner == form && form.Bounds.Contains(dialog.Bounds);
                        foreach (Control area in dialog.Controls)
                            foreach (Control item in area.Controls)
                                fits &= item.Visible && area.ClientRectangle.Contains(item.Bounds);
                        SmallWindowCheck.AssertActions(dialog);
                        Capture(dialog, "quick-start-guide.png");
                    }
                }
                finally
                {
                    if (shown == 1) dialog.Close();
                    else dialog.AcceptButton.PerformClick();
                }
                break;
            }
        };
        try
        {
            form.Size = new Size(920, 640);
            form.BeginInvoke(dismiss);
            Invoke(form, "ShowQuickStartIfNew", marker);
            if (shown != 1 || !fits || markedBeforeClose || !File.Exists(marker))
                throw new Exception("The first-run guide must fit its owner and mark the profile only after dismissal.");
            Capture(form, "quick-start-dismissed.png");
            form.BeginInvoke(dismiss);
            Invoke(form, "ShowQuickStartIfNew", marker);
            Application.DoEvents();
            if (shown != 1) throw new Exception("A returning user must start directly in the workspace.");
            form.Size = new Size(1000, 740);
            form.BeginInvoke(dismiss);
            form.MainMenuStrip.Items.Find("quick-start-help", true)[0].PerformClick();
            if (shown != 2) throw new Exception("Help must reopen the guide after its first-run marker exists.");
        }
        finally
        {
            if (File.Exists(marker)) File.Delete(marker);
            if (Directory.Exists(directory)) Directory.Delete(directory);
        }
    }

    private static void AssertServiceControlVisible(Control action)
    {
        Rectangle bounds = action.RectangleToScreen(action.ClientRectangle);
        for (Control parent = action.Parent; parent != null; parent = parent.Parent)
            if (!action.Visible || !parent.RectangleToScreen(parent.ClientRectangle).Contains(bounds))
                throw new Exception("Service action is clipped: " + action.Text + " by " +
                    parent.GetType().Name + " " + parent.Bounds + ".");
    }

    private static void AssertCentered(Form owner, Form child)
    {
        Rectangle area = Screen.FromControl(owner).WorkingArea;
        int x = Math.Max(area.Left, Math.Min(area.Right - child.Width, owner.Left + (owner.Width - child.Width) / 2));
        int y = Math.Max(area.Top, Math.Min(area.Bottom - child.Height, owner.Top + (owner.Height - child.Height) / 2));
        if (Math.Abs(child.Left - x) > 1 || Math.Abs(child.Top - y) > 1)
            throw new Exception("Service window must open centered on its owner: " + owner.Bounds + " / " + child.Bounds);
    }

    private static void CheckUpdates()
    {
        var ports = new SetupFlowCheck.Connections();
        using (var form = new MainForm(new TspiotApiClient(new HttpClient(new SetupFlowCheck.Transport(ports))), ports))
        {
            var transport = new UpdateTransport();
            using (var pendingClient = new HttpClient(transport))
            {
                form.Show();
                Task check = (Task)Invoke(form, "CheckForUpdatesAsync", pendingClient);
                if (check.IsCompleted || (bool)Field(form, "_busy"))
                    throw new Exception("Startup update lookup must leave the operator UI usable while HTTP is pending.");
                transport.Response.SetResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK) {
                    Content = new StringContent("{\"tag_name\":\"v99.1.0\",\"draft\":false,\"prerelease\":false}") });
                Await(check);
                var notice = (ToolStripMenuItem)Field(form, "_updateAvailableMenuItem");
                if (!notice.Visible || !notice.Text.Contains("v99.1.0"))
                    throw new Exception("A new official release must appear in the compact top menu.");
                Await((Task)Invoke(form, "CheckForUpdatesAsync", pendingClient));
                if (transport.Calls != 1) throw new Exception("Only one update lookup is allowed per launch.");
            }
        }
        foreach (string response in new[] { "offline", "malformed", "old" })
        {
            var transport = new UpdateTransport();
            transport.Response.SetResult(new HttpResponseMessage(response == "offline"
                ? System.Net.HttpStatusCode.ServiceUnavailable : System.Net.HttpStatusCode.OK) {
                Content = new StringContent(response == "old" ? "{\"tag_name\":\"v1.0.0\"}" : "<not-json>") });
            using (var client = new HttpClient(transport))
            using (var form = new MainForm(new TspiotApiClient(new HttpClient(new SetupFlowCheck.Transport(ports))), ports))
            {
                form.Show();
                Await((Task)Invoke(form, "CheckForUpdatesAsync", client));
                if (((ToolStripMenuItem)Field(form, "_updateAvailableMenuItem")).Visible || (bool)Field(form, "_busy"))
                    throw new Exception("Offline/invalid/older releases must not display updates or lock the form.");
            }
        }
        var closingTransport = new UpdateTransport();
        using (var client = new HttpClient(closingTransport))
        using (var form = new MainForm(new TspiotApiClient(new HttpClient(new SetupFlowCheck.Transport(ports))), ports))
        {
            form.Show();
            Task pending = (Task)Invoke(form, "CheckForUpdatesAsync", client);
            form.Close();
            Await(pending);
            if (!closingTransport.Response.Task.IsCanceled)
                throw new Exception("Closing the operator must cancel its pending update request.");
        }
    }

    private sealed class UpdateTransport : HttpMessageHandler
    {
        internal readonly TaskCompletionSource<HttpResponseMessage> Response = new TaskCompletionSource<HttpResponseMessage>();
        internal int Calls;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellation)
        {
            Calls++;
            cancellation.Register(delegate { Response.TrySetCanceled(); });
            return Response.Task;
        }
    }

    public static void AssertAppIcon(Form dialog)
    {
        using (var stream = typeof(MainForm).Assembly.GetManifestResourceStream(
            "EsmTspiot.WinForms.Shared.Assets.app.ico"))
        using (var expected = new Icon(stream))
        using (var expectedSize = new Icon(expected, 32, 32))
        using (var actualSize = new Icon(dialog.Icon, 32, 32))
        using (var reference = expectedSize.ToBitmap())
        using (var actual = actualSize.ToBitmap())
            for (int y = 0; y < 32; y++)
                for (int x = 0; x < 32; x++)
                    if (reference.GetPixel(x, y) != actual.GetPixel(x, y))
                        throw new Exception("The window must use the MultiKKT application icon: " + dialog.Text);
    }

    private static object Field(object value, string name)
    {
        FieldInfo field = value.GetType().GetField(name, Private);
        if (field == null) throw new Exception("Missing compact layout member: " + name);
        return field.GetValue(value);
    }
    private static object Invoke(object value, string name, params object[] args)
    { return value.GetType().GetMethod(name, Private).Invoke(value, args); }
    private static void Await(Task task)
    {
        DateTime deadline = DateTime.UtcNow.AddSeconds(20);
        while (!task.IsCompleted && DateTime.UtcNow < deadline) { Application.DoEvents(); Thread.Sleep(5); }
        if (!task.IsCompleted) throw new Exception("Compact layout refresh timed out.");
        task.GetAwaiter().GetResult();
    }

    private static void Capture(Form form, string name)
    {
        string directory = Environment.GetEnvironmentVariable("MULTIKKT_UI_SCREENSHOT_DIR");
        if (string.IsNullOrEmpty(directory)) return;
        Application.DoEvents();
        System.IO.Directory.CreateDirectory(directory);
        using (var bitmap = new Bitmap(form.Width, form.Height))
        {
            form.DrawToBitmap(bitmap, new Rectangle(Point.Empty, form.Size));
            bitmap.Save(System.IO.Path.Combine(directory, name));
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect { public int Left, Top, Right, Bottom; }
    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr handle, out NativeRect rectangle);
    [DllImport("user32.dll")]
    private static extern IntPtr SendMessage(IntPtr handle, int message, IntPtr wparam, IntPtr lparam);
}
