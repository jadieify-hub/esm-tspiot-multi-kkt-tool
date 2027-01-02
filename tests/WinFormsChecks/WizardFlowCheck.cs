using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Button = AntdUI.Button;
using EsmTspiot.Shared.Models;
using EsmTspiot.WinForms.Shared;

public static class WizardFlowCheck
{
    private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;

    public static void Run()
    {
        CheckReportUpdates();
        CheckOrganizationColumn();
        var ports = new SetupFlowCheck.Connections();
        var transport = new SetupFlowCheck.Transport(ports);
        using (var form = new MainForm(new EsmTspiot.Shared.Services.TspiotApiClient(new HttpClient(transport)), ports))
        {
            form.Show();
            var esmPage = (LmGatewayPage)Field(form, "_lmGatewayPage");
            typeof(LmGatewayPage).GetProperty("SuppressGuidedDiscovery", Private).SetValue(esmPage, true, null);
            var tabs = (TabControl)Field(form, "_workspaceTabs");
            var auto = (TabPage)Field(form, "_automationTab");
            var manual = (TabPage)Field(form, "_manualKktTab");
            var inventory = (TabPage)Field(form, "_instancesTab");
            if (tabs.TabCount != 3 || tabs.TabPages[0] != auto || tabs.TabPages[1] != manual || tabs.TabPages[2] != inventory)
                throw new Exception("The workspace must offer automatic setup, six guided steps and overview.");
            foreach (var size in new[] { new System.Drawing.Size(800, 600), new System.Drawing.Size(920, 640),
                new System.Drawing.Size(1180, 740) })
            {
                form.Size = size;
                tabs.SelectedTab = auto;
                Application.DoEvents();
                CheckAccessible(form, (Button)Field(form, "_bulkRegisterButton"));
                tabs.SelectedTab = manual;
                Application.DoEvents();
                CheckAccessible(form, (ComboBox)Field(form, "_guidedCash"));
                CheckAccessible(form, (Button)Field(form, "_findKktsButton"));
                CheckAccessible(form, Find<System.Windows.Forms.Button>(form, "guided-step-6"));
                Capture(form, "guided-start-" + size.Width + "x" + size.Height + ".png");
            }
            var normalSize = form.Size;
            var minimumSize = form.MinimumSize;
            form.MinimumSize = System.Drawing.Size.Empty;
            form.Size = new System.Drawing.Size(792, 544);
            Application.DoEvents();
            var picker = Find<ComboBox>(form, "guided-step-picker");
            CheckAccessible(form, picker);
            if (picker.Items.Count != 6 || !picker.GetItemText(picker.Items[5]).Contains("Итоговая проверка"))
                throw new Exception("The compact picker must offer all six steps.");
            Invoke(form, "ShowGuidedStep", 6);
            if (picker.SelectedIndex != 5) throw new Exception("The picker lost the current step.");
            Invoke(form, "ShowGuidedStep", 1);
            form.MinimumSize = minimumSize;
            form.Size = normalSize;
            Application.DoEvents();
            CheckAccessible(form, Find<System.Windows.Forms.Button>(form, "guided-step-6"));
            const string first = "00105700000001", second = "00105700000002";
            var cash = (ComboBox)Field(form, "_guidedCash");
            var serial = (TextBox)Field(form, "_kktSerialTextBox");
            var port = (TextBox)Field(form, "_portTextBox");
            const string failure = "Не удалось получить список экземпляров ЕСМ/ТС ПИоТ.";
            Invoke(form, "ShowWizardFailure", new InvalidOperationException(failure));
            if (!((Label)Field(form, "_guidedNotice")).Text.Contains(failure))
                throw new Exception("The current guided step must show its operation error.");
            Await((Task)Invoke(form, "ScanKktsCoreAsync", CancellationToken.None));
            if (cash.Items.Count != 3 || transport.MutationAttempts != 0)
                throw new Exception("The task chooser must contain both discovered KKTs without writing.");
            Invoke(form, "LoadGuidedCash", second, 2);
            if (serial.Text != second) throw new Exception("The registration action must target the chosen cash register.");
            port.Text = "50409";
            Invoke(form, "LoadGuidedCash", first, 2);
            if (serial.Text != first || port.Text == "50409")
                throw new Exception("Switching cash registers must load independent port drafts.");
            Invoke(form, "LoadGuidedCash", second, 0);
            if (port.Text != "50409" || (int)Field(form, "_guidedStep") != 2)
                throw new Exception("Returning to a register must restore its own draft and current step.");
            Invoke(form, "ShowJournal");
            var journal = (Form)Field(form, "_journalWindow");
            var log = (TextBox)Field(form, "_logTextBox");
            if (!log.Visible || !log.ReadOnly)
                throw new Exception("The visible execution log must be read-only.");
            if (!journal.Visible || journal.Owner != form || tabs.SelectedTab != manual || !log.Text.Contains(failure))
                throw new Exception("Journal must open separately and leave the setup context intact.");
            journal.Close();
            if (tabs.SelectedTab != manual || port.Text != "50409")
                throw new Exception("Closing journal must preserve guided edits.");
            Await((Task)Invoke(form, "RegisterManualSelectionCoreAsync", CancellationToken.None));
            if (transport.Writes.Count != 1 || transport.Writes[0] != second)
                throw new Exception("Manual setup must register only the chosen cash register.");
            Await(esmPage.RefreshAsync());
            if (!cash.Items[2].ToString().Contains(second))
                throw new Exception("Full serial must be accessible even when registers share an INN.");

            var registered = (LmGatewayKkt)Invoke(form, "GetGuidedConfirmedKkt");
            int writes = transport.MutationAttempts;
            form.Size = new System.Drawing.Size(800, 600);
            for (int step = 3; step <= 6; step++)
            {
                Find<System.Windows.Forms.Button>(form, "guided-step-" + step).PerformClick();
                if ((int)Field(form, "_guidedStep") != step || transport.MutationAttempts != writes)
                    throw new Exception("Steps must open directly and navigation must issue no writes.");
                SmallWindowCheck.AssertActions(form);
            }
            ((CheckBox)Field(form, "_guidedFmuMode")).Checked = true;
            if (!Find<System.Windows.Forms.Button>(form, "guided-step-4").Text.Contains("FMU-API") ||
                !Find<System.Windows.Forms.Button>(form, "guided-step-5").Text.Contains("FMU-API"))
                throw new Exception("FMU-API must show both skipped steps in the navigation.");
            ((CheckBox)Field(form, "_guidedFmuMode")).Checked = false;
            tabs.SelectedTab = auto;
            Invoke(form, "ShowWizardLmStep", new[] { registered }, true);
            var selectedGrid = (DataGridView)Field(form, "_discoveredKktsGrid");
            selectedGrid.CurrentCell = selectedGrid.Rows[1].Cells[0];
            var host = Find<TextBox>(form, "lm-host-1234567894");
            Find<AntdUI.Segmented>(form, "lm-placement-1234567894").SelectIndex = 1;
            host.Text = "lm-server";
            var portField = Find<TextBox>(form, "lm-port-1234567894");
            portField.Text = "x";
            if (!Find<Label>(form, "lm-port-error-1234567894").Visible || Find<Button>(form, "wizard-apply").Enabled)
                throw new Exception("Automatic LM must reject an invalid drafted port.");
            portField.Text = "5995";
            CheckLiveWizardRefresh(form, (DataGridView)Field(form, "_discoveredKktsGrid"), host);
            int attempts = transport.MutationAttempts;
            transport.MismatchedIdentity = true;
            CheckPendingValidationRejected(form, transport, attempts);
            transport.MismatchedIdentity = false;
            transport.ChangedDkktPort = true;
            CheckPendingValidationRejected(form, transport, attempts);
            transport.ChangedDkktPort = false;
            CheckRegistrationSupport(form);
            Invoke(form, "ShowWizardLmStep", new[] { registered }, true);
            ((TextBox)Field(form, "_baseUrlTextBox")).Text = "http://127.0.0.1:51078";
            CheckPendingValidationRejected(form, transport, attempts);
            CheckMissingFinalRegistration(form);
            CheckServiceDeletionSelection(form);
        }
        CheckCloseWaitsForOperation();
        CheckRefreshWaitsForClose();
        CheckAutomaticRegistration();
    }

