using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Channels;
using Lib.Net.Http.WebPush;
using Lib.Net.Http.WebPush.Authentication;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using SplitMate.Application.Common;
using SplitMate.Application.Contracts;
using SplitMate.Domain;
using SplitMate.Infrastructure.Identity;
using SplitMate.Infrastructure.Persistence.Context;
using PushSubscriptionEntity = SplitMate.Domain.Entities.PushSubscription;

namespace SplitMate.Infrastructure.Services;

/// <summary>Activities waiting to be sent out by email, push and SMS. Filled after each save, drained by <see cref="NotificationWorker"/>.</summary>
internal sealed class NotificationQueue
{
    private readonly Channel<Guid> channel = Channel.CreateBounded<Guid>(
        new BoundedChannelOptions(10_000) { FullMode = BoundedChannelFullMode.DropOldest, SingleReader = true });

    public void Enqueue(Guid activityId) => channel.Writer.TryWrite(activityId);
    public IAsyncEnumerable<Guid> ReadAllAsync(CancellationToken ct) => channel.Reader.ReadAllAsync(ct);
}

/// <summary>Sends notifications in the background so API requests never wait for email, SMS or push services.</summary>
internal sealed class NotificationWorker(NotificationQueue queue, IServiceScopeFactory scopes, ILogger<NotificationWorker> logger)
    : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await foreach (var activityId in queue.ReadAllAsync(stoppingToken))
        {
            try
            {
                using var scope = scopes.CreateScope();
                await scope.ServiceProvider.GetRequiredService<NotificationDispatcher>().DispatchAsync(activityId, stoppingToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogError(ex, "Sending notifications for activity {ActivityId} failed", activityId);
            }
        }
    }
}

