using System.Text;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.Options;
using SplitMate.Application.Common;
using SplitMate.Application.Contracts;

namespace SplitMate.API.Controllers;

[ApiController]
[Route("api/auth")]
public sealed class AuthController(IAuthService auth, IOptions<GoogleAuthOptions> google, IEmailSender email, IOtpSender otp) : ControllerBase
{
    [HttpGet("config"), AllowAnonymous]
    public PublicConfigDto Config() =>
        new(string.IsNullOrWhiteSpace(google.Value.ClientId) ? null : google.Value.ClientId, email.IsEnabled,
            otp.IsEnabled, otp.IsEnabled ? otp.Channel : null);

    /// <summary>Sends a 6-digit login code by WhatsApp (or SMS). Rate limited: each code costs a message.</summary>
    [HttpPost("phone/start"), AllowAnonymous, EnableRateLimiting("auth")]
    public Task<PhoneStartResponse> StartPhone(PhoneNumberRequest request, CancellationToken ct) => auth.StartPhoneLoginAsync(request, ct);

    /// <summary>Signs in with the code, or returns a registration token when the number is new.</summary>
    [HttpPost("phone/verify"), AllowAnonymous, EnableRateLimiting("auth")]
    public Task<PhoneVerifyResponse> VerifyPhone(VerifyPhoneRequest request, CancellationToken ct) => auth.VerifyPhoneLoginAsync(request, ct);

    [HttpPost("phone/register"), AllowAnonymous, EnableRateLimiting("auth")]
    public Task<AuthResponse> RegisterPhone(PhoneRegisterRequest request, CancellationToken ct) => auth.RegisterWithPhoneAsync(request, ct);

    [HttpPost("register"), AllowAnonymous, EnableRateLimiting("auth")]
    public Task<AuthResponse> Register(RegisterRequest request, CancellationToken ct) => auth.RegisterAsync(request, ct);

    [HttpPost("login"), AllowAnonymous, EnableRateLimiting("auth")]
    public Task<AuthResponse> Login(LoginRequest request, CancellationToken ct) => auth.LoginAsync(request, ct);

    [HttpPost("google"), AllowAnonymous, EnableRateLimiting("auth")]
    public Task<AuthResponse> Google(GoogleLoginRequest request, CancellationToken ct) => auth.GoogleLoginAsync(request, ct);

    [HttpPost("refresh"), AllowAnonymous]
    public Task<AuthResponse> Refresh(RefreshRequest request, CancellationToken ct) => auth.RefreshAsync(request, ct);

    [HttpPost("logout"), AllowAnonymous]
    public async Task<IActionResult> Logout(RefreshRequest request, CancellationToken ct)
    {
        await auth.LogoutAsync(request, ct);
        return NoContent();
    }

    [HttpPost("forgot-password"), AllowAnonymous, EnableRateLimiting("auth")]
    public async Task<IActionResult> ForgotPassword(ForgotPasswordRequest request, CancellationToken ct)
    {
        await auth.ForgotPasswordAsync(request, ct);
        return NoContent();
    }

    [HttpPost("reset-password"), AllowAnonymous, EnableRateLimiting("auth")]
    public async Task<IActionResult> ResetPassword(ResetPasswordRequest request, CancellationToken ct)
    {
        await auth.ResetPasswordAsync(request, ct);
        return NoContent();
    }

    [HttpGet("me"), Authorize]
    public Task<MeDto> Me(CancellationToken ct) => auth.GetMeAsync(ct);

    [HttpPut("me"), Authorize]
    public Task<MeDto> UpdateMe(UpdateProfileRequest request, CancellationToken ct) => auth.UpdateProfileAsync(request, ct);

    [HttpPost("me/password"), Authorize]
    public async Task<IActionResult> ChangePassword(ChangePasswordRequest request, CancellationToken ct)
    {
        await auth.ChangePasswordAsync(request, ct);
        return NoContent();
    }
}

[ApiController, Authorize]
[Route("api")]
public sealed class DashboardController(IBalanceService balances, IActivityService activity) : ControllerBase
{
    [HttpGet("dashboard")]
    public Task<DashboardDto> Get(CancellationToken ct) => balances.GetDashboardAsync(ct);

    [HttpGet("activity")]
    public Task<PagedResult<ActivityDto>> Activity([FromQuery] int page = 1, [FromQuery] int pageSize = 30, CancellationToken ct = default) =>
        activity.ListAsync(page, pageSize, ct);

