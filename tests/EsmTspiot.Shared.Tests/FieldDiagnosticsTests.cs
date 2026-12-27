using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using EsmTspiot.Shared.Logging;
using EsmTspiot.Shared.Models;
using EsmTspiot.Shared.Services;

namespace EsmTspiot.Shared.Tests
{
    internal static class FieldDiagnosticsTests
    {
        private const string BaseUrl = "http://127.0.0.1:51077";
        private const string KktSerial = "00105700000001";
        private const string FnSerial = "7300000000000001";
        private const string KktInn = "1234567894";
        private const string YamlPassword = "synthetic-yaml-password";
        private const string YamlBearer = "synthetic-yaml-bearer-token";
        private const string YamlAuth = "synthetic-yaml-auth-token";
        private const string YamlBlockToken = "synthetic-yaml-block-token";
        private const string JsonPassword = "synthetic-json-password";
        private const string JsonNewPassword = "synthetic-json-new-password";
        private const string JsonEspToken = "synthetic-json-esp-token";
        private const string JsonAccessToken = "synthetic-json-access-token";
        private const string JsonBearer = "synthetic-json-bearer-token";
        private const string JsonLmPass = "synthetic-json-lm-pass";
        private const string JsonLmToken = "synthetic-json-lm-token";
        private const string TimestampPattern =
            @"\d{2}:\d{2}:\d{2}(?:\.\d+)?(?:Z|[+-]\d{2}:\d{2})?";

        internal static void FieldTraceDecisionWritesTimestampedMainLogOnly()
        {
            string directory = CreateTempDirectory("field_decision");
            try
            {
                FileLogSink sink = new FileLogSink(directory, "main.log");
                FieldTrace.Start(sink);
                string marker = "DECISION-" + Guid.NewGuid().ToString("N");
                FieldTrace.Decision(marker + " kkt=" + KktSerial + " inn=" + KktInn);

                string main = WaitForTrace(sink.LogFilePath, marker);
                AssertContains(main, marker);
                AssertContains(main, KktSerial);
                AssertContains(main, KktInn);
                AssertTrue(Regex.IsMatch(main, TimestampPattern),
                    "FieldTrace.Decision must write a timestamped line to the main log.");
                AssertTrue(!string.IsNullOrEmpty(FieldTrace.HttpLogPath),
                    "FieldTrace.Start must expose a non-empty HTTP log path.");
                AssertFalse(PathsEqual(FieldTrace.HttpLogPath, sink.LogFilePath),
                    "HTTP trace must use a separate file from the main log.");
                string http = ReadFileShared(FieldTrace.HttpLogPath);
                AssertFalse(http.IndexOf(marker, StringComparison.Ordinal) >= 0,
                    "FieldTrace.Decision must not write its decision text to the HTTP log.");
            }
            finally
            {
                DeleteDirectoryQuietly(directory);
            }
        }

        internal static void FieldTraceMaskPreservesFiscalIdsAndHidesSecrets()
        {
            string source = SyntheticEspYaml() +
                "\n{\"kktSerial\":\"" + KktSerial + "\",\"fnSerial\":\"" + FnSerial +
                "\",\"kktInn\":\"" + KktInn + "\",\"password\":\"" + JsonPassword +
                "\",\"newPassword\":\"" + JsonNewPassword + "\",\"espToken\":\"" + JsonEspToken +
                "\",\"accessToken\":\"" + JsonAccessToken + "\",\"authorization\":\"Bearer " +
                JsonBearer + "\",\"lm\":{\"pass\":\"" + JsonLmPass + "\",\"token\":\"" +
                JsonLmToken + "\"}}";

            string masked = FieldTrace.Mask(source);

            AssertContains(masked, KktSerial);
            AssertContains(masked, FnSerial);
            AssertContains(masked, KktInn);
            string[] secrets =
            {
                YamlPassword, YamlBearer, YamlAuth, YamlBlockToken,
                JsonPassword, JsonNewPassword, JsonEspToken, JsonAccessToken,
                JsonBearer, JsonLmPass, JsonLmToken
            };
            for (int index = 0; index < secrets.Length; index++)
            {
                AssertFalse(masked.IndexOf(secrets[index], StringComparison.Ordinal) >= 0,
                    "FieldTrace.Mask revealed a secret: " + secrets[index] + ".");
            }
            AssertContains(masked, "***");

            string diagnostic = DiagnosticMasker.Mask(source);
            AssertFalse(diagnostic.IndexOf(KktSerial, StringComparison.Ordinal) >= 0,
                "DiagnosticMasker must still mask KKT serials.");
            AssertFalse(diagnostic.IndexOf(FnSerial, StringComparison.Ordinal) >= 0,
                "DiagnosticMasker must still mask FN serials.");
            AssertFalse(diagnostic.IndexOf(KktInn, StringComparison.Ordinal) >= 0,
                "DiagnosticMasker must still mask INN.");
            AssertFalse(diagnostic.IndexOf(YamlPassword, StringComparison.Ordinal) >= 0,
                "DiagnosticMasker must still mask secrets.");
        }

        internal static void FieldTraceHttpLogsGetSettingsAndPost()
        {
            string directory = CreateTempDirectory("field_http");
            try
            {
                FileLogSink sink = new FileLogSink(directory, "main.log");
                FieldTrace.Start(sink);

                string settingsJson =
                    "{\"id\":\"" + KktSerial + "\",\"kktSerial\":\"" + KktSerial +
                    "\",\"fnSerial\":\"" + FnSerial + "\",\"kktInn\":\"" + KktInn +
                    "\",\"settings-marker\":\"settings-ok\",\"password\":\"synthetic-settings-pass\"," +
                    "\"token\":\"synthetic-settings-token\"}";
                string lmGetJson =
                    "{\"address\":\"127.0.0.1\",\"port\":50063,\"login\":\"admin\"," +
                    "\"password\":\"synthetic-init-pass\"}";
                string initJson =
                    "{\"status\":\"ok\",\"post-marker\":\"post-ok\",\"kktSerial\":\"" + KktSerial +
                    "\",\"kktInn\":\"" + KktInn + "\",\"espToken\":\"synthetic-init-token\"}";

                FakeHttpHandler handler = new FakeHttpHandler();
                handler.Enqueue(HttpStatusCode.OK, settingsJson);
                handler.Enqueue(HttpStatusCode.OK, lmGetJson);
                handler.Enqueue(HttpStatusCode.OK, initJson);
                TspiotApiClient client = new TspiotApiClient(new HttpClient(handler));

                ApiResponse settings = client.GetSettingsAsync(
                    BaseUrl, KktSerial, CancellationToken.None).GetAwaiter().GetResult();
                AssertEqual(200, settings.StatusCode, "GET settings must keep its HTTP status.");
                AssertTrue(settings.IsSuccess, "GET settings must stay successful.");
                AssertEqual(settingsJson, settings.ResponseBody,
                    "Field trace must not change the original GET settings response.");

                ApiResponse init = client.InitializeLmAsync(
                    BaseUrl, KktSerial, CancellationToken.None, "127.0.0.1:50063").GetAwaiter().GetResult();
                AssertEqual(200, init.StatusCode, "POST initialization must keep its HTTP status.");
                AssertTrue(init.IsSuccess, "POST initialization must stay successful.");
                AssertFalse(init.ResponseBody.IndexOf("synthetic-init-token", StringComparison.Ordinal) >= 0,
                    "Existing response masking must remain active.");

                IList<ObservedRequest> requests = handler.Requests;
                AssertEqual(3, requests.Count, "Expected GET settings, GET LM settings and POST init.");
                AssertRequest(requests[0], "GET", BaseUrl + "/api/v1/settings/" + KktSerial);
                AssertRequest(requests[1], "GET", BaseUrl + "/api/v1/settings/lm/" + KktSerial);
                AssertRequest(requests[2], "POST", BaseUrl + "/api/v1/settings/lm/init/" + KktSerial);
                AssertContains(requests[2].Body, "synthetic-init-pass");

                string trace = WaitForTrace(FieldTrace.HttpLogPath, "post-ok");
                string settingsUrl = BaseUrl + "/api/v1/settings/" + KktSerial;
                string lmGetUrl = BaseUrl + "/api/v1/settings/lm/" + KktSerial;
                string initUrl = BaseUrl + "/api/v1/settings/lm/init/" + KktSerial;
                int settingsIndex = trace.IndexOf(settingsUrl, StringComparison.Ordinal);
                int lmGetIndex = trace.IndexOf(lmGetUrl, StringComparison.Ordinal);
                int initIndex = trace.IndexOf(initUrl, StringComparison.Ordinal);
                AssertTrue(settingsIndex >= 0, "HTTP trace must contain GET settings.");
                AssertTrue(lmGetIndex > settingsIndex, "HTTP trace must keep request chronology.");
                AssertTrue(initIndex > lmGetIndex, "HTTP trace must contain POST initialization after GET.");
                AssertContains(trace, KktSerial);
                AssertContains(trace, FnSerial);
                AssertContains(trace, KktInn);
                AssertContains(trace, "GET");
                AssertContains(trace, "POST");
                AssertContains(trace, "200");
                AssertContains(trace, "***");
                AssertTrue(Regex.IsMatch(trace, TimestampPattern),
                    "HTTP trace entries must carry time.");
                AssertFalse(trace.IndexOf("synthetic-settings-pass", StringComparison.Ordinal) >= 0,
                    "GET settings password must be masked in HTTP trace.");
                AssertFalse(trace.IndexOf("synthetic-settings-token", StringComparison.Ordinal) >= 0,
                    "GET settings token must be masked in HTTP trace.");
                AssertFalse(trace.IndexOf("synthetic-init-pass", StringComparison.Ordinal) >= 0,
                    "POST password must be masked in HTTP trace.");
                AssertFalse(trace.IndexOf("synthetic-init-token", StringComparison.Ordinal) >= 0,
                    "Reflected token must be masked in HTTP trace.");
            }
            finally
            {
                DeleteDirectoryQuietly(directory);
            }
        }

