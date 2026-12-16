using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using EsmTspiot.Shared.Logging;
using EsmTspiot.Shared.Models;
using EsmTspiot.Shared.Services;
using Button = AntdUI.Button;

namespace EsmTspiot.WinForms.Shared
{
    public sealed partial class LmGatewayPage
    {
        private sealed class GuidedCheck
        {
            internal LmGatewayKkt Kkt;
            internal int RecoveryStep;
            internal GuidedControllerProof Proof;
            internal string Target;
            internal LmGatewayReadbackObservation Observation;
            internal DateTime CheckedAt;
        }

        private readonly Dictionary<string, GuidedCheck> _guidedChecks = new Dictionary<string, GuidedCheck>();
        private readonly Label[] _guidedReports = new Label[7];
        private readonly FlowLayoutPanel[] _guidedActions = new FlowLayoutPanel[7];
        private readonly Button[] _guidedPrimary = new Button[7];
        private LmCatalogControl _guidedCatalog;
        private LmCatalogControl _catalogOverview;
        private Func<LmGatewayKkt> _guidedSelected;
        private Func<bool> _guidedFresh;
        private int _guidedRevision;
        private Button _guidedInit;
        private string _shownGuidedResult;

        internal bool SuppressGuidedDiscovery { get; set; }
        internal event Action<string, int> GuidedStepRequested;
        internal event Action<string> GuidedNoticeChanged;

        internal Control BuildGuidedModulesOverview()
        {
            _catalogOverview = new LmCatalogControl(false);
            _catalogOverview.CredentialsForEndpoint = endpoint => _guidedCatalog == null ? null :
                _guidedCatalog.GetCredentials(endpoint);
            return _catalogOverview;
        }

        internal async void RefreshGuidedModulesOverview()
        {
            if (_catalogOverview == null || SuppressGuidedDiscovery) return;
            _catalogOverview.SetContext(null, null, CatalogLinks());
            await _catalogOverview.RefreshAsync();
        }

        internal Control BuildGuidedStepPanel(int step, Func<LmGatewayKkt> selectedKkt, Func<bool> esmFresh)
        {
            _guidedSelected = selectedKkt;
            _guidedFresh = esmFresh;
            var panel = new TableLayoutPanel { ColumnCount = 1, RowCount = 2, Margin = Padding.Empty };
            panel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            panel.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));
            panel.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            var actions = _guidedActions[step] = new FlowLayoutPanel { Dock = DockStyle.Fill,
                Margin = Padding.Empty, AutoSize = true, WrapContents = true };
            panel.Controls.Add(actions, 0, 1);
            if (step == 3)
            {
                _guidedCatalog = new LmCatalogControl(true) { Dock = DockStyle.Fill, Margin = Padding.Empty };
                _guidedCatalog.UseRequested += async delegate { await ApplyGuidedAsync(3, false); };
                _guidedCatalog.SelectionChanged += delegate
                {
                    if (_guidedPrimary[3] != null) _guidedPrimary[3].Enabled = !_guidedCatalog.DiscoveryIncomplete;
                };
                panel.Controls.Add(_guidedCatalog, 0, 0);
                GuidedButton(actions, "Запланировать новый ЛМ", false, SaveNewGuidedModuleAsync);
                _guidedPrimary[3] = GuidedButton(actions, "Установить сейчас…", false,
                    () => ApplyGuidedAsync(3, true));
                return panel;
            }

