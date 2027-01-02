using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using EsmTspiot.Shared.Models;
using EsmTspiot.Shared.Services;

namespace EsmTspiot.WinForms.Shared
{
    public sealed partial class LmGatewayPage
    {
        private void RequireCurrentSelection(LmGatewayKkt kkt, string destination)
        {
            if (IsDisposed || destination != _baseUrlProvider() || !_guidedFresh() ||
                !SameRegisteredKkt(kkt, _guidedSelected()))
                throw new InvalidOperationException("Состав касс изменился. Обновите список перед продолжением.");
        }

        private async Task SaveNewGuidedModuleAsync()
        {
            var kkt = _guidedSelected();
            if (_running || _hostBusy || kkt == null || !_guidedFresh()) return;
            var destination = _baseUrlProvider();
            if (GuidedNoticeChanged != null) GuidedNoticeChanged(null);
            await RunOperationAsync(delegate(CancellationToken cancellation)
            {
                RequireCurrentSelection(kkt, destination);
                string key = KktLmStore.Key(kkt);
                SaveKktTargets(new[] { kkt }, new Dictionary<string, string> { { key, "" } }, null,
                    newModules: new HashSet<string> { key });
                if (_overviewEditTarget != null && _overviewEditTarget.KktSerial == kkt.KktSerial)
                    DisposeOverviewLmEditor();
                _guidedCatalog.MarkInstallPlanned();
                TraceDecision("Шаг 3: " + TraceKktCom(kkt) +
                    " · запланирован новый ЛМ на этом ПК до закрытия MultiKKT.");
                _statusLabel.Text = "Новый ЛМ запланирован до закрытия MultiKKT. Запустите автонастройку.";
                return Task.FromResult(0);
            }, "Сохраняем выбор ЛМ…");
        }

