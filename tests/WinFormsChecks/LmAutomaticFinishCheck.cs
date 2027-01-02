using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using EsmTspiot.Shared.Models;
using EsmTspiot.Shared.Services;
using EsmTspiot.WinForms.Shared;

internal static class LmAutomaticFinishCheck
{
    private const string Working = "\u0420\u0430\u0431\u043e\u0442\u0430\u0435\u0442";
    private static bool _json;
    private static bool _failed;

    private sealed class IsolatedSynchronizationContext : SynchronizationContext
    {
        public override void Post(SendOrPostCallback callback, object state)
        {
            ThreadPool.QueueUserWorkItem(delegate { callback(state); });
        }

        public override SynchronizationContext CreateCopy()
        {
            return new IsolatedSynchronizationContext();
        }
    }

    private static int Main(string[] args)
    {
        string logDir = Environment.GetEnvironmentVariable("MULTIKKT_TEST_LOG_DIR");
        if (!string.IsNullOrEmpty(logDir))
            EsmTspiot.Shared.Logging.FieldTrace.Start(
                new EsmTspiot.Shared.Logging.FileLogSink(logDir, "decisions.log"));

        SynchronizationContext.SetSynchronizationContext(new IsolatedSynchronizationContext());
        string scenario = "all";
        string targetsText = "2,5,10";
        double readyAfter = 175;
        int timeoutTargets = 1;
        int init2035Count = 1;
        bool always2035 = false;
        bool listOnly = false;
        try
        {
            for (int index = 0; index < args.Length; index++)
            {
                string arg = args[index];
                if (arg == "--json") _json = true;
                else if (arg == "--list") listOnly = true;
                else if (arg == "--always-2035") always2035 = true;
                else if (arg == "--scenario") scenario = Next(args, ref index);
                else if (arg == "--targets") targetsText = Next(args, ref index);
                else if (arg == "--ready-after")
                    readyAfter = double.Parse(Next(args, ref index), CultureInfo.InvariantCulture);
                else if (arg == "--timeout-targets")
                    timeoutTargets = int.Parse(Next(args, ref index), CultureInfo.InvariantCulture);
                else if (arg == "--init-2035-count")
                    init2035Count = int.Parse(Next(args, ref index), CultureInfo.InvariantCulture);
                else throw new ArgumentException("Unknown argument: " + arg);
            }
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine("Argument error: " + ex.Message);
            return 2;
        }

        string[] scenarios = {
            "AT-01", "AT-02", "AT-03", "AT-04", "AT-05", "AT-06",
            "AT-07", "AT-08", "AT-09", "AT-10", "AT-11", "AT-12",
            "AT-13", "AT-14", "AT-15", "AT-16", "AT-17", "AT-18",
            "AT-19", "AT-20", "AT-21", "AT-22", "AT-23",
            "AT-24", "AT-25", "AT-26", "AT-27", "AT-28",
            "AT-29", "AT-30", "AT-31", "AT-32", "AT-33", "AT-34", "AT-35"
        };
        if (listOnly)
        {
            foreach (string item in scenarios) Console.WriteLine(item);
            return 0;
        }
        if (scenario != "all")
        {
            bool known = false;
            foreach (string item in scenarios) if (item == scenario) known = true;
            if (!known)
            {
                Console.Error.WriteLine("Unknown scenario: " + scenario);
                return 2;
            }
        }

        if (Want(scenario, "AT-01")) Run("AT-01 two different INNs with two free LMs", RunAt01);
        if (Want(scenario, "AT-02")) Run("AT-02 three KKTs two INNs one launch on shared LM", RunAt02);
        if (Want(scenario, "AT-03")) Run("AT-03 ESM 5995 controller/self LM 6995 allowed", RunAt03);
        if (Want(scenario, "AT-04")) Run("AT-04 one real LM address for two INNs rejected", RunAt04);
        if (Want(scenario, "AT-04"))
            Run("AT-04 direct LM foreign INN with confirmed binding blocks launch and readiness", RunDirectForeignInn);
        if (Want(scenario, "AT-05"))
            Run("AT-05 HTTP 500/2035 retry only after check", delegate { RunAt05(init2035Count, always2035, "AT-05"); });
        if (Want(scenario, "AT-06")) Run("AT-06 409/2073 already in progress", RunAt06);
        if (Want(scenario, "AT-07")) Run("AT-07 lost response without blind retry", RunAt07);
        if (Want(scenario, "AT-08"))
            Run("AT-08 cancellation propagates from wait preserving components (FinishAutomaticModules boundary)", RunAt08);
        if (Want(scenario, "AT-09"))
        {
            List<int> counts = ParseCounts(targetsText);
            foreach (int count in counts)
            {
                int targetCount = count;
                Run("AT-09 expiry and per-target 180s targets=" + targetCount.ToString(CultureInfo.InvariantCulture),
                    delegate { RunAt09(targetCount, timeoutTargets, readyAfter); });
            }
            if (scenario == "all")
            {
                Run("AT-09 shared unreachable LM two KKT same INN total 180s", RunAt09SharedUnavailable);
                Run("AT-09 slow first read A 40s B own 180s total 220", RunAt09SlowFirstRead);
                Run("AT-09 targets=10 timeouts=0 readyAfter=180", delegate { RunAt09(10, 0, 180); });
                Run("AT-09 targets=10 timeouts=9 readyAfter=180", delegate { RunAt09(10, 9, 180); });
            }
        }
        if (Want(scenario, "AT-10")) Run("AT-10 ready LMs without reinitialization", RunAt10);
        if (Want(scenario, "AT-11")) Run("AT-11 all suitable LMs installed without MSI", RunAt11);
        if (Want(scenario, "AT-12")) Run("AT-12 route change before request rejected", RunAt12);
        if (Want(scenario, "AT-13")) Run("AT-13 other INN LM unavailable vs unproven route", RunAt13);
        if (Want(scenario, "AT-14"))
        {
            foreach (int count in ParseCounts(targetsText))
            {
                int targetCount = count;
                Run("AT-14 not_configured transition targets=" + targetCount.ToString(CultureInfo.InvariantCulture),
                    delegate { RunAt14(targetCount); });
            }
        }
        if (Want(scenario, "AT-15")) Run("AT-15 slow reads at 175/179/180 deadline", RunAt15);
        if (Want(scenario, "AT-16")) Run("AT-16 persistent 2035 until 180s budget expires", delegate { RunAt16(init2035Count); });
        if (Want(scenario, "AT-17")) Run("AT-17 first KKT pre-send failure second initializes shared LM", RunAt17);
        if (Want(scenario, "AT-18")) Run("AT-18 A1 B A2 shared LM budget from first check", RunAt18);
        if (Want(scenario, "AT-19")) Run("AT-19 localhost and loopback aliases of one LM", RunAt19);
        if (Want(scenario, "AT-20")) Run("AT-20 HTTP 200 with actual LM states", RunAt20);
        if (Want(scenario, "AT-21")) Run("AT-21 lost response after request execution", RunAt21);
        if (Want(scenario, "AT-22")) Run("AT-22 cancellation during network read before init", RunAt22);
        if (Want(scenario, "AT-23")) Run("AT-23 rerun same page after timeout", RunAt23);
        if (Want(scenario, "AT-24"))
        {
            Run("AT-24 shared LM ready at 180 individual checks", RunAt24ReadyAt180);
            Run("AT-24 boundary conflict no readiness copy", RunAt24BoundaryConflict);
            Run("AT-24 conflicting controller binding", RunAt24WrongBindingController);
            Run("AT-24 conflicting ESM identity", RunAt24WrongBindingIdentity);
        }
        if (Want(scenario, "AT-25")) Run("AT-25 first ESM wait second KKT immediate init", RunAt25);
        if (Want(scenario, "AT-26")) Run("AT-26 other address work does not consume A budget", RunAt26);
        if (Want(scenario, "AT-27"))
        {
            Run("AT-27 explicit 2035 safe retry after 15s", RunAt27SafeRetryAfter2035);
            Run("AT-27 lost retry response no blind repeat", RunAt27LostRetryResponseNoBlindRepeat);
        }
        if (Want(scenario, "AT-28"))
        {
            Run("AT-28 pre-POST GET failure second KKT POST", RunAt28CoordinatorPreSendFailure);
            Run("AT-28 pre-POST first then sent lost response no duplicate", RunAt28CoordinatorAfterSendNoDuplicate);
            Run("AT-28 real TspiotApiClient GET failure and POST once", RunAt28RealClient);
        }
        if (Want(scenario, "AT-29")) Run("AT-29 HTTP 200 timeout and not_configured are not errors", RunAt29);
        if (Want(scenario, "AT-30")) Run("AT-30 controlled retries after 60s with fresh verified bundle", RunAt30);
        if (Want(scenario, "AT-31")) Run("AT-31 controlled retries capped at 2 and 180s post deadline", RunAt31);
        if (Want(scenario, "AT-32")) Run("AT-32 shared LM one INN controlled retry shared per address", RunAt32);
        if (Want(scenario, "AT-33")) Run("AT-33 controlled retry safety after lost response and changed INN", RunAt33);
        if (Want(scenario, "AT-34")) Run("AT-34 initialization started with ESM 5995 direct INN confirmed", RunAt34);
        if (Want(scenario, "AT-35")) Run("AT-35 verify neighbours, live inst and resumed address budget", RunAt35);

        if (_failed)
        {
            Console.Error.WriteLine("Automatic finish checks failed: " + _failed.ToString(CultureInfo.InvariantCulture));
            return 1;
        }
        if (!_json) Console.WriteLine("All automatic finish checks passed.");
        return 0;
    }

    private static string Next(string[] args, ref int index)
    {
        index++;
        if (index >= args.Length) throw new ArgumentException("Missing value after -- argument.");
        return args[index];
    }

    private static bool Want(string scenario, string name)
    {
        return scenario == "all" || scenario == name;
    }

    private static List<int> ParseCounts(string text)
    {
        List<int> result = new List<int>();
        foreach (string part in (text ?? string.Empty).Split(','))
        {
            int value;
            if (!int.TryParse(part.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out value) ||
                value < 1 || value > 20)
                throw new ArgumentException("Targets must be a comma-separated list from 1 to 20.");
            result.Add(value);
        }
        if (result.Count == 0) throw new ArgumentException("At least one target count is required.");
        return result;
    }

    private static void Run(string name, Action test)
    {
        try
        {
            test();
            if (!_json) Console.WriteLine("PASS " + name);
            else Console.WriteLine("{\"check\":\"" + Escape(name) + "\",\"status\":\"PASS\"}");
        }
        catch (Exception ex)
        {
            _failed = true;
            if (_json)
                Console.WriteLine("{\"check\":\"" + Escape(name) + "\",\"status\":\"FAIL\",\"error\":\"" +
                    Escape(ex.Message) + "\"}");
            else Console.Error.WriteLine("FAIL " + name + ": " + ex.Message);
        }
    }

    private static void RunAt01()
    {
        using (Fixture f = new Fixture())
        {
            string targetA = "127.0.0.1:17995";
            string targetB = "127.0.0.1:17997";
            KktSpec a = f.AddKkt("00105700000001", "1234567894", 1, targetA);
            KktSpec b = f.AddKkt("00105700000002", "7701234560", 2, targetB);
            f.Target(targetA).State = "not_configured";
            f.Target(targetB).State = "not_configured";
            f.OnInitialize = delegate(KktSpec spec)
            {
                f.Target(f.Route(spec)).State = "ready";
                f.Target(f.Route(spec)).Inn = spec.Inn;
                return Success("{}");
            };
            FullAutomaticLocalSetupOutcome outcome = f.Run(new[] { a, b });
            Require(outcome.KktStates[a.Serial] == ReadyText, "AT-01 first LM must be ready");
            Require(outcome.KktStates[b.Serial] == ReadyText, "AT-01 second LM must be ready");
            Require(outcome.Complete, "AT-01 setup must complete");
            Require(f.Api.InitCalls == 2, "AT-01 each distinct LM must be initialized once");
            Require(f.Api.InitCallsByTarget[targetA] == 1 && f.Api.InitCallsByTarget[targetB] == 1,
                "AT-01 initialization targets must stay independent");
            EmitMetrics("AT-01", f);
        }
    }

    private static void RunAt02()
    {
        using (Fixture f = new Fixture())
        {
            string shared = "127.0.0.1:17995";
            string other = "127.0.0.1:17997";
            KktSpec k1 = f.AddKkt("00105700000001", "1234567894", 1, shared);
            KktSpec k2 = f.AddKkt("00105700000002", "1234567894", 2, shared);
            KktSpec k3 = f.AddKkt("00105700000003", "7701234560", 3, other);
            f.Target(shared).State = "not_configured";
            f.Target(other).State = "not_configured";
            f.OnInitialize = delegate(KktSpec spec)
            {
                f.Target(f.Route(spec)).State = "ready";
                f.Target(f.Route(spec)).Inn = spec.Inn;
                return Success("{}");
            };
            FullAutomaticLocalSetupOutcome outcome = f.Run(new[] { k1, k2, k3 });
            Require(outcome.KktStates[k1.Serial] == ReadyText &&
                outcome.KktStates[k2.Serial] == ReadyText &&
                outcome.KktStates[k3.Serial] == ReadyText, "AT-02 all three KKTs must be ready");
            Require(outcome.Complete, "AT-02 setup must complete");
            Require(f.Api.InitCalls == 2, "AT-02 only two INN-owned LMs must be initialized");
            Require(f.Api.InitCallsByTarget[shared] == 1, "AT-02 shared LM must be launched once for both KKTs");
            Require(f.Api.InitCallsByTarget[other] == 1, "AT-02 second INN must initialize its LM once");
            EmitMetrics("AT-02", f);
        }
    }

    private static void RunAt03()
    {
        using (Fixture f = new Fixture())
        {
            string target = "127.0.0.1:17997";
            KktSpec kkt = f.AddKkt("00105700000001", "1234567894", 1, target);
            kkt.EsmInfoPort = 5995;
            f.Target(target).State = "not_configured";
            f.OnInitialize = delegate(KktSpec spec)
            {
                Require(f.Route(spec) == target, "AT-03 initialization must target the self-confirmed LM 6995");
                f.Target(target).State = "ready";
                f.Target(target).Inn = spec.Inn;
                return Success("{}");
            };
            FullAutomaticLocalSetupOutcome outcome = f.Run(new[] { kkt });
            Require(outcome.KktStates[kkt.Serial] == ReadyText, "AT-03 LM own 6995 status must be accepted");
            Require(outcome.Complete, "AT-03 setup must complete");
            Require(f.Api.InitCalls == 1, "AT-03 initialization must be sent once");
            Require(f.Api.InitCallsByTarget[target] == 1, "AT-03 ESM 5995 report must not redirect the request");
            EmitMetrics("AT-03", f);
        }
    }

    private static void RunAt04()
    {
        using (Fixture f = new Fixture())
        {
            string target = "127.0.0.1:17995";
            KktSpec a = f.AddKkt("00105700000001", "1234567894", 1, target);
            KktSpec b = f.AddKkt("00105700000002", "7701234560", 2, target);
            f.Target(target).State = "not_configured";
            f.OnInitialize = delegate(KktSpec spec)
            {
                throw new InvalidOperationException("AT-04 must not initialize a shared address for different INNs");
            };
            FullAutomaticLocalSetupOutcome outcome = f.Run(new[] { a, b });
            Require(!outcome.Complete, "AT-04 setup must be incomplete");
            Require(outcome.FailedSerials.Contains(a.Serial) && outcome.FailedSerials.Contains(b.Serial),
                "AT-04 both conflicting KKTs must be reported");
            Require(outcome.KktStates[a.Serial] != ReadyText && outcome.KktStates[b.Serial] != ReadyText,
                "AT-04 shared address must not be reported ready");
            Require(f.Api.InitCalls == 0, "AT-04 no initialization request may be sent");
            EmitMetrics("AT-04", f);
        }
    }

    private static void RunDirectForeignInn()
    {
        using (Fixture f = new Fixture())
        {
            string target = "127.0.0.1:17995";
            KktSpec kkt = f.AddKkt("00105700000001", "1234567894", 1, target);
            f.Target(target).State = "not_configured";
            f.Target(target).Inn = "7701234560";
            f.OnInitialize = delegate(KktSpec spec)
            {
                throw new InvalidOperationException("AT-04 foreign INN must not be initialized");
            };
            FullAutomaticLocalSetupOutcome outcome = f.Run(new[] { kkt });
            Require(!outcome.Complete, "AT-04 foreign INN must leave setup incomplete");
            Require(outcome.FailedSerials.Contains(kkt.Serial), "AT-04 foreign INN must be reported failed");
            Require(outcome.KktStates[kkt.Serial] != ReadyText && outcome.KktStates[kkt.Serial] != PendingText,
                "AT-04 foreign INN must not be reported ready or pending");
            Require(f.Api.InitCalls == 0, "AT-04 foreign INN must block initialization launch");
            Require(f.ProofCalls > 0 && f.DirectReads > 0,
                "AT-04 foreign INN check must use confirmed binding and direct LM response");
            EmitMetrics("AT-04 foreign INN not_configured", f);
        }
        using (Fixture f = new Fixture())
        {
            string target = "127.0.0.1:17995";
            KktSpec kkt = f.AddKkt("00105700000001", "1234567894", 1, target);
            f.Target(target).State = "ready";
            f.Target(target).Inn = "7701234560";
            f.OnInitialize = delegate(KktSpec spec)
            {
                throw new InvalidOperationException("AT-04 foreign INN ready LM must not be initialized");
            };
            FullAutomaticLocalSetupOutcome outcome = f.Run(new[] { kkt });
            Require(!outcome.Complete, "AT-04 foreign INN ready LM must leave setup incomplete");
            Require(outcome.FailedSerials.Contains(kkt.Serial), "AT-04 foreign INN ready LM must be reported failed");
            Require(outcome.KktStates[kkt.Serial] != ReadyText,
                "AT-04 foreign INN ready LM must not be reported ready");
            Require(f.Api.InitCalls == 0, "AT-04 foreign INN ready LM must not be initialized");
            Require(f.ProofCalls > 0 && f.DirectReads > 0,
                "AT-04 foreign INN ready check must use confirmed binding and direct LM response");
            EmitMetrics("AT-04 foreign INN ready", f);
        }
    }

    private static void RunAt05(int init2035Count, bool always2035, string scenarioName)
    {
        if (init2035Count < 0) throw new ArgumentException("--init-2035-count must not be negative.");
        using (Fixture f = new Fixture())
        {
            string target = "127.0.0.1:17995";
            KktSpec kkt = f.AddKkt("00105700000001", "1234567894", 1, target);
            f.Target(target).State = "not_configured";
            int attempts = 0;
            f.OnInitialize = delegate(KktSpec spec)
            {
                attempts++;
                if (always2035 || attempts <= init2035Count)
                    return new ApiResponse
                    {
                        IsSuccess = false,
                        StatusCode = 500,
                        ResponseBody = "{\"error\":{\"code\":2035,\"message\":\"client not initialized\"}}",
                        DecodedMessage = "error 2035"
                    };
                f.Target(target).State = "ready";
                f.Target(target).Inn = spec.Inn;
                return Success("{}");
            };
            FullAutomaticLocalSetupOutcome outcome = f.Run(new[] { kkt });
            if (always2035)
            {
                Require(!outcome.Complete, "AT-05 persistent 2035 must end incomplete");
                Require(outcome.KktStates[kkt.Serial] != ReadyText, "AT-05 persistent 2035 must not be ready");
                Require(f.Api.InitCalls == 12,
                    "AT-05 no initialization may be sent on or after the expired 180-second deadline");
                double totalSeconds = 0;
                for (int index = 0; index < f.Clock.Delays.Count; index++)
                {
                    Require(Math.Abs(f.Clock.Delays[index].TotalSeconds - 15) < 0.001,
                        "AT-05 every 2035 retry delay must be 15 seconds");
                    totalSeconds += f.Clock.Delays[index].TotalSeconds;
                }
                Require(Math.Abs(totalSeconds - 180) < 0.001,
                    "AT-05 repeated 2035 must not reset the 180-second target deadline");
            }
            else
            {
                Require(outcome.KktStates[kkt.Serial] == ReadyText, "AT-05 accepted retry must become ready");
                Require(outcome.Complete, "AT-05 setup must complete after an accepted retry");
                Require(f.Api.InitCalls == init2035Count + 1, "AT-05 retry count must match explicit 2035 errors");
                Require(f.Clock.Delays.Count == init2035Count, "AT-05 each 2035 must wait before rechecking");
                for (int index = 0; index < f.Clock.Delays.Count; index++)
                    Require(Math.Abs(f.Clock.Delays[index].TotalSeconds - 15) < 0.001,
                        "AT-05 2035 retry must wait 15 seconds");
                RequireEveryInitPrecededByRead(f, kkt.Serial, "AT-05");
            }
            EmitMetrics(scenarioName, f);
        }
        if (always2035) return;
        using (Fixture slow = new Fixture())
        {
            string target = "127.0.0.1:17995";
            KktSpec kkt = slow.AddKkt("00105700000001", "1234567894", 1, target);
            slow.Target(target).State = "not_configured";
            slow.DirectReadHook = delegate(KktSpec spec, int readNumber)
            {
                if (readNumber == 2) slow.Clock.Now = slow.Clock.Now.Add(TimeSpan.FromSeconds(180));
            };
            slow.OnInitialize = delegate(KktSpec spec)
            {
                throw new InvalidOperationException("AT-05 expired slow check must not send initialization");
            };
            FullAutomaticLocalSetupOutcome outcome = slow.Run(new[] { kkt });
            Require(!outcome.Complete, "AT-05 expired slow check must leave setup incomplete");
            Require(outcome.FailedSerials.Contains(kkt.Serial), "AT-05 expired slow check must be reported failed");
            Require(slow.Api.InitCalls == 0, "AT-05 budget must be rechecked after slow pre-send checks");
            Require(slow.Clock.Delays.Count == 0, "AT-05 expired slow check must not wait after expiry");
            EmitMetrics(scenarioName + " slow-check", slow);
        }
    }

    private static void RunAt06()
    {
        using (Fixture f = new Fixture())
        {
            string target = "127.0.0.1:17995";
            KktSpec kkt = f.AddKkt("00105700000001", "1234567894", 1, target);
            f.Target(target).State = "not_configured";
            f.OnInitialize = delegate(KktSpec spec)
            {
                return new ApiResponse
                {
                    IsSuccess = false,
                    StatusCode = 409,
                    ResponseBody = "{\"error\":{\"code\":2073,\"message\":\"already initializing\"}}",
                    DecodedMessage = "error 2073"
                };
            };
            FullAutomaticLocalSetupOutcome outcome = f.Run(new[] { kkt });
            Require(outcome.KktStates[kkt.Serial] == PendingText, "AT-06 409/2073 must report initialization in progress");
            Require(outcome.EsmLocalModulePendingCount == 1, "AT-06 pending counter must be incremented once");
            Require(outcome.Complete, "AT-06 already-running initialization is a valid state");
            Require(f.Api.InitCalls == 1, "AT-06 409/2073 must not be retried");
            Require(f.Clock.Delays.Count == 0, "AT-06 409/2073 must not enter the wait loop");
            EmitMetrics("AT-06", f);
        }
    }

