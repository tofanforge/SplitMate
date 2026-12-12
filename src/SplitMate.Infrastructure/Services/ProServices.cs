using System.Collections.Concurrent;
using System.Globalization;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using SplitMate.Application.Common;
using SplitMate.Application.Contracts;
using SplitMate.Domain;
using SplitMate.Domain.Entities;
using SplitMate.Infrastructure.Persistence.Context;

namespace SplitMate.Infrastructure.Services;

/// <summary>Receipt photos on Cloudinary (free tier), uploaded server-side so the API secret never leaves the server.</summary>
internal sealed class CloudinaryImageStorage(HttpClient http, IOptions<CloudinaryOptions> options, ILogger<CloudinaryImageStorage> logger)
    : IImageStorage
{
    private readonly CloudinaryOptions config = Configure(options.Value);

    private static CloudinaryOptions Configure(CloudinaryOptions o)
    {
        o.ApplyUrl();
        return o;
    }

    public bool IsEnabled => config.IsConfigured;

    public async Task<StoredImage> UploadAsync(Stream content, string fileName, string folder, CancellationToken ct)
    {
        if (!IsEnabled) throw new ValidationException("Receipt photos aren't set up on this server yet.");

        var fullFolder = $"{config.Folder.Trim('/')}/{folder.Trim('/')}";
        var timestamp = DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture);
        var signature = Sign(new SortedDictionary<string, string> { ["folder"] = fullFolder, ["timestamp"] = timestamp });

        // Read at most MaxBytes + 1 so oversized files are rejected without trusting the declared length.
        using var buffer = new MemoryStream();
        await CopyLimitedAsync(content, buffer, config.MaxBytes, ct);
        buffer.Position = 0;

        using var form = new MultipartFormDataContent
        {
            { new StreamContent(buffer), "file", string.IsNullOrWhiteSpace(fileName) ? "receipt.jpg" : Path.GetFileName(fileName) },
            { new StringContent(config.ApiKey!), "api_key" },
            { new StringContent(timestamp), "timestamp" },
            { new StringContent(fullFolder), "folder" },
            { new StringContent(signature), "signature" }
        };

        using var response = await http.PostAsync($"https://api.cloudinary.com/v1_1/{config.CloudName}/image/upload", form, ct);
        var body = await response.Content.ReadAsStringAsync(ct);
        if (!response.IsSuccessStatusCode)
        {
            logger.LogWarning("Cloudinary upload failed ({Status}): {Body}", (int)response.StatusCode, body);
            throw new ValidationException("The photo couldn't be uploaded. Try a different image.");
        }

        using var json = JsonDocument.Parse(body);
        var root = json.RootElement;
        return new StoredImage(
            root.GetProperty("secure_url").GetString()!,
            root.GetProperty("public_id").GetString()!,
            root.TryGetProperty("width", out var w) ? w.GetInt32() : 0,
            root.TryGetProperty("height", out var h) ? h.GetInt32() : 0,
            root.TryGetProperty("bytes", out var b) ? b.GetInt64() : buffer.Length);
    }

    public async Task DeleteAsync(string publicId, CancellationToken ct)
    {
        if (!IsEnabled || string.IsNullOrEmpty(publicId)) return;
        try
        {
            var timestamp = DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture);
            var signature = Sign(new SortedDictionary<string, string> { ["public_id"] = publicId, ["timestamp"] = timestamp });
            using var form = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["public_id"] = publicId, ["timestamp"] = timestamp, ["api_key"] = config.ApiKey!, ["signature"] = signature
            });
            using var response = await http.PostAsync($"https://api.cloudinary.com/v1_1/{config.CloudName}/image/destroy", form, ct);
            if (!response.IsSuccessStatusCode)
                logger.LogWarning("Cloudinary delete of {PublicId} failed ({Status})", publicId, (int)response.StatusCode);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            logger.LogWarning(ex, "Cloudinary delete of {PublicId} failed", publicId);
        }
    }

    /// <summary>A resized, auto-format version for lists, using Cloudinary's on-the-fly transformations.</summary>
    public string Thumbnail(string url, int width)
    {
        const string marker = "/image/upload/";
        var i = url.IndexOf(marker, StringComparison.Ordinal);
        return i < 0 ? url : url.Insert(i + marker.Length, $"c_limit,w_{width},h_{width},q_auto,f_auto/");
    }

    private string Sign(SortedDictionary<string, string> parameters)
    {
        var toSign = string.Join("&", parameters.Select(kv => $"{kv.Key}={kv.Value}")) + config.ApiSecret;
        return Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes(toSign))).ToLowerInvariant();
    }

    private static async Task CopyLimitedAsync(Stream source, Stream target, long max, CancellationToken ct)
    {
        var buffer = new byte[81920];
        long total = 0;
        int read;
        while ((read = await source.ReadAsync(buffer, ct)) > 0)
        {
            total += read;
            if (total > max) throw new ValidationException($"Photos can be up to {max / (1024 * 1024)} MB.");
            await target.WriteAsync(buffer.AsMemory(0, read), ct);
        }
    }
}

