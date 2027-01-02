using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using EsmTspiot.Shared.Models;
using EsmTspiot.Shared.Services;
using EsmTspiot.WinForms.Shared;

public static class SetupFlowCheck
{
    private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;

    public static void Run()
    {
        var ports = new Connections();
        var transport = new Transport(ports);
        var client = new TspiotApiClient(new HttpClient(transport));
        var constructor = typeof(MainForm).GetConstructor(new[] {
            typeof(TspiotApiClient), typeof(IKktConnectionProvider) });
        if (constructor == null)
            throw new Exception("Manual discovery must use an injectable, shared registration path.");
        using (var form = (MainForm)constructor.Invoke(new object[] { client, ports }))
        {
            form.Show();
            ((TabControl)Field(form, "_workspaceTabs")).SelectedTab = (TabPage)Field(form, "_manualKktTab");
            Application.DoEvents();
            Invoke(form, "SetBusy", true);
            if (((TextBox)Field(form, "_baseUrlTextBox")).Enabled || ((TextBox)Field(form, "_dkktPortTextBox")).Enabled)
                throw new Exception("The ESM destination must remain locked for the entire operation.");
            Invoke(form, "SetBusy", false);
            Await((Task)Invoke(form, "ScanKktsCoreAsync", CancellationToken.None));
            var grid = (DataGridView)Field(form, "_discoveredKktsGrid");
            if (grid.Rows.Count != 2 || transport.Writes.Count != 0 || ports.Active != -1)
                throw new Exception("Scanning must show both unregistered KKTs without writes or an open lease.");
            Capture(form, "manual-discovery.png");
            Invoke(form, "LoadGuidedCash", (string)grid.Rows[1].Tag, 2);
            if ((string)Field(form, "_manualSelectedSerial") != "00105700000002")
                throw new Exception("Selecting a discovered row must load its registration parameters.");
            ((TextBox)Field(form, "_portTextBox")).Text = "50409";
            ((TextBox)Field(form, "_softPortTextBox")).Text = "51409";
            Await((Task)Invoke(form, "ScanKktsCoreAsync", CancellationToken.None));
            Invoke(form, "LoadGuidedCash", (string)grid.Rows[1].Tag, 2);
            if (((TextBox)Field(form, "_portTextBox")).Text != "50409")
                throw new Exception("Rescanning must preserve operator port assignments.");
            Task registration = (Task)Invoke(form, "RegisterManualSelectionCoreAsync", CancellationToken.None);
            Await(registration);
            if (transport.Writes.Count != 1 || transport.Writes[0] != "00105700000002" ||
                ports.Active != -1 || !ports.RegistrationWasIsolated)
                throw new Exception("Only the selected physical KKT may be registered; its lease must close.");
            Await((Task)Invoke(form, "RegisterManualSelectionCoreAsync", CancellationToken.None));
            if (transport.Writes.Count != 1)
                throw new Exception("A confirmed registration must not be repeated.");
            var cached = ((Dictionary<string, LmGatewayKkt>)Field(form, "_wizardKnownKkts"))["00105700000002"];
            Invoke(form, "ShowWizardLmStep", new[] { cached }, true);
            transport.MismatchedIdentity = true;
            Await((Task)Invoke(form, "ScanKktsCoreAsync", CancellationToken.None));
            Invoke(form, "LoadGuidedCash", (string)grid.Rows[1].Tag, 2);
            if (grid.Rows.Count != 2 || !Convert.ToString(grid.Rows[1].Cells["Состояние"].Value).Contains("kktInn") ||
                ((Control)Field(form, "_setupSelectedButton")).Enabled ||
                ((List<LmGatewayKkt>)Field(form, "_wizardAutomaticPending")).Count != 0)
                throw new Exception("An identity conflict must remain visible, block only its row and invalidate the cached automatic target.");
            grid.CurrentCell = grid.Rows[1].Cells[0];
            Invoke(form, "OpenWizardResultCash");
            if ((int)Field(form, "_guidedStep") != 1 || ((List<LmGatewayKkt>)Field(form, "_wizardPending")).Count != 0)
                throw new Exception("A cached registration must not reopen LM setup for a blocked row.");
            int writesBeforeRetry = transport.MutationAttempts;
            // A later attempt requires a new scan even if the next ESM response would match.
            transport.MismatchedIdentity = false;
            try { Await((Task)Invoke(form, "RegisterManualSelectionCoreAsync", CancellationToken.None));
                throw new Exception("Expected the selected conflicting row to be blocked."); }
            catch (InvalidOperationException ex) { if (!ex.Message.Contains("kktInn")) throw; }
            if (transport.MutationAttempts != writesBeforeRetry)
                throw new Exception("A blocked row must not issue a registration request.");
            Invoke(form, "LoadGuidedCash", (string)grid.Rows[0].Tag, 2);
            if (!((Control)Field(form, "_setupSelectedButton")).Enabled)
                throw new Exception("The healthy KKT must remain available for registration beside the conflicted KKT.");
            transport.Confirmed = false;
            Await((Task)Invoke(form, "ScanKktsCoreAsync", CancellationToken.None));
            if (((HashSet<string>)Field(form, "_manualRegistered")).Contains("00105700000002"))
                throw new Exception("Registration data without a Registered state must remain an incomplete registration.");
            Invoke(form, "LoadGuidedCash", (string)grid.Rows[1].Tag, 2);
            if (!((TextBox)Field(form, "_portTextBox")).ReadOnly ||
                !((TextBox)Field(form, "_softPortTextBox")).ReadOnly)
                throw new Exception("An existing incomplete ESM instance must keep its actual port assignment.");
            transport.Confirmed = true;
            Await((Task)Invoke(form, "ScanKktsCoreAsync", CancellationToken.None));
            object scan = Field(form, "_manualScan");
            var sequential = (SequentialKktDiscovery)scan.GetType().GetField("Sequential", Private).GetValue(scan);
            sequential.Targets.Clear();
            Invoke(form, "LoadGuidedCash", (string)grid.Rows[0].Tag, 2);
            ((CheckBox)Field(form, "_atolConfirmedCheckBox")).Checked = true;
            int attempts = transport.MutationAttempts;
            try { Await((Task)Invoke(form, "RegisterManualSelectionCoreAsync", CancellationToken.None)); }
            catch (InvalidOperationException) { }
            if (transport.MutationAttempts != attempts)
                throw new Exception("The primary manual path must reject a missing physical target before any POST.");
            transport.MismatchedIdentity = true;
            transport.RequireOpenVcom = true;
            transport.AllowAll = ports.AllowSimultaneous = true;
            ((TabControl)Field(form, "_workspaceTabs")).SelectedTab = (TabPage)Field(form, "_automationTab");
            int continuations = 0;
            Await((Task)Invoke(form, "RegisterForAutomaticSetupAsync", new Func<Task>(delegate
            {
                var scope = (List<LmGatewayKkt>)Field(form, "_wizardPending");
                if (scope.Count != 1 || scope[0].KktSerial != "00105700000001" || !ports.OpenIndexes.Contains(0) ||
                    string.IsNullOrEmpty((string)Field(form, "_wizardRegistrationWarning")))
                    throw new Exception("Only the confirmed KKT may continue, with VCOM connected and partial registration recorded.");
                continuations++;
                return Task.FromResult(0);
            })));
            var pending = (List<LmGatewayKkt>)Field(form, "_wizardAutomaticPending");
            if (transport.Writes.Count != 2 || transport.Writes[1] != "00105700000001" ||
                pending.Count != 1 || pending[0].KktSerial != "00105700000001")
                throw new Exception("Automatic registration must complete the healthy KKT and exclude the conflicting one from LM setup.");
            if (continuations != 1 || !((string)Field(form, "_wizardRegistrationWarning")).Contains("1 из 2"))
                throw new Exception("Partial registration must continue automatically once and retain the confirmed count.");
        }
        CheckPortAssignments();
    }

