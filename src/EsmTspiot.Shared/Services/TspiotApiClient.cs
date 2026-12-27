using System;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Runtime.Serialization;
using System.Security.Authentication;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Xml;
using EsmTspiot.Shared.Logging;
using EsmTspiot.Shared.Models;

namespace EsmTspiot.Shared.Services
{
    public sealed class LmInitializationNotSentException : InvalidOperationException
    {
        public LmInitializationNotSentException(string message) : base(message)
        {
        }
    }

    public interface ITspiotApiClientWithLmInitializationBudget
    {
        Task<ApiResponse> InitializeLmAsync(string baseUrl, string id, CancellationToken cancellationToken,
            CancellationToken preRequestCancellationToken, Func<bool> canSend, string expectedController);
    }

    public sealed class TspiotApiClient : ITspiotApiClient, ITspiotApiClientWithLmInitializationBudget
    {
        private readonly HttpClient _httpClient;
        private readonly HttpClient _noRedirectClient;
        private static readonly HttpClient NoRedirectTransport =
            new HttpClient(new HttpClientHandler { AllowAutoRedirect = false })
            { Timeout = System.Threading.Timeout.InfiniteTimeSpan };

        // Чтение отвечает быстро. Создание экземпляра и регистрация ККТ ЕСМ
        // выполняет с обращением к внешним сервисам: на кассе клиента это
        // заняло больше 30 с, запрос объявлялся неудачным, а ЕСМ доделывал
        // его уже после повтора.
        private static readonly TimeSpan ReadTimeout = TimeSpan.FromSeconds(30);
        private static readonly TimeSpan WriteTimeout = TimeSpan.FromSeconds(120);

        public TspiotApiClient()
        {
            _httpClient = new HttpClient();
            _noRedirectClient = NoRedirectTransport;
            _httpClient.Timeout = System.Threading.Timeout.InfiniteTimeSpan;
        }

        public TspiotApiClient(HttpClient httpClient)
        {
            if (httpClient == null)
            {
                throw new ArgumentNullException("httpClient");
            }

            _httpClient = httpClient;
            _noRedirectClient = httpClient;
        }

        public Task<ApiResponse> GetInstancesAsync(string baseUrl)
        {
            return GetInstancesAsync(baseUrl, CancellationToken.None);
        }

        public Task<ApiResponse> GetInstancesAsync(string baseUrl, CancellationToken cancellationToken)
        {
            return SendAsync("GET", BuildUrl(baseUrl, TspiotDefaults.InstancesInfoPath), null, null,
                cancellationToken, operation: "GetInstances");
        }

        public Task<ApiResponse> GetDkktListAsync(string baseUrl)
        {
            return GetDkktListAsync(baseUrl, CancellationToken.None);
        }

        public Task<ApiResponse> GetDkktListAsync(string baseUrl, CancellationToken cancellationToken)
        {
            return SendAsync("GET", BuildUrl(baseUrl, TspiotDefaults.DkktListPath), null, null,
                cancellationToken, operation: "GetDkktList");
        }

        public Task<ApiResponse> GetInstanceAsync(string baseUrl, string id, CancellationToken cancellationToken)
        {
            string path = TspiotDefaults.InstancesInfoPath + "/" + Uri.EscapeDataString((id ?? string.Empty).Trim());
            return SendAsync("GET", BuildUrl(baseUrl, path), null, null, cancellationToken,
                operation: "GetInstance", kktId: id);
        }

        public Task<ApiResponse> GetSettingsAsync(string baseUrl, string id, CancellationToken cancellationToken)
        {
            string path = TspiotDefaults.SettingsPath + "/" + Uri.EscapeDataString((id ?? string.Empty).Trim());
            return SendAsync("GET", BuildUrl(baseUrl, path), null, null, cancellationToken,
                operation: "GetSettings", kktId: id);
        }

        public Task<ApiResponse> AddInstanceAsync(string baseUrl, AddTspiotRequest request)
        {
            return AddInstanceAsync(baseUrl, request, CancellationToken.None);
        }

        public Task<ApiResponse> AddInstanceAsync(string baseUrl, AddTspiotRequest request, CancellationToken cancellationToken)
        {
            string requestBody = JsonHelper.Serialize(request);
            return SendAsync(
                "POST",
                BuildUrl(baseUrl, TspiotDefaults.TspiotPath),
                requestBody,
                requestBody,
                cancellationToken,
                operation: "AddInstance",
                kktId: request == null ? null : request.Id);
        }

