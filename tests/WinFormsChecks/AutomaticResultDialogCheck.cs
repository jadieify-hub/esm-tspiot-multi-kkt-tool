using System;
using System.Collections.Generic;
using System.Drawing;
using System.Reflection;
using System.Threading;
using System.Windows.Forms;
using EsmTspiot.Shared.Models;
using EsmTspiot.WinForms.Shared;

public static class AutomaticResultDialogCheck
{
    private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
    private const string SerialOne = "00105700000001";
    private const string SerialTwo = "00105700000002";

    private sealed class DialogObservation
    {
        internal int Openings;
        internal bool QrVisible = true;
        internal bool SummaryMatches = true;
        internal string Error = string.Empty;
    }

    public static void Run()
    {
        CheckStepChoice();
        CheckBusyRows();
        IList<LmGatewayKkt> kkts = CreateKkts();
        string subset = MainForm.FormatAutomaticSetupResultSummary(kkts, CreatePartialOutcome(), "ККТ 03 исключена", 3, 1);
        Require(subset.Contains("Найдено ККТ: 3. Подтверждено: 2. Исключено: 1.") &&
            subset.Contains("без серийного номера: 1") && subset.Contains("ЛМ готовы для 1 из 3 касс.") &&
            subset.IndexOf(SerialTwo, StringComparison.Ordinal) < subset.IndexOf(SerialOne, StringComparison.Ordinal),
            "Count the whole search, keep unidentified rows separate, show failures first.");
        string fmuError = MainForm.FormatAutomaticSetupFailureSummary(kkts, "Ошибка параметров", true, SerialTwo);
        Require(fmuError.Contains("Настройте FMU-API") && !fmuError.Contains("ЛМ готовы для") &&
            fmuError.Contains("ККТ " + SerialOne + " · Результат не получен") &&
            fmuError.Contains("ККТ " + SerialTwo + " · Ошибка настройки ЛМ ЧЗ: Ошибка параметров"),
            "An FMU error must keep the mode and be attributed only to its own KKT.");

        RunScenario("success", true, kkts, CreateSuccessOutcome(), null, 1,
            new[] { "ЛМ готовы для 2 из 2 касс.", "ККТ " + SerialOne + " · ЛМ готов", "ККТ " + SerialTwo + " · ЛМ готов" });
        RunScenario("started", true, kkts, CreateStartedOutcome(), null, 1,
            new[] { "ЛМ готовы для 1 из 2 касс.", "Идёт инициализация.", "ККТ " + SerialOne + " · ЛМ готов", "ККТ " + SerialTwo + " · Инициализация началась" });
        RunScenario("error", true, kkts, CreateErrorOutcome(), null, 1,
            new[] { "Настройка завершена не полностью.", "ККТ " + SerialOne + " · Ошибка запуска ЛМ", "ККТ " + SerialTwo + " · Ошибка запуска ЛМ" });
        RunScenario("partial", true, kkts, CreatePartialOutcome(), "Подтверждено регистраций: 1 из 2.", 1,
            new[] { "ЛМ готовы для 1 из 2 касс.", "Настройка завершена не полностью.", "ККТ " + SerialOne + " · ЛМ готов", "ККТ " + SerialTwo + " · Ошибка запуска ЛМ" });
        RunScenario("fmu", true, kkts, CreateFmuOutcome(), null, 1,
            new[] { "ККТ " + SerialOne + " · ЛМ подготовлен; контроллеры пропущены", "ККТ " + SerialTwo + " · Адрес ЛМ учтён; контроллеры пропущены", "Готовность ЛМ не проверялась" });

        RunScenario("manual", false, kkts, CreateSuccessOutcome(), null, 0, null);
        var cancelOutcome = CreateSuccessOutcome();
        cancelOutcome.Cancelled = true;
        RunScenario("cancel", true, kkts, cancelOutcome, null, 0, null);
        RunScenario("close", true, kkts, CreateSuccessOutcome(), null, 0, null,
            delegate(MainForm form) { SetField(form, "_closeAfterOperation", true); });

        RunFailureScenario("exception", true, kkts,
            new InvalidOperationException("Конфликт ИНН: password=secret"), 1,
            new[]
            {
                "Не удалось выполнить автоматическую настройку.",
                "Настройка завершена не полностью.",
                "Конфликт ИНН: password=***",
                "ККТ " + SerialOne + " · Результат не получен",
                "ККТ " + SerialTwo + " · Результат не получен"
            });
        RunFailureScenario("exception-cancel", true, kkts,
            new OperationCanceledException("операция остановлена"), 0, null);
        RunFailureScenario("exception-token-cancel", true, kkts,
            new InvalidOperationException("ошибка плана"), 0, null,
            delegate(MainForm form)
            {
                var cancellation = new CancellationTokenSource();
                cancellation.Cancel();
                SetField(form, "_automaticCancellation", cancellation);
                form.Disposed += delegate { cancellation.Dispose(); };
            });
        RunFailureScenario("exception-manual", false, kkts,
            new InvalidOperationException("ошибка плана"), 0, null);
        RunFailureScenario("exception-close", true, kkts,
            new InvalidOperationException("ошибка плана"), 0, null,
            delegate(MainForm form) { SetField(form, "_closeAfterOperation", true); });
    }

