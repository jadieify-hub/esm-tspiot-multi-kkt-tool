using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;

namespace EsmTspiot.Shared.Logging
{
    public sealed class DiagnosticBundleOptions
    {
        public DiagnosticBundleOptions()
        {
            MaxLogFilesPerCategory = 5;
            MaxBytesPerFile = 2L * 1024L * 1024L;
            MaxConfigBytes = 256L * 1024L;
            MaxExternalBytes = 12L * 1024L * 1024L;
            MaxExternalFiles = 60;
        }
        public string MainLogPath { get; set; }
        public string HttpLogPath { get; set; }
        public string ProvisionerStepsLogPath { get; set; }
        public string LocalAppDataRoot { get; set; }
        public string ProgramDataRoot { get; set; }
        public string ProgramFilesRoot { get; set; }
        public string ProgramFilesX86Root { get; set; }
        public string AppVersion { get; set; }
        public int MaxLogFilesPerCategory { get; set; }
        public long MaxBytesPerFile { get; set; }
        public long MaxConfigBytes { get; set; }
        public long MaxExternalBytes { get; set; }
        public int MaxExternalFiles { get; set; }

        public static DiagnosticBundleOptions CreateDefault(
            string mainLogPath, string httpLogPath, string appVersion)
        {
            DiagnosticBundleOptions options = new DiagnosticBundleOptions();
            options.MainLogPath = mainLogPath;
            options.HttpLogPath = httpLogPath;
            options.AppVersion = appVersion;
            options.LocalAppDataRoot = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            options.ProgramDataRoot = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
            options.ProgramFilesRoot = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
            options.ProgramFilesX86Root = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
            return options;
        }
    }

    public sealed class DiagnosticBundleEntry
    {
        public string ArchivePath { get; internal set; }
        public string Category { get; internal set; }
        public string SourceName { get; internal set; }
        public long Bytes { get; internal set; }
        public bool Truncated { get; internal set; }
        public DateTime LastWriteTimeUtc { get; internal set; }
    }

    public sealed class DiagnosticBundleIssue
    {
        public string Category { get; internal set; }
        public string Name { get; internal set; }
        public string Reason { get; internal set; }
        public bool Optional { get; internal set; }
        public override string ToString()
        {
            string value = string.IsNullOrEmpty(Category) ? "Диагностика" : Category;
            if (!string.IsNullOrEmpty(Name)) value += " · " + Name;
            if (!string.IsNullOrEmpty(Reason)) value += ": " + Reason;
            if (Optional) value += " (необязательно)";
            return value;
        }
    }

    public sealed class DiagnosticBundleResult
    {
        public DiagnosticBundleResult()
        {
            Entries = new List<DiagnosticBundleEntry>();
            Missing = new List<DiagnosticBundleIssue>();
            Skipped = new List<DiagnosticBundleIssue>();
        }
        public string ZipPath { get; internal set; }
        public string Summary { get; internal set; }
        public string SummaryArchivePath { get; internal set; }
        public string Version { get; internal set; }
        public bool IsComplete { get; internal set; }
        public long TotalCollectedBytes { get; internal set; }
        public long ExternalBytes { get; internal set; }
        public int RotationSkippedCount { get; internal set; }
        public IList<DiagnosticBundleEntry> Entries { get; private set; }
        public IList<DiagnosticBundleIssue> Missing { get; private set; }
        public IList<DiagnosticBundleIssue> Skipped { get; private set; }
    }

    public static class DiagnosticBundle
    {
        public const string SummaryEntryName = "diagnostic-summary.txt";

        public static string ReadFullJournal(string mainPath, string httpPath)
        {
            bool partial;
            string notice;
            return ReadFullJournal(mainPath, httpPath, out partial, out notice);
        }

        public static string ReadFullJournal(string mainPath, string httpPath, out bool partial, out string notice)
        {
            string mainText, mainError, httpText, httpError;
            bool mainOk = TryReadJournalFile(mainPath, "Журнал MultiKKT", out mainText, out mainError);
            bool httpOk = TryReadJournalFile(httpPath, "HTTP-журнал", out httpText, out httpError);
            if (!mainOk && !httpOk)
                throw new InvalidOperationException("Не удалось прочитать оба журнала. Журнал MultiKKT: " + mainError +
                    "; HTTP-журнал: " + httpError + ".");
            partial = !(mainOk && httpOk);
            notice = string.Empty;
            StringBuilder text = new StringBuilder();
            if (partial)
            {
                string unavailable = !mainOk ? "Журнал MultiKKT" : "HTTP-журнал";
                string available = mainOk ? "Журнал MultiKKT" : "HTTP-журнал";
                string reason = !mainOk ? mainError : httpError;
                notice = "Журнал скопирован частично: " + unavailable + " недоступен (" +
                    reason + "). Скопирован только " + available + ".";
                text.AppendLine("!!! " + notice + " !!!").AppendLine();
            }
            if (mainOk) AppendJournalSection(text, "===== Журнал MultiKKT =====", mainText);
            if (httpOk) AppendJournalSection(text, "===== HTTP-журнал =====", httpText);
            return text.ToString();
        }

        private static void AppendJournalSection(StringBuilder text, string header, string content)
        {
            if (text.Length > 0 && text[text.Length - 1] != '\n') text.AppendLine();
            text.AppendLine(header).Append(content ?? string.Empty);
            if (content != null && content.Length > 0 && content[content.Length - 1] != '\n' &&
                content[content.Length - 1] != '\r') text.AppendLine();
            text.AppendLine();
        }