    private static void CheckPendingValidationRejected(MainForm form, SetupFlowCheck.Transport transport, int attempts)
    {
        bool rejected = false;
        try { Await((Task)Invoke(form, "ValidatePendingWizardTargetsAsync", CancellationToken.None)); }
        catch (InvalidOperationException) { rejected = true; }
        if (!rejected || transport.MutationAttempts != attempts)
            throw new Exception("An invalidated pending plan must be rejected before writes.");
    }

    private static void CheckLiveWizardRefresh(Form form, DataGridView grid, TextBox host)
    {
        var snapshot = new LmGatewayDiscovery();
        foreach (var kkt in ((IDictionary<string, LmGatewayKkt>)Field(form, "_wizardKnownKkts")).Values)
            snapshot.Items.Add(kkt);
        DataGridViewRow row = grid.CurrentRow;
        int first = grid.FirstDisplayedScrollingRowIndex;
        Invoke(form, "SetWizardResult", "Результат предыдущей операции");
        var apply = Find<Button>(form, "wizard-apply");
        var message = (Label)Field(form, "_wizardMessage");
        var notice = (Label)Field(form, "_wizardLiveNotice");
        string instruction = message.Text;
        var lastRead = new DateTime(2026, 12, 10, 11, 22, 33);
        typeof(MainForm).GetField("_lastEsmInventoryTime", Private).SetValue(form, lastRead);
        Invoke(form, "SetEsmDataStale", true);
        if (apply.Enabled || !notice.Visible || !notice.Text.Contains("11:22:33"))
            throw new Exception("Stale data must block Apply and show the last successful read time.");
        Invoke(form, "SetEsmDataStale", false);
        if (!apply.Enabled || notice.Visible || message.Text != instruction)
            throw new Exception("Recovery must restore Apply and the original wizard instructions.");
        Invoke(form, "ApplyWizardLiveDiscovery", new LmGatewayDiscovery());
        if (apply.Enabled || (string)row.Cells["Состояние"].Value != "Не зарегистрирована")
            throw new Exception("Losing registration must update the wizard row and disable the pending write.");
        Invoke(form, "ApplyWizardLiveDiscovery", snapshot);
        if (!apply.Enabled || (string)row.Cells["Состояние"].Value != "Зарегистрирована" ||
            grid.CurrentRow != row || grid.FirstDisplayedScrollingRowIndex != first ||
            host != Find<TextBox>(form, "lm-host-1234567894") || host.Text != "lm-server" ||
            (string)Field(form, "_wizardResult") != "Результат предыдущей операции")
            throw new Exception("A recovered registration must restore Apply and preserve the selection, draft, scroll and result.");
        Invoke(form, "SetWizardResult", string.Empty);
    }

