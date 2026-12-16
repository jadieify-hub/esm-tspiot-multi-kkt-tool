using System;
using System.Collections.Generic;
using EsmTspiot.Shared.Models;

namespace EsmTspiot.Shared.Services
{
    public static class DirectControllerPlanner
    {
        public const string OfficialServiceNotVerifiedMessage =
            "Штатная служба esm-lm-controller не подтверждена.";

        private const string KktTargetPrefix = "kkt:";

        public static string TargetKeyForKkt(string kktSerial)
        {
            return KktTargetPrefix + Trim(kktSerial);
        }

        public static DirectControllerPlan Build(
            IList<LmGatewayKkt> kkts,
            IList<DirectControllerAssignment> savedAssignments,
            IList<DirectControllerServiceInventoryItem> services,
            IList<TcpListenerSnapshotItem> listeners)
        {
            return Build(
                kkts,
                savedAssignments,
                services,
                listeners,
                null,
                null);
        }

        public static DirectControllerPlan Build(
            IList<LmGatewayKkt> kkts,
            IList<DirectControllerAssignment> savedAssignments,
            IList<DirectControllerServiceInventoryItem> services,
            IList<TcpListenerSnapshotItem> listeners,
            IDictionary<string, int> targetLmPortsByInn)
        {
            return Build(
                kkts,
                savedAssignments,
                services,
                listeners,
                targetLmPortsByInn,
                null);
        }

        // Ключ kkt:<ЗН> имеет приоритет над ИНН. Для индивидуального
        // порта отсутствие своего адреса означает локальный ЛМ.
        public static DirectControllerPlan Build(
            IList<LmGatewayKkt> kkts,
            IList<DirectControllerAssignment> savedAssignments,
            IList<DirectControllerServiceInventoryItem> services,
            IList<TcpListenerSnapshotItem> listeners,
            IDictionary<string, int> targetLmPortsByInn,
            IDictionary<string, string> targetLmAddressesByInn)
        {
            DirectControllerPlan plan = new DirectControllerPlan();
            List<LmGatewayKkt> current = NormalizeAndSortKkts(kkts, plan);
            IList<DirectControllerServiceInventoryItem> safeServices =
                services ?? new List<DirectControllerServiceInventoryItem>();
            IList<TcpListenerSnapshotItem> safeListeners =
                listeners ?? new List<TcpListenerSnapshotItem>();

            Dictionary<string, LmGatewayKkt> currentBySerial =
                IndexCurrentBySerial(current);
            Dictionary<string, LmGatewayTarget> targets = targetLmPortsByInn == null
                ? CreateDefaultTargets(current, savedAssignments, plan)
                : ResolveTargets(current, targetLmPortsByInn, targetLmAddressesByInn, plan);
            ValidateTargetOwnership(currentBySerial, targets, savedAssignments, plan);
            if (!plan.IsValid)
            {
                return plan;
            }

            if (current.Count > 0 && !HasVerifiedOfficialService(safeServices))
            {
                plan.ValidationMessages.Add(OfficialServiceNotVerifiedMessage);
                return plan;
            }

            Dictionary<string, DirectControllerAssignment> savedBySerial =
                new Dictionary<string, DirectControllerAssignment>(StringComparer.Ordinal);
            HashSet<int> reservedOrdinals = new HashSet<int>();
            ValidateAndIndexSaved(
                savedAssignments,
                currentBySerial,
                savedBySerial,
                reservedOrdinals,
                plan);

            for (int index = 0; index < current.Count; index++)
            {
                LmGatewayKkt kkt = current[index];
                DirectControllerAssignment saved;
                if (!savedBySerial.TryGetValue(kkt.KktSerial, out saved))
                {
                    continue;
                }

                if (!CanUseSavedAssignment(saved, safeServices, safeListeners))
                {
                    plan.ValidationMessages.Add(
                        "Сохранённое назначение ККТ " + kkt.KktSerial +
                        " конфликтует с чужой службой или портом.");
                    continue;
                }
                LmGatewayTarget target = targets[kkt.KktSerial];
                saved.TargetLocalModulePort = target.Port;
                saved.TargetLocalModuleAddress = target.Address;
                plan.Assignments.Add(saved);
                if (HasInstalledService(saved, safeServices))
                    plan.InstalledSerials.Add(kkt.KktSerial);
            }

            for (int index = 0; index < current.Count; index++)
            {
                LmGatewayKkt kkt = current[index];
                if (savedBySerial.ContainsKey(kkt.KktSerial))
                {
                    continue;
                }

                int ordinal = AllocateOrdinal(
                    reservedOrdinals,
                    safeServices,
                    safeListeners);
                if (ordinal == 0)
                {
                    plan.ValidationMessages.Add(
                        "Для ККТ " + kkt.KktSerial +
                        " нет свободного номера контроллера в диапазоне 1-32.");
                    continue;
                }

                DirectControllerAssignment assignment = CreateAssignment(
                    kkt,
                    ordinal,
                    targets[kkt.KktSerial]);
                reservedOrdinals.Add(ordinal);
                plan.Assignments.Add(assignment);
            }

            SortAssignments(plan.Assignments);
            if (current.Count > 0 && !ContainsCurrentBase(plan.Assignments) &&
                !HasVerifiedSavedBase(savedAssignments, safeServices, safeListeners))
            {
                plan.ValidationMessages.Add(
                    "Ни одна текущая ККТ не закреплена за штатным контроллером.");
            }
            return plan;
        }