/// <summary>
/// Daily exchange rates from free, key-less sources: open.er-api.com (160+ currencies), falling back to
/// Frankfurter (European Central Bank). One USD table is fetched and cached; every pair is derived from it.
/// </summary>
internal sealed class ExchangeRateService(IHttpClientFactory httpFactory, ILogger<ExchangeRateService> logger) : IExchangeRateService
{
    public const string HttpClientName = "rates";
    private static readonly TimeSpan CacheFor = TimeSpan.FromHours(6);
    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static UsdTable? cache;

    private sealed record UsdTable(DateTime AsOfUtc, DateTime FetchedAtUtc, string Source, Dictionary<string, decimal> Rates);

    public async Task<RatesDto> GetRatesAsync(string baseCurrency, CancellationToken ct)
    {
        var from = Currencies.Normalize(baseCurrency);
        var table = await GetTableAsync(ct)
                    ?? throw new ValidationException("Exchange rates are unavailable right now. Try again later.");
        if (!table.Rates.TryGetValue(from, out var fromRate) || fromRate == 0)
            throw new ValidationException($"No exchange rate is available for {from}.");

        var rates = Currencies.Supported
            .Where(c => table.Rates.ContainsKey(c))
            .ToDictionary(c => c, c => Math.Round(table.Rates[c] / fromRate, 8));
        return new RatesDto(from, table.AsOfUtc, table.Source, rates);
    }

    public async Task<decimal?> ConvertAsync(decimal amount, string from, string to, CancellationToken ct)
    {
        if (from == to) return amount;
        var table = await GetTableAsync(ct);
        if (table is null || !table.Rates.TryGetValue(from, out var f) || !table.Rates.TryGetValue(to, out var t) || f == 0) return null;
        return amount * t / f;
    }

    private async Task<UsdTable?> GetTableAsync(CancellationToken ct)
    {
        var current = cache;
        if (current is not null && DateTime.UtcNow - current.FetchedAtUtc < CacheFor) return current;

        await Gate.WaitAsync(ct);
        try
        {
            current = cache;
            if (current is not null && DateTime.UtcNow - current.FetchedAtUtc < CacheFor) return current;
            var fresh = await FetchOpenErApiAsync(ct) ?? await FetchFrankfurterAsync(ct);
            if (fresh is not null) cache = fresh;
            // If both sources fail, keep serving yesterday's rates rather than nothing.
            return cache;
        }
        finally
        {
            Gate.Release();
        }
    }

    private async Task<UsdTable?> FetchOpenErApiAsync(CancellationToken ct)
    {
        try
        {
            using var doc = JsonDocument.Parse(await httpFactory.CreateClient(HttpClientName)
                .GetStringAsync("https://open.er-api.com/v6/latest/USD", ct));
            var root = doc.RootElement;
            if (root.GetProperty("result").GetString() != "success") return null;
            var rates = root.GetProperty("rates").EnumerateObject().ToDictionary(p => p.Name, p => p.Value.GetDecimal());
            var asOf = DateTimeOffset.FromUnixTimeSeconds(root.GetProperty("time_last_update_unix").GetInt64()).UtcDateTime;
            return new UsdTable(asOf, DateTime.UtcNow, "open.er-api.com", rates);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException or KeyNotFoundException or InvalidOperationException)
        {
            logger.LogWarning(ex, "open.er-api.com rates failed");
            return null;
        }
    }

