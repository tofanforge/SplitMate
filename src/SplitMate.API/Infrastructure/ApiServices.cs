using System.IdentityModel.Tokens.Jwt;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.SignalR;
using SplitMate.Application.Common;
using SplitMate.Application.Contracts;

namespace SplitMate.API.Infrastructure;

public sealed class HttpCurrentUser(IHttpContextAccessor accessor) : ICurrentUser
{
    public Guid UserId
    {
        get
        {
            var value = accessor.HttpContext?.User.FindFirst(JwtRegisteredClaimNames.Sub)?.Value;
            return Guid.TryParse(value, out var id) ? id : throw new UnauthorizedException("Please log in.");
        }
    }
}

/// <summary>Each signed-in browser tab connects here; events are pushed to all of a user's connections.</summary>
[Authorize]
public sealed class NotificationsHub : Hub;

public sealed class SubUserIdProvider : IUserIdProvider
{
    public string? GetUserId(HubConnectionContext connection) =>
        connection.User.FindFirst(JwtRegisteredClaimNames.Sub)?.Value;
}

public sealed class SignalRNotifier(IHubContext<NotificationsHub> hub) : IRealtimeNotifier
{
    public Task NotifyAsync(IEnumerable<Guid> userIds, RealtimeEvent evt, CancellationToken ct = default)
    {
        var ids = userIds.Select(id => id.ToString()).Distinct().ToList();
        return ids.Count == 0 ? Task.CompletedTask : hub.Clients.Users(ids).SendAsync("event", evt, ct);
    }
}

/// <summary>Turns exceptions into RFC 7807 problem responses with user-friendly messages.</summary>
public sealed class ProblemExceptionHandler(IProblemDetailsService problems, ILogger<ProblemExceptionHandler> logger) : IExceptionHandler
{
    public async ValueTask<bool> TryHandleAsync(HttpContext context, Exception exception, CancellationToken ct)
    {
        ProblemDetails details;
        switch (exception)
        {
            case AppException app:
                details = new ProblemDetails { Status = app.StatusCode, Title = app.Message };
                if (app.Errors is not null) details.Extensions["errors"] = app.Errors;
                break;
            case BadHttpRequestException bad:
                details = new ProblemDetails { Status = bad.StatusCode, Title = "The request was not valid." };
                break;
            case OperationCanceledException when context.RequestAborted.IsCancellationRequested:
                details = new ProblemDetails { Status = 499, Title = "Request cancelled." };
                break;
            default:
                logger.LogError(exception, "Unhandled error for {Method} {Path}", context.Request.Method, context.Request.Path);
                details = new ProblemDetails { Status = 500, Title = "Something went wrong. Please try again." };
                break;
        }

        context.Response.StatusCode = details.Status ?? 500;
        return await problems.TryWriteAsync(new ProblemDetailsContext
        {
            HttpContext = context,
            ProblemDetails = details,
            Exception = exception
        });
    }
}