        internal static void FieldTraceHttpLogsErrorBodies()
        {
            string directory = CreateTempDirectory("field_http_errors");
            try
            {
                FileLogSink sink = new FileLogSink(directory, "main.log");
                FieldTrace.Start(sink);

                string body400 =
                    "{\"error\":{\"code\":1026,\"token\":\"synthetic-4xx-token\"," +
                    "\"kktInn\":\"" + KktInn + "\",\"text\":\"synthetic-4xx-error\"}}";
                string body503 =
                    "{\"password\":\"synthetic-5xx-pass\",\"kktSerial\":\"" + KktSerial +
                    "\",\"detail\":\"synthetic-5xx-error\"}";
                FakeHttpHandler handler = new FakeHttpHandler();
                handler.Enqueue(HttpStatusCode.BadRequest, body400);
                handler.Enqueue(HttpStatusCode.ServiceUnavailable, body503);
                TspiotApiClient client = new TspiotApiClient(new HttpClient(handler));

                ApiResponse response400 = client.GetSettingsAsync(
                    BaseUrl, "error-400", CancellationToken.None).GetAwaiter().GetResult();
                ApiResponse response503 = client.GetSettingsAsync(
                    BaseUrl, "error-503", CancellationToken.None).GetAwaiter().GetResult();

                AssertEqual(400, response400.StatusCode, "4xx status must remain unchanged.");
                AssertFalse(response400.IsSuccess, "4xx response must stay unsuccessful.");
                AssertEqual(body400, response400.ResponseBody,
                    "4xx response body must remain unchanged.");
                AssertEqual(503, response503.StatusCode, "5xx status must remain unchanged.");
                AssertFalse(response503.IsSuccess, "5xx response must stay unsuccessful.");
                AssertEqual(body503, response503.ResponseBody,
                    "5xx response body must remain unchanged.");

                string trace = WaitForTrace(FieldTrace.HttpLogPath, "synthetic-5xx-error");
                AssertContains(trace, "synthetic-4xx-error");
                AssertContains(trace, "synthetic-5xx-error");
                AssertContains(trace, "400");
                AssertContains(trace, "503");
                AssertContains(trace, KktInn);
                AssertContains(trace, KktSerial);
                AssertContains(trace, "***");
                AssertFalse(trace.IndexOf("synthetic-4xx-token", StringComparison.Ordinal) >= 0,
                    "4xx body token must be masked.");
                AssertFalse(trace.IndexOf("synthetic-5xx-pass", StringComparison.Ordinal) >= 0,
                    "5xx body password must be masked.");
            }
            finally
            {
                DeleteDirectoryQuietly(directory);
            }
        }

        internal static void FieldTraceHttpLogsNoContentWithoutBody()
        {
            string directory = CreateTempDirectory("field_http_204");
            try
            {
                FileLogSink sink = new FileLogSink(directory, "main.log");
                FieldTrace.Start(sink);

                FakeHttpHandler handler = new FakeHttpHandler();
                handler.EnqueueNoBody(HttpStatusCode.NoContent);
                TspiotApiClient client = new TspiotApiClient(new HttpClient(handler));

                ApiResponse response = client.GetSettingsAsync(
                    BaseUrl, "no-content-204", CancellationToken.None).GetAwaiter().GetResult();
                AssertEqual(204, response.StatusCode, "204 status must be preserved.");
                AssertTrue(response.IsSuccess, "204 must stay successful.");
                AssertEqual(string.Empty, response.ResponseBody,
                    "204 without a body must keep an empty response body.");

                string trace = WaitForTrace(FieldTrace.HttpLogPath, "no-content-204");
                AssertContains(trace, "no-content-204");
                AssertContains(trace, "204");
                AssertTrue(Regex.IsMatch(trace, TimestampPattern),
                    "204 trace entry must carry time.");
            }
            finally
            {
                DeleteDirectoryQuietly(directory);
            }
        }

        internal static void FieldTraceHttpLogsCancellationAndLoss()
        {
            string directory = CreateTempDirectory("field_http_lifecycle");
            try
            {
                FileLogSink sink = new FileLogSink(directory, "main.log");
                FieldTrace.Start(sink);

                const string cancelId = "00105700000009";
                const string lossId = "00105700000008";
                ManualResetEventSlim started = new ManualResetEventSlim(false);
                FakeHttpHandler cancelHandler = new FakeHttpHandler();
                cancelHandler.Responder = delegate(HttpRequestMessage request, CancellationToken token)
                {
                    started.Set();
                    TaskCompletionSource<HttpResponseMessage> pending =
                        new TaskCompletionSource<HttpResponseMessage>();
                    token.Register(delegate { pending.TrySetCanceled(); });
                    return pending.Task;
                };
                TspiotApiClient cancelClient = new TspiotApiClient(new HttpClient(cancelHandler));
                using (CancellationTokenSource cancellation = new CancellationTokenSource())
                {
                    Task<ApiResponse> pending = cancelClient.GetSettingsAsync(
                        BaseUrl, cancelId, cancellation.Token);
                    AssertTrue(started.Wait(5000), "Expected the request to reach the handler.");
                    cancellation.Cancel();
                    bool canceled = false;
                    try
                    {
                        pending.GetAwaiter().GetResult();
                    }
                    catch (OperationCanceledException)
                    {
                        canceled = true;
                    }
                    AssertTrue(canceled, "Caller cancellation must stay visible to the caller.");
                }

                FakeHttpHandler lossHandler = new FakeHttpHandler();
                lossHandler.EnqueueFailure(new HttpRequestException(
                    "synthetic connection lost token=synthetic-loss-token"));
                TspiotApiClient lossClient = new TspiotApiClient(new HttpClient(lossHandler));
                ApiResponse lost = lossClient.GetSettingsAsync(
                    BaseUrl, lossId, CancellationToken.None).GetAwaiter().GetResult();
                AssertTrue(lost.IsConnectionFailure, "Lost connection must stay a connection failure.");
                AssertEqual(0, lost.StatusCode, "Lost connection must stay without an HTTP status.");
                AssertContains(lost.ResponseBody, "synthetic connection lost");

                string trace = WaitForTrace(FieldTrace.HttpLogPath,
                    "synthetic connection lost", "settings/" + cancelId);
                AssertContains(trace, "settings/" + cancelId);
                AssertContains(trace, "settings/" + lossId);
                AssertContains(trace, "synthetic connection lost");
                AssertTrue(
                    ContainsIgnoreCase(trace, "отмен") ||
                    ContainsIgnoreCase(trace, "cancel") ||
                    ContainsIgnoreCase(trace, "исключ") ||
                    ContainsIgnoreCase(trace, "error") ||
                    ContainsIgnoreCase(trace, "ошиб") ||
                    ContainsIgnoreCase(trace, "timeout") ||
                    ContainsIgnoreCase(trace, "таймаут") ||
                    ContainsIgnoreCase(trace, "потер"),
                    "HTTP trace must record cancellation or connection loss.");
                AssertFalse(trace.IndexOf("synthetic-loss-token", StringComparison.Ordinal) >= 0,
                    "Transport error details containing a secret must be masked.");
            }
            finally
            {
                DeleteDirectoryQuietly(directory);
            }
        }