        public Task<ApiResponse> RegisterInstanceAsync(string baseUrl, RegisterTspiotRequest request)
        {
            return RegisterInstanceAsync(baseUrl, request, CancellationToken.None);
        }

        public Task<ApiResponse> RegisterInstanceAsync(string baseUrl, RegisterTspiotRequest request, CancellationToken cancellationToken)
        {
            string requestBody = JsonHelper.Serialize(request);
            return SendAsync(
                "PUT",
                BuildUrl(baseUrl, TspiotDefaults.TspiotPath),
                requestBody,
                requestBody,
                cancellationToken,
                operation: "RegisterInstance",
                kktId: request == null ? null : (string.IsNullOrEmpty(request.Id) ? request.KktSerial : request.Id));
        }

        public Task<ApiResponse> DeleteInstanceAsync(string baseUrl, string id, CancellationToken cancellationToken)
        {
            string path = TspiotDefaults.TspiotPath + "/" + Uri.EscapeDataString((id ?? string.Empty).Trim());
            return SendAsync("DELETE", BuildUrl(baseUrl, path), null, null, cancellationToken,
                operation: "DeleteInstance", kktId: id);
        }

        public Task<ApiResponse> ConfigureLmGatewayAsync(
            string baseUrl,
            string id,
            LmConnectionRequest request,
            CancellationToken cancellationToken)
        {
            string path = TspiotDefaults.LmSettingsPath + "/" +
                Uri.EscapeDataString((id ?? string.Empty).Trim());
            string requestBody = JsonHelper.Serialize(request);
            return SendAsync(
                "PUT",
                BuildUrl(baseUrl, path),
                requestBody,
                SensitiveDataMasker.Mask(requestBody),
                cancellationToken,
                false,
                request == null ? null : new[] { request.Login, request.Password },
                transport: _noRedirectClient,
                operation: "ConfigureLmGateway",
                kktId: id);
        }

        public Task<ApiResponse> InitializeLmAsync(string baseUrl, string id, CancellationToken cancellationToken,
            string expectedController)
        {
            return InitializeLmAsync(baseUrl, id, cancellationToken, cancellationToken, null, expectedController);
        }

        public async Task<ApiResponse> InitializeLmAsync(string baseUrl, string id, CancellationToken cancellationToken,
            CancellationToken preRequestCancellationToken, Func<bool> canSend, string expectedController)
        {
            if (string.IsNullOrWhiteSpace(id)) throw new ArgumentException("Не указан ID экземпляра ЕСМ.", "id");
            string pathId = Uri.EscapeDataString(id.Trim());
            ApiResponse readback;
            try
            {
                readback = await SendAsync("GET", BuildUrl(baseUrl, TspiotDefaults.LmSettingsPath + "/" + pathId),
                    null, null, preRequestCancellationToken, acceptJson: true,
                    transport: _noRedirectClient, operation: "InitializeLm.GetSettings", kktId: id).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                if (cancellationToken.IsCancellationRequested) throw;
                throw new LmInitializationNotSentException(
                    "Не удалось прочитать настройки ЛМ ЧЗ из ЕСМ. Время ожидания истекло до отправки запроса.");
            }
            if (!readback.IsSuccess)
                throw new LmInitializationNotSentException("Не удалось прочитать настройки ЛМ ЧЗ из ЕСМ. " +
                    (readback.IsConnectionFailure ? "Ответ ЕСМ не получен." : "HTTP " + readback.StatusCode + "."));

            LmConnectionRequest settings = null;
            try { settings = JsonHelper.Deserialize<LmConnectionRequest>(readback.ResponseBody); }
            catch (SerializationException) { }
            catch (XmlException) { }
            if (settings == null || string.IsNullOrWhiteSpace(settings.Address) ||
                settings.Port < 1 || settings.Port > 65535 || string.IsNullOrWhiteSpace(settings.Login) ||
                string.IsNullOrEmpty(settings.Password))
                throw new LmInitializationNotSentException(
                    "ЕСМ не вернул полные настройки подключения ЛМ ЧЗ. Проверьте его привязку.");

            string actualController = settings.Address.Trim();
            if (string.Equals(actualController, "localhost", StringComparison.OrdinalIgnoreCase))
                actualController = "127.0.0.1";
            actualController = actualController + ":" +
                settings.Port.ToString(System.Globalization.CultureInfo.InvariantCulture);
            if (string.IsNullOrWhiteSpace(expectedController) ||
                !string.Equals(actualController, expectedController.Trim(), StringComparison.OrdinalIgnoreCase))
                throw new LmInitializationNotSentException(
                    "Контроллер ККТ изменился. Инициализация ЛМ остановлена. Обновите данные.");

            cancellationToken.ThrowIfCancellationRequested();
            if (preRequestCancellationToken.IsCancellationRequested ||
                (canSend != null && !canSend()))
                throw new LmInitializationNotSentException(
                    "Запуск инициализации ЛМ ЧЗ не выполнен: запрос не отправлен.");
            string path = TspiotDefaults.LmSettingsPath + "/init/" + pathId;
            // shortcut: используем параметры подключения из примера ЕСП, пока POST не проверен на кассе.
            return await SendAsync("POST", BuildUrl(baseUrl, path), JsonHelper.Serialize(settings), null,
                cancellationToken, acceptJson: true, sensitiveValues: new[] { settings.Login, settings.Password },
                transport: _noRedirectClient, operation: "InitializeLm.Post", kktId: id).ConfigureAwait(false);
        }

