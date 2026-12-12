using System.Globalization;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using SplitMate.Application.Common;
using SplitMate.Application.Contracts;
using SplitMate.Domain;
using SplitMate.Domain.Entities;
using SplitMate.Infrastructure.Persistence.Context;

namespace SplitMate.Infrastructure.Services;

internal sealed class GroupService(
    SplitMateDbContext db,
    ICurrentUser currentUser,
    UserDirectory directory,
    ActivityRecorder activity,
    BalanceLoader balances,
    ExpenseService expenses,
    IExchangeRateService rates) : IGroupService
{
    private Guid Me => currentUser.UserId;

    public async Task<List<GroupSummaryDto>> ListAsync(CancellationToken ct)
    {
        var groups = await db.Groups.AsNoTracking()
            .Where(g => !g.IsDeleted && g.Members.Any(m => m.UserId == Me && m.IsActive))
            .Select(g => new
            {
                g.Id, g.Name, g.Type, g.DefaultCurrency, g.UpdatedAtUtc,
                MemberCount = g.Members.Count(m => m.IsActive)
            })
            .ToListAsync(ct);

        var debts = await balances.DebtsForUserAsync(Me, ct);
        var users = await directory.GetUsersAsync(debts.SelectMany(d => new[] { d.From, d.To }), ct);

        // Most recent expense activity per group, so active groups sort first.
        var groupIds = groups.Select(g => g.Id).ToList();
        var lastExpense = await db.Expenses.AsNoTracking()
            .Where(e => e.GroupId != null && groupIds.Contains(e.GroupId.Value))
            .GroupBy(e => e.GroupId!.Value)
            .Select(g => new { GroupId = g.Key, Last = g.Max(e => e.UpdatedAtUtc) })
            .ToDictionaryAsync(x => x.GroupId, x => x.Last, ct);

        return groups
            .Select(g =>
            {
                var mine = debts.Where(d => d.GroupId == g.Id).ToList();
                var updated = lastExpense.TryGetValue(g.Id, out var last) && last > g.UpdatedAtUtc ? last : g.UpdatedAtUtc;
                return new GroupSummaryDto(
                    g.Id, g.Name, g.Type, g.DefaultCurrency, g.MemberCount,
                    mine.Select(d => (d.Currency, d.To == Me ? d.Amount : -d.Amount)).SumByCurrency(),
                    mine.Select(d => new DebtDto(d.GroupId, d.Currency, users.Get(d.From), users.Get(d.To), d.Amount)).ToList(),
                    updated);
            })
            .OrderByDescending(g => g.UpdatedAtUtc)
            .ToList();
    }

    public async Task<GroupDetailDto> GetAsync(Guid groupId, CancellationToken ct)
    {
        var group = await LoadAsync(groupId, ct);
        EnsureMember(group, requireActive: false);
        return await ToDetailAsync(group, ct);
    }

    public async Task<GroupDetailDto> CreateAsync(CreateGroupRequest request, CancellationToken ct)
    {
        var me = await db.Users.AsNoTracking().FirstAsync(u => u.Id == Me, ct);
        var group = new Group
        {
            Name = ValidateName(request.Name),
            Type = request.Type,
            DefaultCurrency = Currencies.Normalize(request.DefaultCurrency, me.DefaultCurrency),
            SimplifyDebts = request.SimplifyDebts ?? true,
            CreatedById = Me
        };
        group.Members.Add(new GroupMember { UserId = Me, AddedById = Me });

        foreach (var person in request.Members ?? [])
        {
            if (string.IsNullOrWhiteSpace(person.Email)) continue;
            var user = await directory.FindOrInviteAsync(person.Email, person.Name, ct);
            if (group.Members.All(m => m.UserId != user.Id))
                group.Members.Add(new GroupMember { UserId = user.Id, AddedById = Me });
        }

        db.Groups.Add(group);
        await BefriendAllAsync(group.Members.Select(m => m.UserId).ToList(), ct);

        activity.Add(ActivityType.GroupCreated, Me, $"created the group {Mapping.Quote(group.Name)}",
            group.Members.Select(m => m.UserId), groupId: group.Id);

        await db.SaveChangesAsync(ct);
        await activity.PublishAsync(ct);
        return await ToDetailAsync(group, ct);
    }

    public async Task<GroupDetailDto> UpdateAsync(Guid groupId, UpdateGroupRequest request, CancellationToken ct)
    {
        var group = await LoadAsync(groupId, ct);
        EnsureMember(group);

        var changes = new List<string>();
        var name = ValidateName(request.Name);
        if (name != group.Name) changes.Add($"renamed the group {Mapping.Quote(group.Name)} to {Mapping.Quote(name)}");
        var currency = Currencies.Normalize(request.DefaultCurrency, group.DefaultCurrency);
        if (request.SimplifyDebts != group.SimplifyDebts)
            changes.Add($"turned {(request.SimplifyDebts ? "on" : "off")} simplify debts in {Mapping.Quote(name)}");
        var (splitType, splitJson) = ValidateDefaultSplit(group, request.DefaultSplitType, request.DefaultSplit);
        if (splitType != group.DefaultSplitType || splitJson != group.DefaultSplitJson)
            changes.Add(splitType == SplitType.Equal
                ? $"made new expenses in {Mapping.Quote(name)} split equally by default"
                : $"set a default {(splitType == SplitType.Percent ? "percentage" : "shares")} split for {Mapping.Quote(name)}");
        if (changes.Count == 0 && (request.Type != group.Type || currency != group.DefaultCurrency))
            changes.Add($"updated the settings of {Mapping.Quote(name)}");

        group.DefaultSplitType = splitType;
        group.DefaultSplitJson = splitJson;

        group.Name = name;
        group.Type = request.Type;
        group.DefaultCurrency = currency;
        group.SimplifyDebts = request.SimplifyDebts;
        group.UpdatedAtUtc = DateTime.UtcNow;

        foreach (var change in changes)
            activity.Add(ActivityType.GroupUpdated, Me, change, ActiveMemberIds(group), groupId: group.Id);

        await db.SaveChangesAsync(ct);
        await activity.PublishAsync(ct);
        return await ToDetailAsync(group, ct);
    }

    public async Task DeleteAsync(Guid groupId, CancellationToken ct)
    {
        var group = await LoadAsync(groupId, ct);
        EnsureMember(group);

        group.IsDeleted = true;
        group.DeletedAtUtc = DateTime.UtcNow;
        group.UpdatedAtUtc = DateTime.UtcNow;
        activity.Add(ActivityType.GroupDeleted, Me, $"deleted the group {Mapping.Quote(group.Name)}",
            ActiveMemberIds(group), groupId: group.Id);

        await db.SaveChangesAsync(ct);
        await activity.PublishAsync(ct);
    }

    public async Task<GroupDetailDto> AddMemberAsync(Guid groupId, AddPersonRequest request, CancellationToken ct)
    {
        var group = await LoadAsync(groupId, ct);
        EnsureMember(group);

        var user = await directory.FindOrInviteAsync(request.Email, request.Name, ct);
        await AddMemberInternalAsync(group, user.Id, user.DisplayName, ct);

        await db.SaveChangesAsync(ct);
        await activity.PublishAsync(ct);
        return await ToDetailAsync(group, ct);
    }

    public async Task RemoveMemberAsync(Guid groupId, Guid userId, CancellationToken ct)
    {
        var group = await LoadAsync(groupId, ct);
        EnsureMember(group);
        if (userId == Me)
        {
            await LeaveAsync(groupId, ct);
            return;
        }

        var member = group.Members.FirstOrDefault(m => m.UserId == userId && m.IsActive)
                     ?? throw new NotFoundException("That person is not in this group.");
        await EnsureSettledAsync(group, userId, "This person has an outstanding balance in the group. Settle up before removing them.", ct);

        member.IsActive = false;
        member.LeftAtUtc = DateTime.UtcNow;
        group.UpdatedAtUtc = DateTime.UtcNow;

        var name = (await directory.GetUsersAsync([userId], ct)).Get(userId).Name;
        activity.Add(ActivityType.MemberRemoved, Me, $"removed {name} from {Mapping.Quote(group.Name)}",
            ActiveMemberIds(group).Append(userId), groupId: group.Id, subjectUserId: userId);

        await db.SaveChangesAsync(ct);
        await activity.PublishAsync(ct);
    }

    public async Task LeaveAsync(Guid groupId, CancellationToken ct)
    {
        var group = await LoadAsync(groupId, ct);
        EnsureMember(group);
        await EnsureSettledAsync(group, Me, "You have an outstanding balance in this group. Settle up before leaving.", ct);

        var member = group.Members.First(m => m.UserId == Me);
        member.IsActive = false;
        member.LeftAtUtc = DateTime.UtcNow;
        group.UpdatedAtUtc = DateTime.UtcNow;

        activity.Add(ActivityType.MemberLeft, Me, $"left the group {Mapping.Quote(group.Name)}",
            ActiveMemberIds(group).Append(Me), groupId: group.Id);

        await db.SaveChangesAsync(ct);
        await activity.PublishAsync(ct);
    }

    public async Task<string> RegenerateInviteAsync(Guid groupId, CancellationToken ct)
    {
        var group = await LoadAsync(groupId, ct);
        EnsureMember(group);
        group.InviteToken = Group.NewInviteToken();
        await db.SaveChangesAsync(ct);
        return group.InviteToken;
    }

    public async Task<GroupInviteInfoDto> GetInviteAsync(string token, CancellationToken ct)
    {
        var group = await db.Groups.AsNoTracking().Include(g => g.Members)
                        .FirstOrDefaultAsync(g => g.InviteToken == token && !g.IsDeleted, ct)
                    ?? throw new NotFoundException("This invite link is invalid or has been reset.");
        return new GroupInviteInfoDto(group.Id, group.Name, group.Type,
            group.Members.Count(m => m.IsActive), group.Members.Any(m => m.UserId == Me && m.IsActive));
    }

    public async Task<GroupDetailDto> JoinAsync(string token, CancellationToken ct)
    {
        var group = await db.Groups.Include(g => g.Members)
                        .FirstOrDefaultAsync(g => g.InviteToken == token && !g.IsDeleted, ct)
                    ?? throw new NotFoundException("This invite link is invalid or has been reset.");

        if (!group.Members.Any(m => m.UserId == Me && m.IsActive))
        {
            var me = await db.Users.AsNoTracking().FirstAsync(u => u.Id == Me, ct);
            await AddMemberInternalAsync(group, Me, me.DisplayName, ct, joinedViaLink: true);
            await db.SaveChangesAsync(ct);
            await activity.PublishAsync(ct);
        }

        return await ToDetailAsync(group, ct);
    }

    public async Task<string> ExportCsvAsync(Guid groupId, CancellationToken ct)
    {
        var group = await LoadAsync(groupId, ct);
        EnsureMember(group, requireActive: false);

        var expenses = await db.Expenses.AsNoTracking()
            .Include(e => e.Shares)
            .Where(e => e.GroupId == groupId && !e.IsDeleted)
            .OrderBy(e => e.Date).ThenBy(e => e.CreatedAtUtc)
            .ToListAsync(ct);

        var memberIds = group.Members.Select(m => m.UserId)
            .Union(expenses.SelectMany(e => e.Shares.Select(s => s.UserId)))
            .ToList();
        var users = await directory.GetUsersAsync(memberIds, ct);
        var ordered = memberIds.OrderBy(id => users.Get(id).Name).ToList();

        var csv = new StringBuilder();
        csv.AppendLine(string.Join(",", new[] { "Date", "Description", "Category", "Cost", "Currency" }
            .Concat(ordered.Select(id => users.Get(id).Name)).Select(Escape)));

        foreach (var expense in expenses)
        {
            var row = new List<string>
            {
                expense.Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                expense.Description,
                expense.IsPayment ? "Payment" : expense.Category,
                expense.Amount.ToString("0.00", CultureInfo.InvariantCulture),
                expense.Currency
            };
            row.AddRange(ordered.Select(id =>
            {
                var share = expense.Shares.FirstOrDefault(s => s.UserId == id);
                var net = share is null ? 0 : share.PaidShare - share.OwedShare;
                return net.ToString("0.00", CultureInfo.InvariantCulture);
            }));
            csv.AppendLine(string.Join(",", row.Select(Escape)));
        }

        var (_, nets) = await balances.ForGroupAsync(group, ct);
        foreach (var currency in nets.Keys.Select(k => k.Currency).Distinct())
        {
            var row = new List<string> { DateTime.UtcNow.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), "Total balance", "", "", currency };
            row.AddRange(ordered.Select(id => nets.GetValueOrDefault((id, currency)).ToString("0.00", CultureInfo.InvariantCulture)));
            csv.AppendLine(string.Join(",", row.Select(Escape)));
        }

        return csv.ToString();

        static string Escape(string value)
        {
            // Neutralise spreadsheet formula injection and quote when needed.
            if (value.Length > 0 && "=+-@".Contains(value[0]) && !decimal.TryParse(value, NumberStyles.Number, CultureInfo.InvariantCulture, out _))
                value = "'" + value;
            return value.IndexOfAny([',', '"', '\n', '\r']) >= 0 ? $"\"{value.Replace("\"", "\"\"")}\"" : value;
        }
    }

    // ---------- helpers ----------

    private async Task AddMemberInternalAsync(Group group, Guid userId, string userName, CancellationToken ct, bool joinedViaLink = false)
    {
        var existing = group.Members.FirstOrDefault(m => m.UserId == userId);
        if (existing is { IsActive: true }) throw new ConflictException($"{userName} is already in this group.");

        if (existing is not null)
        {
            existing.IsActive = true;
            existing.LeftAtUtc = null;
            existing.JoinedAtUtc = DateTime.UtcNow;
            existing.AddedById = Me;
        }
        else
        {
            var member = new GroupMember { GroupId = group.Id, UserId = userId, AddedById = Me };
            group.Members.Add(member);
        }

        group.UpdatedAtUtc = DateTime.UtcNow;
        await BefriendAllAsync(ActiveMemberIds(group).ToList(), ct);

        var summary = joinedViaLink
            ? $"joined the group {Mapping.Quote(group.Name)}"
            : $"added {userName} to {Mapping.Quote(group.Name)}";
        activity.Add(ActivityType.MemberAdded, Me, summary, ActiveMemberIds(group), groupId: group.Id, subjectUserId: userId);
    }

    /// <summary>Group members automatically become friends with each other, as in Splitwise.</summary>
    private async Task BefriendAllAsync(List<Guid> userIds, CancellationToken ct)
    {
        for (var i = 0; i < userIds.Count; i++)
        for (var j = i + 1; j < userIds.Count; j++)
            await directory.EnsureFriendshipAsync(userIds[i], userIds[j], ct);
    }

    private async Task EnsureSettledAsync(Group group, Guid userId, string message, CancellationToken ct)
    {
        var (_, nets) = await balances.ForGroupAsync(group, ct);
        if (nets.Any(n => n.Key.UserId == userId && Math.Abs(n.Value) >= 0.01m))
            throw new ConflictException(message);
    }

    private async Task<Group> LoadAsync(Guid groupId, CancellationToken ct) =>
        await db.Groups.Include(g => g.Members).FirstOrDefaultAsync(g => g.Id == groupId && !g.IsDeleted, ct)
        ?? throw new NotFoundException("Group not found.");

    private void EnsureMember(Group group, bool requireActive = true)
    {
        var member = group.Members.FirstOrDefault(m => m.UserId == Me);
        if (member is null || (requireActive && !member.IsActive))
            throw new ForbiddenException("You are not a member of this group.");
    }

    private static IEnumerable<Guid> ActiveMemberIds(Group group) =>
        group.Members.Where(m => m.IsActive).Select(m => m.UserId);

    private static string ValidateName(string? name)
    {
        var value = (name ?? string.Empty).Trim();
        if (value.Length is 0 or > 100) throw new ValidationException("Enter a group name (up to 100 characters).");
        return value;
    }

    /// <summary>
    /// Validates a default split. Unchanged when the request leaves it out (older clients); only equal,
    /// percentage and shares make sense as a default.
    /// </summary>
    private static (SplitType Type, string? Json) ValidateDefaultSplit(Group group, SplitType? type, List<SplitInputDto>? values)
    {
        if (type is null) return (group.DefaultSplitType, group.DefaultSplitJson);
        if (type == SplitType.Equal) return (SplitType.Equal, null);
        if (type is not (SplitType.Percent or SplitType.Shares))
            throw new ValidationException("A default split can be equal, by percentage or by shares.");

        var members = group.Members.Where(m => m.IsActive).Select(m => m.UserId).ToHashSet();
        var map = (values ?? [])
            .Where(v => members.Contains(v.UserId) && v.Value > 0)
            .GroupBy(v => v.UserId)
            .ToDictionary(g => g.Key, g => Math.Round(g.Last().Value, 4));
        if (map.Count == 0) throw new ValidationException("Give at least one member a share of the default split.");
        if (map.Values.Any(v => v > 1_000_000)) throw new ValidationException("Those values are too large.");
        if (type == SplitType.Percent && Math.Abs(map.Values.Sum() - 100m) > 0.01m)
            throw new ValidationException("Default split percentages must add up to 100%.");
        return (type.Value, JsonSerializer.Serialize(map));
    }

    internal static List<SplitInputDto> ReadDefaultSplit(Group group)
    {
        if (group.DefaultSplitType == SplitType.Equal || string.IsNullOrEmpty(group.DefaultSplitJson)) return [];
        try
        {
            var map = JsonSerializer.Deserialize<Dictionary<Guid, decimal>>(group.DefaultSplitJson) ?? [];
            return map.Select(kv => new SplitInputDto(kv.Key, kv.Value)).ToList();
        }
        catch (JsonException)
        {
            return [];
        }
    }

    public async Task<GroupDetailDto> ConvertCurrencyAsync(Guid groupId, ConvertCurrencyRequest request, CancellationToken ct)
    {
        var group = await LoadAsync(groupId, ct);
        EnsureMember(group);
        var to = Currencies.Normalize(request.ToCurrency, group.DefaultCurrency);

        var (debts, _) = await balances.ForGroupAsync(group, ct);
        var foreign = debts.Where(d => d.Currency != to && d.Amount > 0).ToList();
        if (foreign.Count == 0) throw new ValidationException($"All balances in this group are already in {to}.");

        var users = await directory.GetUsersAsync(foreign.SelectMany(d => new[] { d.From, d.To }), ct);
        var lines = new List<string>();
        var now = DateTime.UtcNow;
        foreach (var debt in foreign)
        {
            var rate = await rates.ConvertAsync(1m, debt.Currency, to, ct)
                       ?? throw new ValidationException($"No exchange rate is available for {debt.Currency} → {to} right now. Try again later.");
            var converted = Math.Round(debt.Amount * rate, 2);
            if (converted <= 0) continue;
            var note = $"Currency conversion: {debt.Currency} {debt.Amount:N2} → {to} {converted:N2} at 1 {debt.Currency} = {rate:0.######} {to}";

            // Settle the old-currency debt, then record the same debt again in the new currency.
            var settle = await expenses.BuildPaymentAsync(new PaymentRequest(group.Id, debt.From, debt.To, debt.Amount, debt.Currency, now, note), ct);
            var carry = await expenses.BuildPaymentAsync(new PaymentRequest(group.Id, debt.To, debt.From, converted, to, now, note), ct);
            settle.Description = carry.Description = "Currency conversion";
            db.Expenses.AddRange(settle, carry);
            lines.Add($"{users.Get(debt.From).Name} → {users.Get(debt.To).Name}: {debt.Currency} {debt.Amount:N2} = {to} {converted:N2}");
        }

        group.UpdatedAtUtc = now;
        activity.Add(ActivityType.CurrencyConverted, Me,
            $"converted balances in {Mapping.Quote(group.Name)} to {to} ({string.Join("; ", lines)})",
            ActiveMemberIds(group), groupId: group.Id);

        await db.SaveChangesAsync(ct);
        await activity.PublishAsync(ct);
        return await ToDetailAsync(group, ct);
    }

    private async Task<GroupDetailDto> ToDetailAsync(Group group, CancellationToken ct)
    {
        var (debts, nets) = await balances.ForGroupAsync(group, ct);
        var userIds = group.Members.Select(m => m.UserId).Union(nets.Keys.Select(k => k.UserId));
        var users = await directory.GetUsersAsync(userIds, ct);

        var totals = await db.Expenses.AsNoTracking()
            .Where(e => e.GroupId == group.Id && !e.IsDeleted && !e.IsPayment)
            .GroupBy(e => e.Currency)
            .Select(g => new { Currency = g.Key, Total = g.Sum(e => e.Amount) })
            .ToListAsync(ct);

        var members = group.Members
            .Where(m => m.IsActive || nets.Any(n => n.Key.UserId == m.UserId && Math.Abs(n.Value) >= 0.01m))
            .Select(m => new GroupMemberDto(
                users.Get(m.UserId),
                m.IsActive,
                nets.Where(n => n.Key.UserId == m.UserId).Select(n => (n.Key.Currency, n.Value)).SumByCurrency()))
            .OrderByDescending(m => m.User.Id == Me)
            .ThenBy(m => m.User.Name)
            .ToList();

        return new GroupDetailDto(
            group.Id, group.Name, group.Type, group.DefaultCurrency, group.SimplifyDebts, group.InviteToken,
            group.CreatedById, group.CreatedAtUtc, members,
            debts.Select(d => new DebtDto(d.GroupId, d.Currency, users.Get(d.From), users.Get(d.To), d.Amount)).ToList(),
            totals.Select(t => new CurrencyAmount(t.Currency, t.Total)).ToList(),
            group.DefaultSplitType,
            ReadDefaultSplit(group));
    }
}
