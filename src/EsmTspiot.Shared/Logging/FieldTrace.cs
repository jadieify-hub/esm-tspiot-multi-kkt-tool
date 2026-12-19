using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace EsmTspiot.Shared.Logging
{
    public static class FieldTrace
    {
        private static readonly object Sync = new object();
        private static readonly Dictionary<long, PendingRequest> Pending =
            new Dictionary<long, PendingRequest>();
        private static FileLogSink _main;
        private static string _httpLogPath = string.Empty;
        private static long _nextRequestId;

        private static readonly string[] ExtraSensitiveKeys =
        {
            "pwd", "passwd", "passphrase",
            "credential", "credentials", "auth", "x-auth", "user", "username",
            "access_token", "refresh_token", "id_token", "auth_token", "session_token",
            "accessToken", "refreshToken", "idToken", "authToken", "sessionToken",
            "api_key", "api-key", "x-api-key",
            "client_secret", "clientSecret", "secret_key", "secretKey",
            "private_key", "privateKey", "private-key",
            "cert_key", "certKey", "certificate_key", "certificateKey",
            "certificate", "cert", "pem", "pfx", "p12", "pkcs12",
            "cert_password", "certPassword",
            "cookie", "cookies", "set-cookie",
            "session", "sessionid", "session_id", "sid",
            "signature", "sig", "key"
        };

        private static readonly Regex PemBlockPattern = new Regex(
            @"-----BEGIN [A-Z0-9 ]*-----[\s\S]*?(?:-----END [A-Z0-9 ]*-----|$)",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);

        private static readonly Regex BearerValuePattern = new Regex(
            @"(?i)(\bBearer\s+)[A-Za-z0-9\-._~+/]+=*",
            RegexOptions.Compiled);

        private static readonly Regex BasicValuePattern = new Regex(
            @"(?i)(\bBasic\s+)[A-Za-z0-9+/=]{4,}",
            RegexOptions.Compiled);

        private static readonly Regex JwtPattern = new Regex(
            @"(?<![A-Za-z0-9_-])eyJ[A-Za-z0-9_-]{4,}\.[A-Za-z0-9_-]{4,}\.[A-Za-z0-9_-]*",
            RegexOptions.Compiled);

        private static readonly Regex Gs1MarkPattern = new Regex(
            @"(?<![0-9A-Za-z])01[0-9]{14}21[^\s""'<>\\]{1,64}",
            RegexOptions.Compiled);

        private static readonly Regex Base64CandidatePattern = new Regex(
            @"(?<![A-Za-z0-9+/=])[A-Za-z0-9+/]{20,}={0,2}(?![A-Za-z0-9+/=])",
            RegexOptions.Compiled);

        private static readonly Regex UrlUserInfoPattern = new Regex(
            @"(?i)\b([a-z][a-z0-9+.-]*://)[^/\s@]+@",
            RegexOptions.Compiled);

        private static readonly Regex CookieHeaderPattern = new Regex(
            @"(?im)(?<prefix>\b(?:set-cookie|cookie)\s*:\s*)[^\r\n]+",
            RegexOptions.Compiled);

        private static readonly Regex StandaloneKeyPattern = new Regex(
            @"(?<![A-Za-z0-9_-])(?:sk|rk)-[A-Za-z0-9_-]{16,}|(?<![A-Za-z0-9_])gh[pousr]_[A-Za-z0-9]{20,}|(?<![A-Za-z0-9_])AIza[0-9A-Za-z_-]{20,}|(?<![A-Za-z0-9_])AKIA[0-9A-Z]{16}",
            RegexOptions.Compiled);

        private static readonly Regex PlainExtraKeyPattern = BuildPlainExtraKeyPattern();
        private static readonly Regex QuotedExtraKeyPattern = BuildQuotedExtraKeyPattern();

        private static readonly Regex JsonStringTokenPattern = new Regex(
            @"""(?:\\.|[^""\\])*""",
            RegexOptions.Compiled);

        private static readonly Regex EscapedJsonKeyHint = new Regex(
            @"\\""[^""\\]{1,80}\\""\s*:",
            RegexOptions.Compiled);

        public static string HttpLogPath
        {
            get
            {
                lock (Sync)
                {
                    return _httpLogPath ?? string.Empty;
                }
            }
        }

        public static void Start(FileLogSink main)
        {
            string httpPath = string.Empty;
            lock (Sync)
            {
                _main = main;
                _nextRequestId = 0;
                Pending.Clear();
                if (main != null && !string.IsNullOrEmpty(main.LogFilePath))
                    httpPath = BuildHttpLogPath(main.LogFilePath);
                _httpLogPath = httpPath;
            }

            if (string.IsNullOrEmpty(httpPath)) return;
            try
            {
                string directory = Path.GetDirectoryName(httpPath);
                if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
                using (FileStream stream = new FileStream(httpPath, FileMode.Append,
                    FileAccess.Write, FileShare.ReadWrite | FileShare.Delete))
                {
                }
            }
            catch
            {
            }
        }

        public static void Decision(string text)
        {
            try
            {
                FileLogSink main;
                lock (Sync)
                {
                    main = _main;
                }
                if (main == null) return;
                string line = "[" + Timestamp() + "] " +
                    MaskText(text ?? string.Empty, null, 0) + Environment.NewLine;
                main.TryAppend(line);
            }
            catch
            {
            }
        }

        public static string Mask(string text)
        {
            if (string.IsNullOrEmpty(text)) return text ?? string.Empty;
            try
            {
                return MaskText(text, null, 0);
            }
            catch
            {
                return "***";
            }
        }

        public static long BeginHttp(string operation, string kktId, string method, string url,
            string requestBody, string[] sensitiveValues = null)
        {
            long id = 0;
            string path = string.Empty;
            try
            {
                string[] values = CloneValues(sensitiveValues);
                lock (Sync)
                {
                    if (_main == null || string.IsNullOrEmpty(_httpLogPath)) return 0;
                    id = ++_nextRequestId;
                    path = _httpLogPath;
                    Pending[id] = new PendingRequest
                    {
                        SensitiveValues = values,
                        StartedAt = Stopwatch.GetTimestamp()
                    };
                }

                StringBuilder builder = new StringBuilder();
                AppendLogLine(builder, id,
                    "START operation=" + Inline(operation) +
                    (string.IsNullOrEmpty(kktId) ? string.Empty : " kkt=" + Inline(kktId)) +
                    " method=" + Inline(method) +
                    " url=" + MaskText(url ?? string.Empty, values, 0));
                AppendBodyLines(builder, id, "REQUEST BODY", requestBody, values);
                string block = builder.ToString();
                lock (Sync)
                {
                    if (string.Equals(_httpLogPath, path, StringComparison.OrdinalIgnoreCase))
                        AppendHttpText(path, block);
                }
                return id;
            }
            catch
            {
                if (id != 0)
                {
                    lock (Sync)
                    {
                        Pending.Remove(id);
                    }
                }
                return 0;
            }
        }

        public static void EndHttp(long requestId, int statusCode, string reasonPhrase,
            string responseBody, string outcome, Exception exception = null,
            string responseUnavailable = null)
        {
            if (requestId == 0) return;
            long endedAt = Stopwatch.GetTimestamp();
            PendingRequest pending;
            string path;
            lock (Sync)
            {
                if (!Pending.TryGetValue(requestId, out pending)) return;
                Pending.Remove(requestId);
                path = _httpLogPath;
            }

            try
            {
                if (string.IsNullOrEmpty(path)) return;
                string[] values = pending.SensitiveValues ?? new string[0];
                double elapsed = endedAt - pending.StartedAt;
                double milliseconds = elapsed * 1000.0 / Stopwatch.Frequency;
                StringBuilder builder = new StringBuilder();
                AppendLogLine(builder, requestId,
                    "END status=" + statusCode.ToString(CultureInfo.InvariantCulture) +
                    " reason=" + MaskText(reasonPhrase ?? string.Empty, values, 0) +
                    " duration_ms=" + milliseconds.ToString("0.###", CultureInfo.InvariantCulture) +
                    " outcome=" + Inline(outcome));

                if (exception != null)
                {
                    AppendLogLine(builder, requestId, "EXCEPTION: " +
                        MaskText(DescribeException(exception), values, 0)
                            .Replace("\r", " ").Replace("\n", " "));
                }

                if (responseBody == null)
                {
                    string reason = string.IsNullOrEmpty(responseUnavailable)
                        ? "тело ответа недоступно" : responseUnavailable;
                    AppendLogLine(builder, requestId,
                        "RESPONSE BODY: <недоступно/unavailable: " +
                        MaskText(reason, values, 0).Replace("\r", " ").Replace("\n", " ") + ">");
                }
                else
                {
                    AppendBodyLines(builder, requestId, "RESPONSE BODY", responseBody, values);
                }

                string block = builder.ToString();
                lock (Sync)
                {
                    if (string.Equals(_httpLogPath, path, StringComparison.OrdinalIgnoreCase))
                        AppendHttpText(path, block);
                }
            }
            catch
            {
            }
        }

        private static string BuildHttpLogPath(string mainPath)
        {
            string directory = Path.GetDirectoryName(mainPath) ?? string.Empty;
            string name = Path.GetFileNameWithoutExtension(mainPath);
            if (string.IsNullOrEmpty(name))
                name = "esm_tspiot_" + DateTime.Now.ToString("yyyyMMdd_HHmmss_fff", CultureInfo.InvariantCulture);
            return Path.Combine(directory, name + "_http.log");
        }

        private static void AppendHttpText(string path, string text)
        {
            try
            {
                if (string.IsNullOrEmpty(path)) return;
                string directory = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
                using (FileStream stream = new FileStream(path, FileMode.Append,
                    FileAccess.Write, FileShare.ReadWrite | FileShare.Delete))
                using (StreamWriter writer = new StreamWriter(stream, new UTF8Encoding(false)))
                {
                    writer.Write(text ?? string.Empty);
                }
            }
            catch
            {
            }
        }

        private static void AppendBodyLines(StringBuilder builder, long id, string label,
            string body, string[] values)
        {
            if (string.IsNullOrEmpty(body))
            {
                AppendLogLine(builder, id, label + ": <пусто/empty>");
                return;
            }

            AppendLogLine(builder, id, label + ":");
            string masked = MaskText(body, values, 0);
            string normalized = masked.Replace("\r\n", "\n").Replace('\r', '\n');
            string[] lines = normalized.Split('\n');
            for (int index = 0; index < lines.Length; index++)
                AppendLogLine(builder, id, "| " + lines[index]);
        }

        private static void AppendLogLine(StringBuilder builder, long id, string text)
        {
            builder.Append('[').Append(Timestamp()).Append("] [HTTP #")
                .Append(id.ToString(CultureInfo.InvariantCulture)).Append("] ")
                .Append(text ?? string.Empty).Append(Environment.NewLine);
        }

        private static string Timestamp()
        {
            return DateTimeOffset.Now.ToString("yyyy-MM-dd HH:mm:ss.fff zzz", CultureInfo.InvariantCulture);
        }

        private static string Inline(string value)
        {
            return (value ?? string.Empty).Replace("\r", " ").Replace("\n", " ").Trim();
        }

        private static string DescribeException(Exception exception)
        {
            StringBuilder builder = new StringBuilder();
            Exception current = exception;
            int depth = 0;
            while (current != null && depth < 8)
            {
                if (builder.Length > 0) builder.Append(" --> ");
                builder.Append(current.GetType().FullName ?? current.GetType().Name);
                builder.Append(": ").Append(current.Message ?? string.Empty);
                current = current.InnerException;
                depth++;
            }
            return builder.ToString();
        }

        private static string[] CloneValues(string[] values)
        {
            if (values == null || values.Length == 0) return new string[0];
            List<string> list = new List<string>();
            for (int index = 0; index < values.Length; index++)
                if (!string.IsNullOrEmpty(values[index])) list.Add(values[index]);
            return list.ToArray();
        }

        private static string MaskText(string text, string[] values, int depth)
        {
            if (string.IsNullOrEmpty(text)) return text ?? string.Empty;
            string masked = SensitiveDataMasker.Mask(text);
            masked = ReplaceKnownVariants(masked, values);
            if (depth >= 5) return ApplyPatternMasks(masked);

            bool nestedChanged;
            string nested = MaskNestedJsonStrings(masked, values, depth, out nestedChanged);
            if (nestedChanged)
            {
                masked = nested;
            }
            else if (EscapedJsonKeyHint.IsMatch(masked))
            {
                string decoded;
                if (TryDecodeJsonContent(masked, out decoded))
                {
                    string inner = MaskText(decoded, values, depth + 1);
                    if (!string.Equals(inner, decoded, StringComparison.Ordinal))
                        masked = EscapeJsonContent(inner);
                }
            }

            return ApplyPatternMasks(masked);
        }

        private static string MaskNestedJsonStrings(string text, string[] values, int depth,
            out bool changed)
        {
            changed = false;
            if (text.IndexOf('"') < 0) return text;
            MatchCollection matches = JsonStringTokenPattern.Matches(text);
            if (matches.Count == 0) return text;

            StringBuilder builder = new StringBuilder(text.Length);
            int copyStart = 0;
            for (int index = 0; index < matches.Count; index++)
            {
                Match match = matches[index];
                string raw = match.Value.Substring(1, match.Value.Length - 2);
                string decoded;
                if (!TryDecodeJsonContent(raw, out decoded)) continue;
                bool worthChecking = raw.IndexOf('\\') >= 0 ||
                    decoded.IndexOf('{') >= 0 || decoded.IndexOf('[') >= 0 ||
                    decoded.IndexOf('=') >= 0 || decoded.IndexOf(':') >= 0;
                if (!worthChecking) continue;
                string remasked = MaskText(decoded, values, depth + 1);
                if (string.Equals(remasked, decoded, StringComparison.Ordinal)) continue;
                builder.Append(text, copyStart, match.Index - copyStart);
                builder.Append(EscapeJsonString(remasked));
                copyStart = match.Index + match.Length;
                changed = true;
            }

            if (!changed) return text;
            if (copyStart < text.Length) builder.Append(text, copyStart, text.Length - copyStart);
            return builder.ToString();
        }

        private static string ApplyPatternMasks(string text)
        {
            if (string.IsNullOrEmpty(text)) return text ?? string.Empty;
            string masked = PemBlockPattern.Replace(text, "***");
            masked = UrlUserInfoPattern.Replace(masked, "${1}***@");
            masked = BearerValuePattern.Replace(masked, "${1}***");
            masked = BasicValuePattern.Replace(masked, "${1}***");
            masked = JwtPattern.Replace(masked, "***");
            masked = CookieHeaderPattern.Replace(masked,
                delegate(Match match) { return match.Groups["prefix"].Value + "***"; });
            masked = Gs1MarkPattern.Replace(masked, "***");
            masked = MaskBase64Markings(masked);
            masked = StandaloneKeyPattern.Replace(masked, "***");
            masked = QuotedExtraKeyPattern.Replace(masked, delegate(Match match)
            {
                return match.Groups["prefix"].Value + match.Groups["open"].Value +
                    "***" + match.Groups["close"].Value;
            });
            masked = PlainExtraKeyPattern.Replace(masked, delegate(Match match)
            {
                string prefix = match.Groups["prefix"].Value;
                string value = match.Groups["value"].Value;
                if (value.Length >= 2 &&
                    ((value[0] == '"' && value[value.Length - 1] == '"') ||
                     (value[0] == '\'' && value[value.Length - 1] == '\'')))
                    return prefix + value[0] + "***" + value[0];
                return prefix + "***";
            });
            return masked;
        }

        private static string MaskBase64Markings(string text)
        {
            if (string.IsNullOrEmpty(text)) return text;
            MatchCollection matches = Base64CandidatePattern.Matches(text);
            if (matches.Count == 0) return text;

            StringBuilder builder = new StringBuilder(text.Length);
            int copyStart = 0;
            for (int index = 0; index < matches.Count; index++)
            {
                Match match = matches[index];
                string padded = match.Value;
                int remainder = padded.Length % 4;
                if (remainder == 2) padded += "==";
                else if (remainder == 3) padded += "=";
                byte[] bytes;
                try { bytes = Convert.FromBase64String(padded); }
                catch { continue; }
                if (!Gs1MarkPattern.IsMatch(Encoding.UTF8.GetString(bytes))) continue;
                builder.Append(text, copyStart, match.Index - copyStart).Append("***");
                copyStart = match.Index + match.Length;
            }

            if (copyStart == 0) return text;
            if (copyStart < text.Length) builder.Append(text, copyStart, text.Length - copyStart);
            return builder.ToString();
        }

        private static string ReplaceKnownVariants(string text, string[] values)
        {
            if (string.IsNullOrEmpty(text) || values == null || values.Length == 0) return text;
            List<string> variants = new List<string>();
            for (int index = 0; index < values.Length; index++)
            {
                string value = values[index];
                if (string.IsNullOrEmpty(value)) continue;
                AddVariant(variants, value);
                AddVariant(variants, EscapeJsonContent(value));
                AddVariant(variants, EscapeJsonContent(EscapeJsonContent(value)));
                try
                {
                    AddVariant(variants, Uri.EscapeDataString(value));
                    AddVariant(variants, Uri.EscapeDataString(value).Replace("%20", "+"));
                }
                catch
                {
                }
            }

            variants.Sort(delegate(string left, string right)
            {
                return (right ?? string.Empty).Length.CompareTo((left ?? string.Empty).Length);
            });
            string masked = text;
            for (int index = 0; index < variants.Count; index++)
            {
                string variant = variants[index];
                if (string.IsNullOrEmpty(variant) || variant == "***") continue;
                bool numeric = IsAsciiDigits(variant);
                string escaped = Regex.Escape(variant);
                string pattern = numeric
                    ? @"(?<![0-9A-Za-z_.:/-])" + escaped + @"(?![0-9A-Za-z_.:/-])"
                    : @"(?<![0-9A-Za-z_])" + escaped + @"(?![0-9A-Za-z_])";
                RegexOptions options = variant.IndexOf('%') >= 0
                    ? RegexOptions.IgnoreCase : RegexOptions.None;
                masked = Regex.Replace(masked, pattern, "***", options);
            }
            return masked;
        }

        private static void AddVariant(List<string> variants, string value)
        {
            if (string.IsNullOrEmpty(value)) return;
            if (!variants.Contains(value)) variants.Add(value);
        }

        private static bool IsAsciiDigits(string value)
        {
            if (string.IsNullOrEmpty(value)) return false;
            for (int index = 0; index < value.Length; index++)
            {
                if (value[index] < '0' || value[index] > '9') return false;
            }
            return true;
        }

        private static bool TryDecodeJsonContent(string raw, out string decoded)
        {
            decoded = null;
            if (raw == null) return false;
            StringBuilder builder = new StringBuilder(raw.Length);
            for (int index = 0; index < raw.Length; index++)
            {
                char current = raw[index];
                if (current != '\\')
                {
                    builder.Append(current);
                    continue;
                }

                index++;
                if (index >= raw.Length) return false;
                char escape = raw[index];
                switch (escape)
                {
                    case '"': builder.Append('"'); break;
                    case '\\': builder.Append('\\'); break;
                    case '/': builder.Append('/'); break;
                    case 'b': builder.Append('\b'); break;
                    case 'f': builder.Append('\f'); break;
                    case 'n': builder.Append('\n'); break;
                    case 'r': builder.Append('\r'); break;
                    case 't': builder.Append('\t'); break;
                    case 'u':
                        int code;
                        if (index + 4 >= raw.Length ||
                            !int.TryParse(raw.Substring(index + 1, 4), NumberStyles.HexNumber,
                                CultureInfo.InvariantCulture, out code))
                            return false;
                        builder.Append((char)code);
                        index += 4;
                        break;
                    default:
                        return false;
                }
            }
            decoded = builder.ToString();
            return true;
        }

        private static string EscapeJsonContent(string value)
        {
            if (string.IsNullOrEmpty(value)) return string.Empty;
            StringBuilder builder = new StringBuilder(value.Length + 8);
            for (int index = 0; index < value.Length; index++)
            {
                char current = value[index];
                switch (current)
                {
                    case '"': builder.Append("\\\""); break;
                    case '\\': builder.Append("\\\\"); break;
                    case '\b': builder.Append("\\b"); break;
                    case '\f': builder.Append("\\f"); break;
                    case '\n': builder.Append("\\n"); break;
                    case '\r': builder.Append("\\r"); break;
                    case '\t': builder.Append("\\t"); break;
                    default:
                        if (current < ' ' || current == '\u2028' || current == '\u2029')
                        {
                            builder.Append("\\u");
                            builder.Append(((int)current).ToString("x4", CultureInfo.InvariantCulture));
                        }
                        else builder.Append(current);
                        break;
                }
            }
            return builder.ToString();
        }

        private static string EscapeJsonString(string value)
        {
            return "\"" + EscapeJsonContent(value) + "\"";
        }

        private static string BuildKeyAlternation()
        {
            string[] escaped = new string[ExtraSensitiveKeys.Length];
            for (int index = 0; index < ExtraSensitiveKeys.Length; index++)
                escaped[index] = Regex.Escape(ExtraSensitiveKeys[index]);
            return string.Join("|", escaped);
        }

        private static Regex BuildPlainExtraKeyPattern()
        {
            string keys = BuildKeyAlternation();
            return new Regex(
                @"(?<prefix>(?i)(?<![A-Za-z0-9_-])(?:" + keys +
                @")[\s]*[:=][\s]*)(?<value>""(?:\\.|[^""\\])*""|'(?:\\.|[^'\\])*'|[^\s&;,}""']+)",
                RegexOptions.Compiled);
        }

        private static Regex BuildQuotedExtraKeyPattern()
        {
            string keys = BuildKeyAlternation();
            return new Regex(
                @"(?<prefix>(?i)(?<![A-Za-z0-9_-])\\*[""'](?:" + keys +
                @")\\*[""']\s*:\s*)(?<open>\\*[""'])(?<value>(?:\\.|[^""'\\])*)(?<close>\\*[""'])",
                RegexOptions.Compiled);
        }

        private sealed class PendingRequest
        {
            public string[] SensitiveValues { get; set; }
            public long StartedAt { get; set; }
        }
    }
}