        internal static void FieldTraceHttpLogsParallelRequests()
        {
            string directory = CreateTempDirectory("field_http_parallel");
            try
            {
                FileLogSink sink = new FileLogSink(directory, "main.log");
                FieldTrace.Start(sink);

                const int count = 6;
                string[] ids = new string[count];
                string[] expected = new string[count];
                for (int index = 0; index < count; index++)
                {
                    ids[index] = "0010570000000" + (index + 1);
                    expected[index] =
                        "{\"id\":\"" + ids[index] + "\",\"kktSerial\":\"" + ids[index] +
                        "\",\"fnSerial\":\"" + FnSerial + "\",\"kktInn\":\"" + KktInn +
                        "\",\"marker\":\"parallel-body-" + index +
                        "\",\"token\":\"parallel-secret-" + index + "\"}";
                }

                int startedCount = 0;
                ManualResetEventSlim allStarted = new ManualResetEventSlim(false);
                TaskCompletionSource<bool> release = new TaskCompletionSource<bool>();
                FakeHttpHandler handler = new FakeHttpHandler();
                handler.Responder = delegate(HttpRequestMessage request, CancellationToken token)
                {
                    string id = request.RequestUri.Segments[
                        request.RequestUri.Segments.Length - 1];
                    int index = int.Parse(id.Substring(id.Length - 1)) - 1;
                    string body = expected[index];
                    if (Interlocked.Increment(ref startedCount) == count)
                    {
                        allStarted.Set();
                    }
                    return release.Task.ContinueWith(delegate(Task<bool> ignored)
                    {
                        return new HttpResponseMessage(HttpStatusCode.OK)
                        {
                            Content = new StringContent(body, Encoding.UTF8, "application/json")
                        };
                    });
                };
                TspiotApiClient client = new TspiotApiClient(new HttpClient(handler));

                Task<ApiResponse>[] tasks = new Task<ApiResponse>[count];
                for (int index = 0; index < count; index++)
                {
                    tasks[index] = client.GetSettingsAsync(
                        BaseUrl, ids[index], CancellationToken.None);
                }
                AssertTrue(allStarted.Wait(5000),
                    "Expected all parallel requests to be in flight together.");
                release.TrySetResult(true);
                Task.WhenAll(tasks).GetAwaiter().GetResult();

                List<string> required = new List<string>();
                for (int index = 0; index < count; index++)
                {
                    AssertEqual(200, tasks[index].Result.StatusCode,
                        "Parallel response status must stay unchanged.");
                    AssertEqual(expected[index], tasks[index].Result.ResponseBody,
                        "Parallel response body must stay unchanged.");
                    required.Add("parallel-body-" + index);
                    required.Add(ids[index]);
                }

                string trace = WaitForTrace(FieldTrace.HttpLogPath, required.ToArray());
                for (int index = 0; index < count; index++)
                {
                    AssertContains(trace, ids[index]);
                    AssertContains(trace, "parallel-body-" + index);
                    AssertFalse(trace.IndexOf("parallel-secret-" + index, StringComparison.Ordinal) >= 0,
                        "Parallel response secret must be masked.");
                }
                AssertTrue(CountOccurrences(trace, "GET") >= count,
                    "HTTP trace must contain every parallel request.");
                AssertContains(trace, "***");
            }
            finally
            {
                DeleteDirectoryQuietly(directory);
            }
        }

        internal static void FieldTraceWriteFailureDoesNotChangeHttpResponse()
        {
            string directory = CreateTempDirectory("field_http_failure");
            try
            {
                string blocker = Path.Combine(directory, "blocker");
                File.WriteAllText(blocker, "not a directory");
                FileLogSink sink = new FileLogSink(blocker, "main.log");
                AssertFalse(sink.TryAppend("probe"),
                    "The synthetic blocker must reject log writes.");

                FieldTrace.Start(sink);
                AssertTrue(!string.IsNullOrEmpty(FieldTrace.HttpLogPath),
                    "FieldTrace.Start must still expose the HTTP log path.");

                string body =
                    "{\"ok\":true,\"kktSerial\":\"" + KktSerial + "\",\"kktInn\":\"" + KktInn + "\"}";
                FakeHttpHandler handler = new FakeHttpHandler();
                handler.Enqueue(HttpStatusCode.OK, body);
                TspiotApiClient client = new TspiotApiClient(new HttpClient(handler));

                ApiResponse response = client.GetSettingsAsync(
                    BaseUrl, KktSerial, CancellationToken.None).GetAwaiter().GetResult();
                AssertEqual(200, response.StatusCode,
                    "Write failure must not change the HTTP status.");
                AssertTrue(response.IsSuccess, "Write failure must not fail the response.");
                AssertEqual(body, response.ResponseBody,
                    "Write failure must not change the original response body.");
                FieldTrace.Decision("decision while log writing fails");
                AssertEqual(1, handler.Requests.Count,
                    "Write failure must not suppress the actual HTTP request.");
            }
            finally
            {
                DeleteDirectoryQuietly(directory);
            }
        }

        internal static void DiagnosticBundleReadsFullJournalFromBothLogs()
        {
            string directory = CreateTempDirectory("field_bundle_journal");
            try
            {
                FileLogSink sink = new FileLogSink(directory, "main.log");
                FieldTrace.Start(sink);
                FieldTrace.Decision("MAIN-JOURNAL-START");
                string longDecision =
                    "MAIN-JOURNAL-FILL " + new string('m', 800000) +
                    " MAIN-MIDDLE-MARKER " + new string('n', 800000) +
                    " MAIN-JOURNAL-END";
                FieldTrace.Decision(longDecision);

                string body =
                    "{\"kktSerial\":\"" + KktSerial + "\",\"kktInn\":\"" + KktInn +
                    "\",\"token\":\"synthetic-journal-token\"," +
                    "\"journal-marker\":\"http-journal-end\"}";
                FakeHttpHandler handler = new FakeHttpHandler();
                handler.Enqueue(HttpStatusCode.OK, body);
                TspiotApiClient client = new TspiotApiClient(new HttpClient(handler));
                ApiResponse response = client.GetSettingsAsync(
                    BaseUrl, "00105700000007", CancellationToken.None).GetAwaiter().GetResult();
                AssertEqual(200, response.StatusCode, "Journal test request must succeed.");

                string mainText = WaitForTrace(sink.LogFilePath, "MAIN-JOURNAL-END");
                string httpText = WaitForTrace(FieldTrace.HttpLogPath, "http-journal-end");
                AssertTrue(mainText.Length > 1500000,
                    "Main journal must exceed the 1500000-character window truncation threshold.");
                string mainFirstLine = FirstNonEmptyLine(mainText);
                string mainLastLine = LastNonEmptyLine(mainText);
                string httpFirstLine = FirstNonEmptyLine(httpText);
                string httpLastLine = LastNonEmptyLine(httpText);
                AssertTrue(mainFirstLine.Length > 0 && mainLastLine.Length > 0 &&
                    httpFirstLine.Length > 0 && httpLastLine.Length > 0,
                    "Expected non-empty first and last lines in both journals.");

                string journal = DiagnosticBundle.ReadFullJournal(
                    sink.LogFilePath, FieldTrace.HttpLogPath);

                AssertContains(journal, "MAIN-JOURNAL-START");
                AssertContains(journal, "MAIN-MIDDLE-MARKER");
                AssertContains(journal, "MAIN-JOURNAL-END");
                AssertContains(journal, "00105700000007");
                AssertContains(journal, "http-journal-end");
                AssertContains(journal, KktSerial);
                AssertContains(journal, KktInn);
                AssertContains(journal, mainFirstLine);
                AssertContains(journal, mainLastLine);
                AssertContains(journal, httpFirstLine);
                AssertContains(journal, httpLastLine);
                AssertTrue(journal.Length > 1500000,
                    "Full journal must contain both logs without display trimming.");
                AssertFalse(journal.IndexOf("synthetic-journal-token", StringComparison.Ordinal) >= 0,
                    "Journal copy must not reveal a secret.");
            }
            finally
            {
                DeleteDirectoryQuietly(directory);
            }
        }

