using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using EsmTspiot.Shared.Models;
using EsmTspiot.Shared.Validation;

namespace EsmTspiot.Shared.Services
{
    public sealed class BulkRegistrationWorkflow
    {
        private const int MaximumTransientAttempts = 3;
        // Агент-сервис ДККТ после перезагрузки поднимается позже экземпляров
        // ЕСМ. Полевой прогон 2026-09-04: три попытки за шесть секунд не
        // дождались его, и исправная ККТ молча выпала из плана вместе со
        // своим контроллером и ЛМ.
        private const int MaximumDkktAgentAttempts = 10;
        private const int MaximumRegistrationConfirmationAttempts = 30;
        private static readonly TimeSpan RetryDelay = TimeSpan.FromSeconds(2);

        private readonly ITspiotApiClient _api;
        private readonly Func<TimeSpan, CancellationToken, Task> _delay;

        public BulkRegistrationWorkflow(ITspiotApiClient api)
            : this(api, delegate(TimeSpan delay, CancellationToken token) { return Task.Delay(delay, token); })
        {
        }

        public BulkRegistrationWorkflow(
            ITspiotApiClient api,
            Func<TimeSpan, CancellationToken, Task> delay)
        {
            if (api == null)
            {
                throw new ArgumentNullException("api");
            }
            if (delay == null)
            {
                throw new ArgumentNullException("delay");
            }

            _api = api;
            _delay = delay;
        }

        public async Task<BulkRegistrationDiscovery> DiscoverAsync(
            string baseUrl,
            string dkktPort,
            Action<BulkRegistrationProgress> progress,
            CancellationToken cancellationToken)
        {
            ApiResponse instancesResponse = await _api.GetInstancesAsync(baseUrl, cancellationToken);
            Report(progress, 0, 0, string.Empty, "Получение экземпляров", string.Empty, instancesResponse);
            if (!instancesResponse.IsSuccess)
            {
                return FailedDiscovery(
                    "Не удалось получить список экземпляров ЕСМ/ТС ПИоТ.");
            }

            IList<KktInstanceInfo> instances;
            if (!InstanceInfoParser.TryParse(instancesResponse, out instances))
            {
                return FailedDiscovery(
                    "Ответ /api/v1/instances/info не соответствует ожидаемому контракту.");
            }

            ApiResponse devicesResponse = await _api.GetDkktListAsync(baseUrl, cancellationToken);
            Report(progress, 0, 0, string.Empty, "Получение физических ККТ", string.Empty, devicesResponse);
            if (!devicesResponse.IsSuccess)
            {
                return FailedDiscovery(
                    "Не удалось получить список физических ККТ.");
            }

            IList<DkktDeviceInfo> devices;
            if (!DkktListParser.TryParse(devicesResponse, out devices))
            {
                return FailedDiscovery(
                    "Ответ /api/v1/dkktList не соответствует ожидаемому контракту.");
            }

            return await BuildDiscoveryAsync(
                baseUrl,
                dkktPort,
                instances,
                devices,
                progress,
                cancellationToken);
        }

        public async Task<BulkRegistrationDiscovery> DiscoverFromDevicesAsync(
            string baseUrl,
            string dkktPort,
            IList<DkktDeviceInfo> devices,
            Action<BulkRegistrationProgress> progress,
            CancellationToken cancellationToken,
            IDictionary<string, ApiResponse> connectedReads = null)
        {
            if (devices == null) throw new ArgumentNullException("devices");
            ApiResponse instancesResponse = await _api.GetInstancesAsync(
                baseUrl,
                cancellationToken);
            Report(
                progress,
                0,
                0,
                string.Empty,
                "Получение экземпляров для VCOM-плана",
                string.Empty,
                instancesResponse);
            if (!instancesResponse.IsSuccess)
            {
                return FailedDiscovery(
                    "Не удалось получить список экземпляров ЕСМ/ТС ПИоТ.");
            }

            IList<KktInstanceInfo> instances;
            if (!InstanceInfoParser.TryParse(instancesResponse, out instances))
            {
                return FailedDiscovery(
                    "Ответ /api/v1/instances/info не соответствует ожидаемому контракту.");
            }
            return await BuildDiscoveryAsync(
                baseUrl,
                dkktPort,
                instances,
                devices,
                progress,
                cancellationToken, connectedReads);
        }