    private async Task<UsdTable?> FetchFrankfurterAsync(CancellationToken ct)
    {
        try
        {
            using var doc = JsonDocument.Parse(await httpFactory.CreateClient(HttpClientName)
                .GetStringAsync("https://api.frankfurter.dev/v1/latest?base=USD", ct));
            var root = doc.RootElement;
            var rates = root.GetProperty("rates").EnumerateObject().ToDictionary(p => p.Name, p => p.Value.GetDecimal());
            rates["USD"] = 1m;
            var asOf = DateTime.SpecifyKind(DateTime.Parse(root.GetProperty("date").GetString()!, CultureInfo.InvariantCulture), DateTimeKind.Utc);
            return new UsdTable(asOf, DateTime.UtcNow, "Frankfurter (ECB)", rates);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException or KeyNotFoundException or InvalidOperationException or FormatException)
        {
            logger.LogWarning(ex, "Frankfurter rates failed");
            return null;
        }
    }
}

/// <summary>Spending insights: what the viewer spent (their share) by category, month and group.</summary>
internal sealed class StatsService(SplitMateDbContext db, ICurrentUser currentUser, IExchangeRateService rates) : IStatsService
{
    private Guid Me => currentUser.UserId;

    public async Task<List<StatsDto>> GetAsync(StatsQuery query, CancellationToken ct)
    {
        var to = (query.To ?? DateTime.UtcNow).Date.AddDays(1);
        var from = (query.From ?? new DateTime(DateTime.UtcNow.Year, DateTime.UtcNow.Month, 1).AddMonths(-11)).Date;
        if (to <= from) throw new ValidationException("The start date must be before the end date.");
        if ((to - from).TotalDays > 3700) throw new ValidationException("Choose a range of up to 10 years.");

        var expenses = db.Expenses.AsNoTracking().Where(e => !e.IsDeleted && !e.IsPayment && e.Date >= from && e.Date < to);
        if (query.GroupId is { } groupId)
        {
            if (!await db.GroupMembers.AnyAsync(m => m.GroupId == groupId && m.UserId == Me && !m.Group!.IsDeleted, ct))
                throw new ForbiddenException("You are not a member of this group.");
            expenses = expenses.Where(e => e.GroupId == groupId);
        }
        else
        {
            expenses = expenses.Where(e => e.Shares.Any(s => s.UserId == Me) && (e.GroupId == null || !e.Group!.IsDeleted));
        }

        var rows = await expenses
            .Select(e => new
            {
                e.Amount, e.Currency, e.Category, e.Date,
                GroupName = e.Group != null ? e.Group.Name : null,
                Owed = e.Shares.Where(s => s.UserId == Me).Sum(s => (decimal?)s.OwedShare) ?? 0,
                Paid = e.Shares.Where(s => s.UserId == Me).Sum(s => (decimal?)s.PaidShare) ?? 0
            })
            .ToListAsync(ct);

        string? target = string.IsNullOrWhiteSpace(query.ConvertTo) ? null : Currencies.Normalize(query.ConvertTo);
        var missing = new HashSet<string>();
        var factors = new Dictionary<string, decimal?>();
        if (target is not null)
            foreach (var currency in rows.Select(r => r.Currency).Distinct())
            {
                factors[currency] = await rates.ConvertAsync(1m, currency, target, ct);
                if (factors[currency] is null) missing.Add(currency);
            }

        var lines = rows
            .Select(r =>
            {
                var currency = target ?? r.Currency;
                var factor = target is null ? 1m : factors[r.Currency];
                return factor is null
                    ? null
                    : new { Currency = currency, r.Category, r.Date, r.GroupName, Amount = r.Amount * factor.Value, Owed = r.Owed * factor.Value, Paid = r.Paid * factor.Value };
            })
            .Where(l => l is not null)
            .Select(l => l!)
            .ToList();

        static List<StatPoint> Points<TKey>(IEnumerable<IGrouping<TKey, decimal>> groups, Func<TKey, string> key) =>
            groups.Select(g => new StatPoint(key(g.Key), Math.Round(g.Sum(), 2))).Where(p => p.Amount != 0).ToList();

        var result = lines
            .GroupBy(l => l.Currency)
            .Select(c => new StatsDto(
                c.Key,
                target is not null,
                Math.Round(c.Sum(l => l.Owed), 2),
                Math.Round(c.Sum(l => l.Paid), 2),
                Math.Round(c.Sum(l => l.Amount), 2),
                c.Count(),
                Points(c.GroupBy(l => l.Category, l => l.Owed), k => k).OrderByDescending(p => p.Amount).ToList(),
                Points(c.GroupBy(l => l.Date.ToString("yyyy-MM", CultureInfo.InvariantCulture), l => l.Owed), k => k).OrderBy(p => p.Key).ToList(),
                Points(c.GroupBy(l => l.GroupName ?? "", l => l.Owed), k => k).OrderByDescending(p => p.Amount).ToList(),
                missing.Order().ToList()))
            .OrderByDescending(s => s.MyShare)
            .ToList();

        if (result.Count == 0 && target is not null)
            result.Add(new StatsDto(target, true, 0, 0, 0, 0, [], [], [], missing.Order().ToList()));
        return result;
    }
}

