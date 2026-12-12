using Microsoft.AspNetCore.Identity;
using SplitMate.Domain;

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

    /// <summary>UPI ID (e.g. name@okbank) so friends can pay this person from any UPI app.</summary>
    public string? UpiId { get; set; }

    // Notification preferences: which kinds of events reach this person on each channel.
    // The phone number for SMS uses Identity's PhoneNumber / PhoneNumberConfirmed.
    public NotificationCategory EmailNotifications { get; set; } = NotificationCategory.EmailDefault;
    public NotificationCategory PushNotifications { get; set; } = NotificationCategory.PushDefault;
    public NotificationCategory SmsNotifications { get; set; } = NotificationCategory.SmsDefault;
}
