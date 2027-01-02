using System;
using System.IO;
using System.Text;
using System.Threading;
using EsmTspiot.Shared.Services;

namespace EsmTspiot.ServiceProvisioner
{
    internal enum EsmInstanceConfigApplyState
    {
        Deferred = 1,
        AlreadyApplied = 2,
        Applied = 3
    }

    internal interface IEsmInstanceConfigManager
    {
        // Патч накладывается на текущее содержимое конфигурации ЕСМ, каким бы
        // оно ни было. ЕСМ переписывает свой файл сам при каждом перезапуске
        // экземпляра, поэтому «файл отличается от того, что мы записали» —
        // штатное состояние, а не признак чужого вмешательства.
        EsmInstanceConfigApplyState ApplyAndRestart(
            DirectControllerManifest manifest);
        bool RestoreAndRestart(DirectControllerManifest manifest, Action removeClone);
    }

    internal sealed class DeferredEsmInstanceConfigManager :
        IEsmInstanceConfigManager
    {
        internal static readonly DeferredEsmInstanceConfigManager Instance =
            new DeferredEsmInstanceConfigManager();

        private DeferredEsmInstanceConfigManager()
        {
        }

        public EsmInstanceConfigApplyState ApplyAndRestart(
            DirectControllerManifest manifest)
        {
            return EsmInstanceConfigApplyState.Deferred;
        }

        public bool RestoreAndRestart(DirectControllerManifest manifest, Action removeClone)
        {
            if (removeClone != null) removeClone();
            return false;
        }
    }

    internal sealed class EsmInstanceConfigManager : IEsmInstanceConfigManager
    {
        private const int FilePollAttempts = 20;
        private const int ServicePollAttempts = 120;
        private static readonly Encoding StrictUtf8 = new UTF8Encoding(false, true);
        private readonly string _esmRoot;
        private readonly DirectControllerManifestStore _manifests;
        private readonly IWindowsServiceApi _services;
        private readonly AtomicFileWriter _writer;
        private readonly Action _delay;

        internal EsmInstanceConfigManager(
            string esmRoot,
            DirectControllerManifestStore manifests,
            IWindowsServiceApi services,
            AtomicFileWriter writer,
            Action delay)
        {
            if (manifests == null) throw new ArgumentNullException("manifests");
            if (services == null) throw new ArgumentNullException("services");
            if (writer == null) throw new ArgumentNullException("writer");
            if (delay == null) throw new ArgumentNullException("delay");
            _esmRoot = Path.GetFullPath(esmRoot);
            _manifests = manifests;
            _services = services;
            _writer = writer;
            _delay = delay;
        }