            var details = new Panel { Dock = DockStyle.Fill, AutoScroll = true, BackColor = OperatorTheme.GuidedSurface,
                Padding = new Padding(12), Margin = new Padding(0, 0, 0, 6) };
            var report = _guidedReports[step] = new Label { ForeColor = OperatorTheme.Ink,
                AutoSize = true, UseMnemonic = false, AccessibleName = "Результат проверки", Location = new Point(12, 12) };
            details.SizeChanged += delegate { report.MaximumSize = new Size(Math.Max(100, details.ClientSize.Width - 48), 0); };
            details.Controls.Add(report);
            panel.Controls.Add(details, 0, 0);
            if (step < 6)
                _guidedPrimary[step] = GuidedButton(actions, step == 4 ? "Настроить контроллер" : "Привязать к ЕСМ",
                    true, () => ApplyGuidedAsync(step, false));
            GuidedButton(actions, "Проверить", step == 6, delegate
            {
                RefreshGuidedStep(step, selectedKkt(), esmFresh(), finish: step == 6, checkDriver: true);
                return Task.FromResult(0);
            });
            if (step == 6)
            {
                _guidedInit = GuidedButton(actions, "Инициализировать ЛМ", false, InitializeGuidedAsync);
                GuidedButton(actions, "Связь с ЧЗ", false, async delegate
                {
                    var kkt = selectedKkt();
                    if (kkt == null || !esmFresh() || _running || _hostBusy) return;
                    await CheckGismtForKktAsync(kkt.KktSerial);
                    if (!IsDisposed && SameRegisteredKkt(kkt, selectedKkt())) report.Text += "\r\n\r\n" + _statusLabel.Text;
                });
            }
            return panel;
        }

        private static Button GuidedButton(FlowLayoutPanel row, string text, bool primary, Func<Task> click)
        {
            var button = new Button { Text = text };
            OperatorTheme.Button(button, primary);
            button.Click += async delegate { await click(); };
            row.Controls.Add(button);
            return button;
        }

        private static bool ControllerMatches(GuidedControllerProof proof, string target)
        {
            return proof != null && !string.IsNullOrEmpty(target) && proof.ServiceState == "Работает" &&
                !string.IsNullOrEmpty(proof.ExpectedController) && LmCatalog.Normalize(proof.ControllerTarget) == target;
        }

        private static bool MatchesLm(LmGatewayReadbackObservation observation, string target)
        {
            return observation != null && observation.IdentityMatches && observation.HasLmConfiguration && !string.IsNullOrEmpty(target) &&
                LmCatalog.Normalize(observation.LmAddress + ":" + observation.LmPort) == target;
        }

        private static bool MatchesReadyLm(LmGatewayReadbackObservation observation, string target)
        {
            return MatchesLm(observation, target) && string.Equals(observation.LmStatus, "ready", StringComparison.OrdinalIgnoreCase);
        }

        private void RecordGuidedCheck(LmGatewayKkt kkt, LmGatewayReadbackObservation observation)
        {
            GuidedCheck check;
            if (!_guidedChecks.TryGetValue(kkt.KktSerial, out check) || !SameRegisteredKkt(check.Kkt, kkt))
                check = new GuidedCheck { Kkt = kkt };
            check.Observation = observation;
            check.CheckedAt = DateTime.Now;
            _guidedChecks[kkt.KktSerial] = check;
        }

        internal int GetGuidedRecoveryStep(string serial)
        {
            GuidedCheck check;
            if (string.IsNullOrEmpty(serial) || !_guidedChecks.TryGetValue(serial, out check)) return 0;
            if (check.RecoveryStep > 0) return check.RecoveryStep;
            if (string.IsNullOrEmpty(check.Target)) return 3;
            if (FmuApiMode) return 6;
            if (!ControllerMatches(check.Proof, check.Target)) return 4;
            if (check.Proof.ExpectedController != check.Proof.EsmController) return 5;
            if (check.Observation != null && check.Observation.IdentityMatches &&
                LmCatalog.Normalize(check.Observation.LmAddress + ":" + check.Observation.LmPort) != check.Target) return 5;
            return 6;
        }

        internal string GuidedStepStatus(string serial, int step)
        {
            if (FmuApiMode && (step == 4 || step == 5)) return "Пропущено";
            GuidedCheck check;
            if (serial == null || !_guidedChecks.TryGetValue(serial, out check)) return null;
            if (check.RecoveryStep > 0) return step == check.RecoveryStep ? "Проверить" : null;
            if (step == 3) return string.IsNullOrEmpty(check.Target) ? "Выбрать" : "Выбран";
            if (check.Proof == null) return null;
            bool configured = ControllerMatches(check.Proof, check.Target);
            if (step == 4) return configured ? "Готово" : "Проверить";
            if (step == 5) return configured && check.Proof.ExpectedController == check.Proof.EsmController
                ? "Готово" : "Проверить";
            return VerifiedRoute(check.Proof, check.Observation, check.Target) ? "Готово" : "Проверить";
        }

        internal async void RefreshGuidedStep(int step, LmGatewayKkt kkt, bool esmFresh, bool finish = false, bool checkDriver = false)
        {
            int revision = ++_guidedRevision;
            if (step != 6) _shownGuidedResult = null;
            bool active = esmFresh && kkt != null && kkt.RegistrationConfirmed;
            _guidedActions[step].Enabled = active && (step == 3 || !FmuApiMode);
            if (step == 3) _guidedCatalog.Enabled = active;
            GuidedCheck previous;
            if (kkt != null && _guidedChecks.TryGetValue(kkt.KktSerial, out previous) &&
                !SameRegisteredKkt(previous.Kkt, kkt)) _guidedChecks.Remove(kkt.KktSerial);
            if (SuppressGuidedDiscovery) return;
            if (!active)
            {
                if (step == 3)
                {
                    _guidedCatalog.SetContext(null, null, null);
                    _guidedCatalog.ShowUnavailable("Обновите список и выберите зарегистрированную кассу.");
                }
                else _guidedReports[step].Text = "Обновите список и выберите зарегистрированную кассу.";
                return;
            }
            if (step != 3 && FmuApiMode)
            {
                string endpoint;
                try { endpoint = GuidedTarget(kkt); }
                catch (Exception ex) { endpoint = SensitiveDataMasker.Mask(ex.Message); }
                _guidedReports[step].Text = "ККТ " + kkt.KktSerial + " зарегистрирована.\r\n" +
                    (string.IsNullOrEmpty(endpoint) ? "Размещение ЛМ уточните на шаге 3." : "Выбранный ЛМ    " + endpoint) +
                    "\r\n\r\n" + FmuControllerNotApplicable + "\r\nПроверьте подготовленный ЛМ в обзоре модулей.";
                return;
            }
            var destination = _baseUrlProvider();
            try
            {
                string target;
                if (step == 3)
                {
                    try { target = GuidedTarget(kkt); }
                    catch (System.IO.InvalidDataException ex)
                    {
                        target = "";
                        if (GuidedNoticeChanged != null) GuidedNoticeChanged(SensitiveDataMasker.Mask(ex.Message));
                    }
                    _guidedCatalog.CredentialsForEndpoint = address =>
                    {
                        LmGatewayCredentials value;
                        return _lmSetupCredentials.TryGetValue(LmCredentialKey(kkt.KktInn, address), out value) ? value : null;
                    };
                    _guidedCatalog.SetContext(kkt.KktInn, target, CatalogLinks(),
                        destination + "|" + kkt.KktSerial + "|" + kkt.KktInn + "|" + kkt.FnSerial);
                    _guidedPrimary[3].Enabled = false;
                    await _guidedCatalog.RefreshAsync();
                    if (revision == _guidedRevision && !IsDisposed)
                        _guidedPrimary[3].Enabled = !_guidedCatalog.DiscoveryIncomplete;
                    return;
                }
                _guidedActions[step].Enabled = false;
                var report = _guidedReports[step];
                report.Text = "Проверяем настройки кассы " + kkt.KktSerial + "…";
                target = GuidedTarget(kkt);
                var proof = await ReadGuidedProofAsync(kkt, CancellationToken.None, checkDriver: checkDriver);
                var observed = await _readbackWorkflow.ReadAsync(destination, kkt, null, null, CancellationToken.None);
                if (IsDisposed || revision != _guidedRevision || destination != _baseUrlProvider() ||
                    !SameRegisteredKkt(kkt, _guidedSelected()) || !_guidedFresh() || _running || _hostBusy) return;
                _guidedChecks[kkt.KktSerial] = new GuidedCheck { Kkt = kkt, Target = target, Proof = proof };
                RecordGuidedCheck(kkt, observed);
                RecordLmState(kkt, observed);
                var check = _guidedChecks[kkt.KktSerial];
                bool configured = ControllerMatches(proof, target);
                bool bound = configured && proof.ExpectedController == proof.EsmController;
                bool ready = MatchesReadyLm(observed, target);
                string received = observed.IdentityMatches ? LmCatalog.Normalize(observed.LmAddress + ":" + observed.LmPort) : "";
                string message = target.Length == 0 ? "Сначала выберите ЛМ на шаге 3."
                    : !configured ? "Проверьте контроллер на шаге 4."
                    : !bound ? "Привязка не подтверждена. Проверьте настройки на шаге 5."
                    : received.Length > 0 && received != target ? "ЕСМ показывает другой ЛМ. Проверьте адреса перед изменениями."
                    : ready ? "Маршрут подтверждён. ЛМ готов к работе."
                    : received == target && observed.HasLmConfiguration ? "Адреса совпадают. Проверьте состояние ЛМ."
                    : "ЕСМ не подтвердил адрес ЛМ. Повторите проверку.";
                report.Text = message + "\r\n\r\nККТ    " + kkt.KktSerial + "   ·   ИНН " + kkt.KktInn + "\r\nВыбранный ЛМ    " + (target.Length > 0 ? target : "не выбран") +
                    (proof.ServiceDetails == null ? "" : "\r\nСлужба    " + proof.ServiceDetails) +
                    "\r\nКонтроллер gRPC    " + (proof.ExpectedController ?? "не найден") + "   ·   " + (proof.ServiceState ?? "нет данных") +
                    "\r\nЛМ в настройках контроллера    " + (proof.ControllerTarget ?? "нет данных") +
                    "\r\nКонтроллер в ЕСМ    " + (proof.EsmController ?? "не подтверждён") +
                    "\r\nЛМ в ответе ЕСМ    " + (received.Length > 0 ? received : "нет адреса") +
                    "   ·   " + (observed.IdentityMatches ? observed.LmStatus : "нет подтверждения") +
                    "\r\n\r\n" + check.CheckedAt.ToString("HH:mm:ss") + "   ·   " + proof.Note;
                if (step == 6)
                    _guidedInit.Enabled = bound && received == target && observed.IdentityMatches && observed.HasLmConfiguration &&
                        string.Equals(observed.LmStatus, "not_configured", StringComparison.OrdinalIgnoreCase);
                else
                {
                    _guidedPrimary[step].Enabled = step == 4 ? target.Length > 0 : configured;
                    _guidedPrimary[step].Text = step == 4 ? (configured ? "К привязке" : "Настроить контроллер")
                        : bound ? "К проверке" : "Привязать к ЕСМ";
                }
                _guidedActions[step].Enabled = true;
                string resultKey = kkt.KktSerial + "|" + target;
                if (finish && step == 6 && ready && bound && _shownGuidedResult != resultKey)
                {
                    _shownGuidedResult = resultKey;
                    SupportDevelopmentDialog.ShowResult(FindForm(), "ККТ " + kkt.KktSerial + " зарегистрирована.\r\nКонтроллер и привязка подтверждены. ЛМ " + target + " готов.");
                }
                if (KktSelectionChanged != null) KktSelectionChanged();
            }
            catch (Exception ex)
            {
                if (IsDisposed || revision != _guidedRevision) return;
                string error = SensitiveDataMasker.Mask(ex.Message);
                if (step != 3)
                {
                    _guidedReports[step].Text = error;
                    if (step == 6) _guidedInit.Enabled = false;
                    else _guidedPrimary[step].Enabled = false;
                    _guidedActions[step].Enabled = true;
                }
                else _guidedCatalog.ShowUnavailable(error);
                Log("Проверка ЛМ: " + error + "\r\n");
            }
        }
    }
}