    private static void CheckPortAssignments()
    {
        var ports = new Connections();
        var transport = new Transport(ports);
        using (var form = new MainForm(new TspiotApiClient(new HttpClient(transport)), ports))
        {
            form.Show();
            ((TabControl)Field(form, "_workspaceTabs")).SelectedTab = (TabPage)Field(form, "_manualKktTab");
            Await((Task)Invoke(form, "ScanKktsCoreAsync", CancellationToken.None));
            var grid = (DataGridView)Field(form, "_discoveredKktsGrid");
            Invoke(form, "LoadGuidedCash", (string)grid.Rows[1].Tag, 2);
            foreach (string conflictingPort in new[] { "51401", "050401" })
            {
                ((TextBox)Field(form, "_portTextBox")).Text = conflictingPort;
                ((TextBox)Field(form, "_softPortTextBox")).Text = "51409";
                try { Await((Task)Invoke(form, "RegisterManualSelectionCoreAsync", CancellationToken.None)); }
                catch (InvalidOperationException) { }
                if (transport.MutationAttempts != 0)
                    throw new Exception("Cross-role and numerically identical ports must be rejected before registration.");
            }
            ports.OnlySecond = true;
            Await((Task)Invoke(form, "ScanKktsCoreAsync", CancellationToken.None));
            if (grid.Rows.Count != 1 || (string)grid.Rows[0].Tag != "00105700000002")
                throw new Exception("Only the second KKT must be present in the new scan.");
            ((TextBox)Field(form, "_portTextBox")).Text = "50401";
            ((TextBox)Field(form, "_softPortTextBox")).Text = "51401";
            Await((Task)Invoke(form, "RegisterManualSelectionCoreAsync", CancellationToken.None));
            if (transport.Writes.Count != 1 || transport.Writes[0] != "00105700000002" || transport.MutationAttempts != 1)
                throw new Exception("An absent unregistered KKT's cached ports must not block the current scan.");
        }
    }

