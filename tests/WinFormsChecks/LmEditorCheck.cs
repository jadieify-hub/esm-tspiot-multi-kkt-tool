using System;
using System.Collections.Generic;
using System.Windows.Forms;
using EsmTspiot.Shared.Models;
using EsmTspiot.WinForms.Shared;

public static class LmEditorCheck
{
    public static void Run()
    {
        IDictionary<string, string> endpoints;
        IDictionary<string, LmGatewayCredentials> credentials;
        string problem;
        var kkts = new[] { new LmGatewayKkt { KktSerial = "KKT-B", KktInn = "1234567894" } };
        Func<string, string, LmGatewayCredentials> defaults = delegate(string inn, string endpoint) {
            return new LmGatewayCredentials { Login = "admin",
                Password = endpoint == "lm-server:5995" ? "endpoint-only-password" : "admin" };
        };
        using (var editor = new LmSetupEditor(kkts, new Dictionary<string, string>(), defaults, false, restorePlacement: false))
        {
            var placement = Find<AntdUI.Segmented>(editor, "lm-placement-1234567894");
            AntdWorkingCheck.PressKey(placement, Keys.Right);
            if (placement.SelectIndex != 1)
                throw new Exception("Remote LM placement must be selectable with keyboard arrows.");
            if (Find<TextBox>(editor, "lm-host-1234567894").Text != "127.0.0.1" ||
                Find<TextBox>(editor, "lm-port-1234567894").Text != "5995")
                throw new Exception("The first INN must offer the editable loopback and base port.");
            Find<TextBox>(editor, "lm-host-1234567894").Text = "lm-server";
            Find<TextBox>(editor, "lm-port-1234567894").Text = "x";
            if (editor.TryReadValues(out endpoints, out credentials, out problem))
                throw new Exception("An invalid remote port must prevent application.");
            if (Find<TextBox>(editor, "lm-port-1234567894").Text != "x")
                throw new Exception("Validation must keep the operator's raw draft.");
            Find<TextBox>(editor, "lm-port-1234567894").Text = "5995";
            if (!editor.TryReadValues(out endpoints, out credentials, out problem))
                throw new Exception("A valid separate host and port must be accepted.");
            if (endpoints["1234567894"] != "lm-server:5995")
                throw new Exception("The editor must preserve the selected LM endpoint.");
            if (credentials["1234567894"].Password != "endpoint-only-password")
                throw new Exception("The saved endpoint must keep its own credentials.");
            Find<TextBox>(editor, "lm-host-1234567894").Text = "other-server";
            if (!editor.TryReadValues(out endpoints, out credentials, out problem) ||
                credentials["1234567894"].Password != "admin")
                throw new Exception("A different endpoint must not inherit the old endpoint's password.");
            Find<TextBox>(editor, "lm-host-1234567894").Text = "localhost";
            if (!editor.TryReadValues(out endpoints, out credentials, out problem) ||
                endpoints["1234567894"] != "127.0.0.1:5995")
                throw new Exception("The existing LM choice must accept a local endpoint without reverting to automatic installation.");
        }
        var saved = new Dictionary<string, string> { { "1234567894", "127.0.0.1:6995" } };
        using (var fresh = new LmSetupEditor(kkts, saved, defaults, false, restorePlacement: false))
        {
            var placement = Find<AntdUI.Segmented>(fresh, "lm-placement-1234567894");
            if (placement.SelectIndex != 0 || !fresh.TryReadValues(out endpoints, out credentials, out problem) ||
                endpoints["1234567894"] != "")
                throw new Exception("A new wizard run must plan a local install even with a saved address.");
            placement.SelectIndex = 1;
            if (!fresh.TryReadValues(out endpoints, out credentials, out problem) ||
                endpoints["1234567894"] != "127.0.0.1:6995")
                throw new Exception("Explicitly selecting an existing LM must offer the saved address.");
        }
        using (var restored = new LmSetupEditor(kkts, saved, defaults, false, restorePlacement: true))
        {
            if (Find<AntdUI.Segmented>(restored, "lm-placement-1234567894").SelectIndex != 1 ||
                Find<TextBox>(restored, "lm-host-1234567894").Text != "127.0.0.1" ||
                Find<TextBox>(restored, "lm-port-1234567894").Text != "6995")
                throw new Exception("An existing local LM choice must survive reopening the editor.");
        }
    }

    private static T Find<T>(Control parent, string name) where T : Control
    { return (T)parent.Controls.Find(name, true)[0]; }
}