    private static void CheckBusyRows()
    {
        using (var form = CreateHiddenForm())
        {
            form.MinimumSize = Size.Empty;
            form.Size = new Size(792, 544);
            ((TabControl)GetField(form, "_workspaceTabs")).SelectedTab = (TabPage)GetField(form, "_automationTab");
            var grid = (DataGridView)GetField(form, "_discoveredKktsGrid");
            for (int i = 1; i <= 10; i++)
            {
                string serial = i.ToString("00000000000000");
                var row = grid.Rows[grid.Rows.Add(serial)];
                row.Tag = serial;
                row.Cells["Состояние"].Value = "Зарегистрирована";
            }
            Invoke(form, "SetBusy", true);
            grid.CurrentCell = grid.Rows[9].Cells[0];
            Invoke(form, "SetWizardProgressRow", (string)grid.Rows[0].Tag, "Общий ЛМ 127.0.0.1:5995", "ЕСМ принял запрос", null);
            var progress = grid.Rows[0].Cells["ЛМ ЧЗ"];
            string value = Convert.ToString(progress.FormattedValue);
            Require(grid.Enabled && grid.ReadOnly && grid.CurrentRow.Index == 9 &&
                value.Contains("Общий ЛМ") && value.Contains("ЕСМ принял запрос") &&
                grid.Rows[0].Height >= 2 * progress.InheritedStyle.Font.Height + 4,
                "Busy rows must show two full lines and preserve the operator's selection.");
            string result = new string('A', 5000) + "\r\nПолная причина и следующий шаг";
            Invoke(form, "SetWizardResult", result);
            Invoke(form, "SetBusy", false);
            Application.DoEvents();
            Require(grid.CurrentRow.Index == 9 && grid.CurrentRow.Displayed && grid.DisplayedRowCount(false) >= 3,
                "Completing the operation must leave the selected cash register visible.");
            var details = (AntdUI.Button)GetField(form, "_showWizardDetails");
            int first = grid.FirstDisplayedScrollingRowIndex;
            for (int attempt = 0; attempt < 2; attempt++)
            {
                bool complete = false;
                form.BeginInvoke(new System.Windows.Forms.MethodInvoker(delegate
                {
                    foreach (Form window in OpenForms())
                    {
                        if (window.Owner != form || !window.Modal) continue;
                        var fields = window.Controls.Find("kkt-details", true);
                        complete = window.Name == "wizard-result" && fields.Length == 1 &&
                            fields[0].Text == result && ((TextBox)fields[0]).ReadOnly &&
                            grid.DisplayedRowCount(false) >= 3 && grid.CurrentRow.Displayed;
                        window.Close();
                    }
                }));
                details.PerformClick();
                Require(complete && details.Visible && grid.CurrentRow.Index == 9 && grid.CurrentRow.Displayed &&
                    grid.FirstDisplayedScrollingRowIndex == first && grid.DisplayedRowCount(false) >= 3,
                    "Reopening the full report must preserve all text, visible rows, selection and scroll position.");
            }
        }
    }

