namespace LegendsTeamVN.BadmintonClub.Application.DTOs.Payments.Responses;

public sealed record SepayApplicationResponse(string ClientId, bool HasClientSecret, string PublicApiBaseUrl,
    string FrontendBaseUrl, string CallbackUrl, bool Enabled, Guid? Revision, bool WebhookEnabled);
public sealed record SepayConnectionResponse(Guid? ConnectionId, Guid? BankAccountId, string Status, long? CompanyId,
    string? Gateway, DateTime? ConnectedAt, bool ApplicationReady, bool WebhookEnabled,
    DateTime? LastSyncedAt = null, string? LastSyncStatus = null, string? LastSyncError = null, int LastSyncedTransactionsCount = 0, DateTime? OutflowEnabledAt = null);
public sealed record SepayAuthorizationResponse(string AuthorizationUrl);
public sealed record SepayCallbackResponse(string ReturnUrl);
public sealed record SepayBankAccountResponse(long Id, string AccountNumber, string AccountHolder, string BankBin,
    string Gateway, bool Active, bool MatchesClubBank);
public sealed record SepaySyncResultResponse(Guid ConnectionId, DateTime SyncedAt, string Status, int FetchedCount,
    int ImportedCount, int SkippedDuplicates, int MatchedCount, string? ErrorMessage = null);