        private async Task<BulkRegistrationDiscovery> BuildDiscoveryAsync(
            string baseUrl,
            string dkktPort,
            IList<KktInstanceInfo> instances,
            IList<DkktDeviceInfo> devices,
            Action<BulkRegistrationProgress> progress,
            CancellationToken cancellationToken,
            IDictionary<string, ApiResponse> connectedReads = null)
        {
            BulkRegistrationDiscovery discovery = new BulkRegistrationDiscovery { Instances = instances };

            for (int deviceIndex = 0; deviceIndex < devices.Count; deviceIndex++)
            {
                discovery.ObservedDevices.Add(devices[deviceIndex]);
            }

            BulkKktRegistrationPlan plan = BulkKktRegistrationPlanner.Build(baseUrl, dkktPort, devices, instances);
            discovery.Plan = plan;

            for (int i = 0; i < plan.DuplicateDevices.Count; i++)
            {
                discovery.InitialResults.Add(new BulkKktRegistrationResult
                {
                    KktSerial = plan.DuplicateDevices[i].KktSerial,
                    Status = BulkKktRegistrationStatus.InvalidData,
                    Details = "дубликат серийного номера в ответе /api/v1/dkktList"
                });
            }

            for (int i = 0; i < plan.Items.Count; i++)
            {
                discovery.Items.Add(new BulkRegistrationWorkItem
                {
                    Item = plan.Items[i],
                    RequiresAdd = true
                });
            }

            for (int i = 0; i < plan.ExistingDevices.Count; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                DkktDeviceInfo device = plan.ExistingDevices[i];
                string serial = (device.KktSerial ?? string.Empty).Trim();
                KktInstanceInfo instance = FindInstance(instances, serial);
                ApiResponse detailResponse;
                if (connectedReads == null || !connectedReads.TryGetValue(serial, out detailResponse))
                    detailResponse = await GetInstanceDetailsWithRetry(
                        baseUrl, serial, i + 1, plan.ExistingDevices.Count, progress, cancellationToken);

                KktInstanceDetails details;
                if (detailResponse.IsSuccess && InstanceDetailsParser.TryParse(detailResponse.ResponseBody, out details))
                {
                    BulkRegistrationWorkItem work = CreateResumeWorkItem(baseUrl, dkktPort, device, instance);
                    BulkKktRegistrationResult conflict = CheckRegistrationIdentity(work.Item.Input, details);
                    if (conflict != null)
                    {
                        discovery.InitialResults.Add(conflict);
                    }
                    else if (details.IsRegistered)
                    {
                        discovery.InitialResults.Add(new BulkKktRegistrationResult
                        {
                            KktSerial = serial,
                            Status = BulkKktRegistrationStatus.AlreadyExists,
                            Details = "regData получены"
                        });
                    }
                    else
                    {
                        discovery.Items.Add(work);
                        await ReadSettingsForDiagnostics(baseUrl, serial, progress, cancellationToken);
                    }
                }
                else
                {
                    await ReadSettingsForDiagnostics(baseUrl, serial, progress, cancellationToken);
                    discovery.InitialResults.Add(new BulkKktRegistrationResult
                    {
                        KktSerial = serial,
                        Status = BulkKktRegistrationStatus.InspectionFailed,
                        Details = DescribeInspectionFailure(detailResponse)
                    });
                }
            }

            return discovery;
        }

        private static BulkRegistrationDiscovery FailedDiscovery(string message)
        {
            return new BulkRegistrationDiscovery { ErrorMessage = message };
        }

