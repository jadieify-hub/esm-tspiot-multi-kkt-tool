using System;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Runtime.Serialization.Json;
using System.Security;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Xml;
using EsmTspiot.Shared.Models;
using EsmTspiot.Shared.Services;
using Microsoft.Win32;

namespace EsmTspiot.WinForms.Shared
{
    internal sealed class GuidedControllerProof
    {
        internal string ExpectedController { get; set; }
        internal string EsmController { get; set; }
        internal string ControllerTarget { get; set; }
        internal string ServiceState { get; set; }
        internal string ServiceDetails { get; set; }
        internal string Note { get; set; }
    }

    public sealed partial class LmGatewayPage
    {
        internal Func<LmGatewayKkt, CancellationToken, bool, LmGatewayReadbackObservation, Task<GuidedControllerProof>>
            GuidedProofReader { get; set; }

        private Task<GuidedControllerProof> ReadGuidedProofAsync(
            LmGatewayKkt kkt, CancellationToken cancellation, bool checkDriver = true,
            LmGatewayReadbackObservation identity = null)
        {
            if (GuidedProofReader != null)
                return GuidedProofReader(kkt, cancellation, checkDriver, identity);
            return ReadGuidedProofCoreAsync(kkt, cancellation, checkDriver, identity);
        }

        private async Task<GuidedControllerProof> ReadGuidedProofCoreAsync(
            LmGatewayKkt kkt, CancellationToken cancellation, bool checkDriver = true,
            LmGatewayReadbackObservation identity = null)
        {
            var proof = new GuidedControllerProof();
            string serial;
            Uri esm;
            string baseUrl = (_baseUrlProvider() ?? string.Empty).Trim();
            if (kkt == null || !kkt.RegistrationConfirmed ||
                !EsmInstanceServiceIdentity.TryParseName(
                    EsmInstanceServiceIdentity.Prefix + kkt.KktSerial, out serial) ||
                serial != kkt.InstanceId || !Uri.TryCreate(baseUrl, UriKind.Absolute, out esm) ||
                (esm.Scheme != Uri.UriSchemeHttp && esm.Scheme != Uri.UriSchemeHttps))
            {
                proof.Note = "Требуется подтверждённая регистрация ККТ в выбранном ЕСМ.";
                return proof;
            }

            if (esm.IsLoopback)
                await Task.Run(() => ReadGuidedLocalController(kkt, proof), cancellation);

            ApiResponse instance = await _apiClient.GetInstanceAsync(baseUrl, serial, cancellation);
            KktInstanceDetails details;
            if (instance != null && !instance.IsSuccess && TspiotErrorDecoder.ContainsErrorCode(instance.ResponseBody, 2003))
            {
                if (checkDriver)
                {
                    var fresh = await ReadDiagnosticKktAsync(baseUrl, serial, cancellation);
                    if (!SameRegisteredKkt(kkt, fresh)) throw new InvalidOperationException("Реквизиты ККТ изменились.");
                }
                // A second VCOM scan would disconnect the selected KKT during manual initialization.
                else if (identity == null || !identity.IsAvailable || !identity.IdentityMatches ||
                    identity.KktSerial != serial || identity.KktInn != kkt.KktInn)
                {
                    proof.Note = "ДККТ недоступен. ЕСМ не подтвердил номер и ИНН кассы.";
                    return proof;
                }
            }
            else if (instance == null || !instance.IsSuccess ||
                !InstanceDetailsParser.TryParse(instance.ResponseBody, out details) ||
                !details.IsRegistered || !details.HasCompleteRegistrationData ||
                details.RegistrationData.KktSerial != serial ||
                details.RegistrationData.KktInn != kkt.KktInn ||
                (!string.IsNullOrEmpty(kkt.FnSerial) && details.RegistrationData.FnSerial != kkt.FnSerial))
            {
                proof.Note = "Не удалось подтвердить реквизиты кассы текущим ответом ЕСМ.";
                return proof;
            }

            ApiResponse settings = await _apiClient.GetSettingsAsync(baseUrl, serial, cancellation);
            string fromApi = settings != null && settings.IsSuccess
                ? ReadGuidedSettingsController(settings.ResponseBody) : null;
            string fromFile = esm.IsLoopback
                ? await Task.Run(() => ReadGuidedEsmConfigController(serial), cancellation)
                : null;
            if (fromApi != null && fromFile != null && fromApi != fromFile)
            {
                proof.Note = "Ответ ЕСМ указывает " + fromApi +
                    ", конфигурация экземпляра указывает " + fromFile + ".";
                return proof;
            }
            proof.EsmController = fromApi ?? fromFile;
            proof.Note = fromApi != null
                ? "Контроллер указан в ответе ЕСМ."
                : fromFile != null
                    ? "Контроллер указан в конфигурации экземпляра ЕСМ."
                    : "В доступных настройках ЕСМ адрес контроллера не подтверждён.";
            if (proof.ControllerTarget != null)
                proof.Note += " Адрес ЛМ прочитан из конфигурации службы контроллера.";
            return proof;
        }