        private static Dictionary<string, LmGatewayTarget> ResolveTargets(
            IList<LmGatewayKkt> current,
            IDictionary<string, int> source,
            IDictionary<string, string> addresses,
            DirectControllerPlan plan)
        {
            Dictionary<string, int> ports =
                new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (KeyValuePair<string, int> pair in source)
            {
                string key = Trim(pair.Key);
                if (!IsTargetKey(key) || !IsTargetPort(pair.Value) || ports.ContainsKey(key))
                {
                    plan.ValidationMessages.Add(
                        "Карта ККТ, ИНН и портов ЛМ имеет недопустимый или повторный элемент.");
                    continue;
                }
                ports.Add(key, pair.Value);
            }

            Dictionary<string, string> hosts =
                new Dictionary<string, string>(StringComparer.Ordinal);
            if (addresses != null)
            {
                foreach (KeyValuePair<string, string> pair in addresses)
                {
                    string key = Trim(pair.Key);
                    string host = Trim(pair.Value);
                    if (!IsTargetKey(key) || hosts.ContainsKey(key) ||
                        (host.Length != 0 && !LocalModuleTargetAddress.IsValidRemoteHost(host)))
                    {
                        plan.ValidationMessages.Add("Недопустимый или повторный адрес ЛМ для " + key + ".");
                        continue;
                    }
                    hosts.Add(key, host);
                }
            }

            Dictionary<string, LmGatewayTarget> result =
                new Dictionary<string, LmGatewayTarget>(StringComparer.Ordinal);
            foreach (LmGatewayKkt kkt in current)
            {
                string key = TargetKeyForKkt(kkt.KktSerial);
                int port;
                bool individualPort = ports.TryGetValue(key, out port);
                if (!individualPort && !ports.TryGetValue(kkt.KktInn, out port))
                {
                    plan.ValidationMessages.Add("Для ККТ " + kkt.KktSerial + " не назначен целевой порт ЛМ.");
                    continue;
                }

                string host;
                if (!hosts.TryGetValue(key, out host) && !individualPort)
                    hosts.TryGetValue(kkt.KktInn, out host);
                result.Add(kkt.KktSerial, new LmGatewayTarget(host ?? string.Empty, port));
            }
            return result;
        }

