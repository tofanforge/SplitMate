namespace SplitMate.Domain.Entities;

// Users live in the Infrastructure layer (ASP.NET Core Identity). Domain entities
// reference them by id only, which keeps this project free of persistence concerns.

public class Group
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = string.Empty;
    public GroupType Type { get; set; } = GroupType.Other;
    public string DefaultCurrency { get; set; } = "USD";
    public bool SimplifyDebts { get; set; } = true;

    /// <summary>How new expenses in this group are split by default (e.g. 60/40 for a couple).</summary>
    public SplitType DefaultSplitType { get; set; } = SplitType.Equal;

    /// <summary>JSON object of member id → percent or shares, used with <see cref="DefaultSplitType"/>.</summary>
    public string? DefaultSplitJson { get; set; }
    public string InviteToken { get; set; } = NewInviteToken();
    public Guid CreatedById { get; set; }
    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAtUtc { get; set; } = DateTime.UtcNow;
    public bool IsDeleted { get; set; }
    public DateTime? DeletedAtUtc { get; set; }

    public List<GroupMember> Members { get; set; } = [];

    public static string NewInviteToken() =>
        Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();
}

public class GroupMember
{
    public Guid GroupId { get; set; }
    public Guid UserId { get; set; }
    public bool IsActive { get; set; } = true;
    public DateTime JoinedAtUtc { get; set; } = DateTime.UtcNow;
    public DateTime? LeftAtUtc { get; set; }
    public Guid? AddedById { get; set; }

    public Group? Group { get; set; }
}

/// <summary>Stored in both directions (A→B and B→A) for simple lookups.</summary>
public class Friendship
{
    public Guid UserId { get; set; }
    public Guid FriendId { get; set; }
    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
}

public class Expense
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid? GroupId { get; set; }
    public string Description { get; set; } = string.Empty;
    public decimal Amount { get; set; }
    public string Currency { get; set; } = "USD";
    public string Category { get; set; } = "general";
    public DateTime Date { get; set; } = DateTime.UtcNow;
    public SplitType SplitType { get; set; } = SplitType.Equal;
    public string? Notes { get; set; }

    /// <summary>Itemized receipt lines as JSON (name, amount, who shares it), when the expense was split by item.</summary>
    public string? ItemsJson { get; set; }

    /// <summary>True when this record is a settle-up payment rather than a shared cost.</summary>
    public bool IsPayment { get; set; }

    public RepeatInterval Repeat { get; set; } = RepeatInterval.None;
    public DateTime? NextRepeatDate { get; set; }
    public Guid? RecurringSourceId { get; set; }

    public Guid CreatedById { get; set; }
    public Guid UpdatedById { get; set; }
    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAtUtc { get; set; } = DateTime.UtcNow;

    public bool IsDeleted { get; set; }
    public DateTime? DeletedAtUtc { get; set; }
    public Guid? DeletedById { get; set; }

    public Group? Group { get; set; }
    public List<ExpenseShare> Shares { get; set; } = [];
    public List<Comment> Comments { get; set; } = [];
    public List<ExpenseAttachment> Attachments { get; set; } = [];
}

/// <summary>A receipt photo (or other image) attached to an expense, stored on Cloudinary.</summary>
public class ExpenseAttachment
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid ExpenseId { get; set; }
    public string Url { get; set; } = string.Empty;
    public string PublicId { get; set; } = string.Empty;
    public int Width { get; set; }
    public int Height { get; set; }
    public long Bytes { get; set; }
    public Guid UploadedById { get; set; }
    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;

    public Expense? Expense { get; set; }
}

/// <summary>A personal monthly spending limit, overall ("all") or for one category, on the user's own share of expenses.</summary>
public class Budget
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid UserId { get; set; }
    public string Category { get; set; } = "all";
    public string Currency { get; set; } = "USD";
    public decimal Amount { get; set; }
    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;

    /// <summary>Highest alert already sent this month (0, 80 or 100) and the month it was for (yyyy-MM).</summary>
    public int LastAlertPercent { get; set; }
    public string? LastAlertMonth { get; set; }
}

/// <summary>One participant's involvement in an expense: what they paid and what they owe.</summary>
public class ExpenseShare
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid ExpenseId { get; set; }
    public Guid UserId { get; set; }
    public decimal PaidShare { get; set; }
    public decimal OwedShare { get; set; }

    /// <summary>The raw split input (percent, shares or adjustment) so edits can be re-displayed.</summary>
    public decimal? SplitValue { get; set; }

    public Expense? Expense { get; set; }
}

public class Comment
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid ExpenseId { get; set; }
    public Guid UserId { get; set; }
    public string Content { get; set; } = string.Empty;
    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
    public bool IsDeleted { get; set; }

    public Expense? Expense { get; set; }
}

public class Activity
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public ActivityType Type { get; set; }
    public Guid ActorId { get; set; }
    public Guid? GroupId { get; set; }
    public Guid? ExpenseId { get; set; }
    public Guid? SubjectUserId { get; set; }

    /// <summary>Text shown after the actor's name, e.g. <c>added "Dinner" in "Goa trip"</c>.</summary>
    public string Summary { get; set; } = string.Empty;
    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;

    public List<ActivityRecipient> Recipients { get; set; } = [];
}

public class ActivityRecipient
{
    public Guid ActivityId { get; set; }
    public Guid UserId { get; set; }

    /// <summary>Effect on this recipient's balance (positive = they get back, negative = they owe).</summary>
    public decimal? Impact { get; set; }
    public string? Currency { get; set; }
    public bool IsRead { get; set; }

    public Activity? Activity { get; set; }
}

public class RefreshToken
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid UserId { get; set; }
    public string TokenHash { get; set; } = string.Empty;
    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
    public DateTime ExpiresAtUtc { get; set; }
    public DateTime? RevokedAtUtc { get; set; }
    public string? ReplacedByTokenHash { get; set; }

    public bool IsActive => RevokedAtUtc is null && ExpiresAtUtc > DateTime.UtcNow;
}

/// <summary>A browser / installed web app that receives push notifications (Web Push, VAPID).</summary>
public class PushSubscription
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid UserId { get; set; }
    public string Endpoint { get; set; } = string.Empty;

    /// <summary>SHA-256 of <see cref="Endpoint"/>; endpoints are too long for a unique index.</summary>
    public string EndpointHash { get; set; } = string.Empty;
    public string P256dh { get; set; } = string.Empty;
    public string Auth { get; set; } = string.Empty;
    public string? UserAgent { get; set; }
    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
}
