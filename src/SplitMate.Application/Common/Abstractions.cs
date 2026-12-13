using SplitMate.Application.Contracts;

namespace SplitMate.Application.Common;

public interface ICurrentUser
{
    Guid UserId { get; }
}

public interface IRealtimeNotifier
{
    Task NotifyAsync(IEnumerable<Guid> userIds, RealtimeEvent evt, CancellationToken ct = default);
}

public interface IEmailSender
{
    bool IsEnabled { get; }
    Task SendAsync(string to, string subject, string htmlBody, CancellationToken ct = default);
}

/// <summary>Sends one-time codes by WhatsApp when it is set up, otherwise by SMS.</summary>
public interface IOtpSender
{
    bool IsEnabled { get; }
    /// <summary>"whatsapp", "sms" or "log".</summary>
    string Channel { get; }
    Task SendCodeAsync(string toE164, string code, CancellationToken ct = default);
}

public interface ISmsSender
{
    /// <summary>True when SMS can be sent (a provider, or the development log provider, is configured).</summary>
    bool IsEnabled { get; }
    Task SendAsync(string toE164, string message, CancellationToken ct = default);
}

public interface INotificationSettingsService
{
    Task<NotificationSettingsDto> GetAsync(CancellationToken ct);
    Task<NotificationSettingsDto> UpdateAsync(UpdateNotificationSettingsRequest request, CancellationToken ct);
    Task StartPhoneVerificationAsync(PhoneNumberRequest request, CancellationToken ct);
    Task<NotificationSettingsDto> VerifyPhoneAsync(VerifyPhoneRequest request, CancellationToken ct);
    Task<NotificationSettingsDto> RemovePhoneAsync(CancellationToken ct);
    Task SubscribePushAsync(PushSubscriptionRequest request, string? userAgent, CancellationToken ct);
    Task UnsubscribePushAsync(string endpoint, CancellationToken ct);
    Task SubscribeAppPushAsync(AppPushTokenRequest request, string? userAgent, CancellationToken ct);
    Task<int> SendTestAsync(CancellationToken ct);
}

public interface IAuthService
{
    Task<AuthResponse> RegisterAsync(RegisterRequest request, CancellationToken ct);
    Task<AuthResponse> LoginAsync(LoginRequest request, CancellationToken ct);
    Task<AuthResponse> GoogleLoginAsync(GoogleLoginRequest request, CancellationToken ct);
    Task<PhoneStartResponse> StartPhoneLoginAsync(PhoneNumberRequest request, CancellationToken ct);
    Task<PhoneVerifyResponse> VerifyPhoneLoginAsync(VerifyPhoneRequest request, CancellationToken ct);
    Task<AuthResponse> RegisterWithPhoneAsync(PhoneRegisterRequest request, CancellationToken ct);
    Task<AuthResponse> RefreshAsync(RefreshRequest request, CancellationToken ct);
    Task LogoutAsync(RefreshRequest request, CancellationToken ct);
    Task ForgotPasswordAsync(ForgotPasswordRequest request, CancellationToken ct);
    Task ResetPasswordAsync(ResetPasswordRequest request, CancellationToken ct);
    Task<MeDto> GetMeAsync(CancellationToken ct);
    Task<MeDto> UpdateProfileAsync(UpdateProfileRequest request, CancellationToken ct);
    Task ChangePasswordAsync(ChangePasswordRequest request, CancellationToken ct);
}

public interface IBalanceService
{
    Task<DashboardDto> GetDashboardAsync(CancellationToken ct);
}

public interface IFriendService
{
    Task<List<FriendSummaryDto>> ListAsync(CancellationToken ct);
    Task<FriendDetailDto> GetAsync(Guid friendId, CancellationToken ct);
    Task<UserDto> AddAsync(AddPersonRequest request, CancellationToken ct);
    Task RemoveAsync(Guid friendId, CancellationToken ct);
    Task<List<ExpenseDto>> SettleAllAsync(Guid friendId, CancellationToken ct);
    Task RemindAsync(Guid friendId, CancellationToken ct);
}