        private static Dictionary<string, LmGatewayTarget> CreateDefaultTargets(
            IList<LmGatewayKkt> current,
            IList<DirectControllerAssignment> savedAssignments,
            DirectControllerPlan plan)
        {
            Dictionary<string, LmGatewayTarget> savedBySerial =
                new Dictionary<string, LmGatewayTarget>(StringComparer.Ordinal);
            Dictionary<string, LmGatewayTarget> defaultsByInn =
                new Dictionary<string, LmGatewayTarget>(StringComparer.Ordinal);
            HashSet<int> usedPorts = new HashSet<int>();
            if (savedAssignments != null)
            {
                foreach (DirectControllerAssignment saved in savedAssignments)
                {
                    if (!IsCanonical(saved)) continue;
                    string address = Trim(saved.TargetLocalModuleAddress);
                    LmGatewayTarget target = new LmGatewayTarget(address, saved.TargetLocalModulePort);
                    savedBySerial[Trim(saved.KktSerial)] = target;
                    if (LocalModuleTargetAddress.Describe(address) == LocalModuleTargetAddress.Local)
                        usedPorts.Add(target.Port);

                    string inn = Trim(saved.KktInn);
                    LmGatewayTarget previous;
                    if (!defaultsByInn.TryGetValue(inn, out previous))
                        defaultsByInn.Add(inn, target);
                    else if (previous != null && !string.Equals(
                        LocalModuleTargetAddress.Key(previous.Address, previous.Port),
                        LocalModuleTargetAddress.Key(target.Address, target.Port),
                        StringComparison.OrdinalIgnoreCase))
                        defaultsByInn[inn] = null;
                }
            }

            Dictionary<string, LmGatewayTarget> result =
                new Dictionary<string, LmGatewayTarget>(StringComparer.Ordinal);
            foreach (LmGatewayKkt kkt in current)
            {
                LmGatewayTarget target;
                if (!savedBySerial.TryGetValue(kkt.KktSerial, out target))
                {
                    if (!defaultsByInn.TryGetValue(kkt.KktInn, out target))
                    {
                        int port = FindFreeLocalModulePort(usedPorts);
                        if (port != 0)
                        {
                            target = new LmGatewayTarget(string.Empty, port);
                            defaultsByInn.Add(kkt.KktInn, target);
                        }
                    }
                    if (target == null)
                    {
                        plan.ValidationMessages.Add("Для ККТ " + kkt.KktSerial + " требуется выбрать целевой ЛМ.");
                        continue;
                    }
                }
                result.Add(kkt.KktSerial, target);
            }
            return result;
        }

        private static void ValidateTargetOwnership(
            IDictionary<string, LmGatewayKkt> current,
            IDictionary<string, LmGatewayTarget> targets,
            IList<DirectControllerAssignment> savedAssignments,
            DirectControllerPlan plan)
        {
            Dictionary<string, string> owners =
                new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (KeyValuePair<string, LmGatewayTarget> pair in targets)
            {
                string endpoint = LocalModuleTargetAddress.Key(pair.Value.Address, pair.Value.Port);
                string inn = current[pair.Key].KktInn;
                string owner;
                if (!owners.TryGetValue(endpoint, out owner))
                    owners.Add(endpoint, inn);
                else if (owner != inn)
                    plan.ValidationMessages.Add("Разные ИНН не могут использовать один целевой ЛМ.");
            }

            if (savedAssignments == null) return;
            foreach (DirectControllerAssignment saved in savedAssignments)
            {
                if (!IsCanonical(saved) || current.ContainsKey(Trim(saved.KktSerial))) continue;
                string endpoint = LocalModuleTargetAddress.Key(
                    Trim(saved.TargetLocalModuleAddress), saved.TargetLocalModulePort);
                string owner;
                if (owners.TryGetValue(endpoint, out owner) && owner != Trim(saved.KktInn))
                    plan.ValidationMessages.Add("Целевой ЛМ уже назначен ККТ с другим ИНН.");
            }
        }

        // Порт ЛМ выбирается по первому свободному номеру, а не по позиции ККТ
        // в списке: иначе ИНН, чей порт уже занят сохранённым назначением,
        // получил бы тот же номер повторно.
        private static int FindFreeLocalModulePort(HashSet<int> usedPorts)
        {
            for (int ordinal = 1;
                ordinal <= DirectControllerIdentity.MaximumOrdinal;
                ordinal++)
            {
                int candidate = DirectControllerIdentity.FutureLmPortForOrdinal(ordinal);
                if (usedPorts.Add(candidate)) return candidate;
            }
            return 0;
        }