    [HttpGet("activity/unread-count")]
    public Task<int> Unread(CancellationToken ct) => activity.UnreadCountAsync(ct);

    [HttpPost("activity/mark-read")]
    public async Task<IActionResult> MarkRead(CancellationToken ct)
    {
        await activity.MarkAllReadAsync(ct);
        return NoContent();
    }

    [HttpGet("meta"), AllowAnonymous]
    public object Meta() => new { currencies = Currencies.Supported, categories = Categories.Supported };
}

[ApiController, Authorize]
[Route("api/friends")]
public sealed class FriendsController(IFriendService friends) : ControllerBase
{
    [HttpGet]
    public Task<List<FriendSummaryDto>> List(CancellationToken ct) => friends.ListAsync(ct);

    [HttpGet("{friendId:guid}")]
    public Task<FriendDetailDto> Get(Guid friendId, CancellationToken ct) => friends.GetAsync(friendId, ct);

    [HttpPost]
    public Task<UserDto> Add(AddPersonRequest request, CancellationToken ct) => friends.AddAsync(request, ct);

    [HttpDelete("{friendId:guid}")]
    public async Task<IActionResult> Remove(Guid friendId, CancellationToken ct)
    {
        await friends.RemoveAsync(friendId, ct);
        return NoContent();
    }

    [HttpPost("{friendId:guid}/settle-all")]
    public Task<List<ExpenseDto>> SettleAll(Guid friendId, CancellationToken ct) => friends.SettleAllAsync(friendId, ct);

    [HttpPost("{friendId:guid}/remind"), EnableRateLimiting("auth")]
    public async Task<IActionResult> Remind(Guid friendId, CancellationToken ct)
    {
        await friends.RemindAsync(friendId, ct);
        return NoContent();
    }
}

[ApiController, Authorize]
[Route("api/groups")]
public sealed class GroupsController(IGroupService groups) : ControllerBase
{
    [HttpGet]
    public Task<List<GroupSummaryDto>> List(CancellationToken ct) => groups.ListAsync(ct);

    [HttpGet("{groupId:guid}")]
    public Task<GroupDetailDto> Get(Guid groupId, CancellationToken ct) => groups.GetAsync(groupId, ct);

    [HttpPost]
    public Task<GroupDetailDto> Create(CreateGroupRequest request, CancellationToken ct) => groups.CreateAsync(request, ct);

    [HttpPut("{groupId:guid}")]
    public Task<GroupDetailDto> Update(Guid groupId, UpdateGroupRequest request, CancellationToken ct) =>
        groups.UpdateAsync(groupId, request, ct);

    [HttpDelete("{groupId:guid}")]
    public async Task<IActionResult> Delete(Guid groupId, CancellationToken ct)
    {
        await groups.DeleteAsync(groupId, ct);
        return NoContent();
    }

    [HttpPost("{groupId:guid}/members")]
    public Task<GroupDetailDto> AddMember(Guid groupId, AddPersonRequest request, CancellationToken ct) =>
        groups.AddMemberAsync(groupId, request, ct);

    [HttpDelete("{groupId:guid}/members/{userId:guid}")]
    public async Task<IActionResult> RemoveMember(Guid groupId, Guid userId, CancellationToken ct)
    {
        await groups.RemoveMemberAsync(groupId, userId, ct);
        return NoContent();
    }

    [HttpPost("{groupId:guid}/leave")]
    public async Task<IActionResult> Leave(Guid groupId, CancellationToken ct)
    {
        await groups.LeaveAsync(groupId, ct);
        return NoContent();
    }

    [HttpPost("{groupId:guid}/invite/regenerate")]
    public async Task<object> RegenerateInvite(Guid groupId, CancellationToken ct) =>
        new { inviteToken = await groups.RegenerateInviteAsync(groupId, ct) };

    [HttpGet("invites/{token}")]
    public Task<GroupInviteInfoDto> GetInvite(string token, CancellationToken ct) => groups.GetInviteAsync(token, ct);

    [HttpPost("invites/{token}/join")]
    public Task<GroupDetailDto> Join(string token, CancellationToken ct) => groups.JoinAsync(token, ct);

    [HttpPost("{groupId:guid}/convert-currency")]
    public Task<GroupDetailDto> ConvertCurrency(Guid groupId, ConvertCurrencyRequest request, CancellationToken ct) =>
        groups.ConvertCurrencyAsync(groupId, request, ct);