        public async Task<BulkRegistrationOutcome> ExecuteAsync(
            BulkRegistrationDiscovery discovery,
            Action<BulkRegistrationProgress> progress,
            CancellationToken cancellationToken)
        {
            if (discovery == null)
            {
                throw new ArgumentNullException("discovery");
            }

            BulkRegistrationOutcome outcome = new BulkRegistrationOutcome();
            CopyResults(discovery.InitialResults, outcome.Results);
            if (!discovery.IsValid)
            {
                return outcome;
            }

            for (int i = 0; i < discovery.Items.Count; i++)
            {
                if (cancellationToken.IsCancellationRequested)
                {
                    outcome.Cancelled = true;
                    AddCancelledResults(discovery.Items, i, outcome.Results);
                    break;
                }

                BulkRegistrationWorkItem workItem = discovery.Items[i];
                BulkKktRegistrationItem item = workItem.Item;
                string serial = item.Input.KktSerial;
                try
                {
                    outcome.Results.Add(await ExecuteItemAsync(
                        workItem,
                        i + 1,
                        discovery.Items.Count,
                        progress,
                        cancellationToken));
                }
                catch (OperationCanceledException)
                {
                    outcome.Cancelled = true;
                    outcome.Results.Add(new BulkKktRegistrationResult
                    {
                        KktSerial = serial,
                        Status = BulkKktRegistrationStatus.Cancelled,
                        Details = "операция прервана; проверьте фактическое состояние экземпляра"
                    });
                    AddCancelledResults(discovery.Items, i + 1, outcome.Results);
                    break;
                }
            }

            return outcome;
        }

        public async Task<BulkKktRegistrationResult> ExecuteItemAsync(
            BulkRegistrationWorkItem workItem,
            int current,
            int total,
            Action<BulkRegistrationProgress> progress,
            CancellationToken cancellationToken)
        {
            if (workItem == null || workItem.Item == null ||
                workItem.Item.Input == null ||
                workItem.Item.Validation == null)
            {
                throw new ArgumentException(
                    "Строка плана регистрации не задана.",
                    "workItem");
            }
            if (current < 1 || total < current)
            {
                throw new ArgumentOutOfRangeException("current");
            }

            cancellationToken.ThrowIfCancellationRequested();
            BulkKktRegistrationItem item = workItem.Item;
            string serial = item.Input.KktSerial;
            Report(
                progress,
                current,
                total,
                serial,
                "Начало",
                string.Empty,
                null);
            if (!item.Validation.IsValid)
            {
                return new BulkKktRegistrationResult
                {
                    KktSerial = serial,
                    Status = BulkKktRegistrationStatus.InvalidData,
                    Details = item.Validation.JoinMessages()
                };
            }

            if (workItem.RequiresAdd)
            {
                ApiResponse addResponse = await SendAddWithRetry(
                    item,
                    current,
                    total,
                    progress,
                    cancellationToken);
                bool canInspectCreatedInstance = addResponse.IsSuccess || addResponse.IsConnectionFailure ||
                    TspiotErrorDecoder.ContainsErrorCode(
                        addResponse.ResponseBody,
                        1010);
                if (!canInspectCreatedInstance)
                {
                    return new BulkKktRegistrationResult
                    {
                        KktSerial = serial,
                        Status = BulkKktRegistrationStatus.AddFailed,
                        Details = Describe(addResponse)
                    };
                }

                KktInstanceDetails createdDetails = await ReadInstanceAfterAddAsync(
                    item.Input.BaseUrl,
                    serial,
                    current,
                    total,
                    progress,
                    cancellationToken);
                if (createdDetails == null)
                {
                    if (addResponse.IsConnectionFailure) return UnknownWriteOutcome(serial, "POST");
                    return new BulkKktRegistrationResult
                    {
                        KktSerial = serial,
                        Status = BulkKktRegistrationStatus.InspectionFailed,
                        Details =
                            "POST выполнен, но готовность экземпляра не подтверждена; PUT пропущен"
                    };
                }
                BulkKktRegistrationResult conflict = CheckRegistrationIdentity(item.Input, createdDetails);
                if (conflict != null) return conflict;
                if (createdDetails.IsRegistered)
                {
                    return new BulkKktRegistrationResult
                    {
                        KktSerial = serial,
                        Status = BulkKktRegistrationStatus.Registered,
                        Details = "Регистрация подтверждена чтением ЕСМ после POST"
                    };
                }
            }

            ApiResponse registerResponse = await SendRegisterWithRetry(
                item,
                current,
                total,
                progress,
                cancellationToken);
            if (registerResponse.IsSuccess || registerResponse.IsConnectionFailure)
            {
                return await ConfirmRegistrationAfterPutAsync(
                    item.Input,
                    registerResponse.IsConnectionFailure,
                    workItem.RequiresAdd
                        ? BulkKktRegistrationStatus.Registered
                        : BulkKktRegistrationStatus.RecoveredRegistration,
                    current,
                    total,
                    progress,
                    cancellationToken);
            }
            return new BulkKktRegistrationResult
            {
                KktSerial = serial,
                Status = BulkKktRegistrationStatus.RegistrationFailed,
                Details = Describe(registerResponse)
            };
        }

