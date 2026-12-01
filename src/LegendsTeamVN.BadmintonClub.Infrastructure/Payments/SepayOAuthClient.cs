using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using LegendsTeamVN.BadmintonClub.Application.Abstractions;
using LegendsTeamVN.BadmintonClub.Domain.Services;
using Microsoft.Extensions.Logging;

namespace LegendsTeamVN.BadmintonClub.Infrastructure.Payments;

public sealed class SepayOAuthClient(HttpClient http, TimeProvider clock, ILogger<SepayOAuthClient> logger)
    : ISepayOAuthClient, ISepayTransactionClient
{
    private const string Origin = "https://my.sepay.vn";

    public Task<SepayTokens> ExchangeAsync(string clientId, string secret, string callbackUrl, string code, CancellationToken ct) =>
        TokenAsync(new() { ["grant_type"] = "authorization_code", ["client_id"] = clientId,
            ["client_secret"] = secret, ["redirect_uri"] = callbackUrl, ["code"] = code }, ct);

    public Task<SepayTokens> RefreshAsync(string clientId, string secret, string refreshToken, CancellationToken ct) =>
        TokenAsync(new() { ["grant_type"] = "refresh_token", ["client_id"] = clientId,
            ["client_secret"] = secret, ["refresh_token"] = refreshToken }, ct);

    private async Task<SepayTokens> TokenAsync(Dictionary<string, string> fields, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, Origin + "/oauth/token") { Content = new FormUrlEncodedContent(fields) };
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        return await ReadAuthorizationResponseAsync(request, fields["grant_type"], ParseTokens, ct);
    }

    private SepayTokens ParseTokens(JsonElement json)
    {
        var access = Text(json, "access_token");
        var refresh = Text(json, "refresh_token");
        var expires = Number(json, "expires_in");
        if (string.IsNullOrWhiteSpace(access)) throw InvalidResponse("MissingOrInvalidText", "access_token");
        if (string.IsNullOrWhiteSpace(refresh)) throw InvalidResponse("MissingOrInvalidText", "refresh_token");
        if (expires is < 1 or > 31536000) throw InvalidResponse("ValueOutOfRange", "expires_in");
        if (!string.Equals(Text(json, "token_type"), "Bearer", StringComparison.OrdinalIgnoreCase))
            throw InvalidResponse("ExpectedBearer", "token_type");
        return new(access, refresh, clock.GetUtcNow().UtcDateTime.AddSeconds(expires));
    }

    public async Task<long> CompanyAsync(string token, CancellationToken ct)
    {
        using var request = Authorized(HttpMethod.Get, "/api/v1/company", token);
        return await ReadAuthorizationResponseAsync(request, "company", ParseCompany, ct);
    }

    private long ParseCompany(JsonElement json)
    {
        var data = Property(json, "data");
        var value = Property(data, "id");
        long id = 0;
        var isInteger = value.ValueKind switch
        {
            JsonValueKind.Number => value.TryGetInt64(out id),
            JsonValueKind.String => long.TryParse(value.GetString(), NumberStyles.None, CultureInfo.InvariantCulture, out id),
            _ => false
        };
        if (!isInteger) throw InvalidResponse("ExpectedInteger", "data.id", value.ValueKind);
        if (id <= 0) throw InvalidResponse("ValueOutOfRange", "data.id", value.ValueKind);
        if (!data.TryGetProperty("status", out var status))
            throw InvalidResponse("MissingField", "data.status", JsonValueKind.Undefined);
        if (status.ValueKind != JsonValueKind.String)
            throw InvalidResponse("ExpectedCompanyStatusText", "data.status", status.ValueKind);
        var companyStatus = status.GetString()!.Trim();
        if (string.Equals(companyStatus, "inactive", StringComparison.OrdinalIgnoreCase))
            throw new SepaySetupException("CompanyInactive", "Công ty trên SePay đang ở trạng thái không hoạt động. Hãy kiểm tra trạng thái công ty trên SePay rồi kết nối lại.");
        if (!string.Equals(companyStatus, "active", StringComparison.OrdinalIgnoreCase))
            throw InvalidResponse("UnknownCompanyStatus", "data.status", status.ValueKind);
        return id;
    }

    private async Task<T> ReadAuthorizationResponseAsync<T>(HttpRequestMessage request, string operation,
        Func<JsonElement, T> parse, CancellationToken ct)
    {
        try
        {
            var result = parse(await SendAsync(request, ct));
            logger.LogInformation("SePay đã phản hồi hợp lệ cho {Operation} tại {ProviderPath}. TraceId={TraceId}.",
                operation, request.RequestUri!.AbsolutePath, Activity.Current?.TraceId.ToString());
            return result;
        }
        catch (SepaySetupException exception)
        {
            logger.LogWarning("SePay lỗi ở bước {Operation} tại {ProviderPath}. ErrorCode={ErrorCode}, TraceId={TraceId}.",
                operation, request.RequestUri!.AbsolutePath, exception.Code, Activity.Current?.TraceId.ToString());
            throw;
        }
    }

    public async Task<IReadOnlyList<SepayRemoteBank>> BanksAsync(string token, CancellationToken ct)
    {
        var rows = await PagesAsync("/api/v1/bank-accounts", token, ct);
        return rows.Select(x => new SepayRemoteBank(Number(x, "id"), Text(x, "account_number"),
            Text(x, "account_holder_name"), Text(Property(x, "bank"), "bin"), Text(Property(x, "bank"), "short_name"),
            Active(x))).ToArray();
    }

    public async Task<IReadOnlyList<SepayRemoteWebhook>> WebhooksAsync(string token, string url, CancellationToken ct)
    {
        var rows = await PagesAsync("/api/v1/webhooks?webhook_url=" + Uri.EscapeDataString(url), token, ct);
        var result = new List<SepayRemoteWebhook>();
        foreach (var row in rows.Where(x => Text(x, "webhook_url") == url))
        {
            var id = Number(row, "id");
            var details = Property(await GetAsync("/api/v1/webhooks/" + id, token, ct), "data");
            if (Number(details, "id") != id || Text(details, "webhook_url") != url)
                throw InvalidResponse("WebhookDetailsMismatch", "data.id");
            result.Add(new SepayRemoteWebhook(id, url, ResolveWebhookBank(details),
                Text(details, "authen_type"), Text(details, "secret_key"), Active(details),
                Text(details, "bank_mode"), Text(details, "event_type")));
        }
        return result;
    }

    private static long ResolveWebhookBank(JsonElement row)
    {
        if (Text(row, "bank_mode") == "all") return 0;
        if (row.TryGetProperty("bank_account_ids", out var ids) && ids.ValueKind == JsonValueKind.Array)
            return ids.GetArrayLength() == 1 && ids[0].TryGetInt64(out var id) ? id : 0;
        return TryParseInt64(row, "bank_account_id") ?? 0;
    }

    public async Task<long> CreateWebhookAsync(string token, long bankId, string url, string secret, CancellationToken ct)
    {
        using var request = Authorized(HttpMethod.Post, "/api/v1/webhooks", token);
        request.Content = JsonContent.Create(new { bank_mode = "multi", bank_account_ids = new[] { bankId },
            name = "BadmintonClub",
            event_type = "All", authen_type = "HMAC_SHA256", webhook_url = url, secret_key = secret,
            request_content_type = "Json", is_verify_payment = 1, skip_if_no_code = 0, active = 1,
            only_va = 0, va_mode = "none", retry_conditions = new[] { "non_2xx_status_code" } });
        var id = Number(Property(await SendAsync(request, ct), "data"), "id");
        if (id <= 0) throw InvalidResponse("ValueOutOfRange", "data.id");
        try
        {
            await VerifyWebhookAccountFilterAsync(token, id, ct);
        }
        catch (SepaySetupException)
        {
            try
            {
                await DeleteWebhookAsync(token, id, ct);
            }
            catch (SepaySetupException cleanupError)
            {
                logger.LogWarning("Không xóa được webhook SePay tạo dở. WebhookId={WebhookId}, ErrorCode={ErrorCode}, TraceId={TraceId}.",
                    id, cleanupError.Code, Activity.Current?.TraceId.ToString());
            }
            throw;
        }
        return id;
    }

    public async Task SetAllWebhookEventsAsync(string token, long webhookId, CancellationToken ct, long? bankId = null)
    {
        using var request = Authorized(HttpMethod.Patch, "/api/v1/webhooks/" + webhookId, token);
        request.Content = JsonContent.Create(new { event_type = "All", is_verify_payment = 1, skip_if_no_code = 0,
            only_va = 0, va_mode = "all" });
        await SendAsync(request, ct);
        await VerifyWebhookAccountFilterAsync(token, webhookId, ct);
    }

    private async Task VerifyWebhookAccountFilterAsync(string token, long webhookId, CancellationToken ct)
    {
        var data = Property(await GetAsync("/api/v1/webhooks/" + webhookId, token, ct), "data");
        var onlyVaEnabled = data.TryGetProperty("only_va", out var onlyVa) && (onlyVa.ValueKind switch
        {
            JsonValueKind.False => false,
            JsonValueKind.True => true,
            JsonValueKind.Number => !onlyVa.TryGetInt32(out var value) || value != 0,
            JsonValueKind.String => !string.Equals(onlyVa.GetString()?.Trim(), "0", StringComparison.Ordinal),
            _ => true
        });
        var vaMode = Text(data, "va_mode").Trim();
        if (onlyVaEnabled || !string.Equals(vaMode, "all", StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(vaMode, "none", StringComparison.OrdinalIgnoreCase))
        {
            logger.LogWarning("SePay không lưu bộ lọc webhook như yêu cầu. WebhookId={WebhookId}, OnlyVa={OnlyVa}, VaMode={VaMode}, TraceId={TraceId}.",
                webhookId, onlyVa.ValueKind == JsonValueKind.String ? onlyVa.GetString() : onlyVa.ToString(), vaMode,
                Activity.Current?.TraceId.ToString());
            throw new SepaySetupException("WebhookFilterMismatch", "SePay chưa xác nhận cấu hình tài khoản chính. Vui lòng kiểm tra webhook trên SePay.", 409);
        }
    }

    public async Task DeleteWebhookAsync(string token, long id, CancellationToken ct)
    {
        using var request = Authorized(HttpMethod.Delete, "/api/v1/webhooks/" + id, token);
        using var response = await SendRequestAsync(request, ct, allowNotFound: true);
    }

    public async Task<IReadOnlyList<PaymentReconciliationEvidence>> TransactionsAsync(string token, string accountNumber, DateTime? fromUtc, CancellationToken ct, long? providerBankId = null)
    {
        var query = "/api/v1/transactions?account_number=" + Uri.EscapeDataString(accountNumber);
        if (providerBankId is long id) query += "&bank_account_id=" + id.ToString(CultureInfo.InvariantCulture);
        if (fromUtc.HasValue)
        {
            var vnTime = fromUtc.Value.Kind == DateTimeKind.Utc
                ? fromUtc.Value.AddHours(7)
                : fromUtc.Value.ToUniversalTime().AddHours(7);
            query += "&from_date=" + vnTime.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        }

        var rows = await PagesAsync(query, token, ct);
        var results = new List<PaymentReconciliationEvidence>(rows.Count);
        foreach (var row in rows)
        {
            if (TryParseTransaction(row) is { } parsed && (!fromUtc.HasValue || parsed.TransactionTime >= fromUtc.Value.ToUniversalTime()))
                results.Add(parsed);
        }
        return results;
    }

    private PaymentReconciliationEvidence? TryParseTransaction(JsonElement row)
    {
        if (row.ValueKind != JsonValueKind.Object) return null;
        var id = TryParseInt64(row, "id");
        if (id is not > 0) return null;

        var accountNumber = FirstNonEmptyText(row, "account_number", "accountNumber");
        if (string.IsNullOrWhiteSpace(accountNumber) || accountNumber.Length > 100) return null;

        var gateway = FirstNonEmptyText(row, "gateway", "bank_brand_name");
        if (string.IsNullOrWhiteSpace(gateway) || gateway.Length > 100) return null;

        var transactionUtc = TryParseTransactionDate(FirstNonEmptyText(row, "transaction_date", "transactionDate"));
        if (transactionUtc is null) return null;

        var (direction, amount) = ResolveDirectionAndAmount(row);
        if (direction is not ("in" or "out") || amount <= 0 ||
            amount != decimal.Truncate(amount) || amount > 9999999999999999m)
            return null;

        var subAccount = NullableText(row, "sub_account", "subAccount");
        if (subAccount is { Length: > 100 }) return null;

        var referenceCode = NullableText(row, "reference_number", "reference_code", "referenceCode");
        if (referenceCode is { Length: > 100 }) return null;

        var content = FirstText(row, "transaction_content", "content") ?? string.Empty;
        return new PaymentReconciliationEvidence(
            id.Value,
            gateway,
            accountNumber,
            subAccount,
            direction,
            amount,
            transactionUtc.Value,
            referenceCode,
            content);
    }

    private static (string Direction, decimal Amount) ResolveDirectionAndAmount(JsonElement row)
    {
        var explicitType = FirstNonEmptyText(row, "transfer_type", "transferType").ToLowerInvariant();
        if (explicitType is "in" or "out")
        {
            var transferAmount = TryParseDecimal(row, "transfer_amount", "transferAmount");
            if (transferAmount.HasValue) return (explicitType, transferAmount.Value);
        }

        var amountIn = TryParseDecimal(row, "amount_in") ?? 0m;
        if (amountIn > 0) return ("in", amountIn);

        var amountOut = TryParseDecimal(row, "amount_out") ?? 0m;
        if (amountOut > 0) return ("out", amountOut);

        return (string.Empty, 0m);
    }

    private static DateTime? TryParseTransactionDate(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        if (DateTime.TryParseExact(raw.Trim(), "yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture, DateTimeStyles.None, out var local))
            return new DateTimeOffset(DateTime.SpecifyKind(local, DateTimeKind.Unspecified), TimeSpan.FromHours(7)).UtcDateTime;
        if (DateTimeOffset.TryParse(raw.Trim(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var offset))
            return offset.UtcDateTime;
        return null;
    }

    private static long? TryParseInt64(JsonElement row, string name)
    {
        if (!row.TryGetProperty(name, out var value)) return null;
        return value.ValueKind switch
        {
            JsonValueKind.Number when value.TryGetInt64(out var n) => n,
            JsonValueKind.String when long.TryParse(value.GetString(), NumberStyles.None, CultureInfo.InvariantCulture, out var s) => s,
            _ => null
        };
    }

    private static decimal? TryParseDecimal(JsonElement row, params string[] names)
    {
        foreach (var name in names)
        {
            if (!row.TryGetProperty(name, out var value)) continue;
            if (value.ValueKind == JsonValueKind.Number && value.TryGetDecimal(out var d)) return d;
            if (value.ValueKind == JsonValueKind.String &&
                decimal.TryParse(value.GetString(), NumberStyles.Number, CultureInfo.InvariantCulture, out var s))
                return s;
        }
        return null;
    }

    private static string FirstNonEmptyText(JsonElement row, params string[] names)
    {
        foreach (var name in names)
        {
            var value = Text(row, name);
            if (!string.IsNullOrWhiteSpace(value)) return value.Trim();
        }
        return string.Empty;
    }

    private static string? FirstText(JsonElement row, params string[] names)
    {
        foreach (var name in names)
        {
            if (row.TryGetProperty(name, out var prop) && prop.ValueKind == JsonValueKind.String)
                return prop.GetString();
        }
        return null;
    }

    private static string? NullableText(JsonElement row, params string[] names)
    {
        var value = FirstText(row, names);
        return string.IsNullOrWhiteSpace(value) ? null : value.Trim();
    }

    private async Task<IReadOnlyList<JsonElement>> PagesAsync(string path, string token, CancellationToken ct)
    {
        var rows = new List<JsonElement>();
        for (var page = 1; page <= 100; page++)
        {
            var json = await GetAsync(path + (path.Contains('?') ? "&" : "?") + "limit=100&page=" + page, token, ct);
            var data = Property(json, "data");
            if (data.ValueKind != JsonValueKind.Array) throw InvalidResponse("ExpectedArray", "data");
            rows.AddRange(data.EnumerateArray().Select(x => x.Clone()));
            if (!json.TryGetProperty("meta", out var meta))
            {
                if (data.GetArrayLength() == 0) return rows;
                throw InvalidResponse("MissingField", "meta");
            }
            var pagination = Property(meta, "pagination");
            var current = Number(pagination, "current_page");
            if (current != page) throw InvalidResponse("PageMismatch", "current_page");
            if (current >= Number(pagination, "last_page")) return rows;
        }
        throw new SepaySetupException("TooManyAccounts", "Danh sách SePay vượt giới hạn hỗ trợ. Vui lòng liên hệ quản trị viên.");
    }

    private async Task<JsonElement> GetAsync(string path, string token, CancellationToken ct)
    {
        using var request = Authorized(HttpMethod.Get, path, token);
        return await SendAsync(request, ct);
    }

    private static HttpRequestMessage Authorized(HttpMethod method, string path, string token)
    {
        var request = new HttpRequestMessage(method, Origin + path);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        return request;
    }

    private async Task<JsonElement> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        try
        {
            using var response = await SendRequestAsync(request, ct);
            if (response.Content.Headers.ContentLength is > 1048576) throw InvalidResponse("BodyTooLarge");
            await using var stream = await response.Content.ReadAsStreamAsync(ct);
            using var buffer = new MemoryStream();
            var bytes = new byte[8192];
            int count;
            while ((count = await stream.ReadAsync(bytes, ct)) > 0)
            {
                if (buffer.Length + count > 1048576) throw InvalidResponse("BodyTooLarge");
                await buffer.WriteAsync(bytes.AsMemory(0, count), ct);
            }
            using var document = JsonDocument.Parse(buffer.GetBuffer().AsMemory(0, (int)buffer.Length), new JsonDocumentOptions { MaxDepth = 32 });
            if (document.RootElement.ValueKind != JsonValueKind.Object) throw InvalidResponse("ExpectedObject");
            if (document.RootElement.TryGetProperty("status", out var status) &&
                (status.ValueKind != JsonValueKind.String || status.GetString() != "success"))
                throw InvalidResponse("UnexpectedApiStatus", "status");
            return document.RootElement.Clone();
        }
        catch (JsonException) { throw InvalidResponse("InvalidJson"); }
        catch (HttpRequestException exception)
        {
            LogTransportFailure(request, exception.GetType().Name);
            throw ProviderUnavailable();
        }
    }

    private async Task<HttpResponseMessage> SendRequestAsync(HttpRequestMessage request, CancellationToken ct, bool allowNotFound = false)
    {
        var start = Stopwatch.GetTimestamp();
        HttpResponseMessage response;
        try
        {
            response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
        }
        catch (HttpRequestException exception)
        {
            LogTransportFailure(request, exception.GetType().Name);
            throw ProviderUnavailable();
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            LogTransportFailure(request, "Timeout");
            throw;
        }

        var status = response.StatusCode;
        var accepted = response.IsSuccessStatusCode || allowNotFound && status == HttpStatusCode.NotFound;
        logger.Log(accepted ? LogLevel.Debug : LogLevel.Warning,
            "SePay HTTP {Method} {ProviderPath} trả {StatusCode} sau {ElapsedMs} ms. AuthScheme={AuthScheme}, HasBearerToken={HasBearerToken}, TraceId={TraceId}.",
            request.Method.Method, request.RequestUri!.AbsolutePath, (int)status,
            Stopwatch.GetElapsedTime(start).TotalMilliseconds, request.Headers.Authorization?.Scheme,
            !string.IsNullOrWhiteSpace(request.Headers.Authorization?.Parameter), Activity.Current?.TraceId.ToString());
        if (accepted) return response;
        if (status is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
        {
            var error = await ReadProviderAuthErrorAsync(response, ct);
            logger.LogWarning("SePay xác thực request không thành công. Method={Method}, ProviderPath={ProviderPath}, Status={Status}, ErrorCode={ErrorCode}, Error={Error}, TraceId={TraceId}.",
                request.Method.Method, request.RequestUri!.AbsolutePath, (int)status, error.Code, error.Message,
                Activity.Current?.TraceId.ToString());
        }
        response.Dispose();
        throw ProviderFailure(status);
    }

    private static async Task<(string? Code, string? Message)> ReadProviderAuthErrorAsync(HttpResponseMessage response, CancellationToken ct)
    {
        try
        {
            using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
            var root = document.RootElement;
            return (SafeErrorField(root, "error_code") ?? SafeErrorField(root, "error"), SafeErrorField(root, "message"));
        }
        catch (Exception exception) when (exception is JsonException or IOException or OperationCanceledException)
        {
            return (null, "Provider response was not readable JSON");
        }
    }

    private static string? SafeErrorField(JsonElement root, string field)
    {
        if (!root.TryGetProperty(field, out var value) || value.ValueKind != JsonValueKind.String) return null;
        var text = value.GetString()?.Trim();
        return text is { Length: > 0 and <= 160 } && !text.Contains("Bearer", StringComparison.OrdinalIgnoreCase) ? text : null;
    }

    private void LogTransportFailure(HttpRequestMessage request, string reason) =>
        logger.LogWarning("Lỗi kết nối SePay HTTP {Method} {ProviderPath}. Reason={Reason}, TraceId={TraceId}.",
            request.Method.Method, request.RequestUri!.AbsolutePath, reason, Activity.Current?.TraceId.ToString());

    private JsonElement Property(JsonElement json, string name) => json.ValueKind == JsonValueKind.Object &&
        json.TryGetProperty(name, out var value) ? value : throw InvalidResponse("MissingField", name);
    private long Number(JsonElement json, string name)
    {
        var value = Property(json, name);
        return value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out var number)
            ? number : throw InvalidResponse("ExpectedInteger", name);
    }
    private static bool Active(JsonElement json) => json.ValueKind == JsonValueKind.Object && json.TryGetProperty("active", out var value) &&
        (value.ValueKind == JsonValueKind.True || value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var n) && n == 1);
    private static string Text(JsonElement json, string name) => json.ValueKind == JsonValueKind.Object && json.TryGetProperty(name, out var value) &&
        value.ValueKind == JsonValueKind.String ? value.GetString()! : "";
    private SepaySetupException InvalidResponse(string reason, string? field = null, JsonValueKind? valueKind = null)
    {
        logger.LogWarning("Phản hồi SePay không hợp lệ. Reason={Reason}, Field={Field}, ValueKind={ValueKind}, TraceId={TraceId}.",
            reason, field, valueKind, Activity.Current?.TraceId.ToString());
        return new("ProviderResponse", "SePay trả dữ liệu không phù hợp. Chưa thể hoàn tất kết nối.", 503);
    }
    private static SepaySetupException ProviderUnavailable() =>
        new("ProviderUnavailable", "Không kết nối được SePay. Vui lòng thử lại.", 503);
    private static SepaySetupException ProviderFailure(HttpStatusCode status) => new(
        status is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden ? "AuthorizationRequired" : "ProviderUnavailable",
        status is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden
            ? "SePay yêu cầu cấp lại quyền hoặc bổ sung quyền quản lý company, ngân hàng và webhook."
            : "SePay chưa xử lý được yêu cầu. Vui lòng thử lại.", 503);
}
