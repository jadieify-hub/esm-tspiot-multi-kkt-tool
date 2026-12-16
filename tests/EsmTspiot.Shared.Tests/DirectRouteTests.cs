using System;
using System.Collections.Generic;
using EsmTspiot.Shared.Models;
using EsmTspiot.Shared.Services;

namespace EsmTspiot.Shared.Tests
{
    internal static class DirectRouteTests
    {
        private const string Inn = "7707083893";
        private const string OtherInn = "1234567894";
        private const string First = "00105700000001";
        private const string Second = "00105700000002";
        private const string Third = "00105700000003";

        internal static void Run()
        {
            IndividualRoutesOverrideInnAndSurviveRetry();
            ScopedPlanPreservesOtherRoutes();
            ScopedBindingPreservesOtherSessionRows();
        }

        private static void IndividualRoutesOverrideInnAndSurviveRetry()
        {
            var kkts = new[] { Kkt(Second, Inn), Kkt(Third, Inn), Kkt(First, Inn) };
            var ports = new Dictionary<string, int>
            {
                { Inn, 5995 },
                { Key(Second), 6995 },
                { Key(Third), 6995 }
            };
            var hosts = new Dictionary<string, string>
            {
                { Inn, "lm-server" },
                { Key(Third), "localhost" }
            };
            var plan = DirectControllerPlanner.Build(kkts, null, Services(), null, ports, hosts);
            RequireValid(plan);
            RequireRoute(plan, First, 1, "lm-server", 5995);
            RequireRoute(plan, Second, 2, string.Empty, 6995);
            RequireRoute(plan, Third, 3, "localhost", 6995);

            Array.Reverse(kkts);
            var retry = DirectControllerPlanner.Build(kkts, plan.Assignments, Services(), null);
            RequireValid(retry);
            RequireRoute(retry, First, 1, "lm-server", 5995);
            RequireRoute(retry, Second, 2, string.Empty, 6995);
            RequireRoute(retry, Third, 3, "localhost", 6995);
        }

        private static void ScopedPlanPreservesOtherRoutes()
        {
            var initial = DirectControllerPlanner.Build(
                new[] { Kkt(First, Inn), Kkt(Second, OtherInn) }, null, Services(), null);
            RequireValid(initial);

            var ports = new Dictionary<string, int> { { Key(Second), 8995 }, { Inn, 8995 } };
            var hosts = new Dictionary<string, string> { { Key(Second), "lm-server" }, { Inn, "lm-server" } };
            var scope = new[] { Kkt(Second, OtherInn) };
            var scoped = DirectControllerPlanner.Build(scope, initial.Assignments, Services(), null, ports, hosts);
            RequireValid(scoped);
            Require(scoped.Assignments.Count == 1, "Only the selected KKT belongs to the mutation plan.");
            RequireRoute(scoped, Second, 2, "lm-server", 8995);
            RequireRoute(initial, First, 1, string.Empty, 5995);
            RequireRoute(initial, Second, 2, string.Empty, 6995);

            ports[Key(Second)] = 5995;
            hosts[Key(Second)] = "localhost";
            var collision = DirectControllerPlanner.Build(scope, initial.Assignments, Services(), null, ports, hosts);
            Require(!collision.IsValid, "Loopback aliases cannot hide a preserved LM of another INN.");

            var full = DirectControllerPlanner.Build(
                new[] { Kkt(First, Inn), Kkt(Second, OtherInn) }, null, Services(), null,
                new Dictionary<string, int> { { Key(First), 5995 }, { Key(Second), 5995 } },
                hosts);
            Require(!full.IsValid, "One LM address and port cannot serve different INNs in the same plan.");
        }

        private static void ScopedBindingPreservesOtherSessionRows()
        {
            var session = new LmGatewayBindingSession();
            var initial = new LmGatewayDiscovery();
            initial.Items.Add(Kkt(First, Inn));
            initial.Items.Add(Kkt(Second, Inn));
            session.ReplaceDiscovery(initial);
            session.TryUpdateDraft(First, "127.0.0.1", "50063", false);
            var prior = new LmGatewayBindingOutcome();
            prior.Results.Add(new LmGatewayBindingResult
            {
                KktSerial = First,
                Status = LmGatewayBindingStatus.BindingVerified,
                Details = "Первая касса проверена."
            });
            session.ApplyOutcome(prior);

            var scoped = new LmGatewayDiscovery();
            var second = Kkt(Second, Inn);
            second.SoftPort = "51403";
            scoped.Items.Add(second);
            session.MergeDiscovery(scoped);
            var outcome = new LmGatewayBindingOutcome();
            outcome.Results.Add(new LmGatewayBindingResult
            {
                KktSerial = Second,
                Status = LmGatewayBindingStatus.BindingAccepted
            });
            session.ApplyOutcome(outcome);

            Require(session.Rows.Count == 2, "A scoped binding must preserve the full session.");
            var firstRow = session.Rows[0];
            Require(firstRow.Kkt.KktSerial == First && firstRow.ControllerGrpcPort == "50063" &&
                !firstRow.IsSelected && firstRow.LastBindingStatus == LmGatewayBindingStatus.BindingVerified &&
                firstRow.LastMessage == "Первая касса проверена.", "The other KKT keeps its draft and last result.");
            var secondRow = session.Rows[1];
            Require(secondRow.Kkt.KktSerial == Second && secondRow.Kkt.SoftPort == "51403" &&
                secondRow.LastBindingStatus == LmGatewayBindingStatus.BindingAccepted,
                "The selected KKT gets its updated details and binding result.");
        }

        private static LmGatewayKkt Kkt(string serial, string inn)
        {
            return new LmGatewayKkt { KktSerial = serial, KktInn = inn };
        }

        private static string Key(string serial)
        {
            return DirectControllerPlanner.TargetKeyForKkt(serial);
        }

        private static IList<DirectControllerServiceInventoryItem> Services()
        {
            return new[]
            {
                new DirectControllerServiceInventoryItem
                {
                    ServiceName = "esm-lm-controller",
                    IsVerifiedOfficial = true
                }
            };
        }

        private static void RequireRoute(DirectControllerPlan plan, string serial, int ordinal, string host, int port)
        {
            DirectControllerAssignment assignment = plan.FindBySerial(serial);
            Require(assignment != null && assignment.Ordinal == ordinal &&
                assignment.TargetLocalModuleAddress == host && assignment.TargetLocalModulePort == port,
                "Unexpected controller route for " + serial + ".");
        }

        private static void RequireValid(DirectControllerPlan plan)
        {
            Require(plan.IsValid, string.Join(" / ", plan.ValidationMessages));
        }

        private static void Require(bool expected, string message)
        {
            if (!expected) throw new InvalidOperationException(message);
        }
    }
}
