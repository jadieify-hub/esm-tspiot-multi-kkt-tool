using System;
using System.Collections.Generic;
using System.IO;
using System.Net.NetworkInformation;
using System.Windows.Forms;
using EsmTspiot.Shared.Logging;
using EsmTspiot.Shared.Models;
using EsmTspiot.Shared.Services;

namespace EsmTspiot.WinForms.Shared
{
    public sealed partial class LmGatewayPage
    {
        private readonly Dictionary<string, LmGatewayCredentials> _lmSetupCredentials =
            new Dictionary<string, LmGatewayCredentials>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, LmGatewayTarget> _appliedLmTargets =
            new Dictionary<string, LmGatewayTarget>(StringComparer.Ordinal);
        private readonly Dictionary<string, string> _savedControllerEndpoints =
            new Dictionary<string, string>(StringComparer.Ordinal);

        private SortedDictionary<string, string> _sessionLmByInn = new SortedDictionary<string, string>(StringComparer.Ordinal);

        public bool HasRemoteLocalModules
        {
            get
            {
                foreach (string endpoint in ReadRemoteLocalModules().Values)
                    if (!string.IsNullOrEmpty(endpoint)) return true;
                return false;
            }
        }

        public bool PromptLmSetup(IWin32Window owner, IList<LmGatewayKkt> kkts)
        {
            SortedDictionary<string, string> stored = ReadRemoteLocalModulesStrict();
            using (LmSetupDialog dialog = new LmSetupDialog(
                kkts, stored, GetLmCredentialsForEndpoint, SaveLmSetup))
            {
                bool accepted = dialog.ShowDialog(owner) == DialogResult.OK;
                TraceDecision("Размещение ЛМ ЧЗ: диалог " + (accepted ? "подтверждён." : "отменён оператором."));
                return accepted;
            }
        }

        public void ShowRemoteLocalModules(IWin32Window owner)
        {
            List<LmGatewayKkt> kkts = new List<LmGatewayKkt>();
            if (_currentDiscovery != null) kkts.AddRange(_currentDiscovery.Items);
            PromptLmSetup(owner, kkts);
        }

        internal LmSetupEditor CreateLmSetupEditor(IList<LmGatewayKkt> kkts, int ordinal, bool restorePlacement = false)
        {
            var kkt = kkts[0];
            var newModules = new HashSet<string>();
            var choices = ReadKktTargets(kkts, newModules: newModules);
            LmGatewayTarget applied;
            if (restorePlacement && !choices.ContainsKey(KktLmStore.Key(kkt)) && _appliedLmTargets.TryGetValue(kkt.KktSerial, out applied))
                choices[KktLmStore.Key(kkt)] = LocalModuleTargetAddress.Key(applied.Address, applied.Port);
            string endpoint;
            var initial = new Dictionary<string, string>(StringComparer.Ordinal);
            if (choices.TryGetValue(KktLmStore.Key(kkt), out endpoint))
                initial.Add(kkt.KktInn, endpoint);
            var editor = new LmSetupEditor(kkts, initial,
                GetLmCredentialsForEndpoint, FmuApiMode, true, ordinal);
            if (newModules.Count > 0) editor.RestoreChoice("", true);
            return editor;
        }

        private SortedDictionary<string, string> ReadKktTargets(IList<LmGatewayKkt> kkts,
            IDictionary<string, string> proposed = null, ISet<string> newModules = null, string bindingUrl = null)
        {
            if (kkts.Count == 0) return new SortedDictionary<string, string>(StringComparer.Ordinal);
            return KktLmStore.CreateDefault(bindingUrl ?? _baseUrlProvider()).Resolve(kkts,
                ReadRemoteLocalModulesStrict(), proposed, newModules: newModules);
        }

        internal event Action<LmGatewayKkt, string, bool> KktTargetSaved;

        internal void SaveKktTargets(IList<LmGatewayKkt> kkts, IDictionary<string, string> choices,
            IDictionary<string, LmGatewayCredentials> credentials, IDictionary<string, string> moduleIds = null,
            ISet<string> newModules = null)
        {
            KktLmStore.CreateDefault(_baseUrlProvider()).Save(kkts, choices, moduleIds, newModules);
            foreach (var kkt in kkts)
            {
                string key = KktLmStore.Key(kkt);
                LmGatewayCredentials value;
                if (credentials != null && credentials.TryGetValue(key, out value))
                    _lmSetupCredentials[LmCredentialKey(kkt.KktInn, choices[key])] =
                        new LmGatewayCredentials { Login = value.Login, Password = value.Password };
                InvalidateMark(kkt.KktSerial);
                InvalidateLmReading(kkt.KktSerial);
                _guidedChecks.Remove(kkt.KktSerial);
                bool create = newModules != null && newModules.Contains(key);
                if (KktTargetSaved != null) KktTargetSaved(kkt, choices[key], create);
                TraceDecision("Сохранён выбор ЛМ: " + TraceKktCom(kkt) + " → " +
                    (create ? "новый ЛМ на этом ПК" : choices[key].Length == 0 ? "автоматически" : choices[key]) +
                    (create ? " (запланирована установка)" : string.Empty) + ".");
                Log("Сохранён выбор ЛМ для ККТ " + kkt.KktSerial + ": " +
                    (create ? "новый ЛМ на этом ПК" : choices[key].Length == 0 ? "автоматически" : choices[key]) + ".\r\n");
            }
            FillRows(null);
        }