/// <summary>Decides who gets what on which channel, using each person's notification settings.</summary>
internal sealed class NotificationDispatcher(
    SplitMateDbContext db,
    IEmailSender email,
    ISmsSender sms,
    WebPushSender push,
    FcmSender fcm,
    IOptions<AppOptions> app,
    ILogger<NotificationDispatcher> logger)
{
    /// <summary>People who haven't signed up yet only get emails about money, never group/friend chatter.</summary>
    private const NotificationCategory PlaceholderEmail =
        NotificationCategory.ExpenseAdded | NotificationCategory.Payments | NotificationCategory.Reminders;

    public static NotificationCategory CategoryOf(ActivityType type) => type switch
    {
        ActivityType.ExpenseAdded => NotificationCategory.ExpenseAdded,
        ActivityType.ExpenseUpdated or ActivityType.ExpenseDeleted or ActivityType.ExpenseRestored => NotificationCategory.ExpenseChanged,
        ActivityType.PaymentAdded or ActivityType.PaymentUpdated or ActivityType.PaymentDeleted or ActivityType.PaymentRestored => NotificationCategory.Payments,
        ActivityType.CommentAdded => NotificationCategory.Comments,
        ActivityType.Reminder or ActivityType.BudgetAlert => NotificationCategory.Reminders,
        ActivityType.CurrencyConverted => NotificationCategory.Payments,
        _ => NotificationCategory.Groups
    };

    public async Task DispatchAsync(Guid activityId, CancellationToken ct)
    {
        var activity = await db.Activities.AsNoTracking().Include(a => a.Recipients)
            .FirstOrDefaultAsync(a => a.Id == activityId, ct);
        if (activity is null) return;

        var category = CategoryOf(activity.Type);
        // Budget alerts are about the person themselves, so they are the actor and the recipient.
        var recipients = activity.Recipients
            .Where(r => r.UserId != activity.ActorId || activity.Type == ActivityType.BudgetAlert).ToList();

        // Money events go only to the people in the expense/payment (or whose balance it changed);
        // the rest of the group still sees them in the activity feed.
        if (activity.ExpenseId is { } expenseId &&
            category is NotificationCategory.ExpenseAdded or NotificationCategory.ExpenseChanged or NotificationCategory.Payments)
        {
            var involved = await db.ExpenseShares.AsNoTracking().Where(s => s.ExpenseId == expenseId)
                .Select(s => s.UserId).ToListAsync(ct);
            recipients = recipients.Where(r => r.Impact is not null || involved.Contains(r.UserId)).ToList();
        }
        if (recipients.Count == 0) return;

        var ids = recipients.Select(r => r.UserId).Append(activity.ActorId).ToList();
        var users = await db.Users.AsNoTracking().Where(u => ids.Contains(u.Id)).ToDictionaryAsync(u => u.Id, ct);
        var actorName = users.TryGetValue(activity.ActorId, out var actor) ? actor.DisplayName : "Someone";

        var pushUserIds = push.IsEnabled || fcm.IsEnabled
            ? recipients.Select(r => r.UserId)
                .Where(id => users.TryGetValue(id, out var u) && !u.IsPlaceholder && u.PushNotifications.HasFlag(category))
                .ToList()
            : [];
        var subscriptions = pushUserIds.Count == 0
            ? []
            : await db.PushSubscriptions.AsNoTracking().Where(s => pushUserIds.Contains(s.UserId)).ToListAsync(ct);

        foreach (var recipient in recipients)
        {
            if (!users.TryGetValue(recipient.UserId, out var user)) continue;
            var message = new NotificationMessage(
                actorName, activity.Summary, Impact(recipient.Impact, recipient.Currency),
                Path(activity.Type, activity.ExpenseId, activity.GroupId, activity.ActorId, user.IsPlaceholder, user.Email),
                activity.Id.ToString("N"));

            var wantsEmail = user.EmailNotifications.HasFlag(category) && (!user.IsPlaceholder || PlaceholderEmail.HasFlag(category));
            if (wantsEmail && HasInbox(user)) await SendEmailAsync(user, message, ct);

            if (!user.IsPlaceholder && sms.IsEnabled && user.PhoneNumberConfirmed && !string.IsNullOrEmpty(user.PhoneNumber) &&
                user.SmsNotifications.HasFlag(category))
                await SendSmsAsync(user, message, ct);

            foreach (var subscription in subscriptions.Where(s => s.UserId == user.Id))
                await SendPushAsync(subscription, message, ct);
        }
    }

    /// <summary>Sends a test message to the current user on every channel they can receive. Returns the channels used.</summary>
    public async Task<List<string>> SendTestAsync(ApplicationUser user, CancellationToken ct)
    {
        var message = new NotificationMessage("Nuvoro", "test notification: notifications are working.", null, "/settings/notifications",
            Guid.NewGuid().ToString("N"));
        var used = new List<string>();
        if (HasInbox(user) && await SendEmailAsync(user, message, ct)) used.Add("email");
        if (sms.IsEnabled && user.PhoneNumberConfirmed && !string.IsNullOrEmpty(user.PhoneNumber) && await SendSmsAsync(user, message, ct))
            used.Add("SMS");
        if (push.IsEnabled || fcm.IsEnabled)
        {
            var subscriptions = await db.PushSubscriptions.AsNoTracking().Where(s => s.UserId == user.Id).ToListAsync(ct);
            var delivered = 0;
            foreach (var s in subscriptions) if (await SendPushAsync(s, message, ct)) delivered++;
            if (delivered > 0) used.Add(delivered == 1 ? "push (1 device)" : $"push ({delivered} devices)");
        }
        return used;
    }

    private async Task<bool> SendEmailAsync(ApplicationUser user, NotificationMessage m, CancellationToken ct)
    {
        try
        {
            var baseUrl = app.Value.ClientUrl.TrimEnd('/');
            var impact = m.Impact is null
                ? string.Empty
                : $"""<p style="font-size:18px;font-weight:bold;color:{(m.Impact.Owes ? "#e8590c" : "#1aa37a")};margin:12px 0">{Mapping.Html(m.Impact.Text)}</p>""";
            var footer = user.IsPlaceholder
                ? "You get this because someone added you on SplitMate. Create a free account with this email to see everything."
                : $"""You get this because of your <a href="{baseUrl}/settings/notifications" style="color:#888">notification settings</a>.""";
            await email.SendAsync(user.Email!, Truncate($"{m.Actor} {Plain(m.Summary)}", 120),
                $"""
                <p style="font-size:16px;margin:0"><b>{Mapping.Html(m.Actor)}</b> {Mapping.Html(m.Summary)}</p>
                {impact}
                <p style="margin:20px 0"><a href="{baseUrl}{m.Path}" style="background:#1aa37a;color:#fff;padding:10px 18px;border-radius:6px;text-decoration:none;font-weight:bold">View in Nuvoro</a></p>
                <p style="color:#888;font-size:12px">{footer}</p>
                """, ct);
            return true;
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Notification email to user {UserId} failed", user.Id);
            return false;
        }
    }

    private async Task<bool> SendSmsAsync(ApplicationUser user, NotificationMessage m, CancellationToken ct)
    {
        try
        {
            // Plain ASCII keeps each SMS in the cheap 160-character GSM encoding.
            var text = $"Nuvoro: {m.Actor} {Plain(m.Summary)}" + (m.Impact is null ? "" : $". {m.Impact.Text}.");
            await sms.SendAsync(user.PhoneNumber!, Truncate(text, 160), ct);
            return true;
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Notification SMS to user {UserId} failed", user.Id);
            return false;
        }
    }

    private static bool HasInbox(ApplicationUser user) => !string.IsNullOrEmpty(user.Email) && !PhoneNumbers.IsPhoneOnlyEmail(user.Email);

    private async Task<bool> SendPushAsync(PushSubscriptionEntity subscription, NotificationMessage m, CancellationToken ct)
    {
        if (FcmSender.IsFcm(subscription))
        {
            var body = m.Impact is null ? Plain(m.Summary) : $"{Plain(m.Summary)}\n{m.Impact.Text}";
            var sent = await fcm.SendAsync(subscription, m.Actor, body, m.Path, m.Tag, ct);
            if (sent == PushResult.Gone) await db.PushSubscriptions.Where(s => s.Id == subscription.Id).ExecuteDeleteAsync(ct);
            return sent == PushResult.Delivered;
        }
        if (!push.IsEnabled) return false;

        // Payload format understood by Angular's service worker (ngsw): shows the notification and opens the URL on click.
        var payload = JsonSerializer.Serialize(new
        {
            notification = new
            {
                title = m.Actor,
                body = m.Impact is null ? m.Summary : $"{m.Summary}\n{m.Impact.Text}",
                icon = "icons/icon-192x192.png",
                badge = "icons/icon-96x96.png",
                tag = m.Tag,
                data = new { onActionClick = new { @default = new { operation = "navigateLastFocusedOrOpen", url = m.Path } } }
            }
        });

        var result = await push.SendAsync(subscription, payload, ct);
        if (result == PushResult.Gone)
        {
            // The browser unsubscribed or the app was uninstalled.
            await db.PushSubscriptions.Where(s => s.Id == subscription.Id).ExecuteDeleteAsync(ct);
        }
        return result == PushResult.Delivered;
    }

    private static NotificationImpact? Impact(decimal? impact, string? currency) => impact switch
    {
        null or 0 => null,
        < 0 => new NotificationImpact($"You owe {currency} {Math.Abs(impact.Value):N2}", true),
        _ => new NotificationImpact($"You get back {currency} {impact.Value:N2}", false)
    };

    private static string Path(ActivityType type, Guid? expenseId, Guid? groupId, Guid actorId, bool placeholder, string? email)
    {
        if (placeholder) return $"/register?email={Uri.EscapeDataString(email ?? string.Empty)}";
        if (expenseId is { } e) return $"/expenses/{e}";
        if (groupId is { } g && type != ActivityType.GroupDeleted) return $"/groups/{g}";
        if (type is ActivityType.Reminder or ActivityType.FriendAdded) return $"/friends/{actorId}";
        return "/tabs/activity";
    }

    private static string Plain(string text) => text.Replace('“', '"').Replace('”', '"').Replace('→', '>').Replace("’", "'");

    private static string Truncate(string text, int max) => text.Length <= max ? text : text[..(max - 3)] + "...";

    private sealed record NotificationImpact(string Text, bool Owes);

    private sealed record NotificationMessage(string Actor, string Summary, NotificationImpact? Impact, string Path, string Tag);
}

