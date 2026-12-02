using Microsoft.AspNetCore.Identity;

namespace SplitMate.Infrastructure.Identity;

public sealed class ApplicationUser : IdentityUser<Guid>
{
    public string DisplayName { get; set; } = string.Empty;

    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;

    public string DefaultCurrency { get; set; } = "USD";

    /// <summary>
    /// True for people who were added by email (as a friend or group member) but haven't signed up yet.
    /// Signing up with the same email claims this account and all its expenses.
    /// </summary>
    public bool IsPlaceholder { get; set; }

    public Guid? InvitedById { get; set; }
}
