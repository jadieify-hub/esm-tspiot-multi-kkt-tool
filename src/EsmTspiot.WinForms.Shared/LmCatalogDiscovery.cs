using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.NetworkInformation;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Security;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32;
using EsmTspiot.Shared.Logging;
using EsmTspiot.Shared.Models;
using EsmTspiot.Shared.Services;

namespace EsmTspiot.WinForms.Shared
{
    internal sealed class LmCatalogDiscovery
    {
        private static readonly HttpClient StatusClient = new HttpClient(new HttpClientHandler
        {
            AllowAutoRedirect = false,
            UseCookies = false,
            UseProxy = false
        })
        {
            Timeout = TimeSpan.FromSeconds(4),
            MaxResponseContentBufferSize = 128 * 1024
        };

        private readonly LmCatalogAddressStore _store;

        internal LmCatalogDiscovery() : this(LmCatalogAddressStore.CreateDefault()) { }

        internal LmCatalogDiscovery(LmCatalogAddressStore store)
        {
            _store = store;
        }

        internal async Task<LmCatalogResult> DiscoverAsync(IEnumerable<LmCatalogReference> references,
            Func<string, LmGatewayCredentials> credentialsForEndpoint, CancellationToken cancellation,
            IProgress<LmCatalogResult> progress = null, string onlyEndpoint = null)
        {
            LmCatalogReference[] links = references == null ? new LmCatalogReference[0] : references.ToArray();
            LmCatalogResult result = await Task.Run(() => ReadSources(links, cancellation), cancellation);
            if (progress != null)
                progress.Report(new LmCatalogResult
                {
                    Entries = result.Entries.Select(item => item.Copy()).ToList(),
                    Issues = result.Issues
                });
            if (result.Entries.Count == 0) return result;

            var credentials = new Dictionary<string, LmGatewayCredentials>(StringComparer.Ordinal);
            foreach (LmCatalogEntry item in result.Entries)
            {
                if (onlyEndpoint != null && item.Endpoint != onlyEndpoint) continue;
                if (string.IsNullOrEmpty(item.Endpoint) || item.ServiceState == "Служба остановлена")
                    continue;
                LmGatewayCredentials value = credentialsForEndpoint == null ? null : credentialsForEndpoint(item.Endpoint);
                if (value == null && !string.IsNullOrEmpty(item.ServiceName) &&
                    item.Endpoint.StartsWith(LocalModuleTargetAddress.Local + ":", StringComparison.Ordinal))
                    value = LmGatewayCredentialDefaults.Create();
                credentials.Add(item.Endpoint, value);
            }
            using (var slots = new SemaphoreSlim(6))
            {
                await Task.WhenAll(result.Entries.Where(item => !string.IsNullOrEmpty(item.Endpoint) &&
                    credentials.ContainsKey(item.Endpoint)).Select(item =>
                    CheckEntryAsync(item, credentials[item.Endpoint], slots, cancellation))).ConfigureAwait(false);
            }
            return result;
        }

        private LmCatalogResult ReadSources(LmCatalogReference[] references, CancellationToken cancellation)
        {
            var issues = new List<string>();
            var local = new List<LmCatalogEntry>();
            IList<string> saved = new string[0];
            ReadSource(issues, "Список сохранённых адресов", () => { saved = _store.Load(); });

            var reader = new ReadOnlyWindowsServiceReader();
            var services = new Dictionary<string, ReadOnlyWindowsService>(StringComparer.OrdinalIgnoreCase);
            Func<string, ReadOnlyWindowsService> service = name =>
            {
                cancellation.ThrowIfCancellationRequested();
                ReadOnlyWindowsService value;
                if (!services.TryGetValue(name, out value)) services.Add(name, value = reader.Query(name));
                return value;
            };

            LocalModuleMsiOperatorInventorySnapshot msi = null;
            ReadSource(issues, "Инвентарь MSI", () =>
            {
                msi = new LocalModuleMsiOperatorInventoryReader(name => service(name) != null).Read();
            });
            ReadSource(issues, "Службы ЛМ ЧЗ", () => ReadMsiServices(local, issues, service, msi));

            ReadSource(issues, "Инвентарь управляемых ЛМ", () =>
            {
                ManagedLocalModuleInventorySnapshot managed = new ManagedLocalModuleInventoryReader().Read();
                foreach (ManagedLocalModuleAssignment module in managed.Modules)
                {
                    ReadSource(issues, module.InstanceId, () =>
                    {
                        string id = module.InstanceId;
                        if (id.Length != 28 || !id.StartsWith("lmi-", StringComparison.Ordinal) ||
                            id.Skip(4).Any(value => !Uri.IsHexDigit(value)))
                            throw new InvalidDataException("Идентификатор ЛМ не соответствует схеме службы.");
                        ReadOnlyWindowsService api = service("krs-lm-api-" + id.Substring(4));
                        if (api == null) return;
                        string ini = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
                            "KRS", "MultiKKT", "LocalModules", module.InstanceId, "config", "regime-local.ini");
                        local.Add(CreateLocalEntry(api, "Инвентарь MultiKKT", module.InstanceId,
                            module.Inn, module.RuntimeVersion, new[] { ini }, issues));
                    });
                }
            });
            return new LmCatalogResult { Entries = LmCatalog.Merge(local, saved, references), Issues = issues };
        }