    private static void RunAt07()
    {
        using (Fixture f = new Fixture())
        {
            string target = "127.0.0.1:17995";
            KktSpec kkt = f.AddKkt("00105700000001", "1234567894", 1, target);
            f.Target(target).State = "not_configured";
            f.OnInitialize = delegate(KktSpec spec)
            {
                return new ApiResponse
                {
                    IsSuccess = false,
                    IsConnectionFailure = true,
                    StatusCode = 0,
                    DecodedMessage = "connection lost"
                };
            };
            FullAutomaticLocalSetupOutcome outcome = f.Run(new[] { kkt });
            Require(!outcome.Complete, "AT-07 lost response must not complete setup");
            Require(outcome.FailedSerials.Contains(kkt.Serial), "AT-07 lost response must be recorded as failed");
            Require(outcome.KktStates[kkt.Serial] != ReadyText && outcome.KktStates[kkt.Serial] != PendingText,
                "AT-07 lost response must not be treated as success or pending");
            Require(f.Api.InitCalls == 1, "AT-07 lost response must not trigger a blind repeat");
            Require(f.Api.InfoCalls == 2, "AT-07 lost response must keep only the pre-request checks");
            Require(f.Clock.Delays.Count == 0, "AT-07 lost response must not retry after a delay");
            EmitMetrics("AT-07", f);
        }
    }

    private static void RunAt08()
    {
        // Boundary: private FinishAutomaticModulesAsync is invoked directly. This check
        // covers cancellation propagation from the wait and preservation of already
        // confirmed components/results. The WinForms caller (MainForm.RegisterForAutomaticSetupAsync)
        // catches OperationCanceledException, marks the automatic run stopped and reports
        // that completed steps are preserved; UI presentation is outside this isolated check.
        using (Fixture f = new Fixture())
        {
            string readyTarget = "127.0.0.1:17995";
            string waitTarget = "127.0.0.1:17997";
            KktSpec ready = f.AddKkt("00105700000001", "1234567894", 1, readyTarget);
            KktSpec waiting = f.AddKkt("00105700000002", "7701234560", 2, waitTarget);
            f.Target(readyTarget).State = "ready";
            f.Target(readyTarget).Inn = ready.Inn;
            f.Target(waitTarget).State = "unavailable";
            CancellationTokenSource cts = new CancellationTokenSource();
            f.Clock.OnDelay = delegate(TimeSpan delay, CancellationToken cancellation)
            {
                cts.Cancel();
                throw new OperationCanceledException(cancellation);
            };
            LocalModuleMsiPlan plan = new LocalModuleMsiPlan();
            plan.Assignments.Add(new LocalModuleMsiAssignment
            {
                Inn = "1234567894",
                CloneOrdinal = 0,
                ApiPort = 17995,
                DatabasePort = 17984
            });
            FullAutomaticLocalSetupOutcome outcome = new FullAutomaticLocalSetupOutcome();
            outcome.Complete = true;
            outcome.KktStates[waiting.Serial] = "Параметры применены";
            bool canceled = false;
            try { f.Run(new[] { ready, waiting }, plan, outcome, cts.Token); }
            catch (OperationCanceledException) { canceled = true; }
            Require(canceled, "AT-08 cancellation must propagate from the wait");
            Require(f.Clock.Delays.Count == 1, "AT-08 wait must be interrupted on the first delay");
            Require(outcome.KktStates.ContainsKey(ready.Serial) &&
                outcome.KktStates[ready.Serial] == ReadyText, "AT-08 confirmed first KKT must be preserved");
            Require(outcome.EsmLines.Count == 1, "AT-08 completed result line must be preserved");
            Require(outcome.EsmLines[0].Contains(ready.Serial) && outcome.EsmVerifiedCount == 1 &&
                outcome.EsmLocalModulePendingCount == 0 && outcome.EsmAttentionCount == 0,
                "AT-08 only completed observations count, even with preliminary binding results");
            Require(outcome.FailedSerials.Count == 0, "AT-08 cancellation must not mark the first KKT failed");
            Require(plan.Assignments.Count == 1, "AT-08 existing planned components must be preserved");
            Require(f.Api.InitCalls == 0, "AT-08 cancellation must not send initialization");
            EmitMetrics("AT-08", f);
        }
    }

    private static void RunAt09(int targetCount, int timeoutTargets, double readyAfter)
    {
        if (timeoutTargets < 0 || timeoutTargets > targetCount)
            throw new ArgumentException("--timeout-targets must be between 0 and target count.");
        if (readyAfter <= 0 || readyAfter > 180)
            throw new ArgumentException("--ready-after must be between 1 and 180 seconds.");
        using (Fixture f = new Fixture())
        {
            List<KktSpec> kkts = new List<KktSpec>();
            List<string> targets = new List<string>();
            for (int index = 0; index < targetCount; index++)
            {
                string target = "127.0.0.1:" + (18000 + index * 2).ToString(CultureInfo.InvariantCulture);
                string inn = (index % 2 == 0) ? "1234567894" : "7701234560";
                string serial = "001057000" + (1000 + index).ToString(CultureInfo.InvariantCulture);
                KktSpec spec = f.AddKkt(serial, inn, index + 1, target);
                kkts.Add(spec);
                targets.Add(target);
            }
            for (int index = 0; index < targetCount; index++)
            {
                int captured = index;
                string target = targets[index];
                TargetModel model = f.Target(target);
                if (index < timeoutTargets)
                {
                    model.StateSelector = delegate(TargetModel item, KktSpec spec, TimeSpan elapsed, int reads)
                    {
                        return "unavailable";
                    };
                }
                else
                {
                    model.StateSelector = delegate(TargetModel item, KktSpec spec, TimeSpan elapsed, int reads)
                    {
                        return elapsed.TotalSeconds >= readyAfter ? "ready" : "unavailable";
                    };
                    model.Inn = kkts[index].Inn;
                }
            }
            f.OnInitialize = delegate(KktSpec spec)
            {
                throw new InvalidOperationException("AT-09 ready targets must not be reinitialized");
            };
            FullAutomaticLocalSetupOutcome outcome = f.Run(kkts);
            Require(outcome.EsmLines.Count == targetCount, "AT-09 every target must produce its own result line");
            Require(outcome.Complete == (timeoutTargets == 0),
                "AT-09 incomplete only when at least one target expires");
            for (int index = 0; index < targetCount; index++)
            {
                string serial = kkts[index].Serial;
                TargetModel model = f.Target(targets[index]);
                Require(model.FirstCheckAt.HasValue, "AT-09 target check start must be recorded");
                double duration = (model.LastReadAt - model.FirstCheckAt.Value).TotalSeconds;
                if (index < timeoutTargets)
                {
                    Require(outcome.FailedSerials.Contains(serial), "AT-09 expired target must be reported failed");
                    Require(outcome.KktStates[serial] != ReadyText, "AT-09 expired target must stay incomplete");
                    Require(Math.Abs(duration - 180) < 0.001,
                        "AT-09 expired target must use exactly its own 180-second FirstCheckAt..LastReadAt window");
                }
                else
                {
                    Require(outcome.KktStates[serial] == ReadyText, "AT-09 later target must get its own full wait");
                    Require(duration >= readyAfter && duration <= 180,
                        "AT-09 ready target must wait from its own FirstCheckAt within 180 seconds");
                    if (readyAfter == 180)
                        Require(Math.Abs(duration - 180) < 0.001,
                            "AT-09 ready on the 180th second must still be observed");
                }
            }
            Require(f.Api.InitCalls == 0, "AT-09 ready targets must not be initialized");
            EmitMetrics("AT-09 targets=" + targetCount.ToString(CultureInfo.InvariantCulture), f);
        }
    }

    private static void RunAt09SharedUnavailable()
    {
        using (Fixture f = new Fixture())
        {
            string target = "127.0.0.1:17995";
            KktSpec first = f.AddKkt("00105700000001", "1234567894", 1, target);
            KktSpec second = f.AddKkt("00105700000002", "1234567894", 2, target);
            f.Target(target).State = "unavailable";
            f.OnInitialize = delegate(KktSpec spec)
            {
                throw new InvalidOperationException("AT-09 shared unavailable LM must not be initialized");
            };
            FullAutomaticLocalSetupOutcome outcome = f.Run(new[] { first, second });
            Require(!outcome.Complete, "AT-09 shared unavailable LM must leave setup incomplete");
            Require(outcome.FailedSerials.Contains(first.Serial) && outcome.FailedSerials.Contains(second.Serial),
                "AT-09 both KKTs of shared unavailable LM must be reported failed");
            Require(outcome.KktStates[first.Serial] != ReadyText && outcome.KktStates[second.Serial] != ReadyText,
                "AT-09 shared unavailable LM must not be reported ready");
            Require(f.Api.InitCalls == 0, "AT-09 shared unavailable LM must not send initialization");
            double elapsed = (f.Clock.Now - f.Clock.Start).TotalSeconds;
            Require(Math.Abs(elapsed - 180) < 0.001,
                "AT-09 two KKTs same INN with one unavailable address must spend 180s total, not 360s");
            double totalDelay = 0;
            for (int index = 0; index < f.Clock.Delays.Count; index++)
                totalDelay += f.Clock.Delays[index].TotalSeconds;
            Require(Math.Abs(totalDelay - 180) < 0.001,
                "AT-09 shared unavailable LM wait budget must be shared by target");
            EmitMetrics("AT-09 shared unavailable target", f);
        }
    }

    private static void RunAt09SlowFirstRead()
    {
        using (Fixture f = new Fixture())
        {
            string targetA = "127.0.0.1:17995";
            string targetB = "127.0.0.1:17997";
            KktSpec a = f.AddKkt("00105700000001", "1234567894", 1, targetA);
            KktSpec b = f.AddKkt("00105700000002", "7701234560", 2, targetB);
            TargetModel modelA = f.Target(targetA);
            modelA.State = "ready";
            modelA.Inn = a.Inn;
            TargetModel modelB = f.Target(targetB);
            modelB.Inn = b.Inn;
            modelB.StateSelector = delegate(TargetModel item, KktSpec spec, TimeSpan elapsed, int reads)
            {
                return elapsed.TotalSeconds >= 180 ? "ready" : "unavailable";
            };
            f.DirectReadHook = delegate(KktSpec spec, int readNumber)
            {
                if (spec.Serial == a.Serial && readNumber == 1)
                    f.Clock.Now = f.WaitOrigin.AddSeconds(40);
            };
            f.OnInitialize = delegate(KktSpec spec)
            {
                throw new InvalidOperationException("AT-09 slow first read must not initialize ready targets");
            };
            FullAutomaticLocalSetupOutcome outcome = f.Run(new[] { a, b });
            Require(outcome.Complete, "AT-09 slow first A / own budget B must complete");
            Require(outcome.KktStates[a.Serial] == ReadyText && outcome.KktStates[b.Serial] == ReadyText,
                "AT-09 both slow-first A and independently waiting B must be ready");
            Require(modelA.FirstCheckAt.HasValue && modelB.FirstCheckAt.HasValue,
                "AT-09 both target first checks must be recorded");
            double aFirst = (modelA.FirstCheckAt.Value - f.WaitOrigin).TotalSeconds;
            double bFirst = (modelB.FirstCheckAt.Value - f.WaitOrigin).TotalSeconds;
            Require(Math.Abs(aFirst) < 0.001, "AT-09 A first read must start at t=0");
            Require(Math.Abs(bFirst - 40) < 0.001, "AT-09 B first own read must start after slow A at t=40");
            double bDuration = (modelB.LastReadAt - modelB.FirstCheckAt.Value).TotalSeconds;
            Require(Math.Abs(bDuration - 180) < 0.001,
                "AT-09 B must receive its own 180 seconds from its first own check");
            double total = (f.Clock.Now - f.WaitOrigin).TotalSeconds;
            Require(Math.Abs(total - 220) < 0.001,
                "AT-09 slow A 40s plus B own 180s must finish at t=220");
            Require(f.Api.InitCalls == 0, "AT-09 slow first read must not initialize ready targets");
            EmitMetrics("AT-09 slow first read A 40s B own 180s total 220", f);
        }
    }

    private static void RunAt10()
    {
        using (Fixture f = new Fixture())
        {
            string targetA = "127.0.0.1:17995";
            string targetB = "127.0.0.1:17997";
            KktSpec a = f.AddKkt("00105700000001", "1234567894", 1, targetA);
            KktSpec b = f.AddKkt("00105700000002", "7701234560", 2, targetB);
            f.Target(targetA).State = "ready";
            f.Target(targetA).Inn = a.Inn;
            f.Target(targetB).State = "ready";
            f.Target(targetB).Inn = b.Inn;
            f.OnInitialize = delegate(KktSpec spec)
            {
                throw new InvalidOperationException("AT-10 ready LMs must not be reinitialized");
            };
            FullAutomaticLocalSetupOutcome outcome = f.Run(new[] { a, b });
            Require(outcome.KktStates[a.Serial] == ReadyText && outcome.KktStates[b.Serial] == ReadyText,
                "AT-10 ready LMs must be accepted as ready");
            Require(outcome.Complete, "AT-10 setup must complete");
            Require(f.Api.InitCalls == 0 && f.Clock.Delays.Count == 0,
                "AT-10 ready LMs must not wait or send initialization");
            EmitMetrics("AT-10", f);
        }
    }

    private static void RunAt11()
    {
        using (Fixture f = new Fixture())
        {
            string targetA = "127.0.0.1:17995";
            string targetB = "127.0.0.1:17997";
            KktSpec a = f.AddKkt("00105700000001", "1234567894", 1, targetA);
            KktSpec b = f.AddKkt("00105700000002", "7701234560", 2, targetB);
            f.Target(targetA).State = "ready";
            f.Target(targetA).Inn = a.Inn;
            f.Target(targetB).State = "ready";
            f.Target(targetB).Inn = b.Inn;
            f.OnInitialize = delegate(KktSpec spec)
            {
                throw new InvalidOperationException("AT-11 installed LMs must not be reinitialized");
            };
            string volume = LocalModuleInstallRootPolicy.GetSystemVolumeRoot();
            string installRoot = Path.Combine(volume, "Program Files", "Regime");
            string manifestSha = new string('a', 64);
            LocalModuleMsiOperatorInventorySnapshot inventory =
                new LocalModuleMsiOperatorInventorySnapshot();
            inventory.BaseInventory = new LocalModuleBaseInventory
            {
                IsInstalled = true,
                AssignedInn = "1234567894",
                InstallDirectory = installRoot,
                ApiPort = 17995,
                DatabasePort = 17984,
                WasInstalledByApplication = false
            };
            inventory.Items.Add(new LocalModuleMsiInventoryItem
            {
                SchemaVersion = LocalModuleMsiInventoryItem.CurrentSchemaVersion,
                OwnershipMarker = LocalModuleMsiInventoryItem.ExpectedOwnershipMarker,
                Inn = "1234567894",
                CloneOrdinal = 0,
                ApiPort = 17995,
                DatabasePort = 17984,
                InstallRoot = installRoot,
                InstalledByApplication = false,
                PreExisting = true,
                ManifestSha256 = manifestSha
            });
            inventory.Items.Add(new LocalModuleMsiInventoryItem
            {
                SchemaVersion = LocalModuleMsiInventoryItem.CurrentSchemaVersion,
                OwnershipMarker = LocalModuleMsiInventoryItem.ExpectedOwnershipMarker,
                Inn = "7701234560",
                CloneOrdinal = 1,
                ApiPort = 6995,
                DatabasePort = 7984,
                InstallRoot = installRoot,
                InstalledByApplication = true,
                PreExisting = false,
                ManifestSha256 = manifestSha
            });
            inventory.InstalledModuleInns.Add("1234567894");
            inventory.InstalledModuleInns.Add("7701234560");
            inventory.Assignments.Add(new LocalModuleMsiAssignment
            {
                Inn = "1234567894",
                CloneOrdinal = 0,
                ApiPort = 17995,
                DatabasePort = 17984,
                InstallVolumeRoot = volume,
                BaseWasPreExisting = true
            });
            inventory.Assignments.Add(new LocalModuleMsiAssignment
            {
                Inn = "7701234560",
                CloneOrdinal = 1,
                ApiPort = 6995,
                DatabasePort = 7984,
                InstallVolumeRoot = volume,
                BaseWasPreExisting = false
            });
            LocalModuleMsiPlan plan = LocalModuleMsiPlanner.Build(new[] { a.Kkt, b.Kkt },
                inventory.Assignments, inventory.BaseInventory, null, inventory.Listeners);
            Require(plan.IsValid, "AT-11 inventory plan must be valid: " + string.Join("; ", plan.ValidationMessages));
            Require(plan.Assignments.Count == 2, "AT-11 inventory plan must assign installed LMs to both INNs");
            MethodInfo requires = typeof(LmGatewayPage).GetMethod(
                "RequiresLocalModuleInstallation", BindingFlags.Static | BindingFlags.NonPublic);
            bool needsInstall = (bool)requires.Invoke(null, new object[] { plan, inventory });
            Require(!needsInstall, "AT-11 all suitable installed LMs must not require MSI installation");

            FullAutomaticLocalSetupOutcome outcome = f.Run(new[] { a, b }, plan,
                new FullAutomaticLocalSetupOutcome { Complete = true }, CancellationToken.None);
            Require(outcome.KktStates[a.Serial] == ReadyText && outcome.KktStates[b.Serial] == ReadyText,
                "AT-11 installed LMs must pass the finish stage");
            Require(f.Api.InitCalls == 0, "AT-11 installed LMs need no initialization");
            EmitMetrics("AT-11", f);
        }
    }

    private static void RunAt12()
    {
        using (Fixture f = new Fixture())
        {
            string target = "127.0.0.1:17995";
            string changed = "127.0.0.1:17997";
            KktSpec kkt = f.AddKkt("00105700000001", "1234567894", 1, target);
            f.Target(target).State = "not_configured";
            int proofCalls = 0;
            f.ProofTargetSelector = delegate(LmGatewayKkt item, int call)
            {
                proofCalls++;
                return call == 0 ? target : changed;
            };
            f.OnInitialize = delegate(KktSpec spec)
            {
                throw new InvalidOperationException("AT-12 changed route must block initialization");
            };
            FullAutomaticLocalSetupOutcome outcome = f.Run(new[] { kkt });
            Require(proofCalls >= 2, "AT-12 route must be checked again before the request");
            Require(!outcome.Complete, "AT-12 route change must leave setup incomplete");
            Require(outcome.FailedSerials.Contains(kkt.Serial), "AT-12 route change must be reported failed");
            Require(outcome.KktStates[kkt.Serial] != ReadyText, "AT-12 changed route must not become ready");
            Require(f.Api.InitCalls == 0, "AT-12 no initialization request may be sent after route change");
            EmitMetrics("AT-12", f);
        }
    }

    private static void RunAt13()
    {
        using (Fixture f = new Fixture())
        {
            string targetA = "127.0.0.1:17995";
            string targetB = "127.0.0.1:17997";
            KktSpec a = f.AddKkt("00105700000001", "1234567894", 1, targetA);
            KktSpec b = f.AddKkt("00105700000002", "7701234560", 2, targetB);
            f.Target(targetA).State = "unavailable";
            f.Target(targetB).State = "not_configured";
            f.OnInitialize = delegate(KktSpec spec)
            {
                Require(f.Route(spec) == targetB, "AT-13 only the independently available LM may be initialized");
                TargetModel model = f.Target(targetB);
                model.State = "ready";
                model.Inn = spec.Inn;
                return Success("{}");
            };
            FullAutomaticLocalSetupOutcome outcome = f.Run(new[] { a, b });
            Require(!outcome.Complete, "AT-13 unavailable first LM must leave setup incomplete");
            Require(outcome.FailedSerials.Contains(a.Serial), "AT-13 unavailable first LM must be reported failed");
            Require(!outcome.FailedSerials.Contains(b.Serial), "AT-13 available second LM must not inherit first LM failure");
            Require(outcome.KktStates[a.Serial] != ReadyText, "AT-13 unavailable first LM must not be ready");
            Require(outcome.KktStates[b.Serial] == ReadyText, "AT-13 second LM must initialize with trusted separate route");
            Require(f.Api.InitCalls == 1 && f.Api.InitCallsByTarget[targetB] == 1 &&
                !f.Api.InitCallsByTarget.ContainsKey(targetA), "AT-13 initialization must target only the available LM");
            Require(f.Api.InitEvents.Count == 1 && f.Api.InitEvents[0].Serial == b.Serial &&
                f.Api.InitEvents[0].Target == targetB, "AT-13 actual INIT event for B must be recorded");
            double initSeconds = (f.Api.InitEvents[0].At - f.WaitOrigin).TotalSeconds;
            Require(initSeconds < 180,
                "AT-13 B must start initialization before unavailable A reaches its 180-second timeout");
            Require(f.Target(targetA).State == "unavailable", "AT-13 unavailable neighbor must remain unavailable");
            EmitMetrics("AT-13 unavailable neighbor LM", f);
        }
        using (Fixture f = new Fixture())
        {
            string targetA = "127.0.0.1:17995";
            string targetB = "127.0.0.1:17997";
            KktSpec a = f.AddKkt("00105700000001", "1234567894", 1, targetA);
            KktSpec b = f.AddKkt("00105700000002", "7701234560", 2, targetB);
            f.Target(targetA).State = "not_configured";
            f.Target(targetB).State = "not_configured";
            f.ProofTargetSelector = delegate(LmGatewayKkt kkt, int call)
            {
                return kkt.KktSerial == a.Serial ? string.Empty : null;
            };
            f.OnInitialize = delegate(KktSpec spec)
            {
                throw new InvalidOperationException("AT-13 unproven other INN route must block initialization");
            };
            FullAutomaticLocalSetupOutcome outcome = f.Run(new[] { b, a });
            Require(!outcome.Complete, "AT-13 unproven other INN route must leave setup incomplete");
            Require(outcome.FailedSerials.Contains(b.Serial), "AT-13 unproven other INN route must block the other KKT");
            Require(outcome.KktStates[b.Serial] != ReadyText, "AT-13 unproven other INN route must not report ready");
            Require(f.Api.InitCalls == 0, "AT-13 no initialization may be sent while another INN route is unproven");
            Require(f.ProofCalls > 0 && f.DirectReads > 0, "AT-13 unproven route check must read proof and direct LM");
            EmitMetrics("AT-13 unproven other INN route", f);
        }
        using (Fixture f = new Fixture())
        {
            string targetA = "127.0.0.1:17995";
            string targetB = "127.0.0.1:17997";
            KktSpec a = f.AddKkt("00105700000001", "1234567894", 1, targetA);
            KktSpec b = f.AddKkt("00105700000002", "7701234560", 2, targetB);
            f.Target(targetA).State = "unavailable";
            f.Target(targetB).State = "not_configured";
            double recoverySeconds = 10;
            f.EsmInfoResponseHook = delegate(KktSpec spec, ApiResponse normal)
            {
                if (spec.Serial == a.Serial && (f.Clock.Now - f.WaitOrigin).TotalSeconds < recoverySeconds)
                    return new ApiResponse
                    {
                        IsSuccess = false,
                        IsConnectionFailure = true,
                        StatusCode = 0,
                        DecodedMessage = "neighbor ESM temporarily unavailable"
                    };
                return null;
            };
            f.OnInitialize = delegate(KktSpec spec)
            {
                Require(f.Route(spec) == targetB, "AT-13 recovered neighbor ESM must allow only the independent LM");
                TargetModel model = f.Target(targetB);
                model.State = "ready";
                model.Inn = spec.Inn;
                return Success("{}");
            };
            FullAutomaticLocalSetupOutcome outcome = f.Run(new[] { b, a });
            Require(!outcome.Complete, "AT-13 unavailable neighbor ESM/LM must leave setup incomplete");
            Require(outcome.KktStates[b.Serial] == ReadyText, "AT-13 B must initialize after neighbor ESM recovers");
            Require(outcome.KktStates[a.Serial] != ReadyText, "AT-13 unavailable neighbor must not be ready");
            Require(f.Api.InitCalls == 1 && f.Api.InitCallsByTarget[targetB] == 1 &&
                !f.Api.InitCallsByTarget.ContainsKey(targetA),
                "AT-13 neighbor ESM recovery must allow exactly one initialization request for B");
            Require(f.Api.InitEvents.Count == 1 && f.Api.InitEvents[0].Serial == b.Serial,
                "AT-13 only B must send one initialization after neighbor ESM recovery");
            double initSeconds = (f.Api.InitEvents[0].At - f.WaitOrigin).TotalSeconds;
            Require(initSeconds >= recoverySeconds,
                "AT-13 no initialization may start while neighbor ESM data is unavailable");
            Require(initSeconds < 180,
                "AT-13 recovered neighbor ESM must allow initialization within the 180-second budget");
            EmitMetrics("AT-13 temporarily unavailable neighbor ESM", f);
        }
    }