/// <summary>Monthly budgets on the viewer's own share of expenses, with alerts at 80% and 100%.</summary>
internal sealed class BudgetService(
    SplitMateDbContext db, ICurrentUser currentUser, IExchangeRateService rates, ActivityRecorder activity,
    ILogger<BudgetService> logger) : IBudgetService
{
    public const string All = "all";
    private Guid Me => currentUser.UserId;

    private static DateTime MonthStart(DateTime date) => new(date.Year, date.Month, 1, 0, 0, 0, DateTimeKind.Utc);
    private static string MonthKey(DateTime date) => date.ToString("yyyy-MM", CultureInfo.InvariantCulture);

    public async Task<List<BudgetDto>> ListAsync(CancellationToken ct)
    {
        var budgets = await db.Budgets.AsNoTracking().Where(b => b.UserId == Me).OrderBy(b => b.Category).ToListAsync(ct);
        var month = MonthStart(DateTime.UtcNow);
        var result = new List<BudgetDto>();
        foreach (var budget in budgets) result.Add(await ToDtoAsync(budget, month, ct));
        return result.OrderByDescending(b => b.Category == All).ThenByDescending(b => b.Percent).ToList();
    }

    public async Task<BudgetDto> SaveAsync(Guid? id, SaveBudgetRequest request, CancellationToken ct)
    {
        var category = (request.Category ?? All).Trim().ToLowerInvariant();
        if (category != All && !Categories.Supported.Contains(category)) throw new ValidationException("Choose a valid category.");
        var currency = Currencies.Normalize(request.Currency);
        var amount = Math.Round(request.Amount, 2);
        if (amount <= 0 || amount > 100_000_000m) throw new ValidationException("Enter a monthly limit greater than zero.");

        Budget? budget = id is { } budgetId
            ? await db.Budgets.FirstOrDefaultAsync(b => b.Id == budgetId && b.UserId == Me, ct) ?? throw new NotFoundException("Budget not found.")
            : await db.Budgets.FirstOrDefaultAsync(b => b.UserId == Me && b.Category == category, ct);
        if (budget is null)
        {
            budget = new Budget { UserId = Me };
            db.Budgets.Add(budget);
        }
        else if (budget.Category != category && await db.Budgets.AnyAsync(b => b.UserId == Me && b.Category == category && b.Id != budget.Id, ct))
        {
            throw new ValidationException("You already have a budget for that category.");
        }

        budget.Category = category;
        budget.Currency = currency;
        budget.Amount = amount;
        budget.LastAlertPercent = 0; // re-arm alerts for the new limit
        budget.LastAlertMonth = null;
        await db.SaveChangesAsync(ct);
        return await ToDtoAsync(budget, MonthStart(DateTime.UtcNow), ct);
    }

    public async Task DeleteAsync(Guid id, CancellationToken ct)
    {
        var deleted = await db.Budgets.Where(b => b.Id == id && b.UserId == Me).ExecuteDeleteAsync(ct);
        if (deleted == 0) throw new NotFoundException("Budget not found.");
    }

    /// <summary>
    /// After an expense is saved: tells each person in it when their month's spending crosses 80% or 100% of a budget.
    /// Never throws; budgets are a convenience and must not block saving expenses.
    /// </summary>
    public async Task CheckAlertsAsync(Expense expense, CancellationToken ct)
    {
        try
        {
            if (expense.IsPayment || expense.IsDeleted) return;
            var month = MonthStart(DateTime.UtcNow);
            if (MonthStart(expense.Date) != month) return;

            var people = expense.Shares.Where(s => s.OwedShare > 0).Select(s => s.UserId).ToList();
            var budgets = await db.Budgets
                .Where(b => people.Contains(b.UserId) && (b.Category == All || b.Category == expense.Category))
                .ToListAsync(ct);
            if (budgets.Count == 0) return;

            var key = MonthKey(month);
            var changed = false;
            foreach (var budget in budgets)
            {
                var spent = await SpentAsync(budget.UserId, budget.Category, budget.Currency, month, ct);
                var percent = budget.Amount == 0 ? 0 : spent / budget.Amount * 100m;
                var level = percent >= 100 ? 100 : percent >= 80 ? 80 : 0;
                var already = budget.LastAlertMonth == key ? budget.LastAlertPercent : 0;
                if (level <= already) continue;

                budget.LastAlertPercent = level;
                budget.LastAlertMonth = key;
                changed = true;

                var name = budget.Category == All ? "overall" : Categories.Label(budget.Category);
                var summary = level >= 100
                    ? $"went over your {name} budget for {month:MMMM}: {budget.Currency} {spent:N2} of {budget.Currency} {budget.Amount:N2} ({percent:0}%)"
                    : $"used {percent:0}% of your {name} budget for {month:MMMM} ({budget.Currency} {spent:N2} of {budget.Currency} {budget.Amount:N2})";
                var alert = activity.Add(ActivityType.BudgetAlert, budget.UserId, summary, [budget.UserId], expense.GroupId, expense.Id);
                foreach (var recipient in alert.Recipients) recipient.IsRead = false;
            }

            if (changed) await db.SaveChangesAsync(ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Swallowed by design (see summary); the expense itself is already saved.
            logger.LogWarning(ex, "Budget alert check failed for expense {ExpenseId}", expense.Id);
        }
    }

    private async Task<BudgetDto> ToDtoAsync(Budget budget, DateTime month, CancellationToken ct)
    {
        var spent = await SpentAsync(budget.UserId, budget.Category, budget.Currency, month, ct);
        var percent = budget.Amount == 0 ? 0 : Math.Round(spent / budget.Amount * 100m, 1);
        return new BudgetDto(budget.Id, budget.Category, budget.Currency, budget.Amount, spent, percent, MonthKey(month));
    }

    /// <summary>The user's share of this month's expenses, converted into the budget's currency.</summary>
    private async Task<decimal> SpentAsync(Guid userId, string category, string currency, DateTime month, CancellationToken ct)
    {
        var end = month.AddMonths(1);
        var query = db.ExpenseShares.AsNoTracking()
            .Where(s => s.UserId == userId && s.OwedShare > 0 && !s.Expense!.IsDeleted && !s.Expense.IsPayment &&
                        s.Expense.Date >= month && s.Expense.Date < end &&
                        (s.Expense.GroupId == null || !s.Expense.Group!.IsDeleted));
        if (category != All) query = query.Where(s => s.Expense!.Category == category);

        var byCurrency = await query.GroupBy(s => s.Expense!.Currency)
            .Select(g => new { Currency = g.Key, Total = g.Sum(s => s.OwedShare) })
            .ToListAsync(ct);

        decimal total = 0;
        foreach (var row in byCurrency)
            total += await rates.ConvertAsync(row.Total, row.Currency, currency, ct) ?? 0;
        return Math.Round(total, 2);
    }
}
