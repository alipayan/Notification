using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Notifier.Features.Sms;
using Notifier.Features.Sms.Models;
using Notifier.Features.Sms.Providers;
using Xunit;

namespace Notifier.Tests;

public class FarazSmsProviderTests
{
    private const string ApiKey = "test-api-key";
    private const string SenderNumber = "90008361";
    private const string Mobile = "09121234567";
    private const string Message = "Hello from Faraz SMS";

    [Fact]
    public async Task Send_PostsSimpleSms_WithApiKeyHeaderAndExpectedBody()
    {
        var handler = new StubHttpMessageHandler(_ => JsonResponse(HttpStatusCode.OK, """
            {
              "status": "success",
              "message": "",
              "data": { "id": 6976329, "type": "simple", "status": "in-queue" }
            }
            """));

        var provider = CreateProvider(handler);
        var result = await provider.Send(Mobile, Message);

        Assert.True(result.IsSuccess);
        Assert.Equal("6976329", result.InquiryId);

        Assert.NotNull(handler.LastRequest);
        Assert.Equal(HttpMethod.Post, handler.LastRequest!.Method);
        Assert.Equal("https://api.farazsms.com/ws/v1/sms/simple", handler.LastRequest.RequestUri!.ToString());
        Assert.Equal(ApiKey, handler.LastRequest.Headers.GetValues("Api-Key").Single());
        Assert.Contains(handler.LastRequest.Headers.Accept, x => x.MediaType == "application/json");
        Assert.Equal("application/json", handler.LastRequest.Content!.Headers.ContentType!.MediaType);

        using var document = JsonDocument.Parse(handler.LastRequestBody!);
        var root = document.RootElement;
        Assert.Equal(Message, root.GetProperty("text").GetString());
        Assert.Equal(SenderNumber, root.GetProperty("line_number").GetString());
        Assert.Equal("english", root.GetProperty("number_format").GetString());
        Assert.Equal(Mobile, root.GetProperty("recipients")[0].GetString());
    }

    [Fact]
    public async Task Send_WhenApiReturnsError_ReturnsFailure()
    {
        var handler = new StubHttpMessageHandler(_ => JsonResponse(HttpStatusCode.Unauthorized, """
            { "status": "error", "message": "invalid api key", "data": null }
            """));

        var provider = CreateProvider(handler);
        var result = await provider.Send(Mobile, Message);

        Assert.False(result.IsSuccess);
        Assert.Equal(string.Empty, result.InquiryId);
    }

    [Fact]
    public async Task Send_WhenHttpCallThrows_ReturnsFailure()
    {
        var handler = new StubHttpMessageHandler(_ => throw new HttpRequestException("network down"));
        var provider = CreateProvider(handler);

        var result = await provider.Send(Mobile, Message);

        Assert.False(result.IsSuccess);
        Assert.Equal(string.Empty, result.InquiryId);
    }

    [Fact]
    public async Task Inquiry_WhenRecipientDelivered_ReturnsSuccess()
    {
        var handler = new StubHttpMessageHandler(_ => JsonResponse(HttpStatusCode.OK, """
            {
              "status": "success",
              "data": {
                "data": [ { "status": "delivered" } ]
              }
            }
            """));

        var provider = CreateProvider(handler);
        var status = await provider.Inquiry("6976329");

        Assert.Equal(SmsTraceStatus.Success, status);
        Assert.Equal(HttpMethod.Get, handler.LastRequest!.Method);
        Assert.Equal("https://api.farazsms.com/ws/v1/send_request/6976329/items", handler.LastRequest.RequestUri!.ToString());
        Assert.Equal(ApiKey, handler.LastRequest.Headers.GetValues("Api-Key").Single());
    }

    [Fact]
    public async Task Inquiry_WhenStillInQueue_ReturnsInquiry()
    {
        var handler = new StubHttpMessageHandler(_ => JsonResponse(HttpStatusCode.OK, """
            {
              "status": "success",
              "data": {
                "data": [ { "status": "in-queue" } ]
              }
            }
            """));

        var provider = CreateProvider(handler);
        var status = await provider.Inquiry("6976329");

        Assert.Equal(SmsTraceStatus.Inquiry, status);
    }

    [Fact]
    public async Task Inquiry_WhenDeliveryFailed_ReturnsFailed()
    {
        var handler = new StubHttpMessageHandler(_ => JsonResponse(HttpStatusCode.OK, """
            {
              "status": "success",
              "data": {
                "data": [ { "status": "delivery-failure" } ]
              }
            }
            """));

        var provider = CreateProvider(handler);
        var status = await provider.Inquiry("6976329");

        Assert.Equal(SmsTraceStatus.Failed, status);
    }

    private static FarazSmsProvider CreateProvider(StubHttpMessageHandler handler)
    {
        var httpClient = new HttpClient(handler)
        {
            BaseAddress = new Uri(FarazSmsProvider.BaseUrl)
        };

        var options = Options.Create(new SmsOptions
        {
            FarazSms = new FarazSmsOptions
            {
                ApiKey = ApiKey,
                SenderNumber = SenderNumber
            }
        });

        return new FarazSmsProvider(httpClient, options, NullLogger<FarazSmsProvider>.Instance);
    }

    private static HttpResponseMessage JsonResponse(HttpStatusCode statusCode, string json)
        => new(statusCode)
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json")
        };

    private sealed class StubHttpMessageHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, HttpResponseMessage> _responder;

        public StubHttpMessageHandler(Func<HttpRequestMessage, HttpResponseMessage> responder)
        {
            _responder = responder;
        }

        public HttpRequestMessage? LastRequest { get; private set; }
        public string? LastRequestBody { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            LastRequest = request;
            if (request.Content is not null)
                LastRequestBody = await request.Content.ReadAsStringAsync(cancellationToken);

            return _responder(request);
        }
    }
}