        private static void ReadMsiServices(List<LmCatalogEntry> local, List<string> issues,
            Func<string, ReadOnlyWindowsService> service, LocalModuleMsiOperatorInventorySnapshot msi)
        {
            for (int ordinal = 0; ordinal <= LocalModuleMsiIdentity.MaximumCloneOrdinal; ordinal++)
            {
                string name = LocalModuleMsiIdentity.ApiServiceName(ordinal);
                ReadSource(issues, name, () =>
                {
                    ReadOnlyWindowsService api = service(name);
                    if (api == null) return;
                    LocalModuleMsiInventoryItem item = msi == null ? null :
                        msi.Items.FirstOrDefault(entry => entry.CloneOrdinal == ordinal);
                    bool managed = item != null && item.InstalledByApplication &&
                        msi.InstalledModuleInns.Contains(item.Inn);
                    bool server = item != null && LocalModuleServerKey.IsServerKey(item.Inn);
                    string registeredRoot = ordinal == 0 && msi != null ? msi.BaseInventory.InstallDirectory : null;
                    string root = item != null ? item.InstallRoot : registeredRoot;
                    string origin = managed ? (server ? "Сервер MultiKKT" : "Инвентарь MultiKKT") :
                        (ordinal == 0 ? "Штатная служба" : "Сторонняя установка");
                    local.Add(CreateLocalEntry(api, origin, managed ? "msi:" + item.Inn + ":" + name : null,
                        item == null ? null : item.Inn, null, ServiceConfigCandidates(api, root), issues));
                });
            }
        }

        private static LmCatalogEntry CreateLocalEntry(ReadOnlyWindowsService api, string origin,
            string instanceId, string inventoryInn, string version, IEnumerable<string> configs, List<string> issues)
        {
            var entry = new LmCatalogEntry
            {
                Origin = origin,
                ServiceName = api.ServiceName,
                InstanceId = instanceId,
                InventoryInn = LmCatalog.IsRealInn(inventoryInn) ? inventoryInn : null,
                Version = version,
                ServiceState = api.State == 4 ? "Служба запущена" :
                    api.State == 1 ? "Служба остановлена" : "Служба меняет состояние"
            };
            ReadSource(issues, api.ServiceName + ", настройки API", () =>
            {
                string config = configs.FirstOrDefault(path => IsLocalPath(path) && File.Exists(path));
                if (config == null)
                    throw new InvalidDataException("Конфигурация API не найдена.");
                using (var stream = new FileStream(config, FileMode.Open, FileAccess.Read,
                    FileShare.ReadWrite | FileShare.Delete))
                using (var reader = new StreamReader(stream))
                {
                    int port;
                    if (stream.Length > 128 * 1024 || !TryReadApiPort(reader, out port))
                        throw new InvalidDataException("Порт API не прочитан.");
                    entry.Endpoint = LocalModuleTargetAddress.Key(LocalModuleTargetAddress.Local, port);
                }
            });
            return entry;
        }

