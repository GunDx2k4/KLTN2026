using System.Diagnostics;
using LegendsTeamVN.BadmintonClub.Application.DTOs.Payments.Requests;
using LegendsTeamVN.BadmintonClub.Application.Features.Payments.Reconciliation.Webhook;
using LegendsTeamVN.BadmintonClub.Application.Features.Payments.SepaySetup.ActivateConnection;
using LegendsTeamVN.BadmintonClub.Application.Features.Payments.SepaySetup.CompleteAuthorization;
using LegendsTeamVN.BadmintonClub.Application.Features.Payments.SepaySetup.CompleteConnection;
using LegendsTeamVN.BadmintonClub.Application.Features.Payments.SepaySetup.ConfigureApplication;
using LegendsTeamVN.BadmintonClub.Application.Features.Payments.SepaySetup.DisconnectConnection;
using LegendsTeamVN.BadmintonClub.Application.Features.Payments.SepaySetup.GetApplication;
using LegendsTeamVN.BadmintonClub.Application.Features.Payments.SepaySetup.GetConnection;
using LegendsTeamVN.BadmintonClub.Application.Features.Payments.SepaySetup.ListBankAccounts;
using LegendsTeamVN.BadmintonClub.Application.Features.Payments.SepaySetup.ListConnections;
using LegendsTeamVN.BadmintonClub.Application.Features.Payments.SepaySetup.SelectBank;
using LegendsTeamVN.BadmintonClub.Application.Features.Payments.SepaySetup.StartConnection;
using LegendsTeamVN.BadmintonClub.Application.Features.Payments.SepaySetup.SyncTransactions;
using LegendsTeamVN.BadmintonClub.Domain.Constants;
using LegendsTeamVN.BadmintonClub.Presentation.Extensions;
using LegendsTeamVN.BadmintonClub.Presentation.Security;
using LegendsTeamVN.Core.Identity.Authorization;
using LegendsTeamVN.Core.Presentation.Abstractions;
using LegendsTeamVN.Core.Presentation.Extensions;
using LegendsTeamVN.Core.Utilities.Results;
using MediatR;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace LegendsTeamVN.BadmintonClub.Presentation.Endpoints;

public sealed class SepaySetupEndpoint : EndpointGroupBase
{
    protected override string Name => "sepay";
    protected override string? Tag => "UC18 - Kết nối SePay";

    protected override void Map(RouteGroupBuilder group)
    {
        var admin = group.MapGroup("application").RequireAuthorization("SessionOperations")
            .RequirePermission(AppPermissions.Integrations.SepayManage);
        admin.MapGet("", GetApplication);
        admin.MapPut("", ConfigureApplication);
        group.MapGet("oauth/callback", Callback).AllowAnonymous();
    }

    private static async Task<IResult> GetApplication(HttpContext context, ISender sender, CancellationToken ct)
    {
        context.Response.Headers.CacheControl = "no-store";
        return (await sender.Send(new GetSepayApplicationQuery(), ct)).ToSepayHttpResult(context);
    }

    private static async Task<IResult> ConfigureApplication(ConfigureSepayApplicationRequest input, HttpContext context, ISender sender, CancellationToken ct)
    {
        context.Response.Headers.CacheControl = "no-store";
        return (await sender.Send(new ConfigureSepayApplicationCommand(input), ct)).ToSepayHttpResult(context);
    }

    private static async Task<IResult> Callback(string state, string? code, string? error, HttpContext context, ISender sender, CancellationToken ct)
    {
        context.Response.Headers.CacheControl = "no-store";
        context.Response.Headers["Referrer-Policy"] = "no-referrer";
        return (await sender.Send(new CompleteSepayAuthorizationCommand(state, code, error), ct))
            .ToSepayHttpResult(context, onSuccess: data => Results.Redirect(data.ReturnUrl));
    }
}

public sealed class ClubSepayEndpoint : EndpointGroupBase
{
    protected override string Name => "clubs/{groupId:guid}/sepay";
    protected override string? Tag => "UC18 - Kết nối SePay CLB";