        public EsmInstanceConfigApplyState ApplyAndRestart(
            DirectControllerManifest manifest)
        {
            if (manifest == null) throw new ArgumentNullException("manifest");
            string configPath = GetConfigPath(manifest.KktSerial);
            if (!WaitForFile(configPath))
            {
                return EsmInstanceConfigApplyState.Deferred;
            }
            byte[] original = ReadBounded(configPath);
            byte[] patched = Patch(original, manifest);
            string currentHash = Sha256(original);
            string appliedHash = Sha256(patched);
            string previousHash = manifest.EsmConfigAppliedSha256;

            // Резервная копия снимается один раз — с того состояния, которое мы
            // застали первыми. Именно её возвращает «Удалить всё созданное»,
            // поэтому при повторных применениях она не переписывается.
            string backupPath = _manifests.GetEsmConfigBackupPath(manifest.KktSerial);
            // После частичного возврата копия предыдущего цикла принадлежит оператору.
            if (File.Exists(backupPath) && string.IsNullOrEmpty(manifest.EsmConfigOriginalSha256))
                File.Move(backupPath, backupPath + "." + Guid.NewGuid().ToString("N"));
            bool createdBackup = false;
            string ownedHash = appliedHash;
            if (File.Exists(backupPath))
            {
                byte[] backup = ReadBackup(backupPath, manifest);
                // Хэш полного отката не должен включать появившиеся позднее чужие поля,
                // даже если старая версия уже приняла их при повторном применении.
                ownedHash = Sha256(Patch(backup, manifest));
                if (!string.Equals(currentHash, previousHash, StringComparison.OrdinalIgnoreCase) &&
                    !string.Equals(ownedHash, appliedHash, StringComparison.OrdinalIgnoreCase))
                    ProvisionerStepTrace.Write("ЕСМ: изменения вне маршрута ККТ " +
                        manifest.KktSerial + " сохранятся при сбросе.");
            }
            else
            {
                // Старый манифест после перерегистрации допустим только с другим
                // исходным маршрутом. Активный маршрут не заменяет утраченную копию.
                if (!string.IsNullOrEmpty(previousHash) &&
                    (string.Equals(currentHash, previousHash, StringComparison.OrdinalIgnoreCase) ||
                     currentHash == appliedHash || (manifest.Ordinal != 1 &&
                     EsmInstanceControllerConfigPatcher.UsesControllerPort(
                         StrictUtf8.GetString(original), manifest.GrpcPort, manifest.RestPort))))
                    throw new InvalidDataException("Исходная копия ЕСМ не найдена. Верните её в " + backupPath + ".");
                _writer.WriteBytes(backupPath, original);
                _manifests.ProtectOwnedFile(backupPath);
                createdBackup = true;
                manifest.EsmConfigOriginalSha256 = currentHash;
            }
            manifest.EsmConfigAppliedSha256 = ownedHash;
            manifest.UpdatedUtc = DateTime.UtcNow.ToString("o");
            _manifests.Write(manifest);
            if (string.Equals(currentHash, appliedHash, StringComparison.OrdinalIgnoreCase))
            {
                // Конфигурация уже наша, но прошлый заход мог оборваться между
                // остановкой службы и её запуском: при убитом процессе catch
                // ниже не отрабатывает, и экземпляр ЕСМ остаётся лежать — для
                // магазина это неработающая касса. Поэтому «уже применено»
                // всегда доводит службу до запущенного состояния, а её
                // отсутствие объявляет отказом так же, как остановка.
                string appliedService =
                    EsmInstanceServiceIdentity.CreateName(manifest.KktSerial);
                if (!EnsureInstanceRunning(appliedService))
                {
                    throw new InvalidDataException(
                        "Служба экземпляра ЕСМ " + appliedService +
                        " отсутствует.");
                }
                return EsmInstanceConfigApplyState.AlreadyApplied;
            }

            string serviceName =
                EsmInstanceServiceIdentity.CreateName(manifest.KktSerial);
            bool applied = false;
            try
            {
                // Служба поднимается всегда, а не «если работала до нас»:
                // прошлый заход мог оборваться между остановкой и записью,
                // и тогда wasRunning приходил ложью — касса оставалась с
                // применённой конфигурацией и лежащим ЕСМ.
                StopInstance(serviceName);
                RequireUnchanged(configPath, currentHash);
                _writer.WriteBytes(configPath, patched);
                applied = true;
                StartInstance(serviceName, true);
                return EsmInstanceConfigApplyState.Applied;
            }
            catch
            {
                if (applied && HasHash(configPath, appliedHash))
                    _writer.WriteBytes(configPath, original);
                TryStartInstance(serviceName, true);
                if (createdBackup && (!applied || HasHash(configPath, currentHash)))
                {
                    // Резервную копию создали в этом же вызове — забираем её
                    // обратно вместе с признаком владения.
                    manifest.EsmConfigOriginalSha256 = null;
                    manifest.EsmConfigAppliedSha256 = null;
                    TryDeleteBackup(backupPath);
                }
                else if (!createdBackup)
                    manifest.EsmConfigAppliedSha256 = previousHash;
                manifest.UpdatedUtc = DateTime.UtcNow.ToString("o");
                _manifests.Write(manifest);
                throw;
            }
        }