        private static bool TryReadJournalFile(string path, string title, out string content, out string error)
        {
            content = null;
            error = null;
            if (string.IsNullOrWhiteSpace(path)) { error = "путь не задан"; return false; }
            string full;
            FileAttributes attributes;
            try { full = Path.GetFullPath(path); attributes = File.GetAttributes(full); }
            catch (FileNotFoundException) { error = "файл не найден"; return false; }
            catch (DirectoryNotFoundException) { error = "файл не найден"; return false; }
            catch (UnauthorizedAccessException) { error = "нет доступа"; return false; }
            catch (Exception) { error = "не удалось открыть файл"; return false; }
            if ((attributes & FileAttributes.Directory) != 0) { error = "путь указывает на каталог"; return false; }
            if ((attributes & FileAttributes.ReparsePoint) != 0) { error = "reparse point"; return false; }
            try
            {
                using (FileStream stream = new FileStream(full, FileMode.Open, FileAccess.Read,
                    FileShare.ReadWrite | FileShare.Delete))
                using (StreamReader reader = new StreamReader(stream, new UTF8Encoding(false, false),
                    true, 81920, true))
                {
                    string raw = reader.ReadToEnd();
                    if (raw.IndexOf('\0') >= 0) { error = "файл не является текстовым"; return false; }
                    content = FieldTrace.Mask(raw) ?? string.Empty;
                }
                return true;
            }
            catch (UnauthorizedAccessException) { error = "нет доступа"; return false; }
            catch (Exception) { error = "ошибка чтения файла"; return false; }
        }

        public static DiagnosticBundleResult Create(string destinationZipPath, DiagnosticBundleOptions options)
        {
            if (string.IsNullOrWhiteSpace(destinationZipPath)) throw new ArgumentException("Не указан путь для ZIP-архива диагностики.", "destinationZipPath");
            if (options == null) throw new ArgumentNullException("options");
            return new Collector(options).Run(destinationZipPath);
        }

        private static bool TryDecodeText(byte[] bytes, out string text, out string failure)
        {
            text = null; failure = null;
            if (bytes == null || bytes.Length == 0) { text = string.Empty; return true; }
            if (HasBinaryMagic(bytes)) { failure = "архив или двоичный файл"; return false; }
            if (bytes.Length >= 2 && ((bytes[0] == 0xFF && bytes[1] == 0xFE) || (bytes[0] == 0xFE && bytes[1] == 0xFF)))
            {
                text = (bytes[0] == 0xFE ? Encoding.BigEndianUnicode : Encoding.Unicode).GetString(bytes, 2, bytes.Length - 2);
                return true;
            }
            int start = bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF ? 3 : 0;
            int controls = 0;
            for (int index = start; index < bytes.Length; index++)
            {
                byte value = bytes[index];
                if (value == 0) { failure = "двоичный файл"; return false; }
                if (value < 0x20 && value != (byte)'\r' && value != (byte)'\n' && value != (byte)'\t' &&
                    value != (byte)'\f' && value != (byte)'\b') controls++;
            }
            int length = bytes.Length - start;
            if (length > 0 && controls > 32 && controls * 50L > length) { failure = "двоичный файл"; return false; }
            text = Encoding.UTF8.GetString(bytes, start, length);
            return true;
        }

        private static bool HasBinaryMagic(byte[] bytes)
        {
            if (bytes.Length >= 4 && bytes[0] == 0x50 && bytes[1] == 0x4B && (bytes[2] == 0x03 || bytes[2] == 0x05 || bytes[2] == 0x07)) return true;
            if (bytes.Length >= 3 && bytes[0] == 0x1F && bytes[1] == 0x8B) return true;
            if (bytes.Length >= 6 && bytes[0] == 0x37 && bytes[1] == 0x7A && bytes[2] == 0xBC && bytes[3] == 0xAF && bytes[4] == 0x27 && bytes[5] == 0x1C) return true;
            if (bytes.Length >= 4 && ((bytes[0] == 0x52 && bytes[1] == 0x61 && bytes[2] == 0x72 && bytes[3] == 0x21) ||
                (bytes[0] == 0x4D && bytes[1] == 0x53 && bytes[2] == 0x43 && bytes[3] == 0x46) ||
                (bytes[0] == 0xD0 && bytes[1] == 0xCF && bytes[2] == 0x11 && bytes[3] == 0xE0))) return true;
            return bytes.Length >= 64 && bytes[0] == 0x4D && bytes[1] == 0x5A && bytes[60] == 0x50 && bytes[61] == 0x45;
        }

        private sealed class PendingFile
        {
            internal string ArchivePath;
            internal string Category;
            internal string SourceName;
            internal byte[] Content;
            internal bool Truncated;
            internal DateTime LastWriteTimeUtc;
        }

        private sealed class LogCandidate
        {
            internal string FullPath;
            internal string Root;
            internal string Category;
            internal string SourceLabel;
            internal string ArchiveDirectory;
            internal string FileName;
            internal string GroupKey;
            internal DateTime LastWriteTimeUtc;
        }

        private sealed class Collector
        {
            private enum LogKind { Standard, VendorLm }
            private static readonly Regex EsmConfigPattern = new Regex(@"^(config_[0-9]{14}|config-orchestrator)\.yml$", RegexOptions.Compiled | RegexOptions.IgnoreCase);
            private static readonly string[] ManagedLmConfigs = { "regime-local.ini", "yenisei-local.ini" };
            private readonly DiagnosticBundleOptions _options;
            private readonly DiagnosticBundleResult _result = new DiagnosticBundleResult();
            private readonly List<PendingFile> _files = new List<PendingFile>();
            private readonly HashSet<string> _archivePaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            private readonly HashSet<string> _seenPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            private readonly HashSet<string> _issueKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            private readonly Dictionary<string, int> _rotationByCategory = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            private readonly string _localAppData, _programData, _programFiles, _programFilesX86, _version;
            private readonly int _maxLogs, _maxExternalFiles;
            private readonly long _maxPerFile, _maxConfig, _maxExternal;
            private long _externalBytes;
            private int _externalFiles;

            internal Collector(DiagnosticBundleOptions options)
            {
                _options = options;
                _localAppData = NormalizeRoot(options.LocalAppDataRoot);
                _programData = NormalizeRoot(options.ProgramDataRoot);
                _programFiles = NormalizeRoot(options.ProgramFilesRoot);
                _programFilesX86 = NormalizeRoot(options.ProgramFilesX86Root);
                _version = string.IsNullOrWhiteSpace(options.AppVersion) ? DetectVersion() : options.AppVersion.Trim();
                _maxLogs = options.MaxLogFilesPerCategory > 0 ? options.MaxLogFilesPerCategory : 5;
                _maxPerFile = options.MaxBytesPerFile > 0 ? options.MaxBytesPerFile : 2L * 1024L * 1024L;
                _maxConfig = options.MaxConfigBytes > 0 ? options.MaxConfigBytes : 256L * 1024L;
                _maxExternal = options.MaxExternalBytes >= 0 ? options.MaxExternalBytes : 12L * 1024L * 1024L;
                _maxExternalFiles = options.MaxExternalFiles >= 0 ? options.MaxExternalFiles : 60;
            }