    private static object Field(object value, string name)
    { return value.GetType().GetField(name, Private).GetValue(value); }
    private static object Invoke(object value, string name, params object[] args)
    { return value.GetType().GetMethod(name, Private).Invoke(value, args); }
    private static void Capture(Form form, string name)
    {
        string directory = Environment.GetEnvironmentVariable("MULTIKKT_UI_SCREENSHOT_DIR");
        if (string.IsNullOrEmpty(directory)) return;
        System.IO.Directory.CreateDirectory(directory);
        using (var bitmap = new System.Drawing.Bitmap(form.Width, form.Height))
        { form.DrawToBitmap(bitmap, new System.Drawing.Rectangle(System.Drawing.Point.Empty, form.Size)); bitmap.Save(System.IO.Path.Combine(directory, name)); }
    }
    private static void Await(Task task)
    {
        DateTime deadline = DateTime.UtcNow.AddSeconds(30);
        while (!task.IsCompleted && DateTime.UtcNow < deadline)
        { Application.DoEvents(); Thread.Sleep(5); }
        if (!task.IsCompleted) throw new Exception("Setup UI check timed out.");
        task.GetAwaiter().GetResult();
        Application.DoEvents();
    }

    internal sealed class Connections : IKktConnectionProvider
    {
        public int Active = -1;
        public bool RegistrationWasIsolated;
        public bool OnlySecond;
        public bool AllowSimultaneous;
        public string OrganizationName;
        public readonly HashSet<int> OpenIndexes = new HashSet<int>();
        public IList<KktConnectionPort> EnumeratePorts()
        { if (OnlySecond) return new[] { new KktConnectionPort { PortName = "COM8" } };
            return new[] { new KktConnectionPort { PortName = "COM7" },
            new KktConnectionPort { PortName = "COM8" } }; }
        public Task<IKktConnectionLease> OpenAsync(KktConnectionPort port, CancellationToken token)
        {
            if (Active != -1 && !AllowSimultaneous) throw new Exception("A previous lease remained open.");
            Active = port.PortName == "COM7" ? 0 : 1;
            OpenIndexes.Add(Active);
            return Task.FromResult<IKktConnectionLease>(new Lease(this, port.PortName, Active));
        }
        private sealed class Lease : IKktConnectionLease
        {
            private readonly Connections _owner;
            private readonly int _index;
            public Lease(Connections owner, string port, int index)
            { _owner = owner; _index = index; Identity = new KktConnectionIdentity { PortName = port,
                KktSerial = "0010570000000" + (index + 1).ToString(),
                OrganizationInn = "1234567894", OrganizationName = owner.OrganizationName }; }
            public KktConnectionIdentity Identity { get; private set; }
            public void Dispose()
            {
                _owner.OpenIndexes.Remove(_index);
                _owner.Active = -1;
                foreach (int index in _owner.OpenIndexes) _owner.Active = index;
            }
        }
    }