    private static void RunAt14(int targetCount)
    {
        using (Fixture f = new Fixture())
        {
            List<KktSpec> kkts = new List<KktSpec>();
            List<string> targets = new List<string>();
            for (int index = 0; index < targetCount; index++)
            {
                string target = "127.0.0.1:" + (19000 + index * 2).ToString(CultureInfo.InvariantCulture);
                string inn = (index % 2 == 0) ? "1234567894" : "7701234560";
                string serial = "001057000" + (2000 + index).ToString(CultureInfo.InvariantCulture);
                kkts.Add(f.AddKkt(serial, inn, index + 1, target));
                targets.Add(target);
                f.Target(target).StateSelector = delegate(TargetModel item, KktSpec spec, TimeSpan elapsed, int reads)
                {
                    return elapsed.TotalSeconds >= 10 ? "not_configured" : "unavailable";
                };
            }
            f.OnInitialize = delegate(KktSpec spec)
            {
                TargetModel model = f.Target(f.Route(spec));
                Require(model.StateSelector != null, "AT-14 initialization must follow the not_configured transition");
                model.StateSelector = null;
                model.State = "ready";
                model.Inn = spec.Inn;
                return Success("{}");
            };
            FullAutomaticLocalSetupOutcome outcome = f.Run(kkts);
            Require(outcome.Complete, "AT-14 all transitioned LMs must complete setup");
            Require(outcome.EsmLocalModulePendingCount == 0, "AT-14 initialized LMs must not stay pending");
            Require(f.Api.InitCalls == targetCount, "AT-14 each LM must be initialized once after not_configured");
            for (int index = 0; index < targetCount; index++)
            {
                string serial = kkts[index].Serial;
                string target = targets[index];
                TargetModel model = f.Target(target);
                Require(outcome.KktStates[serial] == ReadyText, "AT-14 every transitioned LM must become ready");
                Require(model.Observations.Count > 0 && model.Observations[0] == "unavailable",
                    "AT-14 first observation must be unavailable");
                int notConfigured = model.Observations.IndexOf("not_configured");
                int ready = model.Observations.IndexOf("ready");
                Require(notConfigured > 0 && ready > notConfigured,
                    "AT-14 target must transition unavailable -> not_configured -> ready");
                Require(f.Api.InitCallsByTarget[target] == 1, "AT-14 each address must get one initialization request");
            }
            EmitMetrics("AT-14 not_configured targets=" + targetCount.ToString(CultureInfo.InvariantCulture), f);
        }
    }

    private static void RunAt15()
    {
        double[] advances = { 170, 174, 179 };
        double[] boundaries = { 175, 179, 180 };
        for (int index = 0; index < boundaries.Length; index++)
            RunAt15Case(advances[index], boundaries[index],
                "AT-15 slow read at " + boundaries[index].ToString("0", CultureInfo.InvariantCulture) + "s");
        RunAt15SuccessfulFinalRead();
        RunAt15InitAfterBoundary();
    }

    private static void RunAt15Case(double preAdvanceSeconds, double boundarySeconds, string name)
    {
        using (Fixture f = new Fixture())
        {
            string target = "127.0.0.1:17995";
            KktSpec kkt = f.AddKkt("00105700000001", "1234567894", 1, target);
            TargetModel model = f.Target(target);
            model.State = "unavailable";
            bool atBoundary = boundarySeconds >= 180;
            int readCancellationObserved = 0;
            int lastCanceledRead = 0;
            int watchdogFired = 0;
            int finished = 0;
            CancellationTokenSource cts = new CancellationTokenSource();
            Timer watchdog = null;
            f.DirectReadHook = delegate(KktSpec spec, int readNumber)
            {
                if (readNumber == 1)
                    f.Clock.Now = f.WaitOrigin.AddSeconds(preAdvanceSeconds);
            };
            f.DirectReadWait = delegate(KktSpec spec, string endpoint, int readNumber, CancellationToken token)
            {
                if (readNumber < 2) return Task.FromResult(0);
                TaskCompletionSource<int> pending = new TaskCompletionSource<int>();
                System.Diagnostics.Stopwatch readWall = System.Diagnostics.Stopwatch.StartNew();
                int recorded = 0;
                Action recordCancellation = delegate
                {
                    if (Interlocked.Exchange(ref recorded, 1) != 0) return;
                    Interlocked.Increment(ref readCancellationObserved);
                    Interlocked.Exchange(ref lastCanceledRead, readNumber);
                    f.ReadCancellations.Add(new ReadCancellationEvent
                    {
                        Target = endpoint,
                        Read = readNumber,
                        Seconds = (f.Clock.Now - f.WaitOrigin).TotalSeconds,
                        WallSeconds = readWall.Elapsed.TotalSeconds
                    });
                    pending.TrySetCanceled();
                };
                if (token.IsCancellationRequested) recordCancellation();
                else token.Register(recordCancellation);
                return pending.Task;
            };
            f.OnInitialize = delegate(KktSpec spec)
            {
                throw new InvalidOperationException("AT-15 boundary slow read must not launch initialization");
            };
            watchdog = new Timer(delegate
            {
                if (Interlocked.CompareExchange(ref finished, 0, 0) == 0)
                {
                    Interlocked.Exchange(ref watchdogFired, 1);
                    try { cts.Cancel(); }
                    catch (ObjectDisposedException) { }
                }
            }, null, 15000, Timeout.Infinite);
            FullAutomaticLocalSetupOutcome outcome = new FullAutomaticLocalSetupOutcome { Complete = true };
            bool canceled = false;
            try
            {
                f.Run(new[] { kkt }, new LocalModuleMsiPlan(), outcome, cts.Token);
            }
            catch (OperationCanceledException) { canceled = true; }
            finally
            {
                Interlocked.Exchange(ref finished, 1);
                watchdog.Dispose();
            }
            Require(!canceled && watchdogFired == 0,
                "AT-15 slow read at " + boundarySeconds.ToString("0", CultureInfo.InvariantCulture) +
                "s must be bounded by the remaining budget");
            Require(!outcome.Complete, "AT-15 boundary read must leave setup incomplete");
            Require(outcome.FailedSerials.Contains(kkt.Serial), "AT-15 boundary read must report failure");
            Require(outcome.KktStates[kkt.Serial] != ReadyText, "AT-15 boundary read must not report ready");
            Require(f.Api.InitCalls == 0, "AT-15 boundary read must not launch initialization");
            if (atBoundary)
            {
                Require(readCancellationObserved >= 1 && lastCanceledRead >= 2,
                    "AT-15 final read at t=180 must be bounded and canceled without launch");
                Require(model.Reads >= 2, "AT-15 final read at t=180 must start as a bounded read");
                Require(f.LastWallSeconds < 5.5,
                    "AT-15 final read at t=180 must complete within a bounded timeout");
            }
            else
            {
                Require(readCancellationObserved >= 2 && lastCanceledRead >= 3,
                    "AT-15 regular read and final boundary read must both be canceled by budget");
                Require(model.Reads >= 3, "AT-15 boundary read and final read must both be bounded");
            }
            Require(f.ReadCancellations.Count == readCancellationObserved,
                "AT-15 every read cancellation must be recorded in metrics");
            ReadCancellationEvent finalCancellation = f.ReadCancellations[f.ReadCancellations.Count - 1];
            Require(finalCancellation.Read == lastCanceledRead,
                "AT-15 last canceled read must match the final read number");
            Require(Math.Abs(finalCancellation.Seconds - boundarySeconds) < 0.001,
                "AT-15 cancellation time must be recorded at the boundary");
            Require(finalCancellation.WallSeconds <= 4.8,
                "AT-15 final bounded read must be canceled within the 4-second read limit");
            Require((model.LastReadStartedAt - f.WaitOrigin).TotalSeconds <= boundarySeconds + 0.001,
                "AT-15 no read may start after the 180s deadline");
            EmitMetrics(name, f);
        }
    }

    private static void RunAt15SuccessfulFinalRead()
    {
        using (Fixture f = new Fixture())
        {
            string target = "127.0.0.1:17995";
            KktSpec kkt = f.AddKkt("00105700000001", "1234567894", 1, target);
            TargetModel model = f.Target(target);
            model.State = "unavailable";
            double finalStartSeconds = -1;
            f.DirectReadHook = delegate(KktSpec spec, int readNumber)
            {
                if (readNumber == 1) f.Clock.Now = f.WaitOrigin.AddSeconds(179);
            };
            f.DirectReadWait = delegate(KktSpec spec, string endpoint, int readNumber, CancellationToken token)
            {
                if (readNumber < 2) return Task.FromResult(0);
                finalStartSeconds = (f.Clock.Now - f.WaitOrigin).TotalSeconds;
                f.Clock.Now = f.WaitOrigin.AddSeconds(182);
                model.State = "not_configured";
                return Task.FromResult(0);
            };
            f.OnInitialize = delegate(KktSpec spec)
            {
                throw new InvalidOperationException("AT-15 successful final read at t=182 must not launch initialization");
            };
            FullAutomaticLocalSetupOutcome outcome = f.Run(new[] { kkt });
            Require(Math.Abs(finalStartSeconds - 180) < 0.001,
                "AT-15 final read must start at t=180");
            Require(!outcome.Complete && outcome.FailedSerials.Contains(kkt.Serial),
                "AT-15 not_configured final response at t=182 must fail without launch");
            Require(outcome.KktStates[kkt.Serial] != ReadyText, "AT-15 t=182 final response must not report ready");
            Require(f.Api.InitCalls == 0, "AT-15 successful final read at t=182 must not send initialization");
            Require(Math.Abs((model.LastReadAt - f.WaitOrigin).TotalSeconds - 182) < 0.001,
                "AT-15 final read must finish successfully at t=182");
            EmitMetrics("AT-15 successful final read 180->182 no init", f);
        }
    }

    private static void RunAt15InitAfterBoundary()
    {
        using (Fixture f = new Fixture())
        {
            string target = "127.0.0.1:17995";
            KktSpec kkt = f.AddKkt("00105700000001", "1234567894", 1, target);
            TargetModel model = f.Target(target);
            model.State = "not_configured";
            int initTokenCanceled = 0;
            Timer responseTimer = null;
            f.DirectReadHook = delegate(KktSpec spec, int readNumber)
            {
                if (readNumber == 1) f.Clock.Now = f.WaitOrigin.AddSeconds(179);
            };
            f.OnInitialize = delegate(KktSpec spec)
            {
                model.State = "ready";
                model.Inn = spec.Inn;
                return Success("{}");
            };
            f.InitializeResponseWait = delegate(KktSpec spec, ApiResponse response, CancellationToken token)
            {
                TaskCompletionSource<ApiResponse> pending = new TaskCompletionSource<ApiResponse>();
                token.Register(delegate
                {
                    Interlocked.Increment(ref initTokenCanceled);
                    pending.TrySetCanceled();
                });
                responseTimer = new Timer(delegate
                {
                    f.Clock.Now = f.WaitOrigin.AddSeconds(185);
                    pending.TrySetResult(response);
                }, null, 1500, Timeout.Infinite);
                return pending.Task;
            };
            FullAutomaticLocalSetupOutcome outcome = new FullAutomaticLocalSetupOutcome { Complete = true };
            try { outcome = f.Run(new[] { kkt }); }
            finally
            {
                if (responseTimer != null) responseTimer.Dispose();
            }
            Require(f.Api.InitEvents.Count == 1, "AT-15 sent init at 179s must be recorded once");
            double initSeconds = (f.Api.InitEvents[0].At - f.WaitOrigin).TotalSeconds;
            Require(initSeconds >= 179 && initSeconds < 180,
                "AT-15 initialization request must be sent just before the 180s boundary");
            Require(initTokenCanceled == 0,
                "AT-15 already sent initialization request must not be canceled at the 180s budget expiry");
            Require(outcome.Complete && outcome.KktStates[kkt.Serial] == ReadyText,
                "AT-15 response to a request sent before 180s must still be honored after expiry");
            Require(f.Api.InitCalls == 1 && f.Api.InitCallsByTarget[target] == 1,
                "AT-15 sent request must not be repeated after budget expiry");
            Require(f.LastWallSeconds >= 1.2,
                "AT-15 sent request wait must cross the remaining budget before completion");
            Require(Math.Abs((f.Clock.Now - f.WaitOrigin).TotalSeconds - 185) < 0.001,
                "AT-15 init response must advance virtual time beyond the 180s boundary to t=185");
            EmitMetrics("AT-15 init at 179s survives 180s budget", f);
        }
    }

    private static void RunAt16(int init2035Count)
    {
        RunAt05(init2035Count, true, "AT-16");
    }

    private static void RunAt17()
    {
        using (Fixture f = new Fixture())
        {
            string target = "127.0.0.1:17995";
            KktSpec first = f.AddKkt("00105700000001", "1234567894", 1, target);
            KktSpec second = f.AddKkt("00105700000002", "1234567894", 2, target);
            f.Target(target).State = "not_configured";
            int failedConfirmation = 0;
            f.InstanceResponseHook = delegate(KktSpec spec, int call)
            {
                if (spec.Serial == first.Serial && call == 1)
                {
                    Interlocked.Exchange(ref failedConfirmation, 1);
                    return new ApiResponse
                    {
                        IsSuccess = false,
                        IsConnectionFailure = true,
                        StatusCode = 0,
                        DecodedMessage = "connection failed before initialization request"
                    };
                }
                return null;
            };
            f.OnInitialize = delegate(KktSpec spec)
            {
                Require(spec.Serial == second.Serial, "AT-17 only the healthy second KKT may send initialization");
                TargetModel model = f.Target(target);
                model.State = "ready";
                model.Inn = spec.Inn;
                return Success("{}");
            };
            FullAutomaticLocalSetupOutcome outcome = f.Run(new[] { first, second });
            Require(failedConfirmation == 1, "AT-17 first KKT must fail before sending the request");
            Require(outcome.FailedSerials.Contains(first.Serial), "AT-17 first KKT must be reported failed");
            Require(outcome.KktStates[first.Serial] != ReadyText, "AT-17 first KKT must not be ready");
            Require(outcome.KktStates[second.Serial] == ReadyText, "AT-17 second KKT must initialize the shared LM");
            Require(f.Api.InitCalls == 1 && f.Api.InitCallsByTarget[target] == 1,
                "AT-17 failed pre-send attempt must not consume the shared LM attempt");
            Require(f.Target(target).State == "ready", "AT-17 shared LM must become ready after second KKT request");
            EmitMetrics("AT-17 first KKT pre-send failure", f);
        }
    }

    private static void RunAt18()
    {
        using (Fixture f = new Fixture())
        {
            string targetA = "127.0.0.1:17995";
            string targetB = "127.0.0.1:17997";
            KktSpec a1 = f.AddKkt("00105700000001", "1234567894", 1, targetA);
            KktSpec b = f.AddKkt("00105700000002", "7701234560", 2, targetB);
            KktSpec a2 = f.AddKkt("00105700000003", "1234567894", 3, targetA);
            TargetModel modelA = f.Target(targetA);
            modelA.StateSelector = delegate(TargetModel item, KktSpec spec, TimeSpan elapsed, int reads)
            {
                return elapsed.TotalSeconds < 0.001 && reads == 1 ? "initialization" : "unavailable";
            };
            TargetModel modelB = f.Target(targetB);
            modelB.Inn = b.Inn;
            modelB.StateSelector = delegate(TargetModel item, KktSpec spec, TimeSpan elapsed, int reads)
            {
                return elapsed.TotalSeconds >= 100 ? "ready" : "unavailable";
            };
            f.OnInitialize = delegate(KktSpec spec)
            {
                throw new InvalidOperationException("AT-18 A1 B A2 scenario must not initialize");
            };
            FullAutomaticLocalSetupOutcome outcome = f.Run(new[] { a1, b, a2 });
            Require(outcome.KktStates[a1.Serial] == PendingText, "AT-18 A1 must report initialization in progress");
            Require(outcome.KktStates[b.Serial] == ReadyText, "AT-18 B must become ready on its own budget");
            Require(outcome.FailedSerials.Contains(a2.Serial), "AT-18 A2 must fail after shared address budget expires");
            Require(outcome.KktStates[a2.Serial] != ReadyText, "AT-18 A2 must not become ready");
            Require(outcome.EsmLocalModulePendingCount == 1, "AT-18 only A1 must remain pending");
            Require(f.Api.InitCalls == 0, "AT-18 pending/unavailable routes must not initialize");
            double totalElapsed = (f.Clock.Now - f.WaitOrigin).TotalSeconds;
            Require(Math.Abs(totalElapsed - 180) < 0.001,
                "AT-18 shared address budget must be 180s from first check including B wait");
            double bElapsed = (modelB.LastReadAt - modelB.FirstCheckAt.Value).TotalSeconds;
            Require(Math.Abs(bElapsed - 100) < 0.001, "AT-18 B wait must consume exactly its own 100s");
            double aElapsed = (modelA.LastReadAt - modelA.FirstCheckAt.Value).TotalSeconds;
            Require(Math.Abs(aElapsed - 180) < 0.001,
                "AT-18 A2 must use the remaining budget measured from A1 first check");
            double delays = 0;
            for (int index = 0; index < f.Clock.Delays.Count; index++) delays += f.Clock.Delays[index].TotalSeconds;
            Require(Math.Abs(delays - 180) < 0.001, "AT-18 total waits for A1 B A2 must be 180s, not 280s");
            EmitMetrics("AT-18 A1 B A2 shared LM budget", f);
        }
    }

    private static void RunAt19()
    {
        using (Fixture f = new Fixture())
        {
            string canonical = "127.0.0.1:5995";
            KktSpec a = f.AddKkt("00105700000001", "1234567894", 1, "localhost:5995");
            KktSpec b = f.AddKkt("00105700000002", "1234567894", 2, "127.0.0.1:5995");
            TargetModel model = f.Target(canonical);
            model.State = "not_configured";
            f.OnInitialize = delegate(KktSpec spec)
            {
                Require(f.Route(spec) == canonical, "AT-19 initialization must use the canonical loopback address");
                model.State = "ready";
                model.Inn = spec.Inn;
                return Success("{}");
            };
            FullAutomaticLocalSetupOutcome outcome = f.Run(new[] { a, b });
            Require(outcome.Complete, "AT-19 alias setup must complete");
            Require(outcome.KktStates[a.Serial] == ReadyText && outcome.KktStates[b.Serial] == ReadyText,
                "AT-19 both KKT must report ready on the same canonical LM");
            Require(f.Api.InitCalls == 1 && f.Api.InitCallsByTarget.Count == 1 &&
                f.Api.InitCallsByTarget[canonical] == 1 && !f.Api.InitCallsByTarget.ContainsKey("localhost:5995"),
                "AT-19 localhost:5995 and 127.0.0.1:5995 must be one initialization target");
            EmitMetrics("AT-19 localhost and loopback alias", f);
        }
        using (Fixture f = new Fixture())
        {
            string canonical = "127.0.0.1:5995";
            KktSpec a = f.AddKkt("00105700000001", "1234567894", 1, "localhost:5995");
            KktSpec b = f.AddKkt("00105700000002", "7701234560", 2, "127.0.0.1:5995");
            f.Target(canonical).State = "not_configured";
            f.OnInitialize = delegate(KktSpec spec)
            {
                throw new InvalidOperationException("AT-19 conflicting INN aliases must not be initialized");
            };
            FullAutomaticLocalSetupOutcome outcome = f.Run(new[] { a, b });
            Require(!outcome.Complete, "AT-19 conflicting INN aliases must leave setup incomplete");
            Require(outcome.FailedSerials.Contains(a.Serial) && outcome.FailedSerials.Contains(b.Serial),
                "AT-19 both conflicting INN KKT must be reported failed");
            Require(outcome.KktStates[a.Serial] != ReadyText && outcome.KktStates[b.Serial] != ReadyText,
                "AT-19 conflicting INN aliases must not be ready");
            Require(f.Api.InitCalls == 0, "AT-19 aliases must conflict before any initialization request");
            EmitMetrics("AT-19 conflicting INN aliases", f);
        }
    }

    private static void RunAt20()
    {
        RunAt20Case("ready", null, true, false, 1, 0);
        RunAt20Case("initialization", null, false, true, 1, 0);
        RunAt20Case("not_configured", null, false, false, 3, 180);
        RunAt20Case("unavailable", null, false, false, 1, 180);
        RunAt20Case("not_configured", "ready", false, false, 3, 180);
    }