        internal static void DiagnosticBundleCreatesReadableMaskedZip()
        {
            string root = CreateTempDirectory("bundle_zip");
            try
            {
                string[] secrets;
                string[] markers;
                DiagnosticBundleOptions options = CreateSyntheticBundleTree(
                    root, true, out secrets, out markers);
                string zipPath = Path.Combine(root, "diagnostics.zip");

                DiagnosticBundleResult result = DiagnosticBundle.Create(zipPath, options);

                AssertTrue(result != null, "DiagnosticBundle.Create must return a result.");
                AssertEqual(DiagnosticBundle.SummaryEntryName, result.SummaryArchivePath,
                    "ZIP must use the documented summary entry name.");
                AssertTrue(result.Missing.Count > 0,
                    "Missing synthetic provisioner source must be reported.");
                AssertTrue(result.Entries.Count > 0, "Archive must contain collected files.");
                AssertCleanArchive(result, zipPath, markers, secrets);
            }
            finally
            {
                DeleteDirectoryQuietly(root);
            }
        }

        internal static void DiagnosticBundleIncludesControllerProfilesAndToleratesRotations()
        {
            string profilesRoot = CreateTempDirectory("bundle_controller_profiles");
            string rotatedRoot = CreateTempDirectory("bundle_controller_rotated");
            try
            {
                string[] secrets;
                string[] markers;
                DiagnosticBundleOptions options = CreateSyntheticBundleTree(
                    profilesRoot, true, out secrets, out markers);
                List<string> profileMarkers = new List<string>();
                for (int ordinal = 2; ordinal <= 10; ordinal++)
                {
                    string profileDirectory = Path.Combine(
                        options.ProgramDataRoot,
                        "KRS", "MultiKKT", "DirectControllers", "Profiles",
                        "controller-" + ordinal.ToString(),
                        "ESP", "lmcontroller");
                    WriteSyntheticFile(
                        Path.Combine(profileDirectory, "config.yml"),
                        "controller-profile-config-" + ordinal.ToString() +
                        "-marker\nkktSerial: " + KktSerial + "\n");
                    string marker = "controller-profile-" + ordinal.ToString() + "-log-marker";
                    WriteSyntheticFile(
                        Path.Combine(profileDirectory, "log", "controller.log"),
                        marker + " kktSerial=" + KktSerial + "\r\n");
                    profileMarkers.Add(marker);
                }
                string profilesZip = Path.Combine(profilesRoot, "profiles.zip");
                DiagnosticBundleResult profilesResult = DiagnosticBundle.Create(profilesZip, options);
                AssertTrue(profilesResult.IsComplete,
                    "Ten controller profiles with normal logs must form a complete bundle.");
                AssertCleanArchive(
                    profilesResult,
                    profilesZip,
                    CombineStrings(markers, profileMarkers.ToArray()),
                    secrets);

                string[] rotatedSecrets;
                string[] rotatedMarkers;
                DiagnosticBundleOptions rotatedOptions = CreateSyntheticBundleTree(
                    rotatedRoot, true, out rotatedSecrets, out rotatedMarkers);
                string controllerLogs = Path.Combine(
                    rotatedOptions.ProgramDataRoot, "ESP", "lmcontroller", "log");
                string baseLog = Path.Combine(controllerLogs, "controller.log");
                DateTime now = DateTime.UtcNow;
                File.SetLastWriteTimeUtc(baseLog, now);
                for (int index = 1; index <= 7; index++)
                {
                    string rotated = Path.Combine(
                        controllerLogs, "controller.log." + index.ToString());
                    WriteSyntheticFile(rotated, "rotated-controller-log-" + index.ToString() + "\r\n");
                    File.SetLastWriteTimeUtc(rotated, now.AddMinutes(-index));
                }
                string rotatedZip = Path.Combine(rotatedRoot, "rotated.zip");
                DiagnosticBundleResult rotatedResult = DiagnosticBundle.Create(
                    rotatedZip, rotatedOptions);
                AssertTrue(rotatedResult.IsComplete,
                    "More than five rotated logs in one directory must not be treated as an error.");
                AssertCleanArchive(rotatedResult, rotatedZip, rotatedMarkers, rotatedSecrets);
            }
            finally
            {
                DeleteDirectoryQuietly(profilesRoot);
                DeleteDirectoryQuietly(rotatedRoot);
            }
        }

        internal static void FieldTraceInitializeLmShortCredentials()
        {
            string directory = CreateTempDirectory("field_short_credentials");
            try
            {
                FileLogSink sink = new FileLogSink(directory, "main.log");
                FieldTrace.Start(sink);
                const string serial = "00105700000012";
                const string inn12 = "123456789047";
                const string login = "1";
                const string password = "password-012";
                string lmSettings =
                    "{\"address\":\"127.0.0.1\",\"port\":50063,\"login\":\"" + login +
                    "\",\"password\":\"" + password + "\"}";
                string initResponse =
                    "{\"status\":\"ok\",\"post-marker\":\"short-creds-post-ok\"," +
                    "\"kktSerial\":\"" + serial + "\",\"fnSerial\":\"" + FnSerial +
                    "\",\"kktInn\":\"" + inn12 + "\",\"espToken\":\"synthetic-short-creds-token\"}";
                FakeHttpHandler handler = new FakeHttpHandler();
                handler.Enqueue(HttpStatusCode.OK, lmSettings);
                handler.Enqueue(HttpStatusCode.OK, initResponse);
                TspiotApiClient client = new TspiotApiClient(new HttpClient(handler));

                ApiResponse response = client.InitializeLmAsync(
                    BaseUrl, serial, CancellationToken.None, "127.0.0.1:50063").GetAwaiter().GetResult();
                AssertEqual(200, response.StatusCode, "Short-credential initialization status.");
                AssertTrue(response.IsSuccess, "Short-credential initialization must succeed.");
                AssertEqual(2, handler.Requests.Count, "Expected GET LM settings and POST init.");
                AssertRequest(handler.Requests[0], "GET",
                    BaseUrl + "/api/v1/settings/lm/" + serial);
                AssertRequest(handler.Requests[1], "POST",
                    BaseUrl + "/api/v1/settings/lm/init/" + serial);
                AssertContains(handler.Requests[1].Body, "\"login\":\"" + login + "\"");
                AssertContains(handler.Requests[1].Body, "\"password\":\"" + password + "\"");

                string trace = WaitForTrace(FieldTrace.HttpLogPath, "short-creds-post-ok");
                AssertContains(trace, BaseUrl);
                AssertContains(trace, BaseUrl + "/api/v1/settings/lm/init/" + serial);
                AssertContains(trace, serial);
                AssertContains(trace, inn12);
                AssertFalse(trace.IndexOf(password, StringComparison.Ordinal) >= 0,
                    "A 12-character password must be hidden in the HTTP trace.");
                AssertContains(trace, "***");
            }
            finally
            {
                DeleteDirectoryQuietly(directory);
            }
        }

        internal static void DiagnosticBundleFullJournalHandlesMissingFiles()
        {
            string directory = CreateTempDirectory("bundle_partial_journal");
            try
            {
                string mainPath = Path.Combine(directory, "main.log");
                string missingHttpPath = Path.Combine(directory, "missing_http.log");
                File.WriteAllText(
                    mainPath,
                    "[2026-12-19 10:00:00] main-only-marker kktSerial=" + KktSerial +
                    " kktInn=" + KktInn + "\r\n",
                    new UTF8Encoding(false));

                string journal = DiagnosticBundle.ReadFullJournal(mainPath, missingHttpPath);
                AssertContains(journal, "main-only-marker");
                AssertContains(journal, KktSerial);
                AssertTrue(
                    ContainsIgnoreCase(journal, "неполн") ||
                    ContainsIgnoreCase(journal, "не полн") ||
                    ContainsIgnoreCase(journal, "частичн"),
                    "A missing HTTP journal must return the main journal with an incompleteness mark.");

                string missingMainPath = Path.Combine(directory, "missing_main.log");
                bool failed = false;
                try
                {
                    DiagnosticBundle.ReadFullJournal(missingMainPath, missingHttpPath);
                }
                catch (Exception)
                {
                    failed = true;
                }
                AssertTrue(failed, "Both missing journal files must be an error.");
            }
            finally
            {
                DeleteDirectoryQuietly(directory);
            }
        }

