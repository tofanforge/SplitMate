using SplitMate.Domain;

namespace SplitMate.Application.Contracts;

// ---------- Users & auth ----------

public sealed record UserDto(Guid Id, string Name, string Email, bool IsPlaceholder, string? UpiId = null);

public sealed record MeDto(
    Guid Id, string Name, string Email, string DefaultCurrency, bool HasPassword, DateTime CreatedAtUtc, string? UpiId = null);

public sealed record AuthResponse(
    string AccessToken, DateTime AccessTokenExpiresAtUtc, string RefreshToken, MeDto User);

public sealed record RegisterRequest(string Name, string Email, string Password, string? DefaultCurrency);
public sealed record LoginRequest(string Email, string Password);
public sealed record RefreshRequest(string RefreshToken);
public sealed record GoogleLoginRequest(string IdToken);
public sealed record ForgotPasswordRequest(string Email);
public sealed record ResetPasswordRequest(string Email, string Token, string NewPassword);
public sealed record ChangePasswordRequest(string? CurrentPassword, string NewPassword);
public sealed record UpdateProfileRequest(string Name, string DefaultCurrency, string? UpiId = null);
public sealed record PublicConfigDto(string? GoogleClientId, bool EmailEnabled, bool PhoneLoginEnabled = false, string? PhoneCodeChannel = null);

// Phone login: start → verify the code → (new numbers only) register with a name.
public sealed record PhoneStartResponse(string Channel, int ExpiresInSeconds, int ResendAfterSeconds);
/// <summary>Either <c>Auth</c> (the number belongs to an account) or <c>RegistrationToken</c> (a new number).</summary>
public sealed record PhoneVerifyResponse(AuthResponse? Auth, string? RegistrationToken);
public sealed record PhoneRegisterRequest(string RegistrationToken, string Name, string? Email, string? DefaultCurrency);

// ---------- Notifications ----------

public sealed record NotificationSettingsDto(
    List<NotificationCategory> Email,
    List<NotificationCategory> Push,
    List<NotificationCategory> Sms,
    string? PhoneNumber,
    bool PhoneVerified,
    bool EmailEnabled,
    bool PushEnabled,
    string? PushPublicKey,
    int PushDevices,
    bool SmsEnabled,
    /// <summary>How phone verification codes are sent: "whatsapp", "sms", or null when not set up.</summary>
    string? PhoneCodeChannel = null,
    /// <summary>True when the Android/iOS apps can get push notifications (Firebase).</summary>
    bool AppPushEnabled = false);

public sealed record UpdateNotificationSettingsRequest(
    List<NotificationCategory>? Email, List<NotificationCategory>? Push, List<NotificationCategory>? Sms);

public sealed record PhoneNumberRequest(string PhoneNumber);
public sealed record VerifyPhoneRequest(string PhoneNumber, string Code);
public sealed record PushSubscriptionRequest(string Endpoint, string P256dh, string Auth);
/// <summary>A Firebase device token from the Android/iOS app.</summary>
public sealed record AppPushTokenRequest(string Token, string? Platform);
public sealed record PushUnsubscribeRequest(string Endpoint);

// ---------- Money ----------

public sealed record CurrencyAmount(string Currency, decimal Amount);

/// <summary>From owes To.</summary>
public sealed record DebtDto(Guid? GroupId, string Currency, UserDto From, UserDto To, decimal Amount);

public sealed record DashboardDto(
    List<CurrencyAmount> TotalBalance,
    List<CurrencyAmount> YouOwe,
    List<CurrencyAmount> YouAreOwed);

// ---------- Friends ----------

/// <summary>Amount is from the viewer's perspective: positive = the friend owes you.</summary>
public sealed record FriendBalanceItem(Guid? GroupId, string? GroupName, string Currency, decimal Amount);

public sealed record FriendSummaryDto(UserDto Friend, List<CurrencyAmount> Balance, List<FriendBalanceItem> Breakdown);

public sealed record SharedGroupDto(Guid Id, string Name, GroupType Type);

public sealed record FriendDetailDto(FriendSummaryDto Summary, List<SharedGroupDto> SharedGroups);

public sealed record AddPersonRequest(string Email, string? Name);

// ---------- Groups ----------

public sealed record GroupSummaryDto(
    Guid Id,
    string Name,
    GroupType Type,
    string DefaultCurrency,
    int MemberCount,
    List<CurrencyAmount> MyBalance,
    List<DebtDto> MyDebts,
    DateTime UpdatedAtUtc);

public sealed record GroupMemberDto(UserDto User, bool IsActive, List<CurrencyAmount> Balance);

public sealed record GroupDetailDto(
    Guid Id,
    string Name,
    GroupType Type,
    string DefaultCurrency,
    bool SimplifyDebts,
    string InviteToken,
    Guid CreatedById,
    DateTime CreatedAtUtc,
    List<GroupMemberDto> Members,
    List<DebtDto> Debts,
    List<CurrencyAmount> TotalSpent,
    SplitType DefaultSplitType,
    List<SplitInputDto> DefaultSplit);

