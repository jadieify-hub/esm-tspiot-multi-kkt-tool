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
using Button = EsmTspiot.WinForms.Shared.OperatorButton;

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
            internal bool InitPending, MarkFailed;
            internal string InitError;
            internal string InitNote, InitDetails, Mark, MarkDetails;
            internal string TraceKey;
        }

        private readonly Dictionary<string, GuidedCheck> _guidedChecks = new Dictionary<string, GuidedCheck>();
        private readonly GuidedReport[] _guidedReports = new GuidedReport[7];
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

        internal Control BuildGuidedStepPanel(int step, Func<LmGatewayKkt> selectedKkt, Func<bool> esmFresh, Action back)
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
                _guidedCatalog.ApplyRequested = install => ApplyGuidedAsync(3, install);
                _guidedCatalog.PlanRequested = SaveNewGuidedModuleAsync;
                _guidedCatalog.BackRequested = back;
                panel.Controls.Add(_guidedCatalog, 0, 0);
                return panel;
            }

            var report = _guidedReports[step] = new GuidedReport(step);
            panel.Controls.Add(report, 0, 0);
            if (step < 6)
                _guidedPrimary[step] = GuidedButton(actions, step == 4 ? "Настроить контроллер" : "Привязать к ЕСМ",
                    true, () => ApplyGuidedAsync(step, false));
            var refresh = GuidedButton(actions, "Проверить", step == 6, delegate
            {
                RefreshGuidedStep(step, selectedKkt(), esmFresh(), finish: step == 6, checkDriver: true);
                return Task.FromResult(0);
            });
            if (step == 6)
            {
                _guidedPrimary[6] = refresh;
                _guidedInit = GuidedButton(actions, "Инициализировать ЛМ", false, InitializeGuidedAsync);
                GuidedButton(actions, "Связь с ЧЗ", false, async delegate
                {
                    var kkt = selectedKkt();
                    if (kkt == null || !esmFresh() || _running || _hostBusy) return;
                    await CheckGismtForKktAsync(kkt);
                    ShowGuidedOperation(kkt);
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
            if (observation.IdentityMatches && !string.IsNullOrEmpty(observation.LmStatus) &&
                !string.Equals(observation.LmStatus, "not_configured", StringComparison.OrdinalIgnoreCase))
            {
                check.InitPending = false;
                check.InitError = null;
            }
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
            if (VerifiedRoute(check.Proof, check.Observation, check.Target)) return "Готово";
            if (configured && check.Proof.ExpectedController == check.Proof.EsmController && MatchesLm(check.Observation, check.Target))
            {
                if (string.Equals(check.Observation.LmStatus, "initialization", StringComparison.OrdinalIgnoreCase))
                    return "Инициализация";
                if (check.InitPending) return "Ждём запуска";
            }
            return "Проверить";
        }

        private void PresentGuidedCheck(int step, GuidedCheck check)
        {
            var proof = check.Proof;
            var observed = check.Observation;
            var target = check.Target ?? "";
            var received = observed.IdentityMatches ? LmCatalog.Normalize(observed.LmAddress + ":" + observed.LmPort) : "";
            bool configured = ControllerMatches(proof, target);
            bool bound = configured && proof.ExpectedController == proof.EsmController;
            bool matched = MatchesLm(observed, target);
            string status = (observed.LmStatus ?? "").Trim().ToLowerInvariant();
            bool canInit = bound && matched && status == "not_configured" && !check.InitPending;
            string controller = configured ? "Работает" : proof.ServiceState == "Работает"
                ? "Проверьте адрес ЛМ" : proof.ServiceState ?? "Не найден";
            string binding = bound ? "Подтверждена" : "Не подтверждена";
            string module = !observed.IdentityMatches ? "Не подтверждено"
                : received != target && received.Length > 0 ? "Другой адрес в ЕСМ"
                : !matched ? "Нет подтверждения от ЕСМ"
                : status == "not_configured" && check.InitPending ? "Ждём подтверждения запуска"
                : ObservedModuleState(observed);
            string title, hint;
            Color tone = OperatorTheme.Warning;
            if (target.Length == 0)
            {
                title = "Локальный модуль не выбран";
                hint = "Выберите ЛМ на шаге 3.";
            }
            else if (!configured)
            {
                title = "Проверьте контроллер";
                hint = step == 4 ? "Настройте контроллер для выбранного ЛМ." : "Вернитесь на шаг 4 и проверьте настройки контроллера.";
            }
            else if (step == 4)
            {
                title = "Контроллер настроен";
                hint = "Перейдите к привязке контроллера к ЕСМ.";
                tone = OperatorTheme.Green;
            }
            else if (!bound)
            {
                title = "Привязка не подтверждена";
                hint = step == 5 ? "Привяжите контроллер к этой кассе в ЕСМ." : "Проверьте привязку контроллера на шаге 5.";
            }
            else if (step == 5)
            {
                title = "Контроллер привязан к ЕСМ";
                hint = "Перейдите к итоговой проверке ЛМ.";
                tone = OperatorTheme.Green;
            }
            else if (received.Length > 0 && received != target)
            {
                title = "Адреса ЛМ не совпадают";
                hint = "ЕСМ сообщает " + received + ". Сверьте адрес с выбором на шаге 3.";
                tone = OperatorTheme.Error;
            }
            else if (!matched)
            {
                title = "Состояние ЛМ не подтверждено";
                hint = observed.IsAvailable && !observed.IdentityMatches
                    ? "ЕСМ вернул данные другой кассы. Проверьте выбранную ККТ."
                    : "Проверьте связь с ЕСМ и ЛМ. Причина указана в подробностях.";
            }
            else if (status == "ready")
            {
                title = "ЛМ готов к работе";
                hint = check.Mark == null ? "Для проверки тестовой марки нажмите «Связь с ЧЗ»."
                    : check.MarkFailed ? "Связь с ЧЗ не подтверждена. Откройте подробности."
                    : "Контроллер и привязка к ЕСМ проверены.";
                tone = OperatorTheme.Green;
            }
            else if (status == "initialization" || check.InitPending && status == "not_configured")
            {
                title = status == "initialization" ? "Идёт инициализация ЛМ" : "ЕСМ принял запрос инициализации";
                hint = "Статус обновится сам. Повторный запуск не нужен.";
                tone = OperatorTheme.Blue;
            }
            else if (canInit && check.InitError != null)
            {
                title = "Не удалось запустить инициализацию";
                hint = check.InitError;
                tone = OperatorTheme.Error;
            }
            else if (canInit)
            {
                title = "ЛМ ещё не инициализирован";
                hint = "Нажмите «Инициализировать ЛМ».";
            }
            else
            {
                title = status == "initialization_failed" ? "Ошибка инициализации ЛМ" : "Проверьте состояние ЛМ";
                hint = "Откройте подробности и проверьте ответ ЕСМ.";
                tone = OperatorTheme.Error;
            }
            if (step == 6)
            {
                _guidedInit.Enabled = canInit;
                if ((_guidedInit.Type == AntdUI.TTypeMini.Primary) != canInit)
                {
                    OperatorTheme.Button(_guidedInit, canInit);
                    OperatorTheme.Button(_guidedPrimary[6], !canInit);
                }
            }
            else
            {
                _guidedPrimary[step].Enabled = step == 4 ? target.Length > 0 : configured;
                _guidedPrimary[step].Text = step == 4 ? (configured ? "К привязке" : "Настроить контроллер")
                    : bound ? "К проверке" : "Привязать к ЕСМ";
            }
            var kkt = check.Kkt;
            var details = "ККТ " + kkt.KktSerial + "   ·   ИНН " + kkt.KktInn + "\r\nВыбранный ЛМ    " + (target.Length > 0 ? target : "не выбран") +
                (proof.ServiceDetails == null ? "" : "\r\nСлужба    " + proof.ServiceDetails) +
                "\r\nКонтроллер gRPC    " + (proof.ExpectedController ?? "не найден") + "   ·   " + (proof.ServiceState ?? "нет данных") +
                "\r\nЛМ в настройках контроллера    " + (proof.ControllerTarget ?? "нет данных") +
                "\r\nКонтроллер в ЕСМ    " + (proof.EsmController ?? "не подтверждён") +
                "\r\nПроверенный ЛМ    " + (received.Length > 0 ? received : "нет адреса") +
                "   ·   " + (observed.IdentityMatches ? observed.LmStatus : "нет подтверждения") +
                "\r\n" + observed.Details + "\r\n" + proof.Note + check.InitDetails + check.MarkDetails;
            string time = "Проверено в " + check.CheckedAt.ToString("HH:mm:ss");
            if (step == 6 && check.InitNote != null && (check.InitPending || status == "initialization" || check.InitError != null && canInit))
                time = check.InitNote;
            _guidedReports[step].Present(kkt.KktSerial + "|" + target, title, hint, tone, time,
                SensitiveDataMasker.Mask(details), target.Length > 0 ? target : "Не выбран",
                controller, binding, module, check.Mark ?? "Не проверялась");
            string traceKey = step + "|" + target + "|" + title + "|" + controller + "|" + binding + "|" +
                module + "|" + (proof.ExpectedController ?? "") + "|" + (proof.EsmController ?? "") + "|" +
                (proof.ControllerTarget ?? "") + "|" + (observed.LmStatus ?? "") + "|" +
                (observed.LmVersion ?? "") + "|" + (check.Mark ?? "");
            if (!string.Equals(check.TraceKey, traceKey, StringComparison.Ordinal))
            {
                check.TraceKey = traceKey;
                TraceDecision("Пошаговая проверка, шаг " + step + ": " + TraceKktCom(kkt) +
                    " · ЕСМ " + (kkt.EsmVersion ?? string.Empty) +
                    " · выбран ЛМ " + (target.Length > 0 ? target : "не выбран") +
                    " · ожидаемый контроллер " + (proof.ExpectedController ?? "не найден") +
                    " · ЛМ в контроллере " + (proof.ControllerTarget ?? "нет данных") +
                    " · контроллер в ЕСМ " + (proof.EsmController ?? "не подтверждён") +
                    " · ЛМ в ответе " + (received.Length > 0 ? received : "нет адреса") +
                    " (" + (observed.IdentityMatches ? (observed.LmStatus ?? string.Empty) : "нет подтверждения") +
                    (string.IsNullOrEmpty(observed.LmVersion) ? string.Empty : ", версия " + observed.LmVersion) + ")" +
                    " · служба " + (proof.ServiceState ?? "нет данных") +
                    " · итог: " + title +
                    (string.IsNullOrEmpty(check.Mark) ? string.Empty : " · марка: " + check.Mark) + ".");
            }
            if (step == 6) _guidedReports[step].Emphasize(module == "Готов" ? OperatorTheme.Green :
                status == "initialization" || check.InitPending ? OperatorTheme.Blue : OperatorTheme.Warning,
                check.Mark == null ? OperatorTheme.Muted : check.MarkFailed ? OperatorTheme.Error : OperatorTheme.Green);
        }

        internal async void RefreshGuidedStep(int step, LmGatewayKkt kkt, bool esmFresh, bool finish = false, bool checkDriver = false)
        {
            await ReadGuidedStepAsync(step, kkt, esmFresh, finish, checkDriver, false, CancellationToken.None);
        }

        private async Task ReadGuidedStepAsync(int step, LmGatewayKkt kkt, bool esmFresh, bool finish, bool checkDriver, bool live, CancellationToken cancellation)
        {
            int revision = ++_guidedRevision;
            if (step != 6) _shownGuidedResult = null;
            bool active = esmFresh && kkt != null && kkt.RegistrationConfirmed;
            _guidedActions[step].Enabled = active && (step == 3 || !FmuApiMode);
            if (step == 3) _guidedCatalog.Enabled = true;
            GuidedCheck previous = null;
            if (kkt != null && _guidedChecks.TryGetValue(kkt.KktSerial, out previous) &&
                !SameRegisteredKkt(previous.Kkt, kkt)) _guidedChecks.Remove(kkt.KktSerial);
            if (SuppressGuidedDiscovery) return;
            if (!active)
            {
                if (step == 3)
                {
                    _guidedCatalog.ShowUnavailable("Обновите список и выберите зарегистрированную кассу.");
                }
                else _guidedReports[step].Message("Данные кассы недоступны", "Обновите список и выберите зарегистрированную кассу.");
                return;
            }
            if (step != 3 && FmuApiMode)
            {
                string endpoint;
                try { endpoint = GuidedTarget(kkt); }
                catch (Exception ex) { endpoint = SensitiveDataMasker.Mask(ex.Message); }
                _guidedReports[step].Message("Режим FMU-API", "Проверьте ЛМ в обзоре модулей.",
                    FmuControllerNotApplicable + Environment.NewLine + endpoint);
                return;
            }
            var destination = _baseUrlProvider();
            try
            {
                string target;
                if (step == 3)
                {
                    bool planned = false;
                    try { target = GuidedTarget(kkt, out planned); }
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
                    var links = CatalogLinks().ToList();
                    var confirmed = links.FirstOrDefault(link => link.IsConfirmed && link.KktSerial == kkt.KktSerial);
                    _guidedCatalog.SetContext(kkt.KktInn, target, links,
                        destination + "|" + kkt.KktSerial + "|" + kkt.KktInn + "|" + kkt.FnSerial,
                        DescribeAppliedLmTarget(kkt.KktSerial), confirmed == null ? null : confirmed.Endpoint, planned);
                    await _guidedCatalog.RefreshAsync();
                    return;
                }
                if (!live)
                {
                    _guidedActions[step].Enabled = false;
                    _guidedReports[step].Message("Проверяем настройки…", "ККТ " + kkt.KktSerial);
                }
                target = GuidedTarget(kkt);
                var proof = await ReadGuidedProofAsync(kkt, cancellation, checkDriver: checkDriver);
                var observed = await ReadDisplayedModuleAsync(destination, kkt, target, cancellation, proof);
                cancellation.ThrowIfCancellationRequested();
                if (IsDisposed || revision != _guidedRevision || destination != _baseUrlProvider() ||
                    !SameRegisteredKkt(kkt, _guidedSelected()) || !_guidedFresh() || _running || _hostBusy) return;
                var check = previous != null && SameRegisteredKkt(previous.Kkt, kkt) && previous.Target == target
                    ? previous : new GuidedCheck { Kkt = kkt, Target = target };
                if (checkDriver && check.InitPending && MatchesLm(observed, target))
                    check.InitPending = false;
                check.RecoveryStep = 0;
                if (previous != null && (previous.Target != target || previous.Proof != null &&
                    (proof == null || previous.Proof.EsmController != proof.EsmController ||
                    previous.Proof.ControllerTarget != proof.ControllerTarget ||
                    previous.Proof.ExpectedController != proof.ExpectedController))) InvalidateMark(kkt.KktSerial);
                check.Proof = proof;
                _guidedChecks[kkt.KktSerial] = check;
                RecordGuidedCheck(kkt, observed);
                RecordLmState(kkt, observed, target);
                PresentGuidedCheck(step, check);
                _guidedActions[step].Enabled = true;
                string resultKey = kkt.KktSerial + "|" + target;
                if (finish && step == 6 && VerifiedRoute(proof, observed, target) && _shownGuidedResult != resultKey)
                {
                    _shownGuidedResult = resultKey;
                    SupportDevelopmentDialog.ShowResult(FindForm(), "ККТ " + kkt.KktSerial + " зарегистрирована.\r\nКонтроллер и привязка подтверждены. ЛМ " + target + " готов.");
                }
                if (KktSelectionChanged != null) KktSelectionChanged();
            }
            catch (Exception ex)
            {
                if (IsDisposed || revision != _guidedRevision || cancellation.IsCancellationRequested) return;
                string error = SensitiveDataMasker.Mask(ex.Message);
                if (step != 3)
                {
                    _guidedReports[step].Message("Не удалось проверить кассу", "Проверьте подключение и повторите проверку.", error);
                    if (step == 6) _guidedInit.Enabled = false;
                    else _guidedPrimary[step].Enabled = false;
                    _guidedActions[step].Enabled = true;
                }
                else _guidedCatalog.ShowUnavailable(error);
                TraceDecision("Пошаговая проверка, шаг " + step + ": " + TraceKktCom(kkt) +
                    " · ошибка: " + error);
                Log("Проверка ЛМ: " + error + "\r\n");
            }
        }
    }
}