public interface IGroupService
{
    Task<List<GroupSummaryDto>> ListAsync(CancellationToken ct);
    Task<GroupDetailDto> GetAsync(Guid groupId, CancellationToken ct);
    Task<GroupDetailDto> CreateAsync(CreateGroupRequest request, CancellationToken ct);
    Task<GroupDetailDto> UpdateAsync(Guid groupId, UpdateGroupRequest request, CancellationToken ct);
    Task DeleteAsync(Guid groupId, CancellationToken ct);
    Task<GroupDetailDto> AddMemberAsync(Guid groupId, AddPersonRequest request, CancellationToken ct);
    Task RemoveMemberAsync(Guid groupId, Guid userId, CancellationToken ct);
    Task LeaveAsync(Guid groupId, CancellationToken ct);
    Task<string> RegenerateInviteAsync(Guid groupId, CancellationToken ct);
    Task<GroupInviteInfoDto> GetInviteAsync(string token, CancellationToken ct);
    Task<GroupDetailDto> JoinAsync(string token, CancellationToken ct);
    Task<string> ExportCsvAsync(Guid groupId, CancellationToken ct);
    Task<GroupDetailDto> ConvertCurrencyAsync(Guid groupId, ConvertCurrencyRequest request, CancellationToken ct);
}

public interface IExpenseService
{
    Task<PagedResult<ExpenseDto>> ListAsync(ExpenseQuery query, CancellationToken ct);
    Task<ExpenseDto> GetAsync(Guid expenseId, CancellationToken ct);
    Task<ExpenseDto> CreateAsync(SaveExpenseRequest request, CancellationToken ct);
    Task<ExpenseDto> UpdateAsync(Guid expenseId, SaveExpenseRequest request, CancellationToken ct);
    Task DeleteAsync(Guid expenseId, CancellationToken ct);
    Task<ExpenseDto> RestoreAsync(Guid expenseId, CancellationToken ct);
    Task<ExpenseDto> CreatePaymentAsync(PaymentRequest request, CancellationToken ct);
    Task<ExpenseDto> UpdatePaymentAsync(Guid paymentId, PaymentRequest request, CancellationToken ct);
    Task<List<ActivityDto>> GetHistoryAsync(Guid expenseId, CancellationToken ct);
    Task<List<CommentDto>> GetCommentsAsync(Guid expenseId, CancellationToken ct);
    Task<CommentDto> AddCommentAsync(Guid expenseId, AddCommentRequest request, CancellationToken ct);
    Task DeleteCommentAsync(Guid expenseId, Guid commentId, CancellationToken ct);
    Task<AttachmentDto> AddAttachmentAsync(Guid expenseId, Stream content, string fileName, string contentType, long length, CancellationToken ct);
    Task DeleteAttachmentAsync(Guid expenseId, Guid attachmentId, CancellationToken ct);
}

/// <summary>Stores receipt images. Cloudinary in production; disabled when not configured.</summary>
public interface IImageStorage
{
    bool IsEnabled { get; }
    Task<StoredImage> UploadAsync(Stream content, string fileName, string folder, CancellationToken ct);
    Task DeleteAsync(string publicId, CancellationToken ct);
    string Thumbnail(string url, int width);
}

public sealed record StoredImage(string Url, string PublicId, int Width, int Height, long Bytes);

public interface IExchangeRateService
{
    /// <summary>Rates from <paramref name="baseCurrency"/>: 1 base = rate × other.</summary>
    Task<RatesDto> GetRatesAsync(string baseCurrency, CancellationToken ct);
    Task<decimal?> ConvertAsync(decimal amount, string from, string to, CancellationToken ct);
}

public interface IStatsService
{
    Task<List<StatsDto>> GetAsync(StatsQuery query, CancellationToken ct);
}

public interface IBudgetService
{
    Task<List<BudgetDto>> ListAsync(CancellationToken ct);
    Task<BudgetDto> SaveAsync(Guid? id, SaveBudgetRequest request, CancellationToken ct);
    Task DeleteAsync(Guid id, CancellationToken ct);
}

public interface IActivityService
{
    Task<PagedResult<ActivityDto>> ListAsync(int page, int pageSize, CancellationToken ct);
    Task<int> UnreadCountAsync(CancellationToken ct);
    Task MarkAllReadAsync(CancellationToken ct);
}

public interface IRecurringExpenseProcessor
{
    Task<int> ProcessDueAsync(DateTime todayUtc, CancellationToken ct);
}