internal enum PushResult { Delivered, Gone, Failed }

/// <summary>Web Push with VAPID (free; works in Chrome, Edge, Firefox, Safari incl. iOS 16.4+ home-screen apps).</summary>
internal sealed class WebPushSender
{
    private readonly PushServiceClient? client;
    private readonly ILogger<WebPushSender> logger;

    public WebPushSender(
        HttpClient http, IOptions<PushOptions> options, IOptions<AppOptions> app, IOptions<EmailOptions> emailOptions,
        ILogger<WebPushSender> logger)
    {
        this.logger = logger;
        var o = options.Value;
        if (!o.IsConfigured) return;

        // Push services want a contact: a mailto: or https: URI. Default to the site (if https) or the sender address.
        static bool Valid(string? s) => s is not null &&
            (s.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase) || s.StartsWith("https:", StringComparison.OrdinalIgnoreCase));
        var subject = new[] { o.Subject, app.Value.ClientUrl }.FirstOrDefault(Valid) ?? $"mailto:{emailOptions.Value.FromEmail}";
        try
        {
            client = new PushServiceClient(http)
            {
                DefaultAuthentication = new VapidAuthentication(o.PublicKey, o.PrivateKey) { Subject = subject },
                DefaultTimeToLive = (int)TimeSpan.FromDays(1).TotalSeconds
            };
        }
        catch (Exception ex)
        {
            // Bad keys must not take the API down; push is simply off.
            logger.LogError(ex, "Push notifications are disabled: the VAPID keys or subject are invalid");
            client = null;
        }
    }

    public bool IsEnabled => client is not null;

    public async Task<PushResult> SendAsync(PushSubscriptionEntity subscription, string payload, CancellationToken ct)
    {
        if (client is null) return PushResult.Failed;
        var target = new Lib.Net.Http.WebPush.PushSubscription { Endpoint = subscription.Endpoint };
        target.SetKey(PushEncryptionKeyName.P256DH, subscription.P256dh);
        target.SetKey(PushEncryptionKeyName.Auth, subscription.Auth);
        try
        {
            await client.RequestPushMessageDeliveryAsync(target, new PushMessage(payload) { Urgency = PushMessageUrgency.Normal }, ct);
            return PushResult.Delivered;
        }
        catch (PushServiceClientException ex) when (ex.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Gone)
        {
            return PushResult.Gone;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Push to {Host} failed", SafeHost(subscription.Endpoint));
            return PushResult.Failed;
        }
    }

    private static string SafeHost(string endpoint) => Uri.TryCreate(endpoint, UriKind.Absolute, out var uri) ? uri.Host : "?";

    /// <summary>Creates a VAPID key pair (P-256): public key as an uncompressed point, both base64url.</summary>
    public static (string PublicKey, string PrivateKey) GenerateKeys()
    {
        using var ecdsa = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var p = ecdsa.ExportParameters(includePrivateParameters: true);
        var publicKey = new byte[65];
        publicKey[0] = 0x04;
        p.Q.X!.CopyTo(publicKey, 1);
        p.Q.Y!.CopyTo(publicKey, 33);
        return (Base64Url(publicKey), Base64Url(p.D!));
    }

    private static string Base64Url(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}

