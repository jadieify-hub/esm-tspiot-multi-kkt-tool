using System;
using System.Collections.Generic;
using System.IO;
using EsmTspiot.Shared.Models;
using EsmTspiot.Shared.Services;

namespace EsmTspiot.ServiceProvisioner
{
    internal sealed class LocalModuleMsiRemovalWorkflow
    {
        private const string NetworkWarning =
            " Сетевой доступ не подтверждён. Проверьте и при необходимости восстановите прежнее правило для удалённых касс.";

        internal LocalModuleMsiProvisioningItemResult Remove(
            LocalModuleMsiProvisioningItemRequest request,
            LocalModuleMsiProvisioningContext context)
        {
            if (context == null) throw new ArgumentNullException("context");
            try
            {
                LocalModuleMsiProvisioningContext.ValidateRequest(request);
                using (context.AcquireMutationLock())
                {
                    LocalModuleMsiManifest manifest =
                        LocalModuleMsiProvisioner.RequireCurrentManifest(
                            request, context);
                    var item = new RemovalPlanItem { Request = request, Manifest = manifest };
                    if (manifest.CloneOrdinal == 0 && manifest.CanRemove)
                    {
                        VerifyDependentClones(request, new[] { request }, context);
                        var result = RemoveOwnedBaseWithCompensation(item, context);
                        return RestartSurvivor(item, result, context);
                    }
                    return RemoveOne(item, context);
                }
            }
            catch (Exception exception)
            {
                LmServiceProvisioningStatus status =
                    LmServiceProvisioningStatus.RemovalBlocked;
                try
                {
                    LocalModuleMsiLifecycleJournal pending =
                        context.Journals.Read(request == null
                            ? string.Empty
                            : request.Inn);
                    if (pending != null && pending.Stage ==
                            LocalModuleMsiLifecycleStage.CleanupPending)
                        status = LmServiceProvisioningStatus.CleanupPending;
                }
                catch
                {
                    status = LmServiceProvisioningStatus.RemovalBlocked;
                }
                return LocalModuleMsiProvisioner.Result(
                    request,
                    status,
                    exception.Message,
                    string.Empty);
            }
        }

        internal IList<LocalModuleMsiProvisioningItemResult> RemoveAll(
            LocalModuleMsiProvisioningContext context)
        {
            if (context == null) throw new ArgumentNullException("context");
            IList<LocalModuleMsiManifest> manifests =
                context.Manifests.ReadAll();
            List<LocalModuleMsiProvisioningItemRequest> requests =
                new List<LocalModuleMsiProvisioningItemRequest>();
            for (int index = 0; index < manifests.Count; index++)
            {
                LocalModuleMsiProvisioningItemRequest request =
                    RequestFor(manifests[index]);
                request.ExpectedManifestSha256 =
                    manifests[index].ManifestSha256;
                requests.Add(request);
            }
            return RemoveAll(requests, context);
        }

        internal IList<LocalModuleMsiProvisioningItemResult> RemoveAll(
            IList<LocalModuleMsiProvisioningItemRequest> requests,
            LocalModuleMsiProvisioningContext context)
        {
            if (requests == null) throw new ArgumentNullException("requests");
            if (context == null) throw new ArgumentNullException("context");
            LocalModuleMsiProvisioningItemResult[] results =
                new LocalModuleMsiProvisioningItemResult[requests.Count];
            using (context.AcquireMutationLock())
            {
                List<RemovalPlanItem> plan = new List<RemovalPlanItem>();
                for (int index = 0; index < requests.Count; index++)
                {
                    LocalModuleMsiProvisioningContext.ValidateRequest(
                        requests[index]);
                    plan.Add(new RemovalPlanItem
                    {
                        OriginalIndex = index,
                        Request = requests[index],
                        Manifest = LocalModuleMsiProvisioner
                            .RequireCurrentManifest(requests[index], context)
                    });
                }
                plan.Sort(delegate(RemovalPlanItem left, RemovalPlanItem right)
                {
                    return right.Manifest.CloneOrdinal.CompareTo(
                        left.Manifest.CloneOrdinal);
                });
                try
                {
                    foreach (var item in plan)
                        if (item.Manifest.CloneOrdinal == 0 && item.Manifest.CanRemove)
                            VerifyDependentClones(item.Request, requests, context);
                }
                catch (InvalidDataException ex)
                {
                    foreach (var item in plan)
                        results[item.OriginalIndex] = LocalModuleMsiProvisioner.Result(item.Request,
                            LmServiceProvisioningStatus.RemovalBlocked, ex.Message, item.Manifest.ManifestSha256);
                    return results;
                }
                StopEveryPairBeforeUninstall(plan, context);
                for (int index = 0; index < plan.Count; index++)
                {
                    RemovalPlanItem item = plan[index];
                    try
                    {
                        results[item.OriginalIndex] =
                            item.Manifest.CloneOrdinal == 0 &&
                            item.Manifest.CanRemove
                                ? RemoveOwnedBaseWithCompensation(item, context)
                                : RemoveOne(item, context);
                    }
                    catch (Exception exception)
                    {
                        results[item.OriginalIndex] =
                            LocalModuleMsiProvisioner.Result(
                                item.Request,
                                LmServiceProvisioningStatus.CleanupPending,
                                exception.Message,
                                item.Manifest.ManifestSha256);
                    }
                }
                foreach (var item in plan)
                    results[item.OriginalIndex] = RestartSurvivor(item, results[item.OriginalIndex], context);
            }
            return results;
        }