        internal void SaveLmSetup(IDictionary<string, string> choices,
            IDictionary<string, LmGatewayCredentials> credentials)
        {
            SortedDictionary<string, string> merged = MergeLmEndpoints(
                ReadRemoteLocalModulesStrict(), choices);
            _sessionLmByInn = merged;
            foreach (KeyValuePair<string, string> pair in choices)
            {
                LmGatewayCredentials value = credentials[pair.Key];
                _lmSetupCredentials[LmCredentialKey(pair.Key, pair.Value)] =
                    new LmGatewayCredentials { Login = value.Login, Password = value.Password };
            }
            var traceChoices = new List<string>();
            foreach (KeyValuePair<string, string> pair in choices)
                traceChoices.Add(pair.Key + " → " + (string.IsNullOrEmpty(pair.Value) ? "автоматически" : pair.Value));
            TraceDecision("Размещение ЛМ ЧЗ сохранено: " + string.Join("; ", traceChoices.ToArray()) +
                "; настройка компонентов ещё не выполнена.");
            Log("Размещение ЛМ ЧЗ сохранено для ИНН: " +
                string.Join(", ", new List<string>(choices.Keys).ToArray()) +
                ". Настройка компонентов ещё не выполнена.\r\n");
            FillRows(null);
        }

        private void RefreshAppliedLmTargets()
        {
            _appliedLmTargets.Clear();
            _savedControllerEndpoints.Clear();
            try
            {
                ApplyControllerInventory(new DirectControllerOperatorInventoryReader().ReadRemovalItems());
            }
            catch (Exception ex)
            {
                if (!(ex is IOException) && !(ex is InvalidDataException) && !(ex is UnauthorizedAccessException) &&
                    !(ex is ArgumentException) && !(ex is System.Security.SecurityException)) throw;
                Log("Учётные адреса контроллеров не прочитаны: " + SensitiveDataMasker.Mask(ex.Message) + "\r\n");
            }
        }

        private void ApplyControllerInventory(IList<DirectControllerProvisioningItemRequest> controllers)
        {
            _appliedLmTargets.Clear();
            _savedControllerEndpoints.Clear();
            foreach (DirectControllerProvisioningItemRequest item in controllers)
            {
                _appliedLmTargets[item.KktSerial] = new LmGatewayTarget(
                    LocalModuleTargetAddress.Describe(item.TargetLocalModuleAddress), item.TargetLocalModulePort);
                _savedControllerEndpoints[item.KktSerial] = LocalModuleTargetAddress.Key(
                    LocalModuleTargetAddress.Local, DirectControllerIdentity.GrpcPortForOrdinal(item.Ordinal));
            }
        }

        private static SortedDictionary<string, string> MergeLmEndpoints(
            IDictionary<string, string> stored, IDictionary<string, string> choices)
        {
            SortedDictionary<string, string> merged =
                new SortedDictionary<string, string>(stored, StringComparer.Ordinal);
            foreach (KeyValuePair<string, string> pair in choices)
            {
                if (!LocalModuleMsiIdentity.IsInn(pair.Key))
                    throw new ArgumentException("ИНН должен содержать 10 или 12 цифр.");
                if (string.IsNullOrEmpty(pair.Value)) merged.Remove(pair.Key);
                else merged[pair.Key] = pair.Value;
            }
            HashSet<string> endpoints = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string inn in new List<string>(merged.Keys))
            {
                string host;
                int port;
                if (!LocalModuleMsiIdentity.IsInn(inn) ||
                    !LocalModuleTargetAddress.TryParseEndpoint(merged[inn], out host, out port))
                    throw new ArgumentException("Адрес ЛМ для ИНН " + inn + " недопустим.");
                string endpoint = LocalModuleTargetAddress.Key(host, port);
                if (!endpoints.Add(endpoint))
                    throw new ArgumentException("Адрес " + endpoint +
                        " указан для нескольких ИНН: один ЛМ обслуживает один ИНН.");
                merged[inn] = endpoint;
            }
            return merged;
        }

        private LmGatewayCredentials GetLmCredentials(LmGatewayKkt kkt, string bindingUrl)
        {
            string endpoint;
            ReadKktTargets(new[] { kkt }, bindingUrl: bindingUrl).TryGetValue(KktLmStore.Key(kkt), out endpoint);
            return GetLmCredentialsForEndpoint(kkt.KktInn, endpoint);
        }

        private LmGatewayCredentials GetLmCredentialsForEndpoint(string inn, string endpoint)
        {
            LmGatewayCredentials value;
            if (_lmSetupCredentials.TryGetValue(LmCredentialKey(inn, endpoint), out value))
                return new LmGatewayCredentials { Login = value.Login, Password = value.Password };
            return LmGatewayCredentialDefaults.Create();
        }