        private static List<LmGatewayKkt> NormalizeAndSortKkts(
            IList<LmGatewayKkt> source,
            DirectControllerPlan plan)
        {
            List<LmGatewayKkt> result = new List<LmGatewayKkt>();
            HashSet<string> serials = new HashSet<string>(StringComparer.Ordinal);
            if (source != null)
            {
                for (int index = 0; index < source.Count; index++)
                {
                    LmGatewayKkt item = source[index];
                    string serial = Trim(item == null ? null : item.KktSerial);
                    string inn = Trim(item == null ? null : item.KktInn);
                    if (!IsAsciiDigits(serial, 14) || !IsInn(inn))
                    {
                        plan.ValidationMessages.Add(
                            "Обнаружена ККТ с недопустимым серийным номером или ИНН.");
                        continue;
                    }
                    if (!serials.Add(serial))
                    {
                        plan.ValidationMessages.Add(
                            "ККТ " + serial + " продублирована в плане.");
                        continue;
                    }
                    result.Add(new LmGatewayKkt
                    {
                        InstanceId = Trim(item.InstanceId),
                        RegistrationConfirmed = item.RegistrationConfirmed,
                        KktSerial = serial,
                        KktInn = inn,
                        FnSerial = Trim(item.FnSerial),
                        Port = Trim(item.Port),
                        SoftPort = Trim(item.SoftPort),
                        DkktPort = Trim(item.DkktPort),
                        ServiceState = Trim(item.ServiceState)
                    });
                }
            }
            result.Sort(delegate(LmGatewayKkt left, LmGatewayKkt right)
            {
                return string.CompareOrdinal(left.KktSerial, right.KktSerial);
            });
            return result;
        }

        private static Dictionary<string, LmGatewayKkt> IndexCurrentBySerial(
            IList<LmGatewayKkt> current)
        {
            Dictionary<string, LmGatewayKkt> result =
                new Dictionary<string, LmGatewayKkt>(StringComparer.Ordinal);
            for (int index = 0; index < current.Count; index++)
            {
                result[current[index].KktSerial] = current[index];
            }
            return result;
        }

        private static void ValidateAndIndexSaved(
            IList<DirectControllerAssignment> saved,
            IDictionary<string, LmGatewayKkt> currentBySerial,
            IDictionary<string, DirectControllerAssignment> savedBySerial,
            HashSet<int> reservedOrdinals,
            DirectControllerPlan plan)
        {
            if (saved == null)
            {
                return;
            }
            for (int index = 0; index < saved.Count; index++)
            {
                DirectControllerAssignment item = saved[index];
                if (!IsCanonical(item))
                {
                    plan.ValidationMessages.Add(
                        "Сохранённое назначение контроллера имеет недопустимый формат.");
                    continue;
                }
                if (!reservedOrdinals.Add(item.Ordinal))
                {
                    plan.ValidationMessages.Add(
                        "Номер сохранённого контроллера используется более одного раза.");
                    continue;
                }
                string serial = Trim(item.KktSerial);
                if (savedBySerial.ContainsKey(serial))
                {
                    plan.ValidationMessages.Add(
                        "Сохранённое назначение ККТ продублировано.");
                    continue;
                }

                LmGatewayKkt current;
                if (!currentBySerial.TryGetValue(serial, out current))
                {
                    // ККТ не участвует в этом прогоне: ЕСМ её не отдал, она
                    // снята или временно недоступна. Номер контроллера уже
                    // зарезервирован за ней и другой ККТ не достанется, но
                    // ошибкой это не является: остальные ККТ настраиваются.
                    continue;
                }
                if (!string.Equals(Trim(item.KktInn), current.KktInn, StringComparison.Ordinal))
                {
                    plan.ValidationMessages.Add(
                        "ККТ " + item.KktSerial +
                        " ранее была закреплена за другим ИНН.");
                    continue;
                }
                savedBySerial.Add(serial, Copy(item));
            }
        }

        // Форма назначения проверяется без привязки к текущему плану:
        // соответствие целевого порта ЛМ имеет смысл только для ККТ, которая
        // в этом прогоне действительно участвует.
        private static bool IsCanonical(DirectControllerAssignment item)
        {
            if (item == null || !IsAsciiDigits(Trim(item.KktSerial), 14) ||
                !IsInn(Trim(item.KktInn)) || item.Ordinal < 1 ||
                item.Ordinal > DirectControllerIdentity.MaximumOrdinal)
            {
                return false;
            }
            return item.Role == DirectControllerIdentity.RoleForOrdinal(item.Ordinal) &&
                string.Equals(
                    Trim(item.ServiceName),
                    DirectControllerIdentity.ServiceNameForOrdinal(item.Ordinal),
                    StringComparison.Ordinal) &&
                item.GrpcPort == DirectControllerIdentity.GrpcPortForOrdinal(item.Ordinal) &&
                item.RestPort == DirectControllerIdentity.RestPortForOrdinal(item.Ordinal) &&
                IsTargetPort(item.TargetLocalModulePort) &&
                (string.IsNullOrWhiteSpace(item.TargetLocalModuleAddress) ||
                    LocalModuleTargetAddress.IsValidRemoteHost(Trim(item.TargetLocalModuleAddress)));
        }