        private static void VerifyDependentClones(LocalModuleMsiProvisioningItemRequest baseRequest,
            IList<LocalModuleMsiProvisioningItemRequest> removing, LocalModuleMsiProvisioningContext context)
        {
            var selected = new HashSet<string>(StringComparer.Ordinal);
            foreach (var request in removing) selected.Add(request.Inn);
            var hashes = new List<string>();
            foreach (var clone in context.Manifests.ReadAll())
            {
                if (clone.CloneOrdinal == 0 || selected.Contains(clone.Inn)) continue;
                hashes.Add(clone.ManifestSha256);
                var observed = LocalModuleMsiProvisioner.RequireUnconflicted(RequestFor(clone), clone, context);
                if (observed.PartiallyRunning)
                    throw new InvalidDataException("Запущена только одна из служб ЛМ на порту " +
                        clone.ApiPort + ". Проверьте обе службы перед снятием базового ЛМ.");
            }
            if (hashes.Count == 0 && baseRequest.DependentClonesSha256 == null) return;
            if (!CanonicalLmPlanHasher.FixedTimeEqualsHex(baseRequest.DependentClonesSha256,
                CanonicalLmPlanHasher.ComputeDependentClones(hashes)))
                throw new InvalidDataException("Изменился список зависимых ЛМ. Обновите список и подтвердите снятие заново.");
        }

        // EPMD на машине один, и вендорский пакет гасит его при удалении.
        // Пока жив узел Erlang любого другого экземпляра ЛМ, это действие
        // не завершается, а вызов установщика прервать нечем — снятие
        // комплекта встаёт целиком. Поэтому сначала останавливаем все пары
        // и только потом запускаем удаления.
        private static void StopEveryPairBeforeUninstall(
            IList<RemovalPlanItem> plan,
            LocalModuleMsiProvisioningContext context)
        {
            // Кто работал до общей остановки, запоминается здесь: после неё
            // это уже не узнать, а уцелевший комплект надо вернуть в работу.
            for (int index = 0; index < plan.Count; index++)
            {
                RemovalPlanItem item = plan[index];
                if (!item.Manifest.CanRemove) continue;
                LocalModuleMsiObservedState observed = TryObserve(item, context);
                // Состояние не прочиталось — пару не трогаем: менять её
                // наугад нельзя, а отказ проявится на её собственном шаге.
                if (observed == null) continue;
                if (observed.Running) item.BeforeStop = observed;
                try
                {
                    context.Platform.StopAndVerify(item.Request, item.Manifest);
                }
                catch (Exception)
                {
                    // Не сумевшая остановиться пара не должна мешать
                    // остановке остальных: её отказ проявится на своём шаге.
                }
            }
        }

        // Здесь нужно фактическое состояние служб, а не пригодность всего
        // комплекта: конфликт правила сети не делает Running неизвестным.
        // Через RequireUnconflicted такой конфликт превращался то в «не
        // работала» (пара оставалась лежать), то в «работала» (намеренно
        // остановленную пару запускали) — оба ответа выдуманы.
        private static LocalModuleMsiObservedState TryObserve(
            RemovalPlanItem item,
            LocalModuleMsiProvisioningContext context)
        {
            try
            {
                return context.Platform.Observe(item.Request, item.Manifest);
            }
            catch (Exception)
            {
                return null;
            }
        }

