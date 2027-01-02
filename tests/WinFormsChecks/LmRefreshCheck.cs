using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using EsmTspiot.Shared.Models;
using EsmTspiot.Shared.Services;
using EsmTspiot.WinForms.Shared;

public static class LmRefreshCheck
{
    public static void Run()
    {
        CheckSelectionReport();
        CheckPartialGuidedInventory();
        CheckClosedVcom();
        var api = new DiscoveryOnlyApi();
        using (var page = new LmGatewayPage(
            delegate { return "http://127.0.0.1:51077"; }, api, null))
        {
            foreach (bool fmuMode in new[] { false, true })
            {
                page.FmuApiMode = fmuMode;
                int writesBeforeRefresh = api.BindingCalls;
                int infoBeforeRefresh = api.InfoCalls;
                Task refresh = page.RefreshAsync();
                DateTime deadline = DateTime.UtcNow.AddSeconds(15);
                while (!refresh.IsCompleted && DateTime.UtcNow < deadline)
                {
                    Application.DoEvents();
                    Thread.Sleep(10);
                }
                if (!refresh.IsCompleted)
                    throw new Exception("LM table refresh did not finish.");
                refresh.GetAwaiter().GetResult();
                if (api.InfoCalls - infoBeforeRefresh != (fmuMode ? 0 : 2))
                    throw new Exception("Refresh must read one LM status per registered KKT outside FMU mode.");
                if (api.BindingCalls != writesBeforeRefresh)
                    throw new Exception("Table refresh must not write LM settings.");
                var session = (LmGatewayBindingSession)typeof(LmGatewayPage)
                    .GetField("_session", BindingFlags.Instance | BindingFlags.NonPublic)
                    .GetValue(page);
                if (session.Rows.Count != 2 ||
                    session.Rows[0].Kkt.KktSerial != "00105700000001" ||
                    session.Rows[1].Kkt.KktSerial != "00105700000002")
                    throw new Exception("Both registered KKTs must remain in the table.");
                if (!fmuMode)
                {
                    var grid = (DataGridView)typeof(LmGatewayPage)
                        .GetField("_grid", BindingFlags.Instance | BindingFlags.NonPublic)
                        .GetValue(page);
                    if (!grid.StandardTab) throw new Exception("Tab must leave the overview without selecting another KKT.");
                    foreach (DataGridViewRow row in grid.Rows)
                    {
                        if ((string)row.Cells["KktSerial"].Value == "00105700000002" &&
                            (string)row.Cells["EsmLinkState"].Value != "Не проверялась")
                            throw new Exception("An unchecked binding must not be displayed as absent.");
                    }
                    if (!Convert.ToString(grid.Rows[0].Cells["LmObservedState"].Value).Contains("Не инициализирован"))
                        throw new Exception("Refresh must show the uninitialized LM.");
                    CheckUninstalledModuleRows(page, session);
                    api.LmStatus = "ready";
                var contexts = (Dictionary<string, string>)typeof(LmGatewayPage)
                    .GetField("_markContexts", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(page);
                contexts["00105700000001"] = "previous registration";
                bool? staleAtFirstRead = null;
                api.BeforeInfo = delegate { if (staleAtFirstRead == null) staleAtFirstRead = contexts.Count != 0; };
                    WaitForRefresh(page.RefreshAsync());
                api.BeforeInfo = null;
                if (staleAtFirstRead != false)
                    throw new Exception("Invalidate stale marks before resolving or reading the selected LM.");
                    if (!Convert.ToString(grid.Rows[0].Cells["LmObservedState"].Value).Contains("Готов"))
                        throw new Exception("Refresh must replace the old LM status without explicit diagnosis.");
                    api.LmStatus = null;
                    WaitForRefresh(page.RefreshAsync());
                    if (Convert.ToString(grid.Rows[0].Cells["LmObservedState"].Value).Contains("Готов"))
                        throw new Exception("A failed read must not leave the previous LM state current.");
                CheckAsyncBinding(session.Rows[0].Kkt, session.Rows[1].Kkt);
                CheckBindingResult(page, api, session);
                    CheckSelectedDiagnosis(page, api);
                    CheckPartialSetupOutcome();
                }
                else CheckUninstalledModuleRows(page, session);
                CheckUnavailableInstanceRows(page, api);
            }
        }
        CheckUnavailableDraftPreservation();
    }

    private static void CheckClosedVcom()
    {
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        var ports = new SetupFlowCheck.Connections();
        var api = new DiscoveryOnlyApi { Ports = ports };
        using (var page = new LmGatewayPage(delegate { return "http://127.0.0.1:51077"; }, api, null))
        {
            page.Visible = false;
            page.KktConnections = ports;
            var grid = (DataGridView)typeof(LmGatewayPage).GetField("_grid", flags).GetValue(page);
            WaitForRefresh(page.RefreshIfNeededAsync(checkDriver: true));
            if (ports.Active != -1 || grid.Rows.Count != 2 || page.SelectedKkt == null || api.ConnectedCards != 2)
                throw new Exception("Startup must read each unavailable ESM card with its VCOM open and release both ports.");
            WaitForRefresh(page.RefreshLiveStatusAsync(CancellationToken.None));
            if (api.ConnectedCards != 2 || api.BindingCalls != 0 || page.SelectedKkt != null ||
                (string)grid.Rows[1].Cells["KktInn"].Value != "1234567894" ||
                (string)grid.Rows[1].Cells["LmObservedState"].Value != "ДККТ 2003")
                throw new Exception("Background refresh may only show historical data after VCOM closes.");
            var issue = (LmGatewayDiscoveryIssue)grid.Rows[1].Tag;
            if (issue.LastKnown == null || !issue.LastKnown.ConfirmedAt.HasValue ||
                !Convert.ToString(grid.Rows[1].Cells["LmTargetState"].Value).Contains(issue.LastKnown.ConfirmedAt.Value.ToString("HH:mm:ss")))
                throw new Exception("The last ESM confirmation time must stay visible after a 2003.");
            WaitForRefresh(page.RefreshAsync());
            if (ports.Active != -1 || page.SelectedKkt == null || api.ConnectedCards != 4)
                throw new Exception("Explicit refresh must still recover both cards after startup.");
        }
    }

    private static void CheckPartialGuidedInventory()
    {
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        var ports = new SetupFlowCheck.Connections();
        var client = new TspiotApiClient(new System.Net.Http.HttpClient(new SetupFlowCheck.Transport(ports)));
        using (var form = new MainForm(client, ports))
        {
            var api = new DiscoveryOnlyApi();
            var workflow = new LmGatewayDiscoveryWorkflow(api);
            var cash = (ComboBox)typeof(MainForm).GetField("_guidedCash", flags).GetValue(form);
            var register = (Control)typeof(MainForm).GetField("_registerButton", flags).GetValue(form);
            typeof(MainForm).GetMethod("SetEsmDataStale", flags).Invoke(form, new object[] { true });
            foreach (int failures in new[] { 1, 0 })
            {
                api.DetailFailures = failures;
                var snapshot = workflow.DiscoverAsync("http://127.0.0.1:51077", null, CancellationToken.None).GetAwaiter().GetResult();
                var page = (LmGatewayPage)typeof(MainForm).GetField("_lmGatewayPage", flags).GetValue(form);
                typeof(LmGatewayPage).GetMethod("NotifyInventoryLoaded", flags).Invoke(page, new object[] { snapshot });
                if ((bool)typeof(MainForm).GetField("_esmDataStale", flags).GetValue(form) ||
                    cash.Items.Count != 3 || !cash.Items[1].ToString().Contains("00105700000001") ||
                    !cash.Items[2].ToString().Contains("00105700000002"))
                    throw new Exception("A partial ESM read must offer both cash registers and manual entry.");
                cash.SelectedIndex = 2;
                var confirmed = typeof(MainForm).GetMethod("GetGuidedConfirmedKkt", flags).Invoke(form, null);
                if (register.Enabled || (confirmed == null) != (failures != 0))
                    throw new Exception("An unreadable KKT must not allow registration and must recover on refresh.");
            }
        }
    }

    public static void CheckSelectionReport()
    {
        using (var headline = new Label())
        using (var caption = new Label())
        {
            var view = new KktSelectionReport(headline, caption);
            view.Select("KKT1", "192.0.2.10:5995", "127.0.0.1:50063");
            view.Record("KKT1", "Диагностика ЛМ", "Ready", "Отчёт первой кассы");
            if (headline.Text != "Ready" || !caption.Text.Contains("ККТ KKT1") ||
                !view.SelectedDetails.Contains("192.0.2.10:5995") || !view.SelectedDetails.Contains("Отчёт первой кассы"))
                throw new Exception("The last result must stand alone, with KKT context and technical details available separately.");
            view.Select("KKT2", "Автоматически на этом ПК", "127.0.0.1:50064");
            view.Record("KKT1", "Диагностика ЛМ", "Ready", "Поздний ответ первой кассы");
            if (view.SelectedDetails != null || headline.Text != "ККТ KKT2" || caption.Visible)
                throw new Exception("An old or late result must never appear for a different KKT.");
            view.Select("KKT1", "192.0.2.10:5995", "127.0.0.1:50063");
            if (headline.Text != "Ready" || !view.SelectedDetails.Contains("Поздний ответ первой кассы"))
                throw new Exception("Returning to a KKT must show its own last result.");
            view.Select("KKT1", "192.0.2.10:5995", "127.0.0.1:50063", "Адреса ЛМ различаются");
            view.Record("KKT1", "Диагностика ЛМ", "Ready", "Ответ", checkedTarget: "192.0.2.11:6995");
            if (!headline.Text.Contains("различаются") || !view.SelectedDetails.Contains("192.0.2.11:6995") ||
                view.SelectedDetails.Contains("192.0.2.10:5995"))
                throw new Exception("A ready response must stay attributed to the actual diagnostic target.");
            view.InvalidateDiagnosis("KKT1");
            if (!caption.Text.Contains("Прошлая") || headline.Text.Contains("Ready"))
                throw new Exception("Historical diagnosis must not confirm a new registration.");
            view.Record("KKT1", "Проверка марки", "Ответ получен", "Исходный маршрут", true);
            view.InvalidateMark("KKT1");
            if (view.SelectedDetails != null || !headline.Text.Contains("неактуален"))
                throw new Exception("A stale mark must no longer expose a result as current.");
            view.Clear();
            view.Select("KKT1", "Автоматически на этом ПК", "Не подтверждён");
            if (view.SelectedDetails != null) throw new Exception("Results must not cross ESM destinations.");
        }
    }

    private static void CheckUnavailableDraftPreservation()
    {
        string path = Path.Combine(Path.GetTempPath(), "lm-drafts-check-" + Guid.NewGuid().ToString("N") + ".json");
        var store = new LmGatewayDraftSettingsStore(path);
        var saved = new LmGatewayKkt { InstanceId = "00105700000002", KktSerial = "00105700000002", KktInn = "1234567894" };
        store.Save(new[] { new LmGatewayDraft { KktSerial = saved.KktSerial, KktInn = saved.KktInn,
            TargetAddress = "10.0.0.10", TargetPort = "5995", GrpcPort = "60063", RestPort = "6063" } });
        try
        {
            var api = new DiscoveryOnlyApi { DetailFailures = 1 };
            using (var page = new LmGatewayPage(delegate { return "http://127.0.0.1:51077"; }, api, null))
            {
                typeof(LmGatewayPage).GetField("_draftSettingsStore", BindingFlags.Instance | BindingFlags.NonPublic)
                    .SetValue(page, store);
                WaitForRefresh(page.RefreshAsync());
                IList<LmGatewayDraft> drafts = store.LoadFor(new[] { saved });
                if (drafts.Count != 1 || drafts[0].TargetAddress != "10.0.0.10")
                    throw new Exception("Cold-start detail failure must preserve saved drafts on disk.");
                api.DetailFailures = 0;
                WaitForRefresh(page.RefreshAsync());
                drafts = store.LoadFor(new[] { saved });
                if (drafts.Count != 1 || drafts[0].TargetAddress == "10.0.0.10")
                    throw new Exception("A new session must not restore a previous LM address as the current route.");
                api.DetailFailures = 1;
                WaitForRefresh(page.RefreshAsync());
                var memory = (IDictionary<string, LmGatewayDraft>)typeof(LmGatewayPage)
                    .GetField("_serviceDrafts", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(page);
                if (!memory.ContainsKey(saved.KktSerial))
                    throw new Exception("A known inventory instance must retain its draft during detail failure.");
                api.RemoveSecond = true;
                WaitForRefresh(page.RefreshAsync());
                if (memory.ContainsKey(saved.KktSerial) || store.LoadFor(new[] { saved }).Count != 0)
                    throw new Exception("Only a genuinely removed instance must lose its saved draft.");
            }
        }
        finally { if (File.Exists(path)) File.Delete(path); }
    }

    private static void CheckUnavailableInstanceRows(LmGatewayPage page, DiscoveryOnlyApi api)
    {
        BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        var grid = (DataGridView)typeof(LmGatewayPage).GetField("_grid", flags).GetValue(page);
        var session = (LmGatewayBindingSession)typeof(LmGatewayPage).GetField("_session", flags).GetValue(page);
        foreach (int failures in new[] { 1, 2, 0 })
        {
            api.DetailFailures = failures;
            WaitForRefresh(page.RefreshAsync());
            if ((bool)typeof(LmGatewayPage).GetField("_esmDataStale", flags).GetValue(page) ||
                grid.Rows.Count != 2 || session.Rows.Count != 2 - failures)
                throw new Exception("ESM detail failure must retain inventory rows outside binding candidates.");
            if (!page.AutomaticSetupStatus.Contains("ККТ: 2"))
                throw new Exception("Refresh must count the real ESM inventory, including failed details.");
            foreach (DataGridViewRow row in grid.Rows)
            {
                string id = (string)row.Cells["KktSerial"].Value;
                bool failed = failures == 2 || (failures == 1 && id == "00105700000002");
                if (!failed) continue;
                if ((string)row.Cells["KktServicePort"].Value != (id.EndsWith("1") ? "50401" : "50402") ||
                    (string)row.Cells["KktSoftwarePort"].Value != (id.EndsWith("1") ? "51401" : "51402") ||
                    !((string)row.Cells["EsmLinkState"].Value).Contains("2003") ||
                    (failures == 1 && ((string)row.Cells["KktInn"].Value != "1234567894" ||
                        !row.Cells["KktInn"].ToolTipText.Contains("ЕСМ") ||
                        (string)row.Cells["LmObservedState"].Value != "ДККТ 2003")) ||
                    (failures == 2 && !string.IsNullOrEmpty((string)row.Cells["KktInn"].Value)))
                    throw new Exception("Only a DKKT 2003 response may display labeled previous registration data.");
                grid.CurrentCell = row.Cells["KktSerial"];
                typeof(LmGatewayPage).GetMethod("UpdateActionState", flags).Invoke(page, null);
                object selected = typeof(LmGatewayPage).GetProperty("SelectedKkt", flags).GetValue(page, null);
                if (selected != null)
                    throw new Exception("Failed details must never supply a KKT for configuration.");
                foreach (string button in new[] { "_installControllerButton", "_bindButton", "_initializeLmButton", "_checkGismtButton" })
                {
                    var control = (Control)typeof(LmGatewayPage).GetField(button, flags).GetValue(page);
                    if (control.Enabled) throw new Exception("Failed details must disable selected-KKT mutations.");
                }
            }
        }
        api.RemoveSecond = true;
        WaitForRefresh(page.RefreshAsync());
        if (grid.Rows.Count != 1 || session.Rows.Count != 1)
            throw new Exception("A genuinely removed ESM instance must disappear after refresh.");
        api.RemoveSecond = false;
        WaitForRefresh(page.RefreshAsync());
    }

    private static void WaitForRefresh(Task refresh)
    {
        DateTime deadline = DateTime.UtcNow.AddSeconds(15);
        while (!refresh.IsCompleted && DateTime.UtcNow < deadline)
        { Application.DoEvents(); Thread.Sleep(5); }
        if (!refresh.IsCompleted) throw new Exception("LM refresh timed out.");
        refresh.GetAwaiter().GetResult();
    }

    private static void CheckUninstalledModuleRows(
        LmGatewayPage page, LmGatewayBindingSession session)
    {
        BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        FieldInfo inventoryField = typeof(LmGatewayPage)
            .GetField("_localModuleMsiInventory", flags);
        object savedInventory = inventoryField.GetValue(page);
        string savedInn = session.Rows[1].Kkt.KktInn;
        object snapshot = Activator.CreateInstance(inventoryField.FieldType, true);
        var items = (IList<LocalModuleMsiInventoryItem>)inventoryField.FieldType
            .GetProperty("Items", flags).GetValue(snapshot, null);
        var installed = (IList<string>)inventoryField.FieldType
            .GetProperty("InstalledModuleInns", flags).GetValue(snapshot, null);
        var grid = (DataGridView)typeof(LmGatewayPage)
            .GetField("_grid", flags).GetValue(page);
        string[] inns = { savedInn, "123456789012" };
        try
        {
            session.Rows[1].Kkt.KktInn = inns[1];
            for (int index = 0; index < 2; index++)
            {
                items.Add(new LocalModuleMsiInventoryItem {
                    Inn = inns[index], CloneOrdinal = index,
                    ApiPort = index == 0 ? 5995 : 6995 });
                installed.Add(inns[index]);
            }
            inventoryField.SetValue(page, snapshot);
            for (int removedCount = 0; removedCount <= 2; removedCount++)
            {
                if (removedCount > 0) installed.Remove(inns[removedCount - 1]);
                typeof(LmGatewayPage).GetMethod("FillRows", flags)
                    .Invoke(page, new object[] { string.Empty });
                if (grid.Rows.Count != 2 || items.Count != 2)
                    throw new Exception("Uninstall must preserve KKTs and saved LM assignments.");
                var recorded = (Label)typeof(LmGatewayPage).GetField("_recordedAddress", flags).GetValue(page);
                if (recorded.Text.Contains("5995") || recorded.Text.Contains("6995"))
                    throw new Exception("Installed module inventory cannot prove the controller's configured LM.");
                for (int index = 0; index < 2; index++)
                {
                    string expectedState = index < removedCount
                        ? "Не установлен" : "Установлен; сверка при операции";
                    if ((string)grid.Rows[index].Cells["LmState"].Value != expectedState)
                        throw new Exception("LM status must reflect service presence for each INN.");
                    if ((string)grid.Rows[index].Cells["LmEndpoint"].Value !=
                        (index == 0 ? "127.0.0.1:5995" : "127.0.0.1:6995"))
                        throw new Exception("Uninstall must preserve the assigned LM port.");
                }
            }
        }
        finally
        {
            inventoryField.SetValue(page, savedInventory);
            session.Rows[1].Kkt.KktInn = savedInn;
        }
    }

    private static void CheckAsyncBinding(params LmGatewayKkt[] kkts)
    {
        int ui = Thread.CurrentThread.ManagedThreadId;
        int callbacks = 0, wrongThread = 0;
        var first = new TaskCompletionSource<ApiResponse>();
        var api = new DiscoveryOnlyApi { AcceptBinding = true, FirstBinding = first };
        using (var page = new LmGatewayPage(delegate {
            if (Thread.CurrentThread.ManagedThreadId != ui) Interlocked.Increment(ref wrongThread);
            return "http://127.0.0.1:51077";
        }, api, delegate {
            if (Thread.CurrentThread.ManagedThreadId != ui) Interlocked.Increment(ref wrongThread);
            Interlocked.Increment(ref callbacks);
        }))
        {
            page.CreateControl();
            var plan = DirectControllerPlanner.Build(kkts, null, new[] {
                new DirectControllerServiceInventoryItem { ServiceName = "esm-lm-controller", IsVerifiedOfficial = true }
            }, null, null, null);
            var outcome = new DirectControllerSetupOutcome { ExpectedKktCount = kkts.Length, ReadyCount = kkts.Length };
            foreach (var target in plan.Assignments) outcome.ReadyAssignments.Add(target.KktSerial, target);
            Task task = page.BindReadyDirectControllersAsync(kkts, outcome, CancellationToken.None);
            int before = callbacks;
            Task.Run(delegate { first.SetResult(new ApiResponse { IsSuccess = true, StatusCode = 201 }); });
            WaitForRefresh(task);
            Application.DoEvents();
            if (wrongThread != 0 || callbacks <= before || api.BindingCalls != kkts.Length ||
                outcome.BindingStates.Count != kkts.Length)
                throw new Exception("Async binding must log on the UI thread and finish every target.");
        }
    }

    private static void CheckBindingResult(
        LmGatewayPage page, DiscoveryOnlyApi api, LmGatewayBindingSession session)
    {
        int readsBeforeBinding = api.InfoCalls;
        LmGatewayKkt kkt = session.Rows[0].Kkt;
        Type outcomeType = typeof(LmGatewayPage).Assembly.GetType(
            "EsmTspiot.WinForms.Shared.DirectControllerSetupOutcome", true);
        BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        foreach (bool accepted in new[] { false, true })
        {
            var previous = new LmGatewayBindingOutcome();
            previous.Results.Add(new LmGatewayBindingResult {
                KktSerial = kkt.KktSerial, Status = LmGatewayBindingStatus.BindingVerified });
            session.ApplyOutcome(previous);
            api.AcceptBinding = accepted;
            object outcome = Activator.CreateInstance(outcomeType, true);
            outcomeType.GetProperty("ExpectedKktCount", flags).SetValue(outcome, 1, null);
            outcomeType.GetProperty("ReadyCount", flags).SetValue(outcome, 1, null);
            var ready = (IDictionary<string, DirectControllerAssignment>)outcomeType
                .GetProperty("ReadyAssignments", flags).GetValue(outcome, null);
            ready.Add(kkt.KktSerial, new DirectControllerAssignment {
                KktSerial = kkt.KktSerial, KktInn = kkt.KktInn, Ordinal = 1,
                ServiceName = "esm-lm-controller", GrpcPort = 50063,
                RestPort = 5063, TargetLocalModulePort = 5995 });
            Task binding = (Task)typeof(LmGatewayPage)
                .GetMethod("BindReadyDirectControllersAsync", flags)
                .Invoke(page, new object[] { new List<LmGatewayKkt> { kkt },
                    outcome, CancellationToken.None, false, null });
            // The isolated API completes synchronously; no hardware or waiting.
            if (!binding.IsCompleted) throw new Exception("Binding unexpectedly waited.");
            binding.GetAwaiter().GetResult();
            typeof(LmGatewayPage).GetMethod("FinalizeDirectControllerOutcome", flags)
                .Invoke(page, new[] { outcome });
            bool complete = (bool)outcomeType.GetProperty("Complete", flags)
                .GetValue(outcome, null);
            if (complete != accepted)
                throw new Exception("A rejected settings write must not complete setup.");
            var expected = accepted ? LmGatewayBindingStatus.BindingAccepted
                : LmGatewayBindingStatus.BindingFailed;
            if (session.Rows[0].LastBindingStatus != expected || api.InfoCalls != readsBeforeBinding)
                throw new Exception("A fresh binding result must replace stale diagnostics without polling.");
        }
    }

    private static void CheckSelectedDiagnosis(LmGatewayPage page, DiscoveryOnlyApi api)
    {
        BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        var method = typeof(LmGatewayPage).GetMethod("DiagnoseKktAsync", flags);
        if (method == null) throw new Exception("Selected-cash diagnostics need an explicit serial scope.");
        api.InfoPorts.Clear();
        api.DetailIds.Clear();
        var saved = (Dictionary<string, string>)typeof(LmGatewayPage).GetField("_savedControllerEndpoints", flags).GetValue(page);
        saved.Add("00105700000002", "127.0.0.1:50063");
        Task diagnosis = (Task)method.Invoke(page, new object[] { "00105700000002" });
        DateTime deadline = DateTime.UtcNow.AddSeconds(15);
        while (!diagnosis.IsCompleted && DateTime.UtcNow < deadline)
        { Application.DoEvents(); Thread.Sleep(5); }
        if (!diagnosis.IsCompleted) throw new Exception("Selected-cash diagnosis timed out.");
        diagnosis.GetAwaiter().GetResult();
        if (api.InfoPorts.Count != 1 || api.InfoPorts[0] != "51402")
            throw new Exception("Diagnostics of KKT 2 must not poll KKT 1.");
        if (api.DetailIds.Count != 1 || api.DetailIds[0] != "00105700000002")
            throw new Exception("Selected diagnostics must not read another KKT's details.");
        var grid = (DataGridView)typeof(LmGatewayPage).GetField("_grid", flags).GetValue(page);
        var report = (KktSelectionReport)typeof(LmGatewayPage).GetField("_selectionReport", flags).GetValue(page);
        if (!report.SelectedDetails.Contains("00105700000002") || (string)grid.CurrentRow.Cells["KktSerial"].Value != "00105700000002")
            throw new Exception("Wizard diagnostics must select and report on the requested KKT in inventory.");
        if (!report.SelectedDetails.Contains("Контроллер по учёту: 127.0.0.1:50063") ||
            report.SelectedDetails.Contains("Контроллер отличается"))
            throw new Exception("Retain the saved controller without asserting an unverified mismatch.");
        var controller = grid.CurrentRow.Cells["ControllerEndpoint"];
        object previous = controller.Value;
        var kkt = page.SelectedKkt;
        controller.Value = saved[kkt.KktSerial];
        typeof(LmGatewayPage).GetMethod("RecordLmState", flags).Invoke(page, new object[] {
            kkt, new LmGatewayReadbackObservation { VerifiedController = "127.0.0.1:50064" }, "127.0.0.1:5995", true });
        typeof(LmGatewayPage).GetMethod("UpdateSelectionSummary", flags).Invoke(page, null);
        var address = (Label)typeof(LmGatewayPage).GetField("_controllerAddress", flags).GetValue(page);
        var hint = (Label)typeof(LmGatewayPage).GetField("_selectionActionHintLabel", flags).GetValue(page);
        if (!address.Text.Contains("127.0.0.1:50064") || !hint.Text.Contains("127.0.0.1:50063"))
            throw new Exception("Show the controller from readback separately from the saved one.");
        controller.Value = previous;
        saved.Remove(kkt.KktSerial);
        var selectedCell = grid.CurrentRow.Cells["KktInn"];
        grid.CurrentCell = selectedCell;
        string details = report.SelectedDetails;
        string operation = page.AutomaticSetupStatus;
        int infoReads = api.InfoCalls;
        int writes = api.BindingCalls;
        page.Visible = false;
        foreach (int failures in new[] { 1, 0 })
        {
            api.DetailFailures = failures;
            WaitForRefresh(page.RefreshLiveStatusAsync(CancellationToken.None));
            bool stale = (bool)typeof(LmGatewayPage).GetField("_esmDataStale", flags).GetValue(page);
            if (stale || (string)grid.CurrentRow.Cells["KktSerial"].Value != "00105700000002" ||
                (grid.CurrentRow.Tag is LmGatewayDiscoveryIssue) != (failures != 0) || report.SelectedDetails != details ||
                page.AutomaticSetupStatus != operation || api.InfoCalls != infoReads || api.BindingCalls != writes)
                throw new Exception("Live refresh must isolate failed details, preserve selection and keep diagnostics.");
        }
        api.ListUnavailable = true;
        WaitForRefresh(page.RefreshLiveStatusAsync(CancellationToken.None));
        if (!(bool)typeof(LmGatewayPage).GetField("_esmDataStale", flags).GetValue(page) || grid.Rows.Count != 2)
            throw new Exception("A failed list request must mark the last inventory stale and retain its rows.");
        api.ListUnavailable = false;
        WaitForRefresh(page.RefreshLiveStatusAsync(CancellationToken.None));
        page.Visible = true;
        grid.CurrentCell = grid.Rows[0].Cells["KktSerial"];
        if (report.SelectedDetails != null)
            throw new Exception("Changing the inventory row must remove the previous KKT's detailed report.");
    }

    private static void CheckPartialSetupOutcome()
    {
        BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        var assembly = typeof(LmGatewayPage).Assembly;
        Type controllerType = assembly.GetType("EsmTspiot.WinForms.Shared.DirectControllerSetupOutcome", true);
        Type outcomeType = assembly.GetType("EsmTspiot.WinForms.Shared.FullAutomaticLocalSetupOutcome", true);
        object controllers = Activator.CreateInstance(controllerType, true);
        var ready = (IDictionary<string, DirectControllerAssignment>)controllerType
            .GetProperty("ReadyAssignments", flags).GetValue(controllers, null);
        ready.Add("A", new DirectControllerAssignment { KktSerial = "A" });
        ready.Add("B", new DirectControllerAssignment { KktSerial = "B" });
        object outcome = Activator.CreateInstance(outcomeType, true);
        outcomeType.GetProperty("Controllers", flags).SetValue(outcome, controllers, null);
        var record = outcomeType.GetMethod("RecordKktStates", flags);
        if (record == null) throw new Exception("Partial setup needs per-KKT states from structured stage results.");
        record.Invoke(outcome, new object[] {
            new[] { new LmGatewayKkt { KktSerial = "A", KktInn = "1234567894" },
                new LmGatewayKkt { KktSerial = "B", KktInn = "1234567894" } },
            new Dictionary<string, LocalModuleMsiProvisioningItemResult>(),
            new Dictionary<string, LmGatewayBindingStatus> {
                { "A", LmGatewayBindingStatus.BindingAccepted }, { "B", LmGatewayBindingStatus.BindingFailed } } });
        var states = (IDictionary<string, string>)outcomeType.GetProperty("KktStates", flags).GetValue(outcome, null);
        var failed = (IList<string>)outcomeType.GetProperty("FailedSerials", flags).GetValue(outcome, null);
        if (states["A"] != "Параметры применены" || states["B"] != "Привязка не применена" ||
            failed.Count != 1 || failed[0] != "B")
            throw new Exception("A failed binding for B must not mark A as failed or select A for recovery.");
        outcomeType.GetProperty("FmuApiMode", flags).SetValue(outcome, true, null);
        var remoteInns = (ISet<string>)outcomeType.GetProperty("RemoteModuleInns", flags).GetValue(outcome, null);
        remoteInns.Add("7701234560");
        record.Invoke(outcome, new object[] {
            new[] { new LmGatewayKkt { KktSerial = "A", KktInn = "1234567894" },
                new LmGatewayKkt { KktSerial = "B", KktInn = "123456789012" },
                new LmGatewayKkt { KktSerial = "C", KktInn = "7701234560" },
                new LmGatewayKkt { KktSerial = "D", KktInn = "7701234567" } },
            new Dictionary<string, LocalModuleMsiProvisioningItemResult> {
                { "1234567894", new LocalModuleMsiProvisioningItemResult { Status = LmServiceProvisioningStatus.Succeeded } },
                { "123456789012", new LocalModuleMsiProvisioningItemResult { Status = LmServiceProvisioningStatus.RequiresAttention, RebootRequired = true } },
                { "7701234567", new LocalModuleMsiProvisioningItemResult { Status = LmServiceProvisioningStatus.Cancelled } } },
            new Dictionary<string, LmGatewayBindingStatus>() });
        if (states["A"] != "ЛМ подготовлен; контроллеры пропущены" || states["B"] != "Установлен, требуется перезагрузка" ||
            states["C"] != "Адрес ЛМ учтён; контроллеры пропущены" || states["D"] != "Установка ЛМ отложена" ||
            failed.Count != 1 || failed[0] != "B")
            throw new Exception("FMU-mode results must retain per-INN success, remote choices and operator deferrals despite another INN failure.");
        outcomeType.GetProperty("FmuApiMode", flags).SetValue(outcome, false, null);
        outcomeType.GetProperty("Cancelled", flags).SetValue(outcome, true, null);
        outcomeType.GetProperty("Controllers", flags).SetValue(outcome, null, null);
        record.Invoke(outcome, new object[] {
            new[] { new LmGatewayKkt { KktSerial = "A", KktInn = "1234567894" },
                new LmGatewayKkt { KktSerial = "B", KktInn = "123456789012" },
                new LmGatewayKkt { KktSerial = "C", KktInn = "7701234560" } },
            new Dictionary<string, LocalModuleMsiProvisioningItemResult> {
                { "1234567894", new LocalModuleMsiProvisioningItemResult { Status = LmServiceProvisioningStatus.Succeeded } },
                { "123456789012", new LocalModuleMsiProvisioningItemResult { Status = LmServiceProvisioningStatus.Cancelled } } },
            new Dictionary<string, LmGatewayBindingStatus>() });
        if (states["A"] != "ЛМ установлен; контроллеры не настраивались" || states["B"] != "Установка ЛМ отложена" ||
            states["C"] != "Остановлено; состояние компонентов не подтверждено")
            throw new Exception("Stopping after a partial MSI batch must retain confirmed success and distinguish unknown results.");
    }

    private sealed class DiscoveryOnlyApi : ITspiotApiClient
    {
        public int InfoCalls;
        public Action BeforeInfo;
        public string LmStatus = "not_configured";
        public int BindingCalls;
        public TaskCompletionSource<ApiResponse> FirstBinding;
        public readonly List<string> InfoPorts = new List<string>();
        public readonly List<string> DetailIds = new List<string>();
        public bool AcceptBinding;
        public int DetailFailures;
        public bool ListUnavailable;
        public SetupFlowCheck.Connections Ports;
        public int ConnectedCards;
        public bool RemoveSecond;

        private static Task<ApiResponse> Success(string json)
        {
            return Task.FromResult(new ApiResponse {
                IsSuccess = true, StatusCode = 200, ResponseBody = json });
        }

        public Task<ApiResponse> GetInstancesAsync(string url, CancellationToken cancellation)
        {
            if (ListUnavailable) return Task.FromResult(new ApiResponse { IsSuccess = false, StatusCode = 503 });
            return Success("{\"instances\":[{\"id\":\"00105700000001\",\"port\":50401,\"softPort\":51401,\"serviceState\":\"RUNNING\"}" +
                (RemoveSecond ? string.Empty : ",{\"id\":\"00105700000002\",\"port\":50402,\"softPort\":51402,\"serviceState\":\"RUNNING\"}") + "]}");
        }

        public Task<ApiResponse> GetInstanceAsync(string url, string id, CancellationToken cancellation)
        {
            DetailIds.Add(id);
            if (Ports != null)
            {
                if (id != "0010570000000" + (Ports.Active + 1))
                    return Task.FromResult(new ApiResponse { StatusCode = 500, ResponseBody = "{\"error\":{\"code\":2003}}" });
                ConnectedCards++;
            }
            if (DetailFailures == 2 || (DetailFailures == 1 && id == "00105700000002"))
                return Task.FromResult(new ApiResponse { IsSuccess = DetailFailures == 2,
                    StatusCode = DetailFailures == 2 ? 200 : 500,
                    ResponseBody = "{\"error\":2003,\"message\":\"instance details unavailable\"}",
                    DecodedMessage = "error 2003: instance details unavailable" });
            return Success("{\"state\":\"Registered\",\"regData\":{\"kktSerial\":\"" + id +
                "\",\"fnSerial\":\"7300000000000001\",\"kktInn\":\"1234567894\"}}");
        }

        public Task<ApiResponse> InitializeLmAsync(string baseUrl, string id, CancellationToken cancellationToken,
            string expectedController)
        {
            throw new InvalidOperationException("This workflow must not initialize the local module.");
        }

        public Task<string> CheckGismtAsync(string url, string port, string softPort,
            string clientChecksum, CancellationToken cancellation)
        {
            throw new Exception("Refresh must not send a test mark.");
        }

        public Task<ApiResponse> GetLmInfoAsync(
            string url, string port, string softPort, CancellationToken cancellation)
        {
            if (BeforeInfo != null) BeforeInfo();
            InfoCalls++;
            InfoPorts.Add(softPort);
            if (LmStatus == null) return Task.FromResult(new ApiResponse { IsConnectionFailure = true });
            return Success("{\"kktSerial\":\"0010570000000" + (softPort == "51401" ? "1" : "2") +
                "\",\"kktInn\":\"1234567894\",\"lm\":{\"status\":\"" + LmStatus + "\",\"version\":\"2.7.1\"}}");
        }

        public Task<ApiResponse> GetDkktListAsync(string url, CancellationToken cancellation)
        {
            if (Ports == null) throw new Exception("Refresh must not open hardware.");
            if (Ports.Active < 0) return Success("{\"kkt\":[]}");
            return Success("{\"kkt\":[{\"kktSerial\":\"0010570000000" + (Ports.Active + 1) +
                "\",\"fnSerial\":\"7300000000000001\",\"kktInn\":\"1234567894\"}]}");
        }
        public Task<ApiResponse> GetSettingsAsync(string url, string id, CancellationToken cancellation)
        { throw new Exception("Unexpected API call."); }
        public Task<ApiResponse> AddInstanceAsync(string url, AddTspiotRequest request, CancellationToken cancellation)
        { throw new Exception("Refresh must not add a KKT."); }
        public Task<ApiResponse> RegisterInstanceAsync(string url, RegisterTspiotRequest request, CancellationToken cancellation)
        { throw new Exception("Refresh must not register a KKT."); }
        public Task<ApiResponse> DeleteInstanceAsync(string url, string id, CancellationToken cancellation)
        { throw new Exception("Refresh must not delete a KKT."); }
        public Task<ApiResponse> ConfigureLmGatewayAsync(
            string url, string id, LmConnectionRequest request, CancellationToken cancellation)
        {
            BindingCalls++;
            if (BindingCalls == 1 && FirstBinding != null) return FirstBinding.Task;
            return Task.FromResult(new ApiResponse {
                IsSuccess = AcceptBinding, StatusCode = AcceptBinding ? 201 : 500,
                DecodedMessage = AcceptBinding ? string.Empty : "error 2025: LM controller not ready" });
        }
    }
}