        private static bool HasVerifiedOfficialService(
            IList<DirectControllerServiceInventoryItem> services)
        {
            int matches = 0;
            for (int index = 0; index < services.Count; index++)
            {
                DirectControllerServiceInventoryItem item = services[index];
                if (item != null && string.Equals(
                        Trim(item.ServiceName),
                        "esm-lm-controller",
                        StringComparison.Ordinal))
                {
                    matches++;
                    if (!item.IsVerifiedOfficial)
                    {
                        return false;
                    }
                }
            }
            return matches == 1;
        }

        // Сохранённое назначение переживает удаление службы вручную, поэтому
        // «установлен» означает живую службу с ожидаемым именем, а не запись
        // в инвентаре.
        private static bool HasInstalledService(
            DirectControllerAssignment assignment,
            IList<DirectControllerServiceInventoryItem> services)
        {
            for (int index = 0; index < services.Count; index++)
            {
                DirectControllerServiceInventoryItem service = services[index];
                if (service == null || !string.Equals(
                        Trim(service.ServiceName),
                        assignment.ServiceName,
                        StringComparison.Ordinal))
                {
                    continue;
                }
                return assignment.Role == DirectControllerRole.OfficialBase
                    ? service.IsVerifiedOfficial
                    : service.IsOwned;
            }
            return false;
        }

        private static bool CanUseSavedAssignment(
            DirectControllerAssignment assignment,
            IList<DirectControllerServiceInventoryItem> services,
            IList<TcpListenerSnapshotItem> listeners)
        {
            int serviceMatches = 0;
            for (int index = 0; index < services.Count; index++)
            {
                DirectControllerServiceInventoryItem service = services[index];
                if (service == null || !string.Equals(
                        Trim(service.ServiceName),
                        assignment.ServiceName,
                        StringComparison.Ordinal))
                {
                    continue;
                }
                serviceMatches++;
                if (assignment.Role == DirectControllerRole.OfficialBase)
                {
                    if (!service.IsVerifiedOfficial)
                    {
                        return false;
                    }
                }
                else if (!service.IsOwned ||
                    (!string.IsNullOrWhiteSpace(service.KktSerial) &&
                     !string.Equals(
                         Trim(service.KktSerial),
                         assignment.KktSerial,
                         StringComparison.Ordinal)))
                {
                    return false;
                }
            }
            if (assignment.Role == DirectControllerRole.OfficialBase && serviceMatches != 1)
            {
                return false;
            }
            if (assignment.Role == DirectControllerRole.DirectClone && serviceMatches > 1)
            {
                return false;
            }

            for (int index = 0; index < listeners.Count; index++)
            {
                TcpListenerSnapshotItem listener = listeners[index];
                if (listener == null || !UsesPort(assignment, listener.Port))
                {
                    continue;
                }
                if (!listener.IsOwnerVerified || !string.Equals(
                        Trim(listener.OwnerServiceName),
                        assignment.ServiceName,
                        StringComparison.Ordinal))
                {
                    return false;
                }
            }
            return true;
        }

        private static int AllocateOrdinal(
            ICollection<int> reservedOrdinals,
            IList<DirectControllerServiceInventoryItem> services,
            IList<TcpListenerSnapshotItem> listeners)
        {
            for (int ordinal = 1; ordinal <= DirectControllerIdentity.MaximumOrdinal; ordinal++)
            {
                if (reservedOrdinals.Contains(ordinal) ||
                    HasServiceNameConflict(ordinal, services) ||
                    HasPortConflict(ordinal, listeners))
                {
                    continue;
                }
                return ordinal;
            }
            return 0;
        }

        private static bool HasServiceNameConflict(
            int ordinal,
            IList<DirectControllerServiceInventoryItem> services)
        {
            string expected = DirectControllerIdentity.ServiceNameForOrdinal(ordinal);
            int matches = 0;
            for (int index = 0; index < services.Count; index++)
            {
                DirectControllerServiceInventoryItem item = services[index];
                if (item != null && string.Equals(
                        Trim(item.ServiceName),
                        expected,
                        StringComparison.Ordinal))
                {
                    matches++;
                    if (ordinal == 1 && item.IsVerifiedOfficial && matches == 1)
                    {
                        continue;
                    }
                    return true;
                }
            }
            return ordinal == 1 ? matches != 1 : matches != 0;
        }