        /// <summary>
        /// Снятие комплекта начинается с остановки всех пар. Если удаление
        /// какой-то из них не прошло, она остаётся установленной — и лежащей:
        /// касса теряет работавший ЛМ из-за чужой ошибки. Пары, пережившие
        /// снятие, возвращаются в работу.
        /// </summary>
        private static LocalModuleMsiProvisioningItemResult RestartSurvivor(
            RemovalPlanItem item, LocalModuleMsiProvisioningItemResult result,
            LocalModuleMsiProvisioningContext context)
        {
            if (item.BeforeStop == null || result.Status == LmServiceProvisioningStatus.RemovedLocalArtifactsBindingRetained)
                return result;
            var manifest = item.Manifest;
            string pair = LocalModuleMsiIdentity.ApiServiceName(manifest.CloneOrdinal) + " и " +
                LocalModuleMsiIdentity.DatabaseServiceName(manifest.CloneOrdinal) + " (порт " + manifest.ApiPort + ")";
            LocalModuleMsiObservedState state;
            try
            {
                var survivor = context.Manifests.Read(manifest.Inn);
                if (survivor == null) return result;
                if (survivor.ManifestSha256 != manifest.ManifestSha256)
                    throw new InvalidDataException("Изменилось назначение службы ЛМ.");
                state = context.Platform.Observe(item.Request, manifest);
                RequireSurvivingPair(state);
                context.WriteStage(item.Request, manifest.OwnershipNonce,
                    LocalModuleMsiLifecycleStage.CloneCompensation, null, false);
                context.Platform.StartAndVerify(item.Request, manifest);
            }
            catch (Exception exception)
            {
                return LocalModuleMsiProvisioner.Result(item.Request, LmServiceProvisioningStatus.RequiresAttention,
                    result.Message + Environment.NewLine + "Не подтверждён запуск " + pair + ". " + exception.Message +
                        (string.IsNullOrEmpty(manifest.FirewallRuleName) ? "" : NetworkWarning),
                    manifest.ManifestSha256);
            }

            try
            {
                if (!string.IsNullOrEmpty(manifest.FirewallRuleName) &&
                    (!state.FirewallPresent || !state.FirewallMatches))
                {
                    if (state.FirewallPresent || !item.BeforeStop.FirewallPresent || !item.BeforeStop.FirewallMatches)
                        throw new InvalidDataException("Прежнее правило сети не подтверждено.");
                    context.Platform.EnsureFirewall(item.Request, manifest);
                }
                result.Message += Environment.NewLine + pair + ". Уцелевший ЛМ возвращён в работу.";
            }
            catch (Exception exception)
            {
                result.Message += Environment.NewLine + pair + " запущены." + NetworkWarning + " " + exception.Message;
            }
            return result;
        }

        private static void RequireSurvivingPair(LocalModuleMsiObservedState state)
        {
            if (state == null || !state.ProductPresent || !state.ProductMatches || !state.ServicesPresent ||
                !state.ServicesMatch || !state.ConfigurationMatches)
                throw new InvalidDataException("Не подтверждены продукт, службы и настройки ЛМ.");
        }