        public async Task<ApiResponse> GetLmInfoAsync(
            string baseUrl,
            string instancePort,
            string softPort,
            CancellationToken cancellationToken)
        {
            ApiResponse response = await SendAsync(
                "GET",
                BuildLmInfoUrl(baseUrl, instancePort, softPort),
                null,
                null,
                cancellationToken,
                true,
                operation: "GetLmInfo").ConfigureAwait(false);

            response.ReasonPhrase = SensitiveDataMasker.Mask(response.ReasonPhrase);
            response.ResponseBody = SensitiveDataMasker.Mask(response.ResponseBody);
            response.DecodedMessage = SensitiveDataMasker.Mask(response.DecodedMessage);
            return response;
        }

        public async Task<string> CheckGismtAsync(string baseUrl, string instancePort, string softPort,
            string clientChecksum, CancellationToken cancellationToken)
        {
            var destination = new UriBuilder(BuildLmInfoUrl(baseUrl, instancePort, softPort));
            destination.Path = "/api/v1/codes/check";
            ApiResponse response = await SendAsync("POST", destination.Uri.AbsoluteUri,
                GismtConnectionCheck.CreateRequest(clientChecksum), null, cancellationToken,
                true, null, TimeSpan.FromSeconds(10), _noRedirectClient,
                operation: "CheckGismt").ConfigureAwait(false);
            return GismtConnectionCheck.Describe(response);
        }

        public static string BuildUrl(string baseUrl, string path)
        {
            string normalizedBase = (baseUrl ?? string.Empty).Trim().TrimEnd('/');
            return normalizedBase + path;
        }

        public static string BuildLmInfoUrl(
            string baseUrl,
            string instancePort,
            string softPort)
        {
            Uri baseAddress;
            if (!Uri.TryCreate((baseUrl ?? string.Empty).Trim(), UriKind.Absolute, out baseAddress) ||
                string.IsNullOrWhiteSpace(baseAddress.Host))
            {
                throw new ArgumentException("Адрес ЕСМ некорректен.", "baseUrl");
            }

            int infoPort;
            if (!int.TryParse((softPort ?? string.Empty).Trim(), out infoPort) || infoPort <= 0)
            {
                int servicePort;
                if (!int.TryParse((instancePort ?? string.Empty).Trim(), out servicePort) ||
                    servicePort < 1 || servicePort > 64535)
                {
                    throw new ArgumentException(
                        "Не удалось определить softPort экземпляра ККТ.",
                        "softPort");
                }

                infoPort = servicePort + 1000;
            }

            if (infoPort < 1 || infoPort > 65535)
            {
                throw new ArgumentException("softPort экземпляра ККТ некорректен.", "softPort");
            }

            UriBuilder builder = new UriBuilder(
                Uri.UriSchemeHttps,
                baseAddress.IsLoopback ? "localhost" : baseAddress.Host,
                infoPort,
                TspiotDefaults.LmInfoPath);
            return builder.Uri.AbsoluteUri;
        }

