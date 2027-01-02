using System;
using System.Text;
using System.Text.RegularExpressions;
using EsmTspiot.Shared.Services;

namespace EsmTspiot.Shared.Logging
{
    public static class SensitiveDataMasker
    {
        private static readonly string[] SensitiveKeys =
        {
            "login",
            "password",
            "newPassword",
            "pass",
            "token",
            "secret",
            "authorization",
            "bearer",
            "apiKey",
            "connectionString"
        };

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

        private static readonly Regex SensitiveKeyValuePattern = new Regex(
            @"(?<yaml>^[ \t]*(?:" + string.Join("|", SensitiveKeys) + @")[ \t]*: \*{3} #)|" +
            @"(?<prefix>(?<!\w)(?<keyQuote>[""']?)(?:" + string.Join("|", SensitiveKeys) +
            @"|(?<!-)(?:" + string.Join("|", ExtraSensitiveKeys) + @"))\k<keyQuote>[ \t]*[:=][ \t]*)" +
            @"(?:""(?<quoted>(?:\\[\s\S]|[^""\\])*)""|'(?<quoted>(?:\\[\s\S]|[^'\\])*)'|[""'][\s\S]*|[^\r\n&;]+)" +
            @"|(?<!\\)""(?<literal>(?:\\[^\r\n]|[^""\\\r\n])*)""",
            RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.Multiline | RegexOptions.CultureInvariant);

        public static string Mask(string text)
        {
            if (string.IsNullOrEmpty(text))
            {
                return text ?? string.Empty;
            }

            string masked = MaskYamlValues(text);
            masked = MaskJsonValues(masked);
            return MaskKeyValues(masked, 0);
        }

        private static string MaskKeyValues(string text, int depth)
        {
            return SensitiveKeyValuePattern.Replace(text, delegate(Match match)
            {
                if (match.Groups["yaml"].Success) return match.Value;
                // Текст ошибки внутри JSON имеет свою границу даже для пароля без кавычек.
                Group literal = match.Groups["literal"];
                if (literal.Success)
                {
                    string raw = literal.Value;
                    if (raw.IndexOf('=') < 0 && raw.IndexOf(':') < 0) return match.Value;
                    if (depth >= 5) return "\"***\"";
                    string inner = TryDecodeJsonString(raw, 0, raw.Length) ?? raw;
                    string safe = MaskKeyValues(MaskJsonValues(inner), depth + 1);
                    return safe == inner ? match.Value : JsonHelper.Serialize(safe);
                }

                string prefix = match.Groups["prefix"].Value;
                // Кавычки отделяют значение от следующего поля и при повторной маскировке.
                Group quoted = match.Groups["quoted"];
                if (!quoted.Success) return prefix + "***";
                char quote = match.Value[prefix.Length];
                string value = quoted.Value;
                string mask = value.IndexOf('\n') < 0 && value.IndexOf('\r') < 0
                    ? "***" : Regex.Replace(value, @"[^\r\n]+", "***");
                return prefix + quote + mask + quote;
            });
        }

        public static string Mask(string text, params string[] sensitiveValues)
        {
            string masked = Mask(text);
            if (sensitiveValues != null)
            {
                string[] values = (string[])sensitiveValues.Clone();
                // Пароль может содержать логин: сначала скрываем самое длинное значение.
                Array.Sort(values, delegate(string left, string right)
                {
                    return (right ?? string.Empty).Length.CompareTo(
                        (left ?? string.Empty).Length);
                });
                for (int index = 0; index < values.Length; index++)
                {
                    string value = values[index];
                    if (string.IsNullOrEmpty(value)) continue;
                    string json = JsonHelper.Serialize(value);
                    masked = masked.Replace(json.Substring(1, json.Length - 2), "***");
                    masked = masked.Replace(value, "***");
                }
            }
            return masked;
        }