        private static string LmCredentialKey(string inn, string endpoint)
        {
            string host;
            int port;
            string normalized = string.IsNullOrEmpty(endpoint) ? "local" : endpoint;
            if (LocalModuleTargetAddress.TryParseEndpoint(endpoint, out host, out port))
                normalized = LocalModuleTargetAddress.Key(host, port);
            return (inn ?? string.Empty).Trim() + "\n" + normalized;
        }

        private SortedDictionary<string, string> ReadRemoteLocalModulesStrict()
        {
            return new SortedDictionary<string, string>(_sessionLmByInn, StringComparer.Ordinal);
        }

        private SortedDictionary<string, string> ReadRemoteLocalModules(ISet<string> newModules = null)
        {
            try
            {
                var scope = CopyRegisteredSessionKkts();
                Uri destination;
                if (scope.Count == 0 || !Uri.TryCreate(_baseUrlProvider(), UriKind.Absolute, out destination))
                    return new SortedDictionary<string, string>(StringComparer.Ordinal);
                return KktLmStore.CreateDefault(destination.AbsoluteUri).Resolve(scope,
                    ReadRemoteLocalModulesStrict(), displayOnly: true, newModules: newModules);
            }
            catch (Exception ex)
            {
                if (!(ex is IOException) && !(ex is InvalidDataException) && !(ex is UnauthorizedAccessException) &&
                    !(ex is ArgumentException)) throw;
                Log("Адреса готовых ЛМ не прочитаны: " +
                    SensitiveDataMasker.Mask(ex.Message) + "\r\n");
                return new SortedDictionary<string, string>(StringComparer.Ordinal);
            }
        }

        private IList<LmGatewayKkt> SelectLocalLmKkts(IList<LmGatewayKkt> kkts,
            IDictionary<string, string> remote = null)
        {
            remote = remote ?? ReadKktTargets(kkts);
            List<LmGatewayKkt> result = new List<LmGatewayKkt>();
            if (kkts == null) return result;
            for (int index = 0; index < kkts.Count; index++)
            {
                LmGatewayKkt kkt = kkts[index];
                string endpoint;
                if (!remote.TryGetValue(KktLmStore.Key(kkt), out endpoint) || string.IsNullOrEmpty(endpoint)) result.Add(kkt);
            }
            return result;
        }

        private IDictionary<string, int> CreateControllerTargetPorts(LocalModuleMsiPlan plan,
            IDictionary<string, string> endpoints = null)
        {
            IDictionary<string, int> result = plan.CreateTargetApiPortMap();
            foreach (KeyValuePair<string, string> pair in endpoints ?? ReadKktTargets(CopyRegisteredSessionKkts()))
            {
                string host;
                int port;
                if (LocalModuleTargetAddress.TryParseEndpoint(pair.Value, out host, out port))
                    result[pair.Key] = port;
            }
            return result;
        }

        private IList<int> ReservedExistingLocalApiPorts(IDictionary<string, string> endpoints = null)
        {
            endpoints = endpoints ?? ReadKktTargets(CopyRegisteredSessionKkts());
            var localHosts = new HashSet<string>(StringComparer.OrdinalIgnoreCase) {
                LocalModuleTargetAddress.Local, Environment.MachineName
            };
            try
            {
                string domain = IPGlobalProperties.GetIPGlobalProperties().DomainName;
                if (!string.IsNullOrEmpty(domain)) localHosts.Add(Environment.MachineName + "." + domain);
                foreach (NetworkInterface adapter in NetworkInterface.GetAllNetworkInterfaces())
                    foreach (UnicastIPAddressInformation address in adapter.GetIPProperties().UnicastAddresses)
                        localHosts.Add(address.Address.ToString());
            }
            catch (NetworkInformationException ex)
            {
                throw new InvalidOperationException("Не удалось определить адреса этого ПК для защиты портов готовых ЛМ.", ex);
            }
            var known = new List<string>(endpoints.Values);
            foreach (var other in _lastRemoteEndpoints)
                if (!endpoints.ContainsKey(other.Key)) known.Add(other.Value);
            return CollectReservedExistingApiPorts(known, localHosts);
        }

        private static IList<int> CollectReservedExistingApiPorts(IEnumerable<string> endpoints, ICollection<string> localHosts)
        {
            var ports = new List<int>();
            foreach (string endpoint in endpoints)
            {
                string host;
                int port;
                if (LocalModuleTargetAddress.TryParseEndpoint(endpoint, out host, out port) && localHosts.Contains(host))
                    ports.Add(port);
            }
            return ports;
        }

        private IDictionary<string, string> CreateControllerTargetAddresses(IDictionary<string, string> endpoints = null)
        {
            Dictionary<string, string> result = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (KeyValuePair<string, string> pair in endpoints ?? ReadKktTargets(CopyRegisteredSessionKkts()))
            {
                string host;
                int port;
                if (LocalModuleTargetAddress.TryParseEndpoint(pair.Value, out host, out port))
                    result[pair.Key] = host;
            }
            return result;
        }
    }
}