        public async Task<BulkKktRegistrationResult>
            ConfirmRegistrationAfterPutAsync(
                TspiotFormInput input,
                bool responseLost,
                BulkKktRegistrationStatus successStatus,
                int current,
                int total,
                Action<BulkRegistrationProgress> progress,
                CancellationToken cancellationToken)
        {
            string serial = input.KktSerial;
            for (int attempt = 1;
                attempt <= MaximumRegistrationConfirmationAttempts;
                attempt++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                ApiResponse response = await _api.GetInstanceAsync(
                    input.BaseUrl,
                    serial,
                    cancellationToken);
                Report(
                    progress,
                    current,
                    total,
                    serial,
                    "Подтверждение регистрации",
                    "Проверка " + attempt.ToString(),
                    response);

                KktInstanceDetails details;
                if (response.IsSuccess &&
                    InstanceDetailsParser.TryParse(response.ResponseBody, out details))
                {
                    if (details.HasCompleteRegistrationData)
                    {
                        BulkKktRegistrationResult conflict = CheckRegistrationIdentity(input, details);
                        if (conflict != null) return conflict;
                    }
                    if (details.IsRegistered && details.HasCompleteRegistrationData)
                    {
                        return new BulkKktRegistrationResult
                        {
                            KktSerial = serial,
                            Status = successStatus,
                            Details = "регистрация подтверждена read-back ЕСМ"
                        };
                    }
                }

                if (attempt < MaximumRegistrationConfirmationAttempts)
                {
                    await _delay(RetryDelay, cancellationToken);
                }
            }

            if (responseLost) return UnknownWriteOutcome(serial, "PUT");
            return new BulkKktRegistrationResult
            {
                KktSerial = serial,
                Status = BulkKktRegistrationStatus.RegistrationFailed,
                Details =
                    "ЕСМ принял PUT, но регистрация не подтверждена read-back за 60 секунд"
            };
        }

        private static BulkKktRegistrationResult UnknownWriteOutcome(string serial, string method)
        {
            return new BulkKktRegistrationResult
            {
                KktSerial = serial,
                Status = BulkKktRegistrationStatus.UnknownWriteOutcome,
                Details = "Ответ на " + method + " потерян. Чтение ЕСМ не подтвердило результат. Повторите поиск ККТ перед дальнейшими действиями."
            };
        }

        private async Task<ApiResponse> SendAddWithRetry(
            BulkKktRegistrationItem item,
            int current,
            int total,
            Action<BulkRegistrationProgress> progress,
            CancellationToken cancellationToken)
        {
            ApiResponse response = null;
            for (int attempt = 1; attempt <= MaximumTransientAttempts; attempt++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                response = await _api.AddInstanceAsync(
                    item.Input.BaseUrl,
                    TspiotInputValidator.CreateAddRequest(item.Input),
                    cancellationToken);
                Report(progress, current, total, item.Input.KktSerial, "Добавление экземпляра",
                    "Попытка " + attempt.ToString(), response);
                if (response.IsSuccess || !IsRetryableVendorFailure(response))
                {
                    return response;
                }

                if (attempt < MaximumTransientAttempts)
                {
                    await _delay(RetryDelay, cancellationToken);
                }
            }

            return response;
        }

