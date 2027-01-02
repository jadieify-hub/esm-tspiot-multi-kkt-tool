using System;
using System.IO;
using EsmTspiot.Shared.Models;
using EsmTspiot.Shared.Services;

namespace EsmTspiot.ServiceProvisioner
{
    internal sealed class LocalModuleMsiProvisioner
    {
        internal LocalModuleMsiProvisioningItemResult Ensure(
            LocalModuleMsiProvisioningItemRequest request,
            LocalModuleMsiProvisioningContext context)
        {
            if (context == null) throw new ArgumentNullException("context");
            try
            {
                LocalModuleMsiProvisioningContext.ValidateRequest(request);
                using (context.AcquireMutationLock())
                    return EnsureLocked(request, context);
            }
            catch (Exception exception)
            {
                return Result(
                    request,
                    LmServiceProvisioningStatus.Failed,
                    SafeMessage(exception),
                    string.Empty);
            }
        }

        internal LocalModuleMsiProvisioningItemResult Restart(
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
                        RequireCurrentManifest(request, context);
                    LocalModuleMsiObservedState observed =
                        RequireUnconflicted(request, manifest, context);
                    context.WriteStage(request, manifest.OwnershipNonce,
                        LocalModuleMsiLifecycleStage.ServicesStopping,
                        null, false);
                    if (observed.Running)
                        context.Platform.StopAndVerify(request, manifest);
                    context.WriteStage(request, manifest.OwnershipNonce,
                        LocalModuleMsiLifecycleStage.ServicesStarting,
                        null, false);
                    context.Platform.StartAndVerify(request, manifest);
                    RequireReady(request, manifest, context);
                    CompleteJournal(request, manifest, context);
                    return Result(request,
                        LmServiceProvisioningStatus.Succeeded,
                        "Локальный модуль перезапущен штатно.",
                        manifest.ManifestSha256);
                }
            }
            catch (Exception exception)
            {
                return Result(request,
                    LmServiceProvisioningStatus.RequiresAttention,
                    SafeMessage(exception),
                    string.Empty);
            }
        }

        private LocalModuleMsiProvisioningItemResult EnsureLocked(
            LocalModuleMsiProvisioningItemRequest request,
            LocalModuleMsiProvisioningContext context)
        {
            LocalModuleMsiManifest manifest = context.Manifests.Read(request.Inn);
            LocalModuleMsiLifecycleJournal pending =
                context.Journals.Read(request.Inn);
            if (pending != null &&
                pending.RollbackOwnedChanges)
            {
                Exception cleanupError;
                if (!TryRollback(request, manifest, context, pending, null,
                        out cleanupError))
                    return Result(request,
                        LmServiceProvisioningStatus.CleanupPending,
                        "Не завершена очистка предыдущей установки ЛМ (" +
                            SafeMessage(cleanupError) + ").",
                        manifest == null ? string.Empty :
                            manifest.ManifestSha256);
                manifest = null;
            }

            string ownershipNonce = manifest == null
                ? pending == null
                    ? context.NewOwnershipNonce()
                    : pending.OwnershipNonce
                : manifest.OwnershipNonce;
            bool createdThisOperation = false;
            context.WriteStage(request, ownershipNonce,
                LocalModuleMsiLifecycleStage.Observing, null, false);
            try
            {
                LocalModuleMsiObservedState observed =
                    RequireUnconflicted(request, manifest, context);
                if (manifest != null) RequireManifestMatches(request, manifest);
                bool installProduct = !observed.ProductPresent;
                if (installProduct && (!context.InstallationApproved || request.InstallIfMissing == false))
                    throw new InvalidDataException(
                        "ЛМ ЧЗ не установлен. Повторите настройку и подтвердите установку MSI.");
                if (manifest == null)
                {
                    if (observed.ProductPresent)
                    {
                        if (request.CloneOrdinal != 0 ||
                            !observed.ProductMatches)
                            throw new InvalidDataException(
                                "Установленный MSI ЛМ не принадлежит этой операции.");
                        manifest = context.Platform.AdoptPreExistingBase(
                            request, ownershipNonce);
                    }
                    else
                    {
                        manifest = context.Platform.PrepareInstall(
                            request, ownershipNonce);
                    }
                    createdThisOperation = true;
                    context.WriteStage(request, ownershipNonce,
                        LocalModuleMsiLifecycleStage.ManifestPersisting,
                        null, true);
                    context.Manifests.Write(manifest);
                    manifest = context.Manifests.Read(request.Inn);
                }
                if (installProduct)
                {
                    // При восстановлении сохраняем прежний манифест и данные:
                    // откат новой операции не должен удалять старую установку.
                    context.WriteStage(request, ownershipNonce,
                        LocalModuleMsiLifecycleStage.Installing,
                        null, createdThisOperation);
                    if (context.Platform.Install(request, manifest))
                    {
                        // После запроса перезагрузки сохраняем установленный
                        // продукт; следующая попытка не должна его откатывать.
                        context.WriteStage(request, ownershipNonce,
                            LocalModuleMsiLifecycleStage.RebootPending,
                            null, false);
                        var result = Result(request,
                            LmServiceProvisioningStatus.RequiresAttention,
                            "Локальный модуль установлен, но установщик " +
                            "Windows требует перезагрузки: часть файлов " +
                            "заменится при следующей загрузке. " +
                            "Перезагрузите кассу и повторите шаг — " +
                            "установка сохранена.",
                            manifest.ManifestSha256);
                        result.RebootRequired = true;
                        return result;
                    }
                }
                if (createdThisOperation || installProduct)
                    observed = RequireUnconflicted(request, manifest, context);

                // После отката незавершённой установки LocalSubnet мог прийти из старой описи.
                // Новый локальный экземпляр при таком повторе обслуживает только эту кассу.
                bool requireFirewall = RequiresFirewall(manifest) ||
                    (createdThisOperation && pending == null && string.IsNullOrEmpty(request.ExpectedManifestSha256) &&
                     request.RemoteAddress != LocalModuleTargetAddress.Local);
                if (observed.IsExactReady(requireFirewall))
                {
                    CompleteJournal(request, manifest, context);
                    return Result(request,
                        LmServiceProvisioningStatus.Succeeded,
                        installProduct ? "ЛМ установлен и запущен." : "Использован ранее установленный ЛМ.",
                        manifest.ManifestSha256);
                }
                RequireInstalledShape(observed);
                if (requireFirewall && !observed.FirewallPresent)
                {
                    context.WriteStage(request, ownershipNonce,
                        LocalModuleMsiLifecycleStage.FirewallEnsuring,
                        null, createdThisOperation);
                    LocalModuleFirewallRule firewall =
                        context.Platform.EnsureFirewall(request, manifest);
                    manifest.AttachFirewallRule(firewall);
                    context.Manifests.Write(manifest);
                    manifest = context.Manifests.Read(request.Inn);
                }
                if (!observed.AutomaticStart)
                {
                    context.WriteStage(request, ownershipNonce,
                        LocalModuleMsiLifecycleStage.StartModeEnsuring,
                        null, createdThisOperation);
                    // Снимок пишется до первой смены. Раньше он сохранялся
                    // после возврата из платформы: обрыв между двумя
                    // ChangeServiceConfig оставлял одну службу в AutoStart,
                    // а вернуть её было уже не по чему.
                    if (!manifest.StartModeAdjusted && observed.ServicesMatch)
                    {
                        manifest.RecordStartModeAdjustment(
                            observed.ApiStartMode,
                            observed.DatabaseStartMode);
                        context.Manifests.Write(manifest);
                        manifest = context.Manifests.Read(request.Inn);
                    }
                    context.Platform.EnsureAutomaticStart(request, manifest);
                }
                context.WriteStage(request, ownershipNonce,
                    LocalModuleMsiLifecycleStage.ServicesStarting,
                    null, createdThisOperation);
                context.Platform.StartAndVerify(request, manifest);
                RequireReady(request, manifest, context);
                CompleteJournal(request, manifest, context);
                return Result(request,
                    LmServiceProvisioningStatus.Succeeded,
                    installProduct ? "ЛМ установлен и запущен." : "Использован ранее установленный ЛМ.",
                    manifest.ManifestSha256);
            }
            catch (Exception exception)
            {
                if (createdThisOperation)
                {
                    Exception cleanupError;
                    bool cleaned = TryRollback(
                        request,
                        manifest,
                        context,
                        null,
                        exception,
                        out cleanupError);
                    return Result(request,
                        cleaned
                            ? LmServiceProvisioningStatus.Failed
                            : LmServiceProvisioningStatus.CleanupPending,
                        cleaned
                            ? SafeMessage(exception)
                            : "Ошибка установки (" + SafeMessage(exception) +
                                "); очистка будет повторена; очистка не " +
                                "прошла: " + SafeMessage(cleanupError) + ".",
                        manifest == null ? string.Empty :
                            manifest.ManifestSha256);
                }
                if (manifest == null)
                {
                    context.Journals.Delete(
                        request.Inn,
                        context.OperationId,
                        ownershipNonce);
                    return Result(request,
                        LmServiceProvisioningStatus.Failed,
                        SafeMessage(exception),
                        string.Empty);
                }
                context.WriteStage(request, ownershipNonce,
                    LocalModuleMsiLifecycleStage.CleanupPending,
                    exception, false);
                return Result(request,
                    LmServiceProvisioningStatus.RequiresAttention,
                    SafeMessage(exception),
                    manifest == null ? string.Empty :
                        manifest.ManifestSha256);
            }
        }

        private static bool TryRollback(
            LocalModuleMsiProvisioningItemRequest request,
            LocalModuleMsiManifest manifest,
            LocalModuleMsiProvisioningContext context,
            LocalModuleMsiLifecycleJournal pending,
            Exception original,
            out Exception cleanupError)
        {
            cleanupError = null;
            string nonce = manifest != null
                ? manifest.OwnershipNonce
                : pending == null ? context.NewOwnershipNonce() :
                    pending.OwnershipNonce;
            try
            {
                context.WriteStage(request, nonce,
                    LocalModuleMsiLifecycleStage.CleanupPending,
                    original,
                    true);
                if (manifest != null)
                {
                    LocalModuleMsiObservedState observed =
                        context.Platform.Observe(request, manifest);
                    if (observed.Running && !manifest.PreExisting)
                    {
                        context.WriteStage(request, nonce,
                            LocalModuleMsiLifecycleStage.ServicesStopping,
                            null, true);
                        context.Platform.StopAndVerify(request, manifest);
                    }
                    if (!string.IsNullOrEmpty(manifest.FirewallRuleName))
                    {
                        context.WriteStage(request, nonce,
                            LocalModuleMsiLifecycleStage.FirewallRemoving,
                            null, true);
                        context.Platform.RemoveFirewall(manifest);
                    }
                    if (manifest.StartModeAdjusted)
                    {
                        context.WriteStage(request, nonce,
                            LocalModuleMsiLifecycleStage.StartModeRestoring,
                            null, true);
                        context.Platform.RestoreStartMode(manifest);
                    }
                    if (manifest.CanRemove)
                    {
                        context.WriteStage(request, nonce,
                            LocalModuleMsiLifecycleStage.ProductUninstalling,
                            null, true);
                        context.Platform.Uninstall(manifest);
                    }
                    LocalModuleMsiManifest persisted =
                        context.Manifests.Read(manifest.Inn);
                    if (persisted != null)
                    {
                        context.WriteStage(request, nonce,
                            LocalModuleMsiLifecycleStage.ManifestDeleting,
                            null, true);
                        context.Manifests.Delete(
                            persisted.Inn,
                            persisted.ManifestSha256);
                    }
                }
                context.Journals.Delete(
                    request.Inn,
                    context.OperationId,
                    nonce);
                return true;
            }
            catch (Exception error)
            {
                // Причина нужна оператору: без неё «очистка будет повторена»
                // повторяется по кругу, а что мешает — не видно.
                cleanupError = error;
                context.WriteStage(request, nonce,
                    LocalModuleMsiLifecycleStage.CleanupPending,
                    error,
                    true);
                return false;
            }
        }

        internal static LocalModuleMsiManifest RequireCurrentManifest(
            LocalModuleMsiProvisioningItemRequest request,
            LocalModuleMsiProvisioningContext context)
        {
            LocalModuleMsiManifest manifest = context.Manifests.Read(request.Inn);
            if (manifest == null)
                throw new InvalidDataException(
                    "Манифест локального модуля отсутствует.");
            RequireManifestMatches(request, manifest);
            if (string.IsNullOrEmpty(request.ExpectedManifestSha256) ||
                !string.Equals(request.ExpectedManifestSha256,
                    manifest.ManifestSha256,
                    StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException(
                    "Отпечаток локального модуля изменился после подтверждения.");
            return manifest;
        }

        internal static LocalModuleMsiObservedState RequireUnconflicted(
            LocalModuleMsiProvisioningItemRequest request,
            LocalModuleMsiManifest manifest,
            LocalModuleMsiProvisioningContext context)
        {
            LocalModuleMsiObservedState observed =
                context.Platform.Observe(request, manifest);
            if (observed == null)
                throw new InvalidDataException(
                    "Инвентарь локального модуля отсутствует.");
            if (!string.IsNullOrEmpty(observed.ConflictMessage))
                throw new InvalidDataException(observed.ConflictMessage);
            return observed;
        }

        private static void RequireManifestMatches(
            LocalModuleMsiProvisioningItemRequest request,
            LocalModuleMsiManifest manifest)
        {
            LocalModuleMsiManifest.Validate(manifest);
            if (!string.Equals(manifest.Inn, request.Inn,
                    StringComparison.Ordinal) ||
                manifest.CloneOrdinal != request.CloneOrdinal ||
                manifest.ApiPort != request.ApiPort ||
                manifest.DatabasePort != request.DatabasePort)
                throw new InvalidDataException(
                    "Сохранённое назначение локального модуля не совпадает с планом.");
            LocalModuleInstallRootPolicy.ResolveInstallDirectory(
                request.InstallVolumeRoot, request.CloneOrdinal, manifest.InstallRoot);
            if (!string.IsNullOrEmpty(manifest.FirewallRuleName))
            {
                LocalModuleFirewallRule expected =
                    LocalModuleFirewallRule.Create(
                        manifest.OwnershipNonce,
                        manifest.FirewallProgramPath,
                        request.ApiPort,
                        request.RemoteAddress,
                        LocalModuleServerKey.IsServerKey(request.Inn));
                if (!string.Equals(expected.ExpectedFieldHash,
                        manifest.FirewallRuleHash,
                        StringComparison.Ordinal))
                    throw new InvalidDataException(
                        "Сохранённое правило сети не совпадает с планом.");
            }
            if (!string.IsNullOrEmpty(request.ExpectedManifestSha256) &&
                !string.Equals(request.ExpectedManifestSha256,
                    manifest.ManifestSha256,
                    StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException(
                    "Отпечаток локального модуля изменился после инвентаризации.");
        }

        private static void RequireInstalledShape(
            LocalModuleMsiObservedState observed)
        {
            // Одно сообщение на шесть разных условий заставляет гадать, что
            // именно разошлось. Называем причину по имени.
            string mismatch = null;
            if (!observed.ProductPresent)
                mismatch = "продукт не установлен";
            else if (!observed.ProductMatches)
                mismatch = "версия или код продукта не те, что в плане";
            else if (!observed.ConfigurationMatches)
                mismatch = "конфигурация ЛМ (порты или каталог) не та, что в плане";
            else if (!observed.ServicesPresent)
                mismatch = "службы ЛМ отсутствуют";
            else if (!observed.ServicesMatch)
                mismatch = "службы ЛМ настроены иначе, чем в плане";
            else if (observed.FirewallPresent && !observed.FirewallMatches)
                mismatch = "правило сети не то, что в плане";
            if (mismatch != null)
                throw new InvalidDataException(
                    "Установленный локальный модуль не совпадает с планом: " +
                    mismatch + ".");
        }

        private static bool RequiresFirewall(LocalModuleMsiManifest manifest)
        {
            return LocalModuleServerKey.IsServerKey(manifest.Inn) || !string.IsNullOrEmpty(manifest.FirewallRuleName);
        }

        private static void RequireReady(
            LocalModuleMsiProvisioningItemRequest request,
            LocalModuleMsiManifest manifest,
            LocalModuleMsiProvisioningContext context)
        {
            LocalModuleMsiObservedState ready =
                RequireUnconflicted(request, manifest, context);
            if (!ready.IsExactReady(RequiresFirewall(manifest)))
                throw new InvalidOperationException(
                    "Локальный модуль не подтвердил службы и listeners.");
        }

        private static void CompleteJournal(
            LocalModuleMsiProvisioningItemRequest request,
            LocalModuleMsiManifest manifest,
            LocalModuleMsiProvisioningContext context)
        {
            context.WriteStage(request, manifest.OwnershipNonce,
                LocalModuleMsiLifecycleStage.Ready, null, false);
            context.Journals.Delete(request.Inn,
                context.OperationId, manifest.OwnershipNonce);
        }

        internal static LocalModuleMsiProvisioningItemResult Result(
            LocalModuleMsiProvisioningItemRequest request,
            LmServiceProvisioningStatus status,
            string message,
            string manifestSha256)
        {
            return new LocalModuleMsiProvisioningItemResult
            {
                Inn = request == null ? string.Empty : request.Inn,
                CloneOrdinal = request == null ? 0 : request.CloneOrdinal,
                ApiPort = request == null ? 0 : request.ApiPort,
                Status = status,
                Message = message ?? string.Empty,
                ManifestSha256 = manifestSha256 ?? string.Empty
            };
        }

        private static string SafeMessage(Exception exception)
        {
            if (exception == null)
                return "Операция с локальным модулем завершилась ошибкой.";
            System.Collections.Generic.List<string> details =
                new System.Collections.Generic.List<string>();
            Exception current = exception;
            for (int depth = 0; current != null && depth < 8; depth++)
            {
                string message = string.IsNullOrWhiteSpace(current.Message)
                    ? current.GetType().Name
                    : current.GetType().Name + ": " + current.Message;
                System.ComponentModel.Win32Exception win32 =
                    current as System.ComponentModel.Win32Exception;
                if (win32 != null)
                    message += " (Win32 " +
                        win32.NativeErrorCode.ToString() + ")";
                details.Add(message);
                current = current.InnerException;
            }
            return string.Join(" -> ", details.ToArray());
        }

    }
}
