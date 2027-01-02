using System;
using System.IO;
using System.Drawing;
using System.Windows.Forms;
using System.Linq;
using System.Text;
using EsmTspiot.WinForms.Shared;
using EsmTspiot.Shared.Models;

internal static class LmCatalogCheck
{
    internal static void Run()
    {
        CheckNewInstallPlans();
        const long mib = 1024L * 1024L;
        Assert(LmGatewayPage.GuidedSpaceShortage(@"C:\", @"c:\", 960 * mib, 960 * mib) == "" &&
            LmGatewayPage.GuidedSpaceShortage(@"C:\", @"C:\", 960 * mib - 1, 960 * mib - 1).Contains("не хватает 1 МиБ"),
            "The shared volume must fit both the LM and MSI cache, with byte precision.");
        string both = LmGatewayPage.GuidedSpaceShortage(@"D:\", @"C:\", 100 * mib, 100 * mib);
        Assert(both.Contains(@"D:\ не хватает 284 МиБ") && both.Contains(@"C:\ не хватает 476 МиБ") &&
            !LmGatewayPage.GuidedSpaceShortage(@"D:\", @"C:\", 384 * mib, 0).Contains(@"D:\"),
            "Only deficient volumes should be listed, each with its own requirement.");
        CheckCompactActions();
        const string inn = "7712345678";
        const string anotherInn = "7812345678";
        const string endpoint = "127.0.0.1:8123";
        string temporary = Path.Combine(Path.GetTempPath(), "multikkt-catalog-check-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temporary);
        try
        {
            var book = new LmCatalogAddressStore(Path.Combine(temporary, "address-book.txt"));
            Assert(book.Add("LOCALHOST:8123") == endpoint, "Loopback must normalize");
            book.Add(endpoint);
            book.Add("[::1]:8123");
            book.Add("server.example:6995");
            Assert(book.Load().Count == 2, "Duplicate loopback must merge across saves");
            Assert(LmCatalog.Normalize("host.-domain:5995").Length == 0, "Invalid DNS label must fail");
            Assert(LmCatalog.Normalize("host:50063").Length == 0, "Controller endpoint must fail");
            Assert(LmCatalog.Normalize("host:70000").Length == 0, "Invalid port must fail");

            int port;
            Assert(LmCatalogDiscovery.TryReadApiPort(
                new StringReader("[api]\nport = 8123 ; API\n[db]\nport = 5984"), out port) && port == 8123,
                "Nonstandard port must come from the API section");

            var stopped = new LmCatalogEntry
            {
                Endpoint = endpoint,
                ServiceName = "regime",
                Origin = "Штатная служба",
                ServiceState = "Служба остановлена"
            };
            var modules = LmCatalog.Merge(new[] { stopped }, book.Load(), new[]
            {
                new LmCatalogReference { Endpoint = endpoint, KktSerial = "100001", Inn = inn },
                new LmCatalogReference { Endpoint = "localhost:8123", KktSerial = "100002", Inn = inn, IsConfirmed = true },
                new LmCatalogReference { Endpoint = endpoint, KktSerial = "100001", Inn = inn }
            });
            Assert(modules.Count == 2 && modules.Single(item => item.Endpoint == endpoint) == stopped &&
                stopped.RelatedKkts.Count == 2 && stopped.InventoryInn == inn && !stopped.CanUseFor(inn),
                "A stopped known service and both kinds of links must survive deduplication");
            Assert(!modules.Single(item => item.Endpoint == "server.example:6995").CanUseFor(inn),
                "A saved address without successful verification must not be assigned");

            var ready = new LmCatalogEntry();
            Assert(ReadStatus("{\"version\":\"2.6.1\",\"status\":\"ready\",\"inst\":\"id\",\"inn\":\"" +
                inn + "\",\"lastSync\":1731658318006}", ready), "Status response must be recognized");
            Assert(ready.CanUseFor(inn) && !ready.CanUseFor(anotherInn) && ready.LastSync.HasValue &&
                ready.ApiInstanceId == "id", "Status must block a confirmed foreign INN and preserve identity");

            var kkt = new LmGatewayKkt { KktInn = inn, KktSerial = "100001" };
            LmGatewayPage.RequireGuidedTarget(kkt, ready, "id");
            try
            {
                LmGatewayPage.RequireGuidedTarget(kkt, ready, "another-id");
                throw new InvalidOperationException("Replacing a module at the same endpoint requires a new choice");
            }
            catch (InvalidDataException) { }
            Assert(LmGatewayPage.ReadGuidedYamlEsmController(
                "defaultconfig:\n  settings:\n    ldbControl:\n      url: localhost\n      gRPCPort: 50064\n") ==
                "127.0.0.1:50064", "Use the controller port in this ESM instance");
            Assert(LmGatewayPage.ReadGuidedSettingsController(
                "{\"settings\":{\"ldbControl\":{\"url\":\"127.0.0.1\",\"gRPCPort\":50063}}}") ==
                "127.0.0.1:50063", "Read only the explicit ESM controller setting");
            const string profile = "settings:\n  common:\n    gRPCPort: 50064\n  lmConfig:\n    url: localhost\n    port: 6995\n";
            Assert(LmGatewayPage.ReadGuidedControllerTarget(profile, 50064) == "127.0.0.1:6995" &&
                LmGatewayPage.ReadGuidedControllerTarget(profile, 50063) == null,
                "A neighboring KKT controller must not confirm this module");
            var proof = new GuidedControllerProof { ControllerTarget = "localhost:6995", ServiceState = "Работает",
                ExpectedController = "127.0.0.1:50064", EsmController = "127.0.0.1:50064" };
            var readback = new LmGatewayReadbackObservation { IdentityMatches = true, HasLmConfiguration = true,
                LmStatus = "ready", LmAddress = "127.0.0.1", LmPort = "5995" };
            Assert(!LmGatewayPage.VerifiedRoute(proof, readback, "127.0.0.1:6995"),
                "A different ready LM in the ESM response must not verify the route");
            readback.IsAvailable = true;
            ready.Endpoint = "127.0.0.1:6995";
            readback.LmStatus = "not_configured";
            var direct = LmGatewayPage.BoundModuleState(kkt, ready.Endpoint, proof, readback, ready, "id");
            Assert(LmGatewayPage.VerifiedRoute(proof, direct, ready.Endpoint) && readback.LmPort == "5995",
                "Use the controller target and direct status, preserving the ESM report");
            proof.EsmController = "127.0.0.1:50063";
            try
            {
                LmGatewayPage.BoundModuleState(kkt, ready.Endpoint, proof, readback, ready, "id");
                throw new InvalidOperationException("A different ESM controller must block the direct result");
            }
            catch (InvalidDataException) { }
            proof.EsmController = proof.ExpectedController;
            readback.LmStatus = "ready";
            readback.LmPort = "6995";
            Assert(LmGatewayPage.VerifiedRoute(proof, readback, "127.0.0.1:6995"),
                "A matching ready route should be skipped on a repeat run");
            proof.EsmController = null;
            Assert(!LmGatewayPage.VerifiedRoute(proof, readback, "127.0.0.1:6995"),
                "LM status alone must not confirm controller binding");
            var configuredWithoutInn = new LmCatalogEntry();
            Assert(ReadStatus("{\"version\":\"2.6.1\",\"status\":\"ready\"}", configuredWithoutInn) &&
                !configuredWithoutInn.CanUseFor(inn) && !configuredWithoutInn.IsUnconfigured,
                "Missing INN must block ordinary assignment");

            var unconfigured = new LmCatalogEntry();
            Assert(ReadStatus("{\"version\":\"2.6.1\",\"status\":\"not_configured\",\"inn\":\"0000000001\"}", unconfigured) &&
                unconfigured.IsUnconfigured && !unconfigured.CanUseFor(inn),
                "A server inventory key must not turn into a real INN");

            unconfigured.Endpoint = endpoint;
            unconfigured.ServiceName = "regime";
            var reserved = new System.Collections.Generic.List<LmCatalogReference>();
            var modulesForAuto = new[] { unconfigured };
            Assert(LmGatewayPage.SelectLocalModuleForAuto(modulesForAuto, inn, reserved) == endpoint &&
                LmGatewayPage.SelectLocalModuleForAuto(modulesForAuto, anotherInn, reserved) == "" &&
                LmGatewayPage.SelectLocalModuleForAuto(modulesForAuto, inn, reserved) == endpoint,
                "A free local LM can be shared only by cash registers of the same INN.");
            reserved.Clear();
            unconfigured.InventoryInn = anotherInn;
            Assert(LmGatewayPage.SelectLocalModuleForAuto(modulesForAuto, inn, reserved) == "",
                "Respect the previous reservation even before initialization.");
            unconfigured.InventoryInn = null;
            unconfigured.ApiState = "initialization";
            unconfigured.Inn = anotherInn;
            Assert(LmGatewayPage.SelectLocalModuleForAuto(modulesForAuto, inn, reserved) == "" &&
                LmGatewayPage.SelectLocalModuleForAuto(modulesForAuto, anotherInn, reserved) == endpoint,
                "An initializing module must not block setup for another INN or be taken from its owner.");
            reserved.Clear();
            unconfigured.Inn = null;
            unconfigured.IsAvailable = false;
            bool rejected = false;
            try { LmGatewayPage.SelectLocalModuleForAuto(modulesForAuto, inn, reserved); }
            catch (InvalidOperationException) { rejected = true; }
            Assert(rejected && reserved.Count == 0, "A failed probe does not make an LM free.");

            File.WriteAllText(Path.Combine(temporary, "address-book.txt"), "invalid line", Encoding.UTF8);
            try
            {
                book.Add("module:5995");
                throw new InvalidOperationException("Corrupted address book was overwritten");
            }
            catch (InvalidDataException)
            {
                Assert(File.ReadAllText(Path.Combine(temporary, "address-book.txt")) == "invalid line",
                    "An invalid store must keep the original file");
            }
        }
        finally
        {
            foreach (string file in Directory.GetFiles(temporary)) File.Delete(file);
            Directory.Delete(temporary);
        }
    }

    private static void CheckCompactActions()
    {
        using (var control = new LmCatalogControl(true))
        {
            foreach (int width in new[] { 530, 425 })
            {
                control.Size = new Size(width, 270);
                control.CreateControl();
                control.PerformLayout();
                var action = (Button)control.Controls.Find("lm-continue", true).Single();
                var grid = control.Controls.OfType<TableLayoutPanel>().Single().Controls.Find("lm-grid", true).Single();
                Assert(action.Visible && action.TabStop && action.Parent.ClientRectangle.Contains(action.Bounds),
                    "The primary action must stay visible at " + width + " px");
                Assert(grid.Height >= 55, "Catalog rows must remain visible at " + width + " px");
                ((Button)control.Controls.Find("lm-mode-2", true).Single()).PerformClick();
                Assert(action.Enabled && action.Text == "Сохранить без установки",
                    "Planning a new module must not require an MSI.");
                ((Button)control.Controls.Find("lm-mode-0", true).Single()).PerformClick();
            }
            bool returned = false;
            control.BackRequested = () => returned = true;
            control.ShowUnavailable("Нет подтверждения регистрации");
            ((Button)control.Controls.Find("lm-back", true).Single()).PerformClick();
            Assert(returned && !control.Controls.Find("lm-continue", true).Single().Enabled,
                "Without registration the operator must be able to go back but not save.");
            control.SetContext("7712345678", null, null, "restored");
            Assert(control.Controls.Find("lm-mode-2", true).Single().Enabled && control.Controls.Find("lm-grid", true).Single().Visible,
                "Restoring the KKT must make the picker available again.");
            ((Button)control.Controls.Find("lm-mode-1", true).Single()).PerformClick();
            var host = (TextBox)control.Controls.Find("lm-address-host", true).Single();
            host.Text = "lm.example.invalid";
            control.ShowUnavailable("Нет подтверждения регистрации");
            control.SetContext("7712345678", null, null, "restored");
            Assert(host.Visible && host.Text == "lm.example.invalid" && !control.CanUseSelectedModule,
                "A transient error must retain the input, without implicitly trusting the address.");
            control.SetContext("7712345678", null, null, "another");
            Assert(host.Text.Length == 0, "Never carry an address draft over to a different registration.");
        }
    }

    private static void CheckNewInstallPlans()
    {
        const string inn = "7712345678";
        const string volume = @"C:\";
        var inventory = new LocalModuleMsiOperatorInventorySnapshot
        {
            BaseInventory = new LocalModuleBaseInventory { ApiPort = 5995, DatabasePort = 5984 }
        };
        LocalModuleMsiAssignment first = LmCatalogInstallPlan.Build(
            inventory, inn, volume, new int[0], name => false).Assignments.Single();
        Assert(first.CloneOrdinal == 0 && first.Inn == inn && first.ApiPort == 5995,
            "A clean machine with free ports should receive the base installation");

        inventory.BaseInventory.IsInstalled = true;
        inventory.BaseInventory.DatabasePort = 7984;
        inventory.Listeners.Add(new TcpListenerSnapshotItem { Port = 8995 });
        LocalModuleMsiAssignment next = LmCatalogInstallPlan.Build(
            inventory, inn, volume, new[] { 7995 }, name => name == "regime4").Assignments.Single();
        Assert(next.CloneOrdinal == 5 && next.Inn == "0000000105" && !LmCatalog.IsRealInn(next.Inn),
            "An additional install must skip the base, occupied ports and an existing named service");

        inventory.BaseInventory.IsInstalled = false;
        LocalModuleMsiAssignment noAdoption = LmCatalogInstallPlan.Build(
            inventory, inn, volume, new int[0], name => name == "regime").Assignments.Single();
        Assert(noAdoption.CloneOrdinal > 0, "A foreign base service must not be adopted");
    }

    private static bool ReadStatus(string json, LmCatalogEntry entry)
    {
        using (var stream = new MemoryStream(Encoding.UTF8.GetBytes(json)))
            return LmCatalogDiscovery.ReadStatus(stream, entry);
    }

    private static void Assert(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