    private static void RunAt20Case(string postState, string esmState, bool expectReady, bool expectPending,
        int expectedInits, double expectedWaitSeconds)
    {
        using (Fixture f = new Fixture())
        {
            string target = "127.0.0.1:17995";
            KktSpec kkt = f.AddKkt("00105700000001", "1234567894", 1, target);
            TargetModel model = f.Target(target);
            model.State = "not_configured";
            f.OnInitialize = delegate(KktSpec spec)
            {
                model.StateSelector = null;
                model.State = postState;
                if (esmState != null) model.EsmState = esmState;
                if (postState == "ready") model.Inn = spec.Inn;
                return Success("{}");
            };
            FullAutomaticLocalSetupOutcome outcome = f.Run(new[] { kkt });
            Require(f.Api.InitCalls == expectedInits && f.Api.PostCalls == expectedInits &&
                f.Api.InitCallsByTarget[target] == expectedInits,
                "AT-20 HTTP 200 actual=" + postState + " must send expected POST count " +
                expectedInits.ToString(CultureInfo.InvariantCulture));
            double delaySeconds = 0;
            for (int index = 0; index < f.Clock.Delays.Count; index++)
                delaySeconds += f.Clock.Delays[index].TotalSeconds;
            Require(Math.Abs(delaySeconds - expectedWaitSeconds) < 0.001,
                "AT-20 HTTP 200 actual=" + postState + " must wait " +
                expectedWaitSeconds.ToString(CultureInfo.InvariantCulture) + "s");
            if (expectReady)
            {
                Require(outcome.Complete && outcome.KktStates[kkt.Serial] == ReadyText,
                    "AT-20 actually ready LM must be reported ready");
                Require(outcome.EsmLocalModulePendingCount == 0, "AT-20 ready LM must not be pending");
            }
            else if (expectPending)
            {
                Require(outcome.Complete && outcome.KktStates[kkt.Serial] == StartedText,
                    "AT-20 initializing LM after HTTP 200 must report initialization started, not ready");
                Require(outcome.KktStates[kkt.Serial] != ReadyText, "AT-20 initializing LM must not be ready");
                Require(outcome.EsmLocalModulePendingCount == 1, "AT-20 pending counter must be one");
            }
            else
            {
                Require(!outcome.Complete, "AT-20 unready LM after HTTP 200 must leave setup incomplete");
                Require(outcome.FailedSerials.Contains(kkt.Serial), "AT-20 unready LM after HTTP 200 must be reported failed");
                Require(outcome.KktStates[kkt.Serial] != ReadyText && outcome.KktStates[kkt.Serial] != PendingText &&
                    outcome.KktStates[kkt.Serial] != StartedText,
                    "AT-20 unready LM after HTTP 200 must not be ready or pending");
                Require(f.Api.InitEvents[f.Api.InitEvents.Count - 1].At < f.WaitOrigin.AddSeconds(180),
                    "AT-20 retry POST must not be sent on or after the 180s post deadline");
            }
            EmitMetrics("AT-20 actual=" + postState + (esmState == null ? "" : " esm=" + esmState), f);
        }
    }

    private static void RunAt21()
    {
        using (Fixture f = new Fixture())
        {
            string target = "127.0.0.1:17995";
            KktSpec kkt = f.AddKkt("00105700000001", "1234567894", 1, target);
            TargetModel model = f.Target(target);
            model.State = "not_configured";
            f.OnInitialize = delegate(KktSpec spec)
            {
                model.State = "ready";
                model.Inn = spec.Inn;
                return new ApiResponse
                {
                    IsSuccess = false,
                    IsConnectionFailure = true,
                    StatusCode = 0,
                    DecodedMessage = "response lost after request execution"
                };
            };
            FullAutomaticLocalSetupOutcome outcome = f.Run(new[] { kkt });
            Require(model.State == "ready" && model.Inn == kkt.Inn,
                "AT-21 request must actually execute before the response is lost");
            Require(!outcome.Complete, "AT-21 unknown outcome must leave setup incomplete");
            Require(outcome.FailedSerials.Contains(kkt.Serial), "AT-21 unknown outcome must be reported failed");
            Require(outcome.KktStates[kkt.Serial] != ReadyText && outcome.KktStates[kkt.Serial] != PendingText,
                "AT-21 unknown outcome must not be reported ready or pending");
            Require(f.Api.InitCalls == 1 && f.Api.InitCallsByTarget[target] == 1,
                "AT-21 lost response after execution must not trigger a blind repeat");
            Require(f.Clock.Delays.Count == 0, "AT-21 lost response must not wait and retry");
            EmitMetrics("AT-21 lost response after execution", f);
        }
        using (Fixture f = new Fixture())
        {
            string target = "127.0.0.1:17995";
            KktSpec first = f.AddKkt("00105700000001", "1234567894", 1, target);
            KktSpec second = f.AddKkt("00105700000002", "1234567894", 2, target);
            f.Target(target).State = "not_configured";
            f.OnInitialize = delegate(KktSpec spec)
            {
                return new ApiResponse
                {
                    IsSuccess = false,
                    IsConnectionFailure = true,
                    StatusCode = 0,
                    DecodedMessage = "response lost without confirmation"
                };
            };
            FullAutomaticLocalSetupOutcome outcome = f.Run(new[] { first, second });
            Require(!outcome.Complete, "AT-21 two KKTs with unknown first result must leave setup incomplete");
            Require(outcome.KktStates[first.Serial] != ReadyText && outcome.KktStates[second.Serial] != ReadyText,
                "AT-21 two KKTs with unknown first result must not report ready");
            Require(f.Api.InitCalls == 1 && f.Api.InitCallsByTarget[target] == 1 &&
                f.Api.InitEvents.Count == 1,
                "AT-21 two KKTs of one address must not resend after unknown first result");
            EmitMetrics("AT-21 two KKTs unknown first no repeat", f);
        }
    }

    private static void RunAt22()
    {
        using (Fixture f = new Fixture())
        {
            string target = "127.0.0.1:17995";
            KktSpec kkt = f.AddKkt("00105700000001", "1234567894", 1, target);
            f.Target(target).State = "not_configured";
            CancellationTokenSource cts = new CancellationTokenSource();
            int canceledAtRead = 0;
            Timer cancelTimer = null;
            f.DirectReadWait = delegate(KktSpec spec, string endpoint, int readNumber, CancellationToken token)
            {
                if (readNumber < 2) return Task.FromResult(0);
                TaskCompletionSource<int> pending = new TaskCompletionSource<int>();
                token.Register(delegate
                {
                    Interlocked.Exchange(ref canceledAtRead, readNumber);
                    pending.TrySetCanceled();
                });
                cancelTimer = new Timer(delegate
                {
                    try { cts.Cancel(); }
                    catch (ObjectDisposedException) { }
                }, null, 20, Timeout.Infinite);
                return pending.Task;
            };
            f.OnInitialize = delegate(KktSpec spec)
            {
                throw new InvalidOperationException("AT-22 canceled slow read must not send initialization");
            };
            FullAutomaticLocalSetupOutcome outcome = new FullAutomaticLocalSetupOutcome { Complete = true };
            bool canceled = false;
            try
            {
                f.Run(new[] { kkt }, new LocalModuleMsiPlan(), outcome, cts.Token);
            }
            catch (OperationCanceledException) { canceled = true; }
            finally
            {
                if (cancelTimer != null) cancelTimer.Dispose();
                cts.Dispose();
            }
            Require(canceled, "AT-22 cancellation during network read must propagate");
            Require(canceledAtRead >= 2, "AT-22 cancellation must occur while the pre-send network read is pending");
            Require(f.Api.InitCalls == 0, "AT-22 canceled pre-send read must not send initialization");
            Require(f.Clock.Delays.Count == 0, "AT-22 cancellation during network read must not enter the wait delay");
            EmitMetrics("AT-22 cancellation during read before init", f);
        }
        using (Fixture f = new Fixture())
        {
            string target = "127.0.0.1:17995";
            KktSpec first = f.AddKkt("00105700000001", "1234567894", 1, target);
            KktSpec second = f.AddKkt("00105700000002", "1234567894", 2, target);
            f.Target(target).State = "not_configured";
            CancellationTokenSource cts = new CancellationTokenSource();
            Timer cancelTimer = null;
            f.OnInitialize = delegate(KktSpec spec) { return Success("{}"); };
            f.InitializeResponseWait = delegate(KktSpec spec, ApiResponse response, CancellationToken token)
            {
                TaskCompletionSource<ApiResponse> pending = new TaskCompletionSource<ApiResponse>();
                token.Register(delegate { pending.TrySetCanceled(); });
                cancelTimer = new Timer(delegate
                {
                    f.Clock.Now = f.WaitOrigin.AddSeconds(15);
                    f.InitCancellations.Add(new InitCancellationEvent
                    {
                        Serial = spec.Serial,
                        Target = f.Route(spec),
                        Seconds = (f.Clock.Now - f.WaitOrigin).TotalSeconds
                    });
                    try { cts.Cancel(); }
                    catch (ObjectDisposedException) { }
                }, null, 30, Timeout.Infinite);
                return pending.Task;
            };
            FullAutomaticLocalSetupOutcome outcome = new FullAutomaticLocalSetupOutcome { Complete = true };
            bool canceled = false;
            try
            {
                f.Run(new[] { first, second }, new LocalModuleMsiPlan(), outcome, cts.Token);
            }
            catch (OperationCanceledException) { canceled = true; }
            finally
            {
                if (cancelTimer != null) cancelTimer.Dispose();
                cts.Dispose();
            }
            Require(canceled, "AT-22 cancellation during sent initialization must propagate");
            Require(f.Api.InitCalls == 1 && f.Api.InitCallsByTarget[target] == 1 &&
                f.Api.InitEvents.Count == 1,
                "AT-22 two KKTs of one address must not send a second initialization after cancellation");
            Require(Math.Abs((f.Api.InitEvents[0].At - f.WaitOrigin).TotalSeconds) < 0.001,
                "AT-22 first initialization must be sent at t=0");
            Require(f.InitCancellations.Count == 1 &&
                f.InitCancellations[0].Serial == f.Api.InitEvents[0].Serial &&
                Math.Abs(f.InitCancellations[0].Seconds - 15) < 0.001,
                "AT-22 sent initialization cancellation must be recorded at t=15");
            Require(f.Target(target).State == "not_configured" &&
                f.Target(target).LastObservedState != "ready",
                "AT-22 canceled sent initialization must not produce false readiness");
            for (int index = 0; index < f.Kkts.Count; index++)
            {
                string serial = f.Kkts[index].Serial;
                if (outcome.KktStates.ContainsKey(serial))
                    Require(outcome.KktStates[serial] != ReadyText,
                        "AT-22 canceled sent initialization must not report KKT ready");
            }
            EmitMetrics("AT-22 two KKTs cancel sent init at t15", f);
        }
    }

    private static void RunAt23()
    {
        RunAt23NoInitRerun("initialization", false, "AT-23 rerun confirmed initialization no init");
        RunAt23NoInitRerun("ready", true, "AT-23 rerun confirmed ready no init");
        using (Fixture f = new Fixture())
        {
            string target = "127.0.0.1:17995";
            KktSpec kkt = f.AddKkt("00105700000001", "1234567894", 1, target);
            TargetModel model = f.Target(target);
            model.State = "unavailable";
            object page = f.Page;
            f.OnInitialize = delegate(KktSpec spec)
            {
                throw new InvalidOperationException("AT-23 unavailable run must not initialize");
            };
            FullAutomaticLocalSetupOutcome first = f.Run(new[] { kkt });
            Require(!first.Complete, "AT-23 first run must time out incomplete");
            Require(first.FailedSerials.Contains(kkt.Serial) && first.KktStates[kkt.Serial] != ReadyText,
                "AT-23 first run must fail without ready");
            Require(f.Api.InitCalls == 0, "AT-23 unavailable first run must not send initialization");
            double firstDelay = 0;
            for (int index = 0; index < f.Clock.Delays.Count; index++)
                firstDelay += f.Clock.Delays[index].TotalSeconds;
            Require(Math.Abs(firstDelay - 180) < 0.001, "AT-23 first run must use its 180s budget");
            int firstDelayCount = f.Clock.Delays.Count;
            Require(object.ReferenceEquals(page, f.Page), "AT-23 next run must use the same LmGatewayPage instance");
            FullAutomaticLocalSetupOutcome stillUnavailable = f.Run(new[] { kkt });
            Require(!stillUnavailable.Complete &&
                stillUnavailable.FailedSerials.Contains(kkt.Serial) &&
                stillUnavailable.KktStates[kkt.Serial] != ReadyText,
                "AT-23 rerun while still unavailable must stay incomplete without ready");
            Require(f.Api.InitCalls == 0, "AT-23 rerun while unavailable must not send initialization");
            Require(f.Clock.Delays.Count == firstDelayCount * 2,
                "AT-23 unavailable rerun must use its own 180s budget without initialization");
            int delayCountBeforeNotConfigured = f.Clock.Delays.Count;
            DateTime secondStart = f.Clock.Now;
            model.State = "not_configured";
            model.Inn = null;
            f.OnInitialize = delegate(KktSpec spec)
            {
                model.State = "ready";
                model.Inn = spec.Inn;
                return Success("{}");
            };
            FullAutomaticLocalSetupOutcome ready = f.Run(new[] { kkt });
            Require(ready.Complete && ready.KktStates[kkt.Serial] == ReadyText,
                "AT-23 rerun after reproved not_configured must initialize and become ready");
            Require(!ready.FailedSerials.Contains(kkt.Serial), "AT-23 rerun must not report the KKT failed");
            Require(f.Api.InitCalls == 1 && f.Api.InitCallsByTarget[target] == 1,
                "AT-23 only reproved not_configured may send one initialization request");
            Require(f.Clock.Delays.Count == delayCountBeforeNotConfigured,
                "AT-23 rerun after timeout must not add waits");
            Require((f.Clock.Now - secondStart).TotalSeconds < 0.001,
                "AT-23 rerun after timeout must receive a fresh 180s budget");
            EmitMetrics("AT-23 rerun same page after timeout and not_configured", f);
        }
    }

    private static void RunAt23NoInitRerun(string state, bool expectReady, string name)
    {
        using (Fixture f = new Fixture())
        {
            string target = "127.0.0.1:17995";
            KktSpec kkt = f.AddKkt("00105700000001", "1234567894", 1, target);
            TargetModel model = f.Target(target);
            model.State = state;
            if (expectReady) model.Inn = kkt.Inn;
            object page = f.Page;
            f.OnInitialize = delegate(KktSpec spec)
            {
                throw new InvalidOperationException("AT-23 confirmed state must not launch initialization");
            };
            FullAutomaticLocalSetupOutcome first = f.Run(new[] { kkt });
            FullAutomaticLocalSetupOutcome second = f.Run(new[] { kkt });
            Require(object.ReferenceEquals(page, f.Page), "AT-23 rerun must use the same LmGatewayPage instance");
            Require(f.Api.InitCalls == 0, "AT-23 rerun in confirmed non-not_configured state must not initialize");
            string expected = expectReady ? ReadyText : PendingText;
            Require(first.Complete && first.KktStates[kkt.Serial] == expected &&
                second.Complete && second.KktStates[kkt.Serial] == expected,
                "AT-23 rerun must preserve confirmed ready/initialization state");
            Require(f.Clock.Delays.Count == 0, "AT-23 confirmed state rerun must not enter wait");
            EmitMetrics(name, f);
        }
    }

    private static void RunAt24ReadyAt180()
    {
        using (Fixture f = new Fixture())
        {
            string target = "127.0.0.1:17995";
            KktSpec first = f.AddKkt("00105700000001", "1234567894", 1, target);
            KktSpec second = f.AddKkt("00105700000002", "1234567894", 2, target);
            TargetModel model = f.Target(target);
            model.Inn = first.Inn;
            model.StateSelector = delegate(TargetModel item, KktSpec spec, TimeSpan elapsed, int reads)
            {
                return elapsed.TotalSeconds >= 180 ? "ready" : "unavailable";
            };
            f.OnInitialize = delegate(KktSpec spec)
            {
                throw new InvalidOperationException("AT-24 ready LM must not be initialized");
            };
            FullAutomaticLocalSetupOutcome outcome = f.Run(new[] { first, second });
            Require(outcome.Complete, "AT-24 setup must complete for both KKTs on ready LM at 180");
            Require(outcome.KktStates[first.Serial] == ReadyText && outcome.KktStates[second.Serial] == ReadyText,
                "AT-24 both KKTs must be ready only after individual checks");
            Require(outcome.FailedSerials.Count == 0, "AT-24 ready shared LM must not report failures");
            Require(outcome.EsmLines.Count == 2, "AT-24 each KKT must have its own result line");
            Require(f.Api.InitCalls == 0 && f.Api.PostCalls == 0,
                "AT-24 ready shared LM must not send initialization");
            Require(f.ProofCallsFor(first.Serial) > 0 && f.ProofCallsFor(second.Serial) > 0,
                "AT-24 each KKT must prove its own controller route");
            Require(f.DirectReadsFor(first.Serial) > 0 && f.DirectReadsFor(second.Serial) > 0,
                "AT-24 each KKT must read LM identity and state");
            double elapsedSeconds = (f.Clock.Now - f.WaitOrigin).TotalSeconds;
            Require(Math.Abs(elapsedSeconds - 180) < 0.001, "AT-24 shared address budget must end at 180 seconds");
            EmitMetrics("AT-24 shared LM ready at 180 individual checks", f);
        }
    }

    private static void RunAt24BoundaryConflict()
    {
        using (Fixture f = new Fixture())
        {
            string target = "127.0.0.1:17995";
            KktSpec first = f.AddKkt("00105700000001", "1234567894", 1, target);
            KktSpec second = f.AddKkt("00105700000002", "1234567894", 2, target);
            TargetModel model = f.Target(target);
            model.Inn = first.Inn;
            model.StateSelector = delegate(TargetModel item, KktSpec spec, TimeSpan elapsed, int reads)
            {
                if (elapsed.TotalSeconds < 180) return "unavailable";
                return spec.Serial == first.Serial ? "ready" : "unavailable";
            };
            f.OnInitialize = delegate(KktSpec spec)
            {
                throw new InvalidOperationException("AT-24 boundary conflict must not initialize LM");
            };
            FullAutomaticLocalSetupOutcome outcome = f.Run(new[] { first, second });
            Require(!outcome.Complete, "AT-24 boundary conflict must leave setup incomplete");
            Require(outcome.KktStates[first.Serial] == ReadyText,
                "AT-24 first KKT with proven ready state must be ready");
            Require(outcome.FailedSerials.Contains(second.Serial) &&
                outcome.KktStates[second.Serial] != ReadyText,
                "AT-24 second KKT must not copy first KKT readiness at boundary");
            Require(f.DirectReadsFor(second.Serial) > 0,
                "AT-24 second KKT must perform its own final check");
            Require(f.Api.InitCalls == 0 && f.Api.PostCalls == 0,
                "AT-24 boundary conflict must not send initialization");
            double elapsedSeconds = (f.Clock.Now - f.WaitOrigin).TotalSeconds;
            Require(Math.Abs(elapsedSeconds - 180) < 0.001,
                "AT-24 boundary conflict must share the 180-second budget");
            EmitMetrics("AT-24 boundary conflict no readiness copy", f);
        }
    }

    private static void RunAt24WrongBindingController()
    {
        using (Fixture f = new Fixture())
        {
            string target = "127.0.0.1:17995";
            KktSpec first = f.AddKkt("00105700000001", "1234567894", 1, target);
            KktSpec second = f.AddKkt("00105700000002", "1234567894", 2, target);
            f.Target(target).State = "ready";
            f.Target(target).Inn = first.Inn;
            f.ProofTargetSelector = delegate(LmGatewayKkt kkt, int call)
            {
                return kkt.KktSerial == second.Serial ? "127.0.0.1:17999" : null;
            };
            f.OnInitialize = delegate(KktSpec spec)
            {
                throw new InvalidOperationException("AT-24 conflicting route must not initialize LM");
            };
            FullAutomaticLocalSetupOutcome outcome = f.Run(new[] { first, second });
            Require(outcome.KktStates[first.Serial] == ReadyText,
                "AT-24 first KKT with valid binding must be ready");
            Require(outcome.FailedSerials.Contains(second.Serial) &&
                outcome.KktStates[second.Serial] != ReadyText,
                "AT-24 second KKT with conflicting controller binding must fail without copied readiness");
            Require(f.ProofCallsFor(second.Serial) > 0,
                "AT-24 second KKT must check its own controller binding");
            Require(f.Api.InitCalls == 0 && f.Api.PostCalls == 0,
                "AT-24 conflicting route must not send initialization");
            EmitMetrics("AT-24 conflicting controller binding", f);
        }
    }

    private static void RunAt24WrongBindingIdentity()
    {
        using (Fixture f = new Fixture())
        {
            string target = "127.0.0.1:17995";
            KktSpec first = f.AddKkt("00105700000001", "1234567894", 1, target);
            KktSpec second = f.AddKkt("00105700000002", "1234567894", 2, target);
            f.Target(target).State = "ready";
            f.Target(target).Inn = first.Inn;
            int port = PortOfEndpoint(target);
            f.EsmInfoResponseHook = delegate(KktSpec spec, ApiResponse normal)
            {
                if (spec.Serial != second.Serial) return null;
                return Success("{\"kktSerial\":\"" + spec.Serial + "\",\"kktInn\":\"7701234560\"," +
                    "\"lm\":{\"version\":\"2.7.1\",\"status\":\"ready\",\"ip\":\"127.0.0.1\",\"port\":" +
                    port.ToString(CultureInfo.InvariantCulture) + "}}");
            };
            f.OnInitialize = delegate(KktSpec spec)
            {
                throw new InvalidOperationException("AT-24 conflicting identity must not initialize LM");
            };
            FullAutomaticLocalSetupOutcome outcome = f.Run(new[] { first, second });
            Require(outcome.KktStates[first.Serial] == ReadyText,
                "AT-24 first KKT with valid ESM identity must be ready");
            Require(outcome.FailedSerials.Contains(second.Serial) &&
                outcome.KktStates[second.Serial] != ReadyText,
                "AT-24 second KKT with foreign ESM identity must fail without copied readiness");
            Require(f.Api.InitCalls == 0 && f.Api.PostCalls == 0,
                "AT-24 conflicting ESM identity must not send initialization");
            EmitMetrics("AT-24 conflicting ESM identity", f);
        }
    }