    private static void CheckStepChoice()
    {
        string[] states = { "Идёт инициализация", "Инициализация началась", "Ошибка запуска ЛМ" };
        string[] stateMetrics = { "init-progress", "init-started", "lm-error" };
        string[] expectedActions = { "Открыть кассу", "Открыть кассу", "Разобраться" };
        string[] expectedActionMetrics = { "open-kkt", "open-kkt", "investigate" };
        int[] expectedSteps = { 6, 6, 3 };
        for (int index = 0; index < states.Length; index++)
        {
            using (MainForm form = CreateHiddenForm())
            {
                var grid = (DataGridView)GetField(form, "_discoveredKktsGrid");
                int rowIndex = grid.Rows.Add();
                grid.Rows[rowIndex].Tag = SerialOne;
                grid.CurrentCell = grid.Rows[rowIndex].Cells[0];
                var known = (IDictionary<string, LmGatewayKkt>)GetField(form, "_wizardKnownKkts");
                known[SerialOne] = new LmGatewayKkt { KktSerial = SerialOne, RegistrationConfirmed = true };
                var results = (IDictionary<string, string>)GetField(form, "_wizardKktResults");
                results[SerialOne] = states[index];
                Invoke(form, "UpdateWizardActions");
                string action = ((Control)GetField(form, "_wizardContinueSelected")).Text;
                Invoke(form, "OpenWizardResultCash");
                int step = (int)GetField(form, "_guidedStep");
                bool ok = action == expectedActions[index] && step == expectedSteps[index];
                string actionMetric = action == "Открыть кассу" ? "open-kkt" :
                    action == "Разобраться" ? "investigate" : "other";
                Console.WriteLine("AutomaticResultDialogCheck step-choice state=" + stateMetrics[index] +
                    ": action=" + actionMetric + " step=" + step +
                    " expected-action=" + expectedActionMetrics[index] + " expected-step=" + expectedSteps[index] +
                    " result=" + (ok ? "ok" : "bad"));
                Console.Out.Flush();
                Require(ok, "Step selection regression for state " + states[index] + ".");
            }
        }
    }

    private static void RunScenario(string name, bool automaticScope, IList<LmGatewayKkt> kkts,
        FullAutomaticLocalSetupOutcome outcome, string registrationWarning, int expectedOpenings,
        string[] expectedSummaryParts, Action<MainForm> prepare = null)
    {
        string expectedSummary = MainForm.FormatAutomaticSetupResultSummary(kkts, outcome, registrationWarning);
        if (expectedSummaryParts != null)
            foreach (string part in expectedSummaryParts)
                Require(expectedSummary.Contains(part), "Expected summary for " + name + " must contain: " + part);
        DialogObservation observation = ObserveDialog(expectedSummary, expectedOpenings, prepare,
            delegate(MainForm form)
            {
                form.ShowAutomaticSetupResultIfEligible(automaticScope, kkts, outcome, registrationWarning);
            });
        ReportScenario(name, expectedOpenings, observation, null);
    }

    private static void RunFailureScenario(string name, bool automaticScope, IList<LmGatewayKkt> kkts,
        Exception error, int expectedOpenings, string[] expectedSummaryParts, Action<MainForm> prepare = null)
    {
        string errorMessage = error == null ? string.Empty : error.Message;
        string expectedSummary = MainForm.FormatAutomaticSetupFailureSummary(kkts, errorMessage);
        if (expectedSummaryParts != null)
            foreach (string part in expectedSummaryParts)
                Require(expectedSummary.Contains(part), "Expected failure summary for " + name + " must contain: " + part);
        Require(!expectedSummary.Contains("ЛМ готовы для 2 из 2 касс.") &&
            !expectedSummary.Contains("Привязки подтверждены"),
            "Failure summary must not claim success: " + name);
        bool safe = !errorMessage.Contains("secret") ||
            (expectedSummary.Contains("password=***") && !expectedSummary.Contains("secret"));
        Require(safe, "Failure summary must mask sensitive values: " + name);
        if (errorMessage.Contains("secret"))
            Require(expectedSummary.IndexOf("Конфликт ИНН", StringComparison.Ordinal) ==
                expectedSummary.LastIndexOf("Конфликт ИНН", StringComparison.Ordinal),
                "The overall failure must appear once, not as multiple unconfirmed device failures.");
        DialogObservation observation = ObserveDialog(expectedSummary, expectedOpenings, prepare,
            delegate(MainForm form)
            {
                form.ShowAutomaticSetupFailureIfEligible(automaticScope, kkts, error);
            });
        ReportScenario(name, expectedOpenings, observation, expectedOpenings > 0 ? (safe ? "masked" : "unsafe") : null);
    }