            internal DiagnosticBundleResult Run(string destinationZipPath)
            {
                string target = Path.GetFullPath(destinationZipPath);
                string directory = Path.GetDirectoryName(target);
                if (string.IsNullOrEmpty(directory)) throw new ArgumentException("Путь ZIP-архива должен указывать на файл.", "destinationZipPath");
                if (Directory.Exists(target)) throw new IOException("Целевой путь указывает на каталог.");
                if (File.Exists(target) && (File.GetAttributes(target) & FileAttributes.ReparsePoint) != 0)
                    throw new IOException("Целевой файл является reparse point.");
                string provisioner = _options.ProvisionerStepsLogPath;
                if (string.IsNullOrWhiteSpace(provisioner) && !string.IsNullOrEmpty(_localAppData))
                    provisioner = Path.Combine(_localAppData, "EsmTspiotTool", "Logs", "provisioner-steps.log");
                AddAppFile(_options.MainLogPath, "Журнал MultiKKT", "logs/multikk", "main.log", false);
                AddAppFile(_options.HttpLogPath, "HTTP-журнал", "logs/http", "http.log", false);
                AddAppFile(provisioner, "provisioner-steps.log", "logs", "provisioner-steps.log", true);
                CollectEsm();
                CollectControllers();
                CollectLocalModules();
                _result.Version = _version;
                _result.ZipPath = target;
                _result.ExternalBytes = _externalBytes;
                _result.RotationSkippedCount = TotalRotationSkipped();
                _result.SummaryArchivePath = SummaryEntryName;
                for (int index = 0; index < _files.Count; index++)
                {
                    PendingFile file = _files[index];
                    _result.Entries.Add(new DiagnosticBundleEntry
                    {
                        ArchivePath = file.ArchivePath, Category = file.Category, SourceName = file.SourceName,
                        Bytes = file.Content.LongLength, Truncated = file.Truncated, LastWriteTimeUtc = file.LastWriteTimeUtc
                    });
                    _result.TotalCollectedBytes += file.Content.LongLength;
                }
                _result.IsComplete = IsComplete();
                _result.Summary = BuildSummary();
                WriteZipAtomically(target, _result.Summary);
                return _result;
            }

            private bool IsComplete()
            {
                for (int index = 0; index < _result.Missing.Count; index++)
                    if (!_result.Missing[index].Optional) return false;
                return _result.Skipped.Count == 0;
            }