    internal sealed class Transport : HttpMessageHandler
    {
        private readonly Connections _ports;
        public readonly List<string> Writes = new List<string>();
        public int MutationAttempts;
        public bool Confirmed = true;
        public Func<HttpResponseMessage> DkktListReply;
        public int DkktListCalls;
        public bool MismatchedIdentity;
        public bool ChangedDkktPort;
        public TaskCompletionSource<HttpResponseMessage> PendingInstances;
        public int InfoCalls;
        public Func<int, Task> OnMarkCheck;
        public bool AllowAll;
        public bool RequireOpenVcom;
        private readonly Dictionary<string, AddTspiotRequest> _instances =
            new Dictionary<string, AddTspiotRequest>();
        public Transport(Connections ports) { _ports = ports; }
        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellation)
        {
            string path = request.RequestUri.AbsolutePath;
            if (path == "/api/v1/codes/check" && request.Method == HttpMethod.Post)
            {
                if (OnMarkCheck != null) await OnMarkCheck(request.RequestUri.Port);
                return new HttpResponseMessage((HttpStatusCode)514);
            }
            string json;
            if (request.Method == HttpMethod.Post)
            {
                MutationAttempts++;
                var add = System.Text.RegularExpressions.Regex.Match(
                    await request.Content.ReadAsStringAsync(), "\\\"id\\\"\\s*:\\s*\\\"([^\\\"]+)\\\"");
                string serial = add.Groups[1].Value;
                if (AllowAll ? serial != "0010570000000" + (_ports.Active + 1).ToString()
                    : serial != "00105700000002" || _ports.Active != 1)
                    throw new Exception("Registration was not isolated to the selected target.");
                _ports.RegistrationWasIsolated = true;
                string body = await request.Content.ReadAsStringAsync();
                _instances[serial] = new AddTspiotRequest { Id = serial, Port = ReadPort(body, "port"), SoftPort = ReadPort(body, "softPort") };
                Writes.Add(serial);
                json = "{}";
            }
            else if (request.Method != HttpMethod.Get)
                throw new Exception("Unexpected mutation " + request.Method);
            else if (path.EndsWith("/dkktList"))
            {
                DkktListCalls++;
                if (DkktListReply != null) return DkktListReply();
                if (_ports.Active < 0) return new HttpResponseMessage(HttpStatusCode.NoContent);
                var devices = new List<string>();
                foreach (int index in _ports.OpenIndexes)
                    devices.Add("{" + Identity("0010570000000" + (index + 1).ToString()) + "}");
                json = "{\"kkt\":[" + string.Join(",", devices.ToArray()) + "]}";
            }
            else if (path.EndsWith("/instances/info"))
            {
                if (PendingInstances != null) return await PendingInstances.Task;
                var rows = new List<string>();
                foreach (var pair in _instances)
                    rows.Add("{\"id\":\"" + pair.Key + "\",\"port\":" + pair.Value.Port + ",\"softPort\":" + pair.Value.SoftPort + ",\"dkktPort\":" + (ChangedDkktPort ? "4043" : "4042") + "}");
                json = "{\"instances\":[" + string.Join(",", rows.ToArray()) + "]}";
            }
            else if (path.Contains("/instances/info/"))
            {
                string serial = path.Substring(path.LastIndexOf('/') + 1);
                if (RequireOpenVcom && !_ports.OpenIndexes.Contains(serial.EndsWith("1") ? 0 : 1))
                    return new HttpResponseMessage(HttpStatusCode.InternalServerError) {
                        Content = new StringContent("{\"error\":{\"code\":2003}}") };
                string identity = Identity(serial);
                if (MismatchedIdentity && serial == "00105700000002") identity = identity.Replace("1234567894", "7701234560");
                json = "{\"state\":\"" + (Confirmed ? "Registered" : "Created") + "\",\"regData\":{" + identity + "}}";
            }
            else if (path.Contains("/settings/")) json = "{}";
            else if (path == "/api/v2/info") { InfoCalls++; await Task.Delay(20); json = "{}"; }
            else throw new Exception("Unexpected request " + path);
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json) };
        }
        private static string Identity(string serial)
        { return "\"kktSerial\":\"" + serial + "\",\"fnSerial\":\"7300000000000001\",\"kktInn\":\"1234567894\""; }
        private static int ReadPort(string json, string key)
        { return int.Parse(System.Text.RegularExpressions.Regex.Match(json, "\\\"" + key + "\\\"\\s*:\\s*(\\d+)").Groups[1].Value); }
    }
}