/// <summary>SMS via Twilio's REST API, or written to the log when <c>Sms:Provider</c> is <c>log</c>.</summary>
internal sealed class SmsSender(HttpClient http, IOptions<SmsOptions> options, ILogger<SmsSender> logger) : ISmsSender
{
    private readonly SmsOptions settings = options.Value;
    private bool IsTwilio => string.Equals(settings.Provider, "twilio", StringComparison.OrdinalIgnoreCase) &&
                             !string.IsNullOrWhiteSpace(settings.AccountSid) && !string.IsNullOrWhiteSpace(settings.AuthToken) &&
                             (!string.IsNullOrWhiteSpace(settings.From) || !string.IsNullOrWhiteSpace(settings.MessagingServiceSid));
    private bool IsLog => string.Equals(settings.Provider, "log", StringComparison.OrdinalIgnoreCase);

    public bool IsEnabled => IsTwilio || IsLog;

    public async Task SendAsync(string toE164, string message, CancellationToken ct = default)
    {
        if (IsLog || !IsTwilio)
        {
            logger.LogInformation("SMS ({Provider}) to {To}: {Message}", IsLog ? "log" : "disabled", Mask(toE164), message);
            return;
        }

        var form = new Dictionary<string, string> { ["To"] = toE164, ["Body"] = message };
        if (!string.IsNullOrWhiteSpace(settings.MessagingServiceSid)) form["MessagingServiceSid"] = settings.MessagingServiceSid!;
        else form["From"] = settings.From!;

        using var request = new HttpRequestMessage(HttpMethod.Post,
            $"https://api.twilio.com/2010-04-01/Accounts/{Uri.EscapeDataString(settings.AccountSid!)}/Messages.json")
        {
            Content = new FormUrlEncodedContent(form)
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Basic",
            Convert.ToBase64String(Encoding.ASCII.GetBytes($"{settings.AccountSid}:{settings.AuthToken}")));

        using var response = await http.SendAsync(request, ct);
        if (!response.IsSuccessStatusCode)
        {
            var body = await response.Content.ReadAsStringAsync(ct);
            throw new InvalidOperationException($"Twilio returned {(int)response.StatusCode}: {body[..Math.Min(body.Length, 300)]}");
        }
    }