    [HttpGet("{groupId:guid}/export")]
    public async Task<IActionResult> Export(Guid groupId, CancellationToken ct)
    {
        var csv = await groups.ExportCsvAsync(groupId, ct);
        var bytes = Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes(csv)).ToArray();
        return File(bytes, "text/csv", $"splitmate-{DateTime.UtcNow:yyyy-MM-dd}.csv");
    }
}

[ApiController, Authorize]
[Route("api/expenses")]
public sealed class ExpensesController(IExpenseService expenses) : ControllerBase
{
    [HttpGet]
    public Task<PagedResult<ExpenseDto>> List([FromQuery] Guid? groupId, [FromQuery] Guid? friendId, [FromQuery] string? search,
        [FromQuery] bool includeDeleted = false, [FromQuery] int page = 1, [FromQuery] int pageSize = 30,
        [FromQuery] string? category = null, [FromQuery] DateTime? from = null, [FromQuery] DateTime? to = null,
        [FromQuery] bool? payments = null, CancellationToken ct = default) =>
        expenses.ListAsync(new ExpenseQuery(groupId, friendId, search, includeDeleted, page, pageSize, category, from, to, payments), ct);

    /// <summary>Attaches a receipt photo (multipart field "file"). The app compresses photos before sending them.</summary>
    [HttpPost("{expenseId:guid}/attachments"), RequestSizeLimit(10 * 1024 * 1024), EnableRateLimiting("uploads")]
    public async Task<AttachmentDto> AddAttachment(Guid expenseId, IFormFile file, CancellationToken ct)
    {
        await using var stream = file.OpenReadStream();
        return await expenses.AddAttachmentAsync(expenseId, stream, file.FileName, file.ContentType, file.Length, ct);
    }

    [HttpDelete("{expenseId:guid}/attachments/{attachmentId:guid}")]
    public async Task<IActionResult> DeleteAttachment(Guid expenseId, Guid attachmentId, CancellationToken ct)
    {
        await expenses.DeleteAttachmentAsync(expenseId, attachmentId, ct);
        return NoContent();
    }

    [HttpGet("{expenseId:guid}")]
    public Task<ExpenseDto> Get(Guid expenseId, CancellationToken ct) => expenses.GetAsync(expenseId, ct);

    [HttpPost]
    public Task<ExpenseDto> Create(SaveExpenseRequest request, CancellationToken ct) => expenses.CreateAsync(request, ct);

    [HttpPut("{expenseId:guid}")]
    public Task<ExpenseDto> Update(Guid expenseId, SaveExpenseRequest request, CancellationToken ct) =>
        expenses.UpdateAsync(expenseId, request, ct);

    [HttpDelete("{expenseId:guid}")]
    public async Task<IActionResult> Delete(Guid expenseId, CancellationToken ct)
    {
        await expenses.DeleteAsync(expenseId, ct);
        return NoContent();
    }

    [HttpPost("{expenseId:guid}/restore")]
    public Task<ExpenseDto> Restore(Guid expenseId, CancellationToken ct) => expenses.RestoreAsync(expenseId, ct);

    [HttpPost("/api/payments")]
    public Task<ExpenseDto> CreatePayment(PaymentRequest request, CancellationToken ct) => expenses.CreatePaymentAsync(request, ct);

    [HttpPut("/api/payments/{paymentId:guid}")]
    public Task<ExpenseDto> UpdatePayment(Guid paymentId, PaymentRequest request, CancellationToken ct) =>
        expenses.UpdatePaymentAsync(paymentId, request, ct);

    [HttpGet("{expenseId:guid}/history")]
    public Task<List<ActivityDto>> History(Guid expenseId, CancellationToken ct) => expenses.GetHistoryAsync(expenseId, ct);

    [HttpGet("{expenseId:guid}/comments")]
    public Task<List<CommentDto>> Comments(Guid expenseId, CancellationToken ct) => expenses.GetCommentsAsync(expenseId, ct);

    [HttpPost("{expenseId:guid}/comments")]
    public Task<CommentDto> AddComment(Guid expenseId, AddCommentRequest request, CancellationToken ct) =>
        expenses.AddCommentAsync(expenseId, request, ct);

