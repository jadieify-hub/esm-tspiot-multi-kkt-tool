using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using EsmTspiot.Shared.Services;

namespace EsmTspiot.WinForms.Shared
{
    internal sealed class LmCatalogReference
    {
        internal string Endpoint { get; set; }
        internal string KktSerial { get; set; }
        internal string Inn { get; set; }
        internal bool IsConfirmed { get; set; }
    }

    internal sealed class LmCatalogEntry
    {
        internal string Endpoint { get; set; }
        internal string ServiceName { get; set; }
        internal string InstanceId { get; set; }
        internal string ApiInstanceId { get; set; }
        internal string Origin { get; set; }
        internal string Inn { get; set; }
        internal string InventoryInn { get; set; }
        internal string Version { get; set; }
        internal string ApiState { get; set; }
        internal string ServiceState { get; set; }
        internal string CheckIssue { get; set; }
        internal bool RequiresCredentials { get; set; }
        internal DateTimeOffset? LastSync { get; set; }
        internal DateTimeOffset? ObservedAt { get; set; }
        internal bool IsAvailable { get; set; }
        internal IList<LmCatalogReference> RelatedKkts { get; set; }

        internal LmCatalogEntry Copy() { return (LmCatalogEntry)MemberwiseClone(); }

        internal bool IsUnconfigured
        {
            get { return IsAvailable && ApiState == "not_configured" && string.IsNullOrEmpty(Inn); }
        }

        internal bool CanUseFor(string inn)
        {
            return IsAvailable && ApiState == "ready" && LmCatalog.IsRealInn(inn) &&
                string.Equals(Inn, inn, StringComparison.Ordinal);
        }
    }

    internal sealed class LmCatalogResult
    {
        internal IList<LmCatalogEntry> Entries { get; set; }
        internal IList<string> Issues { get; set; }
        internal bool IsIncomplete { get { return Issues.Count > 0; } }
    }

    internal static class LmCatalog
    {
        internal static bool IsRealInn(string inn)
        {
            return LocalModuleMsiIdentity.IsInn(inn) && !LocalModuleServerKey.IsServerKey(inn) && !LmCatalogInstallPlan.IsAdditionalKey(inn);
        }

        internal static string Normalize(string endpoint)
        {
            string host;
            int port;
            string value = (endpoint ?? string.Empty).Trim();
            if (value.StartsWith("http://", StringComparison.OrdinalIgnoreCase)) value = value.Substring(7);
            int separator = value.LastIndexOf(':');
            if (separator > 0)
            {
                string addressPart = value.Substring(0, separator).Trim('[', ']');
                IPAddress localAddress;
                if (IPAddress.TryParse(addressPart, out localAddress) && IPAddress.IsLoopback(localAddress))
                    value = LocalModuleTargetAddress.Local + value.Substring(separator);
            }
            if (!LocalModuleTargetAddress.TryParseEndpoint(value, out host, out port))
                return string.Empty;

            IPAddress address;
            if (IPAddress.TryParse(host, out address)) host = address.ToString();
            if (string.Equals(host, Environment.MachineName, StringComparison.OrdinalIgnoreCase))
                host = LocalModuleTargetAddress.Local;
            if (Uri.CheckHostName(host) == UriHostNameType.Unknown ||
                host.Split('.').Any(label => label.Length == 0 || label.Length > 63 ||
                    label.StartsWith("-", StringComparison.Ordinal) || label.EndsWith("-", StringComparison.Ordinal)))
                return string.Empty;
            return LocalModuleTargetAddress.Key(host.ToLowerInvariant(), port);
        }

