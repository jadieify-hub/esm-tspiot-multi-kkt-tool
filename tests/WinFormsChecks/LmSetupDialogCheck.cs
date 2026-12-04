using System;
using System.Collections.Generic;
using System.Reflection;
using System.Windows.Forms;
using EsmTspiot.Shared.Models;
using EsmTspiot.Shared.Services;
using EsmTspiot.WinForms.Shared;

public static class LmSetupDialogCheck
{
    public static void Run()
    {
        CheckExistingLocalPorts();
        CheckInstallerSelection();
        CheckManualScopeAndMsiReplacement();
        Type type = typeof(LmGatewayPage).Assembly.GetType(
            "EsmTspiot.WinForms.Shared.LmSetupDialog", true);
        var kkts = new List<LmGatewayKkt> {
            new LmGatewayKkt { KktInn = "1234567894", KktSerial = "KKT-A" },
            new LmGatewayKkt { KktInn = "1234567894", KktSerial = "KKT-B" },
            new LmGatewayKkt { KktInn = "7701234560", KktSerial = "KKT-C" }
        };
        var stored = new Dictionary<string, string> {
            { "7701234560", "lm-server:6995" }
        };
        bool saved = false;
        Func<string, string, LmGatewayCredentials> credentials = delegate {
            return new LmGatewayCredentials { Login = "admin", Password = "admin" };
        };
        Action<IDictionary<string, string>, IDictionary<string, LmGatewayCredentials>> save =
            delegate { saved = true; };
        using (var dialog = (Form)Activator.CreateInstance(type,
            BindingFlags.Instance | BindingFlags.NonPublic, null,
            new object[] { kkts, stored, credentials, save }, null))
        {
            dialog.Show();
            CompactLayoutCheck.AssertAppIcon(dialog);
            Application.DoEvents();
            string captureDirectory = Environment.GetEnvironmentVariable("MULTIKKT_UI_SCREENSHOT_DIR");
            if (!string.IsNullOrEmpty(captureDirectory))
            {
                System.IO.Directory.CreateDirectory(captureDirectory);
                using (var bitmap = new System.Drawing.Bitmap(dialog.Width, dialog.Height))
                { dialog.DrawToBitmap(bitmap, new System.Drawing.Rectangle(System.Drawing.Point.Empty, dialog.Size)); bitmap.Save(System.IO.Path.Combine(captureDirectory, "lm-setup.png")); }
            }
            var local = Find<AntdUI.Segmented>(dialog, "lm-placement-1234567894");
            var remote = Find<AntdUI.Segmented>(dialog, "lm-placement-7701234560");
            if (local.SelectIndex != 0 || remote.SelectIndex != 1)
                throw new Exception("New INNs must default to local; saved remote must be restored.");
            if (Find<Label>(dialog, "lm-kkts-1234567894").Text.IndexOf("KKT-A") < 0 ||
                Find<Label>(dialog, "lm-kkts-1234567894").Text.IndexOf("KKT-B") < 0 ||
                Find<Label>(dialog, "lm-kkts-7701234560").Text.IndexOf("KKT-C") < 0)
                throw new Exception("KKTs must be grouped under their INN.");
            if (dialog.Controls.Find("lm-group-1234567894", true).Length != 1 ||
                dialog.Controls.Find("lm-group-7701234560", true).Length != 1)
                throw new Exception("Three KKTs with two INNs must produce two groups.");
            var host = Find<TextBox>(dialog, "lm-host-7701234560");
            var port = Find<TextBox>(dialog, "lm-port-7701234560");
            if (host.Text != "lm-server" || port.Text != "6995" || !CanRead(type, dialog))
                throw new Exception("Saved remote host and port must be separate valid fields.");
            host.Text = "http://bad/path";
            if (CanRead(type, dialog)) throw new Exception("Invalid remote host was accepted.");
            host.Text = "another-server";
            port.Text = "70000";
            if (CanRead(type, dialog)) throw new Exception("Invalid remote port was accepted.");
            port.Text = DirectControllerIdentity.GrpcPortForOrdinal(1).ToString();
            if (CanRead(type, dialog) || !Find<Label>(dialog, "lm-port-error-7701234560").Text.Contains("зарезервирован"))
                throw new Exception("A controller port must be rejected with the reason beside its field.");
            port.Text = "6995/";
            var read = new object[] { null, null, null };
            if (!(bool)type.GetMethod("TryReadValues", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(dialog, read) ||
                ((IDictionary<string, string>)read[0])["7701234560"] != "another-server:6995")
                throw new Exception("A copied trailing slash must preserve the normalized remote endpoint.");
            var accepted = (IDictionary<string, LmGatewayCredentials>)read[1];
            if (accepted["7701234560"].Login != "admin" || accepted["7701234560"].Password != "admin")
                throw new Exception("Credentials must retain their standard defaults.");
            Find<Button>(dialog, "lm-defer").PerformClick();
            if (saved || dialog.DialogResult == DialogResult.OK)
                throw new Exception("Defer must not save entered settings.");
        }

        var merge = typeof(LmGatewayPage).GetMethod("MergeLmEndpoints",
            BindingFlags.Static | BindingFlags.NonPublic);
        var full = new Dictionary<string, string> {
            { "1234567894", "old-server:6995" },
            { "7701234560", "saved-server:6995" }
        };
        var choices = new Dictionary<string, string> { { "1234567894", string.Empty } };
        var merged = (IDictionary<string, string>)merge.Invoke(null, new object[] { full, choices });
        if (merged.Count != 1 || merged["7701234560"] != "saved-server:6995")
            throw new Exception("Saving selected INNs must preserve all other remote mappings.");
        choices["1234567894"] = "SAVED-SERVER:6995";
        try
        {
            merge.Invoke(null, new object[] { full, choices });
            throw new Exception("Duplicate endpoints outside the dialog were accepted.");
        }
        catch (TargetInvocationException ex)
        {
            if (!(ex.InnerException is ArgumentException)) throw;
        }
        full["7701234560"] = "127.0.0.1:5995";
        choices["1234567894"] = "localhost:5995";
        try
        {
            merge.Invoke(null, new object[] { full, choices });
            throw new Exception("Loopback aliases were accepted for different INNs.");
        }
        catch (TargetInvocationException ex)
        {
            if (!(ex.InnerException is ArgumentException)) throw;
        }
    }

    private static void CheckExistingLocalPorts()
    {
        MethodInfo collect = typeof(LmGatewayPage).GetMethod("CollectReservedExistingApiPorts", BindingFlags.Static | BindingFlags.NonPublic);
        var localHosts = new HashSet<string>(StringComparer.OrdinalIgnoreCase) {
            "127.0.0.1", "192.168.1.10", "KASSA", "KASSA.example.local"
        };
        var ports = (IList<int>)collect.Invoke(null, new object[] {
            new[] { "localhost:5995", "192.168.1.10:6995", "kassa:7995", "kassa.example.local:8995", "192.168.1.20:9995" }, localHosts
        });
        if (ports.Count != 4 || !ports.Contains(5995) || !ports.Contains(6995) || !ports.Contains(7995) || !ports.Contains(8995))
            throw new Exception("Existing modules on this PC must reserve their API ports through loopback, LAN IP and local names.");
    }

    private delegate bool ReplaceMsi(ref LocalModuleInstallerSelection current, Func<LocalModuleInstallerSelection> choose);

    public static void CheckManualScopeAndMsiReplacement()
    {
        var targets = new List<DirectControllerAssignment> {
            new DirectControllerAssignment { KktSerial = "001", KktInn = "7701234560", TargetLocalModulePort = 5995 },
            new DirectControllerAssignment { KktSerial = "002", KktInn = "7701234560", TargetLocalModulePort = 5995 },
            new DirectControllerAssignment { KktSerial = "003", KktInn = "1234567894", TargetLocalModuleAddress = "lm-server",
                TargetLocalModulePort = 7995 }
        };
        string scope = (string)typeof(LmGatewayPage).GetMethod("DescribeManualControllerScope",
            BindingFlags.Static | BindingFlags.NonPublic).Invoke(null, new object[] { targets });
        foreach (string expected in new[] { "ККТ: 3; ИНН: 2", "ККТ 001", "ККТ 002", "ККТ 003", "lm-server:7995" })
            if (!scope.Contains(expected)) throw new Exception("Manual scope lacks " + expected);
        Type picker = typeof(LmGatewayPage).Assembly.GetType(
            "EsmTspiot.WinForms.Shared.LocalModuleInstallerPicker", true);
        var replace = (ReplaceMsi)Delegate.CreateDelegate(typeof(ReplaceMsi),
            picker.GetMethod("TryReplaceSelection", BindingFlags.Static | BindingFlags.NonPublic));
        var remembered = new LocalModuleInstallerSelection { SourcePath = "verified.msi" };
        var current = remembered;
        if (replace(ref current, delegate { return null; }) || current != remembered)
            throw new Exception("Cancelling a replacement must preserve the verified MSI.");
        try
        {
            replace(ref current, delegate { throw new System.IO.InvalidDataException("invalid package"); });
            throw new Exception("An invalid replacement MSI was accepted.");
        }
        catch (System.IO.InvalidDataException)
        {
            if (current != remembered) throw new Exception("An invalid candidate discarded the verified MSI.");
        }
    }

    public static void CheckInstallerSelection()
    {
        CheckInstallerRequirement();
        Type picker = typeof(LmGatewayPage).Assembly.GetType(
            "EsmTspiot.WinForms.Shared.LocalModuleInstallerPicker", true);
        MethodInfo confirm = picker.GetMethod("ConfirmSelection",
            BindingFlags.Static | BindingFlags.NonPublic);
        if (confirm == null) throw new Exception("Remembered MSI must be confirmed before installation.");
        string firstPath = System.IO.Path.GetTempFileName();
        string secondPath = System.IO.Path.GetTempFileName();
        try
        {
            var first = new LocalModuleInstallerSelection {
                SourcePath = firstPath, FileName = "official-1.msi", ProductVersion = "1.0" };
            var second = new LocalModuleInstallerSelection {
                SourcePath = secondPath, FileName = "official-2.msi", ProductVersion = "2.0" };
            int choices = 0;
            int confirmations = 0;
            Func<LocalModuleInstallerSelection> choose = delegate { choices++; return second; };
            Func<LocalModuleInstallerSelection, DialogResult> install = delegate(LocalModuleInstallerSelection shown) {
                confirmations++;
                if (shown != first) throw new Exception("Remembered MSI metadata was lost.");
                return DialogResult.OK;
            };
            if (confirm.Invoke(null, new object[] { first, choose, install }) != first || choices != 0 || confirmations != 1)
                throw new Exception("Remembered MSI must be confirmed without opening the file chooser.");
            confirmations = 0;
            Func<LocalModuleInstallerSelection, DialogResult> replace = delegate(LocalModuleInstallerSelection shown) {
                confirmations++;
                if (confirmations == 1 && shown == first) return DialogResult.Retry;
                if (confirmations == 2 && shown == second) return DialogResult.OK;
                throw new Exception("Replacement MSI must be confirmed with its own version and path.");
            };
            if (confirm.Invoke(null, new object[] { first, choose, replace }) != second || choices != 1)
                throw new Exception("Choosing another MSI must replace the remembered selection.");
            System.IO.File.Delete(firstPath);
            confirmations = 0;
            Func<LocalModuleInstallerSelection, DialogResult> missing = delegate(LocalModuleInstallerSelection shown) {
                confirmations++;
                if (shown != second) throw new Exception("Missing remembered MSI must open the chooser first.");
                return DialogResult.OK;
            };
            if (confirm.Invoke(null, new object[] { first, choose, missing }) != second || choices != 2 || confirmations != 1)
                throw new Exception("Missing MSI must be replaced through the existing chooser.");
            Func<LocalModuleInstallerSelection, DialogResult> cancel = delegate { return DialogResult.Cancel; };
            if (confirm.Invoke(null, new object[] { second, choose, cancel }) != null)
                throw new Exception("Cancel must not authorize installation.");
            Func<LocalModuleInstallerSelection> cancelChooser = delegate { return null; };
            if (confirm.Invoke(null, new object[] { null, cancelChooser, install }) != null ||
                confirm.Invoke(null, new object[] { second, cancelChooser,
                    new Func<LocalModuleInstallerSelection, DialogResult>(delegate { return DialogResult.Retry; }) }) != null)
                throw new Exception("Cancelling the MSI chooser must not authorize installation.");

            CheckInstallerDialog(second);
        }
        finally
        {
            System.IO.File.Delete(firstPath);
            System.IO.File.Delete(secondPath);
        }
    }

    private static void CheckInstallerRequirement()
    {
        var flags = BindingFlags.Static | BindingFlags.NonPublic;
        MethodInfo requires = typeof(LmGatewayPage).GetMethod("RequiresLocalModuleInstallation", flags);
        if (requires == null) throw new Exception("MSI confirmation must depend on actual local installation.");
        Type type = typeof(LmGatewayPage).Assembly.GetType(
            "EsmTspiot.WinForms.Shared.LocalModuleMsiOperatorInventorySnapshot", true);
        object inventory = Activator.CreateInstance(type, true);
        var plan = new LocalModuleMsiPlan();
        if ((bool)requires.Invoke(null, new object[] { plan, inventory }))
            throw new Exception("Remote-only LM plan must not request MSI confirmation.");
        var assignment = new LocalModuleMsiAssignment { Inn = "1234567894", CloneOrdinal = 1 };
        plan.Assignments.Add(assignment);
        if (!(bool)requires.Invoke(null, new object[] { plan, inventory }))
            throw new Exception("New local LM must request MSI confirmation.");
        var items = (IList<LocalModuleMsiInventoryItem>)type.GetProperty("Items",
            BindingFlags.Instance | BindingFlags.NonPublic).GetValue(inventory, null);
        items.Add(new LocalModuleMsiInventoryItem { Inn = assignment.Inn, CloneOrdinal = 1 });
        if (!(bool)requires.Invoke(null, new object[] { plan, inventory }))
            throw new Exception("Inventory record without installed services must still request confirmation.");
        var installed = (IList<string>)type.GetProperty("InstalledModuleInns",
            BindingFlags.Instance | BindingFlags.NonPublic).GetValue(inventory, null);
        installed.Add(assignment.Inn);
        if ((bool)requires.Invoke(null, new object[] { plan, inventory }))
            throw new Exception("Existing local LM must not request new installation confirmation.");
        plan.Assignments.Clear();
        plan.Assignments.Add(new LocalModuleMsiAssignment { Inn = "7701234560", CloneOrdinal = 0 });
        type.GetProperty("BaseInventory", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(
            inventory, new LocalModuleBaseInventory { IsInstalled = true }, null);
        if ((bool)requires.Invoke(null, new object[] { plan, inventory }))
            throw new Exception("Adopting the installed base LM must not request MSI installation confirmation.");
        type.GetProperty("BaseInventory", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(
            inventory, new LocalModuleBaseInventory { IsInstalled = true, AssignedInn = "7701234560" }, null);
        if (!(bool)requires.Invoke(null, new object[] { plan, inventory }))
            throw new Exception("A historical base assignment alone must not skip the installation plan.");
    }

    private static void CheckInstallerDialog(LocalModuleInstallerSelection selection)
    {
        Type type = typeof(LmGatewayPage).Assembly.GetType(
            "EsmTspiot.WinForms.Shared.LocalModuleInstallerConfirmationDialog", true);
        const string plan = "00105700000001 · ИНН 1234567894 · 127.0.0.1:5995 · установить ЛМ";
        using (var dialog = (Form)Activator.CreateInstance(type,
            BindingFlags.Instance | BindingFlags.NonPublic, null, new object[] { selection, plan }, null))
        {
            dialog.Show();
            Application.DoEvents();
            CompactLayoutCheck.AssertAppIcon(dialog);
            if (Find<Label>(dialog, "lm-msi-file").Text.IndexOf(selection.FileName) < 0 ||
                Find<Label>(dialog, "lm-msi-version").Text.IndexOf(selection.ProductVersion) < 0 ||
                Find<TextBox>(dialog, "lm-msi-path").Text != selection.SourcePath)
                throw new Exception("Installation confirmation must show the exact file, version and full path.");
            foreach (string name in new[] { "lm-msi-install", "lm-msi-choose", "lm-msi-cancel" })
                Find<AntdUI.Button>(dialog, name);
            if (((Control)dialog.CancelButton).Name != "lm-msi-cancel")
                throw new Exception("Escape must cancel MSI installation.");
            var scope = Find<TextBox>(dialog, "lm-msi-plan");
            if (!scope.ReadOnly || scope.Text != plan || scope.ClientSize.Height < 40)
                throw new Exception("The same confirmation must contain the readable, fixed installation plan.");
            string directory = Environment.GetEnvironmentVariable("MULTIKKT_UI_SCREENSHOT_DIR");
            if (!string.IsNullOrEmpty(directory))
                using (var image = new System.Drawing.Bitmap(dialog.Width, dialog.Height))
                {
                    dialog.DrawToBitmap(image, new System.Drawing.Rectangle(System.Drawing.Point.Empty, dialog.Size));
                    image.Save(System.IO.Path.Combine(directory, "msi-confirmation.png"));
                }
        }
    }

    private static bool CanRead(Type type, Form dialog)
    {
        return (bool)type.GetMethod("TryReadValues",
            BindingFlags.Instance | BindingFlags.NonPublic).Invoke(
                dialog, new object[] { null, null, null });
    }

    private static T Find<T>(Control dialog, string name) where T : Control
    {
        var controls = dialog.Controls.Find(name, true);
        if (controls.Length != 1) throw new Exception("LM setup field not found: " + name);
        return (T)controls[0];
    }
}