    [HttpDelete("{expenseId:guid}/comments/{commentId:guid}")]
    public async Task<IActionResult> DeleteComment(Guid expenseId, Guid commentId, CancellationToken ct)
    {
        await expenses.DeleteCommentAsync(expenseId, commentId, ct);
        return NoContent();
    }
}

[ApiController, Authorize]
[Route("api/me/notifications")]
public sealed class NotificationsController(INotificationSettingsService notifications) : ControllerBase
{
    [HttpGet]
    public Task<NotificationSettingsDto> Get(CancellationToken ct) => notifications.GetAsync(ct);

    [HttpPut]
    public Task<NotificationSettingsDto> Update(UpdateNotificationSettingsRequest request, CancellationToken ct) =>
        notifications.UpdateAsync(request, ct);

    /// <summary>Texts a 6-digit code to the number. Rate limited: each code costs an SMS.</summary>
    [HttpPost("phone"), EnableRateLimiting("auth")]
    public async Task<IActionResult> StartPhoneVerification(PhoneNumberRequest request, CancellationToken ct)
    {
        await notifications.StartPhoneVerificationAsync(request, ct);
        return Accepted();
    }

    [HttpPost("phone/verify"), EnableRateLimiting("auth")]
    public Task<NotificationSettingsDto> VerifyPhone(VerifyPhoneRequest request, CancellationToken ct) =>
        notifications.VerifyPhoneAsync(request, ct);

    [HttpDelete("phone")]
    public Task<NotificationSettingsDto> RemovePhone(CancellationToken ct) => notifications.RemovePhoneAsync(ct);

    [HttpPost("push-subscriptions")]
    public async Task<IActionResult> Subscribe(PushSubscriptionRequest request, CancellationToken ct)
    {
        await notifications.SubscribePushAsync(request, Request.Headers.UserAgent.ToString(), ct);
        return NoContent();
    }

    /// <summary>Registers the Android/iOS app's Firebase token. Remove it with push-subscriptions/remove and "fcm:" + token.</summary>
    [HttpPost("app-push-tokens")]
    public async Task<IActionResult> SubscribeApp(AppPushTokenRequest request, CancellationToken ct)
    {
        await notifications.SubscribeAppPushAsync(request, Request.Headers.UserAgent.ToString(), ct);
        return NoContent();
    }

    [HttpPost("push-subscriptions/remove")]
    public async Task<IActionResult> Unsubscribe(PushUnsubscribeRequest request, CancellationToken ct)
    {
        await notifications.UnsubscribePushAsync(request.Endpoint, ct);
        return NoContent();
    }

    [HttpPost("test"), EnableRateLimiting("auth")]
    public async Task<IActionResult> SendTest(CancellationToken ct) => Ok(new { channels = await notifications.SendTestAsync(ct) });
}

[ApiController, Authorize]
[Route("api")]
public sealed class InsightsController(IStatsService stats, IExchangeRateService rates, IBudgetService budgets, IImageStorage images)
    : ControllerBase
{
    [HttpGet("stats")]
    public Task<List<StatsDto>> Stats([FromQuery] Guid? groupId, [FromQuery] DateTime? from, [FromQuery] DateTime? to,
        [FromQuery] string? convertTo, CancellationToken ct) =>
        stats.GetAsync(new StatsQuery(groupId, from, to, convertTo), ct);

    [HttpGet("rates")]
    public Task<RatesDto> Rates([FromQuery] string @base, CancellationToken ct) => rates.GetRatesAsync(@base, ct);

    /// <summary>Which optional server features are turned on, so the app can hide what isn't available.</summary>
    [HttpGet("features")]
    public object Features() => new { receiptPhotos = images.IsEnabled };

    [HttpGet("budgets")]
    public Task<List<BudgetDto>> Budgets(CancellationToken ct) => budgets.ListAsync(ct);

    [HttpPost("budgets")]
    public Task<BudgetDto> CreateBudget(SaveBudgetRequest request, CancellationToken ct) => budgets.SaveAsync(null, request, ct);

    [HttpPut("budgets/{id:guid}")]
    public Task<BudgetDto> UpdateBudget(Guid id, SaveBudgetRequest request, CancellationToken ct) => budgets.SaveAsync(id, request, ct);

    [HttpDelete("budgets/{id:guid}")]
    public async Task<IActionResult> DeleteBudget(Guid id, CancellationToken ct)
    {
        await budgets.DeleteAsync(id, ct);
        return NoContent();
    }
}
