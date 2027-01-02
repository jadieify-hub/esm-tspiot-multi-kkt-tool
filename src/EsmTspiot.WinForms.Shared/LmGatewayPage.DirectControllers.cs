using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using EsmTspiot.Shared.Logging;
using EsmTspiot.Shared.Models;
using EsmTspiot.Shared.Services;

namespace EsmTspiot.WinForms.Shared
{
    internal sealed class DirectControllerSetupOutcome
    {
        internal DirectControllerSetupOutcome()
        {
            Messages = new List<string>();
            ReadyAssignments = new Dictionary<string, DirectControllerAssignment>(
                StringComparer.Ordinal);
            FailedSerials = new List<string>();
            BindingStates = new Dictionary<string, LmGatewayBindingStatus>(StringComparer.Ordinal);
        }

        internal bool Complete { get; set; }
        internal bool Cancelled { get; set; }
        internal int ReadyCount { get; set; }
        internal int WarningCount { get; set; }
        internal int FailedCount { get; set; }
        internal IList<string> Messages { get; private set; }
        internal IDictionary<string, DirectControllerAssignment>
            ReadyAssignments { get; private set; }
        internal int ExpectedKktCount { get; set; }
        internal IList<string> FailedSerials { get; private set; }
        internal IDictionary<string, LmGatewayBindingStatus> BindingStates { get; private set; }

        internal string FormatSummary()
        {
            return "Контроллеры готовы: " + ReadyCount.ToString() +
                "; предупреждения: " + WarningCount.ToString() +
                "; ошибки: " + FailedCount.ToString() + ".";
        }
    }

    public sealed partial class LmGatewayPage
    {
        internal async Task<DirectControllerSetupOutcome>
            RunDirectControllerSetupFromHostAsync(
                IList<LmGatewayKkt> registeredKkts,
                CancellationToken cancellation)
        {
            DirectControllerSetupOutcome outcome =
                await EnsureDirectControllersFromHostAsync(
                    registeredKkts,
                    null,
                    cancellation).ConfigureAwait(true);
            await BindReadyDirectControllersAsync(
                registeredKkts,
                outcome,
                cancellation).ConfigureAwait(true);
            FinalizeDirectControllerOutcome(outcome);
            return outcome;
        }