        private static string MaskYamlValues(string text)
        {
            string newline = text.IndexOf("\r\n", StringComparison.Ordinal) >= 0
                ? "\r\n"
                : "\n";
            string normalized = text.Replace("\r\n", "\n");
            string[] lines = normalized.Split(new[] { '\n' });
            StringBuilder builder = new StringBuilder(text.Length);
            int secretBlockIndent = -1;
            for (int index = 0; index < lines.Length; index++)
            {
                string line = lines[index];
                int indent = CountLeadingSpaces(line);
                string trimmed = line.Trim();
                if (secretBlockIndent >= 0)
                {
                    if (trimmed.Length == 0 || indent > secretBlockIndent)
                    {
                        if (index + 1 < lines.Length) builder.Append(newline);
                        continue;
                    }
                    secretBlockIndent = -1;
                }

                string maskedLine;
                bool startsBlock;
                if (TryMaskYamlLine(line, out maskedLine, out startsBlock))
                {
                    builder.Append(maskedLine);
                    if (startsBlock) secretBlockIndent = indent;
                }
                else
                {
                    builder.Append(line);
                }
                if (index + 1 < lines.Length) builder.Append(newline);
            }
            return builder.ToString();
        }

        private static bool TryMaskYamlLine(
            string line,
            out string masked,
            out bool startsBlock)
        {
            masked = line;
            startsBlock = false;
            int indent = CountLeadingSpaces(line);
            string content = line.Substring(indent);
            if (content.Length == 0 || content[0] == '#' || content[0] == '-' ||
                content[0] == '"' || content[0] == '\'')
            {
                return false;
            }
            int colon = content.IndexOf(':');
            if (colon <= 0) return false;
            string key = content.Substring(0, colon).Trim();
            string value = content.Substring(colon + 1).TrimStart();
            if (!IsSensitiveKey(key) && !((value.StartsWith("|", StringComparison.Ordinal) ||
                value.StartsWith(">", StringComparison.Ordinal)) && IsExtraSensitiveKey(key))) return false;
            int comment = FindYamlComment(value);
            string scalar = comment < 0 ? value : value.Substring(0, comment).TrimEnd();
            // Незакрытая кавычка может продолжаться на следующей строке журнала.
            if (scalar.Length > 0 && (scalar[0] == '"' || scalar[0] == '\'') &&
                (scalar.Length == 1 || scalar[scalar.Length - 1] != scalar[0])) return false;
            string suffix = comment < 0
                ? string.Empty
                : " " + value.Substring(comment).TrimStart();
            startsBlock = scalar == "|" || scalar == ">" ||
                scalar.StartsWith("|-", StringComparison.Ordinal) ||
                scalar.StartsWith("|+", StringComparison.Ordinal) ||
                scalar.StartsWith(">-", StringComparison.Ordinal) ||
                scalar.StartsWith(">+", StringComparison.Ordinal);
            masked = new string(' ', indent) + content.Substring(0, colon + 1) +
                " ***" + suffix;
            return true;
        }

        private static int CountLeadingSpaces(string value)
        {
            int count = 0;
            while (count < value.Length && value[count] == ' ') count++;
            return count;
        }

        private static int FindYamlComment(string value)
        {
            bool single = false;
            bool doubleQuoted = false;
            for (int index = 0; index < value.Length; index++)
            {
                char current = value[index];
                if (current == '\'' && !doubleQuoted) single = !single;
                else if (current == '"' && !single) doubleQuoted = !doubleQuoted;
                else if (current == '#' && !single && !doubleQuoted) return index;
            }
            return -1;
        }

