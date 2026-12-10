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
        CheckOrganizationColumn();
        var ports = new SetupFlowCheck.Connections();
        var transport = new SetupFlowCheck.Transport(ports);
        using (var form = new MainForm(new EsmTspiot.Shared.Services.TspiotApiClient(new HttpClient(transport)), ports))
        {
            form.Show();
            form.Size = new System.Drawing.Size(1000, 740);
            Application.DoEvents();
            Capture(form, "wizard-01-auto-start.png");
            var automatic = (Button)Field(form, "_bulkRegisterButton");
            var heading = (Label)Field(form, "_wizardHeading");
            var guide = (Label)Field(form, "_wizardEmptyState");
            foreach (var size in new[] { new System.Drawing.Size(1536, 1024), new System.Drawing.Size(920, 680) })
            {
                form.Size = size;
                Application.DoEvents();
                var headingOrigin = form.PointToClient(heading.PointToScreen(System.Drawing.Point.Empty));
                var actionOrigin = form.PointToClient(automatic.PointToScreen(System.Drawing.Point.Empty));
                var modeOrigin = form.PointToClient(Find<AntdUI.Segmented>(form, "wizard-mode").PointToScreen(System.Drawing.Point.Empty));
                var guideOrigin = form.PointToClient(guide.PointToScreen(System.Drawing.Point.Empty));
                if (!guide.Visible || actionOrigin.X != headingOrigin.X || modeOrigin.X != headingOrigin.X ||
                    guideOrigin.X != headingOrigin.X || actionOrigin.Y - guideOrigin.Y > guide.Height + 16)
                    throw new Exception("The wizard heading, mode, guide and start action must share an edge and form one compact block.");
                CheckAccessible(form, automatic);
                Capture(form, "wizard-start-" + size.Width + "x" + size.Height + ".png");
            }
            form.Size = new System.Drawing.Size(1000, 740);
            Application.DoEvents();
            var navigation = Find<AntdUI.Segmented>(form, "workspace-navigation");
            if (navigation.BackActive != Find<AntdUI.Segmented>(form, "wizard-mode").BackActive ||
                navigation.BackActive == navigation.BackHover || navigation.ForeActive != System.Drawing.Color.White)
                throw new Exception("Active navigation must use the primary surface and remain distinct from hover.");
            if (((Button)Field(form, "_bulkRegisterButton")).Text != "Найти и зарегистрировать кассы")
                throw new Exception("The automatic action must describe search and registration.");
            CheckAccessible(form, (Button)Field(form, "_bulkRegisterButton"));
            var tabs = (TabControl)Field(form, "_workspaceTabs");
            if (tabs.TabPages.Count != 3)
                throw new Exception("The setup, working inventory and log must use three clear tabs.");
            var grid = (DataGridView)Field(form, "_discoveredKktsGrid");
            if (grid.Rows.Count != 0) throw new Exception("Before search there must be no invented KKT rows.");
            Find<AntdUI.Segmented>(form, "wizard-mode").SelectIndex = 1;
            Capture(form, "wizard-02-manual-empty.png");
            var result = (TextBox)Field(form, "_wizardResult");
            const string failure = "Не удалось получить список экземпляров ЕСМ/ТС ПИоТ.";
            Invoke(form, "ShowWizardFailure", new InvalidOperationException(failure));
            if (result.Visible)
                throw new Exception("An error must not shrink the wizard table before details are requested.");
            var findKkts = (Button)Field(form, "_findKktsButton");
            int compactActionTop = findKkts.PointToScreen(System.Drawing.Point.Empty).Y;
            ((Button)Field(form, "_showWizardDetails")).PerformClick();
            Application.DoEvents();
            if (!result.Visible) throw new Exception("The error details must be available before discovery.");
            Find<Button>(form, "hide-wizard-details").PerformClick();
            Application.DoEvents();
            if (result.Visible || findKkts.PointToScreen(System.Drawing.Point.Empty).Y != compactActionTop ||
                !((TextBox)Field(form, "_logTextBox")).Text.Contains(failure))
                throw new Exception("Closing error details must restore the compact discovery layout and preserve the log.");
            Invoke(form, "ShowWizardFailure", new InvalidOperationException(failure));
            Await((Task)Invoke(form, "ScanKktsCoreAsync", CancellationToken.None));
            if (result.Visible) throw new Exception("A successful retry must clear obsolete discovery error details.");
            Invoke(form, "SetWizardResult", "Регистрация завершена не полностью.", false);
            Find<Button>(form, "hide-wizard-details").PerformClick();
            if (result.Visible || result.Text != "Регистрация завершена не полностью.")
                throw new Exception("A registration summary must remain available after hiding its panel.");
            grid.CurrentCell = grid.Rows[1].Cells[0];
            Capture(form, "wizard-03-manual-selected.png");
            CheckAccessible(form, (Button)Field(form, "_setupSelectedButton"));
            var serialBox = (TextBox)Field(form, "_kktSerialTextBox");
            if (form.InvokeRequired || serialBox.InvokeRequired)
                throw new Exception("The UI fixture must run its async continuations on the real WinForms message loop.");
            if (((TextBox)Field(form, "_kktSerialTextBox")).Text != "00105700000002" ||
                ((TextBox)Field(form, "_fnSerialTextBox")).Text != "7300000000000001" ||
                ((TextBox)Field(form, "_kktInnTextBox")).Text != "1234567894")
                throw new Exception("Selected KKT fields are not loaded: " +
                    ((TextBox)Field(form, "_kktSerialTextBox")).Text + " / " +
                    ((TextBox)Field(form, "_fnSerialTextBox")).Text + " / " +
                    ((TextBox)Field(form, "_kktInnTextBox")).Text + " selected=" +
                    Field(form, "_manualSelectedSerial") + " tag=" + grid.Rows[1].Tag +
                    " current=" + (grid.CurrentRow == null ? "null" : grid.CurrentRow.Index.ToString()) +
                    " filling=" + Field(form, "_fillingManualGrid") + " busy=" + Field(form, "_busy") +
                    " mode=" + Find<AntdUI.Segmented>(form, "wizard-mode").SelectIndex);
            Await((Task)Invoke(form, "SetupManualSelectionAsync"));
            if (transport.Writes.Count != 1 || transport.Writes[0] != "00105700000002")
                throw new Exception("The manual wizard must register only the selected KKT before opening its LM step.");
            var host = Find<TextBox>(form, "lm-host-1234567894");
            Capture(form, "wizard-04-lm-local.png");
            Find<AntdUI.Segmented>(form, "lm-placement-1234567894").SelectIndex = 1;
            host.Clear();
            if (!Find<Label>(form, "lm-host-error-1234567894").Visible)
                throw new Exception("The remote host requires a visible field error when empty.");
            host.Text = "lm-server";
            Find<TextBox>(form, "lm-port-1234567894").Text = "x";
            if (Find<Label>(form, "lm-host-error-1234567894").Visible ||
                !Find<Label>(form, "lm-port-error-1234567894").Visible)
                throw new Exception("An invalid port must show only the port field error.");
            form.Size = new System.Drawing.Size(920, 680);
            Application.DoEvents();
            int rowsHeight = grid.ColumnHeadersHeight + 6 * grid.RowTemplate.Height;
            if (grid.ClientSize.Height < rowsHeight)
                throw new Exception("The compact manual wizard needs room for at least six KKT rows: " +
                    grid.ClientSize.Height + " px available, " + rowsHeight + " required.");
            Application.DoEvents();
            CheckAccessible(form, Find<Button>(form, "lm-parameters-1234567894"));
            Capture(form, "remote-small-invalid.png");
            form.Size = new System.Drawing.Size(1000, 740);
            Capture(form, "wizard-05-lm-invalid.png");
            grid.CurrentCell = grid.Rows[0].Cells[0];
            grid.CurrentCell = grid.Rows[1].Cells[0];
            if (Find<TextBox>(form, "lm-port-1234567894").Text != "x")
                throw new Exception("Selecting another row must preserve even an invalid raw LM draft.");
            if (Find<Button>(form, "wizard-apply").Enabled)
                throw new Exception("An invalid LM draft must not offer application.");
            Find<TextBox>(form, "lm-port-1234567894").Text = "5995";
            if (Find<Label>(form, "lm-port-error-1234567894").Visible)
                throw new Exception("Correcting the remote port must clear its field error.");
            Capture(form, "wizard-06-lm-remote.png");
            CheckAccessible(form, Find<Button>(form, "wizard-apply"));
            CheckAccessible(form, Find<Button>(form, "lm-parameters-1234567894"));
            tabs.SelectedTab = (TabPage)Field(form, "_logTab");
            Invoke(form, "UpdateWizardActions");
            tabs.SelectedTab = (TabPage)Field(form, "_automationTab");
            if (!Find<Button>(form, "wizard-apply").Visible || !Find<Button>(form, "wizard-apply").Enabled)
                throw new Exception("Returning from another tab must preserve the pending editor and its Apply action.");
            CheckLiveWizardRefresh(form, grid, host);
            transport.MismatchedIdentity = true;
            int attempts = transport.MutationAttempts;
            bool rejected = false;
            try { Await((Task)Invoke(form, "ValidatePendingWizardTargetsAsync", CancellationToken.None)); }
            catch (InvalidOperationException) { rejected = true; }
            if (!rejected || transport.MutationAttempts != attempts)
                throw new Exception("A changed registered identity must be rejected before saving or mutating anything.");
            transport.MismatchedIdentity = false;
            transport.ChangedDkktPort = true;
            rejected = false;
            try { Await((Task)Invoke(form, "ValidatePendingWizardTargetsAsync", CancellationToken.None)); }
            catch (InvalidOperationException) { rejected = true; }
            if (!rejected || transport.MutationAttempts != attempts)
                throw new Exception("A changed ESM driver port must invalidate the pending plan before any writes.");
            transport.ChangedDkktPort = false;
            CheckRegistrationSupport(form);
            ((Button)Field(form, "_wizardDiagnose")).PerformClick();
            DateTime diagnosisDeadline = DateTime.UtcNow.AddSeconds(10);
            while ((bool)Field(form, "_busy") && DateTime.UtcNow < diagnosisDeadline)
            { Application.DoEvents(); Thread.Sleep(5); }
            if (transport.InfoCalls != 1 || (bool)Field(form, "_busy"))
                throw new Exception("The first diagnosis click from the wizard must run before the working tab's lazy refresh.");
            Application.DoEvents();
            if (tabs.SelectedTab != (TabPage)Field(form, "_automationTab") ||
                !((TextBox)Field(form, "_wizardResult")).Text.Contains("00105700000002"))
                throw new Exception("Diagnostics must report the selected KKT in the current wizard tab.");
            Capture(form, "wizard-07-selected-diagnostics.png");
            tabs.SelectedTab = (TabPage)Field(form, "_automationTab");
            Invoke(form, "ShowWizardLmStep", new[] { new LmGatewayKkt { InstanceId = "00105700000002",
                KktSerial = "00105700000002", FnSerial = "7300000000000001", KktInn = "1234567894",
                Port = "50402", SoftPort = "51402", DkktPort = "4042", RegistrationConfirmed = true } }, false);
            ((TextBox)Field(form, "_baseUrlTextBox")).Text = "http://127.0.0.1:51078";
            rejected = false;
            try { Await((Task)Invoke(form, "ValidatePendingWizardTargetsAsync", CancellationToken.None)); }
            catch (InvalidOperationException) { rejected = true; }
            if (!rejected || transport.MutationAttempts != attempts)
                throw new Exception("Changing the ESM destination must invalidate a pending wizard operation.");
            CheckMissingFinalRegistration(form);
            CheckServiceDeletionSelection(form);
            foreach (Control control in Descendants(form))
                if (control is Button && (control.Text == "Выбрать другую кассу" || control.Text == "Выбрать следующую ККТ"))
                    throw new Exception("Clicking a table row must not be duplicated by another-cash buttons.");
        }
        CheckCloseWaitsForOperation();
        CheckRefreshWaitsForClose();
        CheckAutomaticRegistration();
    }

    private static void CheckLiveWizardRefresh(Form form, DataGridView grid, TextBox host)
    {
        var snapshot = new LmGatewayDiscovery();
        foreach (var kkt in ((IDictionary<string, LmGatewayKkt>)Field(form, "_wizardKnownKkts")).Values)
            snapshot.Items.Add(kkt);
        DataGridViewRow row = grid.CurrentRow;
        int first = grid.FirstDisplayedScrollingRowIndex;
        var result = (TextBox)Field(form, "_wizardResult");
        result.Text = "Результат предыдущей операции";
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
            result.Text != "Результат предыдущей операции")
            throw new Exception("A recovered registration must restore Apply and preserve the selection, draft, scroll and result.");
        result.Clear();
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
            Await((Task)Invoke(form, "ConfigureAllKktsAutomaticallyAsync"));
            var pending = (IList<LmGatewayKkt>)Field(form, "_wizardPending");
            if (transport.Writes.Count != 2 || pending.Count != 2 || !Find<Button>(form, "wizard-apply").Visible ||
                !string.IsNullOrEmpty((string)Field(form, "_wizardRegistrationWarning")))
                throw new Exception("The automatic mode must register the original two KKTs and then stop at the inline LM choice. " +
                    "writes=" + transport.Writes.Count + "; pending=" + pending.Count + "; warning=" + Field(form, "_wizardRegistrationWarning"));
            if (form.Controls.Find("lm-group-1234567894", true).Length != 1 || ports.Active != -1)
                throw new Exception("The automatic LM step must group the INN and release the physical connection first.");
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
            Await((Task)Invoke(inventory, "CheckGismtForKktAsync", "00105700000001"));
            var headline = (Label)Field(inventory, "_selectionSummary");
            var caption = (Label)Field(inventory, "_selectionCaption");
            var detailsButton = (Button)Field(inventory, "_showOverviewResult");
            if (headline.Text != "ЕСМ не получил ответ от ГИС МТ и ЛМ ЧЗ (514)." || !headline.Font.Bold ||
                TextRenderer.MeasureText(headline.Text, headline.Font).Width > headline.ClientSize.Width ||
                !caption.Text.Contains("ККТ 00105700000001") || !detailsButton.Enabled ||
                overviewActions.PointToScreen(System.Drawing.Point.Empty) != actionPosition)
                throw new Exception("The 514 result must fit above the overview actions without moving them.");
            CheckAccessible(form, detailsButton);
            Capture(form, "overview-514-920x640.png");
            bool detailsShown = false;
            form.BeginInvoke(new MethodInvoker(delegate
            {
                foreach (Form dialog in new List<Form>(OpenForms()))
                {
                    if (!dialog.Modal || dialog.Owner != form) continue;
                    try
                    {
                        var text = Find<TextBox>(dialog, "kkt-details");
                        detailsShown = dialog.Name == "kkt-operation-result" &&
                            text.Text.Contains("(514)") && text.Text.Contains("Контроллер:") &&
                            text.Text.Contains("00105700000001");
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
            inventoryGrid.CurrentCell = inventoryGrid.Rows[0].Cells["KktSerial"];
            form.Size = new System.Drawing.Size(1000, 740);
            Application.DoEvents();
            ((Button)Field(inventory, "_installControllerButton")).PerformClick();
            var overviewHost = (Control)Field(inventory, "_overviewEditorHost");
            if (!overviewHost.Visible || tabs.SelectedTab != (TabPage)Field(form, "_instancesTab") ||
                ((AntdUI.Segmented)Field(form, "_wizardMode")).SelectIndex != 0 || pending.Count != 2)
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
            tabs.SelectedTab = (TabPage)Field(form, "_logTab");
            Capture(form, "wizard-10-log.png");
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
            foreach (var kkt in registered)
            {
                Invoke(form, "ShowWizardForRegisteredKkt", kkt);
                if (Find<Label>(form, "lm-kkts-1234567894").Text != "ККТ: " + kkt.KktSerial)
                    throw new Exception("The manual LM card must identify only the selected KKT of a shared INN.");
            }

            registered[1].KktInn = "7701234560";
            ((AntdUI.Segmented)Field(form, "_wizardMode")).SelectIndex = 0;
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
                Find<AntdUI.Segmented>(form, "wizard-mode").SelectIndex = 1;
                Await((Task)Invoke(form, "ScanKktsCoreAsync", CancellationToken.None));
                var grid = (DataGridView)Field(form, "_discoveredKktsGrid");
                if ((string)grid.Rows[0].Cells["Organization"].Value != "ООО «Пример»")
                    throw new Exception("The wizard must display organization metadata read through the existing scan lease.");
                Capture(form, "organization-manual.png");
                grid.CurrentCell = grid.Rows[0].Cells[0];
                Await((Task)Invoke(form, "SetupManualSelectionAsync"));
                var inventory = (LmGatewayPage)Field(form, "_lmGatewayPage");
                Await(inventory.RefreshAsync());
                var overview = (DataGridView)Field(inventory, "_grid");
                if ((string)overview.Rows[0].Cells["Organization"].Value != "ООО «Пример»" || ports.Active != -1)
                    throw new Exception("The overview must reuse matched organization metadata without opening a COM lease.");
                if (!overview.Columns["Organization"].ReadOnly)
                    throw new Exception("Organization metadata must not be editable in the inventory.");
                ((TabControl)Field(form, "_workspaceTabs")).SelectedIndex = 1;
                Capture(form, "organization-inventory.png");
                grid.Rows.Clear();
                Invoke(form, "ShowWizardForRegisteredKkt", new LmGatewayKkt { KktSerial = "00105700000001",
                    KktInn = "1234567894", FnSerial = "7300000000000001", RegistrationConfirmed = true,
                    Port = "50401", SoftPort = "51401" });
                if ((string)grid.Rows[0].Cells["Organization"].Value != "ООО «Пример»")
                    throw new Exception("Opening a registered KKT from inventory must retain cached organization metadata.");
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
        ((CheckBox)Field(form, "_manualFallbackToggle")).Checked = true;
        Invoke(form, "UpdateInstancesGrid", new ApiResponse { IsSuccess = true, StatusCode = 200,
            ResponseBody = "{\"instances\":[{\"id\":\"00105700000001\",\"port\":50401,\"softPort\":51401},{\"id\":\"00105700000002\",\"port\":50402,\"softPort\":51402}]}" });
        var raw = (DataGridView)Field(form, "_manualInstancesGrid");
        raw.CurrentCell = raw.Rows[1].Cells[0];
        raw.Rows[1].Selected = true;
        if (Invoke(form, "GetSelectedDeletionCandidate") == null)
            throw new Exception("A raw ESM instance without regData must remain selectable for guarded service deletion.");
        Find<AntdUI.Segmented>(form, "wizard-mode").SelectIndex = 0;
        if (Invoke(form, "GetSelectedDeletionCandidate") != null)
            throw new Exception("A hidden manual service selection must not drive automatic-mode deletion.");
        Find<AntdUI.Segmented>(form, "wizard-mode").SelectIndex = 1;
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
    }
}