        private async Task ApplyGuidedAsync(int step, bool install)
        {
            var kkt = _guidedSelected();
            if (_running || _hostBusy || kkt == null || !_guidedFresh() || (step != 3 && FmuApiMode)) return;
            if (step == 3 && (install ? _guidedCatalog.DiscoveryIncomplete : !_guidedCatalog.CanUseSelectedModule)) return;
            GuidedCheck check = null;
            if (step > 3 && (!_guidedChecks.TryGetValue(kkt.KktSerial, out check) || !SameRegisteredKkt(check.Kkt, kkt))) return;
            var destination = _baseUrlProvider();
            var selected = _guidedCatalog.SelectedModule;
            int next = 0;
            ++_guidedRevision;
            TraceEnvironmentOnce();
            TraceDecision("Действие шага " + step + ": " + TraceKktCom(kkt) +
                " · " + (step == 3 ? (install ? "установить новый ЛМ" : "выбрать ЛМ " +
                    (selected == null ? string.Empty : (selected.Endpoint ?? string.Empty)))
                    : (step == 4 ? "настроить контроллер" : "привязать к ЕСМ")) + ".");
            if (GuidedNoticeChanged != null) GuidedNoticeChanged(null);
            _guidedActions[step].Enabled = _guidedCatalog.Enabled = false;
            await RunOperationAsync(async delegate(CancellationToken cancellation)
            {
                string baseUrl = ValidateAndReadBaseUrl();
                var fresh = await ReadDiagnosticKktAsync(baseUrl, kkt.KktSerial, cancellation);
                RequireCurrentSelection(kkt, destination);
                if (!SameRegisteredKkt(kkt, fresh))
                    throw new InvalidOperationException("Реквизиты кассы изменились. Обновите список ККТ.");
                var scope = new[] { kkt };
                var key = KktLmStore.Key(kkt);
                var store = KktLmStore.CreateDefault(destination);
                if (step == 3)
                {
                    string endpoint;
                    string id = null;
                    LmGatewayCredentials value;
                    if (install)
                    {
                        store.Resolve(new LmGatewayKkt[0], new Dictionary<string, string>());
                        endpoint = await InstallGuidedModuleAsync(kkt, _guidedCatalog.Entries, cancellation);
                        if (endpoint == null) throw new OperationCanceledException();
                        value = LmGatewayCredentialDefaults.Create();
                        try
                        {
                            var installed = await CheckGuidedTargetAsync(kkt, endpoint, null, value, cancellation);
                            id = installed.ApiInstanceId;
                        }
                        catch (System.IO.InvalidDataException ex)
                        {
                            throw new InvalidOperationException("ЛМ " + endpoint +
                                " установлен. Обновите список и проверьте его перед назначением. " + ex.Message);
                        }
                    }
                    else
                    {
                        endpoint = selected.Endpoint;
                        value = _guidedCatalog.GetCredentials(endpoint) ?? GetLmCredentialsForEndpoint(kkt.KktInn, endpoint);
                        var entry = await CheckGuidedTargetAsync(kkt, endpoint, selected.ApiInstanceId, value, cancellation);
                        id = entry.ApiInstanceId;
                        if (entry.IsUnconfigured)
                        {
                            TraceDecision("Проверка ЛМ для выбора: " + TraceKktCom(kkt) +
                                " · ЛМ " + endpoint + " не инициализирован (состояние " +
                                (entry.ApiState ?? string.Empty) + ", версия " + (entry.Version ?? string.Empty) + ").");
                            if (MessageBox.Show(FindForm(),
                                "ЛМ " + endpoint + " ещё не инициализирован. Выбрать его для ИНН " + kkt.KktInn +
                                " и продолжить настройку?", "Подготовка ЛМ", MessageBoxButtons.YesNo,
                                MessageBoxIcon.Question) != DialogResult.Yes)
                            {
                                TraceDecision("Отказ оператора: " + TraceKktCom(kkt) +
                                    " · неинициализированный ЛМ " + endpoint + " не выбран.");
                                throw new OperationCanceledException();
                            }
                        }
                    }
                    cancellation.ThrowIfCancellationRequested();
                    RequireCurrentSelection(kkt, destination);
                    if (_overviewEditTarget != null && _overviewEditTarget.KktSerial == kkt.KktSerial)
                        DisposeOverviewLmEditor();
                    SaveKktTargets(scope, new Dictionary<string, string> { { key, endpoint } },
                        new Dictionary<string, LmGatewayCredentials> { { key, value } },
                        new Dictionary<string, string> { { endpoint, id } });
                    _guidedChecks[kkt.KktSerial] = new GuidedCheck { Kkt = kkt, Target = endpoint };
                    TraceDecision("Шаг 3, выбор сохранён: " + TraceKktCom(kkt) +
                        " · ЛМ " + endpoint +
                        (install ? " (новый, установлен)" : " (существующий)") +
                        " · следующий шаг " + (FmuApiMode ? 6 : 4) + ".");
                    _statusLabel.Text = "ККТ " + kkt.KktSerial + " · выбран ЛМ " + endpoint;
                    next = FmuApiMode ? 6 : 4;
                    return;
                }

                string target = GuidedTarget(kkt);
                if (target.Length == 0 || target != check.Target)
                    throw new InvalidOperationException("Выбор ЛМ изменился. Повторите проверку.");
                var proof = await ReadGuidedProofAsync(kkt, cancellation);
                bool configured = ControllerMatches(proof, target);
                if (configured && (step == 4 || proof.ExpectedController == proof.EsmController))
                {
                    next = step + 1;
                    TraceDecision("Шаг " + step + " уже подтверждён: " + TraceKktCom(kkt) +
                        " · контроллер " + (proof.ExpectedController ?? string.Empty) +
                        " · ЛМ в контроллере " + (proof.ControllerTarget ?? string.Empty) +
                        " · контроллер в ЕСМ " + (proof.EsmController ?? string.Empty) +
                        " · переход на шаг " + next + ".");
                    _statusLabel.Text = "Параметры подтверждены.";
                    return;
                }
                if (step == 5 && !configured)
                    throw new InvalidOperationException("Контроллер не подтверждён. Вернитесь на шаг 4.");
                if (step == 4 && ControllerMatches(check.Proof, target) ||
                    step == 5 && check.Proof.ExpectedController == check.Proof.EsmController)
                    throw new InvalidOperationException("Состояние изменилось. Нажмите «Проверить».");
                await CheckGuidedTargetAsync(kkt, target, store.ModuleId(kkt, target),
                    GetLmCredentialsForEndpoint(kkt.KktInn, target), cancellation);
                cancellation.ThrowIfCancellationRequested();
                RequireCurrentSelection(kkt, destination);
                if (target != GuidedTarget(kkt)) throw new InvalidOperationException("Выбор ЛМ изменился.");
                var targets = new Dictionary<string, string> { { key, target } };
                var ports = CreateControllerTargetPorts(new LocalModuleMsiPlan(), targets);
                DirectControllerSetupOutcome outcome;
                if (step == 4)
                {
                    outcome = await EnsureDirectControllersFromHostAsync(scope, ports, cancellation, true, targets);
                    RefreshAppliedLmTargets();
                }
                else
                {
                    var plan = new DirectControllerOperatorInventoryReader().BuildPlan(scope, ports,
                        CreateControllerTargetAddresses(targets));
                    var assignment = plan.FindBySerial(kkt.KktSerial);
                    if (!plan.IsValid || assignment == null || !plan.IsInstalled(kkt.KktSerial) ||
                        LocalModuleTargetAddress.Key(null, assignment.GrpcPort) != proof.ExpectedController)
                        throw new InvalidOperationException("Контроллер изменился. Вернитесь на шаг 4.");
                    outcome = new DirectControllerSetupOutcome { ExpectedKktCount = 1, ReadyCount = 1 };
                    outcome.ReadyAssignments.Add(kkt.KktSerial, assignment);
                    await BindReadyDirectControllersAsync(scope, outcome, cancellation, true,
                        item => GetLmCredentialsForEndpoint(item.KktInn, target));
                }
                FinalizeDirectControllerOutcome(outcome);
                if (IsDisposed || Disposing) return;
                TraceDecision("Шаг " + step + ", итог: " + TraceKktCom(kkt) +
                    " · ожидаемый контроллер " + (proof.ExpectedController ?? string.Empty) +
                    " · ЛМ в контроллере " + (proof.ControllerTarget ?? string.Empty) +
                    " · контроллер в ЕСМ " + (proof.EsmController ?? string.Empty) +
                    " · ЛМ " + target +
                    " · готово " + outcome.ReadyCount + ", ошибок " + outcome.FailedCount +
                    ", отменено " + outcome.Cancelled + " · " +
                    (outcome.Complete ? "переход на шаг " + (step + 1) : "требуется проверка") + ".");
                if (outcome.Complete) next = step + 1;
                else _statusLabel.Text += " " + string.Join(" ", outcome.Messages);
            }, "Проверка ККТ " + kkt.KktSerial + "…");
            if (IsDisposed || destination != _baseUrlProvider()) return;
            bool stillCurrent = _guidedFresh();
            _guidedActions[step].Enabled = stillCurrent;
            _guidedCatalog.Enabled = true;
            if (step == 3 && !stillCurrent)
                _guidedCatalog.ShowUnavailable("Обновите список и выберите зарегистрированную кассу.");
            if (next != 0 && GuidedStepRequested != null) GuidedStepRequested(kkt.KktSerial, next);
            else if (GuidedNoticeChanged != null && SameRegisteredKkt(kkt, _guidedSelected()))
                GuidedNoticeChanged(_statusLabel.Text);
        }

        private async Task InitializeGuidedAsync()
        {
            var kkt = _guidedSelected();
            GuidedCheck check;
            if (kkt == null || !_guidedFresh() || _running || _hostBusy || FmuApiMode ||
                !_guidedChecks.TryGetValue(kkt.KktSerial, out check) || !SameRegisteredKkt(kkt, check.Kkt)) return;
            await InitializeSelectedLmAsync(kkt, check.Target);
            ShowGuidedOperation(kkt);
        }

        private void ShowGuidedOperation(LmGatewayKkt kkt)
        {
            GuidedCheck check;
            if (IsDisposed || !SameRegisteredKkt(kkt, _guidedSelected()) ||
                !_guidedChecks.TryGetValue(kkt.KktSerial, out check) || !SameRegisteredKkt(check.Kkt, kkt) ||
                check.Proof == null || check.Observation == null || !_guidedFresh()) return;
            PresentGuidedCheck(6, check);
            if (KktSelectionChanged != null) KktSelectionChanged();
        }
    }
}
