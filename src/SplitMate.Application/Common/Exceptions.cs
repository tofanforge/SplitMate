namespace SplitMate.Application.Common;

/// <summary>An error that is safe to show to the user, mapped to an HTTP status by the API.</summary>
public class AppException(int statusCode, string message, IDictionary<string, string[]>? errors = null)
    : Exception(message)
{
    public int StatusCode { get; } = statusCode;
    public IDictionary<string, string[]>? Errors { get; } = errors;
}

public sealed class NotFoundException(string message = "Not found.") : AppException(404, message);

public sealed class ForbiddenException(string message = "You don't have access to this.") : AppException(403, message);

public sealed class ConflictException(string message) : AppException(409, message);

public sealed class UnauthorizedException(string message = "Invalid credentials.") : AppException(401, message);

public sealed class ValidationException(string message, IDictionary<string, string[]>? errors = null)
    : AppException(400, message, errors);