        internal static List<LmCatalogEntry> Merge(IEnumerable<LmCatalogEntry> local,
            IEnumerable<string> saved, IEnumerable<LmCatalogReference> references)
        {
            var entries = new Dictionary<string, LmCatalogEntry>(StringComparer.Ordinal);
            var withoutAddress = new List<LmCatalogEntry>();
            foreach (LmCatalogEntry item in local)
            {
                if (string.IsNullOrEmpty(item.Endpoint))
                    withoutAddress.Add(item);
                else if (entries.ContainsKey(item.Endpoint))
                {
                    LmCatalogEntry existing = entries[item.Endpoint];
                    existing.Origin += ", " + item.Origin;
                    existing.ServiceName += ", " + item.ServiceName;
                    existing.ServiceState = "Несколько записей служб для одного адреса";
                    existing.InventoryInn = null;
                    existing.InstanceId = null;
                }
                else
                    entries.Add(item.Endpoint, item);
            }
            foreach (string endpoint in saved)
                if (!entries.ContainsKey(endpoint))
                    entries.Add(endpoint, new LmCatalogEntry { Endpoint = endpoint, Origin = "Добавлен по адресу" });

            foreach (LmCatalogReference reference in references)
            {
                string endpoint = Normalize(reference.Endpoint);
                if (endpoint.Length == 0) continue;
                LmCatalogEntry item;
                if (!entries.TryGetValue(endpoint, out item))
                {
                    item = new LmCatalogEntry
                    {
                        Endpoint = endpoint,
                        Origin = reference.IsConfirmed ? "По подтверждённому подключению" : "По настройкам программы"
                    };
                    entries.Add(endpoint, item);
                }
                if (!string.IsNullOrEmpty(reference.KktSerial))
                {
                    if (item.RelatedKkts == null) item.RelatedKkts = new List<LmCatalogReference>();
                    if (!item.RelatedKkts.Any(link => link.KktSerial == reference.KktSerial &&
                        link.IsConfirmed == reference.IsConfirmed))
                        item.RelatedKkts.Add(reference);
                }
                if (string.IsNullOrEmpty(item.InventoryInn) && !reference.IsConfirmed && IsRealInn(reference.Inn))
                    item.InventoryInn = reference.Inn;
            }
            withoutAddress.AddRange(entries.Values);
            return withoutAddress;
        }
    }

    internal sealed class LmCatalogAddressStore
    {
        private static readonly object WriteLock = new object();
        private readonly string _path;

        internal LmCatalogAddressStore(string path)
        {
            _path = Path.GetFullPath(path);
        }

        internal static LmCatalogAddressStore CreateDefault()
        {
            return new LmCatalogAddressStore(Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "EsmTspiotTool", "local-module-address-book.txt"));
        }

        internal IList<string> Load()
        {
            try
            {
                using (var stream = new FileStream(_path, FileMode.Open, FileAccess.Read,
                    FileShare.ReadWrite | FileShare.Delete))
                using (var reader = new StreamReader(stream, Encoding.UTF8))
                {
                    if (stream.Length > 32 * 1024)
                        throw new InvalidDataException("Список адресов ЛМ превышает допустимый размер.");
                    var addresses = new SortedSet<string>(StringComparer.Ordinal);
                    string line;
                    while ((line = reader.ReadLine()) != null)
                    {
                        if (string.IsNullOrWhiteSpace(line)) continue;
                        string endpoint = LmCatalog.Normalize(line);
                        if (endpoint.Length == 0)
                            throw new InvalidDataException("В списке адресов ЛМ есть неверная запись.");
                        addresses.Add(endpoint);
                    }
                    return addresses.ToList();
                }
            }
            catch (FileNotFoundException) { return new string[0]; }
            catch (DirectoryNotFoundException) { return new string[0]; }
        }

        internal string Add(string endpoint)
        {
            string normalized = LmCatalog.Normalize(endpoint);
            if (normalized.Length == 0)
                throw new ArgumentException("Введите имя узла или IPv4 и допустимый API-порт.");
            lock (WriteLock)
            {
                var addresses = new SortedSet<string>(Load(), StringComparer.Ordinal);
                if (!addresses.Add(normalized)) return normalized;
                string[] lines = addresses.ToArray();
                if (Encoding.UTF8.GetByteCount(string.Join("\r\n", lines)) + 2 > 32 * 1024)
                    throw new InvalidDataException("Список адресов ЛМ превышает допустимый размер.");
                Directory.CreateDirectory(Path.GetDirectoryName(_path));
                string temporary = _path + "." + Guid.NewGuid().ToString("N") + ".tmp";
                try
                {
                    File.WriteAllLines(temporary, lines, new UTF8Encoding(false));
                    if (File.Exists(_path)) File.Replace(temporary, _path, null);
                    else File.Move(temporary, _path);
                }
                finally
                {
                    if (File.Exists(temporary)) File.Delete(temporary);
                }
            }
            return normalized;
        }
    }
}
