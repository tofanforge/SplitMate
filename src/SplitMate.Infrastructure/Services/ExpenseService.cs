using Microsoft.EntityFrameworkCore;
using SplitMate.Application.Common;
using SplitMate.Application.Contracts;
using SplitMate.Domain;
using SplitMate.Domain.Entities;
using SplitMate.Domain.Money;
using SplitMate.Infrastructure.Persistence.Context;

namespace SplitMate.Infrastructure.Services;

internal sealed class ExpenseService(
    SplitMateDbContext db,
    ICurrentUser currentUser,
    UserDirectory directory,
    ActivityRecorder activity) : IExpenseService
{
    private Guid Me => currentUser.UserId;

    public async Task<PagedResult<ExpenseDto>> ListAsync(ExpenseQuery query, CancellationToken ct)
    {
        var page = Math.Max(1, query.Page);
        var pageSize = Math.Clamp(query.PageSize, 1, 100);
        IQueryable<Expense> expenses = db.Expenses.AsNoTracking();

        if (query.GroupId is { } groupId)
        {
            var isMember = await db.GroupMembers.AnyAsync(m => m.GroupId == groupId && m.UserId == Me && !m.Group!.IsDeleted, ct);
            if (!isMember) throw new ForbiddenException("You are not a member of this group.");
            expenses = expenses.Where(e => e.GroupId == groupId);
        }
        else if (query.FriendId is { } friendId)
        {
            expenses = expenses.Where(e =>
                e.Shares.Any(s => s.UserId == Me) && e.Shares.Any(s => s.UserId == friendId) &&
                (e.GroupId == null || !e.Group!.IsDeleted));
        }
        else
        {
            expenses = expenses.Where(e => e.Shares.Any(s => s.UserId == Me) && (e.GroupId == null || !e.Group!.IsDeleted));
        }

        if (!query.IncludeDeleted) expenses = expenses.Where(e => !e.IsDeleted);
        if (!string.IsNullOrWhiteSpace(query.Search))
        {
            var term = query.Search.Trim();
            expenses = expenses.Where(e => e.Description.Contains(term));
        }

        var rows = await expenses
            .Include(e => e.Shares)
            .Include(e => e.Group)
            .OrderByDescending(e => e.Date).ThenByDescending(e => e.CreatedAtUtc)
            .Skip((page - 1) * pageSize)
            .Take(pageSize + 1)
            .AsSplitQuery()
            .ToListAsync(ct);

        var hasMore = rows.Count > pageSize;
        var items = await ToDtosAsync(rows.Take(pageSize).ToList(), ct);
        return new PagedResult<ExpenseDto>(items, page, pageSize, hasMore);
    }

    public async Task<ExpenseDto> GetAsync(Guid expenseId, CancellationToken ct)
    {
        var expense = await LoadAsync(expenseId, ct);
        await EnsureCanViewAsync(expense, ct);
        return (await ToDtosAsync([expense], ct))[0];
    }

    public async Task<ExpenseDto> CreateAsync(SaveExpenseRequest request, CancellationToken ct)
    {
        var expense = new Expense { CreatedById = Me, UpdatedById = Me };
        var group = await ApplyAsync(expense, request, ct);
        db.Expenses.Add(expense);

        var where = group is null ? string.Empty : $" in {Mapping.Quote(group.Name)}";
        activity.Add(ActivityType.ExpenseAdded, Me, $"added {Mapping.Quote(expense.Description)}{where}",
            await RecipientsAsync(expense, ct), expense.GroupId, expense.Id,
            impacts: Impacts(expense), currency: expense.Currency);

        await db.SaveChangesAsync(ct);
        await activity.PublishAsync(ct);
        return await GetAsync(expense.Id, ct);
    }

    public async Task<ExpenseDto> UpdateAsync(Guid expenseId, SaveExpenseRequest request, CancellationToken ct)
    {
        var expense = await LoadAsync(expenseId, ct, tracking: true);
        await EnsureCanEditAsync(expense, ct);
        if (expense.IsPayment) throw new ValidationException("Payments are edited from the payment screen.");

        var before = Impacts(expense);
        var previousRecipients = await RecipientsAsync(expense, ct);
        db.ExpenseShares.RemoveRange(expense.Shares);
        expense.Shares = [];

        var group = await ApplyAsync(expense, request, ct);
        expense.UpdatedById = Me;
        expense.UpdatedAtUtc = DateTime.UtcNow;

        var where = group is null ? string.Empty : $" in {Mapping.Quote(group.Name)}";
        activity.Add(ActivityType.ExpenseUpdated, Me, $"updated {Mapping.Quote(expense.Description)}{where}",
            previousRecipients.Union(await RecipientsAsync(expense, ct)), expense.GroupId, expense.Id,
            impacts: Diff(Impacts(expense), before), currency: expense.Currency);

        await db.SaveChangesAsync(ct);
        await activity.PublishAsync(ct);
        return await GetAsync(expense.Id, ct);
    }

    public async Task DeleteAsync(Guid expenseId, CancellationToken ct)
    {
        var expense = await LoadAsync(expenseId, ct, tracking: true);
        await EnsureCanEditAsync(expense, ct);
        if (expense.IsDeleted) return;

        expense.IsDeleted = true;
        expense.DeletedAtUtc = DateTime.UtcNow;
        expense.DeletedById = Me;
        expense.UpdatedAtUtc = DateTime.UtcNow;

        var impacts = Impacts(expense).ToDictionary(kv => kv.Key, kv => -kv.Value);
        activity.Add(
            expense.IsPayment ? ActivityType.PaymentDeleted : ActivityType.ExpenseDeleted, Me,
            $"deleted {Mapping.Quote(expense.Description)}{await WhereAsync(expense, ct)}",
            await RecipientsAsync(expense, ct), expense.GroupId, expense.Id, impacts: impacts, currency: expense.Currency);

        await db.SaveChangesAsync(ct);
        await activity.PublishAsync(ct);
    }

    public async Task<ExpenseDto> RestoreAsync(Guid expenseId, CancellationToken ct)
    {
        var expense = await LoadAsync(expenseId, ct, tracking: true);
        await EnsureCanEditAsync(expense, ct);

        if (expense.IsDeleted)
        {
            expense.IsDeleted = false;
            expense.DeletedAtUtc = null;
            expense.DeletedById = null;
            expense.UpdatedById = Me;
            expense.UpdatedAtUtc = DateTime.UtcNow;

            activity.Add(
                expense.IsPayment ? ActivityType.PaymentRestored : ActivityType.ExpenseRestored, Me,
                $"restored {Mapping.Quote(expense.Description)}{await WhereAsync(expense, ct)}",
                await RecipientsAsync(expense, ct), expense.GroupId, expense.Id,
                impacts: Impacts(expense), currency: expense.Currency);

            await db.SaveChangesAsync(ct);
            await activity.PublishAsync(ct);
        }

        return await GetAsync(expense.Id, ct);
    }

    public async Task<ExpenseDto> CreatePaymentAsync(PaymentRequest request, CancellationToken ct)
    {
        var expense = await BuildPaymentAsync(request, ct);
        db.Expenses.Add(expense);
        await AddPaymentActivityAsync(expense, ct);
        await db.SaveChangesAsync(ct);
        await activity.PublishAsync(ct);
        return await GetAsync(expense.Id, ct);
    }

    /// <summary>Builds (but does not save) a settle-up payment. Also used by "settle all" for friends.</summary>
    internal async Task<Expense> BuildPaymentAsync(PaymentRequest request, CancellationToken ct)
    {
        if (request.FromUserId == request.ToUserId) throw new ValidationException("Choose two different people.");
        var amount = Math.Round(request.Amount, 2);
        if (amount <= 0) throw new ValidationException("Enter an amount greater than zero.");
        if (amount > 100_000_000m) throw new ValidationException("That amount is too large.");

        Group? group = null;
        if (request.GroupId is { } groupId)
        {
            group = await db.Groups.Include(g => g.Members).FirstOrDefaultAsync(g => g.Id == groupId && !g.IsDeleted, ct)
                    ?? throw new NotFoundException("Group not found.");
            var active = group.Members.Where(m => m.IsActive).Select(m => m.UserId).ToHashSet();
            var everyone = group.Members.Select(m => m.UserId).ToHashSet();
            if (!active.Contains(Me)) throw new ForbiddenException("You are not a member of this group.");
            if (!everyone.Contains(request.FromUserId) || !everyone.Contains(request.ToUserId))
                throw new ValidationException("Both people must be members of the group.");
        }
        else
        {
            if (request.FromUserId != Me && request.ToUserId != Me)
                throw new ValidationException("You can only record payments that involve you outside a group.");
            var other = request.FromUserId == Me ? request.ToUserId : request.FromUserId;
            if (!await db.Friendships.AnyAsync(f => f.UserId == Me && f.FriendId == other, ct))
                throw new ValidationException("You can only record payments with your friends.");
        }

        var expense = new Expense
        {
            GroupId = group?.Id,
            Group = group,
            Description = "Payment",
            Amount = amount,
            Currency = Currencies.Normalize(request.Currency, group?.DefaultCurrency ?? "USD"),
            Category = "general",
            Date = NormalizeDate(request.Date),
            SplitType = SplitType.Exact,
            Notes = Clean(request.Notes, 2000),
            IsPayment = true,
            CreatedById = Me,
            UpdatedById = Me
        };
        expense.Shares.Add(new ExpenseShare { ExpenseId = expense.Id, UserId = request.FromUserId, PaidShare = amount, OwedShare = 0 });
        expense.Shares.Add(new ExpenseShare { ExpenseId = expense.Id, UserId = request.ToUserId, PaidShare = 0, OwedShare = amount });
        return expense;
    }

    internal async Task AddPaymentActivityAsync(Expense payment, CancellationToken ct)
    {
        var from = payment.Shares.First(s => s.PaidShare > 0).UserId;
        var to = payment.Shares.First(s => s.OwedShare > 0).UserId;
        var users = await directory.GetUsersAsync([from, to], ct);
        var where = payment.Group is null ? string.Empty : $" in {Mapping.Quote(payment.Group.Name)}";
        var summary = from == Me
            ? $"paid {users.Get(to).Name} {payment.Currency} {payment.Amount:0.00}{where}"
            : to == Me
                ? $"recorded a payment from {users.Get(from).Name} of {payment.Currency} {payment.Amount:0.00}{where}"
                : $"recorded a payment from {users.Get(from).Name} to {users.Get(to).Name} of {payment.Currency} {payment.Amount:0.00}{where}";

        activity.Add(ActivityType.PaymentAdded, Me, summary, await RecipientsAsync(payment, ct),
            payment.GroupId, payment.Id, impacts: Impacts(payment), currency: payment.Currency);
    }

    public async Task<List<CommentDto>> GetCommentsAsync(Guid expenseId, CancellationToken ct)
    {
        var expense = await LoadAsync(expenseId, ct);
        await EnsureCanViewAsync(expense, ct);

        var comments = await db.Comments.AsNoTracking()
            .Where(c => c.ExpenseId == expenseId && !c.IsDeleted)
            .OrderBy(c => c.CreatedAtUtc)
            .ToListAsync(ct);
        var users = await directory.GetUsersAsync(comments.Select(c => c.UserId), ct);
        return comments.Select(c => new CommentDto(c.Id, c.ExpenseId, users.Get(c.UserId), c.Content, c.CreatedAtUtc)).ToList();
    }

    public async Task<CommentDto> AddCommentAsync(Guid expenseId, AddCommentRequest request, CancellationToken ct)
    {
        var expense = await LoadAsync(expenseId, ct);
        await EnsureCanViewAsync(expense, ct);
        var content = (request.Content ?? string.Empty).Trim();
        if (content.Length is 0 or > 2000) throw new ValidationException("Comments must be 1–2000 characters.");

        var comment = new Comment { ExpenseId = expenseId, UserId = Me, Content = content };
        db.Comments.Add(comment);

        var preview = content.Length > 60 ? content[..60] + "…" : content;
        activity.Add(ActivityType.CommentAdded, Me,
            $"commented on {Mapping.Quote(expense.Description)}: {preview}",
            await RecipientsAsync(expense, ct), expense.GroupId, expense.Id);

        await db.SaveChangesAsync(ct);
        await activity.PublishAsync(ct);

        var users = await directory.GetUsersAsync([Me], ct);
        return new CommentDto(comment.Id, comment.ExpenseId, users.Get(Me), comment.Content, comment.CreatedAtUtc);
    }

    public async Task DeleteCommentAsync(Guid expenseId, Guid commentId, CancellationToken ct)
    {
        var comment = await db.Comments.FirstOrDefaultAsync(c => c.Id == commentId && c.ExpenseId == expenseId && !c.IsDeleted, ct)
                      ?? throw new NotFoundException("Comment not found.");
        if (comment.UserId != Me) throw new ForbiddenException("You can only delete your own comments.");
        comment.IsDeleted = true;
        await db.SaveChangesAsync(ct);
    }

    // ---------- helpers ----------

    /// <summary>Validates a create/update request and writes it onto <paramref name="expense"/>.</summary>
    private async Task<Group?> ApplyAsync(Expense expense, SaveExpenseRequest request, CancellationToken ct)
    {
        var description = Clean(request.Description, 200)
                          ?? throw new ValidationException("Enter a description.");
        var amount = Math.Round(request.Amount, 2);
        if (amount <= 0) throw new ValidationException("Enter an amount greater than zero.");
        if (amount > 100_000_000m) throw new ValidationException("That amount is too large.");

        var payers = (request.Payers ?? []).Select(p => new SplitInput(p.UserId, p.Value)).ToList();
        var splits = (request.Splits ?? []).Select(s => new SplitInput(s.UserId, s.Value)).ToList();

        Dictionary<Guid, decimal> paid, owed;
        try
        {
            paid = SplitCalculator.ValidatePayers(amount, payers);
            owed = SplitCalculator.ComputeOwedShares(amount, request.SplitType, splits);
        }
        catch (SplitException ex)
        {
            throw new ValidationException(ex.Message);
        }

        var participants = paid.Keys.Union(owed.Keys).ToHashSet();
        if (participants.Count < 2 && !participants.Contains(Me))
            throw new ValidationException("An expense must involve at least two people, or you.");

        Group? group = null;
        if (request.GroupId is { } groupId)
        {
            group = await db.Groups.Include(g => g.Members).FirstOrDefaultAsync(g => g.Id == groupId && !g.IsDeleted, ct)
                    ?? throw new NotFoundException("Group not found.");
            var active = group.Members.Where(m => m.IsActive).Select(m => m.UserId).ToHashSet();
            if (!active.Contains(Me)) throw new ForbiddenException("You are not a member of this group.");
            if (!participants.All(active.Contains))
                throw new ValidationException("Everyone in the expense must be a member of the group.");
        }
        else
        {
            if (!participants.Contains(Me))
                throw new ValidationException("You must be involved in expenses outside a group.");
            var friendIds = await db.Friendships.Where(f => f.UserId == Me).Select(f => f.FriendId).ToListAsync(ct);
            if (!participants.Where(p => p != Me).All(friendIds.Contains))
                throw new ValidationException("You can only split with your friends. Add them as a friend first.");
        }

        expense.GroupId = group?.Id;
        expense.Group = group;
        expense.Description = description;
        expense.Amount = amount;
        expense.Currency = Currencies.Normalize(request.Currency, group?.DefaultCurrency ?? "USD");
        expense.Category = Categories.Normalize(request.Category);
        expense.Date = NormalizeDate(request.Date);
        expense.SplitType = request.SplitType;
        expense.Notes = Clean(request.Notes, 2000);
        expense.Repeat = request.Repeat;
        expense.NextRepeatDate = request.Repeat == RepeatInterval.None ? null : RecurringExpenseProcessor.Advance(expense.Date, request.Repeat);

        var rawValues = splits.ToDictionary(s => s.UserId, s => s.Value);
        foreach (var userId in participants)
        {
            expense.Shares.Add(new ExpenseShare
            {
                ExpenseId = expense.Id,
                UserId = userId,
                PaidShare = paid.GetValueOrDefault(userId),
                OwedShare = owed.GetValueOrDefault(userId),
                SplitValue = request.SplitType is SplitType.Equal or SplitType.Exact || !rawValues.ContainsKey(userId)
                    ? null
                    : rawValues[userId]
            });
        }

        return group;
    }

    private async Task<Expense> LoadAsync(Guid expenseId, CancellationToken ct, bool tracking = false)
    {
        var query = db.Expenses.Include(e => e.Shares).Include(e => e.Group).AsQueryable();
        if (!tracking) query = query.AsNoTracking();
        return await query.FirstOrDefaultAsync(e => e.Id == expenseId && (e.GroupId == null || !e.Group!.IsDeleted), ct)
               ?? throw new NotFoundException("Expense not found.");
    }

    private async Task EnsureCanViewAsync(Expense expense, CancellationToken ct)
    {
        if (expense.Shares.Any(s => s.UserId == Me)) return;
        if (expense.GroupId is { } groupId &&
            await db.GroupMembers.AnyAsync(m => m.GroupId == groupId && m.UserId == Me, ct)) return;
        throw new NotFoundException("Expense not found.");
    }

    private async Task EnsureCanEditAsync(Expense expense, CancellationToken ct)
    {
        if (expense.GroupId is { } groupId)
        {
            if (await db.GroupMembers.AnyAsync(m => m.GroupId == groupId && m.UserId == Me && m.IsActive, ct)) return;
        }
        else if (expense.Shares.Any(s => s.UserId == Me)) return;

        throw new ForbiddenException("You can't change this expense.");
    }

    private async Task<List<Guid>> RecipientsAsync(Expense expense, CancellationToken ct)
    {
        var ids = expense.Shares.Select(s => s.UserId).ToList();
        if (expense.GroupId is { } groupId)
            ids.AddRange(await db.GroupMembers.Where(m => m.GroupId == groupId && m.IsActive).Select(m => m.UserId).ToListAsync(ct));
        ids.Add(Me);
        return ids.Distinct().ToList();
    }

    private async Task<string> WhereAsync(Expense expense, CancellationToken ct)
    {
        if (expense.GroupId is null) return string.Empty;
        var name = expense.Group?.Name ?? await db.Groups.Where(g => g.Id == expense.GroupId).Select(g => g.Name).FirstAsync(ct);
        return $" in {Mapping.Quote(name)}";
    }

    private static Dictionary<Guid, decimal> Impacts(Expense expense) =>
        expense.Shares.GroupBy(s => s.UserId).ToDictionary(g => g.Key, g => g.Sum(s => s.PaidShare - s.OwedShare));

    private static Dictionary<Guid, decimal> Diff(Dictionary<Guid, decimal> after, Dictionary<Guid, decimal> before) =>
        after.Keys.Union(before.Keys).ToDictionary(k => k, k => after.GetValueOrDefault(k) - before.GetValueOrDefault(k));

    private static DateTime NormalizeDate(DateTime? date)
    {
        var value = date is null || date.Value == default ? DateTime.UtcNow : date.Value;
        value = value.Kind == DateTimeKind.Local ? value.ToUniversalTime() : DateTime.SpecifyKind(value, DateTimeKind.Utc);
        if (value.Year < 2000 || value > DateTime.UtcNow.AddYears(5)) throw new ValidationException("Enter a valid date.");
        return value;
    }

    private static string? Clean(string? value, int max)
    {
        var trimmed = value?.Trim();
        if (string.IsNullOrEmpty(trimmed)) return null;
        return trimmed.Length > max ? trimmed[..max] : trimmed;
    }

    private async Task<List<ExpenseDto>> ToDtosAsync(List<Expense> expenses, CancellationToken ct)
    {
        var userIds = expenses.SelectMany(e => e.Shares.Select(s => s.UserId).Append(e.CreatedById).Append(e.UpdatedById));
        var users = await directory.GetUsersAsync(userIds, ct);
        var ids = expenses.Select(e => e.Id).ToList();
        var commentCounts = await db.Comments.AsNoTracking()
            .Where(c => ids.Contains(c.ExpenseId) && !c.IsDeleted)
            .GroupBy(c => c.ExpenseId)
            .Select(g => new { g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.Key, x => x.Count, ct);

        return expenses.Select(e => new ExpenseDto(
                e.Id, e.GroupId, e.Group?.Name, e.Description, e.Amount, e.Currency, e.Category,
                DateTime.SpecifyKind(e.Date, DateTimeKind.Utc), e.SplitType, e.Notes, e.IsPayment, e.Repeat,
                users.Get(e.CreatedById), DateTime.SpecifyKind(e.CreatedAtUtc, DateTimeKind.Utc),
                users.Get(e.UpdatedById), DateTime.SpecifyKind(e.UpdatedAtUtc, DateTimeKind.Utc),
                e.IsDeleted,
                e.Shares
                    .OrderByDescending(s => s.PaidShare)
                    .ThenBy(s => users.Get(s.UserId).Name)
                    .Select(s => new ExpenseShareDto(users.Get(s.UserId), s.PaidShare, s.OwedShare, s.SplitValue))
                    .ToList(),
                e.Shares.Where(s => s.UserId == Me).Sum(s => s.PaidShare - s.OwedShare),
                commentCounts.GetValueOrDefault(e.Id)))
            .ToList();
    }
}
