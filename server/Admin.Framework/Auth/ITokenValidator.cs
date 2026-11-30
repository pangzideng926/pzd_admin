using System.Security.Claims;

namespace Admin.Framework.Auth;

public sealed record TokenValidationResult(bool IsValid, string? FailureReason = null)
{
    public static TokenValidationResult Valid() => new(true);
    public static TokenValidationResult Invalid(string reason) => new(false, reason);
}

public interface ITokenValidator
{
    Task<TokenValidationResult> ValidateAsync(ClaimsPrincipal principal, CancellationToken cancellationToken = default);
}

public sealed class DefaultTokenValidator : ITokenValidator
{
    public Task<TokenValidationResult> ValidateAsync(ClaimsPrincipal principal, CancellationToken cancellationToken = default)
        => Task.FromResult(TokenValidationResult.Valid());
}
