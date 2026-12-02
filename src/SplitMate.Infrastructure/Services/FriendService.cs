using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using SplitMate.Application.Common;
using SplitMate.Application.Contracts;
using SplitMate.Domain;
using SplitMate.Domain.Money;
using SplitMate.Infrastructure.Persistence.Context;

namespace SplitMate.Infrastructure.Services;

internal sealed class FriendService(
    SplitMateDbContext db,
    ICurrentUser currentUser,
    UserDirectory directory,
    ActivityRecorder activity,
    BalanceLoader balances,
    ExpenseService expenses,
    IEmailSender emailSender,
    IOptions<AppOptions> appOptions,
    ILogger<FriendService> logger) : IFriendService
{
    private Guid Me => currentUser.UserId;

    public async Task<List<FriendSummaryDto>> ListAsync(CancellationToken ct)
    {
        var friendIds = await db.Friendships.AsNoTracking().Where(f => f.UserId == Me).Select(f => f.FriendId).ToListAsync(ct);
        var debts = await balances.DebtsForUserAsync(Me, ct);

        // Anyone we have a balance with appears, even if the friendship was removed.
        var people = friendIds.Union(debts.Select(d => d.From == Me ? d.To : d.From)).ToList();
        var users = await directory.GetUsersAsync(people, ct);
        var groupNames = await GroupNamesAsync(debts, ct);

        return people
            .Select(id => Summary(users.Get(id), debts, groupNames))
            .OrderBy(f => f.Friend.Name)
            .ToList();
    }

    public async Task<FriendDetailDto> GetAsync(Guid friendId, CancellationToken ct)
    {
        var debts = await balances.DebtsForUserAsync(Me, ct);
        var isFriend = await db.Friendships.AnyAsync(f => f.UserId == Me && f.FriendId == friendId, ct);
        if (!isFriend && !debts.Any(d => d.From == friendId || d.To == friendId))
            throw new NotFoundException("Friend not found.");

        var users = await directory.GetUsersAsync([friendId], ct);
        var groupNames = await GroupNamesAsync(debts, ct);

        var shared = await db.Groups.AsNoTracking()
            .Where(g => !g.IsDeleted &&
                        g.Members.Any(m => m.UserId == Me && m.IsActive) &&
                        g.Members.Any(m => m.UserId == friendId && m.IsActive))
            .OrderBy(g => g.Name)
            .Select(g => new SharedGroupDto(g.Id, g.Name, g.Type))
            .ToListAsync(ct);

        return new FriendDetailDto(Summary(users.Get(friendId), debts, groupNames), shared);
    }

    public async Task<UserDto> AddAsync(AddPersonRequest request, CancellationToken ct)
    {
        var user = await directory.FindOrInviteAsync(request.Email, request.Name, ct);
        if (user.Id == Me) throw new ValidationException("You can't add yourself as a friend.");
        if (await db.Friendships.AnyAsync(f => f.UserId == Me && f.FriendId == user.Id, ct))
            throw new ConflictException($"{user.DisplayName} is already your friend.");

        await directory.EnsureFriendshipAsync(Me, user.Id, ct);
        activity.Add(ActivityType.FriendAdded, Me, $"added {user.DisplayName} as a friend", [Me, user.Id], subjectUserId: user.Id);

        await db.SaveChangesAsync(ct);
        await activity.PublishAsync(ct);
        return user.ToDto();
    }

    public async Task RemoveAsync(Guid friendId, CancellationToken ct)
    {
        var debts = await balances.DebtsForUserAsync(Me, ct);
        if (debts.Any(d => d.From == friendId || d.To == friendId))
            throw new ConflictException("You have an outstanding balance with this friend. Settle up before removing them.");

        var sharedGroup = await db.Groups.AnyAsync(g => !g.IsDeleted &&
            g.Members.Any(m => m.UserId == Me && m.IsActive) && g.Members.Any(m => m.UserId == friendId && m.IsActive), ct);
        if (sharedGroup)
            throw new ConflictException("You are in a group together. Remove them from the group first.");

        var rows = await db.Friendships
            .Where(f => (f.UserId == Me && f.FriendId == friendId) || (f.UserId == friendId && f.FriendId == Me))
            .ToListAsync(ct);
        if (rows.Count == 0) throw new NotFoundException("Friend not found.");
        db.Friendships.RemoveRange(rows);

        var name = (await directory.GetUsersAsync([friendId], ct)).Get(friendId).Name;
        activity.Add(ActivityType.FriendRemoved, Me, $"removed {name} from friends", [Me], subjectUserId: friendId);

        await db.SaveChangesAsync(ct);
        await activity.PublishAsync(ct);
    }

    public async Task<List<ExpenseDto>> SettleAllAsync(Guid friendId, CancellationToken ct)
    {
        var debts = (await balances.DebtsForUserAsync(Me, ct))
            .Where(d => d.From == friendId || d.To == friendId)
            .ToList();
        if (debts.Count == 0) throw new ValidationException("You're all settled up with this friend.");

        var created = new List<Guid>();
        foreach (var debt in debts)
        {
            var payment = await expenses.BuildPaymentAsync(
                new PaymentRequest(debt.GroupId, debt.From, debt.To, debt.Amount, debt.Currency, DateTime.UtcNow, null), ct);
            db.Expenses.Add(payment);
            await expenses.AddPaymentActivityAsync(payment, ct);
            created.Add(payment.Id);
        }

        await db.SaveChangesAsync(ct);
        await activity.PublishAsync(ct);

        var result = new List<ExpenseDto>();
        foreach (var id in created) result.Add(await expenses.GetAsync(id, ct));
        return result;
    }

    public async Task RemindAsync(Guid friendId, CancellationToken ct)
    {
        var owed = (await balances.DebtsForUserAsync(Me, ct))
            .Where(d => d.From == friendId && d.To == Me)
            .Select(d => (d.Currency, d.Amount))
            .SumByCurrency();
        if (owed.Count == 0) throw new ValidationException("This friend doesn't owe you anything.");

        var users = await directory.GetUsersAsync([Me, friendId], ct);
        var me = users.Get(Me);
        var friend = users.Get(friendId);
        var amounts = string.Join(" + ", owed.Select(o => $"{o.Currency} {o.Amount:0.00}"));

        activity.Add(ActivityType.Reminder, Me, $"sent a reminder that {friend.Name} owes {amounts}", [Me, friendId], subjectUserId: friendId);
        await db.SaveChangesAsync(ct);
        await activity.PublishAsync(ct);

        if (!string.IsNullOrEmpty(friend.Email))
        {
            try
            {
                var link = appOptions.Value.ClientUrl.TrimEnd('/') + (friend.IsPlaceholder
                    ? $"/register?email={Uri.EscapeDataString(friend.Email)}"
                    : "/tabs/friends");
                await emailSender.SendAsync(friend.Email, $"Reminder from {me.Name} on SplitMate",
                    $"""
                    <p>Hi {Mapping.Html(friend.Name)},</p>
                    <p>This is a friendly reminder from <b>{Mapping.Html(me.Name)}</b> that you owe <b>{Mapping.Html(amounts)}</b>.</p>
                    <p><a href="{link}">Open SplitMate</a> to see the details or record a payment.</p>
                    """, ct);
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Failed to send reminder email");
            }
        }
    }

    private FriendSummaryDto Summary(UserDto friend, List<Debt> debts, Dictionary<Guid, string> groupNames)
    {
        var breakdown = debts
            .Where(d => d.From == friend.Id || d.To == friend.Id)
            .Select(d => new FriendBalanceItem(
                d.GroupId,
                d.GroupId is { } g ? groupNames.GetValueOrDefault(g) : null,
                d.Currency,
                d.To == Me ? d.Amount : -d.Amount))
            .OrderBy(b => b.GroupId is null ? 0 : 1).ThenBy(b => b.GroupName)
            .ToList();

        return new FriendSummaryDto(friend, breakdown.Select(b => (b.Currency, b.Amount)).SumByCurrency(), breakdown);
    }

    private async Task<Dictionary<Guid, string>> GroupNamesAsync(List<Debt> debts, CancellationToken ct)
    {
        var ids = debts.Where(d => d.GroupId != null).Select(d => d.GroupId!.Value).Distinct().ToList();
        return await db.Groups.AsNoTracking().Where(g => ids.Contains(g.Id)).ToDictionaryAsync(g => g.Id, g => g.Name, ct);
    }
}