            private string BuildSummary()
            {
                StringBuilder text = new StringBuilder();
                text.AppendLine("MultiKKT — локальный диагностический архив");
                text.AppendLine("Версия MultiKKT: " + _version);
                text.AppendLine("Время сбора: " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
                text.AppendLine("Итог: " + (_result.IsComplete ? "полный набор" : "неполный набор"));
                text.AppendLine("Файлов в архиве: " + _result.Entries.Count.ToString());
                text.AppendLine("Объём собранных файлов: " + _result.TotalCollectedBytes.ToString() + " байт");
                text.AppendLine("Объём внешних данных: " + _externalBytes.ToString() + " байт (лимит " + _maxExternal.ToString() + " байт, файлов " + _externalFiles.ToString() + " из " + _maxExternalFiles.ToString() + ")");
                text.AppendLine("Секреты маскируются через FieldTrace.Mask до записи в архив.");
                text.AppendLine("Архив создан локально и никуда не отправлялся.");
                text.AppendLine("Не включено старых логов по лимиту последних " +
                    _maxLogs.ToString() + " (штатная ротация): " + TotalRotationSkipped().ToString());
                foreach (KeyValuePair<string, int> rotation in _rotationByCategory)
                    text.Append("  - ").Append(rotation.Key).Append(": ").Append(rotation.Value.ToString()).AppendLine();
                text.AppendLine().AppendLine("Собранные файлы:");
                if (_result.Entries.Count == 0) text.AppendLine("  (нет)");
                for (int index = 0; index < _result.Entries.Count; index++)
                {
                    DiagnosticBundleEntry entry = _result.Entries[index];
                    text.Append("  - ").Append(entry.ArchivePath).Append(" · ").Append(entry.Bytes.ToString()).Append(" байт");
                    if (entry.Truncated) text.Append(" · взят хвост файла");
                    text.Append(" · ").Append(entry.Category).AppendLine();
                }
                text.AppendLine().AppendLine("Не найдено:");
                if (_result.Missing.Count == 0) text.AppendLine("  (нет)");
                for (int index = 0; index < _result.Missing.Count; index++)
                {
                    DiagnosticBundleIssue issue = _result.Missing[index];
                    text.Append("  - ").Append(issue.Category);
                    if (!string.IsNullOrEmpty(issue.Reason)) text.Append(": ").Append(issue.Reason);
                    if (issue.Optional) text.Append(" (необязательно)");
                    text.AppendLine();
                }
                text.AppendLine().AppendLine("Пропущено:");
                if (_result.Skipped.Count == 0) text.AppendLine("  (нет)");
                for (int index = 0; index < _result.Skipped.Count; index++)
                {
                    DiagnosticBundleIssue issue = _result.Skipped[index];
                    text.Append("  - ").Append(issue.Category);
                    if (!string.IsNullOrEmpty(issue.Name)) text.Append(" · ").Append(issue.Name);
                    if (!string.IsNullOrEmpty(issue.Reason)) text.Append(": ").Append(issue.Reason);
                    text.AppendLine();
                }
                return text.ToString();
            }

            private void AddAppFile(string path, string category, string archiveDirectory, string fallbackName, bool optional)
            {
                if (string.IsNullOrWhiteSpace(path)) { AddMissing(category, "путь не задан", optional); return; }
                string full;
                try { full = Path.GetFullPath(path); }
                catch (Exception) { AddMissing(category, "некорректный путь", optional); return; }
                if (!File.Exists(full)) { AddMissing(category, "файл не найден", optional); return; }
                string name = SafeName(Path.GetFileName(full), fallbackName);
                AddFile(full, null, category, name, archiveDirectory + "/" + name, false, false, 0);
            }

            private void CollectEsm()
            {
                string category = "Логи ЕСМ";
                List<LogCandidate> logs = new List<LogCandidate>();
                string[][] dirs = { new[] { "ESP", "ESM", "logs" }, new[] { "ESP", "ESM", "um", "logs" }, new[] { "ESP", "ESM", "log" }, new[] { "ESP", "ESM", "um", "log" } };
                for (int index = 0; index < dirs.Length; index++)
                    ScanLogDir(_programData, dirs[index], category, "esm/logs", "ЕСМ", LogKind.Standard, logs);
                CollectLatestLogs(category, logs);
                category = "Конфигурации ЕСМ";
                bool saw = ScanConfigDir(_programData, new[] { "ESP", "ESM", "um" }, category, "esm/configs",
                    delegate(string name) { return EsmConfigPattern.IsMatch(name); });
                if (!saw) AddMissing(category, "config_<серийный>.yml и config-orchestrator.yml не найдены", false);
            }

            private void CollectControllers()
            {
                string logCategory = "Логи контроллеров", configCategory = "Конфигурации контроллеров";
                List<LogCandidate> logs = new List<LogCandidate>();
                bool sawConfig = false;
                for (int ordinal = 1; ordinal <= 32; ordinal++)
                {
                    string label = ordinal == 1 ? "official" : "controller-" + ordinal.ToString();
                    string[] profile = ordinal == 1 ? new[] { "ESP", "lmcontroller" } :
                        new[] { "KRS", "MultiKKT", "DirectControllers", "Profiles", "controller-" + ordinal.ToString(), "ESP", "lmcontroller" };
                    ScanLogDir(_programData, Append(profile, "log"), logCategory, "controllers/" + label + "/logs", label, LogKind.Standard, logs);
                    ScanLogDir(_programData, Append(profile, "logs"), logCategory, "controllers/" + label + "/logs", label, LogKind.Standard, logs);
                    if (AddConfigPath(_programData, Append(profile, "config.yml"), configCategory,
                        "controllers/" + label + "/config/config.yml", label + "/config.yml")) sawConfig = true;
                }
                CollectLatestLogs(logCategory, logs);
                if (!sawConfig) AddMissing(configCategory, "config.yml не найдены", false);
            }

            private void CollectLocalModules()
            {
                string logCategory = "Логи ЛМ", configCategory = "Конфигурации ЛМ";
                List<LogCandidate> logs = new List<LogCandidate>();
                bool sawConfig = false;
                string modulesDir;
                string reason = null;
                if (TrySafeDir(_programData, new[] { "KRS", "MultiKKT", "LocalModules" }, out modulesDir, out reason))
                {
                    string[] instances;
                    if (TryListDirectories(modulesDir, out instances, out reason))
                    {
                        Array.Sort(instances, StringComparer.OrdinalIgnoreCase);
                        for (int index = 0; index < instances.Length; index++)
                        {
                            string name = Path.GetFileName(instances[index]);
                            if (!IsSafeName(name)) { AddSkipped(logCategory, name, "недопустимое имя каталога"); continue; }
                            string full = Path.GetFullPath(instances[index]);
                            if (!UnderRoot(full, _programData) || ReparseInChain(_programData, full))
                            { AddSkipped(logCategory, name, "reparse point"); continue; }
                            ScanLogDir(_programData, new[] { "KRS", "MultiKKT", "LocalModules", name, "logs" },
                                logCategory, "lm/managed/" + name + "/logs", "ЛМ/" + name, LogKind.Standard, logs);
                            if (ScanConfigDir(_programData, new[] { "KRS", "MultiKKT", "LocalModules", name, "config" },
                                configCategory, "lm/managed/" + name + "/config",
                                delegate(string fileName) { return IsAllowedManagedConfig(fileName); })) sawConfig = true;
                        }
                    }
                }
                else if (!string.IsNullOrEmpty(reason)) AddSkipped(logCategory, "LocalModules", reason);
                string[] roots = { _programFiles, _programFilesX86 };
                string[] rootLabels = { "programfiles", "programfilesx86" };
                for (int rootIndex = 0; rootIndex < roots.Length; rootIndex++)
                {
                    if (string.IsNullOrEmpty(roots[rootIndex])) continue;
                    for (int ordinal = 0; ordinal <= 31; ordinal++)
                    {
                        string folder = ordinal == 0 ? "Regime" : "Regime" + ordinal.ToString();
                        ScanLogDir(roots[rootIndex], new[] { folder, "var", "log" }, logCategory,
                            "lm/installed/" + rootLabels[rootIndex] + "/" + folder + "/logs", folder, LogKind.VendorLm, logs);
                        string[] configs = { "regime", "yenisei" };
                        for (int configIndex = 0; configIndex < configs.Length; configIndex++)
                        {
                            if (AddConfigPath(roots[rootIndex], new[] { folder, configs[configIndex], "etc", "local.ini" },
                                configCategory, "lm/installed/" + rootLabels[rootIndex] + "/" + folder + "/config/" +
                                configs[configIndex] + "-local.ini", folder + "/" + configs[configIndex] + "/etc/local.ini")) sawConfig = true;
                        }
                    }
                }
                CollectLatestLogs(logCategory, logs);
                if (!sawConfig) AddMissing(configCategory, "текстовые конфиги ЛМ не найдены", false);
            }

            private void ScanLogDir(string root, string[] parts, string category, string archiveDir,
                string sourceLabel, LogKind kind, List<LogCandidate> candidates)
            {
                string directory;
                string reason = null;
                if (!TrySafeDir(root, parts, out directory, out reason))
                {
                    if (!string.IsNullOrEmpty(reason)) AddSkipped(category, Join(parts), reason);
                    return;
                }
                string[] files;
                if (!TryList(directory, out files, out reason)) { AddSkipped(category, Join(parts), reason); return; }
                Array.Sort(files, StringComparer.OrdinalIgnoreCase);
                for (int index = 0; index < files.Length; index++)
                {
                    string path = files[index], name = Path.GetFileName(path), full = Path.GetFullPath(path);
                    if (!_seenPaths.Add(full)) continue;
                    if (!UnderRoot(full, root) || !SafeFile(root, full, out reason))
                    { AddSkipped(category, sourceLabel + "/" + name, string.IsNullOrEmpty(reason) ? "небезопасный путь" : reason); continue; }
                    if (!IsAllowedLogName(name, kind)) { AddSkipped(category, sourceLabel + "/" + name, "недопустимый тип файла"); continue; }
                    DateTime lastWrite;
                    try { lastWrite = File.GetLastWriteTimeUtc(full); } catch (Exception) { lastWrite = DateTime.MinValue; }
                    candidates.Add(new LogCandidate { FullPath = full, Root = root, Category = category,
                        SourceLabel = sourceLabel, ArchiveDirectory = archiveDir, FileName = name,
                        GroupKey = BuildLogGroupKey(category, sourceLabel, archiveDir, directory, name),
                        LastWriteTimeUtc = lastWrite });
                }
            }

            private void CollectLatestLogs(string category, List<LogCandidate> candidates)
            {
                if (candidates.Count == 0) { AddMissing(category, "подходящие логи не найдены", false); return; }
                candidates.Sort(delegate(LogCandidate left, LogCandidate right)
                {
                    int time = right.LastWriteTimeUtc.CompareTo(left.LastWriteTimeUtc);
                    return time != 0 ? time : string.Compare(left.FullPath, right.FullPath, StringComparison.OrdinalIgnoreCase);
                });
                List<LogCandidate> selected = new List<LogCandidate>();
                HashSet<string> selectedPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                Dictionary<string, int> groupCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                for (int index = 0; index < candidates.Count; index++)
                {
                    LogCandidate item = candidates[index];
                    string key = item.GroupKey ?? string.Empty;
                    if (groupCounts.ContainsKey(key)) continue;
                    if (selectedPaths.Add(item.FullPath))
                    {
                        selected.Add(item);
                        groupCounts[key] = 1;
                    }
                }
                for (int index = 0; index < candidates.Count; index++)
                {
                    LogCandidate item = candidates[index];
                    if (selectedPaths.Contains(item.FullPath)) continue;
                    string key = item.GroupKey ?? string.Empty;
                    int count;
                    groupCounts.TryGetValue(key, out count);
                    if (count >= _maxLogs) continue;
                    if (selectedPaths.Add(item.FullPath))
                    {
                        selected.Add(item);
                        groupCounts[key] = count + 1;
                    }
                }
                int rotatedAway = candidates.Count - selected.Count;
                if (rotatedAway > 0)
                {
                    int existing;
                    _rotationByCategory.TryGetValue(category, out existing);
                    _rotationByCategory[category] = existing + rotatedAway;
                }
                int added = 0;
                for (int index = 0; index < selected.Count; index++)
                {
                    LogCandidate item = selected[index];
                    string archive = MakeUnique(item.ArchiveDirectory + "/" + SafeName(item.FileName, "log.txt"));
                    if (AddFile(item.FullPath, item.Root, category, item.SourceLabel + "/" + item.FileName, archive, true, true, _maxPerFile)) added++;
                }
                if (added == 0) AddMissing(category, "ни один лог не включён в архив", false);
            }

            private int TotalRotationSkipped()
            {
                int total = 0;
                foreach (KeyValuePair<string, int> pair in _rotationByCategory) total += pair.Value;
                return total;
            }

            private static string BuildLogGroupKey(string category, string sourceLabel,
                string archiveDir, string directory, string fileName)
            {
                if (string.Equals(category, "Логи ЕСМ", StringComparison.Ordinal))
                {
                    Match match = Regex.Match(fileName, @"^(esm-cm_[^./\\]+)\.log(?:\.[0-9]+)?$",
                        RegexOptions.IgnoreCase);
                    string series = match.Success ? match.Groups[1].Value.ToLowerInvariant() : "*";
                    return directory.ToUpperInvariant() + "|" + series;
                }
                if (string.Equals(category, "Логи контроллеров", StringComparison.Ordinal))
                    return sourceLabel ?? string.Empty;
                return archiveDir ?? sourceLabel ?? string.Empty;
            }

            private bool ScanConfigDir(string root, string[] parts, string category, string archiveDir, Func<string, bool> allowed)
            {
                bool sawCandidate = false;
                string directory;
                string reason = null;
                if (!TrySafeDir(root, parts, out directory, out reason))
                { if (!string.IsNullOrEmpty(reason)) AddSkipped(category, Join(parts), reason); return false; }
                string[] files;
                if (!TryList(directory, out files, out reason)) { AddSkipped(category, Join(parts), reason); return false; }
                Array.Sort(files, StringComparer.OrdinalIgnoreCase);
                for (int index = 0; index < files.Length; index++)
                {
                    string path = files[index], name = Path.GetFileName(path), full = Path.GetFullPath(path);
                    if (!_seenPaths.Add(full)) continue;
                    if (!UnderRoot(full, root) || !SafeFile(root, full, out reason))
                    { AddSkipped(category, name, string.IsNullOrEmpty(reason) ? "небезопасный путь" : reason); continue; }
                    if (!allowed(name))
                    { AddSkipped(category, name, IsExcludedSecretConfig(name) ? "исключён файл с секретами" : "не входит в разрешённый список конфигов"); continue; }
                    sawCandidate = true;
                    AddFile(full, root, category, name, archiveDir + "/" + SafeName(name, "config.txt"), true, false, _maxConfig);
                }
                return sawCandidate;
            }

            private bool AddConfigPath(string root, string[] parts, string category, string archivePath, string display)
            {
                string path = Combine(root, parts);
                if (string.IsNullOrEmpty(path) || !File.Exists(path)) return false;
                string full = Path.GetFullPath(path);
                string reason = null;
                if (!_seenPaths.Add(full)) return false;
                if (!UnderRoot(full, root) || !SafeFile(root, full, out reason))
                { AddSkipped(category, display, string.IsNullOrEmpty(reason) ? "небезопасный путь" : reason); return false; }
                return AddFile(full, root, category, display, archivePath, true, false, _maxConfig);
            }

            private bool AddFile(string sourcePath, string root, string category, string displayName,
                string archivePath, bool external, bool tail, long maxBytes)
            {
                string reason = null;
                if (root != null)
                {
                    if (!UnderRoot(sourcePath, root) || !SafeFile(root, sourcePath, out reason))
                    { AddSkipped(category, displayName, string.IsNullOrEmpty(reason) ? "небезопасный путь" : reason); return false; }
                }
                else
                {
                    FileAttributes attributes;
                    if (!TryAttributes(sourcePath, out attributes)) { AddSkipped(category, displayName, "файл недоступен"); return false; }
                    if ((attributes & FileAttributes.Directory) != 0) { AddSkipped(category, displayName, "это каталог"); return false; }
                    if ((attributes & FileAttributes.ReparsePoint) != 0) { AddSkipped(category, displayName, "reparse point"); return false; }
                }
                if (external)
                {
                    if (_externalFiles >= _maxExternalFiles) { AddSkipped(category, displayName, "лимит числа внешних файлов"); return false; }
                    if (_externalBytes >= _maxExternal) { AddSkipped(category, displayName, "лимит объёма внешних данных"); return false; }
                }
                byte[] bytes = null;
                string text = null;
                bool truncated = false;
                long sourceBytes = 0;
                try
                {
                    using (FileStream stream = new FileStream(sourcePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                    {
                        long limit = maxBytes;
                        if (external)
                        {
                            long remaining = _maxExternal - _externalBytes;
                            if (!tail && stream.Length > limit) { AddSkipped(category, displayName, "слишком большой файл конфигурации"); return false; }
                            if (!tail && stream.Length > remaining) { AddSkipped(category, displayName, "лимит объёма внешних данных"); return false; }
                            limit = Math.Min(limit, remaining);
                            if (limit <= 0) { AddSkipped(category, displayName, "лимит объёма внешних данных"); return false; }
                        }
                        if (limit <= 0)
                        {
                            using (StreamReader reader = new StreamReader(stream,
                                new UTF8Encoding(false, false), true, 81920, true))
                            {
                                text = reader.ReadToEnd();
                                if (text.IndexOf('\0') >= 0) { AddSkipped(category, displayName, "двоичный файл"); return false; }
                                sourceBytes = text.Length;
                            }
                        }
                        else if (!ReadBounded(stream, limit, tail, out bytes, out truncated, out sourceBytes, out reason))
                        { AddSkipped(category, displayName, reason); return false; }
                    }
                }
                catch (UnauthorizedAccessException) { AddSkipped(category, displayName, "нет доступа на чтение"); return false; }
                catch (IOException) { AddSkipped(category, displayName, "ошибка чтения файла"); return false; }
                catch (Exception) { AddSkipped(category, displayName, "некорректный путь"); return false; }
                if (text == null && !TryDecodeText(bytes, out text, out reason)) { AddSkipped(category, displayName, reason); return false; }
                byte[] content = new UTF8Encoding(false).GetBytes(FieldTrace.Mask(text ?? string.Empty) ?? string.Empty);
                DateTime lastWrite;
                try { lastWrite = File.GetLastWriteTimeUtc(sourcePath); } catch (Exception) { lastWrite = DateTime.MinValue; }
                _files.Add(new PendingFile { ArchivePath = MakeUnique(archivePath), Category = category, SourceName = displayName,
                    Content = content, Truncated = truncated, LastWriteTimeUtc = lastWrite });
                if (external) { _externalFiles++; _externalBytes += Math.Max(0, sourceBytes); }
                return true;
            }

            private static bool ReadBounded(FileStream stream, long maxBytes, bool tail,
                out byte[] bytes, out bool truncated, out long sourceBytes, out string failure)
            {
                bytes = new byte[0]; truncated = false; sourceBytes = 0; failure = null;
                stream.Seek(0, SeekOrigin.Begin);
                long length = stream.Length;
                if (maxBytes <= 0)
                {
                    using (MemoryStream memory = new MemoryStream())
                    {
                        byte[] chunk = new byte[81920]; int read;
                        while ((read = stream.Read(chunk, 0, chunk.Length)) > 0) memory.Write(chunk, 0, read);
                        bytes = memory.ToArray(); sourceBytes = bytes.LongLength;
                    }
                    return true;
                }
                if (!tail && length > maxBytes) { failure = "слишком большой файл"; return false; }
                long offset = 0;
                if (length > maxBytes) { offset = length - maxBytes; truncated = true; }
                int count = (int)Math.Min(length - offset, maxBytes);
                if (count <= 0) return true;
                stream.Seek(offset, SeekOrigin.Begin);
                byte[] buffer = new byte[count]; int total = 0;
                while (total < count) { int read = stream.Read(buffer, total, count - total); if (read <= 0) break; total += read; }
                if (total != count) { byte[] shortened = new byte[total]; Buffer.BlockCopy(buffer, 0, shortened, 0, total); buffer = shortened; }
                if (truncated)
                {
                    int newline = Array.IndexOf(buffer, (byte)'\n');
                    if (newline >= 0 && newline + 1 < buffer.Length)
                    { byte[] tailBuffer = new byte[buffer.Length - newline - 1]; Buffer.BlockCopy(buffer, newline + 1, tailBuffer, 0, tailBuffer.Length); buffer = tailBuffer; }
                }
                bytes = buffer; sourceBytes = buffer.LongLength;
                return true;
            }

            private void WriteZipAtomically(string target, string summary)
            {
                string directory = Path.GetDirectoryName(target);
                string temp = Path.Combine(directory, "." + Path.GetFileName(target) + "." + Guid.NewGuid().ToString("N") + ".tmp");
                bool committed = false;
                try
                {
                    using (FileStream stream = new FileStream(temp, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None))
                    {
                        using (ZipArchive archive = new ZipArchive(stream, ZipArchiveMode.Create, true, new UTF8Encoding(false)))
                        {
                            for (int index = 0; index < _files.Count; index++)
                            {
                                PendingFile file = _files[index];
                                ZipArchiveEntry entry = archive.CreateEntry(file.ArchivePath, CompressionLevel.Optimal);
                                SetTime(entry, file.LastWriteTimeUtc);
                                using (Stream output = entry.Open()) output.Write(file.Content, 0, file.Content.Length);
                            }
                            ZipArchiveEntry summaryEntry = archive.CreateEntry(SummaryEntryName, CompressionLevel.Optimal);
                            SetTime(summaryEntry, DateTime.UtcNow);
                            byte[] summaryBytes = new UTF8Encoding(false).GetBytes(summary ?? string.Empty);
                            using (Stream output = summaryEntry.Open()) output.Write(summaryBytes, 0, summaryBytes.Length);
                        }
                        stream.Flush(true);
                    }
                    using (FileStream check = new FileStream(temp, FileMode.Open, FileAccess.Read, FileShare.Read))
                    using (ZipArchive verify = new ZipArchive(check, ZipArchiveMode.Read))
                        if (verify.Entries.Count == 0) throw new InvalidDataException("ZIP-архив не содержит файлов.");
                    if (File.Exists(target)) File.Replace(temp, target, null, true);
                    else File.Move(temp, target);
                    committed = true;
                }
                finally
                {
                    if (!committed) { try { if (File.Exists(temp)) File.Delete(temp); } catch (Exception) { } }
                }
            }

            private static void SetTime(ZipArchiveEntry entry, DateTime utc)
            {
                DateTime value = utc;
                if (value.Year < 1980 || value.Year > 2107) value = DateTime.UtcNow;
                try { entry.LastWriteTime = new DateTimeOffset(DateTime.SpecifyKind(value, DateTimeKind.Utc)); }
                catch (ArgumentOutOfRangeException) { }
            }

            private static bool TrySafeDir(string root, string[] parts, out string directory, out string reason)
            {
                directory = null; reason = null;
                if (string.IsNullOrEmpty(root) || !Directory.Exists(root)) return false;
                if (ReparseInChain(root, root)) { reason = "reparse point"; return false; }
                string full = Combine(root, parts);
                if (full == null) { reason = "выход за пределы корня"; return false; }
                if (!Directory.Exists(full)) return false;
                if (ReparseInChain(root, full)) { reason = "reparse point"; return false; }
                directory = full; return true;
            }
            private static bool TryList(string directory, out string[] files, out string reason)
            {
                files = new string[0]; reason = null;
                try { if (ReparseInChain(directory, directory)) { reason = "reparse point"; return false; } files = Directory.GetFiles(directory); return true; }
                catch (Exception) { reason = "ошибка чтения каталога"; return false; }
            }
            private static bool TryListDirectories(string directory, out string[] directories, out string reason)
            {
                directories = new string[0]; reason = null;
                try { if (ReparseInChain(directory, directory)) { reason = "reparse point"; return false; } directories = Directory.GetDirectories(directory); return true; }
                catch (Exception) { reason = "ошибка чтения каталога"; return false; }
            }
            private static bool SafeFile(string root, string fullPath, out string reason)
            {
                reason = null; FileAttributes attributes;
                if (!TryAttributes(fullPath, out attributes)) { reason = "файл недоступен"; return false; }
                if ((attributes & FileAttributes.Directory) != 0) { reason = "это каталог"; return false; }
                if ((attributes & FileAttributes.ReparsePoint) != 0) { reason = "reparse point"; return false; }
                if (ReparseInChain(root, fullPath)) { reason = "reparse point"; return false; }
                return true;
            }
            private static bool TryAttributes(string path, out FileAttributes attributes)
            { attributes = 0; try { attributes = File.GetAttributes(path); return true; } catch (Exception) { return false; } }
            private static bool ReparseInChain(string root, string fullPath)
            {
                if (string.IsNullOrEmpty(root) || string.IsNullOrEmpty(fullPath)) return true;
                string normalizedRoot = NormalizeRoot(root), normalizedFull;
                try { normalizedFull = Path.GetFullPath(fullPath); } catch (Exception) { return true; }
                if (!SameOrUnder(normalizedRoot, normalizedFull) || HasReparse(normalizedRoot)) return true;
                if (normalizedFull.Length == normalizedRoot.Length) return false;
                string relative = normalizedFull.Substring(normalizedRoot.Length).TrimStart(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                string[] parts = relative.Split(new[] { Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar }, StringSplitOptions.RemoveEmptyEntries);
                string current = normalizedRoot;
                for (int index = 0; index < parts.Length; index++)
                { current = Path.Combine(current, parts[index]); if (HasReparse(current)) return true; }
                return false;
            }
            private static bool HasReparse(string path)
            { try { return (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0; } catch (Exception) { return true; } }
            private static bool UnderRoot(string fullPath, string root)
            {
                if (string.IsNullOrEmpty(root) || string.IsNullOrEmpty(fullPath)) return false;
                try
                { string normalizedRoot = NormalizeRoot(root), normalizedFull = Path.GetFullPath(fullPath); return normalizedFull.Length > normalizedRoot.Length && SameOrUnder(normalizedRoot, normalizedFull); }
                catch (Exception) { return false; }
            }
            private static bool SameOrUnder(string normalizedRoot, string normalizedFull)
            {
                return string.Equals(normalizedFull, normalizedRoot, StringComparison.OrdinalIgnoreCase) ||
                    normalizedFull.StartsWith(normalizedRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
            }
            private static string Combine(string root, string[] parts)
            {
                if (string.IsNullOrEmpty(root) || parts == null) return null;
                string result = root;
                for (int index = 0; index < parts.Length; index++) result = Path.Combine(result, parts[index]);
                try { string full = Path.GetFullPath(result); return UnderRoot(full, root) ? full : null; }
                catch (Exception) { return null; }
            }
            private static string[] Append(string[] source, string value)
            { string[] result = new string[source.Length + 1]; Array.Copy(source, result, source.Length); result[source.Length] = value; return result; }
            private static string NormalizeRoot(string value)
            {
                if (string.IsNullOrWhiteSpace(value)) return string.Empty;
                try { return Path.GetFullPath(value).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar); }
                catch (Exception) { return string.Empty; }
            }
            private static string Join(string[] parts)
            { return parts == null || parts.Length == 0 ? string.Empty : string.Join("/", parts); }
            private static bool IsAllowedManagedConfig(string fileName)
            {
                for (int index = 0; index < ManagedLmConfigs.Length; index++)
                    if (string.Equals(fileName, ManagedLmConfigs[index], StringComparison.OrdinalIgnoreCase)) return true;
                return false;
            }
            private static bool IsExcludedSecretConfig(string fileName)
            {
                string[] excluded = { "regime-vm.args", "yenisei-vm.args", "regime-sys.config", "yenisei-sys.config", "vm.args", "sys.config" };
                for (int index = 0; index < excluded.Length; index++)
                    if (string.Equals(fileName, excluded[index], StringComparison.OrdinalIgnoreCase)) return true;
                return false;
            }
            private static bool IsAllowedLogName(string fileName, LogKind kind)
            {
                if (string.IsNullOrEmpty(fileName) || !IsSafeName(fileName) || fileName.IndexOf("..", StringComparison.Ordinal) >= 0) return false;
                if (fileName.EndsWith(".log", StringComparison.OrdinalIgnoreCase)) return true;
                int rotated = fileName.LastIndexOf(".log.", StringComparison.OrdinalIgnoreCase);
                if (rotated > 0 && rotated + 5 < fileName.Length)
                {
                    bool digits = true;
                    for (int index = rotated + 5; index < fileName.Length; index++)
                        if (fileName[index] < '0' || fileName[index] > '9') digits = false;
                    if (digits) return true;
                }
                if (kind == LogKind.VendorLm)
                {
                    string lower = fileName.ToLowerInvariant();
                    if (lower.EndsWith(".gz") || lower.EndsWith(".zip") || lower.EndsWith(".cab") || lower.EndsWith(".7z")) return false;
                    return fileName.StartsWith("regimeServiceLog", StringComparison.OrdinalIgnoreCase) ||
                        fileName.StartsWith("yeniseiServiceLog", StringComparison.OrdinalIgnoreCase);
                }
                return false;
            }
            private static bool IsSafeName(string value)
            {
                if (string.IsNullOrEmpty(value) || value.Length > 128 || value == "." || value == "..") return false;
                for (int index = 0; index < value.Length; index++)
                {
                    char current = value[index];
                    if (!((current >= 'a' && current <= 'z') || (current >= 'A' && current <= 'Z') ||
                        (current >= '0' && current <= '9') || current == '.' || current == '_' || current == '-')) return false;
                }
                return true;
            }
            private static string SafeName(string value, string fallback)
            {
                string name = Path.GetFileName(value ?? string.Empty);
                StringBuilder builder = new StringBuilder();
                for (int index = 0; index < name.Length && builder.Length < 120; index++)
                {
                    char current = name[index];
                    bool allowed = (current >= 'a' && current <= 'z') || (current >= 'A' && current <= 'Z') ||
                        (current >= '0' && current <= '9') || current == '.' || current == '_' || current == '-';
                    builder.Append(allowed ? current : '_');
                }
                string result = builder.ToString();
                return result.Length == 0 || result == "." || result == ".." ? fallback : result;
            }
            private string MakeUnique(string archivePath)
            {
                string[] parts = (archivePath ?? string.Empty).Replace('\\', '/').Split('/');
                StringBuilder builder = new StringBuilder();
                for (int index = 0; index < parts.Length; index++)
                {
                    if (parts[index].Length == 0 || parts[index] == "." || parts[index] == "..") continue;
                    if (builder.Length > 0) builder.Append('/');
                    builder.Append(SafeName(parts[index], "_"));
                }
                string candidate = builder.Length == 0 ? "file.txt" : builder.ToString();
                if (_archivePaths.Add(candidate)) return candidate;
                string directory = Path.GetDirectoryName(candidate) ?? string.Empty, name = Path.GetFileName(candidate);
                string extension = Path.GetExtension(name);
                string stem = extension.Length > 0 ? name.Substring(0, name.Length - extension.Length) : name;
                for (int counter = 2; ; counter++)
                {
                    string next = stem + "_" + counter.ToString() + extension;
                    string full = directory.Length == 0 ? next : directory.Replace('\\', '/') + "/" + next;
                    if (_archivePaths.Add(full)) return full;
                }
            }
            private void AddMissing(string category, string reason, bool optional)
            { AddIssue(_result.Missing, category, string.Empty, reason, optional); }
            private void AddSkipped(string category, string name, string reason)
            { AddIssue(_result.Skipped, category, name, reason, false); }
            private void AddIssue(IList<DiagnosticBundleIssue> list, string category, string name, string reason, bool optional)
            {
                if (list.Count >= 250) return;
                string key = (category ?? string.Empty) + "\n" + (name ?? string.Empty) + "\n" + (reason ?? string.Empty);
                if (!_issueKeys.Add(key)) return;
                list.Add(new DiagnosticBundleIssue { Category = category, Name = name, Reason = reason, Optional = optional });
            }

            private static string DetectVersion()
            {
                try
                {
                    Assembly assembly = Assembly.GetEntryAssembly() ?? Assembly.GetExecutingAssembly();
                    object[] attributes = assembly.GetCustomAttributes(typeof(AssemblyInformationalVersionAttribute), false);
                    for (int index = 0; index < attributes.Length; index++)
                    {
                        AssemblyInformationalVersionAttribute attribute = attributes[index] as AssemblyInformationalVersionAttribute;
                        if (attribute != null && !string.IsNullOrWhiteSpace(attribute.InformationalVersion)) return attribute.InformationalVersion.Trim();
                    }
                    Version version = assembly.GetName().Version;
                    if (version != null) return version.ToString();
                }
                catch (Exception) { }
                return "неизвестна";
            }
        }
    }
}