    private static void RunAt25()
    {
        using (Fixture f = new Fixture())
        {
            string target = "127.0.0.1:17995";
            KktSpec first = f.AddKkt("00105700000001", "1234567894", 1, target);
            KktSpec second = f.AddKkt("00105700000002", "1234567894", 2, target);
            TargetModel model = f.Target(target);
            model.State = "not_configured";
            bool firstEsmFailed = false;
            f.EsmInfoResponseHook = delegate(KktSpec spec, ApiResponse normal)
            {
                if (spec.Serial == first.Serial && !firstEsmFailed)
                {
                    firstEsmFailed = true;
                    return new ApiResponse
                    {
                        IsSuccess = false,
                        IsConnectionFailure = true,
                        StatusCode = 0,
                        DecodedMessage = "no ESM response for first KKT"
                    };
                }
                return null;
            };
            List<string> initialized = new List<string>();
            f.OnInitialize = delegate(KktSpec spec)
            {
                initialized.Add(spec.Serial);
                model.State = "ready";
                model.Inn = spec.Inn;
                return Success("{}");
            };
            FullAutomaticLocalSetupOutcome outcome = f.Run(new[] { first, second });
            Require(firstEsmFailed, "AT-25 first KKT must observe missing ESM response");
            Require(initialized.Count == 1 && initialized[0] == second.Serial,
                "AT-25 only the second KKT may initiate immediately after first ESM wait");
            Require(outcome.Complete && outcome.KktStates[first.Serial] == ReadyText &&
                outcome.KktStates[second.Serial] == ReadyText,
                "AT-25 first KKT must wait without exception and both must finish ready");
            Require(outcome.FailedSerials.Count == 0,
                "AT-25 missing first ESM response must not fail the KKT");
            Require(f.Api.InitCalls == 1 && f.Api.PostCalls == 1 &&
                f.Api.PostCallsFor(first.Serial) == 0 && f.Api.PostCallsFor(second.Serial) == 1,
                "AT-25 second KKT must send exactly one actual POST and first must not");
            List<InitEvent> posts = f.Api.PostEventsFor(second.Serial);
            Require(posts.Count == 1 && Math.Abs((posts[0].At - f.WaitOrigin).TotalSeconds) < 0.001,
                "AT-25 second KKT must initiate immediately at t=0");
            double elapsedSeconds = (f.Clock.Now - f.WaitOrigin).TotalSeconds;
            Require(elapsedSeconds < 180,
                "AT-25 shared address must not receive a new 180-second budget after first ESM wait");
            EmitMetrics("AT-25 first ESM wait second immediate init", f);
        }
    }

    private static void RunAt26()
    {
        using (Fixture f = new Fixture())
        {
            string targetA = "127.0.0.1:17995";
            string targetB = "127.0.0.1:17997";
            string targetC = "127.0.0.1:17999";
            KktSpec a = f.AddKkt("00105700000001", "1234567894", 1, targetA);
            KktSpec b = f.AddKkt("00105700000002", "7701234560", 2, targetB);
            KktSpec c = f.AddKkt("00105700000003", "7701234561", 3, targetC);
            TargetModel modelA = f.Target(targetA);
            modelA.State = "unavailable";
            modelA.StateSelector = delegate(TargetModel item, KktSpec spec, TimeSpan elapsed, int reads)
            {
                return elapsed.TotalSeconds >= 10 ? "not_configured" : "unavailable";
            };
            TargetModel modelB = f.Target(targetB);
            modelB.State = "not_configured";
            TargetModel modelC = f.Target(targetC);
            modelC.State = "not_configured";
            List<Timer> timers = new List<Timer>();
            f.OnInitialize = delegate(KktSpec spec)
            {
                if (spec.Serial == a.Serial)
                {
                    modelA.StateSelector = null;
                    modelA.State = "ready";
                    modelA.Inn = spec.Inn;
                }
                return Success("{}");
            };
            f.InitializeResponseWait = delegate(KktSpec spec, ApiResponse response, CancellationToken token)
            {
                if (spec.Serial == a.Serial) return Task.FromResult(response);
                TaskCompletionSource<ApiResponse> pending = new TaskCompletionSource<ApiResponse>();
                Timer timer = new Timer(delegate
                {
                    f.Clock.Now = f.Clock.Now.AddSeconds(100);
                    TargetModel targetModel = f.Target(f.Route(spec));
                    targetModel.State = "ready";
                    targetModel.Inn = spec.Inn;
                    pending.TrySetResult(response);
                }, null, Timeout.Infinite, Timeout.Infinite);
                timers.Add(timer);
                timer.Change(30, Timeout.Infinite);
                return pending.Task;
            };
            FullAutomaticLocalSetupOutcome outcome;
            try { outcome = f.Run(new[] { a, b, c }); }
            finally
            {
                for (int index = 0; index < timers.Count; index++) timers[index].Dispose();
            }
            Require(outcome.Complete, "AT-26 all LMs must complete");
            Require(outcome.KktStates[a.Serial] == ReadyText &&
                outcome.KktStates[b.Serial] == ReadyText &&
                outcome.KktStates[c.Serial] == ReadyText,
                "AT-26 A, B and C must all be ready");
            Require(outcome.FailedSerials.Count == 0,
                "AT-26 A must not fail because of other address work");
            Require(f.Api.PostCalls == 3 && f.Api.PostCallsFor(a.Serial) == 1 &&
                f.Api.PostCallsFor(b.Serial) == 1 && f.Api.PostCallsFor(c.Serial) == 1,
                "AT-26 each KKT must own exactly one actual POST");
            List<InitEvent> aPosts = f.Api.PostEventsFor(a.Serial);
            Require(aPosts.Count == 1, "AT-26 A POST event must be recorded");
            double aPostSeconds = (aPosts[0].At - f.WaitOrigin).TotalSeconds;
            Require(aPostSeconds >= 199.5 && aPostSeconds <= 210,
                "AT-26 A must launch init after B and C 100-second work around t=200");
            double elapsedSeconds = (f.Clock.Now - f.WaitOrigin).TotalSeconds;
            Require(elapsedSeconds >= 200, "AT-26 virtual time must include B and C 100-second work");
            Require(f.LastWallSeconds >= 0.02 && f.LastWallSeconds < 5,
                "AT-26 asynchronous delays must be simulated with real async wait without real 200s");
            EmitMetrics("AT-26 other address work does not consume A budget", f);
        }
    }

    private static void RunAt27SafeRetryAfter2035()
    {
        RunAt27Case(false);
    }

    private static void RunAt27LostRetryResponseNoBlindRepeat()
    {
        RunAt27Case(true);
    }

    private static void RunAt27Case(bool lostRetryResponse)
    {
        using (Fixture f = new Fixture())
        {
            string target = "127.0.0.1:17995";
            KktSpec first = f.AddKkt("00105700000001", "1234567894", 1, target);
            KktSpec second = f.AddKkt("00105700000002", "1234567894", 2, target);
            TargetModel model = f.Target(target);
            model.State = "not_configured";
            bool firstRejected = false;
            bool retrySent = false;
            bool sawFirstConnectionLoss = false;
            int initCall = 0;
            List<string> postSerials = new List<string>();
            string retrySerial = null;
            DateTime? retryCheckAt = null;
            f.OnInitialize = delegate(KktSpec spec)
            {
                initCall++;
                postSerials.Add(spec.Serial);
                if (initCall == 1)
                {
                    firstRejected = true;
                    return new ApiResponse
                    {
                        IsSuccess = false,
                        StatusCode = 500,
                        ResponseBody = "{\"error\":{\"code\":2035,\"message\":\"client not initialized\"}}",
                        DecodedMessage = "error 2035"
                    };
                }
                if (initCall == 2)
                {
                    retrySerial = spec.Serial;
                    if (lostRetryResponse)
                    {
                        retrySent = true;
                        return new ApiResponse
                        {
                            IsSuccess = false,
                            IsConnectionFailure = true,
                            StatusCode = 0,
                            DecodedMessage = "retry response lost after possible POST"
                        };
                    }
                    model.State = "ready";
                    model.Inn = spec.Inn;
                    return Success("{}");
                }
                return new ApiResponse
                {
                    IsSuccess = false,
                    StatusCode = 500,
                    ResponseBody = "{\"error\":{\"code\":2035,\"message\":\"unexpected duplicate\"}}",
                    DecodedMessage = "unexpected duplicate"
                };
            };
            f.EsmInfoResponseHook = delegate(KktSpec spec, ApiResponse normal)
            {
                if (spec.Serial == first.Serial && firstRejected && model.State != "ready" &&
                    (!lostRetryResponse || !retrySent))
                {
                    sawFirstConnectionLoss = true;
                    return new ApiResponse
                    {
                        IsSuccess = false,
                        IsConnectionFailure = true,
                        StatusCode = 0,
                        DecodedMessage = "first KKT connection lost"
                    };
                }
                return null;
            };
            f.DirectReadHook = delegate(KktSpec spec, int readNumber)
            {
                if (spec.Serial == second.Serial &&
                    (f.Clock.Now - f.WaitOrigin).TotalSeconds >= 15 - 0.001)
                    retryCheckAt = f.Clock.Now;
            };
            FullAutomaticLocalSetupOutcome outcome = f.Run(new[] { first, second });
            Require(firstRejected, "AT-27 first KKT must receive explicit HTTP 500/2035");
            Require(sawFirstConnectionLoss,
                "AT-27 first KKT must lose connection after explicit 2035");
            Require(postSerials.Count == 2 && postSerials[0] == first.Serial &&
                retrySerial == second.Serial,
                "AT-27 explicit 2035 must allow exactly one safe retry POST by second KKT");
            Require(f.Api.PostCalls == 2 && f.Api.PostCallsFor(first.Serial) == 1 &&
                f.Api.PostCallsFor(second.Serial) == 1,
                "AT-27 actual POST counts must be one per KKT");
            List<InitEvent> retryPosts = f.Api.PostEventsFor(second.Serial);
            Require(retryPosts.Count == 1, "AT-27 retry POST event must be recorded");
            double retrySeconds = (retryPosts[0].At - f.WaitOrigin).TotalSeconds;
            Require(retrySeconds >= 15 - 0.001,
                "AT-27 safe retry must not happen earlier than 15s after explicit 2035");
            if (lostRetryResponse)
            {
                Require(!outcome.Complete &&
                    outcome.KktStates[first.Serial] != ReadyText &&
                    outcome.KktStates[second.Serial] != ReadyText,
                    "AT-27 unknown retry outcome must not be reported ready");
                Require(model.State == "not_configured",
                    "AT-27 lost retry response must not fabricate LM readiness");
                EmitMetrics("AT-27 lost retry response no blind repeat", f);
            }
            else
            {
                Require(retryCheckAt.HasValue &&
                    (retryCheckAt.Value - f.WaitOrigin).TotalSeconds >= 15 - 0.001 &&
                    retryCheckAt.Value <= retryPosts[0].At,
                    "AT-27 safe retry checks must run after the 15s interval before POST");
                int firstInitIndex = f.Timeline.IndexOf("INIT:" + first.Serial);
                int retryInitIndex = f.Timeline.IndexOf("INIT:" + second.Serial);
                Require(firstInitIndex >= 0 && retryInitIndex > firstInitIndex,
                    "AT-27 retry INIT must follow first INIT in timeline");
                Require(HasTimelineBetween(f.Timeline, firstInitIndex, retryInitIndex, "INFO:" + second.Serial) &&
                    HasTimelineBetween(f.Timeline, firstInitIndex, retryInitIndex, "PROOF:" + second.Serial) &&
                    HasTimelineBetween(f.Timeline, firstInitIndex, retryInitIndex,
                        "DIRECT:" + target + ":" + second.Serial),
                    "AT-27 retry must be preceded by all fresh checks for second KKT");
                Require(outcome.Complete && outcome.KktStates[first.Serial] == ReadyText &&
                    outcome.KktStates[second.Serial] == ReadyText,
                    "AT-27 both KKTs must finish ready after safe retry and first connection recovery");
                Require(outcome.FailedSerials.Count == 0, "AT-27 safe retry must not report failures");
                EmitMetrics("AT-27 explicit 2035 safe retry after 15s", f);
            }
        }
    }

    private static void RunAt28CoordinatorPreSendFailure()
    {
        using (Fixture f = new Fixture())
        {
            string target = "127.0.0.1:17995";
            KktSpec first = f.AddKkt("00105700000001", "1234567894", 1, target);
            KktSpec second = f.AddKkt("00105700000002", "1234567894", 2, target);
            TargetModel model = f.Target(target);
            model.State = "not_configured";
            List<string> methodSerials = new List<string>();
            f.OnInitialize = delegate(KktSpec spec)
            {
                methodSerials.Add(spec.Serial);
                if (spec.Serial == first.Serial)
                    throw new LmInitializationNotSentException("GET settings failed before POST");
                model.State = "ready";
                model.Inn = spec.Inn;
                return Success("{}");
            };
            FullAutomaticLocalSetupOutcome outcome = f.Run(new[] { first, second });
            Require(methodSerials.Count == 2 && methodSerials[0] == first.Serial &&
                methodSerials[1] == second.Serial,
                "AT-28 second KKT must get initialization attempt after first GET failed before POST");
            Require(f.Api.InitCalls == 2 && f.Api.PostCalls == 1,
                "AT-28 pre-POST failure must not count as POST; second KKT must send exactly one POST");
            Require(f.Api.PostCallsFor(first.Serial) == 0 && f.Api.PostCallsFor(second.Serial) == 1,
                "AT-28 actual POST must belong only to second KKT");
            Require(!f.Timeline.Contains("INIT:" + first.Serial),
                "AT-28 first KKT must not send its own POST after pre-POST GET failure");
            List<InitEvent> secondPosts = f.Api.PostEventsFor(second.Serial);
            Require(secondPosts.Count == 1 &&
                Math.Abs((secondPosts[0].At - f.WaitOrigin).TotalSeconds) < 0.001,
                "AT-28 second KKT POST must be immediate without polling delay");
            int secondInitIndex = f.Timeline.IndexOf("INIT:" + second.Serial);
            Require(secondInitIndex >= 0 &&
                HasTimelineBetween(f.Timeline, secondInitIndex, f.Timeline.Count, "INFO:" + first.Serial) &&
                HasTimelineBetween(f.Timeline, secondInitIndex, f.Timeline.Count, "PROOF:" + first.Serial) &&
                HasTimelineBetween(f.Timeline, secondInitIndex, f.Timeline.Count,
                    "DIRECT:" + target + ":" + first.Serial),
                "AT-28 first KKT must re-read own ESM, route proof and LM after second POST");
            Require(outcome.Complete && outcome.FailedSerials.Count == 0 &&
                outcome.KktStates[first.Serial] == ReadyText &&
                outcome.KktStates[second.Serial] == ReadyText && model.State == "ready",
                "AT-28 first KKT must become ready only after its own post-POST re-read and second must be ready");
            EmitMetrics("AT-28 pre-POST GET failure second KKT POST", f);
        }
    }

    private static void RunAt28CoordinatorAfterSendNoDuplicate()
    {
        using (Fixture f = new Fixture())
        {
            string target = "127.0.0.1:17995";
            KktSpec first = f.AddKkt("00105700000001", "1234567894", 1, target);
            KktSpec second = f.AddKkt("00105700000002", "1234567894", 2, target);
            KktSpec third = f.AddKkt("00105700000003", "1234567894", 3, target);
            TargetModel model = f.Target(target);
            model.State = "not_configured";
            List<string> methodSerials = new List<string>();
            f.OnInitialize = delegate(KktSpec spec)
            {
                methodSerials.Add(spec.Serial);
                if (spec.Serial == first.Serial)
                    throw new LmInitializationNotSentException("GET settings failed before POST");
                if (spec.Serial == second.Serial)
                    return new ApiResponse
                    {
                        IsSuccess = false,
                        IsConnectionFailure = true,
                        StatusCode = 0,
                        DecodedMessage = "response lost after possible POST"
                    };
                return Success("{}");
            };
            FullAutomaticLocalSetupOutcome outcome = f.Run(new[] { first, second, third });
            Require(methodSerials.Count == 2 && methodSerials[0] == first.Serial &&
                methodSerials[1] == second.Serial && f.Api.InitCalls == 2,
                "AT-28 only first pre-POST attempt and second POST are allowed; no repeated send attempts after lost response");
            Require(f.Api.PostCalls == 1 && f.Api.PostCallsFor(first.Serial) == 0 &&
                f.Api.PostCallsFor(second.Serial) == 1 && f.Api.PostCallsFor(third.Serial) == 0,
                "AT-28 after possible POST no further POST or blind duplicate is allowed");
            List<InitEvent> secondPosts = f.Api.PostEventsFor(second.Serial);
            Require(secondPosts.Count == 1 &&
                Math.Abs((secondPosts[0].At - f.WaitOrigin).TotalSeconds) < 0.001,
                "AT-28 second KKT POST must be immediate without polling delay");
            Require(!outcome.Complete &&
                outcome.KktStates[first.Serial] != ReadyText &&
                outcome.KktStates[first.Serial] != PendingText &&
                outcome.KktStates[second.Serial] != ReadyText &&
                outcome.KktStates[second.Serial] != PendingText &&
                outcome.KktStates[third.Serial] != ReadyText &&
                outcome.KktStates[third.Serial] != PendingText,
                "AT-28 unknown outcome after POST must not be reported ready or pending");
            Require(model.State == "not_configured",
                "AT-28 unknown outcome after POST must not fabricate LM readiness");
            EmitMetrics("AT-28 pre-POST first then sent lost response no duplicate", f);
        }
    }

    private static void RunAt28RealClient()
    {
        System.Diagnostics.Stopwatch clock = System.Diagnostics.Stopwatch.StartNew();
        string settings = "{\"address\":\"192.0.2.44\",\"port\":50064,\"login\":\"operator\"," +
            "\"password\":\"test-password\"}";

        string[] shiftedControllers = { "192.0.2.45:50064", "192.0.2.44:50065" };
        for (int shift = 0; shift < shiftedControllers.Length; shift++)
        {
            StubHttpMessageHandler shiftHandler = new StubHttpMessageHandler(clock);
            shiftHandler.Enqueue(HttpJson(HttpStatusCode.OK, settings));
            TspiotApiClient shiftClient = new TspiotApiClient(new HttpClient(shiftHandler));
            LmInitializationNotSentException shiftFailure = null;
            try
            {
                if (shift == 0)
                    shiftClient.InitializeLmAsync("http://127.0.0.1:51077", "00105700000001",
                        CancellationToken.None, shiftedControllers[shift]).GetAwaiter().GetResult();
                else
                    ((ITspiotApiClientWithLmInitializationBudget)shiftClient).InitializeLmAsync(
                        "http://127.0.0.1:51077", "00105700000001", CancellationToken.None,
                        CancellationToken.None, null, shiftedControllers[shift]).GetAwaiter().GetResult();
            }
            catch (LmInitializationNotSentException ex) { shiftFailure = ex; }
            Require(shiftFailure != null,
                "AT-28 controller " + shiftedControllers[shift] + " must stop before POST");
            Require(shiftHandler.Requests.Count == 1 && shiftHandler.Requests[0].Method == "GET" &&
                shiftHandler.Posts == 0,
                "AT-28 controller " + shiftedControllers[shift] + " must send GET only");
            if (!_json) EmitClientMetrics("AT-28 shifted controller " + shiftedControllers[shift],
                clock.Elapsed.TotalSeconds, shiftHandler);
        }

        StubHttpMessageHandler handler = new StubHttpMessageHandler(clock);
        handler.Enqueue(HttpJson(HttpStatusCode.InternalServerError, "{\"error\":\"temporary\"}"));
        handler.Enqueue(HttpJson(HttpStatusCode.OK, settings));
        handler.Enqueue(HttpJson(HttpStatusCode.OK, "{}"));
        TspiotApiClient client = new TspiotApiClient(new HttpClient(handler));
        Exception firstFailure = null;
        try
        {
            client.InitializeLmAsync("http://127.0.0.1:51077/", "00105700000001",
                CancellationToken.None, "192.0.2.44:50064").GetAwaiter().GetResult();
        }
        catch (Exception ex) { firstFailure = ex; }
        Require(firstFailure is LmInitializationNotSentException,
            "AT-28 real client must throw LmInitializationNotSentException when GET fails before POST; got " +
            (firstFailure == null ? "no exception" : firstFailure.GetType().FullName));
        Require(handler.Requests.Count == 1 && handler.Requests[0].Method == "GET",
            "AT-28 failed GET settings must not send POST");
        ApiResponse secondResult = client.InitializeLmAsync("http://127.0.0.1:51077",
            "00105700000001", CancellationToken.None, "192.0.2.44:50064").GetAwaiter().GetResult();
        Require(secondResult != null && secondResult.IsSuccess,
            "AT-28 second call after failed GET must perform initialization POST");
        Require(handler.Requests.Count == 3 && handler.Posts == 1 &&
            handler.Requests[1].Method == "GET" && handler.Requests[2].Method == "POST",
            "AT-28 real client must send exactly one POST after repeated GET");

        StubHttpMessageHandler invalidHandler = new StubHttpMessageHandler(clock);
        invalidHandler.Enqueue(HttpJson(HttpStatusCode.OK,
            "{\"address\":\"127.0.0.1\",\"port\":50063,\"login\":\"operator\"}"));
        TspiotApiClient invalidClient = new TspiotApiClient(new HttpClient(invalidHandler));
        Exception invalidFailure = null;
        try
        {
            invalidClient.InitializeLmAsync("http://127.0.0.1:51077", "00105700000001",
                CancellationToken.None, "127.0.0.1:50063").GetAwaiter().GetResult();
        }
        catch (Exception ex) { invalidFailure = ex; }
        Require(invalidFailure is LmInitializationNotSentException,
            "AT-28 incomplete settings must throw LmInitializationNotSentException before POST");
        Require(invalidHandler.Requests.Count == 1 && invalidHandler.Requests[0].Method == "GET" &&
            invalidHandler.Posts == 0,
            "AT-28 incomplete settings must not send POST");

        StubHttpMessageHandler lostHandler = new StubHttpMessageHandler(clock);
        lostHandler.Enqueue(HttpJson(HttpStatusCode.OK, settings));
        lostHandler.Enqueue(delegate(HttpRequestMessage request, string body)
        {
            throw new HttpRequestException("response lost after POST");
        });
        TspiotApiClient lostClient = new TspiotApiClient(new HttpClient(lostHandler));
        ApiResponse lost = lostClient.InitializeLmAsync("http://127.0.0.1:51077",
            "00105700000002", CancellationToken.None, "192.0.2.44:50064").GetAwaiter().GetResult();
        Require(lost != null && lost.IsConnectionFailure,
            "AT-28 real client must return connection failure when POST response is lost");
        Require(lostHandler.Requests.Count == 2 && lostHandler.Posts == 1 &&
            lostHandler.Requests[0].Method == "GET" && lostHandler.Requests[1].Method == "POST",
            "AT-28 real client must not duplicate POST after possible send");
        EmitClientMetrics("AT-28 real TspiotApiClient GET failure and POST once",
            clock.Elapsed.TotalSeconds, handler, invalidHandler, lostHandler);
    }