        private static bool HasPortConflict(
            int ordinal,
            IList<TcpListenerSnapshotItem> listeners)
        {
            int grpc = DirectControllerIdentity.GrpcPortForOrdinal(ordinal);
            int rest = DirectControllerIdentity.RestPortForOrdinal(ordinal);
            for (int index = 0; index < listeners.Count; index++)
            {
                TcpListenerSnapshotItem listener = listeners[index];
                if (listener != null &&
                    (listener.Port == grpc || listener.Port == rest))
                {
                    return true;
                }
            }
            return false;
        }

        private static DirectControllerAssignment CreateAssignment(
            LmGatewayKkt kkt,
            int ordinal,
            LmGatewayTarget target)
        {
            return new DirectControllerAssignment
            {
                KktSerial = kkt.KktSerial,
                KktInn = kkt.KktInn,
                Ordinal = ordinal,
                Role = DirectControllerIdentity.RoleForOrdinal(ordinal),
                ServiceName = DirectControllerIdentity.ServiceNameForOrdinal(ordinal),
                GrpcPort = DirectControllerIdentity.GrpcPortForOrdinal(ordinal),
                RestPort = DirectControllerIdentity.RestPortForOrdinal(ordinal),
                TargetLocalModulePort = target.Port,
                TargetLocalModuleAddress = target.Address
            };
        }

        private static DirectControllerAssignment Copy(DirectControllerAssignment source)
        {
            return new DirectControllerAssignment
            {
                KktSerial = Trim(source.KktSerial),
                KktInn = Trim(source.KktInn),
                Ordinal = source.Ordinal,
                Role = source.Role,
                ServiceName = Trim(source.ServiceName),
                GrpcPort = source.GrpcPort,
                RestPort = source.RestPort,
                TargetLocalModulePort = source.TargetLocalModulePort,
                TargetLocalModuleAddress = Trim(source.TargetLocalModuleAddress)
            };
        }

        private static void SortAssignments(IList<DirectControllerAssignment> source)
        {
            List<DirectControllerAssignment> result =
                new List<DirectControllerAssignment>(source);
            result.Sort(delegate(
                DirectControllerAssignment left,
                DirectControllerAssignment right)
            {
                return left.Ordinal.CompareTo(right.Ordinal);
            });
            source.Clear();
            for (int index = 0; index < result.Count; index++)
            {
                source.Add(result[index]);
            }
        }

        private static bool HasVerifiedSavedBase(
            IList<DirectControllerAssignment> saved,
            IList<DirectControllerServiceInventoryItem> services,
            IList<TcpListenerSnapshotItem> listeners)
        {
            if (saved == null) return false;
            for (int index = 0; index < saved.Count; index++)
            {
                DirectControllerAssignment assignment = saved[index];
                if (IsCanonical(assignment) && assignment.Ordinal == 1 &&
                    CanUseSavedAssignment(assignment, services, listeners))
                {
                    return true;
                }
            }
            return false;
        }

        private static bool ContainsCurrentBase(
            IList<DirectControllerAssignment> assignments)
        {
            for (int index = 0; index < assignments.Count; index++)
            {
                if (assignments[index] != null && assignments[index].Ordinal == 1)
                {
                    return true;
                }
            }
            return false;
        }

        private static bool IsTargetKey(string key)
        {
            return IsInn(key) || (key.StartsWith(KktTargetPrefix, StringComparison.Ordinal) &&
                IsAsciiDigits(key.Substring(KktTargetPrefix.Length), 14));
        }

        private static bool IsTargetPort(int port)
        {
            return port >= 1024 && port <= 65535 && !DirectControllerIdentity.IsControllerPort(port);
        }

        private static bool UsesPort(DirectControllerAssignment assignment, int port)
        {
            return assignment.GrpcPort == port || assignment.RestPort == port;
        }

        private static bool IsInn(string value)
        {
            return IsAsciiDigits(value, 10) || IsAsciiDigits(value, 12);
        }

        private static bool IsAsciiDigits(string value, int length)
        {
            if (value == null || value.Length != length)
            {
                return false;
            }
            for (int index = 0; index < value.Length; index++)
            {
                if (value[index] < '0' || value[index] > '9')
                {
                    return false;
                }
            }
            return true;
        }

        private static string Trim(string value)
        {
            return value == null ? string.Empty : value.Trim();
        }
    }
}
