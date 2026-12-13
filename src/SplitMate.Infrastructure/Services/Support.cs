using System.Net;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using SplitMate.Application.Common;
using SplitMate.Application.Contracts;
using SplitMate.Domain;
using SplitMate.Domain.Entities;
using SplitMate.Domain.Money;
using SplitMate.Infrastructure.Identity;
using SplitMate.Infrastructure.Persistence.Context;

namespace SplitMate.Infrastructure.Services;

internal static class Mapping
{
    public static UserDto ToDto(this ApplicationUser user) =>
        new(user.Id, user.DisplayName, PhoneNumbers.VisibleEmail(user.Email), user.IsPlaceholder, user.UpiId);

    public static readonly UserDto UnknownUser = new(Guid.Empty, "Unknown user", string.Empty, false);

    public static UserDto Get(this IReadOnlyDictionary<Guid, UserDto> users, Guid id) =>
        users.TryGetValue(id, out var user) ? user : UnknownUser with { Id = id };

    public static List<CurrencyAmount> SumByCurrency(this IEnumerable<(string Currency, decimal Amount)> items) =>
        items.GroupBy(i => i.Currency)
            .Select(g => new CurrencyAmount(g.Key, Math.Round(g.Sum(x => x.Amount), 2)))
            .Where(c => c.Amount != 0)
            .OrderByDescending(c => Math.Abs(c.Amount))
            .ToList();

    public static string Quote(string text) => $"“{text}”";

    public static string Html(string text) => WebUtility.HtmlEncode(text);
}

/// <summary>Looks up people and creates placeholder accounts for invited emails.</summary>
internal sealed class UserDirectory(
    SplitMateDbContext db,
    UserManager<ApplicationUser> userManager,
    ICurrentUser currentUser,
    IEmailSender emailSender,
    IOptions<AppOptions> appOptions,
    ILogger<UserDirectory> logger)
{
    public async Task<Dictionary<Guid, UserDto>> GetUsersAsync(IEnumerable<Guid> ids, CancellationToken ct)
    {
        var distinct = ids.Distinct().ToList();
        if (distinct.Count == 0) return [];
        var users = await db.Users.AsNoTracking().Where(u => distinct.Contains(u.Id)).ToListAsync(ct);
        return users.ToDictionary(u => u.Id, u => u.ToDto());
    }

    public async Task<ApplicationUser> FindOrInviteAsync(string email, string? name, CancellationToken ct)
    {
        email = (email ?? string.Empty).Trim();
        if (!IsValidEmail(email)) throw new ValidationException("Enter a valid email address.");

        var existing = await userManager.FindByEmailAsync(email);
        if (existing is not null) return existing;

        var inviter = await db.Users.AsNoTracking().FirstAsync(u => u.Id == currentUser.UserId, ct);
        var displayName = string.IsNullOrWhiteSpace(name) ? email.Split('@')[0] : name.Trim();
        var user = new ApplicationUser
        {
            UserName = email,
            Email = email,
            DisplayName = displayName.Length > 100 ? displayName[..100] : displayName,
            DefaultCurrency = inviter.DefaultCurrency,
            IsPlaceholder = true,
            InvitedById = inviter.Id
        };

        var result = await userManager.CreateAsync(user);
        if (!result.Succeeded)
            throw new ValidationException(string.Join(" ", result.Errors.Select(e => e.Description)));

        await SendInviteAsync(user, inviter.DisplayName, ct);
        return user;
    }

    private async Task SendInviteAsync(ApplicationUser user, string inviterName, CancellationToken ct)
    {
        try
        {
            var link = $"{appOptions.Value.ClientUrl.TrimEnd('/')}/register?email={Uri.EscapeDataString(user.Email!)}";
            await emailSender.SendAsync(
                user.Email!,
                $"{inviterName} invited you to Nuvoro",
                $"""
                <p>Hi {Mapping.Html(user.DisplayName)},</p>
                <p><b>{Mapping.Html(inviterName)}</b> added you on Nuvoro to split expenses together.</p>
                <p><a href="{link}">Create your free account</a> with this email address to see your balances.</p>
                """,
                ct);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Could not send invite email to {Email}", user.Email);
        }
    }

    /// <summary>Adds a two-way friendship if it doesn't exist yet (not saved).</summary>
    public async Task EnsureFriendshipAsync(Guid a, Guid b, CancellationToken ct)
    {
        if (a == b) return;
        var existing = await db.Friendships
            .Where(f => (f.UserId == a && f.FriendId == b) || (f.UserId == b && f.FriendId == a))
            .Select(f => f.UserId)
            .ToListAsync(ct);
        var pending = db.ChangeTracker.Entries<Friendship>()
            .Where(e => e.State == EntityState.Added)
            .Select(e => e.Entity)
            .ToList();

        if (!existing.Contains(a) && !pending.Any(f => f.UserId == a && f.FriendId == b))
            db.Friendships.Add(new Friendship { UserId = a, FriendId = b });
        if (!existing.Contains(b) && !pending.Any(f => f.UserId == b && f.FriendId == a))
            db.Friendships.Add(new Friendship { UserId = b, FriendId = a });
    }

    public static bool IsValidEmail(string email) =>
        email.Length is > 3 and <= 256 && System.Net.Mail.MailAddress.TryCreate(email, out var parsed) && parsed.Address == email;
}