    /// <summary>Phone numbers are personal data: only the last digits go to the log.</summary>
    public static string Mask(string phone) => phone.Length <= 4 ? "****" : new string('*', phone.Length - 4) + phone[^4..];
}

internal sealed partial class NotificationSettingsService(
    SplitMateDbContext db,
    UserManager<ApplicationUser> userManager,
    ICurrentUser currentUser,
    IEmailSender email,
    ISmsSender sms,
    IOtpSender otp,
    WebPushSender push,
    FcmSender fcm,
    IOptions<PushOptions> pushOptions,
    NotificationDispatcher dispatcher) : INotificationSettingsService
{
    private static readonly NotificationCategory[] Categories =
    [
        NotificationCategory.ExpenseAdded, NotificationCategory.ExpenseChanged, NotificationCategory.Payments,
        NotificationCategory.Comments, NotificationCategory.Groups, NotificationCategory.Reminders
    ];


    public async Task<NotificationSettingsDto> GetAsync(CancellationToken ct) => await ToDtoAsync(await MeAsync(), ct);

    public async Task<NotificationSettingsDto> UpdateAsync(UpdateNotificationSettingsRequest request, CancellationToken ct)
    {
        var user = await MeAsync();
        if (request.Email is not null) user.EmailNotifications = Combine(request.Email);
        if (request.Push is not null) user.PushNotifications = Combine(request.Push);
        if (request.Sms is not null) user.SmsNotifications = Combine(request.Sms);
        await SaveAsync(user);
        return await ToDtoAsync(user, ct);
    }

    public async Task StartPhoneVerificationAsync(PhoneNumberRequest request, CancellationToken ct)
    {
        if (!otp.IsEnabled) throw new ValidationException("Phone codes aren't set up on this server yet.");
        var phone = PhoneNumbers.Normalize(request.PhoneNumber);
        var user = await MeAsync();
        await EnsurePhoneIsFreeAsync(phone, user.Id, ct);
        var code = await userManager.GenerateChangePhoneNumberTokenAsync(user, phone);
        await otp.SendCodeAsync(phone, code, ct);
    }

    public async Task<NotificationSettingsDto> VerifyPhoneAsync(VerifyPhoneRequest request, CancellationToken ct)
    {
        var phone = PhoneNumbers.Normalize(request.PhoneNumber);
        var user = await MeAsync();
        await EnsurePhoneIsFreeAsync(phone, user.Id, ct);
        var result = await userManager.ChangePhoneNumberAsync(user, phone, (request.Code ?? string.Empty).Trim());
        if (!result.Succeeded) throw new ValidationException("That code is wrong or has expired. Send a new one and try again.");
        return await ToDtoAsync(user, ct);
    }

    public async Task<NotificationSettingsDto> RemovePhoneAsync(CancellationToken ct)
    {
        var user = await MeAsync();
        user.PhoneNumber = null;
        user.PhoneNumberConfirmed = false;
        await SaveAsync(user);
        return await ToDtoAsync(user, ct);
    }

    public async Task SubscribePushAsync(PushSubscriptionRequest request, string? userAgent, CancellationToken ct)
    {
        if (!push.IsEnabled) throw new ValidationException("Push notifications aren't set up on this server yet.");
        if (!Uri.TryCreate(request.Endpoint, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps || request.Endpoint.Length > 2000)
            throw new ValidationException("Invalid push subscription.");
        if (string.IsNullOrWhiteSpace(request.P256dh) || string.IsNullOrWhiteSpace(request.Auth) ||
            request.P256dh.Length > 200 || request.Auth.Length > 100)
            throw new ValidationException("Invalid push subscription keys.");

        var hash = Hash(request.Endpoint);
        var existing = await db.PushSubscriptions.FirstOrDefaultAsync(s => s.EndpointHash == hash, ct);
        if (existing is null)
        {
            db.PushSubscriptions.Add(new PushSubscriptionEntity
            {
                UserId = currentUser.UserId, Endpoint = request.Endpoint, EndpointHash = hash,
                P256dh = request.P256dh, Auth = request.Auth, UserAgent = Trim(userAgent, 300)
            });
        }
        else
        {
            // Same browser, possibly a different account signed in now.
            existing.UserId = currentUser.UserId;
            existing.P256dh = request.P256dh;
            existing.Auth = request.Auth;
            existing.UserAgent = Trim(userAgent, 300);
        }
        await db.SaveChangesAsync(ct);
    }

    public async Task SubscribeAppPushAsync(AppPushTokenRequest request, string? userAgent, CancellationToken ct)
    {
        if (!fcm.IsEnabled) throw new ValidationException("App notifications aren't set up on this server yet.");
        var token = (request.Token ?? string.Empty).Trim();
        if (token.Length is < 20 or > 1000 || token.Any(char.IsWhiteSpace)) throw new ValidationException("Invalid device token.");

        var endpoint = FcmSender.EndpointPrefix + token;
        var hash = Hash(endpoint);
        var existing = await db.PushSubscriptions.FirstOrDefaultAsync(s => s.EndpointHash == hash, ct);
        if (existing is null)
        {
            db.PushSubscriptions.Add(new PushSubscriptionEntity
            {
                UserId = currentUser.UserId, Endpoint = endpoint, EndpointHash = hash, P256dh = string.Empty, Auth = string.Empty,
                UserAgent = Trim($"{request.Platform} app; {userAgent}", 300)
            });
        }
        else
        {
            // Same phone, possibly a different account signed in now.
            existing.UserId = currentUser.UserId;
        }
        await db.SaveChangesAsync(ct);
    }

    public async Task UnsubscribePushAsync(string endpoint, CancellationToken ct)
    {
        var hash = Hash(endpoint ?? string.Empty);
        await db.PushSubscriptions.Where(s => s.EndpointHash == hash && s.UserId == currentUser.UserId).ExecuteDeleteAsync(ct);
    }

    public async Task<int> SendTestAsync(CancellationToken ct)
    {
        var used = await dispatcher.SendTestAsync(await MeAsync(), ct);
        if (used.Count == 0) throw new ValidationException("No notification channel is set up for you yet.");
        return used.Count;
    }

    private async Task<NotificationSettingsDto> ToDtoAsync(ApplicationUser user, CancellationToken ct)
    {
        var devices = await db.PushSubscriptions.CountAsync(s => s.UserId == user.Id, ct);
        return new NotificationSettingsDto(
            Split(user.EmailNotifications), Split(user.PushNotifications), Split(user.SmsNotifications),
            user.PhoneNumber, user.PhoneNumberConfirmed && !string.IsNullOrEmpty(user.PhoneNumber),
            email.IsEnabled, push.IsEnabled, push.IsEnabled ? pushOptions.Value.PublicKey : null, devices, sms.IsEnabled,
            otp.IsEnabled ? otp.Channel : null, fcm.IsEnabled);
    }

    private async Task<ApplicationUser> MeAsync() =>
        await userManager.FindByIdAsync(currentUser.UserId.ToString()) ?? throw new NotFoundException("Account not found.");

    private async Task SaveAsync(ApplicationUser user)
    {
        var result = await userManager.UpdateAsync(user);
        if (!result.Succeeded) throw new ValidationException(string.Join(" ", result.Errors.Select(e => e.Description)));
    }

    private static List<NotificationCategory> Split(NotificationCategory value) => Categories.Where(c => value.HasFlag(c)).ToList();

    private static NotificationCategory Combine(IEnumerable<NotificationCategory> values) =>
        values.Where(Categories.Contains).Aggregate(NotificationCategory.None, (all, c) => all | c);

    /// <summary>A number signs in to one account, so it can be verified on only one.</summary>
    private async Task EnsurePhoneIsFreeAsync(string phone, Guid userId, CancellationToken ct)
    {
        if (await userManager.Users.AnyAsync(u => u.PhoneNumber == phone && u.PhoneNumberConfirmed && u.Id != userId, ct))
            throw new ConflictException("This number is already used by another account.");
    }

    private static string Hash(string value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));

    private static string? Trim(string? value, int max) => value is null ? null : value.Length > max ? value[..max] : value;
}