    private static void RunAt29()
    {
        using (Fixture f = new Fixture())
        {
            string target = "127.0.0.1:17995";
            KktSpec kkt = f.AddKkt("00105700000001", "1234567894", 1, target);
            TargetModel model = f.Target(target);
            model.State = "not_configured";
            DateTime postAt = DateTime.MinValue;
            f.OnInitialize = delegate(KktSpec spec)
            {
                postAt = f.Clock.Now;
                model.Inn = spec.Inn;
                model.StateSelector = delegate(TargetModel item, KktSpec s, TimeSpan elapsed, int reads)
                {
                    return (f.Clock.Now - postAt).TotalSeconds >= 25 ? "ready" : "unavailable";
                };
                return Success("{}");
            };
            FullAutomaticLocalSetupOutcome outcome = f.Run(new[] { kkt });
            Require(f.Api.InitCalls == 1 && f.Api.PostCalls == 1,
                "AT-29 single post-POST timeout must not trigger a repeat POST");
            Require(outcome.Complete && outcome.KktStates[kkt.Serial] == ReadyText &&
                outcome.FailedSerials.Count == 0,
                "AT-29 single timeout after HTTP 200 must poll until ready without error");
            Require(Math.Abs((f.Clock.Now - f.WaitOrigin).TotalSeconds - 25) < 0.001,
                "AT-29 post-POST polling must continue until ready at 25s");
            EmitMetrics("AT-29 HTTP 200 single timeout then ready", f);
        }
        using (Fixture f = new Fixture())
        {
            string target = "127.0.0.1:17995";
            KktSpec kkt = f.AddKkt("00105700000001", "1234567894", 1, target);
            TargetModel model = f.Target(target);
            model.State = "not_configured";
            DateTime postAt = DateTime.MinValue;
            f.OnInitialize = delegate(KktSpec spec)
            {
                postAt = f.Clock.Now;
                model.StateSelector = delegate(TargetModel item, KktSpec s, TimeSpan elapsed, int reads)
                {
                    if ((f.Clock.Now - postAt).TotalSeconds >= 15)
                    {
                        model.Inn = spec.Inn;
                        return "ready";
                    }
                    model.Inn = spec.Inn;
                    return "not_configured";
                };
                return Success("{}");
            };
            FullAutomaticLocalSetupOutcome outcome = f.Run(new[] { kkt });
            Require(f.Api.InitCalls == 1 && f.Api.PostCalls == 1,
                "AT-29 not_configured before 60s must not cause a controlled retry");
            Require(outcome.Complete && outcome.KktStates[kkt.Serial] == ReadyText,
                "AT-29 single not_configured after HTTP 200 must poll until ready without error");
            Require(Math.Abs((f.Clock.Now - f.WaitOrigin).TotalSeconds - 15) < 0.001,
                "AT-29 not_configured polling must observe ready at 15s");
            EmitMetrics("AT-29 HTTP 200 not_configured then ready", f);
        }
        using (Fixture f = new Fixture())
        {
            string target = "127.0.0.1:17995";
            KktSpec kkt = f.AddKkt("00105700000001", "1234567894", 1, target);
            TargetModel model = f.Target(target);
            model.State = "not_configured";
            bool postAccepted = false;
            bool esmFailedOnce = false;
            f.OnInitialize = delegate(KktSpec spec)
            {
                postAccepted = true;
                model.State = "ready";
                model.Inn = spec.Inn;
                return Success("{}");
            };
            f.EsmInfoResponseHook = delegate(KktSpec spec, ApiResponse normal)
            {
                if (!postAccepted || esmFailedOnce) return null;
                esmFailedOnce = true;
                return new ApiResponse
                {
                    IsSuccess = false,
                    IsConnectionFailure = true,
                    StatusCode = 0,
                    DecodedMessage = "single post-POST ESM timeout"
                };
            };
            FullAutomaticLocalSetupOutcome outcome = f.Run(new[] { kkt });
            Require(esmFailedOnce, "AT-29 post-POST ESM timeout must be observed");
            Require(f.Api.InitCalls == 1 && f.Api.PostCalls == 1,
                "AT-29 single ESM timeout after HTTP 200 must not repeat POST");
            Require(outcome.Complete && outcome.KktStates[kkt.Serial] == ReadyText,
                "AT-29 single ESM timeout after HTTP 200 must poll to ready");
            EmitMetrics("AT-29 HTTP 200 single ESM timeout then ready", f);
        }
    }

    private static void RunAt30()
    {
        using (Fixture f = new Fixture())
        {
            string target = "127.0.0.1:17995";
            KktSpec kkt = f.AddKkt("00105700000001", "1234567894", 1, target);
            TargetModel model = f.Target(target);
            model.State = "not_configured";
            model.Inn = kkt.Inn;
            int attempts = 0;
            f.OnInitialize = delegate(KktSpec spec)
            {
                attempts++;
                model.Inn = spec.Inn;
                if (attempts >= 3)
                {
                    model.State = "ready";
                }
                else
                {
                    model.State = "not_configured";
                }
                return Success("{}");
            };
            FullAutomaticLocalSetupOutcome outcome = f.Run(new[] { kkt });
            Require(f.Api.InitCalls == 3 && f.Api.PostCalls == 3 &&
                f.Api.InitCallsByTarget[target] == 3,
                "AT-30 controlled retry must send initial POST plus two retries");
            List<InitEvent> posts = f.Api.PostEventsFor(kkt.Serial);
            Require(posts.Count == 3, "AT-30 three POST events must be recorded");
            double first = (posts[0].At - f.WaitOrigin).TotalSeconds;
            double second = (posts[1].At - f.WaitOrigin).TotalSeconds;
            double third = (posts[2].At - f.WaitOrigin).TotalSeconds;
            Require(Math.Abs(first) < 0.001,
                "AT-30 initial POST must be sent immediately");
            Require(second >= 60 - 0.001 && third - second >= 60 - 0.001,
                "AT-30 controlled retries must be at least 60s apart");
            Require(third < 180,
                "AT-30 second retry must fit into the 180s post deadline");
            Require(outcome.Complete && outcome.KktStates[kkt.Serial] == ReadyText &&
                outcome.FailedSerials.Count == 0,
                "AT-30 LM ready after controlled retry must finish ready");
            RequireEveryInitPrecededByRead(f, kkt.Serial, "AT-30");
            int firstInit = f.Timeline.IndexOf("INIT:" + kkt.Serial);
            int secondInit = f.Timeline.LastIndexOf("INIT:" + kkt.Serial);
            Require(firstInit >= 0 && secondInit > firstInit &&
                HasTimelineBetween(f.Timeline, firstInit, secondInit, "INFO:" + kkt.Serial) &&
                HasTimelineBetween(f.Timeline, firstInit, secondInit, "PROOF:" + kkt.Serial) &&
                HasTimelineBetween(f.Timeline, firstInit, secondInit, "DIRECT:" + target + ":" + kkt.Serial),
                "AT-30 controlled retry must be preceded by fresh KKT, controller and LM checks");
            Require(f.Target(target).Observations.FindAll(delegate(string value)
                { return value == "not_configured"; }).Count >= 2,
                "AT-30 controlled retry requires at least two direct not_configured reads");
            EmitMetrics("AT-30 controlled retries after 60s", f);
        }
    }

    private static void RunAt31()
    {
        using (Fixture f = new Fixture())
        {
            string target = "127.0.0.1:17995";
            KktSpec kkt = f.AddKkt("00105700000001", "1234567894", 1, target);
            TargetModel model = f.Target(target);
            model.State = "not_configured";
            model.Inn = kkt.Inn;
            f.OnInitialize = delegate(KktSpec spec)
            {
                model.Inn = spec.Inn;
                model.State = "not_configured";
                return Success("{}");
            };
            FullAutomaticLocalSetupOutcome outcome = f.Run(new[] { kkt });
            Require(f.Api.InitCalls == 3 && f.Api.PostCalls == 3,
                "AT-31 total controlled retries must be limited to two (three POSTs)");
            List<InitEvent> posts = f.Api.PostEventsFor(kkt.Serial);
            Require(posts.Count == 3, "AT-31 three POST events must be recorded");
            for (int index = 0; index < posts.Count; index++)
                Require((posts[index].At - f.WaitOrigin).TotalSeconds < 180 - 0.001,
                    "AT-31 no POST may be sent on or after the 180s post deadline");
            Require(!outcome.Complete && outcome.FailedSerials.Contains(kkt.Serial) &&
                outcome.KktStates[kkt.Serial] != ReadyText &&
                outcome.KktStates[kkt.Serial] != PendingText &&
                outcome.KktStates[kkt.Serial] != StartedText,
                "AT-31 sustained not_configured after retry limit must stay incomplete");
            double totalDelay = 0;
            for (int index = 0; index < f.Clock.Delays.Count; index++)
                totalDelay += f.Clock.Delays[index].TotalSeconds;
            Require(Math.Abs(totalDelay - 180) < 0.001,
                "AT-31 repeated requests must not extend the 180s post deadline");
            Require(Math.Abs((f.Clock.Now - f.WaitOrigin).TotalSeconds - 180) < 0.001,
                "AT-31 post deadline must end at 180s from first accepted POST");
            EmitMetrics("AT-31 controlled retries cap and 180s deadline", f);
        }
    }

    private static void RunAt32()
    {
        using (Fixture f = new Fixture())
        {
            string target = "127.0.0.1:17995";
            KktSpec first = f.AddKkt("00105700000001", "1234567894", 1, target);
            KktSpec second = f.AddKkt("00105700000002", "1234567894", 2, target);
            TargetModel model = f.Target(target);
            model.State = "not_configured";
            model.Inn = first.Inn;
            int attempts = 0;
            f.OnInitialize = delegate(KktSpec spec)
            {
                attempts++;
                model.Inn = spec.Inn;
                if (attempts == 1)
                {
                    model.State = "not_configured";
                    return Success("{}");
                }
                if (attempts == 2)
                {
                    model.State = "initialization";
                    return Success("{}");
                }
                throw new InvalidOperationException("AT-32 shared LM duplicate POST after one retry");
            };
            FullAutomaticLocalSetupOutcome outcome = f.Run(new[] { first, second });
            Require(f.Api.InitCalls == 2 && f.Api.PostCalls == 2 &&
                f.Api.InitCallsByTarget[target] == 2 && f.Api.InitEvents.Count == 2,
                "AT-32 shared LM one INN pending after one retry must use exactly 2 POST total");
            double firstPost = (f.Api.InitEvents[0].At - f.WaitOrigin).TotalSeconds;
            double retryPost = (f.Api.InitEvents[1].At - f.WaitOrigin).TotalSeconds;
            Require(Math.Abs(firstPost) < 0.001 && retryPost >= 60 - 0.001 && retryPost < 180,
                "AT-32 shared LM controlled retry must be at least 60s after first POST");
            Require(outcome.Complete && outcome.FailedSerials.Count == 0,
                "AT-32 shared LM pending after one retry must complete successfully");
            Require(outcome.KktStates[first.Serial] == StartedText &&
                outcome.KktStates[second.Serial] == StartedText,
                "AT-32 both KKT of shared LM must show initialization started, not ready");
            Require(outcome.KktStates[first.Serial] != ReadyText &&
                outcome.KktStates[second.Serial] != ReadyText,
                "AT-32 shared LM pending must not be reported ready");
            Require(outcome.EsmLocalModulePendingCount == 2,
                "AT-32 both KKT of shared LM must be counted pending");
            double totalDelay = 0;
            for (int index = 0; index < f.Clock.Delays.Count; index++)
                totalDelay += f.Clock.Delays[index].TotalSeconds;
            Require(Math.Abs(totalDelay - 60) < 0.001,
                "AT-32 shared LM pending after one retry must stop polling at 60s");
            EmitMetrics("AT-32 shared LM one INN pending after one retry 2 POST", f);
        }
        using (Fixture f = new Fixture())
        {
            string target = "127.0.0.1:17995";
            KktSpec first = f.AddKkt("00105700000001", "1234567894", 1, target);
            KktSpec second = f.AddKkt("00105700000002", "1234567894", 2, target);
            TargetModel model = f.Target(target);
            model.State = "not_configured";
            model.Inn = first.Inn;
            f.OnInitialize = delegate(KktSpec spec)
            {
                model.Inn = spec.Inn;
                model.State = "not_configured";
                return Success("{}");
            };
            FullAutomaticLocalSetupOutcome outcome = f.Run(new[] { first, second });
            Require(f.Api.InitCalls == 3 && f.Api.PostCalls == 3 &&
                f.Api.InitCallsByTarget[target] == 3 && f.Api.InitEvents.Count == 3,
                "AT-32 shared LM persistent not_configured must use exactly 3 POST total");
            for (int index = 0; index < f.Api.InitEvents.Count; index++)
                Require((f.Api.InitEvents[index].At - f.WaitOrigin).TotalSeconds < 180 - 0.001,
                    "AT-32 shared LM retries must fit the single 180s window");
            Require(f.Api.InitEvents[1].At - f.Api.InitEvents[0].At >= TimeSpan.FromSeconds(60) - TimeSpan.FromMilliseconds(1) &&
                f.Api.InitEvents[2].At - f.Api.InitEvents[1].At >= TimeSpan.FromSeconds(60) - TimeSpan.FromMilliseconds(1),
                "AT-32 shared LM retries must be at least 60s apart");
            Require(!outcome.Complete && outcome.FailedSerials.Contains(first.Serial) &&
                outcome.FailedSerials.Contains(second.Serial),
                "AT-32 shared LM sustained not_configured must fail both KKT at deadline");
            Require(outcome.KktStates[first.Serial] != ReadyText &&
                outcome.KktStates[second.Serial] != ReadyText &&
                outcome.KktStates[first.Serial] != PendingText &&
                outcome.KktStates[second.Serial] != PendingText &&
                outcome.KktStates[first.Serial] != StartedText &&
                outcome.KktStates[second.Serial] != StartedText,
                "AT-32 shared LM must not report ready or pending");
            double totalDelay = 0;
            for (int index = 0; index < f.Clock.Delays.Count; index++)
                totalDelay += f.Clock.Delays[index].TotalSeconds;
            Require(Math.Abs(totalDelay - 180) < 0.001,
                "AT-32 shared LM wait must remain one shared 180s budget");
            EmitMetrics("AT-32 shared LM one INN persistent not_configured 3 POST", f);
        }
        using (Fixture f = new Fixture())
        {
            string target = "127.0.0.1:17995";
            KktSpec first = f.AddKkt("00105700000001", "1234567894", 1, target);
            KktSpec second = f.AddKkt("00105700000002", "1234567894", 2, target);
            TargetModel model = f.Target(target);
            model.State = "not_configured";
            model.Inn = first.Inn;
            int attempts = 0;
            f.OnInitialize = delegate(KktSpec spec)
            {
                attempts++;
                model.Inn = spec.Inn;
                model.State = "not_configured";
                if (attempts == 2)
                {
                    return new ApiResponse
                    {
                        IsSuccess = false,
                        IsConnectionFailure = true,
                        StatusCode = 0,
                        DecodedMessage = "shared LM controlled retry response lost after send"
                    };
                }
                if (attempts > 2)
                    throw new InvalidOperationException("AT-32 shared LM lost retry response must not send a third POST");
                return Success("{}");
            };
            FullAutomaticLocalSetupOutcome outcome = f.Run(new[] { first, second });
            Require(f.Api.InitCalls == 2 && f.Api.PostCalls == 2 &&
                f.Api.InitEvents.Count == 2,
                "AT-32 shared LM lost retry response must not trigger a third POST via another KKT");
            Require(!outcome.Complete && outcome.FailedSerials.Contains(first.Serial) &&
                outcome.FailedSerials.Contains(second.Serial),
                "AT-32 shared LM lost retry response must fail both KKT");
            Require(outcome.KktStates[first.Serial] != ReadyText &&
                outcome.KktStates[second.Serial] != ReadyText &&
                outcome.KktStates[first.Serial] != PendingText &&
                outcome.KktStates[second.Serial] != PendingText &&
                outcome.KktStates[first.Serial] != StartedText &&
                outcome.KktStates[second.Serial] != StartedText,
                "AT-32 shared LM lost retry response must not report ready or pending");
            EmitMetrics("AT-32 shared LM one INN lost retry response no third POST", f);
        }
    }

    private static void RunAt33()
    {
        using (Fixture f = new Fixture())
        {
            string target = "127.0.0.1:17995";
            KktSpec kkt = f.AddKkt("00105700000001", "1234567894", 1, target);
            TargetModel model = f.Target(target);
            model.State = "not_configured";
            model.Inn = kkt.Inn;
            int attempts = 0;
            f.OnInitialize = delegate(KktSpec spec)
            {
                attempts++;
                model.Inn = spec.Inn;
                model.State = "not_configured";
                if (attempts == 2)
                {
                    return new ApiResponse
                    {
                        IsSuccess = false,
                        IsConnectionFailure = true,
                        StatusCode = 0,
                        DecodedMessage = "controlled retry response lost after send"
                    };
                }
                return Success("{}");
            };
            FullAutomaticLocalSetupOutcome outcome = f.Run(new[] { kkt });
            Require(f.Api.InitCalls == 2 && f.Api.PostCalls == 2,
                "AT-33 lost controlled retry response must not trigger a blind third POST");
            Require(!outcome.Complete && outcome.FailedSerials.Contains(kkt.Serial) &&
                outcome.KktStates[kkt.Serial] != ReadyText &&
                outcome.KktStates[kkt.Serial] != PendingText,
                "AT-33 lost controlled retry response must stay failed without readiness");
            EmitMetrics("AT-33 lost controlled retry response", f);
        }
        using (Fixture f = new Fixture())
        {
            string target = "127.0.0.1:17995";
            KktSpec kkt = f.AddKkt("00105700000001", "1234567894", 1, target);
            TargetModel model = f.Target(target);
            model.State = "not_configured";
            model.Inn = kkt.Inn;
            bool changed = false;
            f.OnInitialize = delegate(KktSpec spec)
            {
                model.Inn = spec.Inn;
                model.State = "not_configured";
                return Success("{}");
            };
            f.DirectReadHook = delegate(KktSpec spec, int readNumber)
            {
                if (!changed && (f.Clock.Now - f.WaitOrigin).TotalSeconds >= 60 - 0.001)
                {
                    changed = true;
                    model.Inn = "7701234560";
                }
            };
            FullAutomaticLocalSetupOutcome outcome = f.Run(new[] { kkt });
            Require(changed, "AT-33 direct INN change before retry must be observed");
            Require(f.Api.InitCalls == 1 && f.Api.PostCalls == 1,
                "AT-33 foreign INN on fresh retry check must block controlled retry POST");
            Require(!outcome.Complete && outcome.FailedSerials.Contains(kkt.Serial) &&
                outcome.KktStates[kkt.Serial] != ReadyText,
                "AT-33 foreign INN before retry must fail without readiness");
            EmitMetrics("AT-33 controlled retry blocked by foreign INN", f);
        }
        using (Fixture f = new Fixture())
        {
            string target = "127.0.0.1:17995";
            KktSpec kkt = f.AddKkt("00105700000001", "1234567894", 1, target);
            TargetModel model = f.Target(target);
            model.State = "not_configured";
            model.Inn = kkt.Inn;
            bool changed = false;
            f.OnInitialize = delegate(KktSpec spec)
            {
                model.Inn = spec.Inn;
                model.State = "not_configured";
                return Success("{}");
            };
            f.DirectReadHook = delegate(KktSpec spec, int readNumber)
            {
                if (!changed && (f.Clock.Now - f.WaitOrigin).TotalSeconds >= 55 - 0.001)
                    changed = true;
            };
            f.ProofTargetSelector = delegate(LmGatewayKkt item, int call)
            {
                return changed ? "127.0.0.1:17999" : null;
            };
            FullAutomaticLocalSetupOutcome outcome = f.Run(new[] { kkt });
            Require(changed, "AT-33 route change before retry must be observed");
            Require(f.Api.InitCalls == 1 && f.Api.PostCalls == 1,
                "AT-33 changed controller route on fresh retry check must block retry POST");
            Require(!outcome.Complete && outcome.FailedSerials.Contains(kkt.Serial) &&
                outcome.KktStates[kkt.Serial] != ReadyText,
                "AT-33 changed route before retry must fail without readiness");
            EmitMetrics("AT-33 controlled retry blocked by changed route", f);
        }
        using (Fixture f = new Fixture())
        {
            string target = "127.0.0.1:17995";
            KktSpec kkt = f.AddKkt("00105700000001", "1234567894", 1, target);
            TargetModel model = f.Target(target);
            model.State = "not_configured";
            model.Inn = kkt.Inn;
            int attempts = 0;
            f.OnInitialize = delegate(KktSpec spec)
            {
                attempts++;
                model.Inn = spec.Inn;
                model.State = "not_configured";
                if (attempts == 1) return Success("{}");
                if (attempts == 2)
                {
                    return new ApiResponse
                    {
                        IsSuccess = false,
                        StatusCode = 500,
                        ResponseBody = "{\"error\":{\"code\":2035,\"message\":\"client not initialized\"}}",
                        DecodedMessage = "error 2035"
                    };
                }
                if (attempts == 3) return Success("{}");
                throw new InvalidOperationException("AT-33 controlled retry 2035 bypassed retry limit");
            };
            FullAutomaticLocalSetupOutcome outcome = f.Run(new[] { kkt });
            Require(f.Api.InitCalls == 3 && f.Api.PostCalls == 3,
                "AT-33 controlled retry 2035 must not bypass the 2-retry limit or use 15s loop");
            List<InitEvent> posts = f.Api.PostEventsFor(kkt.Serial);
            Require(posts.Count == 3, "AT-33 controlled retry 2035 must record 3 POST events");
            double second = (posts[1].At - f.WaitOrigin).TotalSeconds;
            double third = (posts[2].At - f.WaitOrigin).TotalSeconds;
            Require(second >= 60 - 0.001 && third - second >= 60 - 0.001,
                "AT-33 controlled retry after 2035 must respect the 60s controlled interval");
            Require(third < 180,
                "AT-33 controlled retry after 2035 must remain inside the 180s post window");
            Require(!outcome.Complete && outcome.FailedSerials.Contains(kkt.Serial) &&
                outcome.KktStates[kkt.Serial] != ReadyText,
                "AT-33 controlled retry 2035 limit must end incomplete without readiness");
            EmitMetrics("AT-33 controlled retry 2035 no limit bypass", f);
        }
    }