        private LocalModuleMsiProvisioningItemResult
            RemoveOwnedBaseWithCompensation(RemovalPlanItem item, LocalModuleMsiProvisioningContext context)
        {
            var request = item.Request;
            var baseManifest = item.Manifest;
            List<CloneRestart> clones = new List<CloneRestart>();
            LocalModuleMsiProvisioningItemResult removed = null;
            Exception removalError = null;
            try
            {
                IList<LocalModuleMsiManifest> all =
                    context.Manifests.ReadAll();
                for (int index = 0; index < all.Count; index++)
                {
                    if (all[index].CloneOrdinal == 0) continue;
                    LocalModuleMsiProvisioningItemRequest cloneRequest =
                        RequestFor(all[index]);
                    LocalModuleMsiObservedState observed =
                        LocalModuleMsiProvisioner.RequireUnconflicted(
                            cloneRequest, all[index], context);
                    if (observed.PartiallyRunning)
                        throw new InvalidDataException("Запущена только одна служба ЛМ на порту " + all[index].ApiPort + ".");
                    if (!observed.Running) continue;
                    context.WriteStage(
                        cloneRequest,
                        all[index].OwnershipNonce,
                        LocalModuleMsiLifecycleStage.ServicesStopping,
                        null,
                        false);
                    clones.Add(new CloneRestart
                    {
                        Request = cloneRequest,
                        Manifest = all[index]
                    });
                    context.Platform.StopAndVerify(cloneRequest, all[index]);
                }
                removed = RemoveOne(item, context);
                context.WriteStage(request, baseManifest.OwnershipNonce,
                    LocalModuleMsiLifecycleStage.EpmdWaiting,
                    null, false);
                context.Platform.WaitForEpmdExit();
                context.Journals.Delete(
                    request.Inn,
                    context.OperationId,
                    baseManifest.OwnershipNonce);
            }
            catch (Exception exception)
            {
                removalError = exception;
            }

            var restartResults = new List<string>();
            bool restartFailed = false;
            for (int index = 0; index < clones.Count; index++)
            {
                var clone = clones[index].Manifest;
                string pair = LocalModuleMsiIdentity.ApiServiceName(clone.CloneOrdinal) + " и " +
                    LocalModuleMsiIdentity.DatabaseServiceName(clone.CloneOrdinal) + " (порт " + clone.ApiPort + ")";
                try
                {
                    // Для соседнего клона восстанавливаем только службы. Область его правила
                    // уже входит в подтверждённый отпечаток и может ограничиваться одним IP.
                    var current = context.Manifests.Read(clone.Inn);
                    if (current == null || current.ManifestSha256 != clones[index].Request.ExpectedManifestSha256)
                        throw new InvalidDataException("Изменилось назначение службы ЛМ.");
                    LocalModuleMsiManifest.Validate(current);
                    var state = LocalModuleMsiProvisioner.RequireUnconflicted(clones[index].Request, current, context);
                    RequireSurvivingPair(state);
                    context.WriteStage(
                        clones[index].Request,
                        clones[index].Manifest.OwnershipNonce,
                        LocalModuleMsiLifecycleStage.CloneCompensation,
                        null,
                        false);
                    context.Platform.StartAndVerify(
                        clones[index].Request,
                        clones[index].Manifest);
                    context.Journals.Delete(
                        clones[index].Request.Inn,
                        context.OperationId,
                        clones[index].Manifest.OwnershipNonce);
                    bool missingRule = !string.IsNullOrEmpty(current.FirewallRuleName) &&
                        (!state.FirewallPresent || !state.FirewallMatches);
                    restartFailed |= missingRule;
                    restartResults.Add(pair + " снова работают." + (missingRule ? NetworkWarning : ""));
                }
                catch (Exception exception)
                {
                    restartFailed = true;
                    restartResults.Add(pair + " — возврат не подтверждён. " + exception.Message);
                }
            }
            string details = restartResults.Count == 0 ? "" : Environment.NewLine +
                string.Join(Environment.NewLine, restartResults.ToArray());
            if (removalError != null)
                return LocalModuleMsiProvisioner.Result(
                    request,
                    LmServiceProvisioningStatus.CleanupPending,
                    removalError.Message + details,
                    baseManifest.ManifestSha256);
            if (restartFailed)
                return LocalModuleMsiProvisioner.Result(
                    request,
                    LmServiceProvisioningStatus.RequiresAttention,
                    removed.Message + details,
                    string.Empty);
            removed.Message += details;
            return removed;
        }