        private async Task<ApiResponse> SendAsync(
            string method,
            string url,
            string requestBody,
            string requestBodyForLog,
            CancellationToken cancellationToken,
            bool acceptJson = false,
            string[] sensitiveValues = null,
            TimeSpan? timeout = null,
            HttpClient transport = null,
            string operation = null,
            string kktId = null)
        {
            ApiResponse result = new ApiResponse
            {
                Method = method,
                Url = url,
                RequestBody = requestBodyForLog ?? string.Empty
            };

            long traceId = FieldTrace.BeginHttp(operation ?? method, kktId, method, url,
                requestBody, sensitiveValues);
            int? observedStatus = null;
            string observedReason = null;
            string observedBody = null;
            string traceOutcome = "completed";
            Exception traceError = null;

            try
            {
                using (CancellationTokenSource deadline =
                    CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
                using (HttpRequestMessage request = new HttpRequestMessage(new HttpMethod(method), url))
                {
                    if (acceptJson)
                    {
                        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
                    }
                    if (!string.IsNullOrEmpty(requestBody))
                    {
                        request.Content = new StringContent(requestBody, Encoding.UTF8, "application/json");
                    }

                    deadline.CancelAfter(timeout ?? (string.Equals(method, "GET", StringComparison.Ordinal)
                        ? ReadTimeout
                        : WriteTimeout));
                    using (HttpResponseMessage response = await (transport ?? _httpClient)
                        .SendAsync(request, deadline.Token).ConfigureAwait(false))
                    {
                        observedStatus = (int)response.StatusCode;
                        observedReason = response.ReasonPhrase;
                        result.StatusCode = (int)response.StatusCode;
                        result.ReasonPhrase = response.ReasonPhrase;
                        result.ResponseBody = response.Content == null
                            ? string.Empty
                            : await response.Content.ReadAsStringAsync().ConfigureAwait(false);
                        observedBody = result.ResponseBody;
                        result.IsSuccess = response.IsSuccessStatusCode;
                        result.DecodedMessage = TspiotErrorDecoder.Decode(result.StatusCode, result.ResponseBody);
                    }
                }
            }
            catch (OperationCanceledException ex)
            {
                bool callerCancelled = cancellationToken.IsCancellationRequested;
                traceOutcome = callerCancelled ? "cancelled" : "timeout";
                traceError = ex;
                if (callerCancelled)
                {
                    throw;
                }

                result.StatusCode = 0;
                result.IsSuccess = false;
                result.IsConnectionFailure = true;
                result.ResponseBody = "Истекло время ожидания ответа ЕСМ/ТС ПИоТ.";
                result.DecodedMessage = TspiotErrorDecoder.DecodeConnectionFailure();
            }
            catch (Exception ex)
            {
                traceOutcome = "exception";
                traceError = ex;
                result.StatusCode = 0;
                result.IsSuccess = false;
                result.IsConnectionFailure = true;
                result.IsTlsCertificateFailure = IsTlsCertificateFailure(ex);
                result.ResponseBody = ex.Message;
                result.DecodedMessage = TspiotErrorDecoder.DecodeConnectionFailure();
            }
            finally
            {
                if (traceId != 0)
                {
                    string unavailable = observedBody != null ? null :
                        (observedStatus.HasValue ? "тело ответа недоступно" : "ответ не получен");
                    FieldTrace.EndHttp(traceId, observedStatus ?? 0, observedReason, observedBody,
                        traceOutcome, traceError, unavailable);
                }
            }

            if (sensitiveValues != null)
            {
                result.RequestBody = SensitiveDataMasker.Mask(result.RequestBody, sensitiveValues);
                result.ReasonPhrase = SensitiveDataMasker.Mask(result.ReasonPhrase, sensitiveValues);
                result.ResponseBody = SensitiveDataMasker.Mask(result.ResponseBody, sensitiveValues);
                // Маскируем до ограничения длины декодером, чтобы не оставить обрезанный секрет.
                result.DecodedMessage = TspiotErrorDecoder.Decode(result.StatusCode, result.ResponseBody);
            }
            return result;
        }

        private static bool IsTlsCertificateFailure(Exception exception)
        {
            Exception current = exception;
            while (current != null)
            {
                if (current is AuthenticationException)
                {
                    return true;
                }

                WebException webException = current as WebException;
                if (webException != null &&
                    webException.Status == WebExceptionStatus.TrustFailure)
                {
                    return true;
                }

                current = current.InnerException;
            }

            return false;
        }
    }
}