        internal async Task<DirectControllerSetupOutcome>
            EnsureDirectControllersFromHostAsync(
                IList<LmGatewayKkt> registeredKkts,
                IDictionary<string, int> targetLmPortsByInn,
                CancellationToken cancellation, bool confirmManualScope = false,
                IDictionary<string, string> targetLmEndpoints = null)
        {
            DirectControllerSetupOutcome outcome =
                new DirectControllerSetupOutcome();
            if (registeredKkts == null || registeredKkts.Count == 0)
            {
                outcome.FailedCount = 1;
                outcome.Messages.Add(
                    "Нет зарегистрированных ККТ для настройки контроллеров.");
                return outcome;
            }
            outcome.ExpectedKktCount = registeredKkts.Count;

            _statusLabel.Text = "Подготовка плана прямых контроллеров ЛМ ЧЗ...";
            DirectControllerPlan plan =
                new DirectControllerOperatorInventoryReader().BuildPlan(
                    registeredKkts,
                    targetLmPortsByInn,
                    targetLmPortsByInn == null
                        ? null
                        : CreateControllerTargetAddresses(targetLmEndpoints));
            if (!plan.IsValid)
            {
                outcome.FailedCount = plan.ValidationMessages.Count;
                TraceDecision("Контроллеры: отказ — план не построен (" +
                    plan.ValidationMessages.Count + " сообщений): " +
                    SensitiveDataMasker.Mask(plan.ValidationMessages.Count == 0 ? string.Empty : plan.ValidationMessages[0]));
                for (int index = 0; index < plan.ValidationMessages.Count; index++)
                {
                    outcome.Messages.Add(plan.ValidationMessages[index]);
                    Log("Контроллеры: " +
                        SensitiveDataMasker.Mask(plan.ValidationMessages[index]) +
                        "\r\n");
                }
                return outcome;
            }

            TraceEnvironmentOnce();
            TraceDecision("Контроллеры: старт; целей " + plan.Assignments.Count +
                " · подтверждение вручную=" + confirmManualScope + ".");
            if (confirmManualScope)
                ConfirmManualControllerScope("Настройка контроллеров", plan.Assignments);
            List<DirectControllerProvisioningItemRequest> requests =
                new List<DirectControllerProvisioningItemRequest>();
            for (int index = 0; index < plan.Assignments.Count; index++)
            {
                DirectControllerAssignment assignment = plan.Assignments[index];
                requests.Add(new DirectControllerProvisioningItemRequest
                {
                    KktSerial = assignment.KktSerial,
                    Inn = assignment.KktInn,
                    Ordinal = assignment.Ordinal,
                    TargetLocalModulePort = assignment.TargetLocalModulePort,
                    TargetLocalModuleAddress = string.IsNullOrEmpty(
                            assignment.TargetLocalModuleAddress)
                        ? null
                        : assignment.TargetLocalModuleAddress
                });
                Log(
                    "ККТ " + assignment.KktSerial +
                    ": контроллер " + assignment.ServiceName +
                    ", gRPC " + assignment.GrpcPort.ToString() +
                    ", REST " + assignment.RestPort.ToString() +
                    ", ЛМ " + LocalModuleTargetAddress.Key(
                        assignment.TargetLocalModuleAddress,
                        assignment.TargetLocalModulePort) + ".\r\n");
            }

            _statusLabel.Text =
                "Создание независимых служб контроллеров; " +
                ElevationHint() + "...";
            LmServiceProvisioningBatchResult provisioned =
                await WithHeartbeatAsync(
                    "Контроллеры",
                    _serviceProvisioner.EnsureDirectControllersAsync(
                        requests,
                        Guid.NewGuid().ToString("N"),
                        cancellation)).ConfigureAwait(true);
            for (int index = 0; index < provisioned.Items.Count; index++)
            {
                LmServiceProvisioningItemResult item = provisioned.Items[index];
                Log(item.FormatLogLine() + "\r\n");
                DirectControllerAssignment assignment =
                    plan.FindBySerial(item.KktSerial);
                if (item.Status == LmServiceProvisioningStatus.Succeeded &&
                    assignment != null)
                {
                    outcome.ReadyAssignments[item.KktSerial] = assignment;
                    outcome.ReadyCount++;
                    TraceDecision("Контроллер: готов; ККТ " + item.KktSerial +
                        " · ИНН " + (assignment.KktInn ?? string.Empty) +
                        " · служба " + (assignment.ServiceName ?? string.Empty) +
                        " · gRPC " + assignment.GrpcPort +
                        " → ЛМ " + LocalModuleTargetAddress.Key(
                            assignment.TargetLocalModuleAddress, assignment.TargetLocalModulePort) +
                        " · " + SensitiveDataMasker.Mask(item.Message ?? string.Empty));
                }
                else if (item.Status == LmServiceProvisioningStatus.Cancelled)
                {
                    outcome.Cancelled = true;
                    outcome.WarningCount++;
                    TraceDecision("Контроллер: отменён; ККТ " + item.KktSerial +
                        " · " + SensitiveDataMasker.Mask(item.Message ?? string.Empty));
                }
                else
                {
                    outcome.FailedCount++;
                    outcome.FailedSerials.Add(item.KktSerial);
                    outcome.Messages.Add(item.FormatLogLine());
                    TraceDecision("Контроллер: отказ; ККТ " + item.KktSerial +
                        " · " + (assignment == null ? string.Empty : "служба " +
                            (assignment.ServiceName ?? string.Empty) + " gRPC " + assignment.GrpcPort +
                            " → ЛМ " + LocalModuleTargetAddress.Key(
                                assignment.TargetLocalModuleAddress, assignment.TargetLocalModulePort) + " · ") +
                        "статус " + item.Status + " · " + SensitiveDataMasker.Mask(item.Message ?? string.Empty));
                }
            }

            return outcome;
        }