        private async Task<ApiResponse> SendRegisterWithRetry(
            BulkKktRegistrationItem item,
            int current,
            int total,
            Action<BulkRegistrationProgress> progress,
            CancellationToken cancellationToken)
        {
            ApiResponse response = null;
            for (int attempt = 1; attempt <= MaximumTransientAttempts; attempt++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                response = await _api.RegisterInstanceAsync(
                    item.Input.BaseUrl,
                    TspiotInputValidator.CreateRegisterRequest(item.Input),
                    cancellationToken);
                Report(progress, current, total, item.Input.KktSerial, "Регистрация",
                    "Попытка " + attempt.ToString(), response);
                if (response.IsSuccess || !IsRetryableVendorFailure(response))
                {
                    return response;
                }

                if (attempt < MaximumTransientAttempts)
                {
                    await _delay(RetryDelay, cancellationToken);
                }
            }

            return response;
        }

        // Экземпляр ЕСМ, только что перезапущенный после смены конфигурации
        // контроллера, какое-то время отвечает 2003 «Невозможно подключиться
        // к Агенту-сервису ДККТ». Одна такая осечка не должна выбрасывать ККТ
        // из плана: если агент действительно не поднят, повтор это подтвердит.
        private static bool IsRetryableVendorFailure(ApiResponse response)
        {
            return response != null && !response.IsConnectionFailure &&
                (TspiotErrorDecoder.ContainsErrorCode(response.ResponseBody, 1013) ||
                    IsDkktAgentFailure(response));
        }

        private static bool IsDkktAgentFailure(ApiResponse response)
        {
            return response != null &&
                TspiotErrorDecoder.ContainsErrorCode(response.ResponseBody, 2003);
        }

        // Экземпляр при этом жив: на /api/v1/settings он отвечает как обычно,
        // и в журнале оставалась строка про «состояние regData», по которой
        // причину было не найти.
        private static string DescribeInspectionFailure(ApiResponse response)
        {
            if (IsDkktAgentFailure(response))
            {
                return "экземпляр ЕСМ не подключается к Агенту-сервису ДККТ " +
                    "(error 2003); проверьте службу агента ДККТ и подключение " +
                    "ККТ, затем повторите настройку";
            }
            return "detail-запрос не подтвердил состояние regData";
        }

        private async Task<ApiResponse> GetInstanceDetailsWithRetry(
            string baseUrl,
            string serial,
            int current,
            int total,
            Action<BulkRegistrationProgress> progress,
            CancellationToken cancellationToken)
        {
            ApiResponse response = null;
            int attempt = 0;
            while (true)
            {
                attempt++;
                cancellationToken.ThrowIfCancellationRequested();
                response = await _api.GetInstanceAsync(baseUrl, serial, cancellationToken);
                Report(
                    progress,
                    current,
                    total,
                    serial,
                    "Проверка регистрации",
                    "Попытка " + attempt.ToString(),
                    response);
                if (response.IsSuccess || (!response.IsConnectionFailure && !IsRetryableVendorFailure(response)))
                {
                    return response;
                }

                // Агента ДККТ ждём дольше прочих осечек: он поднимается сам,
                // а без него ККТ выпадает из контура целиком.
                int limit = IsDkktAgentFailure(response)
                    ? MaximumDkktAgentAttempts
                    : MaximumTransientAttempts;
                if (attempt >= limit)
                {
                    return response;
                }

                await _delay(RetryDelay, cancellationToken);
            }
        }

        public async Task<KktInstanceDetails> ReadInstanceAfterAddAsync(
            string baseUrl,
            string serial,
            int current,
            int total,
            Action<BulkRegistrationProgress> progress,
            CancellationToken cancellationToken)
        {
            for (int attempt = 1; attempt <= MaximumTransientAttempts; attempt++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                ApiResponse response = await _api.GetInstanceAsync(baseUrl, serial, cancellationToken);
                Report(progress, current, total, serial, "Ожидание службы",
                    "Проверка " + attempt.ToString(), response);
                KktInstanceDetails details;
                if (response.IsSuccess && InstanceDetailsParser.TryParse(response.ResponseBody, out details))
                {
                    return details;
                }

                if (attempt < MaximumTransientAttempts)
                {
                    await _delay(RetryDelay, cancellationToken);
                }
            }

            return null;
        }