        public bool RestoreAndRestart(DirectControllerManifest manifest, Action removeClone = null)
        {
            if (manifest == null) throw new ArgumentNullException("manifest");
            string configPath = GetConfigPath(manifest.KktSerial);
            if (string.IsNullOrEmpty(manifest.EsmConfigAppliedSha256))
            {
                RemoveIfDetached(manifest, configPath, true, removeClone);
                return false;
            }
            string backupPath = _manifests.GetEsmConfigBackupPath(manifest.KktSerial);
            if (!File.Exists(configPath) || !File.Exists(backupPath))
            {
                throw new InvalidDataException(
                    "Нельзя восстановить конфигурацию ЕСМ: файл или резервная копия отсутствует. " + configPath);
            }
            byte[] current = ReadBounded(configPath);
            byte[] backup = ReadBackup(backupPath, manifest);
            string currentHash = Sha256(current);
            string serviceName =
                EsmInstanceServiceIdentity.CreateName(manifest.KktSerial);
            bool fullRestore = string.Equals(currentHash, manifest.EsmConfigAppliedSha256,
                StringComparison.OrdinalIgnoreCase) && currentHash == Sha256(Patch(backup, manifest));
            if (currentHash == Sha256(backup) || currentHash != Sha256(Patch(current, manifest)))
            {
                // Откат уже произошёл либо изменился сам маршрут. Его не затираем.
                if (!EnsureInstanceRunning(serviceName))
                    throw new InvalidDataException("Служба экземпляра ЕСМ " + serviceName + " отсутствует.");
                RemoveIfDetached(manifest, configPath, false, removeClone);
                Disown(manifest);
                return false;
            }
            byte[] restored = fullRestore ? backup : StrictUtf8.GetBytes(
                EsmInstanceControllerConfigPatcher.RestoreRoute(
                    StrictUtf8.GetString(current), StrictUtf8.GetString(backup)));
            StopInstance(serviceName);
            bool wrote = false;
            try
            {
                RequireUnchanged(configPath, currentHash);
                _writer.WriteBytes(configPath, restored);
                wrote = true;
                StartInstance(serviceName, true);
            }
            catch
            {
                if (wrote && HasHash(configPath, Sha256(restored)))
                    _writer.WriteBytes(configPath, current);
                TryStartInstance(serviceName, true);
                throw;
            }
            RemoveIfDetached(manifest, configPath, false, removeClone);
            Disown(manifest);
            if (fullRestore) TryDeleteBackup(backupPath);
            return fullRestore;
        }

        private static byte[] Patch(byte[] input, DirectControllerManifest manifest)
        {
            return StrictUtf8.GetBytes(EsmInstanceControllerConfigPatcher.Patch(
                StrictUtf8.GetString(input), manifest.GrpcPort, manifest.RestPort));
        }