        internal async Task BindReadyDirectControllersAsync(
            IList<LmGatewayKkt> registeredKkts,
            DirectControllerSetupOutcome outcome,
            CancellationToken cancellation, bool confirmManualScope = false,
            Func<LmGatewayKkt, LmGatewayCredentials> credentialsForTarget = null)
        {
            if (outcome == null) throw new ArgumentNullException("outcome");
            if (registeredKkts == null) throw new ArgumentNullException(
                "registeredKkts");
            if (outcome.ReadyAssignments.Count == 0 || cancellation.IsCancellationRequested)
            {
                TraceDecision("Привязка к ЕСМ: пропущена; готовых контроллеров " +
                    outcome.ReadyAssignments.Count + ", отмена=" + cancellation.IsCancellationRequested + ".");
            }
            if (outcome.ReadyAssignments.Count > 0 &&
                !cancellation.IsCancellationRequested)
            {
                _statusLabel.Text = "Привязка экземпляров ЕСМ к контроллерам...";
                LmGatewayDiscovery discovery = new LmGatewayDiscovery();
                List<LmGatewayBindingInput> inputs =
                    new List<LmGatewayBindingInput>();
                for (int index = 0; index < registeredKkts.Count; index++)
                {
                    LmGatewayKkt kkt = registeredKkts[index];
                    DirectControllerAssignment assignment;
                    if (kkt == null || !outcome.ReadyAssignments.TryGetValue(
                            kkt.KktSerial,
                            out assignment))
                    {
                        continue;
                    }
                    discovery.Items.Add(kkt);
                    inputs.Add(DirectControllerBindingInputFactory.Create(
                        kkt,
                        assignment));
                }
                LmGatewayBindingPlan bindingPlan =
                    LmGatewayBindingPlanner.Build(discovery, inputs);
                for (int index = 0; index < bindingPlan.Items.Count; index++)
                {
                    LmGatewayBindingItem traceItem = bindingPlan.Items[index];
                    if (traceItem == null) continue;
                    TraceDecision("Привязка ЕСМ: план; " + TraceKktCom(traceItem.Kkt) +
                        " · контроллер " + (traceItem.Input == null ? string.Empty :
                            (traceItem.Input.ControllerAddress ?? string.Empty) + ":" +
                            (traceItem.Input.ControllerGrpcPort ?? string.Empty)) +
                        " → ЛМ " + (traceItem.Input == null ? string.Empty :
                            (traceItem.Input.ExpectedLmAddress ?? string.Empty) + ":" +
                            (traceItem.Input.ExpectedLmPort ?? string.Empty)) +
                        " · план " + (traceItem.IsValid ? "корректен" : "некорректен") + ".");
                }
                string bindingUrl = confirmManualScope ? ValidateAndReadBaseUrl() : _baseUrlProvider();
                if (confirmManualScope)
                {
                    var targets = new List<DirectControllerAssignment>();
                    foreach (LmGatewayBindingItem item in bindingPlan.Items)
                        if (item.IsValid) targets.Add(outcome.ReadyAssignments[item.Kkt.KktSerial]);
                    ConfirmManualControllerScope("Привязка к ЕСМ", targets);
                    foreach (LmGatewayBindingItem item in bindingPlan.Items)
                    {
                        if (!item.IsValid) continue;
                        LmGatewayKkt fresh = await ReadDiagnosticKktAsync(bindingUrl, item.Kkt.KktSerial, cancellation);
                        if (IsDisposed || Disposing) throw new OperationCanceledException();
                        if (!SameRegisteredKkt(item.Kkt, fresh))
                            throw new InvalidOperationException("Данные ККТ " + item.Kkt.KktSerial +
                                " изменились. Обновите список перед привязкой.");
                    }
                }
                _session.MergeDiscovery(discovery);
                LmGatewayBindingOutcome binding =
                    await _bindingWorkflow.ExecuteAsync(
                        bindingUrl,
                        bindingPlan,
                        delegate(string serial)
                        {
                            for (int kktIndex = 0; kktIndex < registeredKkts.Count; kktIndex++)
                                if (registeredKkts[kktIndex].KktSerial == serial)
                                {
                                    LmGatewayKkt kkt = registeredKkts[kktIndex];
                                    return credentialsForTarget == null ? GetLmCredentials(kkt, bindingUrl)
                                        : credentialsForTarget(kkt);
                                }
                            throw new InvalidOperationException("Для привязки не найден ИНН выбранной ККТ.");
                        },
                        delegate(LmGatewayBindingProgress progress)
                        {
                            if (progress == null) return;
                            PostToUi(delegate
                            {
                                Log("ККТ " + progress.KktSerial + ": " + progress.Stage + "; " +
                                    SensitiveDataMasker.Mask(progress.Message) + "\r\n");
                                Log(DescribeFailedExchange(progress.Response));
                                if (!string.IsNullOrWhiteSpace(progress.Diagnostics))
                                    Log(progress.Diagnostics + Environment.NewLine);
                            });
                        },
                        cancellation).ConfigureAwait(true);
                _session.ApplyOutcome(binding);
                for (int index = 0; index < binding.Results.Count; index++)
                {
                    LmGatewayBindingResult result = binding.Results[index];
                    outcome.BindingStates[result.KktSerial] = result.Status;
                    bool accepted = result.Status ==
                            LmGatewayBindingStatus.BindingAccepted ||
                        result.Status == LmGatewayBindingStatus.BindingVerified ||
                        result.Status == LmGatewayBindingStatus.BindingObserved;
                    bool lmNotReady =
                        DirectControllerSetupPolicy.IsDeferredLocalModuleWarning(
                            result.Details);
                    TraceDecision("Привязка ЕСМ: итог; ККТ " + (result.KktSerial ?? string.Empty) +
                        " · ИНН " + (result.KktInn ?? string.Empty) +
                        " · статус " + result.Status +
                        " · " + SensitiveDataMasker.Mask(result.Details));
                    if (accepted)
                    {
                        continue;
                    }
                    outcome.FailedCount++;
                    if (!outcome.FailedSerials.Contains(result.KktSerial)) outcome.FailedSerials.Add(result.KktSerial);
                    if (lmNotReady)
                    {
                        outcome.Messages.Add(
                            "ККТ " + result.KktSerial +
                            ": контроллер настроен, но ЕСМ отклонил привязку " +
                            "(2025/2055). После запуска ЛМ повторите привязку к ЕСМ.");
                        continue;
                    }
                    outcome.Messages.Add(
                        "ККТ " + result.KktSerial +
                        ": привязка ЕСМ требует проверки: " +
                        SensitiveDataMasker.Mask(result.Details));
                }
                outcome.Cancelled |= binding.Cancelled;
            }
        }

        private void FinalizeDirectControllerOutcome(
            DirectControllerSetupOutcome outcome)
        {
            outcome.Complete = DirectControllerSetupPolicy.IsComplete(
                outcome.ExpectedKktCount,
                outcome.ReadyCount,
                outcome.FailedCount,
                outcome.Cancelled);
            if (IsDisposed || Disposing) return;
            _statusLabel.Text = outcome.FormatSummary();
            Log("=== Результат настройки контроллеров ===\r\n" +
                outcome.FormatSummary() + "\r\n");
            for (int index = 0; index < outcome.Messages.Count; index++)
            {
                Log(SensitiveDataMasker.Mask(outcome.Messages[index]) + "\r\n");
            }
        }
    }
}