    private static void CheckRegistrationSupport(Form form)
    {
        int shown = 0;
        using (var timer = new System.Windows.Forms.Timer { Interval = 20 })
        {
            timer.Tick += delegate {
                foreach (Form window in new List<Form>(OpenForms()))
                    if (window.GetType().Name == "SupportDevelopmentDialog")
                    { shown++; window.Close(); }
            };
            timer.Start();
            Invoke(form, "DeferWizardLm");
            if (shown != 0) throw new Exception("Deferring LM setup must leave the wizard available without a support dialog.");
        }
    }

    private static IEnumerable<Form> OpenForms()
    { foreach (Form form in Application.OpenForms) yield return form; }

    private static void CheckAutomaticRegistration()
    {
        var ports = new SetupFlowCheck.Connections { AllowSimultaneous = true };
        var transport = new SetupFlowCheck.Transport(ports) { AllowAll = true };
        using (var form = new MainForm(new EsmTspiot.Shared.Services.TspiotApiClient(new HttpClient(transport)), ports))
        {
            form.Show();
            form.Size = new System.Drawing.Size(1000, 740);
            int continued = 0;
            Await((Task)Invoke(form, "RegisterForAutomaticSetupAsync", new Func<Task>(delegate
            {
                if (!ports.OpenIndexes.SetEquals(new[] { 0, 1 })) throw new Exception("Keep the registered KKTs connected during provisioning.");
                continued++;
                return Task.FromResult(0);
            })));
            var pending = (IList<LmGatewayKkt>)Field(form, "_wizardPending");
            if (continued != 1 || transport.Writes.Count != 2 || pending.Count != 2 || !Find<Button>(form, "wizard-apply").Visible ||
                !string.IsNullOrEmpty((string)Field(form, "_wizardRegistrationWarning")))
                throw new Exception("The automatic mode must register the original two KKTs and continue straight to LM setup once. " +
                    "writes=" + transport.Writes.Count + "; pending=" + pending.Count + "; warning=" + Field(form, "_wizardRegistrationWarning"));
            if (form.Controls.Find("lm-group-1234567894", true).Length != 1 || ports.OpenIndexes.Count != 2)
                throw new Exception("The automatic LM step must group the INN and keep both connections for manual checks.");
            Capture(form, "wizard-08-auto-lm.png");
            string pendingMessage = ((Label)Field(form, "_wizardMessage")).Text;
            var tabs = (TabControl)Field(form, "_workspaceTabs");
            var inventory = (LmGatewayPage)Field(form, "_lmGatewayPage");
            Await(inventory.RefreshAsync());
            tabs.SelectedTab = (TabPage)Field(form, "_instancesTab");
            if (((DataGridView)Field(inventory, "_grid")).Rows.Count != 2)
                throw new Exception("The distinct inventory must display both actual registrations.");
            Capture(form, "wizard-09-inventory.png");
            var inventoryGrid = (DataGridView)Field(inventory, "_grid");
            inventoryGrid.CurrentCell = inventoryGrid.Rows[0].Cells["KktSerial"];
            form.Size = new System.Drawing.Size(920, 640);
            Application.DoEvents();
            var overviewActions = (Control)Field(inventory, "_overviewActions");
            var actionPosition = overviewActions.PointToScreen(System.Drawing.Point.Empty);
            var firstKkt = inventory.SelectedKkt;
            var markPorts = new List<int>();
            transport.OnMarkCheck = async delegate(int apiPort)
            {
                await Task.Delay(35);
                markPorts.Add(ports.OpenIndexes.Contains(apiPort - 51401) ? apiPort : -1);
            };
            Await((Task)Invoke(inventory, "CheckGismtForKktAsync", inventory.SelectedKkt));
            if (markPorts.Count != 1 || markPorts[0] != 51401 || ports.OpenIndexes.Count != 2)
                throw new Exception("Hold the selected KKT through the 514 response for subsequent checks.");
            var headline = (Label)Field(inventory, "_selectionSummary");
            var caption = (Label)Field(inventory, "_selectionCaption");
            var detailsButton = (Button)Field(inventory, "_showOverviewResult");
            if (!((Label)Field(inventory, "_statusLabel")).Text.Contains(firstKkt.KktSerial))
                throw new Exception("A mark result must name its recipient even after selection changes.");
            if (headline.Text != "ЕСМ не получил ответ от ГИС МТ и ЛМ ЧЗ (514)." || !headline.Font.Bold ||
                TextRenderer.MeasureText(headline.Text, headline.Font).Width > headline.ClientSize.Width ||
                !caption.Text.Contains("ККТ 00105700000001") || !detailsButton.Enabled ||
                overviewActions.PointToScreen(System.Drawing.Point.Empty) != actionPosition)
                throw new Exception("The 514 result must fit above the overview actions without moving them.");
            CheckAccessible(form, detailsButton);
            Capture(form, "overview-514-920x640.png");
            bool detailsShown = false;
            form.BeginInvoke(new System.Windows.Forms.MethodInvoker(delegate
            {
                foreach (Form dialog in new List<Form>(OpenForms()))
                {
                    if (!dialog.Modal || dialog.Owner != form) continue;
                    try
                    {
                        var text = Find<TextBox>(dialog, "kkt-details");
                        detailsShown = dialog.Name == "kkt-operation-result" &&
                            text.Text.Contains("(514)") && text.Text.Contains("Контроллер:") &&
                        text.Text.Contains("00105700000001") && text.Text.Contains(firstKkt.FnSerial) &&
                        text.Text.Contains(firstKkt.SoftPort);
                    }
                    finally { dialog.Close(); }
                    break;
                }
            }));
            detailsButton.PerformClick();
            if (!detailsShown) throw new Exception("Details must show the selected KKT's full result and endpoints.");
            inventoryGrid.CurrentCell = inventoryGrid.Rows[1].Cells["KktSerial"];
            if (headline.Text.Contains("514") || detailsButton.Visible)
                throw new Exception("The result and its details must follow the selected KKT.");
            transport.RequireOpenVcom = true;
            Await((Task)Invoke(inventory, "CheckGismtForKktAsync", inventory.SelectedKkt));
            transport.RequireOpenVcom = false;
            if (markPorts.Count != 2 || markPorts[1] != 51402 || ports.OpenIndexes.Count != 2)
                throw new Exception("Check only the second KKT while it requires an open VCOM.");
            transport.MismatchedIdentity = true;
            Await((Task)Invoke(inventory, "CheckGismtForKktAsync", inventory.SelectedKkt));
            transport.MismatchedIdentity = false;
            if (markPorts.Count != 2 || ports.OpenIndexes.Count != 2 || headline.Text.Contains("514"))
                throw new Exception("Mismatching registration must block the mark request and clear the previous result.");
            var leases = (System.Collections.IDictionary)Field(inventory, "_connectedKkts");
            var externalLease = leases["00105700000002"];
            int marksBefore = markPorts.Count;
            try
            {
                leases.Remove("00105700000002");
                Await((Task)Invoke(inventory, "CheckGismtForKktAsync", inventory.SelectedKkt));
                if (markPorts.Count != marksBefore + 1 || markPorts[marksBefore] != 51402 ||
                    ports.OpenIndexes.Count != 2 || leases.Count != 1)
                    throw new Exception("The mark check must reuse the existing connection without capturing VCOM.");
                int dkktBefore = transport.DkktListCalls;
                bool fnBlocked = false;
                bool innBlocked = false;
                foreach (string identity in new[] {
                    "\"kktSerial\":\"00105700000002\",\"fnSerial\":\"7300000000000002\",\"kktInn\":\"1234567894\"",
                    "\"kktSerial\":\"00105700000002\",\"fnSerial\":\"7300000000000001\",\"kktInn\":\"7701234560\"" })
                {
                    int marksAtStart = markPorts.Count;
                    transport.DkktListReply = delegate
                    {
                        return new HttpResponseMessage(System.Net.HttpStatusCode.OK)
                        { Content = new StringContent("{\"kkt\":[{" + identity + "}]}") };
                    };
                    Await((Task)Invoke(inventory, "CheckGismtForKktAsync", inventory.SelectedKkt));
                    if (markPorts.Count != marksAtStart || ports.OpenIndexes.Count != 2 || leases.Count != 1)
                        throw new Exception("Mismatched FN or INN must block the mark request without opening ports.");
                    if (identity.Contains("7300000000000002")) fnBlocked = true; else innBlocked = true;
                }
                int marksAtError = markPorts.Count;
                transport.DkktListReply = delegate
                {
                    return new HttpResponseMessage(System.Net.HttpStatusCode.InternalServerError)
                    { Content = new StringContent("{\"error\":{\"code\":2003}}") };
                };
                Await((Task)Invoke(inventory, "CheckGismtForKktAsync", inventory.SelectedKkt));
                bool errorBlocked = markPorts.Count == marksAtError && ports.OpenIndexes.Count == 2 && leases.Count == 1;
                transport.DkktListReply = null;
                if (!fnBlocked || !innBlocked || !errorBlocked)
                    throw new Exception("Mismatched FN, mismatched INN and a dkktList error must block the mark request.");
                Console.WriteLine("mark-external: marks=" + (markPorts.Count - marksBefore) + " port=" +
                    markPorts[marksBefore] + " openPorts=" + ports.OpenIndexes.Count + " leases=" + leases.Count +
                    " dkktCalls=" + (transport.DkktListCalls - dkktBefore) +
                    " fn=" + fnBlocked + " inn=" + innBlocked + " http500=" + errorBlocked);
            }
            finally { leases["00105700000002"] = externalLease; }
            var selectedUnit = inventory.SelectedKkt;
            var firstLease = leases["00105700000001"];
            int markCount = markPorts.Count;
            Action<string> assertFirst = delegate(string scenario)
            {
                if (!ReferenceEquals(firstLease, leases["00105700000001"]) || !ports.OpenIndexes.Contains(0))
                    throw new Exception("The COM7 lease must survive every case: " + scenario);
                Console.WriteLine("vcom-hold " + scenario + ": openPorts=" + ports.OpenIndexes.Count +
                    " marks=" + (markPorts.Count - markCount));
            };
            IDisposable droppedUnit = (IDisposable)leases["00105700000002"];
            leases.Remove("00105700000002");
            droppedUnit.Dispose();
            foreach (string fault in new[] { "foreign", "cancel", "http500" })
            {
                int sends = 0;
                Exception failure = null;
                int calls = 0;
                Func<LmGatewayKkt, Task<string>> step = delegate(LmGatewayKkt kkt) { sends++; return Task.FromResult("sent"); };
                using (CancellationTokenSource gate = new CancellationTokenSource())
                {
                    transport.DkktListReply = delegate
                    {
                        calls++;
                        if (fault == "foreign")
                            return new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = new StringContent(
                                "{\"kkt\":[{\"kktSerial\":\"00105700000009\",\"fnSerial\":\"7300000000000001\",\"kktInn\":\"1234567894\"}]}") };
                        if (calls == 1) return new HttpResponseMessage(System.Net.HttpStatusCode.NoContent);
                        if (fault == "cancel") { gate.Cancel(); return new HttpResponseMessage(System.Net.HttpStatusCode.NoContent); }
                        return new HttpResponseMessage(System.Net.HttpStatusCode.InternalServerError) { Content = new StringContent("{\"error\":{\"code\":2003}}") };
                    };
                    try { Await((Task)Invoke(inventory, "WithConnectedKktAsync", "http://127.0.0.1:51077", selectedUnit, gate.Token, step)); }
                    catch (Exception ex) { failure = ex; }
                    transport.DkktListReply = null;
                }
                bool expected = fault == "cancel"
                    ? failure is OperationCanceledException
                    : failure is InvalidOperationException;
                if (!expected || sends != 0)
                    throw new Exception("Unexpected " + fault + " result: " + (failure == null ? "no failure" : failure.GetType().Name) + " sends=" + sends);
                assertFirst(fault);
            }
            Await((Task)Invoke(inventory, "CheckGismtForKktAsync", selectedUnit));
            if (markPorts.Count != markCount + 1 || markPorts[markCount] != 51402)
                throw new Exception("The neighbour on COM7 must let the second KKT reopen COM8.");
            assertFirst("reopen");
            object heldSecond = leases["00105700000002"];
            transport.DkktListReply = delegate
            {
                transport.DkktListReply = null;
                return new HttpResponseMessage(System.Net.HttpStatusCode.NoContent);
            };
            Await((Task)Invoke(inventory, "CheckGismtForKktAsync", selectedUnit));
            if (markPorts.Count != markCount + 2 || ReferenceEquals(heldSecond, leases["00105700000002"]))
                throw new Exception("A stale dkktList session must replace only the second lease.");
            assertFirst("stale");
            transport.MismatchedIdentity = true;
            Await((Task)Invoke(inventory, "CheckGismtForKktAsync", selectedUnit));
            transport.MismatchedIdentity = false;
            if (markPorts.Count != markCount + 2 || ports.OpenIndexes.Count != 2)
                throw new Exception("A mismatched identity must block the send and keep both ports.");
            assertFirst("identity");
            inventoryGrid.CurrentCell = inventoryGrid.Rows[0].Cells["KktSerial"];
            form.Size = new System.Drawing.Size(1000, 740);
            Application.DoEvents();
            ((Button)Field(inventory, "_installControllerButton")).PerformClick();
            var overviewHost = (Control)Field(inventory, "_overviewEditorHost");
            if (!overviewHost.Visible || tabs.SelectedTab != (TabPage)Field(form, "_instancesTab") ||
                pending.Count != 2)
                throw new Exception("Editing from inventory must open inside inventory and keep the automatic wizard scope.");
            Capture(form, "wizard-09-overview-edit.png");
            Find<Button>(inventory, "overview-lm-close").PerformClick();
            if (overviewHost.Visible || pending.Count != 2 || tabs.SelectedTab != (TabPage)Field(form, "_instancesTab"))
                throw new Exception("Closing inventory editing must stay in the selected tab without disturbing the wizard.");
            using (var details = (Form)Invoke(inventory, "BuildKktDetailsDialog"))
            {
                details.Show(form);
                CompactLayoutCheck.AssertAppIcon(details);
                var text = Find<TextBox>(details, "kkt-details");
                if (!text.ReadOnly || !text.Text.Contains("00105700000001"))
                    throw new Exception("KKT details must show the selected registration as read-only text.");
                Capture(details, "compact-05-kkt-details.png");
            }
            Invoke(form, "ShowJournal");
            var journal = (Form)Field(form, "_journalWindow");
            Capture(journal, "wizard-10-log.png");
            journal.Close();
            if (!((TextBox)Field(form, "_logTextBox")).WordWrap)
                throw new Exception("The visible operation log must wrap long diagnostic lines.");
            tabs.SelectedTab = (TabPage)Field(form, "_automationTab");
            if (((Label)Field(form, "_wizardMessage")).Text != pendingMessage)
                throw new Exception("Inventory refresh must not replace the pending LM setup instruction.");
            form.Size = new System.Drawing.Size(920, 680);
            CheckAccessible(form, Find<Button>(form, "wizard-apply"));
            Capture(form, "wizard-11-small-window.png");
            foreach (var size in new[] { new System.Drawing.Size(1536, 1024), new System.Drawing.Size(1000, 740), new System.Drawing.Size(920, 680) })
            {
                form.Size = size;
                Application.DoEvents();
                CheckAccessible(form, Find<Button>(form, "wizard-apply"));
                Capture(form, "layout-" + size.Width + "x" + size.Height + ".png");
            }
            var registered = new List<LmGatewayKkt>(pending);
            CheckRegistrationSupport(form);
            registered[1].KktInn = "7701234560";
            Invoke(form, "ShowWizardLmStep", registered, true);
            form.Size = new System.Drawing.Size(920, 680);
            Application.DoEvents();
            var groupGrid = Find<DataGridView>(form, "wizard-lm-groups");
            var action = Find<Button>(form, "wizard-apply");
            CheckAccessible(form, Find<Control>(form, "lm-group-1234567894"));
            CheckAccessible(form, groupGrid);
            CheckAccessible(form, action);
            if (groupGrid.Rows.Count != 2 || groupGrid.DisplayedRowCount(false) != 2)
                throw new Exception("Both INNs must be simultaneously visible in the automatic table.");
            var prior = groupGrid.RectangleToScreen(groupGrid.ClientRectangle);
            var priorAction = action.RectangleToScreen(action.ClientRectangle);
            Capture(form, "wizard-12-two-organizations.png");
            Find<AntdUI.Segmented>(form, "lm-placement-1234567894").SelectIndex = 1;
            Application.DoEvents();
            if (prior != groupGrid.RectangleToScreen(groupGrid.ClientRectangle) ||
                priorAction != action.RectangleToScreen(action.ClientRectangle))
                throw new Exception("Changing LM placement must not move the INN table or the main action.");
            Find<TextBox>(form, "lm-port-1234567894").Clear();
            groupGrid.CurrentCell = groupGrid.Rows[1].Cells[0];
            Find<AntdUI.Segmented>(form, "lm-placement-7701234560").SelectIndex = 1;
            if (Find<TextBox>(form, "lm-port-7701234560").Text != "6995" || action.Enabled)
                throw new Exception("The second INN needs port 6995; invalid edits in the first must block the full plan.");
            Capture(form, "wizard-13-two-organizations-invalid.png");
            int dkktStart = transport.DkktListCalls;
            int marksStart = markPorts.Count;
            Invoke(inventory, "ReleaseKktConnections");
            transport.DkktListReply = delegate
            {
                return new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = new StringContent(
                    "{\"kkt\":[{\"kktSerial\":\"00105700000009\",\"fnSerial\":\"7300000000000001\",\"kktInn\":\"1234567894\"}]}") };
            };
            Await((Task)Invoke(inventory, "CheckGismtForKktAsync", firstKkt));
            bool foreignBlocked = markPorts.Count == marksStart && ports.OpenIndexes.Count == 0;
            transport.DkktListReply = null;
            Await((Task)Invoke(inventory, "CheckGismtForKktAsync", firstKkt));
            bool searched = markPorts.Count == marksStart + 1 && markPorts[marksStart] == 51401 &&
                ports.OpenIndexes.Count == 1;
            if (!foreignBlocked || !searched)
                throw new Exception("A foreign session must block the mark; an empty list must search a free port and hold one KKT.");
            Console.WriteLine("mark-fallback: dkktCalls=" + (transport.DkktListCalls - dkktStart) +
                " marks=" + (markPorts.Count - marksStart) + " ports=" + ports.OpenIndexes.Count +
                " foreignBlocked=" + foreignBlocked + " sent51401=" + searched);
        }
        if (ports.OpenIndexes.Count != 0) throw new Exception("Closing MultiKKT must release all held KKTs.");
    }

    private static void CheckReportUpdates()
    {
        using (var host = new Form { ClientSize = new System.Drawing.Size(526, 240), ShowInTaskbar = false, Opacity = 0 })
        using (var report = new GuidedReport(6))
        {
            host.Controls.Add(report);
            host.Show();
            var ink = System.Drawing.Color.Black;
            report.Present("first", "Запрос принят", "Дождитесь ответа", ink, "12:10:30", "not_configured",
                "127.0.0.1:5995", "Работает", "Подтверждена", "Ждём запуска", "Не проверялась");
            var details = Find<TextBox>(report, "diagnostics");
            var link = Find<LinkLabel>(report, "technical-details");
            if (details.Visible) throw new Exception("Raw LM data should be collapsed by default.");
            ((IButtonControl)link).PerformClick();
            if (!details.Visible || !details.ReadOnly) throw new Exception("Provide copyable technical details.");
            report.Present("first", "Идёт инициализация ЛМ", "Статус обновится сам.", ink, "12:10:35", "initialization",
                "127.0.0.1:5995", "Работает", "Подтверждена", "Идёт инициализация", "Не проверялась");
            var state = Find<Label>(report, "value-3");
            if (!details.Visible || details.Text != "initialization" || state.Text != "Идёт инициализация" ||
                state.BackColor == Find<Label>(report, "value-1").BackColor)
                throw new Exception("Replace old LM state, emphasize the change and preserve open details.");
            report.Present("second", "ЛМ готов", "Проверьте связь", ink, "12:10:36", "ready",
                "127.0.0.1:6995", "Работает", "Подтверждена", "Готов", "Не проверялась");
            if (details.Visible || state.Text != "Готов" || details.Text != "ready")
                throw new Exception("A new KKT must not inherit previous details.");
        }
    }

    private static void CheckOrganizationColumn()
    {
        string path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "MultiKKT-ui-organizations-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            var ports = new SetupFlowCheck.Connections { OrganizationName = "Общество с ограниченной ответственностью «Пример»" };
            var transport = new SetupFlowCheck.Transport(ports) { AllowAll = true };
            using (var form = new MainForm(new EsmTspiot.Shared.Services.TspiotApiClient(new HttpClient(transport)), ports))
            {
                typeof(MainForm).GetField("_organizations", Private).SetValue(form,
                    new EsmTspiot.Shared.Services.KktOrganizationStore(path));
                form.Show();
                form.Size = new System.Drawing.Size(1000, 740);
                Find<AntdUI.Segmented>(form, "workspace-navigation").SelectIndex = 1;
                Await((Task)Invoke(form, "ScanKktsCoreAsync", CancellationToken.None));
                var grid = (DataGridView)Field(form, "_discoveredKktsGrid");
                if ((string)grid.Rows[0].Cells["Organization"].Value != "ООО «Пример»")
                    throw new Exception("The wizard must display organization metadata read through the existing scan lease.");
                Capture(form, "organization-manual.png");
                Invoke(form, "LoadGuidedCash", (string)grid.Rows[0].Tag, 2);
                Await((Task)Invoke(form, "RegisterManualSelectionCoreAsync", CancellationToken.None));
                var inventory = (LmGatewayPage)Field(form, "_lmGatewayPage");
                Await(inventory.RefreshAsync());
                var overview = (DataGridView)Field(inventory, "_grid");
                if ((string)overview.Rows[0].Cells["Organization"].Value != "ООО «Пример»" || ports.Active != -1)
                    throw new Exception("The overview must reuse matched organization metadata without opening a COM lease.");
                if (!overview.Columns["Organization"].ReadOnly)
                    throw new Exception("Organization metadata must not be editable in the inventory.");
                ((TabControl)Field(form, "_workspaceTabs")).SelectedIndex = 2;
                Capture(form, "organization-inventory.png");
                grid.Rows.Clear();
                Invoke(form, "OpenGuidedCash", "00105700000001", 2);
                var cash = (ComboBox)Field(form, "_guidedCash");
                if (!cash.SelectedItem.ToString().Contains("Пример"))
                    throw new Exception("Opening a registered KKT must retain cached organization metadata.");
            }
        }
        finally { if (System.IO.File.Exists(path)) System.IO.File.Delete(path); }
    }

    private static void CheckMissingFinalRegistration(MainForm form)
    {
        var a = new LmGatewayKkt { KktSerial = "A", FnSerial = "FNA", KktInn = "1234567894", RegistrationConfirmed = true };
        var b = new LmGatewayKkt { KktSerial = "B", FnSerial = "FNB", KktInn = "1234567894", RegistrationConfirmed = true };
        var extra = new LmGatewayKkt { KktSerial = "C", FnSerial = "FNC", KktInn = "1234567894", RegistrationConfirmed = true };
        object[] arguments = { new[] { a, b }, new[] { a, extra }, null };
        var bounded = (IList<LmGatewayKkt>)Invoke(form, "BoundWizardRegistrationTargets", arguments);
        if (bounded.Count != 1 || bounded[0].KktSerial != "A" || !((string)arguments[2]).Contains("B"))
            throw new Exception("A missing final registration must make the outcome partial; unrelated new KKTs must not enter its scope.");
    }

    private static void CheckServiceDeletionSelection(MainForm form)
    {
        Find<AntdUI.Segmented>(form, "workspace-navigation").SelectIndex = 1;
        Invoke(form, "ShowGuidedStep", 2);
        Find<CheckBox>(form, "guided-show-ports").Checked = true;
        Invoke(form, "UpdateInstancesGrid", new ApiResponse { IsSuccess = true, StatusCode = 200,
            ResponseBody = "{\"instances\":[{\"id\":\"00105700000001\",\"port\":50401,\"softPort\":51401},{\"id\":\"00105700000002\",\"port\":50402,\"softPort\":51402}]}" });
        var raw = (DataGridView)Field(form, "_manualInstancesGrid");
        raw.CurrentCell = raw.Rows[1].Cells[0];
        raw.Rows[1].Selected = true;
        if (Invoke(form, "GetSelectedDeletionCandidate") == null)
            throw new Exception("A raw ESM instance without regData must remain selectable for guarded service deletion.");
        Find<AntdUI.Segmented>(form, "workspace-navigation").SelectIndex = 0;
        if (Invoke(form, "GetSelectedDeletionCandidate") != null)
            throw new Exception("A hidden manual service selection must not drive automatic-mode deletion.");
        Find<AntdUI.Segmented>(form, "workspace-navigation").SelectIndex = 1;
        ((TextBox)Field(form, "_baseUrlTextBox")).Text = "http://127.0.0.1:51079";
        if (raw.Rows.Count != 0 || Invoke(form, "GetSelectedDeletionCandidate") != null)
            throw new Exception("A destination change must clear stale deletion candidates.");
    }

    private static void CheckRefreshWaitsForClose()
    {
        var ports = new SetupFlowCheck.Connections();
        var transport = new SetupFlowCheck.Transport(ports);
        transport.PendingInstances = new TaskCompletionSource<HttpResponseMessage>();
        using (var form = new MainForm(new EsmTspiot.Shared.Services.TspiotApiClient(new HttpClient(transport)), ports))
        {
            form.Show();
            var tabs = (TabControl)Field(form, "_workspaceTabs");
            tabs.SelectedTab = (TabPage)Field(form, "_instancesTab");
            if (!(bool)Field(form, "_busy") || ((TextBox)Field(form, "_baseUrlTextBox")).Enabled)
                throw new Exception("Automatic inventory refresh must lock its destination while a request is pending.");
            form.Close();
            if (form.IsDisposed) throw new Exception("Closing must wait for an inventory request too.");
            transport.PendingInstances.SetResult(new HttpResponseMessage(System.Net.HttpStatusCode.NoContent));
            DateTime deadline = DateTime.UtcNow.AddSeconds(10);
            while (!form.IsDisposed && DateTime.UtcNow < deadline) { Application.DoEvents(); Thread.Sleep(5); }
            if (!form.IsDisposed) throw new Exception("The deferred close must finish after inventory refresh releases its request.");
        }
    }

    private static void CheckCloseWaitsForOperation()
    {
        using (var form = new MainForm())
        {
            form.Show();
            var completion = new TaskCompletionSource<bool>();
            Func<Task> operation = async delegate { await completion.Task; };
            var task = (Task)Invoke(form, "RunButtonActionAsync", operation);
            Invoke(form, "OnLmGatewayOperationStateChanged", false);
            if (!(bool)Field(form, "_busy"))
                throw new Exception("An inner operation must not release the outer wizard's busy state.");
            form.Close();
            Application.DoEvents();
            if (form.IsDisposed || task.IsCompleted)
                throw new Exception("Closing must wait for the current operation's safe completion.");
            completion.SetResult(true);
            Await(task);
            Application.DoEvents();
            if (!form.IsDisposed) throw new Exception("A requested close must finish after the operation has released its resources.");
        }
    }

    private static IEnumerable<Control> Descendants(Control parent)
    {
        foreach (Control child in parent.Controls)
        {
            yield return child;
            foreach (Control nested in Descendants(child)) yield return nested;
        }
    }
    private static void CheckAccessible(Form form, Control button)
    {
        if (button is AntdUI.Button && (button.AccessibilityObject.Role != AccessibleRole.PushButton ||
            string.IsNullOrWhiteSpace(button.AccessibilityObject.Name) ||
            string.IsNullOrWhiteSpace(button.AccessibilityObject.DefaultAction)))
            throw new Exception("A primary command must expose its button role, accessible name and action.");
        var rectangle = form.RectangleToClient(button.Parent.RectangleToScreen(button.Bounds));
        if (!button.Visible || !form.ClientRectangle.Contains(rectangle))
            throw new Exception("The primary wizard action must remain accessible on a small screen: " + button.Text);
        var screen = button.RectangleToScreen(button.ClientRectangle);
        for (Control parent = button.Parent; parent != null; parent = parent.Parent)
            if (!parent.RectangleToScreen(parent.ClientRectangle).Contains(screen))
                throw new Exception("A visible wizard control must not be clipped by its container: " + button.Name);
        foreach (Control sibling in button.Parent.Controls)
            if (sibling != button && sibling.Visible && sibling.Bounds.IntersectsWith(button.Bounds))
                throw new Exception("Wizard actions must not overlap adjacent controls: " + button.Name);
    }
    private static void Capture(Form form, string name)
    {
        string directory = Environment.GetEnvironmentVariable("MULTIKKT_UI_SCREENSHOT_DIR");
        if (string.IsNullOrEmpty(directory)) return;
        Application.DoEvents();
        System.IO.Directory.CreateDirectory(directory);
        using (var bitmap = new System.Drawing.Bitmap(form.Width, form.Height))
        {
            form.DrawToBitmap(bitmap, new System.Drawing.Rectangle(System.Drawing.Point.Empty, form.Size));
            bitmap.Save(System.IO.Path.Combine(directory, name));
        }
    }
    private static T Find<T>(Control parent, string name) where T : Control
    {
        Control[] matches = parent.Controls.Find(name, true);
        if (matches.Length != 1) throw new Exception("Wizard control is missing: " + name);
        return (T)matches[0];
    }
    private static object Field(object value, string name)
    { return value.GetType().GetField(name, Private).GetValue(value); }
    private static object Invoke(object value, string name, params object[] args)
    {
        try { return value.GetType().GetMethod(name, Private).Invoke(value, args); }
        catch (TargetInvocationException ex) { throw ex.InnerException; }
    }
    private static void Await(Task task)
    {
        DateTime deadline = DateTime.UtcNow.AddSeconds(30);
        while (!task.IsCompleted && DateTime.UtcNow < deadline)
        { Application.DoEvents(); Thread.Sleep(5); }
        if (!task.IsCompleted) throw new Exception("Wizard UI check timed out.");
        task.GetAwaiter().GetResult();
        Application.DoEvents();
    }
}