    protected override void Map(RouteGroupBuilder group)
    {
        group.RequireAuthorization("SessionOperations").RequireGroupPermission(GroupPermissions.Finance.BankManage);
        group.MapGet("", Status);
        group.MapPost("authorize", Start);
        group.MapPost("complete", Complete);
        group.MapGet("accounts", Accounts);
        group.MapGet("connections", Connections);
        group.MapPost("account", Select);
        group.MapPost("activate", Activate);
        group.MapPost("sync", Sync);
        group.MapDelete("", Disconnect);
        group.MapDelete("connections/{connectionId:guid}", DisconnectById);
    }

    private static async Task<IResult> Status(Guid groupId, HttpContext context, ISender sender, CancellationToken ct)
    {
        context.Response.Headers.CacheControl = "no-store";
        return (await sender.Send(new GetClubSepayConnectionQuery(groupId), ct)).ToSepayHttpResult(context);
    }
    private static async Task<IResult> Start(Guid groupId, HttpContext context, ISender sender,
        CancellationToken ct, bool returnToMobileApp = false)
    {
        context.Response.Headers.CacheControl = "no-store";
        return (await sender.Send(new StartSepayConnectionCommand(groupId, returnToMobileApp), ct)).ToSepayHttpResult(context);
    }
    private static async Task<IResult> Accounts(Guid groupId, HttpContext context, ISender sender, CancellationToken ct)
    {
        context.Response.Headers.CacheControl = "no-store";
        return (await sender.Send(new ListSepayBankAccountsQuery(groupId), ct)).ToSepayHttpResult(context);
    }
    private static async Task<IResult> Complete(Guid groupId, CompleteSepayRequest input, HttpContext context, ISender sender, CancellationToken ct)
    {
        context.Response.Headers.CacheControl = "no-store";
        return (await sender.Send(new CompleteClubSepayConnectionCommand(groupId, input.Ticket), ct)).ToSepayHttpResult(context);
    }
    private static async Task<IResult> Select(Guid groupId, SelectSepayBankRequest input, HttpContext context, ISender sender, CancellationToken ct)
    {
        context.Response.Headers.CacheControl = "no-store";
        return (await sender.Send(new SelectSepayBankCommand(groupId, input.ProviderBankId), ct)).ToSepayHttpResult(context);
    }
    private static async Task<IResult> Activate(Guid groupId, HttpContext context, ISender sender, CancellationToken ct)
    {
        context.Response.Headers.CacheControl = "no-store";
        return (await sender.Send(new ActivateSepayConnectionCommand(groupId), ct)).ToSepayHttpResult(context);
    }
    private static async Task<IResult> Sync(Guid groupId, HttpContext context, ISender sender, CancellationToken ct)
    {
        context.Response.Headers.CacheControl = "no-store";
        return (await sender.Send(new SyncClubSepayTransactionsCommand(groupId), ct)).ToSepayHttpResult(context);
    }
    private static async Task<IResult> Disconnect(Guid groupId, HttpContext context, ISender sender, CancellationToken ct)
    {
        context.Response.Headers.CacheControl = "no-store";
        return (await sender.Send(new DisconnectSepayConnectionCommand(groupId), ct)).ToSepayHttpResult(context);
    }
    private static async Task<IResult> Connections(Guid groupId, HttpContext context, ISender sender, CancellationToken ct)
    {
        context.Response.Headers.CacheControl = "no-store";
        return (await sender.Send(new ListClubSepayConnectionsQuery(groupId), ct)).ToSepayHttpResult(context);
    }
    private static async Task<IResult> DisconnectById(Guid groupId, Guid connectionId, HttpContext context, ISender sender, CancellationToken ct)
    {
        context.Response.Headers.CacheControl = "no-store";
        return (await sender.Send(new DisconnectSepayConnectionCommand(groupId, connectionId), ct)).ToSepayHttpResult(context);
    }
    public sealed record SelectSepayBankRequest(long ProviderBankId);
    public sealed record CompleteSepayRequest(string Ticket);
}

public sealed class SepayWebhookEndpoint : EndpointGroupBase
{
    protected override string Name => "webhooks/sepay";

    protected override void Map(RouteGroupBuilder group) => group.MapPost("{bankAccountId:guid}", Receive)
        .AllowAnonymous().WithName("ReceiveSepayWebhook");