        private static IEnumerable<string> ServiceConfigCandidates(ReadOnlyWindowsService api, string inventoryRoot)
        {
            using (RegistryKey parameters = Registry.LocalMachine.OpenSubKey(
                @"SYSTEM\CurrentControlSet\Services\" + api.ServiceName + @"\Parameters", false))
            {
                if (parameters != null)
                {
                    string directory = parameters.GetValue("AppDirectory") as string;
                    if (IsLocalPath(directory))
                    {
                        yield return Path.Combine(directory, "etc", "local.ini");
                        yield return Path.Combine(directory, "regime", "etc", "local.ini");
                    }
                }
            }
            string executable = Environment.ExpandEnvironmentVariables((api.ImagePath ?? "").Trim());
            int end = executable.StartsWith("\"", StringComparison.Ordinal) ? executable.IndexOf('"', 1) :
                executable.IndexOf(".exe", StringComparison.OrdinalIgnoreCase) + 4;
            if (end > 3)
            {
                string image = executable.Substring(0, end).TrimStart('"');
                if (IsLocalPath(image))
                {
                    string directory = Path.GetDirectoryName(image);
                    yield return Path.Combine(directory, "etc", "local.ini");
                    string root = Path.GetDirectoryName(directory);
                    if (root != null) yield return Path.Combine(root, "regime", "etc", "local.ini");
                }
            }
            if (IsLocalPath(inventoryRoot))
                yield return Path.Combine(inventoryRoot, "regime", "etc", "local.ini");
        }

        private static bool IsLocalPath(string path)
        {
            return !string.IsNullOrEmpty(path) && path.Length > 3 && path[1] == ':' &&
                (path[2] == '\\' || path[2] == '/');
        }

        internal static bool TryReadApiPort(TextReader reader, out int port)
        {
            bool apiSection = false;
            port = 0;
            string line;
            while ((line = reader.ReadLine()) != null)
            {
                int comment = line.IndexOfAny(new[] { ';', '#' });
                if (comment >= 0) line = line.Substring(0, comment);
                line = line.Trim();
                if (line.Length == 0) continue;
                if (line[0] == '[' && line[line.Length - 1] == ']')
                {
                    apiSection = string.Equals(line.Substring(1, line.Length - 2).Trim(), "api",
                        StringComparison.OrdinalIgnoreCase);
                    continue;
                }
                int equals = line.IndexOf('=');
                if (apiSection && equals > 0 && string.Equals(line.Substring(0, equals).Trim(), "port",
                    StringComparison.OrdinalIgnoreCase) &&
                    !int.TryParse(line.Substring(equals + 1).Trim(), NumberStyles.None, CultureInfo.InvariantCulture,
                        out port))
                    port = 0;
            }
            return port >= 1 && port <= 65535;
        }

        internal static bool IsSourceError(Exception ex)
        {
            return ex is IOException || ex is InvalidDataException || ex is UnauthorizedAccessException || ex is SecurityException ||
                ex is Win32Exception || ex is ArgumentException || ex is SerializationException ||
                ex is System.Xml.XmlException || ex is NetworkInformationException;
        }

        private static void ReadSource(List<string> issues, string source, Action read)
        {
            try { read(); }
            catch (Exception ex)
            {
                if (!IsSourceError(ex)) throw;
                issues.Add(source + " — не удалось прочитать.");
            }
        }

        private static async Task CheckEntryAsync(LmCatalogEntry item, LmGatewayCredentials credentials,
            SemaphoreSlim slots, CancellationToken cancellation)
        {
            await slots.WaitAsync(cancellation).ConfigureAwait(false);
            try
            {
                await CheckStatusAsync(item, credentials, cancellation).ConfigureAwait(false);
            }
            finally
            {
                slots.Release();
            }
        }

        private static async Task CheckStatusAsync(LmCatalogEntry item, LmGatewayCredentials credentials,
            CancellationToken cancellation)
        {
            try
            {
                string[] paths = { "/api/v2/status", "/api/v1/status" };
                foreach (string path in paths)
                {
                    using (var request = new HttpRequestMessage(HttpMethod.Get, "http://" + item.Endpoint + path))
                    {
                        string basic = null;
                        if (credentials != null && !string.IsNullOrEmpty(credentials.Login))
                        {
                            basic = Convert.ToBase64String(Encoding.UTF8.GetBytes(
                                credentials.Login + ":" + credentials.Password));
                            request.Headers.Authorization = new AuthenticationHeaderValue("Basic", basic);
                        }
                        long traceId = FieldTrace.BeginHttp("LmCatalog.Status",
                            item.InstanceId ?? item.InventoryInn, "GET",
                            request.RequestUri.AbsoluteUri, null,
                            basic == null ? null : new[] { basic });
                        int statusCode = 0;
                        string reasonPhrase = null;
                        string responseBody = null;
                        string outcome = "completed";
                        Exception traceError = null;
                        try
                        {
                            using (HttpResponseMessage reply = await StatusClient.SendAsync(request, cancellation).ConfigureAwait(false))
                            {
                                statusCode = (int)reply.StatusCode;
                                reasonPhrase = reply.ReasonPhrase;
                                if (reply.StatusCode == HttpStatusCode.NotFound ||
                                    reply.StatusCode == HttpStatusCode.MethodNotAllowed)
                                {
                                    if (traceId != 0)
                                        responseBody = await TryReadTraceBodyAsync(reply).ConfigureAwait(false);
                                    continue;
                                }
                                if (reply.StatusCode == HttpStatusCode.Unauthorized || reply.StatusCode == HttpStatusCode.Forbidden)
                                {
                                    if (traceId != 0)
                                        responseBody = await TryReadTraceBodyAsync(reply).ConfigureAwait(false);
                                    item.RequiresCredentials = true;
                                    item.CheckIssue = "Требуются учётные данные ЛМ";
                                }
                                else if (!reply.IsSuccessStatusCode)
                                {
                                    if (traceId != 0)
                                        responseBody = await TryReadTraceBodyAsync(reply).ConfigureAwait(false);
                                    item.CheckIssue = "API вернул HTTP " + (int)reply.StatusCode;
                                }
                                else if (traceId == 0)
                                {
                                    using (Stream stream = await reply.Content.ReadAsStreamAsync().ConfigureAwait(false))
                                        if (!ReadStatus(stream, item))
                                            item.CheckIssue = "Ответ API не соответствует статусу ЛМ";
                                }
                                else
                                {
                                    byte[] payload = await reply.Content.ReadAsByteArrayAsync().ConfigureAwait(false);
                                    responseBody = Encoding.UTF8.GetString(payload);
                                    using (Stream stream = new MemoryStream(payload))
                                        if (!ReadStatus(stream, item))
                                            item.CheckIssue = "Ответ API не соответствует статусу ЛМ";
                                }
                                return;
                            }
                        }
                        catch (OperationCanceledException ex)
                        {
                            outcome = cancellation.IsCancellationRequested ? "cancelled" : "timeout";
                            traceError = ex;
                            throw;
                        }
                        catch (Exception ex)
                        {
                            outcome = "exception";
                            traceError = ex;
                            throw;
                        }
                        finally
                        {
                            if (traceId != 0)
                            {
                                string unavailable = responseBody != null ? null :
                                    (statusCode == 0 ? "ответ не получен" : "тело ответа недоступно");
                                FieldTrace.EndHttp(traceId, statusCode, reasonPhrase, responseBody,
                                    outcome, traceError, unavailable);
                            }
                        }
                    }
                }
                item.CheckIssue = "Интерфейс статуса ЛМ не найден";
            }
            catch (OperationCanceledException)
            {
                cancellation.ThrowIfCancellationRequested();
                item.CheckIssue = "ЛМ не ответил вовремя";
            }
            catch (HttpRequestException)
            {
                item.CheckIssue = "API ЛМ недоступен";
            }
            catch (Exception ex)
            {
                if (!IsSourceError(ex)) throw;
                item.CheckIssue = "Не удалось прочитать статус ЛМ";
            }
        }

        private static async Task<string> TryReadTraceBodyAsync(HttpResponseMessage reply)
        {
            try
            {
                if (reply == null || reply.Content == null) return string.Empty;
                byte[] payload = await reply.Content.ReadAsByteArrayAsync().ConfigureAwait(false);
                return Encoding.UTF8.GetString(payload);
            }
            catch
            {
                return null;
            }
        }

        internal static bool ReadStatus(Stream stream, LmCatalogEntry item)
        {
            var status = (StatusResponse)new DataContractJsonSerializer(typeof(StatusResponse)).ReadObject(stream);
            if (status == null || string.IsNullOrWhiteSpace(status.Version) || string.IsNullOrWhiteSpace(status.Status))
                return false;

            item.IsAvailable = true;
            item.ObservedAt = DateTimeOffset.UtcNow;
            item.Inn = LmCatalog.IsRealInn(status.Inn) ? status.Inn : null;
            item.Version = status.Version;
            item.ApiState = status.Status;
            item.ApiInstanceId = status.Instance;
            if (status.LastSync > 0 && status.LastSync <= 253402300799999)
                item.LastSync = new DateTimeOffset(1970, 1, 1, 0, 0, 0, TimeSpan.Zero).AddMilliseconds(status.LastSync);
            return true;
        }

        [DataContract]
        private sealed class StatusResponse
        {
            [DataMember(Name = "version")] public string Version { get; set; }
            [DataMember(Name = "status")] public string Status { get; set; }
            [DataMember(Name = "inn")] public string Inn { get; set; }
            [DataMember(Name = "inst")] public string Instance { get; set; }
            [DataMember(Name = "lastSync")] public long LastSync { get; set; }
        }
    }
}