        internal static int RunFieldDiag(string folder)
        {
            if (string.IsNullOrWhiteSpace(folder))
            {
                Console.WriteLine("Usage: --field-diag <new-folder>");
                return 2;
            }

            string root = Path.GetFullPath(folder);
            if (File.Exists(root) ||
                (Directory.Exists(root) && Directory.GetFileSystemEntries(root).Length > 0))
            {
                Console.WriteLine("Field diag folder must be new or empty: " + root);
                return 2;
            }

            try
            {
                Directory.CreateDirectory(root);
                string sourceDirectory = Path.Combine(root, "source");
                string logDirectory = Path.Combine(root, "logs");
                Directory.CreateDirectory(sourceDirectory);
                Directory.CreateDirectory(logDirectory);
                File.WriteAllText(
                    Path.Combine(sourceDirectory, "config_" + KktSerial + ".yml"),
                    SyntheticEspYaml(),
                    new UTF8Encoding(false));
                File.WriteAllText(
                    Path.Combine(sourceDirectory, "external-note.txt"),
                    "synthetic external file\r\nkktSerial=" + KktSerial +
                    "\r\nfnSerial=" + FnSerial + "\r\nkktInn=" + KktInn + "\r\n",
                    new UTF8Encoding(false));

                FileLogSink sink = new FileLogSink(logDirectory, "main.log");
                FieldTrace.Start(sink);
                FieldTrace.Decision("field-diag start synthetic HTTP scenario");

                FakeHttpHandler handler = new FakeHttpHandler();
                handler.CaptureExchanges = true;
                handler.Enqueue(HttpStatusCode.OK,
                    "{\"kktSerial\":\"" + KktSerial + "\",\"fnSerial\":\"" + FnSerial +
                    "\",\"kktInn\":\"" + KktInn +
                    "\",\"settings\":{\"ldbControl\":{\"login\":\"admin\"," +
                    "\"password\":\"synthetic-settings-pass\"}}," +
                    "\"token\":\"synthetic-settings-token\",\"get-marker\":\"get-ok\"}");
                handler.Enqueue(HttpStatusCode.BadRequest,
                    "{\"error\":{\"code\":1026,\"token\":\"synthetic-4xx-token\"," +
                    "\"text\":\"synthetic-4xx-error\"}}");
                handler.Enqueue(HttpStatusCode.ServiceUnavailable,
                    "{\"password\":\"synthetic-5xx-pass\",\"detail\":\"synthetic-5xx-error\"}");
                handler.EnqueueNoBody(HttpStatusCode.NoContent);
                handler.Enqueue(HttpStatusCode.OK,
                    "{\"address\":\"127.0.0.1\",\"port\":50063,\"login\":\"admin\"," +
                    "\"password\":\"synthetic-init-password\"}");
                handler.Enqueue(HttpStatusCode.OK,
                    "{\"status\":\"ok\",\"post-marker\":\"post-ok\",\"kktSerial\":\"" + KktSerial +
                    "\",\"kktInn\":\"" + KktInn + "\",\"espToken\":\"synthetic-init-token\"}");
                handler.EnqueueFailure(new HttpRequestException(
                    "synthetic connection lost token=synthetic-loss-token"));

                TspiotApiClient client = new TspiotApiClient(new HttpClient(handler));
                List<string> chronology = new List<string>();

                ApiResponse settings = client.GetSettingsAsync(
                    BaseUrl, KktSerial, CancellationToken.None).GetAwaiter().GetResult();
                AssertEqual(200, settings.StatusCode, "field-diag GET settings status");
                AddChronology(chronology, "GET settings", settings);

                ApiResponse badRequest = client.GetSettingsAsync(
                    BaseUrl, "00105700000002", CancellationToken.None).GetAwaiter().GetResult();
                AssertEqual(400, badRequest.StatusCode, "field-diag 4xx status");
                AddChronology(chronology, "GET settings 4xx with body", badRequest);

                ApiResponse unavailable = client.GetSettingsAsync(
                    BaseUrl, "00105700000003", CancellationToken.None).GetAwaiter().GetResult();
                AssertEqual(503, unavailable.StatusCode, "field-diag 5xx status");
                AddChronology(chronology, "GET settings 5xx with body", unavailable);

                ApiResponse noContent = client.GetSettingsAsync(
                    BaseUrl, "00105700000005", CancellationToken.None).GetAwaiter().GetResult();
                AssertEqual(204, noContent.StatusCode, "field-diag 204 status");
                AssertEqual(string.Empty, noContent.ResponseBody, "field-diag 204 empty body");
                AddChronology(chronology, "GET settings 204 without body", noContent);

                ApiResponse init = client.InitializeLmAsync(
                    BaseUrl, KktSerial, CancellationToken.None, "127.0.0.1:50063").GetAwaiter().GetResult();
                AssertEqual(200, init.StatusCode, "field-diag POST init status");
                AddChronology(chronology, "GET LM settings and POST init", init);

                ApiResponse lost = client.GetSettingsAsync(
                    BaseUrl, "00105700000004", CancellationToken.None).GetAwaiter().GetResult();
                AssertTrue(lost.IsConnectionFailure, "field-diag connection loss classification");
                AddChronology(chronology, "GET settings connection loss", lost);

                FieldTrace.Decision("field-diag completed synthetic HTTP scenario");
                string longDecision =
                    "field-diag-journal-fill " + new string('f', 800000) +
                    " FIELD-DIAG-MIDDLE-MARKER " + new string('g', 800000) +
                    " field-diag-journal-tail";
                FieldTrace.Decision(longDecision);
                string mainText = WaitForTrace(sink.LogFilePath, "field-diag-journal-tail");
                string httpPath = FieldTrace.HttpLogPath;
                string httpText = WaitForTrace(httpPath, "synthetic connection lost");
                AssertTrue(mainText.Length > 1500000,
                    "field-diag main log must exceed 1500000 characters before ReadFullJournal.");
                string mainFirstLine = FirstNonEmptyLine(mainText);
                string mainLastLine = LastNonEmptyLine(mainText);
                string httpFirstLine = FirstNonEmptyLine(httpText);
                string httpLastLine = LastNonEmptyLine(httpText);
                string journalCopy = DiagnosticBundle.ReadFullJournal(sink.LogFilePath, httpPath);
                AssertContains(journalCopy, "field-diag start synthetic HTTP scenario");
                AssertContains(journalCopy, "synthetic connection lost");
                AssertContains(journalCopy, mainFirstLine);
                AssertContains(journalCopy, mainLastLine);
                AssertContains(journalCopy, httpFirstLine);
                AssertContains(journalCopy, httpLastLine);
                AssertTrue(journalCopy.Length > 1500000,
                    "field-diag full journal copy must not be truncated.");
                string journalCopyPath = Path.Combine(root, "journal-copy.txt");
                File.WriteAllText(journalCopyPath, journalCopy, new UTF8Encoding(false));

                string bundleRoot = Path.Combine(root, "bundle-inputs");
                string[] bundleSecrets;
                string[] bundleMarkers;
                DiagnosticBundleOptions bundleOptions = CreateSyntheticBundleTree(
                    bundleRoot, false, out bundleSecrets, out bundleMarkers);
                bundleOptions.MainLogPath = sink.LogFilePath;
                bundleOptions.HttpLogPath = httpPath;
                string zipPath = Path.Combine(root, "diagnostics.zip");
                DiagnosticBundleResult bundleResult = DiagnosticBundle.Create(zipPath, bundleOptions);
                AssertTrue(bundleResult != null, "field-diag bundle result");
                AssertEqual(DiagnosticBundle.SummaryEntryName, bundleResult.SummaryArchivePath,
                    "field-diag summary entry name");
                AssertTrue(bundleResult.Missing.Count > 0, "field-diag missing source evidence");
                string[] fieldMarkers = CombineStrings(bundleMarkers, new[]
                {
                    "field-diag start synthetic HTTP scenario",
                    "field-diag-journal-tail",
                    "synthetic connection lost",
                    "post-ok",
                    "/api/v1/settings/lm/init/" + KktSerial
                });
                string[] fieldSecrets = CombineStrings(bundleSecrets, new[]
                {
                    "synthetic-settings-pass", "synthetic-settings-token",
                    "synthetic-init-pass", "synthetic-init-token",
                    "synthetic-4xx-token", "synthetic-5xx-pass", "synthetic-loss-token"
                });
                ZipInspection zip = AssertCleanArchive(bundleResult, zipPath, fieldMarkers, fieldSecrets);
                AssertFalse(zip.Text.IndexOf("main-log-marker", StringComparison.Ordinal) >= 0,
                    "field-diag ZIP must contain the real main journal, not a synthetic stub.");
                AssertFalse(zip.Text.IndexOf("http-log-marker", StringComparison.Ordinal) >= 0,
                    "field-diag ZIP must contain the real HTTP journal, not a synthetic stub.");
                string exchangePath = Path.Combine(root, "http-exchange.txt");
                File.WriteAllText(
                    exchangePath,
                    BuildExchangeEvidence(handler.Requests),
                    new UTF8Encoding(false));
                string evidencePath = Path.Combine(root, "bundle-evidence.txt");
                File.WriteAllText(
                    evidencePath,
                    BuildBundleEvidence(bundleResult, zip, zipPath),
                    new UTF8Encoding(false));

                StringBuilder requests = new StringBuilder();
                requests.AppendLine("Synthetic field diagnostics chronology");
                requests.AppendLine("main_log=" + sink.LogFilePath);
                requests.AppendLine("http_log=" + httpPath);
                requests.AppendLine("journal_copy=" + journalCopyPath);
                requests.AppendLine("http_exchange=" + exchangePath);
                requests.AppendLine("source=" + sourceDirectory);
                requests.AppendLine("bundle_inputs=" + bundleRoot);
                requests.AppendLine("zip=" + zipPath);
                requests.AppendLine("bundle_evidence=" + evidencePath);
                requests.AppendLine();
                requests.AppendLine("Scenario outcomes:");
                for (int index = 0; index < chronology.Count; index++)
                {
                    requests.AppendLine(chronology[index]);
                }
                requests.AppendLine();
                requests.AppendLine("Actual HTTP requests:");
                IList<ObservedRequest> observed = handler.Requests;
                for (int index = 0; index < observed.Count; index++)
                {
                    requests.AppendLine(
                        observed[index].At.ToString("yyyy-MM-dd HH:mm:ss.fff") + " " +
                        observed[index].Method + " " + observed[index].Url);
                }
                File.WriteAllText(
                    Path.Combine(root, "requests.log"),
                    requests.ToString(),
                    new UTF8Encoding(false));
                string snapshot = Path.Combine(root, "http.log");
                if (!PathsEqual(httpPath, snapshot))
                {
                    File.WriteAllText(snapshot, httpText, new UTF8Encoding(false));
                }

                Console.WriteLine("Field diagnostics artifacts: " + root);
                Console.WriteLine("Diagnostic ZIP: " + zipPath);
                Console.WriteLine("HTTP exchange: " + exchangePath);
                Console.WriteLine("Bundle evidence: " + evidencePath);
                Console.WriteLine("Bundle entries=" + zip.EntryNames.Count +
                    " summary=" + DiagnosticBundle.SummaryEntryName +
                    " archive_readable=true" +
                    " missing=" + bundleResult.Missing.Count +
                    " skipped=" + bundleResult.Skipped.Count +
                    " secrets_absent=true");
                return 0;
            }
            catch (Exception ex)
            {
                Console.WriteLine("Field diagnostics failed: " + ex.Message);
                return 1;
            }
        }

