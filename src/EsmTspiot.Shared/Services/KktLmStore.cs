using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using EsmTspiot.Shared.Models;

namespace EsmTspiot.Shared.Services
{
    // Operator choices are valid only until MultiKKT closes. Explicit file stores remain independent.
    public sealed class KktLmStore
    {
        private static readonly object SessionLock = new object();
        private static Dictionary<string, Choice> _session = new Dictionary<string, Choice>(StringComparer.Ordinal);
        private readonly string _path;
        private readonly string _destination;

        [DataContract]
        private sealed class Choice
        {
            [DataMember(IsRequired = true)] public string Destination;
            [DataMember(IsRequired = true)] public string Serial;
            [DataMember(IsRequired = true)] public string Inn;
            [DataMember(IsRequired = true)] public string Fn;
            [DataMember(IsRequired = true)] public string Instance;
            [DataMember(IsRequired = true)] public string Endpoint;
            [DataMember(EmitDefaultValue = false)] public string ModuleId;
            [DataMember(EmitDefaultValue = false)] public bool NewModule;
        }

        public KktLmStore(string path, string destination) : this(destination)
        {
            _path = Path.GetFullPath(path);
        }

        private KktLmStore(string destination)
        {
            _destination = new Uri(destination.Trim(), UriKind.Absolute).GetLeftPart(UriPartial.Authority);
        }

        public static KktLmStore CreateDefault(string destination)
        {
            return new KktLmStore(destination);
        }

        public static string Key(LmGatewayKkt kkt)
        {
            return DirectControllerPlanner.TargetKeyForKkt(kkt.KktSerial);
        }

        public static string Normalize(string endpoint)
        {
            if (endpoint == string.Empty) return endpoint;
            string host;
            int port;
            if (!LocalModuleTargetAddress.TryParseEndpoint(endpoint, out host, out port))
                throw new InvalidDataException("Проверьте адрес и порт ЛМ.");
            return LocalModuleTargetAddress.Key(host.ToLowerInvariant(), port);
        }

        public SortedDictionary<string, string> Resolve(IEnumerable<LmGatewayKkt> kkts,
            IDictionary<string, string> legacy, IDictionary<string, string> proposed = null, bool displayOnly = false,
            ISet<string> newModules = null)
        {
            var saved = Load();
            var result = new SortedDictionary<string, string>(StringComparer.Ordinal);
            foreach (var kkt in kkts)
            {
                string key = Key(kkt);
                string endpoint;
                if (proposed != null && proposed.TryGetValue(key, out endpoint))
                {
                    result.Add(key, Normalize(endpoint));
                    continue;
                }
                Choice item;
                if (saved.TryGetValue(_destination + "\n" + kkt.KktSerial, out item))
                {
                    if (item.Inn != kkt.KktInn || item.Fn != (kkt.FnSerial ?? "") ||
                        item.Instance != (kkt.InstanceId ?? ""))
                    {
                        if (displayOnly) continue;
                        throw new InvalidDataException("У ККТ " + kkt.KktSerial +
                            " изменились реквизиты. Заново выберите ЛМ для этой кассы.");
                    }
                    result.Add(key, item.Endpoint);
                    if (item.NewModule && newModules != null) newModules.Add(key);
                }
                else if (legacy.TryGetValue(kkt.KktInn, out endpoint))
                    result.Add(key, Normalize(endpoint));
            }
            return result;
        }

        public void AddDisplayHints(IEnumerable<LmGatewayDiscoveryIssue> issues)
        {
            Dictionary<string, Choice> saved = null;
            foreach (var issue in issues)
            {
                if (!issue.DkktUnavailable) continue;
                if (saved == null) saved = Load();
                Choice choice;
                if (!saved.TryGetValue(_destination + "\n" + issue.InstanceId, out choice) ||
                    choice.Instance != issue.InstanceId) continue;
                if (issue.LastKnown == null)
                    issue.LastKnown = new KktDisplayInfo { Inn = choice.Inn, Fn = choice.Fn };
                if (issue.LastKnown.Inn == choice.Inn && issue.LastKnown.Fn == choice.Fn)
                    issue.SavedEndpoint = choice.Endpoint;
            }
        }

        public string ModuleId(LmGatewayKkt kkt, string endpoint)
        {
            Choice choice;
            return Load().TryGetValue(_destination + "\n" + kkt.KktSerial, out choice) &&
                choice.Endpoint == endpoint && choice.Inn == kkt.KktInn &&
                choice.Fn == (kkt.FnSerial ?? "") && choice.Instance == (kkt.InstanceId ?? "")
                ? choice.ModuleId : null;
        }