    private static void RunAt35()
    {
        const string endpoint = "127.0.0.1:17995";
        const string inn = "1234567894";
        for (int position = 1; position <= 3; position++)
        using (var f = new Fixture())
        {
            var a = f.AddKkt("00105700000001", inn, 1, endpoint);
            var b = f.AddKkt("00105700000002", "7701234560", 2, "127.0.0.1:17997");
            f.ExternalKkt = a;
            f.Target(f.Route(b)).State = "ready";
            f.ProofTargetSelector = (k, n) => k.KktSerial == b.Serial && f.Api.DkktListCalls >= position
                ? endpoint : null;
            var result = f.Run(new[] { b, a });
            Require(f.Api.PostCalls == position - 1 && !result.Complete &&
                result.KktStates[b.Serial] != ReadyText && result.FailedSerials.Contains(b.Serial) &&
                result.EsmVerifiedCount == 0 && result.EsmLines.Count == 2 &&
                !string.Join(" ", result.EsmLines).Contains(ReadyText),
                "AT-35 a route change on connection must invalidate even an earlier completed neighbour");
        }
        foreach (int change in new[] { 2, 3, 5 })
        using (var f = new Fixture())
        {
            var a = f.AddKkt("00105700000001", inn, 1, endpoint);
            var module = f.Target(endpoint);
            f.DirectReadHook = delegate(KktSpec k, int n)
            {
                module.Id = n < change ? "first" : "replacement";
                if (n >= change) module.State = "ready";
            };
            var result = f.Run(new[] { a });
            Require(!result.Complete && result.KktStates[a.Serial] != ReadyText &&
                f.Api.PostCalls == (change == 2 ? 0 : 1), "AT-35 changed inst must invalidate the old observation");
            Require(f.Run(new[] { a }).KktStates[a.Serial] == ReadyText, "AT-35 allow a new read of a replaced LM");
        }
        foreach (string mode in new[] { "resume", "lost", "ready" })
        using (var f = new Fixture())
        using (var stop = new CancellationTokenSource())
        {
            var a = f.AddKkt("00105700000001", inn, 1, endpoint);
            var second = f.AddKkt("00105700000002", inn, 2, "localhost:17995");
            if (mode == "lost") f.OnInitialize = delegate { throw new HttpRequestException("lost"); };
            f.Clock.OnDelay = delegate { stop.Cancel(); };
            try
            {
                f.Run(new[] { a }, new LocalModuleMsiPlan(),
                    new FullAutomaticLocalSetupOutcome { Complete = true }, stop.Token);
            }
            catch (OperationCanceledException) { Require(stop.IsCancellationRequested, "Unexpected cancellation"); }
            Require(f.Api.PostCalls == 1, "AT-35 first operation must reach the transport");
            f.Clock.OnDelay = null;
            f.Clock.Now = f.Clock.Now.AddSeconds(5);
            if (mode == "ready") f.Target(endpoint).State = "ready";
            var result = f.Run(new[] { second });
            Require(f.Api.PostCalls == (mode == "resume" ? 3 : 1), "AT-35 resume duplicated an earlier request");
            if (mode == "resume")
                Require(f.Api.InitEvents[1].At == f.Clock.Start.AddSeconds(60) &&
                    f.Api.InitEvents[2].At == f.Clock.Start.AddSeconds(120) && f.Clock.Now == f.Clock.Start.AddSeconds(180),
                    "AT-35 resuming must not restart any timer");
            Require(result.Complete == (mode == "ready"), "AT-35 only fresh ready observation completes the run");
        }
    }

    private static void RunAt34()
    {
        using (Fixture f = new Fixture())
        {
            string target = "127.0.0.1:17997";
            KktSpec kkt = f.AddKkt("00105700000001", "1234567894", 1, target);
            kkt.EsmInfoPort = 5995;
            f.ExternalKkt = kkt;
            TargetModel model = f.Target(target);
            model.State = "not_configured";
            model.EsmState = "initialization";
            f.OnInitialize = delegate(KktSpec spec)
            {
                Require(f.Route(spec) == target,
                    "AT-34 initialization must target direct LM 6995, not ESM-reported 5995");
                model.State = "initialization";
                model.Inn = spec.Inn;
                return Success("{}");
            };
            FullAutomaticLocalSetupOutcome outcome = f.Run(new[] { kkt });
            Require(f.Api.InitCalls == 1 && f.Api.PostCalls == 1 &&
                f.Api.InitCallsByTarget[target] == 1 && f.Api.DkktListCalls >= 1 &&
                f.Api.PostCallsBySerial[kkt.Serial] == 1,
                "AT-34 initialization must send exactly one POST to the verified LM 6995");
            if (!_json)
                Console.WriteLine("AT-34 loopback: dkktList=" + f.Api.DkktListCalls + " post=" +
                    f.Api.PostCallsBySerial[kkt.Serial] + " init=" + f.Api.InitCallsByTarget[target]);
            Require(outcome.Complete && outcome.FailedSerials.Count == 0,
                "AT-34 confirmed initialization with ESM 5995 must complete successfully");
            Require(outcome.KktStates[kkt.Serial] == StartedText,
                "AT-34 confirmed initialization must show initialization started");
            Require(outcome.KktStates[kkt.Serial] != ReadyText,
                "AT-34 initialization started must never be reported ready");
            Require(outcome.EsmLocalModulePendingCount == 1,
                "AT-34 initialization started must increment pending counter");
            Require(f.Clock.Delays.Count == 0,
                "AT-34 immediate initialization observation must not enter wait loop");
            EmitMetrics("AT-34 initialization started ESM 5995 direct 6995", f);
        }
        using (Fixture f = new Fixture())
        {
            string target = "127.0.0.1:17997";
            KktSpec kkt = f.AddKkt("00105700000001", "1234567894", 1, target);
            kkt.EsmInfoPort = 5995;
            TargetModel model = f.Target(target);
            model.State = "not_configured";
            f.OnInitialize = delegate(KktSpec spec)
            {
                model.State = "initialization";
                model.Inn = "7701234560";
                return Success("{}");
            };
            FullAutomaticLocalSetupOutcome outcome = f.Run(new[] { kkt });
            Require(f.Api.InitCalls == 1 && f.Api.PostCalls == 1,
                "AT-34 foreign direct INN after POST must still be observed once");
            Require(!outcome.Complete && outcome.FailedSerials.Contains(kkt.Serial) &&
                outcome.KktStates[kkt.Serial] != ReadyText &&
                outcome.KktStates[kkt.Serial] != StartedText,
                "AT-34 foreign INN in initialization state must block readiness and pending");
            EmitMetrics("AT-34 foreign direct INN blocks initialization started", f);
        }
        LmGatewayKkt targetKkt = new LmGatewayKkt { KktSerial = "00105700000001", KktInn = "1234567894" };
        LmCatalogEntry foreignNotConfigured = new LmCatalogEntry
        {
            Endpoint = "127.0.0.1:17997",
            IsAvailable = true,
            ApiState = "not_configured",
            Inn = "7701234560"
        };
        bool rejected = false;
        try { LmGatewayPage.RequireGuidedTarget(targetKkt, foreignNotConfigured, null); }
        catch (InvalidDataException) { rejected = true; }
        Require(rejected, "AT-34 not_configured with foreign INN must prohibit initialization");
        LmCatalogEntry initializationWithoutInn = new LmCatalogEntry
        {
            Endpoint = "127.0.0.1:17997",
            IsAvailable = true,
            ApiState = "initialization",
            Inn = null,
            InventoryInn = targetKkt.KktInn
        };
        rejected = false;
        try { LmGatewayPage.RequireGuidedTarget(targetKkt, initializationWithoutInn, null); }
        catch (InvalidDataException) { rejected = true; }
        Require(rejected,
            "AT-34 initialization without direct INN confirmation must not be confirmed from inventory");
    }

    private static bool HasTimelineBetween(List<string> timeline, int startExclusive,
        int endExclusive, string item)
    {
        for (int index = startExclusive + 1; index < endExclusive; index++)
            if (timeline[index] == item) return true;
        return false;
    }

    private static void RequireEveryInitPrecededByRead(Fixture f, string serial, string name)
    {
        int lastInit = -1;
        bool sawReadSinceInit = true;
        for (int index = 0; index < f.Timeline.Count; index++)
        {
            string item = f.Timeline[index];
            if (item.StartsWith("INIT:", StringComparison.Ordinal))
            {
                if (lastInit >= 0 && !sawReadSinceInit)
                    throw new Exception(name + ": retry INIT without an intervening check");
                lastInit = index;
                sawReadSinceInit = false;
            }
            else if (lastInit >= 0 &&
                (item.StartsWith("INFO:", StringComparison.Ordinal) ||
                 item.StartsWith("DIRECT:", StringComparison.Ordinal) ||
                 item.StartsWith("PROOF:", StringComparison.Ordinal)))
            {
                sawReadSinceInit = true;
            }
        }
    }

    private static void EmitMetrics(string name, Fixture f)
    {
        double elapsed = (f.Clock.Now - f.Clock.Start).TotalSeconds;
        double runElapsed = (f.Clock.Now - f.WaitOrigin).TotalSeconds;
        StringBuilder delays = new StringBuilder();
        for (int index = 0; index < f.Clock.Delays.Count; index++)
        {
            if (index > 0) delays.Append(',');
            delays.Append(f.Clock.Delays[index].TotalSeconds.ToString("0.###", CultureInfo.InvariantCulture));
        }
        if (_json)
        {
            List<string> initKeys = new List<string>(f.Api.InitCallsByTarget.Keys);
            initKeys.Sort(StringComparer.Ordinal);
            StringBuilder initBy = new StringBuilder();
            for (int index = 0; index < initKeys.Count; index++)
            {
                if (index > 0) initBy.Append(',');
                initBy.Append('"').Append(Escape(initKeys[index])).Append("\":")
                    .Append(f.Api.InitCallsByTarget[initKeys[index]].ToString(CultureInfo.InvariantCulture));
            }
            StringBuilder initEvents = new StringBuilder();
            for (int index = 0; index < f.Api.InitEvents.Count; index++)
            {
                InitEvent initEvent = f.Api.InitEvents[index];
                if (index > 0) initEvents.Append(',');
                initEvents.Append("{\"serial\":\"").Append(Escape(initEvent.Serial))
                    .Append("\",\"target\":\"").Append(Escape(initEvent.Target))
                    .Append("\",\"seconds\":")
                    .Append((initEvent.At - f.WaitOrigin).TotalSeconds.ToString("0.###", CultureInfo.InvariantCulture))
                    .Append('}');
            }
            List<string> targetKeys = new List<string>(f.Targets.Keys);
            targetKeys.Sort(StringComparer.Ordinal);
            StringBuilder targets = new StringBuilder();
            for (int index = 0; index < targetKeys.Count; index++)
            {
                TargetModel model = f.Targets[targetKeys[index]];
                if (index > 0) targets.Append(',');
                targets.Append('"').Append(Escape(targetKeys[index])).Append("\":{");
                targets.Append("\"state\":\"").Append(Escape(model.State ?? string.Empty)).Append("\",");
                targets.Append("\"observedState\":");
                if (model.LastObservedState == null) targets.Append("null");
                else targets.Append('"').Append(Escape(model.LastObservedState)).Append('"');
                targets.Append(",\"esmStatus\":");
                if (model.LastEsmStatus == null) targets.Append("null");
                else targets.Append('"').Append(Escape(model.LastEsmStatus)).Append('"');
                targets.Append(",\"inn\":");
                if (string.IsNullOrEmpty(model.Inn)) targets.Append("null");
                else targets.Append('"').Append(Escape(model.Inn)).Append('"');
                targets.Append(",\"directReads\":").Append(model.Reads.ToString(CultureInfo.InvariantCulture));
                targets.Append(",\"esmReads\":").Append(model.EsmReads.ToString(CultureInfo.InvariantCulture));
                targets.Append(",\"firstCheckSeconds\":");
                if (model.FirstCheckAt.HasValue)
                    targets.Append((model.FirstCheckAt.Value - f.Clock.Start).TotalSeconds.ToString("0.###", CultureInfo.InvariantCulture));
                else targets.Append("null");
                targets.Append(",\"lastReadStartedSeconds\":");
                if (model.Reads > 0)
                    targets.Append((model.LastReadStartedAt - f.WaitOrigin).TotalSeconds.ToString("0.###", CultureInfo.InvariantCulture));
                else targets.Append("null");
                targets.Append(",\"lastReadSeconds\":");
                if (model.Reads > 0)
                    targets.Append((model.LastReadAt - f.Clock.Start).TotalSeconds.ToString("0.###", CultureInfo.InvariantCulture));
                else targets.Append("null");
                targets.Append(",\"observedStates\":[");
                string previous = null;
                bool first = true;
                for (int stateIndex = 0; stateIndex < model.Observations.Count; stateIndex++)
                {
                    string observation = model.Observations[stateIndex];
                    if (observation == previous) continue;
                    if (!first) targets.Append(',');
                    targets.Append('"').Append(Escape(observation)).Append('"');
                    previous = observation;
                    first = false;
                }
                targets.Append("]}");
            }
            StringBuilder readCancellations = new StringBuilder();
            for (int index = 0; index < f.ReadCancellations.Count; index++)
            {
                ReadCancellationEvent item = f.ReadCancellations[index];
                if (index > 0) readCancellations.Append(',');
                readCancellations.Append("{\"target\":\"").Append(Escape(item.Target))
                    .Append("\",\"read\":").Append(item.Read.ToString(CultureInfo.InvariantCulture))
                    .Append(",\"seconds\":").Append(item.Seconds.ToString("0.###", CultureInfo.InvariantCulture))
                    .Append(",\"wallSeconds\":").Append(item.WallSeconds.ToString("0.###", CultureInfo.InvariantCulture))
                    .Append('}');
            }
            StringBuilder initCancellations = new StringBuilder();
            for (int index = 0; index < f.InitCancellations.Count; index++)
            {
                InitCancellationEvent item = f.InitCancellations[index];
                if (index > 0) initCancellations.Append(',');
                initCancellations.Append("{\"serial\":\"").Append(Escape(item.Serial))
                    .Append("\",\"target\":\"").Append(Escape(item.Target))
                    .Append("\",\"seconds\":").Append(item.Seconds.ToString("0.###", CultureInfo.InvariantCulture))
                    .Append('}');
            }
            StringBuilder kktStates = new StringBuilder();
            if (f.LastOutcome != null && f.LastOutcome.KktStates != null)
            {
                List<string> serialKeys = new List<string>(f.LastOutcome.KktStates.Keys);
                serialKeys.Sort(StringComparer.Ordinal);
                for (int index = 0; index < serialKeys.Count; index++)
                {
                    if (index > 0) kktStates.Append(',');
                    kktStates.Append('"').Append(Escape(serialKeys[index])).Append("\":\"")
                        .Append(Escape(f.LastOutcome.KktStates[serialKeys[index]] ?? string.Empty)).Append('"');
                }
            }
            List<KktSpec> kktSpecs = new List<KktSpec>(f.Kkts);
            kktSpecs.Sort(delegate(KktSpec left, KktSpec right)
            {
                return string.CompareOrdinal(left.Serial, right.Serial);
            });
            StringBuilder postsByKkt = new StringBuilder();
            for (int index = 0; index < kktSpecs.Count; index++)
            {
                if (index > 0) postsByKkt.Append(',');
                string serial = kktSpecs[index].Serial;
                postsByKkt.Append('"').Append(Escape(serial)).Append("\":{\"count\":")
                    .Append(f.Api.PostCallsFor(serial).ToString(CultureInfo.InvariantCulture))
                    .Append(",\"methodCalls\":")
                    .Append(f.Api.InitCallsFor(serial).ToString(CultureInfo.InvariantCulture))
                    .Append(",\"events\":[");
                List<InitEvent> kktPosts = f.Api.PostEventsFor(serial);
                for (int eventIndex = 0; eventIndex < kktPosts.Count; eventIndex++)
                {
                    if (eventIndex > 0) postsByKkt.Append(',');
                    InitEvent kktPost = kktPosts[eventIndex];
                    postsByKkt.Append("{\"target\":\"").Append(Escape(kktPost.Target))
                        .Append("\",\"seconds\":")
                        .Append((kktPost.At - f.WaitOrigin).TotalSeconds.ToString("0.###", CultureInfo.InvariantCulture))
                        .Append('}');
                }
                postsByKkt.Append("]}");
            }
            Console.WriteLine("{\"check\":\"" + Escape(name) + "\",\"status\":\"PASS\"," +
                "\"initRequests\":" + f.Api.PostCalls.ToString(CultureInfo.InvariantCulture) + "," +
                "\"postRequests\":" + f.Api.PostCalls.ToString(CultureInfo.InvariantCulture) + "," +
                "\"initMethodCalls\":" + f.Api.InitCalls.ToString(CultureInfo.InvariantCulture) + "," +
                "\"esmReads\":" + f.Api.InfoCalls.ToString(CultureInfo.InvariantCulture) + "," +
                "\"directReads\":" + f.DirectReads.ToString(CultureInfo.InvariantCulture) + "," +
                "\"instanceCalls\":" + f.Api.InstanceCalls.ToString(CultureInfo.InvariantCulture) + "," +
                "\"outcomeComplete\":" + (f.LastOutcome != null && f.LastOutcome.Complete ? "true" : "false") + "," +
                "\"initRequestsByTarget\":{" + initBy.ToString() + "}," +
                "\"postsByKkt\":{" + postsByKkt.ToString() + "}," +
                "\"initEvents\":[" + initEvents.ToString() + "]," +
                "\"initCancellations\":[" + initCancellations.ToString() + "]," +
                "\"readCancellations\":[" + readCancellations.ToString() + "]," +
                "\"kktStates\":{" + kktStates.ToString() + "}," +
                "\"targets\":{" + targets.ToString() + "}," +
                "\"virtualElapsedSeconds\":" + elapsed.ToString("0.###", CultureInfo.InvariantCulture) + "," +
                "\"runElapsedSeconds\":" + runElapsed.ToString("0.###", CultureInfo.InvariantCulture) + "," +
                "\"wallElapsedSeconds\":" + f.LastWallSeconds.ToString("0.###", CultureInfo.InvariantCulture) + "," +
                "\"delaySeconds\":\"" + Escape(delays.ToString()) + "\"}");
        }
        else
        {
            Console.WriteLine("  " + name + ": initRequests=" + f.Api.PostCalls.ToString(CultureInfo.InvariantCulture) +
                " postRequests=" + f.Api.PostCalls.ToString(CultureInfo.InvariantCulture) +
                " initMethodCalls=" + f.Api.InitCalls.ToString(CultureInfo.InvariantCulture) +
                " esmReads=" + f.Api.InfoCalls.ToString(CultureInfo.InvariantCulture) +
                " directReads=" + f.DirectReads.ToString(CultureInfo.InvariantCulture) +
                " virtualElapsedSeconds=" + elapsed.ToString("0.###", CultureInfo.InvariantCulture) +
                " runElapsedSeconds=" + runElapsed.ToString("0.###", CultureInfo.InvariantCulture) +
                " wallElapsedSeconds=" + f.LastWallSeconds.ToString("0.###", CultureInfo.InvariantCulture) +
                " delaySeconds=" + delays.ToString());
        }
    }

    private static string Escape(string text)
    {
        return (text ?? string.Empty).Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\r", "\\r").Replace("\n", "\\n");
    }

    private static int PortOfEndpoint(string endpoint)
    {
        int separator = (endpoint ?? string.Empty).LastIndexOf(':');
        return int.Parse(endpoint.Substring(separator + 1), CultureInfo.InvariantCulture);
    }

    private static Func<HttpRequestMessage, string, HttpResponseMessage> HttpJson(
        HttpStatusCode status, string body)
    {
        return delegate(HttpRequestMessage request, string requestBody)
        {
            HttpResponseMessage response = new HttpResponseMessage(status);
            response.Content = new StringContent(body ?? string.Empty, Encoding.UTF8, "application/json");
            return response;
        };
    }

    private static void EmitClientMetrics(string name, double wallSeconds,
        params StubHttpMessageHandler[] handlers)
    {
        int posts = 0;
        int gets = 0;
        SortedDictionary<string, List<StubHttpRequest>> byKkt =
            new SortedDictionary<string, List<StubHttpRequest>>(StringComparer.Ordinal);
        for (int handlerIndex = 0; handlerIndex < handlers.Length; handlerIndex++)
        {
            StubHttpMessageHandler handler = handlers[handlerIndex];
            for (int index = 0; index < handler.Requests.Count; index++)
            {
                StubHttpRequest request = handler.Requests[index];
                if (request.Method == "POST")
                {
                    posts++;
                    string id = KktIdFromPostUrl(request.Url);
                    List<StubHttpRequest> list;
                    if (!byKkt.TryGetValue(id, out list))
                    {
                        list = new List<StubHttpRequest>();
                        byKkt.Add(id, list);
                    }
                    list.Add(request);
                }
                else if (request.Method == "GET")
                {
                    gets++;
                }
            }
        }
        if (_json)
        {
            StringBuilder postsByKkt = new StringBuilder();
            bool firstKkt = true;
            foreach (KeyValuePair<string, List<StubHttpRequest>> pair in byKkt)
            {
                if (!firstKkt) postsByKkt.Append(',');
                firstKkt = false;
                postsByKkt.Append('"').Append(Escape(pair.Key)).Append("\":{\"count\":")
                    .Append(pair.Value.Count.ToString(CultureInfo.InvariantCulture))
                    .Append(",\"events\":[");
                for (int index = 0; index < pair.Value.Count; index++)
                {
                    if (index > 0) postsByKkt.Append(',');
                    StubHttpRequest request = pair.Value[index];
                    postsByKkt.Append("{\"target\":\"").Append(Escape(request.Url))
                        .Append("\",\"seconds\":")
                        .Append(request.Seconds.ToString("0.###", CultureInfo.InvariantCulture))
                        .Append('}');
                }
                postsByKkt.Append("]}");
            }
            Console.WriteLine("{\"check\":\"" + Escape(name) + "\",\"status\":\"PASS\"," +
                "\"postRequests\":" + posts.ToString(CultureInfo.InvariantCulture) + "," +
                "\"getRequests\":" + gets.ToString(CultureInfo.InvariantCulture) + "," +
                "\"postsByKkt\":{" + postsByKkt.ToString() + "}," +
                "\"wallElapsedSeconds\":" + wallSeconds.ToString("0.###", CultureInfo.InvariantCulture) + "}");
        }
        else
        {
            Console.WriteLine("  " + name + ": postRequests=" + posts.ToString(CultureInfo.InvariantCulture) +
                " getRequests=" + gets.ToString(CultureInfo.InvariantCulture) +
                " wallElapsedSeconds=" + wallSeconds.ToString("0.###", CultureInfo.InvariantCulture));
        }
    }

    private static string KktIdFromPostUrl(string url)
    {
        string value = url ?? string.Empty;
        const string marker = "/init/";
        int index = value.LastIndexOf(marker, StringComparison.OrdinalIgnoreCase);
        if (index < 0) return value;
        return Uri.UnescapeDataString(value.Substring(index + marker.Length).Trim('/'));
    }