        private static string SyntheticEspYaml()
        {
            return
                "settings:\n" +
                "  ldbControl:\n" +
                "    login: admin\n" +
                "    password: " + YamlPassword + "\n" +
                "    bearer: Bearer " + YamlBearer + "\n" +
                "    authorization: Bearer " + YamlAuth + "\n" +
                "    token: |\n" +
                "      " + YamlBlockToken + "\n" +
                "    gRPCPort: 50063\n" +
                "instance:\n" +
                "  kktSerial: \"" + KktSerial + "\"\n" +
                "  fnSerial: \"" + FnSerial + "\"\n" +
                "  kktInn: \"" + KktInn + "\"\n";
        }

        private static DiagnosticBundleOptions CreateSyntheticBundleTree(
            string root,
            bool includeSyntheticAppLogs,
            out string[] secrets,
            out string[] markers)
        {
            string local = Path.Combine(root, "local");
            string programData = Path.Combine(root, "programdata");
            string programFiles = Path.Combine(root, "programfiles");
            string programFilesX86 = Path.Combine(root, "programfilesx86");
            Directory.CreateDirectory(local);
            Directory.CreateDirectory(programData);
            Directory.CreateDirectory(programFiles);
            Directory.CreateDirectory(programFilesX86);

            string logsDirectory = Path.Combine(local, "EsmTspiotTool", "Logs");
            Directory.CreateDirectory(logsDirectory);
            string mainLogPath = Path.Combine(logsDirectory, "main.log");
            string httpLogPath = Path.Combine(logsDirectory, "http.log");
            string provisionerLogPath = Path.Combine(logsDirectory, "provisioner-steps.log");
            List<string> secretList = new List<string>();
            List<string> markerList = new List<string>();
            markerList.Add(KktSerial);
            markerList.Add(FnSerial);
            markerList.Add(KktInn);

            if (includeSyntheticAppLogs)
            {
                string mainPassword = "synthetic-main-password";
                string mainBearer = "synthetic-main-bearer-token";
                string httpBearer = "synthetic-http-bearer-token";
                WriteSyntheticFile(
                    mainLogPath,
                    "[2026-12-19 10:00:00] main-log-marker kktSerial=" + KktSerial +
                    " kktInn=" + KktInn + "\r\npassword=" + mainPassword +
                    "\r\nbearer=Bearer " + mainBearer + "\r\n");
                WriteSyntheticFile(
                    httpLogPath,
                    "[2026-12-19 10:00:01] http-log-marker kktSerial=" + KktSerial +
                    " kktInn=" + KktInn + "\r\nauthorization=Bearer " + httpBearer + "\r\n");
                markerList.Add("main-log-marker");
                markerList.Add("http-log-marker");
                secretList.Add(mainPassword);
                secretList.Add(mainBearer);
                secretList.Add(httpBearer);
            }

            string esmLogToken = "synthetic-esm-log-token";
            WriteSyntheticFile(
                Path.Combine(programData, "ESP", "ESM", "log", "esm.log"),
                "esm-log-marker kktSerial=" + KktSerial + " kktInn=" + KktInn +
                "\r\ntoken=" + esmLogToken + "\r\n");
            markerList.Add("esm-log-marker");
            secretList.Add(esmLogToken);

            WriteSyntheticFile(
                Path.Combine(programData, "ESP", "ESM", "um", "config_" + KktSerial + ".yml"),
                "# esm-config-marker\n" + SyntheticEspYaml());
            markerList.Add("esm-config-marker");
            secretList.Add(YamlPassword);
            secretList.Add(YamlBearer);
            secretList.Add(YamlAuth);
            secretList.Add(YamlBlockToken);

            string orchestratorBearer = "synthetic-orchestrator-bearer-token";
            string orchestratorPassword = "synthetic-orchestrator-password";
            WriteSyntheticFile(
                Path.Combine(programData, "ESP", "ESM", "um", "config-orchestrator.yml"),
                "esm-orchestrator-marker\nsettings:\n  bearer: Bearer " +
                orchestratorBearer + "\n  password: " + orchestratorPassword +
                "\n  kktInn: \"" + KktInn + "\"\n");
            secretList.Add(orchestratorBearer);
            secretList.Add(orchestratorPassword);

            string controllerLogToken = "synthetic-controller-log-token";
            WriteSyntheticFile(
                Path.Combine(programData, "ESP", "lmcontroller", "log", "controller.log"),
                "controller-log-marker kktSerial=" + KktSerial + " kktInn=" + KktInn +
                "\r\ntoken=" + controllerLogToken + "\r\n");
            markerList.Add("controller-log-marker");
            secretList.Add(controllerLogToken);

            string controllerConfigBearer = "synthetic-controller-config-bearer";
            WriteSyntheticFile(
                Path.Combine(programData, "ESP", "lmcontroller", "config.yml"),
                "controller-config-marker\nbearer: Bearer " + controllerConfigBearer +
                "\nkktSerial: " + KktSerial + "\n");
            markerList.Add("controller-config-marker");
            secretList.Add(controllerConfigBearer);

            string lmLogPassword = "synthetic-lm-log-password";
            WriteSyntheticFile(
                Path.Combine(
                    programData, "KRS", "MultiKKT", "LocalModules", "instance-1",
                    "logs", "lm.log"),
                "lm-log-marker kktSerial=" + KktSerial + " kktInn=" + KktInn +
                "\r\npassword=" + lmLogPassword + "\r\n");
            markerList.Add("lm-log-marker");
            secretList.Add(lmLogPassword);

            string lmConfigPassword = "synthetic-lm-config-password";
            WriteSyntheticFile(
                Path.Combine(
                    programData, "KRS", "MultiKKT", "LocalModules", "instance-1",
                    "config", "regime-local.ini"),
                "lm-config-marker\r\nkktInn=" + KktInn +
                "\r\npassword=" + lmConfigPassword + "\r\n");
            markerList.Add("lm-config-marker");
            secretList.Add(lmConfigPassword);

            DiagnosticBundleOptions options = new DiagnosticBundleOptions();
            options.MainLogPath = mainLogPath;
            options.HttpLogPath = httpLogPath;
            options.ProvisionerStepsLogPath = provisionerLogPath;
            options.LocalAppDataRoot = local;
            options.ProgramDataRoot = programData;
            options.ProgramFilesRoot = programFiles;
            options.ProgramFilesX86Root = programFilesX86;
            options.AppVersion = "11.3.71.0-test";
            secrets = secretList.ToArray();
            markers = markerList.ToArray();
            return options;
        }