    private static async Task<IResult> Receive(Guid bankAccountId, HttpRequest request, ISender sender, CancellationToken ct)
    {
        var start = Stopwatch.GetTimestamp();
        var context = request.HttpContext;
        context.Response.Headers.CacheControl = "no-store";
        var logger = context.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger<SepayWebhookEndpoint>();
        var traceId = Activity.Current?.TraceId.ToString() ?? context.TraceIdentifier;
        var signature = request.Headers["X-SePay-Signature"].ToString();
        var timestamp = request.Headers["X-SePay-Timestamp"].ToString();

        logger.LogInformation(
            "Tiếp nhận webhook SePay đến. BankAccountId={BankAccountId}, ConnectionId={ConnectionId}, ContentType={ContentType}, ContentLength={ContentLength}, HasSignature={HasSignature}, HasTimestamp={HasTimestamp}, TraceId={TraceId}.",
            bankAccountId,
            request.Query["connectionId"].ToString(),
            request.ContentType,
            request.ContentLength,
            !string.IsNullOrWhiteSpace(signature),
            !string.IsNullOrWhiteSpace(timestamp),
            traceId);

        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(25));
        if (!request.HasJsonContentType()) return Reject(StatusCodes.Status415UnsupportedMediaType, "ExpectedJson");
        if (request.ContentLength > 65536) return Reject(StatusCodes.Status413PayloadTooLarge, "PayloadTooLarge");
        using var body = new MemoryStream();
        var buffer = new byte[4096];
        try
        {
            int count;
            while ((count = await request.Body.ReadAsync(buffer.AsMemory(), deadline.Token)) != 0)
            {
                if (body.Length + count > 65536) return Reject(StatusCodes.Status413PayloadTooLarge, "PayloadTooLarge");
                await body.WriteAsync(buffer.AsMemory(0, count), deadline.Token);
            }
            var result = await sender.Send(new ProcessSepayWebhookCommand(bankAccountId, body.ToArray(), signature, timestamp), deadline.Token);
            if (result.IsFailure && result.Error.Type == ErrorType.Failure)
            {
                LogCompletion(StatusCodes.Status503ServiceUnavailable, result.Error.Code);
                return Results.Json(new { success = false }, statusCode: StatusCodes.Status503ServiceUnavailable);
            }
            if (result.IsFailure)
            {
                var statusCode = result.Error.Type switch
                {
                    ErrorType.Validation => StatusCodes.Status400BadRequest,
                    ErrorType.NotFound => StatusCodes.Status404NotFound,
                    ErrorType.Conflict => StatusCodes.Status409Conflict,
                    ErrorType.Unauthorized => StatusCodes.Status401Unauthorized,
                    ErrorType.Forbidden => StatusCodes.Status403Forbidden,
                    _ => StatusCodes.Status500InternalServerError
                };
                LogCompletion(statusCode, result.Error.Code);
            }
            else
            {
                LogCompletion(StatusCodes.Status200OK, "Accepted");
            }
            return result.Match(onSuccess: data => Results.Json(data));
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            LogRejection(StatusCodes.Status503ServiceUnavailable, "RequestTimeout");
            return Results.Json(new { success = false }, statusCode: StatusCodes.Status503ServiceUnavailable);
        }

        IResult Reject(int status, string reason)
        {
            LogRejection(status, reason);
            return Results.StatusCode(status);
        }

        void LogRejection(int status, string reason)
        {
            logger.LogWarning("Webhook SePay dừng tại API. BankAccountId={BankAccountId}, StatusCode={StatusCode}, Reason={Reason}, ElapsedMs={ElapsedMs}, TraceId={TraceId}.",
                bankAccountId, status, reason, Stopwatch.GetElapsedTime(start).TotalMilliseconds, traceId);
        }

        void LogCompletion(int status, string outcome)
        {
            logger.LogInformation("Phản hồi webhook SePay. BankAccountId={BankAccountId}, StatusCode={StatusCode}, Outcome={Outcome}, ElapsedMs={ElapsedMs}, TraceId={TraceId}.",
                bankAccountId, status, outcome, Stopwatch.GetElapsedTime(start).TotalMilliseconds, traceId);
        }
    }
}