        private LocalModuleMsiProvisioningItemResult RemoveOne(
            RemovalPlanItem item, LocalModuleMsiProvisioningContext context)
        {
            var request = item.Request;
            var manifest = item.Manifest;
            try
            {
                LocalModuleMsiObservedState observed =
                    LocalModuleMsiProvisioner.RequireUnconflicted(
                        request, manifest, context);
                if (manifest.PreExisting && manifest.StartModeAdjusted)
                {
                    LocalModuleServiceStartModeController.VerifyRestoreMode(observed.ApiStartMode,
                        (WindowsServiceStartMode)manifest.PreviousApiStartMode);
                    LocalModuleServiceStartModeController.VerifyRestoreMode(observed.DatabaseStartMode,
                        (WindowsServiceStartMode)manifest.PreviousDatabaseStartMode);
                }
                if (!manifest.PreExisting && observed.Running)
                {
                    context.WriteStage(request, manifest.OwnershipNonce,
                        LocalModuleMsiLifecycleStage.ServicesStopping,
                        null, false);
                    item.BeforeStop = observed;
                    context.Platform.StopAndVerify(request, manifest);
                }
                if (!string.IsNullOrEmpty(manifest.FirewallRuleName))
                {
                    context.WriteStage(request, manifest.OwnershipNonce,
                        LocalModuleMsiLifecycleStage.FirewallRemoving,
                        null, false);
                    context.Platform.RemoveFirewall(manifest);
                }
                if (manifest.StartModeAdjusted)
                {
                    context.WriteStage(request, manifest.OwnershipNonce,
                        LocalModuleMsiLifecycleStage.StartModeRestoring,
                        null, false);
                    context.Platform.RestoreStartMode(manifest);
                }
                bool directoryRemoved = true;
                if (manifest.CanRemove)
                {
                    context.WriteStage(request, manifest.OwnershipNonce,
                        LocalModuleMsiLifecycleStage.ProductUninstalling,
                        null, false);
                    directoryRemoved = context.Platform.Uninstall(manifest);
                    LocalModuleMsiObservedState remaining =
                        LocalModuleMsiProvisioner.RequireUnconflicted(
                            request, manifest, context);
                    if (remaining.ProductPresent || remaining.ServicesPresent ||
                        remaining.FirewallPresent || remaining.Running)
                        throw new InvalidOperationException(
                            "После удаления MSI остались компоненты локального модуля.");
                }
                context.WriteStage(request, manifest.OwnershipNonce,
                    LocalModuleMsiLifecycleStage.ManifestDeleting,
                    null, false);
                context.Manifests.Delete(
                    manifest.Inn,
                    manifest.ManifestSha256);
                context.Journals.Delete(
                    manifest.Inn,
                    context.OperationId,
                    manifest.OwnershipNonce);
                string removed = manifest.PreExisting
                    ? manifest.StartModeAdjusted
                        ? "Назначение удалено; предустановленный базовый ЛМ " +
                            "сохранён, прежний режим запуска его служб возвращён."
                        : "Назначение удалено; предустановленный базовый ЛМ сохранён."
                    : "Созданный локальный модуль удалён; привязка ЕСМ сохранена.";
                if (!directoryRemoved)
                    removed += " Каталог клона был занят завершающимся " +
                        "процессом и будет удалён при ближайшей перезагрузке. " +
                        "До неё повторная установка ЛМ в этот каталог " +
                        "отклоняется: очередь удаления хранит абсолютные пути " +
                        "и снесла бы уже новые файлы.";
                return LocalModuleMsiProvisioner.Result(
                    request,
                    LmServiceProvisioningStatus.RemovedLocalArtifactsBindingRetained,
                    removed,
                    string.Empty);
            }
            catch (Exception exception)
            {
                context.WriteStage(request, manifest.OwnershipNonce,
                    LocalModuleMsiLifecycleStage.CleanupPending,
                    exception, false);
                throw;
            }
        }

        private static LocalModuleMsiProvisioningItemRequest RequestFor(
            LocalModuleMsiManifest manifest)
        {
            string volume = LocalModuleInstallRootPolicy.GetVolumeRoot(
                manifest.InstallRoot);
            return new LocalModuleMsiProvisioningItemRequest
            {
                Inn = manifest.Inn,
                CloneOrdinal = manifest.CloneOrdinal,
                ApiPort = manifest.ApiPort,
                DatabasePort = manifest.DatabasePort,
                InstallVolumeRoot = volume,
                RemoteAddress = "LocalSubnet",
                ExpectedManifestSha256 = manifest.ManifestSha256
            };
        }

        private sealed class CloneRestart
        {
            internal LocalModuleMsiProvisioningItemRequest Request { get; set; }
            internal LocalModuleMsiManifest Manifest { get; set; }
        }

        private sealed class RemovalPlanItem
        {
            internal int OriginalIndex { get; set; }
            internal LocalModuleMsiObservedState BeforeStop { get; set; }
            internal LocalModuleMsiProvisioningItemRequest Request { get; set; }
            internal LocalModuleMsiManifest Manifest { get; set; }
        }
    }
}