public sealed record CreateGroupRequest(
    string Name, GroupType Type, string? DefaultCurrency, bool? SimplifyDebts, List<AddPersonRequest>? Members);

public sealed record UpdateGroupRequest(
    string Name, GroupType Type, string DefaultCurrency, bool SimplifyDebts,
    SplitType? DefaultSplitType = null, List<SplitInputDto>? DefaultSplit = null);

/// <summary>Converts every balance in the group that isn't in <c>ToCurrency</c> into it, at today's rate.</summary>
public sealed record ConvertCurrencyRequest(string ToCurrency);

public sealed record GroupInviteInfoDto(Guid GroupId, string Name, GroupType Type, int MemberCount, bool AlreadyMember);

// ---------- Expenses ----------

public sealed record SplitInputDto(Guid UserId, decimal Value);

public sealed record ExpenseShareDto(UserDto User, decimal PaidShare, decimal OwedShare, decimal? SplitValue);

/// <summary>One line of an itemized receipt and the people who share it.</summary>
public sealed record ExpenseItemDto(string Name, decimal Amount, List<Guid> UserIds);

public sealed record AttachmentDto(Guid Id, string Url, string ThumbnailUrl, int Width, int Height, UserDto UploadedBy, DateTime CreatedAtUtc);

public sealed record ExpenseDto(
    Guid Id,
    Guid? GroupId,
    string? GroupName,
    string Description,
    decimal Amount,
    string Currency,
    string Category,
    DateTime Date,
    SplitType SplitType,
    string? Notes,
    bool IsPayment,
    RepeatInterval Repeat,
    UserDto CreatedBy,
    DateTime CreatedAtUtc,
    UserDto UpdatedBy,
    DateTime UpdatedAtUtc,
    bool IsDeleted,
    List<ExpenseShareDto> Shares,
    decimal MyNet,
    int CommentCount,
    List<ExpenseItemDto> Items,
    List<AttachmentDto> Attachments);

public sealed record SaveExpenseRequest(
    Guid? GroupId,
    string Description,
    decimal Amount,
    string Currency,
    string? Category,
    DateTime Date,
    SplitType SplitType,
    List<SplitInputDto> Payers,
    List<SplitInputDto> Splits,
    string? Notes,
    RepeatInterval Repeat,
    List<ExpenseItemDto>? Items = null);

public sealed record PaymentRequest(
    Guid? GroupId, Guid FromUserId, Guid ToUserId, decimal Amount, string Currency, DateTime? Date, string? Notes);

public sealed record ExpenseQuery(
    Guid? GroupId, Guid? FriendId, string? Search, bool IncludeDeleted = false, int Page = 1, int PageSize = 30,
    string? Category = null, DateTime? From = null, DateTime? To = null, bool? Payments = null);

public sealed record PagedResult<T>(List<T> Items, int Page, int PageSize, bool HasMore);

public sealed record CommentDto(Guid Id, Guid ExpenseId, UserDto User, string Content, DateTime CreatedAtUtc);

public sealed record AddCommentRequest(string Content);

// ---------- Activity ----------

public sealed record ActivityDto(
    Guid Id,
    ActivityType Type,
    UserDto Actor,
    string Summary,
    Guid? GroupId,
    Guid? ExpenseId,
    decimal? Impact,
    string? Currency,
    bool IsRead,
    DateTime CreatedAtUtc);

/// <summary>Pushed to clients over SignalR so open screens can refresh.</summary>
public sealed record RealtimeEvent(string Kind, Guid? GroupId, Guid? ExpenseId, ActivityDto? Activity);

// ---------- Insights, currencies & budgets ----------

public sealed record StatPoint(string Key, decimal Amount);

/// <summary>
/// Spending in one currency (or everything converted to it). "Share" is what the viewer owes for their part of
/// expenses (their real spending); "Paid" is what they paid out; "Group total" is the whole cost of the expenses.
/// </summary>
public sealed record StatsDto(
    string Currency,
    bool Converted,
    decimal MyShare,
    decimal MyPaid,
    decimal Total,
    int ExpenseCount,
    List<StatPoint> ByCategory,
    List<StatPoint> ByMonth,
    List<StatPoint> ByGroup,
    List<string> MissingRates);

public sealed record StatsQuery(Guid? GroupId, DateTime? From, DateTime? To, string? ConvertTo);

public sealed record RatesDto(string Base, DateTime AsOfUtc, string Source, Dictionary<string, decimal> Rates);

public sealed record BudgetDto(Guid Id, string Category, string Currency, decimal Amount, decimal Spent, decimal Percent, string Month);

public sealed record SaveBudgetRequest(string Category, string Currency, decimal Amount);
