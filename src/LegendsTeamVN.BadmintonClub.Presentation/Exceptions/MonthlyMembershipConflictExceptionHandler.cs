using LegendsTeamVN.BadmintonClub.Domain.Exceptions;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace LegendsTeamVN.BadmintonClub.Presentation.Exceptions;

internal sealed class MonthlyMembershipConflictExceptionHandler : IExceptionHandler
{
    public async ValueTask<bool> TryHandleAsync(HttpContext context, Exception exception, CancellationToken ct)
    {
        if (exception is not LedgerWriteConflictException conflict || !context.Request.Path.Value!.Contains("/monthly-membership", StringComparison.OrdinalIgnoreCase)) return false;
        context.Response.StatusCode = StatusCodes.Status409Conflict;
        var problem = new ProblemDetails { Status = StatusCodes.Status409Conflict, Title = "Xung đột cập nhật", Detail = conflict.Message };
        problem.Extensions["code"] = conflict.Code;
        await context.Response.WriteAsJsonAsync(problem, ct);
        return true;
    }
}
