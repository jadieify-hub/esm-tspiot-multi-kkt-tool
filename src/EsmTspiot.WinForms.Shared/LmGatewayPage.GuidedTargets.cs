using System;
using System.Collections.Generic;
using System.IO;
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
        private IEnumerable<LmCatalogReference> CatalogLinks()
        {
            var choices = ReadRemoteLocalModules();
            foreach (var kkt in CopyRegisteredSessionKkts())
            {
                string saved;
                if (choices.TryGetValue(KktLmStore.Key(kkt), out saved) && !string.IsNullOrEmpty(saved))
                    yield return new LmCatalogReference { Endpoint = saved, Inn = kkt.KktInn, KktSerial = kkt.KktSerial };
                GuidedCheck check;
                if (_guidedChecks.TryGetValue(kkt.KktSerial, out check) && SameRegisteredKkt(check.Kkt, kkt) &&
                    VerifiedRoute(check.Proof, check.Observation, check.Target))
                    yield return new LmCatalogReference { Endpoint = check.Target, KktSerial = kkt.KktSerial,
                        Inn = kkt.KktInn, IsConfirmed = true };
                LmGatewayTarget applied;
                if (_appliedLmTargets.TryGetValue(kkt.KktSerial, out applied))
                    yield return new LmCatalogReference { Endpoint = LocalModuleTargetAddress.Key(applied.Address, applied.Port),
                        Inn = kkt.KktInn, KktSerial = kkt.KktSerial };
            }
        }

        private string GuidedTarget(LmGatewayKkt kkt)
        {
            bool planned;
            return GuidedTarget(kkt, out planned);
        }

        private string GuidedTarget(LmGatewayKkt kkt, out bool planned)
        {
            string target;
            var newModules = new HashSet<string>();
            var targets = ReadKktTargets(new[] { kkt }, newModules: newModules);
            planned = newModules.Count > 0;
            if (planned) return string.Empty;
            if (targets.TryGetValue(KktLmStore.Key(kkt), out target) && !string.IsNullOrEmpty(target))
                return LmCatalog.Normalize(target);
            LmGatewayTarget applied;
            return _appliedLmTargets.TryGetValue(kkt.KktSerial, out applied)
                ? LmCatalog.Normalize(LocalModuleTargetAddress.Key(applied.Address, applied.Port)) : "";
        }

        internal static void RequireGuidedTarget(LmGatewayKkt kkt, LmCatalogEntry entry, string expectedId)
        {
            if (entry == null || !entry.IsAvailable)
            {
                TraceDecision("Отказ ЛМ: " + TraceKktBasic(kkt) + " · ЛМ " +
                    (entry == null ? "нет ответа" : (entry.Endpoint ?? string.Empty) +
                    " недоступен" + (string.IsNullOrEmpty(entry.CheckIssue) ? string.Empty : " (" + entry.CheckIssue + ")")) +
                    (string.IsNullOrEmpty(expectedId) ? string.Empty : ", ожидался экземпляр " + expectedId) + ".");
                throw new InvalidDataException("ЛМ недоступен. Проверьте адрес, службу и реквизиты на шаге 3.");
            }
            if (!string.IsNullOrEmpty(expectedId) && entry.ApiInstanceId != expectedId)
            {
                TraceDecision("Отказ ЛМ: " + TraceKktBasic(kkt) + " · ЛМ " + (entry.Endpoint ?? string.Empty) +
                    " · экземпляр " + (entry.ApiInstanceId ?? string.Empty) + " не совпал с ожидаемым " + expectedId + ".");
                throw new InvalidDataException("Не подтверждён прежний экземпляр ЛМ. Выберите модуль заново на шаге 3.");
            }
            if (!string.IsNullOrEmpty(entry.Inn) && entry.Inn != kkt.KktInn)
            {
                TraceDecision("Отказ ЛМ: " + TraceKktBasic(kkt) + " · конфликт ИНН: " +
                    (entry.Endpoint ?? string.Empty) + " сообщает " + entry.Inn + ".");
                throw new InvalidDataException("Конфликт ИНН. ЛМ сообщает " + entry.Inn + ", у кассы " + kkt.KktInn +
                    ". Инициализация остановлена.");
            }
            bool initializationForKkt = string.Equals(entry.ApiState, "initialization", StringComparison.OrdinalIgnoreCase) &&
                string.Equals(entry.Inn, kkt.KktInn, StringComparison.Ordinal);
            bool unconfiguredForKkt = string.Equals(entry.ApiState, "not_configured", StringComparison.OrdinalIgnoreCase) &&
                (string.Equals(entry.Inn, kkt.KktInn, StringComparison.Ordinal) ||
                 string.IsNullOrEmpty(entry.Inn) &&
                    (string.IsNullOrEmpty(entry.InventoryInn) ||
                     string.Equals(entry.InventoryInn, kkt.KktInn, StringComparison.Ordinal)));
            if (!entry.CanUseFor(kkt.KktInn) && !entry.IsUnconfigured &&
                !initializationForKkt && !unconfiguredForKkt)
            {
                TraceDecision("Отказ ЛМ: " + TraceKktBasic(kkt) + " · " + TraceCatalogEntry(entry) +
                    " не готов или ИНН не совпадает.");
                throw new InvalidDataException("ЛМ не готов или ИНН не совпадает. Проверьте модуль на шаге 3.");
            }
            if ((entry.IsUnconfigured || string.Equals(entry.ApiState, "not_configured", StringComparison.OrdinalIgnoreCase)) &&
                LmCatalog.IsRealInn(entry.InventoryInn) && entry.InventoryInn != kkt.KktInn)
            {
                TraceDecision("Отказ ЛМ: " + TraceKktBasic(kkt) + " · " + TraceCatalogEntry(entry) +
                    " выделен другому ИНН.");
                throw new InvalidDataException("Неинициализированный ЛМ выделен другому ИНН.");
            }
        }

        private async Task<LmCatalogEntry> CheckGuidedTargetAsync(LmGatewayKkt kkt, string endpoint,
            string expectedId, LmGatewayCredentials credentials, CancellationToken cancellation)
        {
            var entry = await ReadDirectModuleAsync(kkt, endpoint, credentials, cancellation);
            RequireGuidedTarget(kkt, entry, expectedId);
            return entry;
        }

        internal Func<LmGatewayKkt, string, LmGatewayCredentials, CancellationToken, Task<LmCatalogEntry>>
            DirectModuleReader { get; set; }

        private Task<LmCatalogEntry> ReadDirectModuleAsync(LmGatewayKkt kkt, string endpoint,
            LmGatewayCredentials credentials, CancellationToken cancellation)
        {
            if (DirectModuleReader != null)
                return DirectModuleReader(kkt, endpoint, credentials, cancellation);
            return ReadDirectModuleCoreAsync(kkt, endpoint, credentials, cancellation);
        }

        private static async Task<LmCatalogEntry> ReadDirectModuleCoreAsync(LmGatewayKkt kkt, string endpoint,
            LmGatewayCredentials credentials, CancellationToken cancellation)
        {
            var link = new LmCatalogReference { Endpoint = endpoint, KktSerial = kkt.KktSerial, Inn = kkt.KktInn };
            var result = await new LmCatalogDiscovery().DiscoverAsync(new[] { link },
                address => address == endpoint ? credentials : null, cancellation, onlyEndpoint: endpoint);
            return result.Entries.FirstOrDefault(e => e.Endpoint == endpoint);
        }

        // /api/v2/info can report the base LM (5995) for every KKT. Never use its
        // address or state in place of the bound controller and the module's own API.
        internal static LmGatewayReadbackObservation BoundModuleState(LmGatewayKkt kkt, string target,
            GuidedControllerProof proof, LmGatewayReadbackObservation esm, LmCatalogEntry module, string expectedId)
        {
            if (!esm.IsAvailable || !esm.IdentityMatches)
                throw new InvalidDataException("ЕСМ не подтвердил ККТ " + kkt.KktSerial + " и её ИНН. " + esm.Details);
            if (!ControllerMatches(proof, target) || proof.ExpectedController != proof.EsmController)
                throw new InvalidDataException("ККТ " + kkt.KktSerial + " · не подтверждена привязка контроллера к ЛМ " + target + ".");
            if (module == null || module.Endpoint != target)
                throw new InvalidDataException("Нет ответа от ЛМ " + target + ".");
            RequireGuidedTarget(kkt, module, expectedId);
            string host;
            int port;
            if (!LocalModuleTargetAddress.TryParseEndpoint(target, out host, out port))
                throw new InvalidDataException("Некорректный адрес ЛМ.");
            return new LmGatewayReadbackObservation
            {
                KktSerial = kkt.KktSerial, KktInn = kkt.KktInn, InstanceId = kkt.InstanceId,
                IsAvailable = true, IdentityMatches = true, HasLmConfiguration = true, EndpointMatches = true,
                LmAddress = LocalModuleTargetAddress.Describe(host), LmPort = port.ToString(),
                LmStatus = module.ApiState, LmVersion = module.Version, InfoResponseBody = esm.InfoResponseBody,
                Details = "Контроллер " + proof.ExpectedController + " → ЛМ " + target + " · " +
                    LmCatalogControl.State(module) + ".\r\nОтвет ЕСМ /api/v2/info: " + esm.Details
            };
        }

        private async Task<LmGatewayReadbackObservation> ReadBoundModuleAsync(string url, LmGatewayKkt kkt,
            string target, CancellationToken cancellation, GuidedControllerProof proof = null,
            LmGatewayReadbackObservation esm = null, AutomaticTargetWaitState automatic = null)
        {
            esm = esm ?? await _readbackWorkflow.ReadStatusAsync(url, kkt, null, cancellation);
            if (!esm.IsAvailable) return esm;
            proof = proof ?? await ReadGuidedProofAsync(kkt, cancellation, checkDriver: false, identity: esm);
            if (string.IsNullOrEmpty(target)) target = LmCatalog.Normalize(proof.ControllerTarget);
            if (!string.IsNullOrEmpty(proof.ControllerTarget) && LmCatalog.Normalize(proof.ControllerTarget) != target)
            {
                TraceDecision("Отказ маршрута: " + TraceKktCom(kkt) +
                    " · контроллер " + (proof.ExpectedController ?? "не найден") +
                    " направлен на " + proof.ControllerTarget + ", ожидается " + target + ".");
                throw new InvalidDataException("ККТ " + kkt.KktSerial + " · контроллер направлен на " +
                    proof.ControllerTarget + ", ожидается " + target + ".");
            }
            RequireBoundRouteIdentity(kkt, target, esm, proof);
            var module = await ReadDirectModuleAsync(kkt, target, GetLmCredentialsForEndpoint(kkt.KktInn, target), cancellation);
            if (module == null || !module.IsAvailable)
            {
                TraceDecision("ЛМ недоступен: " + TraceKktCom(kkt) + " · контроллер " +
                    (proof.ExpectedController ?? "не найден") + " → ЛМ " + target +
                    (module == null ? string.Empty : " · причина: " + (module.CheckIssue ?? string.Empty)) + ".");
                return new LmGatewayReadbackObservation { Details = "ЛМ " + target + " недоступен. " +
                    (module == null ? "" : module.CheckIssue) };
            }
            try
            {
                string savedId = KktLmStore.CreateDefault(url).ModuleId(kkt, target);
                if (automatic != null &&
                    ((!string.IsNullOrEmpty(automatic.ModuleId) && module.ApiInstanceId != automatic.ModuleId) ||
                     (!string.IsNullOrEmpty(savedId) && module.ApiInstanceId != savedId)))
                {
                    automatic.IdentityChanged = true;
                    throw new InvalidDataException("Изменился экземпляр ЛМ. Проверьте адрес и привязку заново.");
                }
                LmGatewayReadbackObservation bound = BoundModuleState(kkt, target, proof, esm, module, savedId);
                if (automatic != null && !string.IsNullOrWhiteSpace(module.ApiInstanceId))
                    automatic.ModuleId = module.ApiInstanceId;
                if (bound != null) bound.VerifiedController = proof.ExpectedController;
                return bound;
            }
            catch (InvalidDataException ex)
            {
                throw new InvalidDataException("ККТ " + kkt.KktSerial + " · ЛМ " + target + ". " + ex.Message, ex);
            }
        }

        private static void RequireBoundRouteIdentity(LmGatewayKkt kkt, string target,
            LmGatewayReadbackObservation esm, GuidedControllerProof proof)
        {
            if (!esm.IdentityMatches)
            {
                TraceDecision("Отказ маршрута: " + TraceKktBasic(kkt) +
                    " · ЕСМ вернул данные другой кассы или ИНН; ожидался ЛМ " + target + ".");
                throw new InvalidDataException("ЕСМ вернул данные другой кассы или ИНН вместо ККТ " + kkt.KktSerial + ".");
            }
            if (!ControllerMatches(proof, target) || proof.ExpectedController != proof.EsmController)
            {
                TraceDecision("Отказ маршрута: " + TraceKktBasic(kkt) +
                    " · ожидаемая цепочка: контроллер " + (proof.ExpectedController ?? "не найден") +
                    " → ЛМ " + target + "; фактически: служба " + (proof.ServiceState ?? "нет данных") +
                    ", ЛМ в контроллере " + (proof.ControllerTarget ?? "нет данных") +
                    ", контроллер в ЕСМ " + (proof.EsmController ?? "нет данных") +
                    (string.IsNullOrEmpty(proof.Note) ? string.Empty : "; " + proof.Note) + ".");
                throw new InvalidDataException("ККТ " + kkt.KktSerial + " · привязка не подтверждена. Контроллер " +
                    (proof.ExpectedController ?? "не найден") + ", в ЕСМ " + (proof.EsmController ?? "нет данных") +
                    ". " + proof.Note);
            }
        }

        internal string AutomaticIssueSerial { get; private set; }

        internal static bool VerifiedRoute(GuidedControllerProof proof, LmGatewayReadbackObservation observation, string target)
        {
            return ControllerMatches(proof, target) && proof.EsmController == proof.ExpectedController &&
                MatchesReadyLm(observation, target);
        }

        internal static string SelectLocalModuleForAuto(IEnumerable<LmCatalogEntry> entries, string inn,
            IList<LmCatalogReference> reservations)
        {
            var local = entries.Where(e => !string.IsNullOrEmpty(e.ServiceName) &&
                (string.IsNullOrEmpty(e.InventoryInn) || e.InventoryInn == inn) &&
                (string.IsNullOrEmpty(e.Inn) || e.Inn == inn) &&
                !reservations.Any(r => r.Endpoint == e.Endpoint && r.Inn != inn)).ToList();
            var module = local.Where(e => !e.ServiceName.Contains(",") &&
                (e.IsUnconfigured || (e.IsAvailable && e.ApiState == "initialization" &&
                    e.Inn == inn)))
                .OrderByDescending(e => e.InventoryInn == inn || e.Inn == inn ||
                    reservations.Any(r => r.Endpoint == e.Endpoint && r.Inn == inn))
                .ThenBy(e => e.Endpoint, StringComparer.Ordinal).FirstOrDefault();
            if (module != null)
            {
                reservations.Add(new LmCatalogReference { Endpoint = module.Endpoint, Inn = inn });
                TraceDecision("Автовыбор ЛМ для ИНН " + inn + ": назначен " + module.Endpoint +
                    " (" + (module.IsUnconfigured ? "неинициализированный" : "в инициализации") +
                    ", " + TraceCatalogEntry(module) + ").");
                return module.Endpoint;
            }
            var unknown = local.FirstOrDefault(e => !e.IsAvailable || string.IsNullOrEmpty(e.Inn) || e.ApiState != "ready");
            if (unknown != null)
            {
                TraceDecision("Отказ автовыбора ЛМ для ИНН " + inn + ": " + TraceCatalogEntry(unknown) +
                    " — состояние не подтверждено.");
                throw new InvalidOperationException("ЛМ " + unknown.Endpoint + " · " +
                    (unknown.CheckIssue ?? "не удалось подтвердить состояние модуля") + ". Повторите проверку.");
            }
            TraceDecision("Автовыбор ЛМ для ИНН " + inn + ": подходящих свободных ЛМ нет.");
            return "";
        }

        private async Task<HashSet<string>> CheckAutomaticTargetsAsync(
            IList<LmGatewayKkt> kkts, IDictionary<string, string> targets, IDictionary<string, string> choices,
            IDictionary<string, LmGatewayCredentials> credentials, IDictionary<string, string> moduleIds,
            ICollection<int> externalPorts, CancellationToken cancellation, ISet<string> newModules, bool automatic)
        {
            AutomaticIssueSerial = null;
            var verified = new HashSet<string>();
            var links = new List<LmCatalogReference>();
            var auth = new Dictionary<string, LmGatewayCredentials>();
            foreach (var kkt in kkts)
            {
                string key = KktLmStore.Key(kkt), endpoint;
                if (!targets.TryGetValue(key, out endpoint) || string.IsNullOrEmpty(endpoint)) continue;
                endpoint = LmCatalog.Normalize(endpoint);
                if (endpoint.Length == 0)
                    throw new InvalidDataException("Проверьте адрес ЛМ для ККТ " + kkt.KktSerial + ".");
                targets[key] = endpoint;
                if (choices != null) choices[key] = endpoint;
                links.Add(new LmCatalogReference { Endpoint = endpoint, Inn = kkt.KktInn, KktSerial = kkt.KktSerial });
                LmGatewayCredentials value;
                auth[endpoint] = credentials != null && credentials.TryGetValue(key, out value)
                    ? value : GetLmCredentialsForEndpoint(kkt.KktInn, endpoint);
            }
            var catalog = await new LmCatalogDiscovery().DiscoverAsync(links, address =>
            {
                LmGatewayCredentials value;
                return auth.TryGetValue(address, out value) ? value : null;
            }, cancellation);
            TraceEnvironmentOnce();
            var foundModules = new List<string>();
            for (int index = 0; index < catalog.Entries.Count; index++)
                foundModules.Add(TraceCatalogEntry(catalog.Entries[index]));
            TraceDecision("Обнаружено ЛМ: " + catalog.Entries.Count +
                (foundModules.Count == 0 ? "." : ": " + string.Join("; ", foundModules.ToArray()) + ".") +
                (catalog.IsIncomplete ? " Поиск неполный: " + string.Join("; ", catalog.Issues.ToArray()) + "." : string.Empty));
            foreach (var module in catalog.Entries)
            {
                string host;
                int port;
                if (!string.IsNullOrEmpty(module.ServiceName) && string.IsNullOrEmpty(module.InstanceId) &&
                    LocalModuleTargetAddress.TryParseEndpoint(module.Endpoint, out host, out port))
                    externalPorts.Add(port);
            }
            // Reserve existing routes before assigning a free module to the first KKT.
            var reservations = new List<LmCatalogReference>(links);
            var proofs = new Dictionary<string, GuidedControllerProof>();
            if (automatic)
            {
                reservations.AddRange(CatalogLinks());
                foreach (var kkt in kkts)
                {
                    AutomaticIssueSerial = kkt.KktSerial;
                    var route = FmuApiMode ? new GuidedControllerProof() : await ReadGuidedProofAsync(kkt, cancellation);
                    proofs.Add(kkt.KktSerial, route);
                    string address = LmCatalog.Normalize(route.ControllerTarget);
                    if (address.Length > 0)
                        reservations.Add(new LmCatalogReference { Endpoint = address, Inn = kkt.KktInn });
                }
            }
            var store = KktLmStore.CreateDefault(_baseUrlProvider());
            foreach (var kkt in kkts)
            {
                cancellation.ThrowIfCancellationRequested();
                string key = KktLmStore.Key(kkt), endpoint;
                AutomaticIssueSerial = kkt.KktSerial;
                _guidedChecks.Remove(kkt.KktSerial);
                targets.TryGetValue(key, out endpoint);
                endpoint = LmCatalog.Normalize(endpoint);
                string prefix = "ККТ " + kkt.KktSerial + " · ";
                var proof = automatic ? proofs[kkt.KktSerial] : FmuApiMode ? new GuidedControllerProof() : await ReadGuidedProofAsync(kkt, cancellation);
                string actual = LmCatalog.Normalize(proof.ControllerTarget);
                bool create = newModules != null && newModules.Contains(key);
                if (create)
                {
                    if (catalog.IsIncomplete)
                    {
                        TraceDecision("Отказ: " + TraceKktCom(kkt) +
                            " · новый ЛМ не назначен: поиск ЛМ неполный (" +
                            string.Join("; ", catalog.Issues.ToArray()) + ").");
                        throw new InvalidOperationException(prefix + "не удалось проверить занятые адреса ЛМ. Обновите список.");
                    }
                    if (!RequireDotNetForLocalModule(this))
                    {
                        TraceDecision("Отказ: " + TraceKktCom(kkt) +
                            " · новый ЛМ не назначен: не установлен .NET Framework 4.8.");
                        throw new InvalidOperationException("Для установки ЛМ нужен .NET Framework 4.8.");
                    }
                    endpoint = await InstallGuidedModuleAsync(kkt, catalog.Entries, cancellation, automatic);
                    if (endpoint == null)
                    {
                        TraceDecision("Отказ/отмена: " + TraceKktCom(kkt) +
                            " · установка нового ЛМ не выполнена.");
                        throw new OperationCanceledException();
                    }
                    choices[key] = targets[key] = endpoint;
                    credentials[key] = LmGatewayCredentialDefaults.Create();
                    // Keep the installed address even if the next API request or binding fails.
                    SaveKktTargets(new[] { kkt }, choices, credentials);
                    cancellation.ThrowIfCancellationRequested();
                }
                if (endpoint.Length == 0)
                {
                    if (catalog.IsIncomplete)
                    {
                        TraceDecision("Отказ: " + TraceKktCom(kkt) +
                            " · поиск ЛМ неполный (" + string.Join("; ", catalog.Issues.ToArray()) + ").");
                        throw new InvalidOperationException(prefix + "поиск ЛМ неполный. Повторите проверку на шаге 3.");
                    }
                    var matches = catalog.Entries.Where(e => e.CanUseFor(kkt.KktInn)).ToList();
                    if (actual.Length == 0 && matches.Count > 1)
                    {
                        TraceDecision("Отказ: " + TraceKktCom(kkt) +
                            " · найдено несколько подходящих ЛМ: " +
                            string.Join("; ", matches.Select(e => e.Endpoint ?? string.Empty).ToArray()) + ".");
                        throw new InvalidOperationException(prefix + "найдено несколько ЛМ. Выберите один на шаге 3.");
                    }
                    string proposal = actual.Length > 0 ? actual : matches.Count == 1 ? matches[0].Endpoint : "";
                    string proposalReason = actual.Length > 0 ? "ЛМ из настроек контроллера" :
                        matches.Count == 1 ? "единственный подходящий по ИНН" : "";
                    if (proposal.Length == 0 && automatic)
                    {
                        try { proposal = SelectLocalModuleForAuto(catalog.Entries, kkt.KktInn, reservations); }
                        catch (InvalidOperationException ex)
                        {
                            TraceDecision("Отказ автовыбора: " + TraceKktCom(kkt) + " · " + ex.Message);
                            throw new InvalidOperationException(prefix + ex.Message, ex);
                        }
                        if (proposal.Length == 0) continue;
                        proposalReason = "свободный установленный ЛМ для ИНН";
                        Log(prefix + "выбран установленный ЛМ " + proposal + Environment.NewLine);
                    }
                    if (proposal.Length == 0)
                    {
                        if (catalog.Entries.Any(e => !string.IsNullOrEmpty(e.ServiceName) &&
                            (e.InventoryInn == kkt.KktInn || string.IsNullOrEmpty(e.InventoryInn)) &&
                            (!e.IsAvailable || string.IsNullOrEmpty(e.Inn) || e.ApiState != "ready")))
                        {
                            TraceDecision("Отказ: " + TraceKktCom(kkt) +
                                " · обнаружен ЛМ без подтверждённой готовности; выбор не сделан.");
                            throw new InvalidOperationException(prefix + "обнаружен ЛМ без подтверждённой готовности. Проверьте его на шаге 3.");
                        }
                        TraceDecision("Отказ/ожидание: " + TraceKktCom(kkt) +
                            " · подходящий ЛМ не назначен (маршрут не подтверждён).");
                        continue;
                    }
                    if (choices == null)
                    {
                        TraceDecision("Отказ: " + TraceKktCom(kkt) + " · выбор ЛМ " + proposal + " не сохранён.");
                        throw new OperationCanceledException();
                    }
                    if (!automatic && MessageBox.Show(FindForm(), prefix + "использовать " +
                        (actual.Length > 0 ? "ЛМ из настроек контроллера " : "найденный ЛМ ") + proposal +
                        "?\r\nДля другого выбора откройте шаг 3.", "Выбор ЛМ", MessageBoxButtons.YesNo,
                        MessageBoxIcon.Question) != DialogResult.Yes)
                    {
                        TraceDecision("Отказ оператора: " + TraceKktCom(kkt) +
                            " · ЛМ " + proposal + " не выбран.");
                        throw new OperationCanceledException();
                    }
                    if (!automatic)
                        TraceDecision("Оператор подтвердил выбор ЛМ: " + TraceKktCom(kkt) +
                            " · " + proposal + " (" + proposalReason + ").");
                    else
                        TraceDecision("Назначение ЛМ: " + TraceKktCom(kkt) +
                            " · " + proposal + " (" + proposalReason + ").");
                    endpoint = proposal;
                    choices[key] = targets[key] = endpoint;
                    if (credentials != null) credentials[key] = GetLmCredentialsForEndpoint(kkt.KktInn, endpoint);
                }
                var entry = create ? null : catalog.Entries.FirstOrDefault(e => e.Endpoint == endpoint);
                try
                {
                    if (entry == null)
                        entry = await CheckGuidedTargetAsync(kkt, endpoint, store.ModuleId(kkt, endpoint),
                            GetLmCredentialsForEndpoint(kkt.KktInn, endpoint), cancellation);
                    else RequireGuidedTarget(kkt, entry, store.ModuleId(kkt, endpoint));
                }
                catch (InvalidDataException ex)
                {
                    TraceDecision("Отказ по ЛМ: " + TraceKktCom(kkt) + " · " + endpoint + " · " + ex.Message);
                    throw new InvalidOperationException(prefix + endpoint + ". " + ex.Message);
                }
                if (automatic && entry.IsUnconfigured && reservations.Any(r => r.Endpoint == endpoint && r.Inn != kkt.KktInn))
                {
                    TraceDecision("Отказ: " + TraceKktCom(kkt) + " · ЛМ " + endpoint +
                        " уже выбран для другого ИНН.");
                    throw new InvalidOperationException(prefix + "ЛМ " + endpoint + " уже выбран для другого ИНН.");
                }
                if (!string.IsNullOrEmpty(entry.ApiInstanceId)) moduleIds[endpoint] = entry.ApiInstanceId;
                if (!FmuApiMode && (actual.Length == 0 && (_appliedLmTargets.ContainsKey(kkt.KktSerial) ||
                    proof.ExpectedController != null) || actual.Length > 0 && proof.EsmController == null))
                {
                    TraceDecision("Отказ: " + TraceKktCom(kkt) + " · ЛМ " + endpoint +
                        " · прежняя привязка не подтверждена (контроллер " +
                        (proof.ExpectedController ?? "не найден") + ", в ЕСМ " +
                        (proof.EsmController ?? "нет данных") + ", ЛМ в контроллере " +
                        (proof.ControllerTarget ?? "нет данных") + ").");
                    throw new InvalidOperationException(prefix + "прежняя привязка не подтверждена. Проверьте шаги 4 и 5.");
                }
                if (!automatic && actual.Length > 0 && actual != endpoint)
                {
                    if (MessageBox.Show(FindForm(), prefix +
                        "контроллер направлен на " + actual + ". Изменить на " + endpoint + "?",
                        "Смена ЛМ", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2)
                        != DialogResult.Yes)
                    {
                        TraceDecision("Отказ оператора: " + TraceKktCom(kkt) +
                            " · смена ЛМ с " + actual + " на " + endpoint + " отклонена.");
                        throw new OperationCanceledException();
                    }
                    TraceDecision("Оператор подтвердил смену ЛМ: " + TraceKktCom(kkt) +
                        " · " + actual + " → " + endpoint + ".");
                }
                if (ControllerMatches(proof, endpoint) && proof.EsmController == proof.ExpectedController &&
                    entry.CanUseFor(kkt.KktInn))
                {
                    string url = _baseUrlProvider();
                    var esm = await _readbackWorkflow.ReadStatusAsync(url, kkt, null, cancellation);
                    var observation = BoundModuleState(kkt, endpoint, proof, esm, entry, store.ModuleId(kkt, endpoint));
                    _guidedChecks[kkt.KktSerial] = new GuidedCheck { Kkt = kkt, Target = endpoint, Proof = proof };
                    RecordGuidedCheck(kkt, observation);
                    if (VerifiedRoute(proof, observation, endpoint))
                    {
                        verified.Add(kkt.KktSerial);
                        TraceDecision("Цепочка подтверждена: " + TraceKktCom(kkt) +
                            " · контроллер " + (proof.ExpectedController ?? string.Empty) +
                            " → ЛМ " + endpoint + " · ЕСМ " + (kkt.EsmVersion ?? string.Empty) +
                            " · ЛМ " + (observation.LmStatus ?? string.Empty) +
                            (string.IsNullOrEmpty(observation.LmVersion) ? string.Empty : " версии " + observation.LmVersion) +
                            " · повторная настройка пропущена.");
                    }
                    else
                    {
                        string received = observation.IdentityMatches
                            ? LmCatalog.Normalize(observation.LmAddress + ":" + observation.LmPort) : "";
                        TraceDecision("Отказ маршрута: " + TraceKktCom(kkt) +
                            " · ожидалось: контроллер " + (proof.ExpectedController ?? "не найден") +
                            " → ЛМ " + endpoint + "; фактически: контроллер в ЕСМ " +
                            (proof.EsmController ?? "нет данных") + ", ЛМ в контроллере " +
                            (proof.ControllerTarget ?? "нет данных") + ", ЛМ в ответе " +
                            (received.Length == 0 ? "нет подтверждения" : received) +
                            " (" + (observation.LmStatus ?? string.Empty) + ").");
                        throw new InvalidOperationException(prefix + "в контроллере " + endpoint + ", в ответе ЕСМ " +
                            (received.Length == 0 ? "нет подтверждения" : received) + " (" + DateTime.Now.ToString("HH:mm:ss") +
                            "). Проверьте маршрут на шаге 5. Повторная настройка не запускалась.");
                    }
                }
            }
            AutomaticIssueSerial = null;
            return verified;
        }
    }
}
