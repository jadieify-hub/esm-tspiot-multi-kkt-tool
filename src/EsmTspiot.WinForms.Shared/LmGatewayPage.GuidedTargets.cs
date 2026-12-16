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
                throw new InvalidDataException("ЛМ недоступен. Проверьте адрес, службу и реквизиты на шаге 3.");
            if (!string.IsNullOrEmpty(expectedId) && entry.ApiInstanceId != expectedId)
                throw new InvalidDataException("Не подтверждён прежний экземпляр ЛМ. Выберите модуль заново на шаге 3.");
            if (!entry.CanUseFor(kkt.KktInn) && !entry.IsUnconfigured &&
                !(entry.ApiState == "initialization" && (entry.Inn == kkt.KktInn ||
                    string.IsNullOrEmpty(entry.Inn) && entry.InventoryInn == kkt.KktInn)))
                throw new InvalidDataException("ЛМ не готов или ИНН не совпадает. Проверьте модуль на шаге 3.");
            if (entry.IsUnconfigured && LmCatalog.IsRealInn(entry.InventoryInn) && entry.InventoryInn != kkt.KktInn)
                throw new InvalidDataException("Неинициализированный ЛМ выделен другому ИНН.");
        }

        private async Task<LmCatalogEntry> CheckGuidedTargetAsync(LmGatewayKkt kkt, string endpoint,
            string expectedId, LmGatewayCredentials credentials, CancellationToken cancellation)
        {
            var link = new LmCatalogReference { Endpoint = endpoint, KktSerial = kkt.KktSerial, Inn = kkt.KktInn };
            var result = await new LmCatalogDiscovery().DiscoverAsync(new[] { link },
                address => address == endpoint ? credentials : null, cancellation, onlyEndpoint: endpoint);
            var entry = result.Entries.FirstOrDefault(e => e.Endpoint == endpoint);
            RequireGuidedTarget(kkt, entry, expectedId);
            return entry;
        }

        internal string AutomaticIssueSerial { get; private set; }

        internal static bool VerifiedRoute(GuidedControllerProof proof, LmGatewayReadbackObservation observation, string target)
        {
            return ControllerMatches(proof, target) && proof.EsmController == proof.ExpectedController &&
                MatchesReadyLm(observation, target);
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
            foreach (var module in catalog.Entries)
            {
                string host;
                int port;
                if (!string.IsNullOrEmpty(module.ServiceName) && string.IsNullOrEmpty(module.InstanceId) &&
                    LocalModuleTargetAddress.TryParseEndpoint(module.Endpoint, out host, out port))
                    externalPorts.Add(port);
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
                var proof = FmuApiMode ? new GuidedControllerProof() : await ReadGuidedProofAsync(kkt, cancellation);
                string actual = LmCatalog.Normalize(proof.ControllerTarget);
                bool create = newModules != null && newModules.Contains(key);
                if (create)
                {
                    if (catalog.IsIncomplete)
                        throw new InvalidOperationException(prefix + "не удалось проверить занятые адреса ЛМ. Обновите список.");
                    if (!RequireDotNetForLocalModule(this))
                        throw new InvalidOperationException("Для установки ЛМ нужен .NET Framework 4.8.");
                    endpoint = await InstallGuidedModuleAsync(kkt, catalog.Entries, cancellation, automatic);
                    if (endpoint == null) throw new OperationCanceledException();
                    choices[key] = targets[key] = endpoint;
                    credentials[key] = LmGatewayCredentialDefaults.Create();
                    // Keep the installed address even if the next API request or binding fails.
                    SaveKktTargets(new[] { kkt }, choices, credentials);
                    cancellation.ThrowIfCancellationRequested();
                }
                if (endpoint.Length == 0)
                {
                    if (catalog.IsIncomplete)
                        throw new InvalidOperationException(prefix + "поиск ЛМ неполный. Повторите проверку на шаге 3.");
                    var matches = catalog.Entries.Where(e => e.CanUseFor(kkt.KktInn)).ToList();
                    if (actual.Length == 0 && matches.Count > 1)
                        throw new InvalidOperationException(prefix + "найдено несколько ЛМ. Выберите один на шаге 3.");
                    string proposal = actual.Length > 0 ? actual : matches.Count == 1 ? matches[0].Endpoint : "";
                    if (proposal.Length == 0)
                    {
                        if (catalog.Entries.Any(e => !string.IsNullOrEmpty(e.ServiceName) &&
                            (e.InventoryInn == kkt.KktInn || string.IsNullOrEmpty(e.InventoryInn)) &&
                            (!e.IsAvailable || string.IsNullOrEmpty(e.Inn) || e.ApiState != "ready")))
                            throw new InvalidOperationException(prefix + "обнаружен ЛМ без подтверждённой готовности. Проверьте его на шаге 3.");
                        continue;
                    }
                    if (choices == null || !automatic && MessageBox.Show(FindForm(), prefix + "использовать " +
                        (actual.Length > 0 ? "ЛМ из настроек контроллера " : "найденный ЛМ ") + proposal +
                        "?\r\nДля другого выбора откройте шаг 3.", "Выбор ЛМ", MessageBoxButtons.YesNo,
                        MessageBoxIcon.Question) != DialogResult.Yes) throw new OperationCanceledException();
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
                catch (InvalidDataException ex) { throw new InvalidOperationException(prefix + endpoint + ". " + ex.Message); }
                if (!string.IsNullOrEmpty(entry.ApiInstanceId)) moduleIds[endpoint] = entry.ApiInstanceId;
                if (!FmuApiMode && (actual.Length == 0 && (_appliedLmTargets.ContainsKey(kkt.KktSerial) ||
                    proof.ExpectedController != null) || actual.Length > 0 && proof.EsmController == null))
                    throw new InvalidOperationException(prefix + "прежняя привязка не подтверждена. Проверьте шаги 4 и 5.");
                if (!automatic && actual.Length > 0 && actual != endpoint && MessageBox.Show(FindForm(), prefix +
                    "контроллер направлен на " + actual + ". Изменить на " + endpoint + "?",
                    "Смена ЛМ", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2)
                    != DialogResult.Yes) throw new OperationCanceledException();
                if (ControllerMatches(proof, endpoint) && proof.EsmController == proof.ExpectedController &&
                    entry.CanUseFor(kkt.KktInn))
                {
                    var observation = await _readbackWorkflow.ReadAsync(_baseUrlProvider(), kkt, null, null, cancellation);
                    _guidedChecks[kkt.KktSerial] = new GuidedCheck { Kkt = kkt, Target = endpoint, Proof = proof };
                    RecordGuidedCheck(kkt, observation);
                    if (VerifiedRoute(proof, observation, endpoint)) verified.Add(kkt.KktSerial);
                    else
                    {
                        string received = observation.IdentityMatches
                            ? LmCatalog.Normalize(observation.LmAddress + ":" + observation.LmPort) : "";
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
