using System.Text.Json;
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
    ActivityRecorder activity,
    IImageStorage images,
    BudgetService budgets) : IExpenseService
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
            if (term.Length > 100) term = term[..100];
            expenses = expenses.Where(e =>
                e.Description.Contains(term) ||
                (e.Notes != null && e.Notes.Contains(term)) ||
                (e.ItemsJson != null && e.ItemsJson.Contains(term)) ||
                (e.Group != null && e.Group.Name.Contains(term)));
        }
        if (!string.IsNullOrWhiteSpace(query.Category))
        {
            var category = Categories.Normalize(query.Category);
            expenses = expenses.Where(e => e.Category == category && !e.IsPayment);
        }
        if (query.Payments is { } payments) expenses = expenses.Where(e => e.IsPayment == payments);
        if (query.From is { } from) expenses = expenses.Where(e => e.Date >= from.Date);
        if (query.To is { } to) expenses = expenses.Where(e => e.Date < to.Date.AddDays(1));

        var rows = await expenses
            .Include(e => e.Shares)
            .Include(e => e.Group)
            .Include(e => e.Attachments)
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
        await budgets.CheckAlertsAsync(expense, ct);
        await activity.PublishAsync(ct);
        return await GetAsync(expense.Id, ct);
    }

    public async Task<ExpenseDto> UpdateAsync(Guid expenseId, SaveExpenseRequest request, CancellationToken ct)
    {
        var expense = await LoadAsync(expenseId, ct, tracking: true);
        await EnsureCanEditAsync(expense, ct);
        if (expense.IsPayment) throw new ValidationException("This is a payment. Edit it as a payment instead.");
        if (expense.IsDeleted) throw new ValidationException("Restore this expense before editing it.");

        var before = Snapshot.Of(expense);
        var previousRecipients = await RecipientsAsync(expense, ct);
        db.ExpenseShares.RemoveRange(expense.Shares);
        expense.Shares = [];

        var group = await ApplyAsync(expense, request, ct);
        // The replacement shares already carry their (client-generated) ids, so EF would otherwise
        // take them for existing rows and issue UPDATEs that hit nothing.
        db.ExpenseShares.AddRange(expense.Shares);
        var changes = await DescribeChangesAsync(before, expense, ct);
        if (changes.Count > 0)
        {
            expense.UpdatedById = Me;
            expense.UpdatedAtUtc = DateTime.UtcNow;
            var where = group is null ? string.Empty : $" in {Mapping.Quote(group.Name)}";
            activity.Add(ActivityType.ExpenseUpdated, Me,
                $"updated {Mapping.Quote(before.Description)}{where}: {string.Join("; ", changes)}",
                previousRecipients.Union(await RecipientsAsync(expense, ct)), expense.GroupId, expense.Id,
                impacts: Diff(Impacts(expense), before.Impacts), currency: expense.Currency);
        }

        await db.SaveChangesAsync(ct);
        if (changes.Count > 0) await budgets.CheckAlertsAsync(expense, ct);
        await activity.PublishAsync(ct);
        return await GetAsync(expense.Id, ct);
    }

    public async Task<ExpenseDto> UpdatePaymentAsync(Guid paymentId, PaymentRequest request, CancellationToken ct)
    {
        var payment = await LoadAsync(paymentId, ct, tracking: true);
        await EnsureCanEditAsync(payment, ct);
        if (!payment.IsPayment) throw new ValidationException("This is an expense, not a payment.");
        if (payment.IsDeleted) throw new ValidationException("Restore this payment before editing it.");

        // A payment stays where it was recorded (its group, or between friends).
        var updated = await BuildPaymentAsync(request with { GroupId = payment.GroupId }, ct);

        var before = Snapshot.Of(payment);
        var previousRecipients = await RecipientsAsync(payment, ct);
        db.ExpenseShares.RemoveRange(payment.Shares);
        payment.Shares = [];
        foreach (var share in updated.Shares)
        {
            payment.Shares.Add(new ExpenseShare
            {
                ExpenseId = payment.Id, UserId = share.UserId, PaidShare = share.PaidShare, OwedShare = share.OwedShare
            });
        }
        db.ExpenseShares.AddRange(payment.Shares);
        payment.Amount = updated.Amount;
        payment.Currency = updated.Currency;
        payment.Date = updated.Date;
        payment.Notes = updated.Notes;

        var changes = await DescribeChangesAsync(before, payment, ct);
        if (changes.Count > 0)
        {
            payment.UpdatedById = Me;
            payment.UpdatedAtUtc = DateTime.UtcNow;
            activity.Add(ActivityType.PaymentUpdated, Me,
                $"updated a payment{await WhereAsync(payment, ct)}: {string.Join("; ", changes)}",
                previousRecipients.Union(await RecipientsAsync(payment, ct)), payment.GroupId, payment.Id,
                impacts: Diff(Impacts(payment), before.Impacts), currency: payment.Currency);
        }

        await db.SaveChangesAsync(ct);
        await activity.PublishAsync(ct);
        return await GetAsync(payment.Id, ct);
    }

    public async Task<List<ActivityDto>> GetHistoryAsync(Guid expenseId, CancellationToken ct)
    {
        var expense = await LoadAsync(expenseId, ct);
        await EnsureCanViewAsync(expense, ct);

        var rows = await db.Activities.AsNoTracking()
            .Where(a => a.ExpenseId == expenseId && a.Type != ActivityType.CommentAdded)
            .OrderByDescending(a => a.CreatedAtUtc)
            .Take(100)
            .ToListAsync(ct);
        var users = await directory.GetUsersAsync(rows.Select(a => a.ActorId), ct);
        return rows.Select(a => new ActivityDto(
                a.Id, a.Type, users.Get(a.ActorId), a.Summary, a.GroupId, a.ExpenseId, null, null, true,
                DateTime.SpecifyKind(a.CreatedAtUtc, DateTimeKind.Utc)))
            .ToList();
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

    // ---------- change tracking ----------

    /// <summary>What an expense looked like before an edit, to describe the edit afterwards.</summary>
    private sealed record Snapshot(
        string Description, decimal Amount, string Currency, DateTime Date, string Category, Guid? GroupId, string? GroupName,
        string? Notes, RepeatInterval Repeat, SplitType SplitType, string? ItemsJson,
        Dictionary<Guid, decimal> Paid, Dictionary<Guid, decimal> Owed, Dictionary<Guid, decimal> Impacts)
    {
        public static Snapshot Of(Expense e) => new(
            e.Description, e.Amount, e.Currency, e.Date, e.Category, e.GroupId, e.Group?.Name, e.Notes, e.Repeat, e.SplitType, e.ItemsJson,
            e.Shares.Where(s => s.PaidShare != 0).ToDictionary(s => s.UserId, s => s.PaidShare),
            e.Shares.Where(s => s.OwedShare != 0).ToDictionary(s => s.UserId, s => s.OwedShare),
            ExpenseService.Impacts(e));
    }

    /// <summary>Human-readable list of what changed, e.g. <c>amount INR 900.00 → INR 1,200.00</c>.</summary>
    private async Task<List<string>> DescribeChangesAsync(Snapshot before, Expense after, CancellationToken ct)
    {
        var afterPaid = after.Shares.Where(s => s.PaidShare != 0).ToDictionary(s => s.UserId, s => s.PaidShare);
        var afterOwed = after.Shares.Where(s => s.OwedShare != 0).ToDictionary(s => s.UserId, s => s.OwedShare);
        var users = await directory.GetUsersAsync(
            before.Paid.Keys.Concat(before.Owed.Keys).Concat(afterPaid.Keys).Concat(afterOwed.Keys), ct);
        string Names(IEnumerable<Guid> ids) => Join(ids.Select(id => users.Get(id).Name).Order().ToList());
        static string Money(string currency, decimal amount) => $"{currency} {amount:N2}";

        var changes = new List<string>();
        if (before.Description != after.Description) changes.Add($"renamed to {Mapping.Quote(after.Description)}");
        if (before.Amount != after.Amount || before.Currency != after.Currency)
            changes.Add($"amount {Money(before.Currency, before.Amount)} → {Money(after.Currency, after.Amount)}");
        if (before.Date.Date != after.Date.Date) changes.Add($"date {before.Date:d MMM yyyy} → {after.Date:d MMM yyyy}");
        if (before.GroupId != after.GroupId)
            changes.Add(after.Group is null ? "moved out of the group" : $"moved to {Mapping.Quote(after.Group.Name)}");

        if (after.IsPayment)
        {
            var (fromBefore, toBefore) = (before.Paid.Keys.FirstOrDefault(), before.Owed.Keys.FirstOrDefault());
            var (fromAfter, toAfter) = (afterPaid.Keys.FirstOrDefault(), afterOwed.Keys.FirstOrDefault());
            if (fromBefore != fromAfter || toBefore != toAfter)
                changes.Add($"now from {users.Get(fromAfter).Name} to {users.Get(toAfter).Name}");
        }
        else
        {
            if (!afterPaid.Keys.ToHashSet().SetEquals(before.Paid.Keys)) changes.Add($"paid by {Names(afterPaid.Keys)}");
            else if (before.Amount == after.Amount && !SameShares(before.Paid, afterPaid)) changes.Add("changed who paid what");

            var added = afterOwed.Keys.Except(before.Owed.Keys).ToList();
            var removed = before.Owed.Keys.Except(afterOwed.Keys).ToList();
            if (added.Count > 0) changes.Add($"added {Names(added)} to the split");
            if (removed.Count > 0) changes.Add($"removed {Names(removed)} from the split");
            if (before.SplitType != after.SplitType) changes.Add($"now split {SplitText(after.SplitType)}");
            else if (added.Count == 0 && removed.Count == 0 && before.Amount == after.Amount && !SameShares(before.Owed, afterOwed))
                changes.Add("changed who owes what");

            if (before.Category != after.Category) changes.Add($"category → {after.Category}");
            if ((before.ItemsJson ?? "") != (after.ItemsJson ?? ""))
                changes.Add(string.IsNullOrEmpty(after.ItemsJson) ? "removed the itemized list" : "changed the itemized list");
            if (before.Repeat != after.Repeat)
                changes.Add(after.Repeat == RepeatInterval.None ? "stopped repeating" : $"repeats {after.Repeat.ToString().ToLowerInvariant()}");
        }

        if ((before.Notes ?? "") != (after.Notes ?? "")) changes.Add(string.IsNullOrEmpty(after.Notes) ? "removed the note" : "changed the note");
        return changes;
    }

    private static bool SameShares(Dictionary<Guid, decimal> a, Dictionary<Guid, decimal> b) =>
        a.Count == b.Count && a.All(kv => b.TryGetValue(kv.Key, out var v) && v == kv.Value);

    private static string Join(List<string> items) => items.Count switch
    {
        0 => "nobody",
        1 => items[0],
        _ => string.Join(", ", items[..^1]) + " and " + items[^1]
    };

    private static string SplitText(SplitType type) => type switch
    {
        SplitType.Equal => "equally",
        SplitType.Exact => "by exact amounts",
        SplitType.Percent => "by percentages",
        SplitType.Shares => "by shares",
        _ => "by adjustment"
    };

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
        expense.ItemsJson = ValidateItems(request.Items, owed.Keys.ToHashSet());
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

    private static string? ValidateItems(List<ExpenseItemDto>? items, HashSet<Guid> participants)
    {
        if (items is null || items.Count == 0) return null;
        if (items.Count > 200) throw new ValidationException("An expense can have up to 200 items.");
        var clean = new List<ExpenseItemDto>();
        foreach (var item in items)
        {
            var name = Clean(item.Name, 100) ?? "Item";
            var amount = Math.Round(item.Amount, 2);
            if (Math.Abs(amount) > 100_000_000m) throw new ValidationException($"The amount for {Mapping.Quote(name)} is too large.");
            var people = (item.UserIds ?? []).Distinct().Where(participants.Contains).ToList();
            clean.Add(new ExpenseItemDto(name, amount, people));
        }
        return JsonSerializer.Serialize(clean, JsonOptions);
    }

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    internal static List<ExpenseItemDto> ReadItems(string? json)
    {
        if (string.IsNullOrEmpty(json)) return [];
        try { return JsonSerializer.Deserialize<List<ExpenseItemDto>>(json, JsonOptions) ?? []; }
        catch (JsonException) { return []; }
    }

    // ---------- attachments (receipt photos) ----------

    private const int MaxAttachments = 10;
    private static readonly string[] ImageTypes = ["image/jpeg", "image/png", "image/webp", "image/heic", "image/heif"];

    public async Task<AttachmentDto> AddAttachmentAsync(
        Guid expenseId, Stream content, string fileName, string contentType, long length, CancellationToken ct)
    {
        if (!images.IsEnabled)
            throw new ValidationException("Receipt photos aren't set up on this server yet (Cloudinary keys are missing).");
        var expense = await LoadAsync(expenseId, ct);
        await EnsureCanEditAsync(expense, ct);
        if (!ImageTypes.Contains((contentType ?? string.Empty).ToLowerInvariant()))
            throw new ValidationException("Attach a photo (JPEG, PNG, WebP or HEIC).");
        if (length <= 0) throw new ValidationException("That file is empty.");
        if (await db.ExpenseAttachments.CountAsync(a => a.ExpenseId == expenseId, ct) >= MaxAttachments)
            throw new ValidationException($"An expense can have up to {MaxAttachments} photos.");

        var stored = await images.UploadAsync(content, fileName, $"expenses/{expenseId:N}", ct);
        var attachment = new ExpenseAttachment
        {
            ExpenseId = expenseId, Url = stored.Url, PublicId = stored.PublicId, Width = stored.Width, Height = stored.Height,
            Bytes = stored.Bytes, UploadedById = Me
        };
        db.ExpenseAttachments.Add(attachment);
        activity.Add(ActivityType.ExpenseUpdated, Me,
            $"added a receipt photo to {Mapping.Quote(expense.Description)}{await WhereAsync(expense, ct)}",
            await RecipientsAsync(expense, ct), expense.GroupId, expense.Id);
        await db.SaveChangesAsync(ct);
        await activity.PublishAsync(ct);

        var users = await directory.GetUsersAsync([Me], ct);
        return ToDto(attachment, users);
    }

    public async Task DeleteAttachmentAsync(Guid expenseId, Guid attachmentId, CancellationToken ct)
    {
        var expense = await LoadAsync(expenseId, ct);
        await EnsureCanEditAsync(expense, ct);
        var attachment = await db.ExpenseAttachments.FirstOrDefaultAsync(a => a.Id == attachmentId && a.ExpenseId == expenseId, ct)
                         ?? throw new NotFoundException("Photo not found.");
        db.ExpenseAttachments.Remove(attachment);
        activity.Add(ActivityType.ExpenseUpdated, Me,
            $"removed a receipt photo from {Mapping.Quote(expense.Description)}{await WhereAsync(expense, ct)}",
            await RecipientsAsync(expense, ct), expense.GroupId, expense.Id);
        await db.SaveChangesAsync(ct);
        await activity.PublishAsync(ct);
        await images.DeleteAsync(attachment.PublicId, ct);
    }

    private AttachmentDto ToDto(ExpenseAttachment a, IReadOnlyDictionary<Guid, UserDto> users) =>
        new(a.Id, a.Url, images.Thumbnail(a.Url, 320), a.Width, a.Height, users.Get(a.UploadedById), a.CreatedAtUtc);

    private async Task<Expense> LoadAsync(Guid expenseId, CancellationToken ct, bool tracking = false)
    {
        var query = db.Expenses.Include(e => e.Shares).Include(e => e.Group).Include(e => e.Attachments).AsQueryable();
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
        var userIds = expenses.SelectMany(e => e.Shares.Select(s => s.UserId).Append(e.CreatedById).Append(e.UpdatedById)
            .Concat(e.Attachments.Select(a => a.UploadedById)));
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
                commentCounts.GetValueOrDefault(e.Id),
                ReadItems(e.ItemsJson),
                e.Attachments.OrderBy(a => a.CreatedAtUtc).Select(a => ToDto(a, users)).ToList()))
            .ToList();
    }
}
