using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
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

    private static int Main(string[] args)
    {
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
            "AT-07", "AT-08", "AT-09", "AT-10", "AT-11", "AT-12"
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
            Run("AT-05 HTTP 500/2035 retry only after check", delegate { RunAt05(init2035Count, always2035); });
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
                Run("AT-09 targets=10 timeouts=0 readyAfter=180", delegate { RunAt09(10, 0, 180); });
                Run("AT-09 targets=10 timeouts=9 readyAfter=180", delegate { RunAt09(10, 9, 180); });
            }
        }
        if (Want(scenario, "AT-10")) Run("AT-10 ready LMs without reinitialization", RunAt10);
        if (Want(scenario, "AT-11")) Run("AT-11 all suitable LMs installed without MSI", RunAt11);
        if (Want(scenario, "AT-12")) Run("AT-12 route change before request rejected", RunAt12);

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

    private static void RunAt05(int init2035Count, bool always2035)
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
            EmitMetrics("AT-05", f);
        }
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
            Require(slow.Api.InitCalls == 0, "AT-05 budget must be rechecked after slow pre-request checks");
            Require(slow.Clock.Delays.Count == 0, "AT-05 expired slow check must not wait after expiry");
            EmitMetrics("AT-05 slow-check", slow);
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
            bool canceled = false;
            try { f.Run(new[] { ready, waiting }, plan, outcome, cts.Token); }
            catch (OperationCanceledException) { canceled = true; }
            Require(canceled, "AT-08 cancellation must propagate from the wait");
            Require(f.Clock.Delays.Count == 1, "AT-08 wait must be interrupted on the first delay");
            Require(outcome.KktStates.ContainsKey(ready.Serial) &&
                outcome.KktStates[ready.Serial] == ReadyText, "AT-08 confirmed first KKT must be preserved");
            Require(outcome.EsmLines.Count == 1, "AT-08 completed result line must be preserved");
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
                double duration;
                if (index < timeoutTargets)
                {
                    DateTime targetEnd = index + 1 < targetCount
                        ? f.Target(targets[index + 1]).FirstCheckAt.Value
                        : f.Clock.Now;
                    duration = (targetEnd - model.FirstCheckAt.Value).TotalSeconds;
                    Require(outcome.FailedSerials.Contains(serial), "AT-09 expired target must be reported failed");
                    Require(outcome.KktStates[serial] != ReadyText, "AT-09 expired target must stay incomplete");
                    Require(Math.Abs(duration - 180) < 0.001,
                        "AT-09 expired target must use exactly its own 180-second deadline");
                }
                else
                {
                    duration = (model.LastReadAt - model.FirstCheckAt.Value).TotalSeconds;
                    Require(outcome.KktStates[serial] == ReadyText, "AT-09 later target must get its own full wait");
                    Require(duration >= readyAfter && duration <= 180,
                        "AT-09 later target must wait from its own start, not the shared start");
                    if (readyAfter == 180)
                        Require(Math.Abs(duration - 180) < 0.001,
                            "AT-09 ready on the 180th second must still be observed");
                }
                Require(model.FirstCheckAt.HasValue, "AT-09 target check start must be recorded");
                if (index > 0)
                    Require(model.FirstCheckAt.Value >= f.Target(targets[index - 1]).FirstCheckAt.Value,
                        "AT-09 target timeouts must be checked in order");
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
        StringBuilder delays = new StringBuilder();
        for (int index = 0; index < f.Clock.Delays.Count; index++)
        {
            if (index > 0) delays.Append(',');
            delays.Append(f.Clock.Delays[index].TotalSeconds.ToString("0.###", CultureInfo.InvariantCulture));
        }
        if (_json)
        {
            Console.WriteLine("{\"check\":\"" + Escape(name) + "\",\"status\":\"PASS\"," +
                "\"initRequests\":" + f.Api.InitCalls.ToString(CultureInfo.InvariantCulture) + "," +
                "\"esmReads\":" + f.Api.InfoCalls.ToString(CultureInfo.InvariantCulture) + "," +
                "\"directReads\":" + f.DirectReads.ToString(CultureInfo.InvariantCulture) + "," +
                "\"virtualElapsedSeconds\":" + elapsed.ToString("0.###", CultureInfo.InvariantCulture) + "," +
                "\"delaySeconds\":\"" + Escape(delays.ToString()) + "\"}");
        }
        else
        {
            Console.WriteLine("  " + name + ": initRequests=" + f.Api.InitCalls.ToString(CultureInfo.InvariantCulture) +
                " esmReads=" + f.Api.InfoCalls.ToString(CultureInfo.InvariantCulture) +
                " directReads=" + f.DirectReads.ToString(CultureInfo.InvariantCulture) +
                " virtualElapsedSeconds=" + elapsed.ToString("0.###", CultureInfo.InvariantCulture) +
                " delaySeconds=" + delays.ToString());
        }
    }

    private static string Escape(string text)
    {
        return (text ?? string.Empty).Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\r", "\\r").Replace("\n", "\\n");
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
        internal string Endpoint;
        internal string State = "not_configured";
        internal string Inn;
        internal Func<TargetModel, KktSpec, TimeSpan, int, string> StateSelector;
        internal DateTime? FirstCheckAt;
        internal DateTime LastReadAt;
        internal int Reads;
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
        internal Func<KktSpec, ApiResponse> OnInitialize;
        internal Func<LmGatewayKkt, int, string> ProofTargetSelector;
        internal Action<KktSpec, int> DirectReadHook;
        internal int ProofCalls;
        internal int DirectReads;
        private LmGatewayPage _page;

        internal Fixture()
        {
            Api = new FakeApi(this);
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
            if (!Targets.ContainsKey(target))
                Targets.Add(target, new TargetModel { Endpoint = target });
            return spec;
        }

        internal TargetModel Target(string endpoint)
        {
            TargetModel value;
            if (!Targets.TryGetValue(endpoint, out value))
                throw new InvalidOperationException("Unknown target " + endpoint);
            return value;
        }

        internal string Route(KktSpec spec)
        {
            string value;
            if (!RouteBySerial.TryGetValue(spec.Serial, out value))
                throw new InvalidOperationException("Unknown route for " + spec.Serial);
            return value;
        }

        internal LmGatewayPage Page
        {
            get
            {
                if (_page == null)
                {
                    _page = new LmGatewayPage(
                        delegate { return "http://esm.invalid:51077"; },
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
                        DirectReads++;
                        Timeline.Add("DIRECT:" + endpoint + ":" + kkt.KktSerial);
                        TargetModel model = Target(endpoint);
                        if (!model.FirstCheckAt.HasValue)
                            model.FirstCheckAt = Clock.Now;
                        model.Reads++;
                        model.LastReadAt = Clock.Now;
                        if (DirectReadHook != null) DirectReadHook(SpecFor(kkt), model.Reads);
                        TimeSpan elapsed = Clock.Now - model.FirstCheckAt.Value;
                        string state = model.StateSelector == null
                            ? model.State
                            : model.StateSelector(model, SpecFor(kkt), elapsed, model.Reads);
                        LmCatalogEntry entry = new LmCatalogEntry();
                        entry.Endpoint = endpoint;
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
                        return Task.FromResult(entry);
                    };
                    _page.AutomaticWaitElapsed = delegate { return Clock.Now - Clock.Start; };
                    _page.AutomaticWaitDelay = Clock.Delay;
                }
                return _page;
            }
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
            MethodInfo method = typeof(LmGatewayPage).GetMethod(
                "FinishAutomaticModulesAsync", BindingFlags.Instance | BindingFlags.NonPublic);
            Require(method != null, "FinishAutomaticModulesAsync not found");
            Task task = (Task)method.Invoke(Page,
                new object[] { list, targets, plan, outcome, cancellation });
            task.GetAwaiter().GetResult();
            return outcome;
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

    private sealed class FakeApi : ITspiotApiClient
    {
        private readonly Fixture _fixture;
        internal int InfoCalls;
        internal int InitCalls;
        internal int InstanceListCalls;
        internal int InstanceCalls;
        internal readonly Dictionary<string, int> InitCallsByTarget =
            new Dictionary<string, int>(StringComparer.Ordinal);

        internal FakeApi(Fixture fixture)
        {
            _fixture = fixture;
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
            string json = "{\"version\":\"1.7.0.0\",\"state\":\"Registered\",\"clientPort\":\"" +
                spec.SoftPort + "\",\"regData\":{\"kktSerial\":\"" + spec.Serial +
                "\",\"fnSerial\":\"" + spec.FnSerial + "\",\"kktInn\":\"" + spec.Inn + "\"}}";
            return Task.FromResult(Success(json));
        }

        public Task<ApiResponse> InitializeLmAsync(string baseUrl, string id, CancellationToken cancellationToken)
        {
            InitCalls++;
            KktSpec spec = _fixture.SpecForSerial(id);
            string target = _fixture.Route(spec);
            int count;
            InitCallsByTarget.TryGetValue(target, out count);
            InitCallsByTarget[target] = count + 1;
            _fixture.Timeline.Add("INIT:" + id);
            ApiResponse response = _fixture.OnInitialize == null
                ? Success("{}")
                : _fixture.OnInitialize(spec);
            if (response != null && response.IsSuccess)
            {
                TargetModel model = _fixture.Target(target);
                model.StateSelector = null;
                model.State = "ready";
                model.Inn = spec.Inn;
            }
            return Task.FromResult(response);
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
            int port = spec.EsmInfoPort.HasValue
                ? spec.EsmInfoPort.Value
                : PortOf(_fixture.Route(spec));
            bool ready = string.Equals(_fixture.Target(_fixture.Route(spec)).State, "ready",
                StringComparison.OrdinalIgnoreCase);
            string status = ready ? "ready" : "not_configured";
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
            return Task.FromResult(Success("{\"kkt\":[]}"));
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