    private static DialogObservation ObserveDialog(string expectedSummary, int expectedOpenings,
        Action<MainForm> prepare, Action<MainForm> invoke)
    {
        var observation = new DialogObservation();
        using (MainForm form = CreateHiddenForm())
        {
            if (prepare != null) prepare(form);
            using (var timer = new System.Windows.Forms.Timer { Interval = 10 })
            {
                timer.Tick += delegate
                {
                    foreach (Form window in OpenForms())
                    {
                        if (window.GetType().Name != "SupportDevelopmentDialog" || !window.Visible) continue;
                        observation.Openings++;
                        try
                        {
                            Control[] reports = window.Controls.Find("setup-summary", true);
                            var report = reports.Length == 1 ? reports[0] as TextBox : null;
                            bool summaryOk = window.Text == "Результат настройки" && report != null &&
                                report.ReadOnly && report.Text == expectedSummary &&
                                window.Controls.Find("copy-setup-result", true).Length == 1;
                            bool qrOk = IsQrVisibleAndNotClipped(window);
                            observation.SummaryMatches = observation.SummaryMatches && summaryOk;
                            observation.QrVisible = observation.QrVisible && qrOk;
                        }
                        catch (Exception ex)
                        {
                            observation.Error = ex.Message;
                        }
                        finally
                        {
                            window.Close();
                        }
                    }
                };
                timer.Start();
                try
                {
                    invoke(form);
                    Application.DoEvents();
                }
                finally
                {
                    timer.Stop();
                }
            }
        }
        return observation;
    }

    private static void ReportScenario(string name, int expectedOpenings, DialogObservation observation,
        string safeMetric)
    {
        Require(string.IsNullOrEmpty(observation.Error), name + ": dialog inspection failed: " + observation.Error);
        Require(observation.Openings == expectedOpenings,
            name + ": expected " + expectedOpenings + " dialog opening(s), got " + observation.Openings + ".");
        if (expectedOpenings > 0)
        {
            Require(observation.QrVisible, name + ": QR must be visible and not clipped.");
            Require(observation.SummaryMatches, name + ": dialog must show the honest per-KKT summary.");
        }
        Console.WriteLine("AutomaticResultDialogCheck " + name + ": openings=" + observation.Openings +
            " expected=" + expectedOpenings + " qr=" +
            (expectedOpenings > 0 ? (observation.QrVisible ? "visible" : "missing") : "n/a") +
            " summary=" +
            (expectedOpenings > 0 ? (observation.SummaryMatches ? "match" : "mismatch") : "n/a") +
            (safeMetric == null ? string.Empty : " safe=" + safeMetric));
        Console.Out.Flush();
    }

    private static IList<LmGatewayKkt> CreateKkts()
    {
        return new List<LmGatewayKkt>
        {
            new LmGatewayKkt { KktSerial = SerialOne },
            new LmGatewayKkt { KktSerial = SerialTwo }
        };
    }

    private static FullAutomaticLocalSetupOutcome CreateSuccessOutcome()
    {
        var outcome = new FullAutomaticLocalSetupOutcome { Complete = true };
        outcome.KktStates[SerialOne] = "ЛМ готов";
        outcome.KktStates[SerialTwo] = "ЛМ готов";
        return outcome;
    }