internal sealed class BalanceService(ICurrentUser currentUser, BalanceLoader balances) : IBalanceService
{
    public async Task<DashboardDto> GetDashboardAsync(CancellationToken ct)
    {
        var me = currentUser.UserId;
        var debts = await balances.DebtsForUserAsync(me, ct);

        // Net per person per currency first, so "you owe" and "you are owed" match the friends list.
        var perFriend = debts
            .GroupBy(d => (Friend: d.From == me ? d.To : d.From, d.Currency))
            .Select(g => (g.Key.Currency, Amount: g.Sum(d => d.To == me ? d.Amount : -d.Amount)))
            .ToList();

        return new DashboardDto(
            perFriend.SumByCurrency(),
            perFriend.Where(p => p.Amount < 0).Select(p => (p.Currency, -p.Amount)).SumByCurrency(),
            perFriend.Where(p => p.Amount > 0).SumByCurrency());
    }
}

internal sealed class ActivityService(SplitMateDbContext db, ICurrentUser currentUser, UserDirectory directory) : IActivityService
{
    public async Task<PagedResult<ActivityDto>> ListAsync(int page, int pageSize, CancellationToken ct)
    {
        page = Math.Max(1, page);
        pageSize = Math.Clamp(pageSize, 1, 100);
        var me = currentUser.UserId;

        var rows = await db.ActivityRecipients.AsNoTracking()
            .Where(r => r.UserId == me)
            .OrderByDescending(r => r.Activity!.CreatedAtUtc)
            .Skip((page - 1) * pageSize)
            .Take(pageSize + 1)
            .Select(r => new { r.Activity, r.Impact, r.Currency, r.IsRead })
            .ToListAsync(ct);

        var users = await directory.GetUsersAsync(rows.Select(r => r.Activity!.ActorId), ct);
        var items = rows.Take(pageSize).Select(r => new ActivityDto(
                r.Activity!.Id, r.Activity.Type, users.Get(r.Activity.ActorId), r.Activity.Summary,
                r.Activity.GroupId, r.Activity.ExpenseId, r.Impact, r.Currency, r.IsRead,
                DateTime.SpecifyKind(r.Activity.CreatedAtUtc, DateTimeKind.Utc)))
            .ToList();

        return new PagedResult<ActivityDto>(items, page, pageSize, rows.Count > pageSize);
    }

    public Task<int> UnreadCountAsync(CancellationToken ct) =>
        db.ActivityRecipients.CountAsync(r => r.UserId == currentUser.UserId && !r.IsRead, ct);

    public Task MarkAllReadAsync(CancellationToken ct) =>
        db.ActivityRecipients
            .Where(r => r.UserId == currentUser.UserId && !r.IsRead)
            .ExecuteUpdateAsync(s => s.SetProperty(r => r.IsRead, true), ct);
}
