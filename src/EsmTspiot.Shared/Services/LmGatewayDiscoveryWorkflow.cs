using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using EsmTspiot.Shared.Logging;
using EsmTspiot.Shared.Models;

namespace EsmTspiot.Shared.Services
{
    public sealed class LmGatewayDiscoveryWorkflow
    {
        private readonly ITspiotApiClient _apiClient;

        public LmGatewayDiscoveryWorkflow(ITspiotApiClient apiClient)
        {
            if (apiClient == null)
            {
                throw new ArgumentNullException("apiClient");
            }

            _apiClient = apiClient;
        }

        public async Task<LmGatewayDiscovery> DiscoverAsync(
            string baseUrl,
            Action<LmGatewayProgress> progress,
            CancellationToken cancellationToken,
            string instanceIdFilter = null, IDictionary<string, ApiResponse> connectedReads = null)
        {
            LmGatewayDiscovery discovery = new LmGatewayDiscovery();
            cancellationToken.ThrowIfCancellationRequested();

            ApiResponse instancesResponse = await _apiClient.GetInstancesAsync(
                baseUrl,
                cancellationToken).ConfigureAwait(false);
            discovery.EsmReachable = ApiResponse.HasHttpResponse(instancesResponse);
            if (instancesResponse == null || !instancesResponse.IsSuccess)
            {
                discovery.ErrorMessage = "Не удалось получить список экземпляров ККТ из ЕСМ.";
                return discovery;
            }

            IList<KktInstanceInfo> instances;
            if (!InstanceInfoParser.TryParse(instancesResponse, out instances))
            {
                discovery.ErrorMessage = "ЕСМ вернул некорректный список экземпляров ККТ.";
                return discovery;
            }

            discovery.Instances = instances;
            for (int index = 0; index < instances.Count; index++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                KktInstanceInfo instance = instances[index];
                string instanceId = (instance.Id ?? string.Empty).Trim();
                if (instanceIdFilter != null && instanceId != instanceIdFilter) continue;
                ReportProgress(progress, index + 1, instances.Count, instanceId, "Чтение данных ККТ");

                ApiResponse detailResponse;
                if (connectedReads == null || !connectedReads.TryGetValue(instanceId, out detailResponse))
                    detailResponse = await _apiClient.GetInstanceAsync(baseUrl, instanceId, cancellationToken).ConfigureAwait(false);
                discovery.EsmReachable = ApiResponse.HasHttpResponse(detailResponse);
                if (detailResponse == null || !detailResponse.IsSuccess)
                {
                    discovery.HasReadFailures = true;
                    AddIssue(discovery, instance, "Не удалось получить данные экземпляра ККТ из ЕСМ. " +
                        (detailResponse == null ? string.Empty : SensitiveDataMasker.Mask(
                            string.IsNullOrWhiteSpace(detailResponse.DecodedMessage)
                                ? TspiotErrorDecoder.Decode(detailResponse.StatusCode, detailResponse.ResponseBody)
                                : detailResponse.DecodedMessage)),
                        dkktUnavailable: detailResponse != null && TspiotErrorDecoder.ContainsErrorCode(detailResponse.ResponseBody, 2003));
                    continue;
                }

                KktInstanceDetails details;
                if (!InstanceDetailsParser.TryParse(detailResponse.ResponseBody, out details))
                {
                    discovery.HasReadFailures = true;
                    AddIssue(discovery, instance, "ЕСМ вернул некорректные данные экземпляра ККТ." +
                        TspiotErrorDecoder.DescribeResponseBody(detailResponse.ResponseBody));
                    continue;
                }

                if (!details.HasCompleteRegistrationData)
                {
                    AddIssue(discovery, instance, "Экземпляр ККТ не зарегистрирован полностью и исключён из привязки ЛМ.", !details.IsRegistered);
                    continue;
                }

                KktRegistrationData registration = details.RegistrationData;
                string kktSerial = (registration.KktSerial ?? string.Empty).Trim();
                if (!string.Equals(instanceId, kktSerial, StringComparison.Ordinal))
                {
                    AddIssue(discovery, instance, "Серийный номер зарегистрированной ККТ не совпадает с идентификатором экземпляра ЕСМ.");
                    continue;
                }

                string softPort = (instance.SoftPort ?? string.Empty).Trim();
                int portNumber;
                if (!int.TryParse(softPort, out portNumber) || portNumber < 1 || portNumber > 65535)
                    softPort = (details.ClientPort ?? string.Empty).Trim();

                discovery.Items.Add(new LmGatewayKkt
                {
                    InstanceId = instanceId,
                    EsmVersion = details.Version,
                    RegistrationConfirmed = details.IsRegistered,
                    KktSerial = kktSerial,
                    KktInn = (registration.KktInn ?? string.Empty).Trim(),
                    FnSerial = (registration.FnSerial ?? string.Empty).Trim(),
                    Port = (instance.Port ?? string.Empty).Trim(),
                    SoftPort = softPort,
                    DkktPort = (instance.DkktPort ?? string.Empty).Trim(),
                    ServiceState = (instance.ServiceState ?? string.Empty).Trim()
                });
            }

            return discovery;
        }

        private static void AddIssue(LmGatewayDiscovery discovery, KktInstanceInfo instance, string message,
            bool canCompleteRegistration = false, bool dkktUnavailable = false)
        {
            discovery.Issues.Add(new LmGatewayDiscoveryIssue
            {
                InstanceId = (instance.Id ?? string.Empty).Trim(),
                Instance = instance,
                CanCompleteRegistration = canCompleteRegistration,
                DkktUnavailable = dkktUnavailable,
                Message = message
            });
        }

        private static void ReportProgress(
            Action<LmGatewayProgress> progress,
            int current,
            int total,
            string instanceId,
            string message)
        {
            if (progress == null)
            {
                return;
            }

            progress(new LmGatewayProgress
            {
                Current = current,
                Total = total,
                InstanceId = instanceId,
                Stage = "Обнаружение",
                Message = message
            });
        }
    }
}