/// <summary>Queues activity rows and pushes them to recipients over SignalR after they are saved.</summary>
internal sealed class ActivityRecorder(
    IRealtimeNotifier notifier, SplitMateDbContext db, NotificationQueue notifications, ILogger<ActivityRecorder> logger)
{
    private readonly List<Activity> pending = [];

    public Activity Add(
        ActivityType type,
        Guid actorId,
        string summary,
        IEnumerable<Guid> recipients,
        Guid? groupId = null,
        Guid? expenseId = null,
        Guid? subjectUserId = null,
        IReadOnlyDictionary<Guid, decimal>? impacts = null,
        string? currency = null)
    {
        var activity = new Activity
        {
            Type = type,
            ActorId = actorId,
            Summary = summary.Length > 500 ? summary[..500] : summary,
            GroupId = groupId,
            ExpenseId = expenseId,
            SubjectUserId = subjectUserId
        };

        foreach (var userId in recipients.Distinct())
        {
            decimal? impact = impacts is not null && impacts.TryGetValue(userId, out var value) && value != 0 ? value : null;
            activity.Recipients.Add(new ActivityRecipient
            {
                UserId = userId,
                Impact = impact,
                Currency = impact is null ? null : currency,
                // The person who did something doesn't need a notification about it.
                IsRead = userId == actorId
            });
        }

        db.Activities.Add(activity);
        pending.Add(activity);
        return activity;
    }

    /// <summary>Call after SaveChanges. Never throws: real-time delivery is best-effort.</summary>
    public async Task PublishAsync(CancellationToken ct)
    {
        if (pending.Count == 0) return;
        // Email / push / SMS go out in the background (NotificationWorker).
        foreach (var activity in pending) notifications.Enqueue(activity.Id);
        try
        {
            var actorIds = pending.Select(a => a.ActorId).Distinct().ToList();
            var actors = await db.Users.AsNoTracking().Where(u => actorIds.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.ToDto(), ct);

            foreach (var activity in pending)
            {
                foreach (var recipient in activity.Recipients)
                {
                    var dto = new ActivityDto(
                        activity.Id, activity.Type, actors.Get(activity.ActorId), activity.Summary,
                        activity.GroupId, activity.ExpenseId, recipient.Impact, recipient.Currency,
                        recipient.IsRead, activity.CreatedAtUtc);
                    await notifier.NotifyAsync([recipient.UserId], new RealtimeEvent("activity", activity.GroupId, activity.ExpenseId, dto), ct);
                }
            }
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Failed to publish real-time activity");
        }
        finally
        {
            pending.Clear();
        }
    }
}

/// <summary>Loads expense data from the database and runs the balance engine.</summary>
internal sealed class BalanceLoader(SplitMateDbContext db)
{
    /// <summary>All debts (simplified per group settings) that involve <paramref name="userId"/>.</summary>
    public async Task<List<Debt>> DebtsForUserAsync(Guid userId, CancellationToken ct)
    {
        var groups = await db.GroupMembers.AsNoTracking()
            .Where(m => m.UserId == userId && !m.Group!.IsDeleted)
            .Select(m => new { m.GroupId, m.Group!.SimplifyDebts })
            .ToListAsync(ct);
        var groupIds = groups.Select(g => g.GroupId).ToList();

        var groupExpenses = await Snapshots(db.Expenses.Where(e =>
            !e.IsDeleted && e.GroupId != null && groupIds.Contains(e.GroupId.Value)), ct);
        var personalExpenses = await Snapshots(db.Expenses.Where(e =>
            !e.IsDeleted && e.GroupId == null && e.Shares.Any(s => s.UserId == userId)), ct);

        var simplify = groups.ToDictionary(g => g.GroupId, g => g.SimplifyDebts);
        return BalanceEngine.ComputeDebts(groupExpenses.Concat(personalExpenses), simplify)
            .Where(d => d.From == userId || d.To == userId)
            .ToList();
    }

    public async Task<(List<Debt> Debts, Dictionary<(Guid UserId, string Currency), decimal> Nets)> ForGroupAsync(
        Group group, CancellationToken ct)
    {
        var expenses = await Snapshots(db.Expenses.Where(e => !e.IsDeleted && e.GroupId == group.Id), ct);
        var debts = BalanceEngine.ComputeDebts(expenses, new Dictionary<Guid, bool> { [group.Id] = group.SimplifyDebts });
        var nets = new Dictionary<(Guid, string), decimal>();
        foreach (var expense in expenses)
        foreach (var share in expense.Shares)
        {
            var key = (share.UserId, expense.Currency);
            nets[key] = nets.GetValueOrDefault(key) + share.Paid - share.Owed;
        }
        return (debts, nets);
    }

    private static async Task<List<ExpenseSnapshot>> Snapshots(IQueryable<Expense> query, CancellationToken ct)
    {
        var rows = await query.AsNoTracking()
            .Select(e => new
            {
                e.GroupId,
                e.Currency,
                Shares = e.Shares.Select(s => new { s.UserId, s.PaidShare, s.OwedShare }).ToList()
            })
            .ToListAsync(ct);

        return rows.Select(r => new ExpenseSnapshot(
                r.GroupId,
                r.Currency,
                r.Shares.Select(s => new ShareSnapshot(s.UserId, s.PaidShare, s.OwedShare)).ToList()))
            .ToList();
    }
}
