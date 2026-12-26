using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Options;
using Notifier.Features.Sms.Models;

namespace Notifier.Features.Sms.Providers;

public class FarazSmsProvider
    (HttpClient httpClient,
    IOptions<SmsOptions> options,
    ILogger<FarazSmsProvider> logger)
    : ISmsProvider
{
    public const string BaseUrl = "https://api.farazsms.com";
    public const string SimpleSendPath = "/ws/v1/sms/simple";
    public const string ApiKeyHeaderName = "Api-Key";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    private static readonly HashSet<string> FailedInquiryStatuses =
    [
        "send-failure",
        "delivery-failure",
        "system-error",
        "blacklist"
    ];

    public string Name => nameof(FarazSmsProvider);

    private readonly HttpClient _httpClient = httpClient;
    private readonly FarazSmsOptions _options = options.Value.FarazSms;
    private readonly ILogger<FarazSmsProvider> _logger = logger;

    public async Task<ProviderServiceResult> Send(string mobile, string message)
    {
        try
        {
            var payload = new FarazSmsSimpleSendRequest
            {
                Text = message,
                Recipients = [mobile],
                LineNumber = _options.SenderNumber,
                NumberFormat = "english"
            };

            using var request = CreateRequest(HttpMethod.Post, SimpleSendPath, payload);
            using var response = await _httpClient.SendAsync(request);
            var body = await response.Content.ReadAsStringAsync();

            if (!response.IsSuccessStatusCode)
            {
                _logger.LogError("Faraz SMS send failed with status {StatusCode}: {Body}", (int)response.StatusCode, body);
                return new ProviderServiceResult(false, string.Empty);
            }

            var result = JsonSerializer.Deserialize<FarazSmsSendResponse>(body, JsonOptions);
            if (result is null || !string.Equals(result.Status, "success", StringComparison.OrdinalIgnoreCase) || result.Data?.Id is null)
            {
                _logger.LogError("Faraz SMS send returned an unsuccessful payload: {Body}", body);
                return new ProviderServiceResult(false, string.Empty);
            }

            return new ProviderServiceResult(true, result.Data.Id.Value.ToString());
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Faraz SMS exception on sending sms.");
            return new ProviderServiceResult(false, string.Empty);
        }
    }

    public async Task<SmsTraceStatus> Inquiry(string inquiryId)
    {
        try
        {
            using var request = CreateRequest(HttpMethod.Get, $"/ws/v1/send_request/{inquiryId}/items");
            using var response = await _httpClient.SendAsync(request);
            var body = await response.Content.ReadAsStringAsync();

            if (!response.IsSuccessStatusCode)
            {
                _logger.LogError("Faraz SMS inquiry failed with status {StatusCode}: {Body}", (int)response.StatusCode, body);
                return SmsTraceStatus.Inquiry;
            }

            var result = JsonSerializer.Deserialize<FarazSmsInquiryResponse>(body, JsonOptions);
            var items = result?.Data?.Data;
            if (items is null || items.Count == 0)
                return SmsTraceStatus.Inquiry;

            if (items.TrueForAll(x => string.Equals(x.Status, "delivered", StringComparison.OrdinalIgnoreCase)))
                return SmsTraceStatus.Success;

            if (items.Exists(x => x.Status is not null && FailedInquiryStatuses.Contains(x.Status)))
                return SmsTraceStatus.Failed;

            return SmsTraceStatus.Inquiry;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Faraz SMS exception on inquiry.");
            return SmsTraceStatus.Inquiry;
        }
    }

    private HttpRequestMessage CreateRequest(HttpMethod method, string path, object? payload = null)
    {
        var request = new HttpRequestMessage(method, $"{BaseUrl}{path}");
        request.Headers.TryAddWithoutValidation(ApiKeyHeaderName, _options.ApiKey);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));

        if (payload is not null)
        {
            var json = JsonSerializer.Serialize(payload, JsonOptions);
            request.Content = new StringContent(json, Encoding.UTF8, "application/json");
        }

        return request;
    }

    private sealed class FarazSmsSimpleSendRequest
    {
        [JsonPropertyName("text")]
        public string Text { get; set; } = string.Empty;

        [JsonPropertyName("recipients")]
        public string[] Recipients { get; set; } = [];

        [JsonPropertyName("line_number")]
        public string LineNumber { get; set; } = string.Empty;

        [JsonPropertyName("number_format")]
        public string NumberFormat { get; set; } = "english";
    }

    private sealed class FarazSmsSendResponse
    {
        [JsonPropertyName("status")]
        public string? Status { get; set; }

        [JsonPropertyName("data")]
        public FarazSmsSendData? Data { get; set; }
    }

    private sealed class FarazSmsSendData
    {
        [JsonPropertyName("id")]
        public long? Id { get; set; }
    }

    private sealed class FarazSmsInquiryResponse
    {
        [JsonPropertyName("status")]
        public string? Status { get; set; }

        [JsonPropertyName("data")]
        public FarazSmsInquiryPage? Data { get; set; }
    }

    private sealed class FarazSmsInquiryPage
    {
        [JsonPropertyName("data")]
        public List<FarazSmsInquiryItem>? Data { get; set; }
    }

    private sealed class FarazSmsInquiryItem
    {
        [JsonPropertyName("status")]
        public string? Status { get; set; }
    }
}