        public void Save(IEnumerable<LmGatewayKkt> kkts, IDictionary<string, string> choices,
            IDictionary<string, string> moduleIds = null, ISet<string> newModules = null)
        {
            if (_path == null)
            {
                lock (SessionLock)
                {
                    var current = new Dictionary<string, Choice>(_session, StringComparer.Ordinal);
                    Update(current, kkts, choices, moduleIds, newModules);
                    _session = current;
                }
                return;
            }
            Directory.CreateDirectory(Path.GetDirectoryName(_path));
            using (new FileStream(_path + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite,
                FileShare.None, 1, FileOptions.DeleteOnClose))
            {
                var saved = Load();
                Update(saved, kkts, choices, moduleIds, newModules);
                string temp = _path + "." + Guid.NewGuid().ToString("N") + ".tmp";
                try
                {
                    using (var stream = File.Open(temp, FileMode.CreateNew, FileAccess.Write))
                        new DataContractJsonSerializer(typeof(List<Choice>)).WriteObject(stream, new List<Choice>(saved.Values));
                    if (File.Exists(_path)) File.Replace(temp, _path, null);
                    else File.Move(temp, _path);
                }
                finally { if (File.Exists(temp)) File.Delete(temp); }
            }
        }

        private void Update(Dictionary<string, Choice> saved, IEnumerable<LmGatewayKkt> kkts,
            IDictionary<string, string> choices, IDictionary<string, string> moduleIds, ISet<string> newModules)
        {
            foreach (var kkt in kkts)
            {
                string endpoint = Normalize(choices[Key(kkt)]);
                string id = null;
                bool supplied = moduleIds != null && moduleIds.TryGetValue(endpoint, out id);
                string key = _destination + "\n" + kkt.KktSerial;
                Choice previous;
                if (!supplied && saved.TryGetValue(key, out previous) && previous.Endpoint == endpoint &&
                    previous.Inn == kkt.KktInn && previous.Fn == (kkt.FnSerial ?? "") && previous.Instance == (kkt.InstanceId ?? ""))
                    id = previous.ModuleId;
                saved[key] = new Choice { Destination = _destination, Serial = kkt.KktSerial,
                    Inn = kkt.KktInn, Fn = kkt.FnSerial ?? "", Instance = kkt.InstanceId ?? "",
                    Endpoint = endpoint, ModuleId = id, NewModule = newModules != null && newModules.Contains(Key(kkt)) };
            }
            Validate(saved.Values);
        }

        private Dictionary<string, Choice> Load()
        {
            if (_path == null)
                lock (SessionLock) return _session;
            var result = new Dictionary<string, Choice>(StringComparer.Ordinal);
            List<Choice> items;
            try
            {
                using (var stream = File.Open(_path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete))
                    items = (List<Choice>)new DataContractJsonSerializer(typeof(List<Choice>)).ReadObject(stream);
            }
            catch (FileNotFoundException) { return result; }
            catch (DirectoryNotFoundException) { return result; }
            catch (SerializationException ex) { throw new InvalidDataException("Не удалось прочитать назначения ЛМ.", ex); }
            if (items == null) throw new InvalidDataException("Файл назначений ЛМ повреждён.");
            Validate(items);
            foreach (Choice item in items)
            {
                string key = item.Destination + "\n" + item.Serial;
                if (result.ContainsKey(key)) throw new InvalidDataException("Повторное назначение ЛМ для одной кассы.");
                result.Add(key, item);
            }
            return result;
        }

        private static void Validate(IEnumerable<Choice> items)
        {
            var owners = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var item in items)
            {
                if (item == null || string.IsNullOrWhiteSpace(item.Serial) || string.IsNullOrEmpty(item.Destination) ||
                    !LocalModuleMsiIdentity.IsInn(item.Inn) || item.Fn == null || item.Instance == null)
                    throw new InvalidDataException("Некорректная запись назначения ЛМ.");
                if (item.Endpoint != Normalize(item.Endpoint)) throw new InvalidDataException("Проверьте адрес ЛМ.");
                if (item.Endpoint.Length == 0) continue;
                if (item.NewModule) throw new InvalidDataException("Для нового ЛМ адрес назначается при установке.");
                string key = item.Destination + "\n" + item.Endpoint;
                string owner;
                if (owners.TryGetValue(key, out owner) && owner != item.Inn)
                    throw new InvalidDataException("Один ЛМ нельзя назначить кассам разных ИНН.");
                owners[key] = item.Inn;
            }
        }
    }
}