        private static void ReadGuidedLocalController(LmGatewayKkt kkt, GuidedControllerProof proof)
        {
            try
            {
                DirectControllerProvisioningItemRequest assignment = null;
                foreach (var item in new DirectControllerOperatorInventoryReader().ReadRemovalItems())
                {
                    if (item.KktSerial != kkt.KktSerial) continue;
                    if (assignment != null || item.Inn != kkt.KktInn) return;
                    assignment = item;
                }
                if (assignment == null) return;

                int grpcPort = DirectControllerIdentity.GrpcPortForOrdinal(assignment.Ordinal);
                proof.ExpectedController = LocalModuleTargetAddress.Key(null, grpcPort);
                string serviceName = DirectControllerIdentity.ServiceNameForOrdinal(assignment.Ordinal);
                proof.ServiceDetails = serviceName + "   ·   REST " + DirectControllerIdentity.RestPortForOrdinal(assignment.Ordinal);
                var service = new ReadOnlyWindowsServiceReader().Query(serviceName);
                if (service == null)
                {
                    proof.ServiceState = "Служба не найдена";
                    return;
                }

                string officialPath = LmControllerFileIdentity.GetOfficialControllerPath();
                string image = (service.ImagePath ?? string.Empty).Trim().Trim('"');
                if (!Path.IsPathRooted(image) ||
                    !string.Equals(Path.GetFullPath(image), Path.GetFullPath(officialPath), StringComparison.OrdinalIgnoreCase) ||
                    !LmControllerFileIdentity.IsSupportedController(officialPath))
                    return;

                string programData = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
                if (string.IsNullOrEmpty(programData)) return;
                string environmentRoot = assignment.Ordinal == 1
                    ? programData
                    : Path.Combine(programData, "KRS", "MultiKKT", "DirectControllers", "Profiles",
                        "controller-" + assignment.Ordinal.ToString(CultureInfo.InvariantCulture));
                if (!GuidedServiceUsesProfile(serviceName, assignment.Ordinal, environmentRoot)) return;

                proof.ServiceState = service.State == 4 ? "Работает"
                    : service.State == 1 ? "Остановлена" : "Переходное состояние";
                string source = ReadGuidedConfig(Path.Combine(environmentRoot, "ESP", "lmcontroller", "config.yml"));
                proof.ControllerTarget = ReadGuidedControllerTarget(source, grpcPort);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            catch (SecurityException) { }
            catch (Win32Exception) { }
            catch (ArgumentException) { }
        }

        private static bool GuidedServiceUsesProfile(string service, int ordinal, string expectedRoot)
        {
            using (var machine = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64))
            using (var key = machine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\" + service, false))
            {
                if (key == null) return false;
                string profile = null;
                var values = key.GetValue("Environment", null, RegistryValueOptions.DoNotExpandEnvironmentNames);
                if (values != null && !(values is string[])) return false;
                foreach (string value in (string[])values ?? new string[0])
                {
                    const string prefix = "ProgramData=";
                    if (!value.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) continue;
                    if (profile != null) return false;
                    profile = value.Substring(prefix.Length);
                }
                return profile == null ? ordinal == 1 : Path.IsPathRooted(profile) &&
                    string.Equals(Path.GetFullPath(profile), expectedRoot, StringComparison.OrdinalIgnoreCase);
            }
        }

        private static string ReadGuidedEsmConfigController(string serial)
        {
            try
            {
                string root = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
                if (string.IsNullOrEmpty(root)) return null;
                return ReadGuidedYamlEsmController(ReadGuidedConfig(
                    Path.Combine(root, "ESP", "ESM", "um", "config_" + serial + ".yml")));
            }
            catch (IOException) { return null; }
            catch (UnauthorizedAccessException) { return null; }
            catch (SecurityException) { return null; }
            catch (DecoderFallbackException) { return null; }
        }

        private static string ReadGuidedConfig(string path)
        {
            var file = new FileInfo(path);
            if (!file.Exists || file.Length > 1024 * 1024 ||
                (file.Attributes & FileAttributes.ReparsePoint) != 0)
                return null;
            return File.ReadAllText(path, new UTF8Encoding(false, true));
        }

        internal static string ReadGuidedSettingsController(string body)
        {
            if (string.IsNullOrWhiteSpace(body) || body.Length > 1024 * 1024) return null;
            try
            {
                var document = new XmlDocument { XmlResolver = null };
                using (var json = JsonReaderWriterFactory.CreateJsonReader(
                    Encoding.UTF8.GetBytes(body), new XmlDictionaryReaderQuotas()))
                    document.Load(json);

                XmlElement settings = GuidedJsonField(document.DocumentElement, "settings", "object");
                XmlElement controller = GuidedJsonField(settings, "ldbControl", "object");
                XmlElement url = GuidedJsonField(controller, "url", "string");
                XmlElement port = GuidedJsonField(controller, "gRPCPort", "number", "string");
                return url == null || port == null ? null : NormalizeGuidedEndpoint(url.InnerText, port.InnerText);
            }
            catch (XmlException) { return null; }
            catch (FormatException) { return null; }
        }

        private static XmlElement GuidedJsonField(XmlElement parent, string name, string type, string otherType = null)
        {
            if (parent == null || parent.GetAttribute("type") != "object") return null;
            XmlElement found = null;
            foreach (XmlNode child in parent.ChildNodes)
            {
                XmlElement field = child as XmlElement;
                if (field == null || field.Name != name) continue;
                if (found != null) throw new FormatException();
                found = field;
            }
            if (found == null) return null;
            string actualType = found.GetAttribute("type");
            return actualType == type || actualType == otherType ? found : null;
        }

        internal static string ReadGuidedControllerTarget(string source, int expectedGrpcPort)
        {
            try
            {
                string[] lines = GuidedYamlLines(source);
                GuidedYamlField settings = FindGuidedYamlField(lines, GuidedYamlField.Root, "settings");
                GuidedYamlField common = FindGuidedYamlField(lines, settings, "common");
                string grpc = GuidedYamlValue(lines, common, "gRPCPort");
                if (grpc != expectedGrpcPort.ToString(CultureInfo.InvariantCulture)) return null;
                return GuidedYamlEndpoint(lines, settings, "lmConfig", "port");
            }
            catch (FormatException) { return null; }
        }

        internal static string ReadGuidedYamlEsmController(string source)
        {
            try
            {
                string[] lines = GuidedYamlLines(source);
                GuidedYamlField settings = FindGuidedYamlField(lines, GuidedYamlField.Root, "settings");
                GuidedYamlField standard = FindGuidedYamlField(lines, settings, "ldbControl");
                GuidedYamlField defaults = FindGuidedYamlField(lines, GuidedYamlField.Root, "defaultconfig");
                GuidedYamlField nestedSettings = FindGuidedYamlField(lines, defaults, "settings");
                GuidedYamlField nested = FindGuidedYamlField(lines, nestedSettings, "ldbControl");
                if (standard != null && nested != null) return null;
                GuidedYamlField controller = standard ?? nested;
                return NormalizeGuidedEndpoint(GuidedYamlValue(lines, controller, "url"),
                    GuidedYamlValue(lines, controller, "gRPCPort"));
            }
            catch (FormatException) { return null; }
        }

        private static string[] GuidedYamlLines(string source)
        {
            string[] lines = (source ?? string.Empty).Split('\n');
            bool documentStarted = false;
            foreach (string line in lines)
            {
                string text = StripGuidedYamlComment(line);
                if (text.Length == 0) continue;
                if ((text == "---" && documentStarted) || text == "...") throw new FormatException();
                documentStarted = true;
            }
            return lines;
        }

        private static string GuidedYamlEndpoint(string[] lines, GuidedYamlField parent, string key, string portKey)
        {
            GuidedYamlField field = FindGuidedYamlField(lines, parent, key);
            return NormalizeGuidedEndpoint(GuidedYamlValue(lines, field, "url"),
                GuidedYamlValue(lines, field, portKey));
        }

        private static GuidedYamlField FindGuidedYamlField(string[] lines, GuidedYamlField parent, string key)
        {
            if (parent == null || parent.Value.Length != 0) return null;
            int childIndent = -1;
            GuidedYamlField found = null;
            for (int index = parent.Line + 1; index < lines.Length; index++)
            {
                string raw = lines[index];
                string text = StripGuidedYamlComment(raw);
                if (text.Length == 0 || text == "---") continue;
                int indent = raw.Length - raw.TrimStart(' ').Length;
                if (raw[indent] == '\t') throw new FormatException();
                if (indent <= parent.Indent) break;
                if (childIndent < 0) childIndent = indent;
                if (indent > childIndent) continue;
                if (indent < childIndent) throw new FormatException();
                int colon = text.IndexOf(':');
                if (colon < 1) continue;
                string name = UnquoteGuidedYaml(text.Substring(0, colon).TrimEnd());
                if (name == "<<") throw new FormatException();
                if (name != key) continue;
                if (found != null) throw new FormatException();
                found = new GuidedYamlField(index, indent, text.Substring(colon + 1).Trim());
            }
            return found;
        }

        private static string StripGuidedYamlComment(string value)
        {
            char quote = '\0';
            for (int index = 0; index < value.Length; index++)
            {
                char current = value[index];
                if (quote != '\0')
                {
                    if (current == quote) quote = '\0';
                    continue;
                }
                if (current == '\'' || current == '"') quote = current;
                if (current == '#' && (index == 0 || char.IsWhiteSpace(value[index - 1])))
                    return value.Substring(0, index).Trim();
            }
            return value.Trim();
        }

        private static string GuidedYamlValue(string[] lines, GuidedYamlField parent, string key)
        {
            GuidedYamlField field = FindGuidedYamlField(lines, parent, key);
            return field == null ? null : UnquoteGuidedYaml(field.Value);
        }

        private static string UnquoteGuidedYaml(string value)
        {
            if (value.Length == 0) return null;
            char first = value[0];
            if (first != '\'' && first != '"') return value;
            return value.Length > 1 && value[value.Length - 1] == first
                ? value.Substring(1, value.Length - 2) : null;
        }

        private static string NormalizeGuidedEndpoint(string host, string portText)
        {
            if (string.IsNullOrWhiteSpace(host)) return null;
            string address = host.Trim();
            if (address.StartsWith("http://", StringComparison.OrdinalIgnoreCase))
                address = address.Substring("http://".Length).TrimEnd('/');
            else if (address.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                address = address.Substring("https://".Length).TrimEnd('/');
            int port;
            return LocalModuleTargetAddress.IsValidRemoteHost(address) &&
                int.TryParse(portText, NumberStyles.None, CultureInfo.InvariantCulture, out port) &&
                port > 0 && port <= 65535
                ? LocalModuleTargetAddress.Key(address.ToLowerInvariant(), port) : null;
        }

        private sealed class GuidedYamlField
        {
            internal static readonly GuidedYamlField Root = new GuidedYamlField(-1, -1, string.Empty);

            internal GuidedYamlField(int line, int indent, string value)
            {
                Line = line;
                Indent = indent;
                Value = value;
            }

            internal readonly int Line;
            internal readonly int Indent;
            internal readonly string Value;
        }
    }
}