        private static void WriteSyntheticFile(string path, string content)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            File.WriteAllText(path, content, new UTF8Encoding(false));
        }

        private static ZipInspection ReadZip(string zipPath)
        {
            ZipInspection inspection = new ZipInspection();
            using (FileStream stream = new FileStream(
                zipPath, FileMode.Open, FileAccess.Read, FileShare.Read))
            using (ZipArchive archive = new ZipArchive(stream, ZipArchiveMode.Read))
            {
                StringBuilder all = new StringBuilder();
                for (int index = 0; index < archive.Entries.Count; index++)
                {
                    ZipArchiveEntry entry = archive.Entries[index];
                    inspection.EntryNames.Add(entry.FullName);
                    using (Stream entryStream = entry.Open())
                    using (StreamReader reader = new StreamReader(entryStream, Encoding.UTF8))
                    {
                        string content = reader.ReadToEnd();
                        if (string.Equals(
                            entry.FullName,
                            DiagnosticBundle.SummaryEntryName,
                            StringComparison.Ordinal))
                        {
                            inspection.HasSummary = true;
                            inspection.Summary = content;
                        }
                        all.Append(content);
                        if (content.Length > 0 && content[content.Length - 1] != '\n')
                        {
                            all.Append('\n');
                        }
                    }
                }
                inspection.Text = all.ToString();
            }
            return inspection;
        }

        private static ZipInspection AssertCleanArchive(
            DiagnosticBundleResult result,
            string zipPath,
            string[] markers,
            string[] secrets)
        {
            AssertTrue(File.Exists(zipPath), "Expected ZIP archive: " + zipPath);
            AssertTrue(File.Exists(result.ZipPath), "Result must point to an existing ZIP.");
            AssertEqual(
                Path.GetFullPath(zipPath),
                Path.GetFullPath(result.ZipPath),
                "ZIP path must match the requested destination.");
            ZipInspection inspection = ReadZip(zipPath);
            AssertTrue(inspection.HasSummary,
                "ZIP must contain " + DiagnosticBundle.SummaryEntryName + ".");
            AssertTrue(inspection.EntryNames.Count > 1,
                "ZIP must contain summary and collected entries.");
            AssertTrue(!string.IsNullOrEmpty(inspection.Summary),
                "Summary entry must not be empty.");
            if (!string.IsNullOrEmpty(result.Version))
            {
                AssertContains(inspection.Summary, result.Version);
            }
            for (int index = 0; index < markers.Length; index++)
            {
                AssertContains(inspection.Text, markers[index]);
            }
            for (int index = 0; index < secrets.Length; index++)
            {
                AssertFalse(
                    inspection.Text.IndexOf(secrets[index], StringComparison.Ordinal) >= 0,
                    "ZIP archive revealed a secret: " + secrets[index] + ".");
            }
            return inspection;
        }

        private static string BuildBundleEvidence(
            DiagnosticBundleResult result,
            ZipInspection zip,
            string zipPath)
        {
            StringBuilder text = new StringBuilder();
            text.AppendLine("Diagnostic bundle evidence");
            text.AppendLine("zip=" + zipPath);
            text.AppendLine("summary_entry=" + DiagnosticBundle.SummaryEntryName);
            text.AppendLine("summary_archive_path=" + result.SummaryArchivePath);
            text.AppendLine("version=" + result.Version);
            text.AppendLine("is_complete=" + result.IsComplete);
            text.AppendLine("entries=" + result.Entries.Count);
            text.AppendLine("zip_entries=" + zip.EntryNames.Count);
            text.AppendLine("missing=" + result.Missing.Count);
            text.AppendLine("skipped=" + result.Skipped.Count);
            text.AppendLine("archive_readable=true");
            text.AppendLine("summary_present=" + zip.HasSummary);
            text.AppendLine("secrets_absent=true");
            text.AppendLine();
            text.AppendLine("ZIP entries:");
            for (int index = 0; index < zip.EntryNames.Count; index++)
            {
                text.AppendLine("  - " + zip.EntryNames[index]);
            }
            text.AppendLine();
            text.AppendLine("Missing sources:");
            for (int index = 0; index < result.Missing.Count; index++)
            {
                text.AppendLine("  - " + result.Missing[index]);
            }
            text.AppendLine();
            text.AppendLine("Skipped sources:");
            for (int index = 0; index < result.Skipped.Count; index++)
            {
                text.AppendLine("  - " + result.Skipped[index]);
            }
            text.AppendLine();
            text.AppendLine("--- diagnostic-summary.txt ---");
            text.AppendLine(zip.Summary ?? string.Empty);
            return text.ToString();
        }

        private static string[] CombineStrings(string[] first, string[] second)
        {
            int firstLength = first == null ? 0 : first.Length;
            int secondLength = second == null ? 0 : second.Length;
            string[] result = new string[firstLength + secondLength];
            int position = 0;
            for (int index = 0; index < firstLength; index++)
            {
                result[position++] = first[index];
            }
            for (int index = 0; index < secondLength; index++)
            {
                result[position++] = second[index];
            }
            return result;
        }

        private static string FirstNonEmptyLine(string text)
        {
            if (string.IsNullOrEmpty(text))
            {
                return string.Empty;
            }
            string[] lines = text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
            for (int index = 0; index < lines.Length; index++)
            {
                if (lines[index].Trim().Length > 0)
                {
                    return lines[index];
                }
            }
            return string.Empty;
        }

        private static string LastNonEmptyLine(string text)
        {
            if (string.IsNullOrEmpty(text))
            {
                return string.Empty;
            }
            string[] lines = text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
            for (int index = lines.Length - 1; index >= 0; index--)
            {
                if (lines[index].Trim().Length > 0)
                {
                    return lines[index];
                }
            }
            return string.Empty;
        }

        private static string BuildExchangeEvidence(IList<ObservedRequest> requests)
        {
            StringBuilder text = new StringBuilder();
            text.AppendLine("Synthetic raw HTTP exchange for comparison with masked logs and ZIP");
            for (int index = 0; index < requests.Count; index++)
            {
                ObservedRequest request = requests[index];
                text.AppendLine("=== " + (index + 1).ToString() + " " +
                    request.At.ToString("yyyy-MM-dd HH:mm:ss.fff") + " ===");
                text.AppendLine(request.Method + " " + request.Url);
                text.AppendLine("Request body:");
                text.AppendLine(request.Body ?? string.Empty);
                if (!string.IsNullOrEmpty(request.TransportError))
                {
                    text.AppendLine("Transport error:");
                    text.AppendLine(request.TransportError);
                }
                else
                {
                    text.AppendLine("Response HTTP " + request.ResponseStatus.ToString());
                    text.AppendLine("Response body:");
                    text.AppendLine(request.ResponseBody ?? string.Empty);
                }
                text.AppendLine();
            }
            return text.ToString();
        }

