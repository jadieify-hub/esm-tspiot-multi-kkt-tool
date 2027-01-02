using System;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace EsmTspiot.Shared.Logging
{
    public static class DiagnosticMasker
    {
        private static readonly Regex FiscalIdentifierPattern =
            new Regex(@"(?<![0-9])[0-9]{10,16}(?![0-9])", RegexOptions.Compiled);
        private static readonly Regex TechnicalField = new Regex(
            @"(?:[;&,|]|(?<![^\s{\[(""']))(?<k>(?:\\*[""'])?)" +
            @"(?:(?<id>OperationId|ID[ \t]+операции)|HRESULT|ErrorCode|код[ \t]+ошибки)" +
            @"\k<k>[ \t]*[:=][ \t]*(?<q>(?:\\*[""'])?)" +
            @"(?(id)(?:[a-f0-9]{32}|[a-f0-9]{8}(?:-[a-f0-9]{4}){3}-[a-f0-9]{12})" +
            @"|(?:0x[a-f0-9]{1,8}|(?<number>[+-]?[0-9]{1,10})))\k<q>" +
            @"(?=[.!?]?(?:$|[\s;,&|\]})]|\\*[""']))",
            RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        public static string Mask(string text)
        {
            if (string.IsNullOrEmpty(text))
            {
                return text ?? string.Empty;
            }

            string masked = FieldTrace.Mask(text);
            masked = ReplacePath(masked, Path.GetTempPath(), "%TEMP%");
            masked = ReplacePath(
                masked,
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "%LOCALAPPDATA%");
            masked = ReplacePath(
                masked,
                Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                "%USERPROFILE%");
            return MaskOutsideTechnicalFields(masked, FiscalIdentifierPattern, delegate(Match match)
            {
                return match.Value.Substring(0, 3) +
                    new string('*', match.Value.Length - 5) +
                    match.Value.Substring(match.Value.Length - 2);
            });
        }

        // Вызывается после удаления секретов. Защищаем только целые подписанные поля.
        internal static string MaskOutsideTechnicalFields(string text, Regex pattern, MatchEvaluator mask)
        {
            if (!pattern.IsMatch(text)) return text;
            int start = 0;
            StringBuilder result = null;
            foreach (Match field in TechnicalField.Matches(text))
            {
                Group number = field.Groups["number"];
                long code;
                if (number.Success && (!long.TryParse(number.Value, NumberStyles.AllowLeadingSign,
                    CultureInfo.InvariantCulture, out code) || code < int.MinValue || code > uint.MaxValue))
                    continue;

                if (result == null) result = new StringBuilder(text.Length);
                result.Append(pattern.Replace(text.Substring(start, field.Index - start), mask));
                result.Append(field.Value);
                start = field.Index + field.Length;
            }
            if (result == null) return pattern.Replace(text, mask);
            return result.Append(pattern.Replace(text.Substring(start), mask)).ToString();
        }

        private static string ReplacePath(string text, string path, string replacement)
        {
            string normalized = (path ?? string.Empty).TrimEnd(
                Path.DirectorySeparatorChar,
                Path.AltDirectorySeparatorChar);
            if (normalized.Length == 0)
            {
                return text;
            }

            return Regex.Replace(
                text,
                Regex.Escape(normalized),
                delegate { return replacement; },
                RegexOptions.IgnoreCase);
        }
    }
}