    private static ApiResponse Success(string body)
    {
        return new ApiResponse { IsSuccess = true, StatusCode = 200, ResponseBody = body };
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private static string ReadyText { get { return "\u041b\u041c \u0433\u043e\u0442\u043e\u0432"; } }
    private static string PendingText { get { return "\u0418\u0434\u0451\u0442 \u0438\u043d\u0438\u0446\u0438\u0430\u043b\u0438\u0437\u0430\u0446\u0438\u044f"; } }
    private static string StartedText { get { return "\u0418\u043d\u0438\u0446\u0438\u0430\u043b\u0438\u0437\u0430\u0446\u0438\u044f \u043d\u0430\u0447\u0430\u043b\u0430\u0441\u044c"; } }

    private sealed class StubHttpRequest
    {
        internal string Method;
        internal string Url;
        internal string Body;
        internal double Seconds;
    }

    private sealed class StubHttpMessageHandler : HttpMessageHandler
    {
        private readonly Queue<Func<HttpRequestMessage, string, HttpResponseMessage>> _responses =
            new Queue<Func<HttpRequestMessage, string, HttpResponseMessage>>();
        private readonly System.Diagnostics.Stopwatch _clock;
        internal readonly List<StubHttpRequest> Requests = new List<StubHttpRequest>();

        internal StubHttpMessageHandler(System.Diagnostics.Stopwatch clock)
        {
            _clock = clock;
        }

        internal int Posts
        {
            get
            {
                int count = 0;
                for (int index = 0; index < Requests.Count; index++)
                    if (Requests[index].Method == "POST") count++;
                return count;
            }
        }

        internal void Enqueue(Func<HttpRequestMessage, string, HttpResponseMessage> response)
        {
            _responses.Enqueue(response);
        }

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken)
        {
            try
            {
                string body = request.Content == null
                    ? string.Empty
                    : request.Content.ReadAsStringAsync().Result;
                Requests.Add(new StubHttpRequest
                {
                    Method = request.Method.Method,
                    Url = request.RequestUri.OriginalString,
                    Body = body,
                    Seconds = _clock == null ? 0 : _clock.Elapsed.TotalSeconds
                });
                if (_responses.Count == 0)
                    throw new InvalidOperationException("No scripted HTTP response for " +
                        request.Method.Method + " " + request.RequestUri);
                Func<HttpRequestMessage, string, HttpResponseMessage> next = _responses.Dequeue();
                return Task.FromResult(next(request, body));
            }
            catch (Exception ex)
            {
                TaskCompletionSource<HttpResponseMessage> failed =
                    new TaskCompletionSource<HttpResponseMessage>();
                failed.SetException(ex);
                return failed.Task;
            }
        }
    }

    private sealed class FakeClock
    {
        internal readonly DateTime Start = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        internal DateTime Now;
        internal readonly List<TimeSpan> Delays = new List<TimeSpan>();
        internal Action<TimeSpan, CancellationToken> OnDelay;

        internal FakeClock()
        {
            Now = Start;
        }

        internal Task Delay(TimeSpan delay, CancellationToken cancellation)
        {
            Delays.Add(delay);
            cancellation.ThrowIfCancellationRequested();
            if (OnDelay != null) OnDelay(delay, cancellation);
            cancellation.ThrowIfCancellationRequested();
            Now = Now.Add(delay);
            return Task.FromResult(0);
        }
    }

    private sealed class TargetModel
    {
        internal string Id;
        internal string Endpoint;
        internal string State = "not_configured";
        internal string Inn;
        internal string EsmState;
        internal string LastEsmStatus;
        internal string LastObservedState;
        internal readonly List<string> Observations = new List<string>();
        internal Func<TargetModel, KktSpec, TimeSpan, int, string> StateSelector;
        internal DateTime? FirstCheckAt;
        internal DateTime LastReadStartedAt;
        internal DateTime LastReadAt;
        internal int Reads;
        internal int EsmReads;
    }

    private sealed class ReadCancellationEvent
    {
        internal string Target;
        internal int Read;
        internal double Seconds;
        internal double WallSeconds;
    }

    private sealed class InitCancellationEvent
    {
        internal string Serial;
        internal string Target;
        internal double Seconds;
    }

    private sealed class KktSpec
    {
        internal LmGatewayKkt Kkt;
        internal string Serial;
        internal string Inn;
        internal string FnSerial = "7300000000000001";
        internal string Port;
        internal string SoftPort;
        internal string DkktPort = "4042";
        internal int? EsmInfoPort;
    }

    private sealed class Fixture : IDisposable
    {
        internal readonly FakeClock Clock = new FakeClock();
        internal readonly FakeApi Api;
        internal readonly Dictionary<string, TargetModel> Targets =
            new Dictionary<string, TargetModel>(StringComparer.Ordinal);
        internal readonly Dictionary<string, string> RouteBySerial =
            new Dictionary<string, string>(StringComparer.Ordinal);
        internal readonly List<string> Timeline = new List<string>();
        internal readonly List<KktSpec> Kkts = new List<KktSpec>();
        internal readonly List<string> Log = new List<string>();
        internal readonly List<ReadCancellationEvent> ReadCancellations = new List<ReadCancellationEvent>();
        internal readonly List<InitCancellationEvent> InitCancellations = new List<InitCancellationEvent>();
        internal KktSpec ExternalKkt;
        internal FullAutomaticLocalSetupOutcome LastOutcome;
        internal DateTime WaitOrigin;
        internal double LastWallSeconds;
        internal Func<KktSpec, ApiResponse> OnInitialize;
        internal Func<KktSpec, ApiResponse, CancellationToken, Task<ApiResponse>> InitializeResponseWait;
        internal Func<KktSpec, ApiResponse, ApiResponse> EsmInfoResponseHook;
        internal Func<LmGatewayKkt, int, string> ProofTargetSelector;
        internal Action<KktSpec, int> DirectReadHook;
        internal Func<KktSpec, string, int, CancellationToken, Task> DirectReadWait;
        internal Func<KktSpec, int, ApiResponse> InstanceResponseHook;
        internal int ProofCalls;
        internal int DirectReads;
        internal readonly Dictionary<string, int> ProofCallsBySerial =
            new Dictionary<string, int>(StringComparer.Ordinal);
        internal readonly Dictionary<string, int> DirectReadsBySerial =
            new Dictionary<string, int>(StringComparer.Ordinal);
        private LmGatewayPage _page;

        internal Fixture()
        {
            Api = new FakeApi(this);
            WaitOrigin = Clock.Start;
        }

        private static string EndpointKey(string endpoint)
        {
            return LmCatalog.Normalize(endpoint ?? string.Empty);
        }

        internal KktSpec AddKkt(string serial, string inn, int ordinal, string target)
        {
            KktSpec spec = new KktSpec();
            spec.Serial = serial;
            spec.Inn = inn;
            spec.Port = (50400 + ordinal).ToString(CultureInfo.InvariantCulture);
            spec.SoftPort = (51400 + ordinal).ToString(CultureInfo.InvariantCulture);
            spec.Kkt = new LmGatewayKkt
            {
                InstanceId = serial,
                KktSerial = serial,
                KktInn = inn,
                FnSerial = spec.FnSerial,
                Port = spec.Port,
                SoftPort = spec.SoftPort,
                DkktPort = spec.DkktPort,
                EsmVersion = "1.7.0.0",
                RegistrationConfirmed = true
            };
            Kkts.Add(spec);
            RouteBySerial[serial] = target;
            string key = EndpointKey(target);
            if (!Targets.ContainsKey(key))
                Targets.Add(key, new TargetModel { Endpoint = key });
            return spec;
        }

        internal TargetModel Target(string endpoint)
        {
            string key = EndpointKey(endpoint);
            TargetModel value;
            if (!Targets.TryGetValue(key, out value))
                throw new InvalidOperationException("Unknown target " + endpoint);
            return value;
        }

        internal string Route(KktSpec spec)
        {
            string value;
            if (!RouteBySerial.TryGetValue(spec.Serial, out value))
                throw new InvalidOperationException("Unknown route for " + spec.Serial);
            return EndpointKey(value);
        }

        internal int ProofCallsFor(string serial)
        {
            int value;
            ProofCallsBySerial.TryGetValue(serial ?? string.Empty, out value);
            return value;
        }

        internal int DirectReadsFor(string serial)
        {
            int value;
            DirectReadsBySerial.TryGetValue(serial ?? string.Empty, out value);
            return value;
        }

        internal LmGatewayPage Page
        {
            get
            {
                if (_page == null)
                {
                    _page = new LmGatewayPage(
                        delegate { return ExternalKkt == null
                            ? "http://esm.invalid:51077"
                            : "http://127.0.0.1:51077"; },
                        Api,
                        delegate(string text) { Log.Add(text); });
                    _page.GuidedProofReader = delegate(
                        LmGatewayKkt kkt, CancellationToken cancellation, bool checkDriver,
                        LmGatewayReadbackObservation identity)
                    {
                        Timeline.Add("PROOF:" + kkt.KktSerial);
                        string target = RouteBySerial[kkt.KktSerial];
                        if (ProofTargetSelector != null)
                        {
                            string changed = ProofTargetSelector(kkt, ProofCalls);
                            if (changed != null) target = changed;
                        }
                        ProofCalls++;
                        int proofCount;
                        ProofCallsBySerial.TryGetValue(kkt.KktSerial ?? string.Empty, out proofCount);
                        ProofCallsBySerial[kkt.KktSerial ?? string.Empty] = proofCount + 1;
                        GuidedControllerProof proof = new GuidedControllerProof();
                        proof.ServiceState = Working;
                        proof.ExpectedController = "controller.invalid:50063";
                        proof.EsmController = "controller.invalid:50063";
                        proof.ControllerTarget = target;
                        proof.Note = "isolated fake";
                        return Task.FromResult(proof);
                    };
                    _page.DirectModuleReader = delegate(
                        LmGatewayKkt kkt, string endpoint, LmGatewayCredentials credentials,
                        CancellationToken cancellation)
                    {
                        return ReadDirectAsync(kkt, endpoint, cancellation);
                    };
                    _page.AutomaticWaitElapsed = delegate { return Clock.Now - Clock.Start; };
                    _page.AutomaticWaitDelay = Clock.Delay;
                }
                return _page;
            }
        }

        private async Task<LmCatalogEntry> ReadDirectAsync(
            LmGatewayKkt kkt, string endpoint, CancellationToken cancellation)
        {
            DirectReads++;
            int directCount;
            DirectReadsBySerial.TryGetValue(kkt.KktSerial ?? string.Empty, out directCount);
            DirectReadsBySerial[kkt.KktSerial ?? string.Empty] = directCount + 1;
            Timeline.Add("DIRECT:" + endpoint + ":" + kkt.KktSerial);
            TargetModel model = Target(endpoint);
            if (!model.FirstCheckAt.HasValue)
                model.FirstCheckAt = Clock.Now;
            model.Reads++;
            model.LastReadStartedAt = Clock.Now;
            model.LastReadAt = Clock.Now;
            int readNumber = model.Reads;
            KktSpec spec = SpecFor(kkt);
            if (DirectReadHook != null) DirectReadHook(spec, readNumber);
            if (DirectReadWait != null)
                await DirectReadWait(spec, endpoint, readNumber, cancellation).ConfigureAwait(false);
            model.LastReadAt = Clock.Now;
            TimeSpan elapsed = Clock.Now - model.FirstCheckAt.Value;
            string state = model.StateSelector == null
                ? model.State
                : model.StateSelector(model, spec, elapsed, readNumber);
            model.LastObservedState = state;
            model.Observations.Add(state);
            LmCatalogEntry entry = new LmCatalogEntry();
            entry.Endpoint = EndpointKey(endpoint);
            entry.ApiInstanceId = model.Id;
            entry.Version = "2.7.1";
            if (state == "unavailable")
            {
                entry.IsAvailable = false;
                entry.CheckIssue = "isolated fake module unavailable";
            }
            else
            {
                entry.IsAvailable = true;
                entry.ApiState = state;
                if (!string.IsNullOrEmpty(model.Inn))
                    entry.Inn = model.Inn;
                else if (state == "ready" || state == "initialization")
                    entry.Inn = kkt.KktInn;
                else
                    entry.Inn = null;
                if (state == "initialization")
                    entry.InventoryInn = kkt.KktInn;
            }
            return entry;
        }

        internal KktSpec SpecFor(LmGatewayKkt kkt)
        {
            for (int index = 0; index < Kkts.Count; index++)
                if (Kkts[index].Serial == kkt.KktSerial) return Kkts[index];
            throw new InvalidOperationException("Unknown KKT " + kkt.KktSerial);
        }

        internal KktSpec SpecForSerial(string serial)
        {
            for (int index = 0; index < Kkts.Count; index++)
                if (Kkts[index].Serial == serial) return Kkts[index];
            throw new InvalidOperationException("Unknown KKT " + serial);
        }

        internal FullAutomaticLocalSetupOutcome Run(IList<KktSpec> kkts)
        {
            return Run(kkts, new LocalModuleMsiPlan(),
                new FullAutomaticLocalSetupOutcome { Complete = true }, CancellationToken.None);
        }

        internal FullAutomaticLocalSetupOutcome Run(IList<KktSpec> kkts, LocalModuleMsiPlan plan,
            FullAutomaticLocalSetupOutcome outcome, CancellationToken cancellation)
        {
            List<LmGatewayKkt> list = new List<LmGatewayKkt>();
            Dictionary<string, string> targets = new Dictionary<string, string>(StringComparer.Ordinal);
            for (int index = 0; index < kkts.Count; index++)
            {
                list.Add(kkts[index].Kkt);
                targets.Add(KktLmStore.Key(kkts[index].Kkt), RouteBySerial[kkts[index].Serial]);
            }
            WaitOrigin = Clock.Now;
            LastOutcome = outcome;
            MethodInfo method = typeof(LmGatewayPage).GetMethod(
                "FinishAutomaticModulesAsync", BindingFlags.Instance | BindingFlags.NonPublic);
            Require(method != null, "FinishAutomaticModulesAsync not found");
            System.Diagnostics.Stopwatch wall = System.Diagnostics.Stopwatch.StartNew();
            try
            {
                Task task = (Task)method.Invoke(Page,
                    new object[] { list, targets, plan, outcome, cancellation });
                task.GetAwaiter().GetResult();
                return outcome;
            }
            finally
            {
                wall.Stop();
                LastWallSeconds = wall.Elapsed.TotalSeconds;
            }
        }

        public void Dispose()
        {
            if (_page != null)
            {
                _page.Dispose();
                _page = null;
            }
        }
    }

    private sealed class InitEvent
    {
        internal string Serial;
        internal string Target;
        internal DateTime At;
    }

    private sealed class FakeApi : ITspiotApiClient
    {
        private readonly Fixture _fixture;
        internal int InfoCalls;
        internal int InitCalls;
        internal int PostCalls;
        internal int DkktListCalls;
        internal int InstanceListCalls;
        internal int InstanceCalls;
        internal readonly Dictionary<string, int> InstanceCallsBySerial =
            new Dictionary<string, int>(StringComparer.Ordinal);
        internal readonly Dictionary<string, int> InitCallsBySerial =
            new Dictionary<string, int>(StringComparer.Ordinal);
        internal readonly Dictionary<string, int> PostCallsBySerial =
            new Dictionary<string, int>(StringComparer.Ordinal);
        internal readonly Dictionary<string, int> InitCallsByTarget =
            new Dictionary<string, int>(StringComparer.Ordinal);
        internal readonly List<InitEvent> InitEvents = new List<InitEvent>();

        internal FakeApi(Fixture fixture)
        {
            _fixture = fixture;
        }

        internal int InitCallsFor(string serial)
        {
            int value;
            InitCallsBySerial.TryGetValue(serial ?? string.Empty, out value);
            return value;
        }

        internal int PostCallsFor(string serial)
        {
            int value;
            PostCallsBySerial.TryGetValue(serial ?? string.Empty, out value);
            return value;
        }

        internal List<InitEvent> PostEventsFor(string serial)
        {
            List<InitEvent> result = new List<InitEvent>();
            for (int index = 0; index < InitEvents.Count; index++)
                if (InitEvents[index].Serial == serial) result.Add(InitEvents[index]);
            return result;
        }

        public Task<ApiResponse> GetInstancesAsync(string baseUrl, CancellationToken cancellation)
        {
            InstanceListCalls++;
            StringBuilder items = new StringBuilder();
            for (int index = 0; index < _fixture.Kkts.Count; index++)
            {
                KktSpec spec = _fixture.Kkts[index];
                if (index > 0) items.Append(',');
                items.Append("{\"id\":\"").Append(spec.Serial)
                    .Append("\",\"port\":\"").Append(spec.Port)
                    .Append("\",\"softPort\":\"").Append(spec.SoftPort)
                    .Append("\",\"dkktPort\":\"").Append(spec.DkktPort)
                    .Append("\",\"serviceState\":\"Running\"}");
            }
            return Task.FromResult(Success("{\"instances\":[" + items.ToString() + "]}"));
        }

        public Task<ApiResponse> GetInstanceAsync(string baseUrl, string id, CancellationToken cancellation)
        {
            InstanceCalls++;
            KktSpec spec = _fixture.SpecForSerial(id);
            int count;
            InstanceCallsBySerial.TryGetValue(id, out count);
            count++;
            InstanceCallsBySerial[id] = count;
            if (_fixture.InstanceResponseHook != null)
            {
                ApiResponse custom = _fixture.InstanceResponseHook(spec, count);
                if (custom != null) return Task.FromResult(custom);
            }
            string json = "{\"version\":\"1.7.0.0\",\"state\":\"Registered\",\"clientPort\":\"" +
                spec.SoftPort + "\",\"regData\":{\"kktSerial\":\"" + spec.Serial +
                "\",\"fnSerial\":\"" + spec.FnSerial + "\",\"kktInn\":\"" + spec.Inn + "\"}}";
            return Task.FromResult(Success(json));
        }

        public async Task<ApiResponse> InitializeLmAsync(string baseUrl, string id, CancellationToken cancellationToken,
            string expectedController)
        {
            InitCalls++;
            KktSpec spec = _fixture.SpecForSerial(id);
            string target = _fixture.Route(spec);
            int methodCount;
            InitCallsBySerial.TryGetValue(id ?? string.Empty, out methodCount);
            InitCallsBySerial[id ?? string.Empty] = methodCount + 1;
            ApiResponse response;
            try
            {
                response = _fixture.OnInitialize == null
                    ? Success("{}")
                    : _fixture.OnInitialize(spec);
            }
            catch (Exception ex)
            {
                if (ex is LmInitializationNotSentException) throw;
                RecordPost(id, target);
                throw;
            }
            RecordPost(id, target);
            if (response != null && response.IsSuccess && _fixture.InitializeResponseWait != null)
                return await _fixture.InitializeResponseWait(spec, response, cancellationToken).ConfigureAwait(false);
            // HTTP 200 only accepts the request; the test model changes LM state explicitly.
            return response;
        }

        private void RecordPost(string id, string target)
        {
            PostCalls++;
            int postCount;
            PostCallsBySerial.TryGetValue(id ?? string.Empty, out postCount);
            PostCallsBySerial[id ?? string.Empty] = postCount + 1;
            int targetCount;
            InitCallsByTarget.TryGetValue(target, out targetCount);
            InitCallsByTarget[target] = targetCount + 1;
            _fixture.Timeline.Add("INIT:" + id);
            _fixture.Api.InitEvents.Add(new InitEvent { Serial = id, Target = target, At = _fixture.Clock.Now });
        }

        public Task<ApiResponse> GetLmInfoAsync(
            string baseUrl, string instancePort, string softPort, CancellationToken cancellation)
        {
            InfoCalls++;
            KktSpec spec = null;
            for (int index = 0; index < _fixture.Kkts.Count; index++)
                if (_fixture.Kkts[index].SoftPort == softPort) spec = _fixture.Kkts[index];
            Require(spec != null, "GetLmInfoAsync called for unknown soft port " + softPort);
            _fixture.Timeline.Add("INFO:" + spec.Serial);
            string target = _fixture.Route(spec);
            TargetModel model = _fixture.Target(target);
            model.EsmReads++;
            ApiResponse normal = null;
            if (_fixture.EsmInfoResponseHook != null)
            {
                ApiResponse custom = _fixture.EsmInfoResponseHook(spec, normal);
                if (custom != null)
                {
                    model.LastEsmStatus = "unavailable";
                    return Task.FromResult(custom);
                }
            }
            int port = spec.EsmInfoPort.HasValue
                ? spec.EsmInfoPort.Value
                : PortOf(target);
            string esmState = model.EsmState ?? model.State;
            string status;
            if (string.Equals(esmState, "ready", StringComparison.OrdinalIgnoreCase)) status = "ready";
            else if (string.Equals(esmState, "initialization", StringComparison.OrdinalIgnoreCase)) status = "initialization";
            else status = "not_configured";
            model.LastEsmStatus = status;
            string json = "{\"kktSerial\":\"" + spec.Serial + "\",\"kktInn\":\"" + spec.Inn +
                "\",\"lm\":{\"version\":\"2.7.1\",\"status\":\"" + status +
                "\",\"ip\":\"127.0.0.1\",\"port\":" + port.ToString(CultureInfo.InvariantCulture) + "}}";
            return Task.FromResult(Success(json));
        }

        public Task<ApiResponse> GetSettingsAsync(string baseUrl, string id, CancellationToken cancellation)
        {
            return Task.FromResult(Success(
                "{\"settings\":{\"ldbControl\":{\"url\":\"esm.invalid\",\"gRPCPort\":50063}}}"));
        }

        public Task<ApiResponse> GetDkktListAsync(string baseUrl, CancellationToken cancellation)
        {
            DkktListCalls++;
            KktSpec spec = _fixture.ExternalKkt;
            if (spec == null) return Task.FromResult(Success("{\"kkt\":[]}"));
            return Task.FromResult(Success("{\"kkt\":[{\"kktSerial\":\"" + spec.Serial + "\",\"fnSerial\":\"" +
                spec.FnSerial + "\",\"kktInn\":\"" + spec.Inn + "\"}]}"));
        }

        public Task<string> CheckGismtAsync(string baseUrl, string instancePort, string softPort,
            string clientChecksum, CancellationToken cancellation)
        {
            throw new InvalidOperationException("AT checks must not send a GISM test mark.");
        }

        public Task<ApiResponse> AddInstanceAsync(string baseUrl, AddTspiotRequest request,
            CancellationToken cancellation)
        {
            throw new InvalidOperationException("AT checks must not add an ESM instance.");
        }

        public Task<ApiResponse> RegisterInstanceAsync(string baseUrl, RegisterTspiotRequest request,
            CancellationToken cancellation)
        {
            throw new InvalidOperationException("AT checks must not register an ESM instance.");
        }

        public Task<ApiResponse> DeleteInstanceAsync(string baseUrl, string id, CancellationToken cancellation)
        {
            throw new InvalidOperationException("AT checks must not delete an ESM instance.");
        }

        public Task<ApiResponse> ConfigureLmGatewayAsync(string baseUrl, string id,
            LmConnectionRequest request, CancellationToken cancellation)
        {
            throw new InvalidOperationException("AT checks must not change ESM binding.");
        }

        private static int PortOf(string endpoint)
        {
            int separator = endpoint.LastIndexOf(':');
            return int.Parse(endpoint.Substring(separator + 1), CultureInfo.InvariantCulture);
        }
    }
}