        private static BulkKktRegistrationResult CheckRegistrationIdentity(
            TspiotFormInput input, KktInstanceDetails details)
        {
            if (details.HasCompleteRegistrationData)
            {
                KktRegistrationData data = details.RegistrationData;
                return BulkKktRegistrationResult.CheckIdentity(input.KktSerial, input.FnSerial, input.KktInn,
                    data.KktSerial, data.FnSerial, data.KktInn);
            }
            return !details.IsRegistered ? null : new BulkKktRegistrationResult
            {
                KktSerial = input.KktSerial, Status = BulkKktRegistrationStatus.InspectionFailed,
                Details = "ЕСМ сообщает о регистрации, но не вернул реквизиты ККТ в regData."
            };
        }

        private async Task ReadSettingsForDiagnostics(
            string baseUrl,
            string serial,
            Action<BulkRegistrationProgress> progress,
            CancellationToken cancellationToken)
        {
            ApiResponse settingsResponse = await _api.GetSettingsAsync(baseUrl, serial, cancellationToken);
            Report(progress, 0, 0, serial, "Диагностика настроек", "GET settings", settingsResponse);
        }

        private static BulkRegistrationWorkItem CreateResumeWorkItem(
            string baseUrl,
            string dkktPort,
            DkktDeviceInfo device,
            KktInstanceInfo instance)
        {
            string port = instance == null ? string.Empty : instance.Port;
            string softPort = instance == null ? string.Empty : instance.SoftPort;
            int portNumber;
            int softPortNumber;
            if (!int.TryParse(port, out portNumber) || portNumber < 1 || portNumber > 65535)
            {
                port = TspiotDefaults.Port;
                portNumber = int.Parse(port);
            }
            if (!int.TryParse(softPort, out softPortNumber) || softPortNumber < 1 || softPortNumber > 65535)
            {
                softPort = (portNumber + 1000).ToString();
            }

            TspiotFormInput input = new TspiotFormInput
            {
                BaseUrl = baseUrl,
                KktSerial = (device.KktSerial ?? string.Empty).Trim(),
                FnSerial = (device.FnSerial ?? string.Empty).Trim(),
                KktInn = (device.KktInn ?? string.Empty).Trim(),
                Port = port,
                SoftPort = softPort,
                DkktPort = dkktPort
            };

            return new BulkRegistrationWorkItem
            {
                RequiresAdd = false,
                Item = new BulkKktRegistrationItem
                {
                    Device = device,
                    Input = input,
                    Validation = TspiotInputValidator.ValidatePut(input, true)
                }
            };
        }

        private static KktInstanceInfo FindInstance(IList<KktInstanceInfo> instances, string serial)
        {
            for (int i = 0; i < instances.Count; i++)
            {
                if (string.Equals(instances[i].Id, serial, StringComparison.OrdinalIgnoreCase))
                {
                    return instances[i];
                }
            }

            return null;
        }

        private static void AddCancelledResults(
            IList<BulkRegistrationWorkItem> items,
            int startIndex,
            IList<BulkKktRegistrationResult> results)
        {
            for (int i = startIndex; i < items.Count; i++)
            {
                results.Add(new BulkKktRegistrationResult
                {
                    KktSerial = items[i].Item.Input.KktSerial,
                    Status = BulkKktRegistrationStatus.Cancelled,
                    Details = "запросы не выполнялись"
                });
            }
        }

        private static void CopyResults(
            IList<BulkKktRegistrationResult> source,
            IList<BulkKktRegistrationResult> target)
        {
            for (int i = 0; i < source.Count; i++)
            {
                target.Add(source[i]);
            }
        }

        private static string Describe(ApiResponse response)
        {
            if (response == null)
            {
                return "ответ отсутствует";
            }

            return "HTTP " + response.StatusCode.ToString() + "; " + (response.DecodedMessage ?? string.Empty);
        }

        private static void Report(
            Action<BulkRegistrationProgress> progress,
            int current,
            int total,
            string serial,
            string stage,
            string message,
            ApiResponse response)
        {
            if (progress == null)
            {
                return;
            }

            progress(new BulkRegistrationProgress
            {
                Current = current,
                Total = total,
                KktSerial = serial,
                Stage = stage,
                Message = message,
                Response = response
            });
        }
    }
}