        private static byte[] ReadBackup(string path, DirectControllerManifest manifest)
        {
            byte[] backup = ReadBounded(path);
            if (!string.Equals(Sha256(backup), manifest.EsmConfigOriginalSha256, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Защищённая резервная копия конфигурации ЕСМ изменилась.");
            return backup;
        }

        private static bool HasHash(string path, string expected)
        {
            try { return Sha256(ReadBounded(path)) == expected; }
            catch (IOException) { return false; }
            catch (InvalidDataException) { return false; }
            catch (UnauthorizedAccessException) { return false; }
        }

        private static void RequireUnchanged(string path, string expected)
        {
            if (!HasHash(path, expected))
                throw new InvalidDataException("Во время остановки ЕСМ файл изменился или недоступен: " + path);
        }

        private static void RemoveIfDetached(DirectControllerManifest manifest, string path,
            bool allowMissing, Action removeClone)
        {
            if (manifest.Ordinal == 1) return;
            string reason = "Контроллер сохранён. Проверьте назначение ЕСМ в " + path +
                " и порты " + manifest.GrpcPort + "/" + manifest.RestPort + ".";
            FileStream guard = null;
            try
            {
                // ЕСМ может дописать YAML уже после сигнала Running. Сохраняем
                // проверенный файл открытым без разрешения на запись и замену до Delete.
                try { guard = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read); }
                catch (FileNotFoundException) { if (!allowMissing) throw; }
                catch (DirectoryNotFoundException) { if (!allowMissing) throw; }
                if (guard != null && EsmInstanceControllerConfigPatcher.UsesControllerPort(
                    StrictUtf8.GetString(ReadBounded(path)), manifest.GrpcPort, manifest.RestPort))
                    throw new InvalidDataException(reason);
            }
            catch (Exception error)
            {
                if (guard != null) guard.Dispose();
                if (!(error is IOException || error is InvalidDataException ||
                      error is UnauthorizedAccessException || error is DecoderFallbackException)) throw;
                throw new InvalidDataException(reason, error);
            }
            using (guard)
            {
                if (removeClone != null) removeClone();
            }
        }

        private void Disown(DirectControllerManifest manifest)
        {
            manifest.EsmConfigOriginalSha256 = null;
            manifest.EsmConfigAppliedSha256 = null;
            manifest.UpdatedUtc = DateTime.UtcNow.ToString("o");
            _manifests.Write(manifest);
        }

        private string GetConfigPath(string serial)
        {
            if (serial == null || serial.Length != 14)
            {
                throw new InvalidDataException("Некорректный серийный номер ККТ.");
            }
            for (int index = 0; index < serial.Length; index++)
            {
                if (serial[index] < '0' || serial[index] > '9')
                {
                    throw new InvalidDataException("Некорректный серийный номер ККТ.");
                }
            }
            string path = Path.GetFullPath(
                Path.Combine(_esmRoot, "config_" + serial + ".yml"));
            if (!PathSafety.IsUnderRoot(path, _esmRoot) ||
                string.Equals(
                    Path.GetFileName(path),
                    "config-orchestrator.yml",
                    StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException("Некорректный путь конфигурации ЕСМ.");
            }
            return path;
        }

        private bool WaitForFile(string path)
        {
            for (int attempt = 0; attempt < FilePollAttempts; attempt++)
            {
                if (File.Exists(path)) return true;
                _delay();
            }
            return false;
        }

        private bool StopInstance(string serviceName)
        {
            ProvisionerStepTrace.Write("остановка экземпляра ЕСМ " + serviceName + " (до 30 с)");
            WindowsServiceRecord service = _services.Query(serviceName);
            if (service == null)
            {
                throw new InvalidDataException(
                    "Служба экземпляра ЕСМ " + serviceName + " отсутствует.");
            }
            bool wasRunning = service.State != WindowsServiceState.Stopped ||
                service.ProcessId != 0;
            if (!wasRunning) return false;
            _services.RequestStop(serviceName);
            for (int attempt = 0; attempt < ServicePollAttempts; attempt++)
            {
                service = _services.Query(serviceName);
                if (service != null && service.State == WindowsServiceState.Stopped &&
                    service.ProcessId == 0)
                {
                    return true;
                }
                _delay();
            }
            throw new TimeoutException(
                "Служба экземпляра ЕСМ не остановилась штатно.");
        }

        private void StartInstance(string serviceName, bool shouldRun)
        {
            if (!shouldRun) return;
            ProvisionerStepTrace.Write("запуск экземпляра ЕСМ " + serviceName + " (до 30 с)");
            _services.Start(serviceName);
            for (int attempt = 0; attempt < ServicePollAttempts; attempt++)
            {
                WindowsServiceRecord service = _services.Query(serviceName);
                if (service != null && service.State == WindowsServiceState.Running &&
                    service.ProcessId > 0)
                {
                    return;
                }
                _delay();
            }
            throw new TimeoutException(
                "Служба экземпляра ЕСМ не запустилась после изменения конфигурации.");
        }

        /// <summary>
        /// Поднимает экземпляр ЕСМ, если он не работает. Ошибку запуска не
        /// глотает: молчаливое «уже применено» поверх лежащей службы — ровно
        /// тот случай, когда программа объявляет успех при отказе.
        /// </summary>
        // Возвращает false, если службы вообще нет: для вызывающего это
        // не успех, а повод сказать оператору, что экземпляр ЕСМ отсутствует.
        private bool EnsureInstanceRunning(string serviceName)
        {
            WindowsServiceRecord service = _services.Query(serviceName);
            if (service == null) return false;
            if (service.State == WindowsServiceState.Running &&
                service.ProcessId > 0)
            {
                return true;
            }
            ProvisionerStepTrace.Write(
                "экземпляр ЕСМ " + serviceName +
                " остановлен при уже применённой конфигурации — запускаем");
            StartInstance(serviceName, true);
            return true;
        }

        private void TryStartInstance(string serviceName, bool shouldRun)
        {
            try { StartInstance(serviceName, shouldRun); }
            catch { }
        }

        private static byte[] ReadBounded(string path)
        {
            FileInfo file = new FileInfo(path);
            if (file.Length <= 0 || file.Length > 1048576)
            {
                throw new InvalidDataException(
                    "Размер конфигурации ЕСМ находится вне разрешённого диапазона.");
            }
            return File.ReadAllBytes(path);
        }

        private static string Sha256(byte[] value)
        {
            using (System.Security.Cryptography.SHA256 hash =
                System.Security.Cryptography.SHA256.Create())
            {
                byte[] bytes = hash.ComputeHash(value);
                StringBuilder result = new StringBuilder(bytes.Length * 2);
                for (int index = 0; index < bytes.Length; index++)
                {
                    result.Append(bytes[index].ToString("x2"));
                }
                return result.ToString();
            }
        }

        private static void TryDeleteBackup(string path)
        {
            try
            {
                if (!File.Exists(path)) return;
                File.SetAttributes(path, FileAttributes.Normal);
                File.Delete(path);
            }
            catch { }
        }
    }
}