    private static FullAutomaticLocalSetupOutcome CreateStartedOutcome()
    {
        var outcome = new FullAutomaticLocalSetupOutcome { Complete = true, EsmLocalModulePendingCount = 1 };
        outcome.KktStates[SerialOne] = "ЛМ готов";
        outcome.KktStates[SerialTwo] = "Инициализация началась";
        return outcome;
    }

    private static FullAutomaticLocalSetupOutcome CreateErrorOutcome()
    {
        var outcome = new FullAutomaticLocalSetupOutcome { Complete = false, IncompleteReason = "ошибка ЛМ" };
        outcome.KktStates[SerialOne] = "Ошибка запуска ЛМ";
        outcome.KktStates[SerialTwo] = "Ошибка запуска ЛМ";
        outcome.FailedSerials.Add(SerialOne);
        outcome.FailedSerials.Add(SerialTwo);
        return outcome;
    }

    private static FullAutomaticLocalSetupOutcome CreatePartialOutcome()
    {
        var outcome = new FullAutomaticLocalSetupOutcome { Complete = false, IncompleteReason = "часть касс не настроена" };
        outcome.KktStates[SerialOne] = "ЛМ готов";
        outcome.KktStates[SerialTwo] = "Ошибка запуска ЛМ";
        outcome.FailedSerials.Add(SerialTwo);
        return outcome;
    }

    private static FullAutomaticLocalSetupOutcome CreateFmuOutcome()
    {
        var outcome = new FullAutomaticLocalSetupOutcome { FmuApiMode = true, Complete = true };
        outcome.KktStates[SerialOne] = "ЛМ подготовлен; контроллеры пропущены";
        outcome.KktStates[SerialTwo] = "Адрес ЛМ учтён; контроллеры пропущены";
        return outcome;
    }

    private static bool IsQrVisibleAndNotClipped(Form dialog)
    {
        var pictures = new List<PictureBox>();
        CollectPictures(dialog, pictures);
        if (pictures.Count != 1) return false;
        PictureBox picture = pictures[0];
        if (!picture.Visible || picture.Image == null || picture.Image.Width != 296 || picture.Image.Height != 296 ||
            picture.Width != 296 || picture.Height != 296 || picture.SizeMode != PictureBoxSizeMode.Normal)
            return false;
        Rectangle pictureScreen = picture.Parent.RectangleToScreen(picture.Bounds);
        if (!dialog.RectangleToScreen(dialog.ClientRectangle).Contains(pictureScreen)) return false;
        for (Control parent = picture.Parent; parent != null && parent != dialog; parent = parent.Parent)
            if (!parent.RectangleToScreen(parent.ClientRectangle).Contains(pictureScreen)) return false;
        return true;
    }

    private static MainForm CreateHiddenForm()
    {
        var form = new MainForm
        {
            ShowInTaskbar = false,
            Opacity = 0,
            StartPosition = FormStartPosition.Manual,
            Location = new Point(-30000, -30000)
        };
        form.Show();
        Application.DoEvents();
        return form;
    }

    private static IEnumerable<Form> OpenForms()
    {
        var forms = new List<Form>();
        foreach (Form form in Application.OpenForms) forms.Add(form);
        return forms;
    }

    private static void CollectPictures(Control parent, IList<PictureBox> pictures)
    {
        foreach (Control child in parent.Controls)
        {
            var picture = child as PictureBox;
            if (picture != null) pictures.Add(picture);
            CollectPictures(child, pictures);
        }
    }

    private static object GetField(object value, string name)
    {
        return value.GetType().GetField(name, Private).GetValue(value);
    }

    private static void SetField(object value, string name, object fieldValue)
    {
        value.GetType().GetField(name, Private).SetValue(value, fieldValue);
    }

    private static object Invoke(object value, string name, params object[] arguments)
    {
        try
        {
            return value.GetType().GetMethod(name, Private).Invoke(value, arguments);
        }
        catch (TargetInvocationException error)
        {
            throw error.InnerException ?? error;
        }
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
    }
}