        private static void AddChronology(
            IList<string> chronology,
            string step,
            ApiResponse response)
        {
            string line = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff") +
                " | " + step + " | " + response.Method + " " + response.Url + " | ";
            if (response.IsConnectionFailure)
            {
                line += "connection failure: " + response.ResponseBody;
            }
            else
            {
                line += "HTTP " + response.StatusCode + (response.IsSuccess ? " OK" : " FAIL");
            }
            chronology.Add(line);
        }

        private static void AssertRequest(ObservedRequest request, string method, string url)
        {
            AssertEqual(method, request.Method, "Expected HTTP method.");
            AssertEqual(url, request.Url, "Expected HTTP URL.");
        }

        private static string CreateTempDirectory(string label)
        {
            string directory = Path.Combine(
                Path.GetTempPath(),
                "esm_tspiot_" + label + "_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(directory);
            return directory;
        }

        private static void DeleteDirectoryQuietly(string directory)
        {
            try
            {
                if (!string.IsNullOrEmpty(directory) && Directory.Exists(directory))
                {
                    Directory.Delete(directory, true);
                }
            }
            catch
            {
            }
        }

        private static string ReadFileShared(string path)
        {
            if (string.IsNullOrEmpty(path) || !File.Exists(path))
            {
                return string.Empty;
            }
            try
            {
                using (FileStream stream = new FileStream(
                    path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                using (StreamReader reader = new StreamReader(stream, Encoding.UTF8))
                {
                    return reader.ReadToEnd();
                }
            }
            catch (IOException)
            {
                return string.Empty;
            }
            catch (UnauthorizedAccessException)
            {
                return string.Empty;
            }
        }

        private static string WaitForTrace(string path, params string[] required)
        {
            string text = string.Empty;
            for (int attempt = 0; attempt < 80; attempt++)
            {
                text = ReadFileShared(path);
                bool ready = !string.IsNullOrEmpty(text);
                if (ready && required != null)
                {
                    for (int index = 0; index < required.Length; index++)
                    {
                        if (text.IndexOf(required[index], StringComparison.Ordinal) < 0)
                        {
                            ready = false;
                            break;
                        }
                    }
                }
                if (ready)
                {
                    return text;
                }
                Thread.Sleep(25);
            }
            return text;
        }

        private static bool PathsEqual(string left, string right)
        {
            if (string.IsNullOrEmpty(left) || string.IsNullOrEmpty(right))
            {
                return false;
            }
            return string.Equals(
                Path.GetFullPath(left), Path.GetFullPath(right), StringComparison.OrdinalIgnoreCase);
        }

        private static bool ContainsIgnoreCase(string text, string expected)
        {
            return text != null &&
                text.IndexOf(expected, StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private static int CountOccurrences(string text, string value)
        {
            if (string.IsNullOrEmpty(text) || string.IsNullOrEmpty(value))
            {
                return 0;
            }
            int count = 0;
            int index = 0;
            while ((index = text.IndexOf(value, index, StringComparison.Ordinal)) >= 0)
            {
                count++;
                index += value.Length;
            }
            return count;
        }

        private static void AssertTrue(bool value, string message)
        {
            if (!value)
            {
                throw new InvalidOperationException(message);
            }
        }

        private static void AssertFalse(bool value, string message)
        {
            if (value)
            {
                throw new InvalidOperationException(message);
            }
        }

        private static void AssertEqual<T>(T expected, T actual, string message)
        {
            if (!object.Equals(expected, actual))
            {
                throw new InvalidOperationException(
                    message + " Expected: " + expected + ". Actual: " + actual + ".");
            }
        }

        private static void AssertContains(string text, string expected)
        {
            if (text == null || text.IndexOf(expected, StringComparison.Ordinal) < 0)
            {
                throw new InvalidOperationException(
                    "Expected text to contain: " + expected + ". Actual: " + text);
            }
        }

        private sealed class ZipInspection
        {
            public ZipInspection()
            {
                EntryNames = new List<string>();
            }

            public IList<string> EntryNames { get; private set; }
            public string Text { get; set; }
            public string Summary { get; set; }
            public bool HasSummary { get; set; }
        }

        private sealed class ObservedRequest
        {
            public string Method { get; set; }
            public string Url { get; set; }
            public string Body { get; set; }
            public DateTime At { get; set; }
            public int ResponseStatus { get; set; }
            public string ResponseBody { get; set; }
            public string TransportError { get; set; }
        }

        private sealed class ResponseStep
        {
            public HttpStatusCode Status { get; set; }
            public string Body { get; set; }
            public bool NoBody { get; set; }
            public Exception Exception { get; set; }
        }

        private sealed class FakeHttpHandler : HttpMessageHandler
        {
            private readonly object _sync = new object();
            private readonly Queue<ResponseStep> _steps = new Queue<ResponseStep>();
            private readonly List<ObservedRequest> _requests = new List<ObservedRequest>();

            public Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> Responder { get; set; }
            public bool CaptureExchanges { get; set; }

            public IList<ObservedRequest> Requests
            {
                get
                {
                    lock (_sync)
                    {
                        return new List<ObservedRequest>(_requests);
                    }
                }
            }

            public void Enqueue(HttpStatusCode status, string body)
            {
                lock (_sync)
                {
                    _steps.Enqueue(new ResponseStep
                    {
                        Status = status,
                        Body = body ?? string.Empty
                    });
                }
            }

            public void EnqueueNoBody(HttpStatusCode status)
            {
                lock (_sync)
                {
                    _steps.Enqueue(new ResponseStep { Status = status, NoBody = true });
                }
            }

            public void EnqueueFailure(Exception exception)
            {
                lock (_sync)
                {
                    _steps.Enqueue(new ResponseStep { Exception = exception });
                }
            }

            protected override Task<HttpResponseMessage> SendAsync(
                HttpRequestMessage request,
                CancellationToken cancellationToken)
            {
                string body = request.Content == null
                    ? string.Empty
                    : request.Content.ReadAsStringAsync().GetAwaiter().GetResult();
                ObservedRequest observed = new ObservedRequest
                {
                    Method = request.Method.Method,
                    Url = request.RequestUri.OriginalString,
                    Body = body,
                    At = DateTime.Now
                };
                lock (_sync)
                {
                    _requests.Add(observed);
                }

                Task<HttpResponseMessage> responseTask;
                Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> responder = Responder;
                if (responder != null)
                {
                    responseTask = responder(request, cancellationToken);
                }
                else
                {
                    ResponseStep step = null;
                    lock (_sync)
                    {
                        if (_steps.Count > 0)
                        {
                            step = _steps.Dequeue();
                        }
                    }
                    if (step == null)
                    {
                        step = new ResponseStep { Status = HttpStatusCode.OK, Body = "{}" };
                    }
                    if (step.Exception != null)
                    {
                        TaskCompletionSource<HttpResponseMessage> failed =
                            new TaskCompletionSource<HttpResponseMessage>();
                        failed.SetException(step.Exception);
                        responseTask = failed.Task;
                    }
                    else if (step.NoBody)
                    {
                        responseTask = Task.FromResult(new HttpResponseMessage(step.Status));
                    }
                    else
                    {
                        responseTask = Task.FromResult(new HttpResponseMessage(step.Status)
                        {
                            Content = new StringContent(
                                step.Body ?? string.Empty, Encoding.UTF8, "application/json")
                        });
                    }
                }
                if (CaptureExchanges)
                {
                    return CaptureResponseAsync(responseTask, observed);
                }
                return responseTask;
            }

            private static async Task<HttpResponseMessage> CaptureResponseAsync(
                Task<HttpResponseMessage> responseTask,
                ObservedRequest observed)
            {
                try
                {
                    HttpResponseMessage response = await responseTask.ConfigureAwait(false);
                    observed.ResponseStatus = (int)response.StatusCode;
                    observed.ResponseBody = response.Content == null
                        ? string.Empty
                        : await response.Content.ReadAsStringAsync().ConfigureAwait(false);
                    return response;
                }
                catch (Exception ex)
                {
                    observed.TransportError = ex.Message;
                    throw;
                }
            }
        }
    }
}
