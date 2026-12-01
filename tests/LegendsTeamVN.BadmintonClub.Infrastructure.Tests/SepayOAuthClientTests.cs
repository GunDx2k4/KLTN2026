using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using LegendsTeamVN.BadmintonClub.Application.Abstractions;
using LegendsTeamVN.BadmintonClub.Infrastructure.Payments;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace LegendsTeamVN.BadmintonClub.Infrastructure.Tests;

public sealed class SepayOAuthClientTests
{
    private sealed class Handler(Func<HttpRequestMessage, Task<HttpResponseMessage>> send) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) => send(request);
    }
    private static HttpResponseMessage Json(object value) => new(HttpStatusCode.OK) { Content = JsonContent.Create(value) };

    [Fact]
    public async Task WebhookListingReadsDetailsBeforeCheckingBankAndSecret()
    {
        const string url = "https://api.example.test/webhook?connectionId=123";
        using var http = new HttpClient(new Handler(request =>
        {
            if (request.RequestUri!.AbsolutePath == "/api/v1/webhooks")
                return Task.FromResult(Json(new { data = new[] { new { id = 23, webhook_url = url } },
                    meta = new { pagination = new { current_page = 1, last_page = 1 } } }));
            Assert.Equal("/api/v1/webhooks/23", request.RequestUri.AbsolutePath);
            return Task.FromResult(Json(new { data = new { id = 23, webhook_url = url, bank_mode = "multi",
                bank_account_ids = new[] { 19 }, authen_type = "HMAC_SHA256", secret_key = "private-hmac",
                active = true, event_type = "All" } }));
        }));
        var webhook = Assert.Single(await CreateClient(http).WebhooksAsync("token", url, default));
        Assert.Equal(19, webhook.BankAccountId);
        Assert.Equal("private-hmac", webhook.Secret);
    }

    [Fact]
    public async Task TokenExchangeUsesFixedProviderAndFormBodyAndDoesNotExposeSecretInRecords()
    {
        using var http = new HttpClient(new Handler(async request =>
        {
            Assert.Equal("https://my.sepay.vn/oauth/token", request.RequestUri!.ToString());
            Assert.Equal("application/x-www-form-urlencoded", request.Content!.Headers.ContentType!.MediaType);
            Assert.Contains(request.Headers.Accept, header => header.MediaType == "application/json");
            var body = await request.Content.ReadAsStringAsync();
            Assert.Contains("grant_type=authorization_code", body);
            Assert.Contains("client_secret=private-secret", body);
            return Json(new { access_token = "private-access", refresh_token = "private-refresh", expires_in = 3600, token_type = "Bearer" });
        }));
        var result = await CreateClient(http).ExchangeAsync("client", "private-secret", "https://api.example.test/callback", "private-code", default);
        Assert.Equal("private-access", result.AccessToken);
        Assert.DoesNotContain("private-access", result.ToString());
        Assert.DoesNotContain("private-secret", new SepayWebhookCredential("123", "MBBank", "private-secret").ToString());
    }

    [Fact]
    public async Task RefreshUsesRotatingRefreshGrant()
    {
        using var http = new HttpClient(new Handler(async request =>
        {
            var body = await request.Content!.ReadAsStringAsync();
            Assert.Contains("grant_type=refresh_token", body);
            Assert.Contains("refresh_token=old-refresh", body);
            Assert.DoesNotContain("redirect_uri=", body);
            return Json(new { access_token = "new-access", refresh_token = "new-refresh", expires_in = 3600, token_type = "Bearer" });
        }));
        var result = await CreateClient(http).RefreshAsync("client", "secret", "old-refresh", default);
        Assert.Equal("new-refresh", result.RefreshToken);
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("[]")]
    [InlineData("{\"access_token\":\"a\",\"refresh_token\":\"b\",\"expires_in\":\"3600\",\"token_type\":\"Bearer\"}")]
    [InlineData("{\"access_token\":\"a\",\"refresh_token\":\"b\",\"expires_in\":3600,\"token_type\":\"other\"}")]
    [InlineData("{\"status\":false}")]
    public async Task MalformedProviderResponsesAreRejectedWithoutEchoingPayload(string body)
    {
        using var http = new HttpClient(new Handler(_ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") })));
        var error = await Assert.ThrowsAsync<SepaySetupException>(() => CreateClient(http).ExchangeAsync("client", "private-secret", "https://api.example.test/callback", "code", default));
        Assert.Equal("ProviderResponse", error.Code);
        Assert.DoesNotContain("private-secret", error.Message);
    }

    [Fact]
    public async Task BankPaginationFollowsProviderMetadataAndPreservesLeadingZeros()
    {
        var calls = 0;
        using var http = new HttpClient(new Handler(request =>
        {
            calls++;
            Assert.Equal("my.sepay.vn", request.RequestUri!.Host);
            Assert.Equal("Bearer", request.Headers.Authorization!.Scheme);
            Assert.Contains("page=" + calls, request.RequestUri.Query);
            return Task.FromResult(Json(new { status = "success", data = new[] { new { id = calls, account_number = "00123", account_holder_name = "CLB",
                active = true, bank = new { bin = "970422", short_name = "MBBank" } } },
                meta = new { pagination = new { current_page = calls, last_page = 2 } } }));
        }));
        var accounts = await CreateClient(http).BanksAsync("token", default);
        Assert.Equal(2, accounts.Count);
        Assert.All(accounts, account => Assert.Equal("00123", account.AccountNumber));
    }

    [Theory]
    [InlineData("123")]
    [InlineData("\"123\"")]
    public async Task CompanyIdAcceptsIntegerAndNumericString(string id)
    {
        using var http = new HttpClient(new Handler(_ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent($$$"""{"status":"success","data":{"id":{{{id}}},"status":"active"}}""",
                Encoding.UTF8, "application/json")
        })));

        Assert.Equal(123, await CreateClient(http).CompanyAsync("token", default));
    }

    [Theory]
    [InlineData("\"private-company\"", "ExpectedInteger", "String")]
    [InlineData("\"9223372036854775808\"", "ExpectedInteger", "String")]
    [InlineData("\"1.5\"", "ExpectedInteger", "String")]
    [InlineData("null", "ExpectedInteger", "Null")]
    [InlineData("0", "ValueOutOfRange", "Number")]
    public async Task InvalidCompanyIdIsRejectedWithoutLoggingItsValue(string id, string reason, string kind)
    {
        using var http = new HttpClient(new Handler(_ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent($$$"""{"status":"success","data":{"id":{{{id}}},"status":"active"}}""",
                Encoding.UTF8, "application/json")
        })));
        var logger = new RecordingLogger();
        var client = new SepayOAuthClient(http, TimeProvider.System, logger);

        var error = await Assert.ThrowsAsync<SepaySetupException>(() => client.CompanyAsync("private-token", default));

        Assert.Equal("ProviderResponse", error.Code);
        Assert.Contains(logger.Messages, message => message.Contains($"Reason={reason}, Field=data.id, ValueKind={kind}"));
        Assert.All(logger.Messages, message => Assert.DoesNotContain("private-", message));
    }

    [Fact]
    public async Task CompanyStatusAcceptsCaseAndSpacingVariations()
    {
        using var http = new HttpClient(new Handler(_ => Task.FromResult(Json(new
        {
            status = "success",
            data = new { id = "123", status = " Active " }
        }))));

        Assert.Equal(123, await CreateClient(http).CompanyAsync("token", default));
    }

    [Fact]
    public async Task InactiveCompanyHasDedicatedError()
    {
        using var http = new HttpClient(new Handler(_ => Task.FromResult(Json(new
        {
            status = "success",
            data = new { id = 123, status = "Inactive" }
        }))));

        var error = await Assert.ThrowsAsync<SepaySetupException>(() => CreateClient(http).CompanyAsync("token", default));
        Assert.Equal("CompanyInactive", error.Code);
        Assert.Equal(409, error.Status);
    }

    [Theory]
    [InlineData("", "MissingField", "Undefined")]
    [InlineData(",\"status\":null", "ExpectedCompanyStatusText", "Null")]
    [InlineData(",\"status\":true", "ExpectedCompanyStatusText", "True")]
    [InlineData(",\"status\":1", "ExpectedCompanyStatusText", "Number")]
    [InlineData(",\"status\":\"private-status\"", "UnknownCompanyStatus", "String")]
    public async Task InvalidCompanyStatusLogsItsKindWithoutLoggingItsValue(string statusField, string reason, string kind)
    {
        using var http = new HttpClient(new Handler(_ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent($$$"""{"status":"success","data":{"id":123{{{statusField}}} } }""",
                Encoding.UTF8, "application/json")
        })));
        var logger = new RecordingLogger();
        var client = new SepayOAuthClient(http, TimeProvider.System, logger);

        var error = await Assert.ThrowsAsync<SepaySetupException>(() => client.CompanyAsync("token", default));

        Assert.Equal("ProviderResponse", error.Code);
        Assert.Contains(logger.Messages, message => message.Contains($"Reason={reason}, Field=data.status, ValueKind={kind}"));
        Assert.All(logger.Messages, message => Assert.DoesNotContain("private-status", message));
    }

    [Fact]
    public async Task CreateWebhookUsesHmacExactBankAndNoCodeFilterForManualReview()
    {
        using var http = new HttpClient(new Handler(async request =>
        {
            if (request.Method == HttpMethod.Get)
            {
                Assert.Equal("https://my.sepay.vn/api/v1/webhooks/23", request.RequestUri!.ToString());
                return Json(new { status = "success", data = new { only_va = false, va_mode = "none" } });
            }
            Assert.Equal("https://my.sepay.vn/api/v1/webhooks", request.RequestUri!.ToString());
            using var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync());
            Assert.Equal(19, body.RootElement.GetProperty("bank_account_ids")[0].GetInt64());
            Assert.Equal("multi", body.RootElement.GetProperty("bank_mode").GetString());
            Assert.Equal("All", body.RootElement.GetProperty("event_type").GetString());
            Assert.Equal(1, body.RootElement.GetProperty("is_verify_payment").GetInt32());
            Assert.Equal("HMAC_SHA256", body.RootElement.GetProperty("authen_type").GetString());
            Assert.Equal("private-hmac", body.RootElement.GetProperty("secret_key").GetString());
            Assert.Equal(0, body.RootElement.GetProperty("skip_if_no_code").GetInt32());
            Assert.Equal(0, body.RootElement.GetProperty("only_va").GetInt32());
            Assert.Equal("none", body.RootElement.GetProperty("va_mode").GetString());
            Assert.Equal("non_2xx_status_code", body.RootElement.GetProperty("retry_conditions")[0].GetString());
            return Json(new { status = "success", data = new { id = 23 } });
        }));
        Assert.Equal(23, await CreateClient(http).CreateWebhookAsync("token", 19, "https://api.example.test/webhook", "private-hmac", default));
    }

    [Fact]
    public async Task UpdatingWebhookChecksTheSavedAccountFilter()
    {
        using var http = new HttpClient(new Handler(async request =>
        {
            Assert.Equal("https://my.sepay.vn/api/v1/webhooks/23", request.RequestUri!.ToString());
            if (request.Method == HttpMethod.Patch)
            {
                using var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync());
                Assert.Equal(0, body.RootElement.GetProperty("only_va").GetInt32());
                Assert.Equal("none", body.RootElement.GetProperty("va_mode").GetString());
                return Json(new { status = "success", data = new { } });
            }
            return Json(new { status = "success", data = new { only_va = false, va_mode = "all" } });
        }));

        var error = await Assert.ThrowsAsync<SepaySetupException>(() =>
            CreateClient(http).SetAllWebhookEventsAsync("token", 23, default));
        Assert.Equal("WebhookFilterMismatch", error.Code);
    }

    [Theory]
    [InlineData(HttpStatusCode.Forbidden)]
    [InlineData(HttpStatusCode.BadGateway)]
    [InlineData(HttpStatusCode.Found)]
    public async Task ProviderErrorsCannotBecomeSuccessfulConnectionOrEchoProviderBody(HttpStatusCode status)
    {
        using var http = new HttpClient(new Handler(_ => Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent("private-token") })));
        var error = await Assert.ThrowsAsync<SepaySetupException>(() => CreateClient(http).CompanyAsync("private-token", default));
        Assert.DoesNotContain("private-token", error.ToString());
        Assert.Equal(503, error.Status);
    }

    [Fact]
    public async Task InvalidTokenResponseLogsFieldAndStageWithoutLoggingSecrets()
    {
        using var http = new HttpClient(new Handler(_ => Task.FromResult(Json(new
        {
            access_token = "private-access",
            refresh_token = "private-refresh",
            expires_in = "private-expiry",
            token_type = "Bearer"
        }))));
        var logger = new RecordingLogger();
        var client = new SepayOAuthClient(http, TimeProvider.System, logger);

        var error = await Assert.ThrowsAsync<SepaySetupException>(() => client.ExchangeAsync(
            "private-client", "private-secret", "https://api.example.test/private-callback", "private-code", default));

        Assert.Equal("ProviderResponse", error.Code);
        Assert.Contains(logger.Messages, message => message.Contains("Reason=ExpectedInteger, Field=expires_in"));
        Assert.Contains(logger.Messages, message => message.Contains("authorization_code") && message.Contains("/oauth/token"));
        Assert.All(logger.Messages, message => Assert.DoesNotContain("private-", message));
    }

    [Fact]
    public async Task TransactionsAsyncParsesApiRowsPaginationAndVietnamTimeFilter()
    {
        var calls = 0;
        using var http = new HttpClient(new Handler(request =>
        {
            calls++;
            Assert.Equal("my.sepay.vn", request.RequestUri!.Host);
            Assert.Equal("/api/v1/transactions", request.RequestUri.AbsolutePath);
            Assert.Contains("account_number=0399063596", request.RequestUri.Query);
            Assert.Contains("bank_account_id=19", request.RequestUri.Query);
            Assert.Contains("from_date=2026-11-30", request.RequestUri.Query);
            Assert.Contains("page=" + calls, request.RequestUri.Query);

            if (calls == 1)
            {
                return Task.FromResult(Json(new
                {
                    status = "success",
                    data = new object[]
                    {
                        new
                        {
                            id = "103956421",
                            bank_brand_name = "MBBank",
                            transaction_date = "2026-12-01 11:26:00",
                            account_number = "0399063596",
                            sub_account = (string?)null,
                            amount_in = "2000.00",
                            amount_out = "0.00",
                            reference_number = "FT26335768391905",
                            transaction_content = "CLB 067FA994F9CC 01A12D8EEF2E"
                        }
                    },
                    meta = new { pagination = new { current_page = 1, last_page = 2 } }
                }));
            }

            return Task.FromResult(Json(new
            {
                status = "success",
                data = new object[]
                {
                    new
                    {
                        id = 103570026L,
                        gateway = "MBBank",
                        transaction_date = "2026-11-30 21:27:00",
                        account_number = "0399063596",
                        sub_account = "",
                        amount_in = "0.00",
                        amount_out = "6000.00",
                        reference_number = "FT26334975658108",
                        transaction_content = "NGUYEN CONG HOAN chuyen tien"
                    }
                },
                meta = new { pagination = new { current_page = 2, last_page = 2 } }
            }));
        }));

        var fromUtc = new DateTime(2026, 11, 30, 0, 0, 0, DateTimeKind.Utc);
        var result = await CreateClient(http).TransactionsAsync("token", "0399063596", fromUtc, default, 19);

        Assert.Equal(2, result.Count);
        Assert.Equal(103956421L, result[0].ProviderTransactionId);
        Assert.Equal("in", result[0].TransferType);
        Assert.Equal(2000m, result[0].Amount);
        Assert.Equal(new DateTime(2026, 12, 1, 4, 26, 0, DateTimeKind.Utc), result[0].TransactionTime);
        Assert.Equal(103570026L, result[1].ProviderTransactionId);
        Assert.Equal("out", result[1].TransferType);
        Assert.Equal(6000m, result[1].Amount);
    }

    private sealed class RecordingLogger : ILogger<SepayOAuthClient>
    {
        public List<string> Messages { get; } = [];
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter) => Messages.Add(formatter(state, exception));
    }

    private static SepayOAuthClient CreateClient(HttpClient http) =>
        new(http, TimeProvider.System, NullLogger<SepayOAuthClient>.Instance);
}