        private static string MaskJsonValues(string text)
        {
            StringBuilder builder = null;
            int copyStart = 0;
            int position = 0;

            while (position < text.Length)
            {
                if (text[position] != '"' || (position > 0 && text[position - 1] == '\\'))
                {
                    position++;
                    continue;
                }

                int keyEnd;
                if (!TryFindStringEnd(text, position, out keyEnd, true))
                {
                    position = keyEnd + 1;
                    continue;
                }

                string key = TryDecodeJsonString(text, position + 1, keyEnd);
                int valueStart = SkipWhitespace(text, keyEnd + 1);
                if (valueStart >= text.Length || text[valueStart] != ':' ||
                    (!IsSensitiveKey(key) && !IsExtraSensitiveKey(key)))
                {
                    position = keyEnd + 1;
                    continue;
                }

                valueStart = SkipWhitespace(text, valueStart + 1);
                if (valueStart >= text.Length)
                {
                    break;
                }

                if (builder == null)
                {
                    builder = new StringBuilder(text.Length);
                }

                if (text[valueStart] == '"')
                {
                    builder.Append(text, copyStart, valueStart - copyStart + 1);
                    builder.Append("***");

                    int valueEnd;
                    if (!TryFindStringEnd(text, valueStart, out valueEnd))
                    {
                        copyStart = text.Length;
                        break;
                    }

                    builder.Append('"');
                    copyStart = valueEnd + 1;
                    position = copyStart;
                    continue;
                }

                int unquotedEnd = FindUnquotedValueEnd(text, valueStart);
                builder.Append(text, copyStart, valueStart - copyStart);
                builder.Append("\"***\"");
                copyStart = unquotedEnd;
                position = unquotedEnd;
            }

            if (builder == null)
            {
                return text;
            }

            if (copyStart < text.Length)
            {
                builder.Append(text, copyStart, text.Length - copyStart);
            }

            return builder.ToString();
        }

        private static bool TryFindStringEnd(string text, int quoteStart, out int quoteEnd, bool key = false)
        {
            bool escaped = false;
            for (int index = quoteStart + 1; index < text.Length; index++)
            {
                char current = text[index];
                if (key && (current == '\r' || current == '\n'))
                {
                    quoteEnd = index;
                    return false;
                }
                if (escaped)
                {
                    escaped = false;
                    continue;
                }

                if (current == '\\')
                {
                    escaped = true;
                    continue;
                }

                if (current == '"')
                {
                    quoteEnd = index;
                    return true;
                }
            }

            quoteEnd = text.Length;
            return false;
        }

        private static string TryDecodeJsonString(string text, int start, int end)
        {
            StringBuilder builder = new StringBuilder(end - start);
            for (int index = start; index < end; index++)
            {
                char current = text[index];
                if (current != '\\')
                {
                    builder.Append(current);
                    continue;
                }

                index++;
                if (index >= end)
                {
                    return null;
                }

                char escaped = text[index];
                switch (escaped)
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
                        int unicodeValue;
                        if (index + 4 >= end ||
                            !int.TryParse(
                                text.Substring(index + 1, 4),
                                System.Globalization.NumberStyles.HexNumber,
                                System.Globalization.CultureInfo.InvariantCulture,
                                out unicodeValue))
                        {
                            return null;
                        }

                        builder.Append((char)unicodeValue);
                        index += 4;
                        break;
                    default:
                        return null;
                }
            }

            return builder.ToString();
        }

        private static bool IsExtraSensitiveKey(string key)
        {
            foreach (string candidate in ExtraSensitiveKeys)
                if (string.Equals(key, candidate, StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        private static bool IsSensitiveKey(string key)
        {
            if (string.IsNullOrEmpty(key))
            {
                return false;
            }

            if (key.EndsWith("token", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            for (int index = 0; index < SensitiveKeys.Length; index++)
            {
                if (string.Equals(key, SensitiveKeys[index], StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }

            return false;
        }

        private static int SkipWhitespace(string text, int position)
        {
            while (position < text.Length && char.IsWhiteSpace(text[position]))
            {
                position++;
            }

            return position;
        }

        private static int FindUnquotedValueEnd(string text, int start)
        {
            int depth = 0;
            for (int position = start; position < text.Length; position++)
            {
                char current = text[position];
                if (current == '"')
                {
                    if (!TryFindStringEnd(text, position, out position)) return text.Length;
                }
                else if (current == '{' || current == '[') depth++;
                else if (current == '}' || current == ']')
                {
                    if (depth == 0) return position;
                    if (--depth == 0) return position + 1;
                }
                else if (depth == 0 && (current == ',' || current == ';' || current == '&' ||
                    current == '\r' || current == '\n')) return position;
            }
            return text.Length;
        }
    }
}
