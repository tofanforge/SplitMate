using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using SplitMate.Application.Common;
using SplitMate.Application.Contracts;
using SplitMate.Domain;
using SplitMate.Domain.Entities;
using SplitMate.Infrastructure.Persistence.Context;

namespace SplitMate.Infrastructure.Services;

/// <summary>Creates the next copy of repeating expenses (rent, subscriptions…) when they fall due.</summary>
internal sealed class RecurringExpenseProcessor(
    SplitMateDbContext db,
    IRealtimeNotifier notifier,
    ILogger<RecurringExpenseProcessor> logger) : IRecurringExpenseProcessor
{
    public static DateTime Advance(DateTime date, RepeatInterval repeat) => repeat switch
    {
        RepeatInterval.Daily => date.AddDays(1),
        RepeatInterval.Weekly => date.AddDays(7),
        RepeatInterval.Fortnightly => date.AddDays(14),
        RepeatInterval.Monthly => date.AddMonths(1),
        RepeatInterval.Yearly => date.AddYears(1),
        _ => date
    };

    public async Task<int> ProcessDueAsync(DateTime todayUtc, CancellationToken ct)
    {
        var due = await db.Expenses
            .Include(e => e.Shares)
            .Include(e => e.Group)
            .Where(e => e.Repeat != RepeatInterval.None && !e.IsDeleted && e.NextRepeatDate != null && e.NextRepeatDate <= todayUtc)
            .Where(e => e.GroupId == null || !e.Group!.IsDeleted)
            .Take(200)
            .ToListAsync(ct);

        var created = 0;
        var notify = new HashSet<Guid>();
        foreach (var source in due)
        {
            // Catch up on any occurrences missed while the server was asleep (capped for safety).
            for (var i = 0; i < 24 && source.NextRepeatDate <= todayUtc; i++)
            {
                var copy = new Expense
                {
                    GroupId = source.GroupId,
                    Description = source.Description,
                    Amount = source.Amount,
                    Currency = source.Currency,
                    Category = source.Category,
                    Date = source.NextRepeatDate!.Value,
                    SplitType = source.SplitType,
                    Notes = source.Notes,
                    ItemsJson = source.ItemsJson,
                    RecurringSourceId = source.Id,
                    CreatedById = source.CreatedById,
                    UpdatedById = source.CreatedById
                };
                foreach (var share in source.Shares)
                {
                    copy.Shares.Add(new ExpenseShare
                    {
                        ExpenseId = copy.Id, UserId = share.UserId, PaidShare = share.PaidShare,
                        OwedShare = share.OwedShare, SplitValue = share.SplitValue
                    });
                }
                db.Expenses.Add(copy);

                var where = source.Group is null ? string.Empty : $" in {Mapping.Quote(source.Group.Name)}";
                var activity = new Activity
                {
                    Type = ActivityType.ExpenseAdded,
                    ActorId = source.CreatedById,
                    GroupId = source.GroupId,
                    ExpenseId = copy.Id,
                    Summary = $"added {Mapping.Quote(source.Description)}{where} (repeating expense)"
                };
                foreach (var share in copy.Shares)
                {
                    var impact = share.PaidShare - share.OwedShare;
                    activity.Recipients.Add(new ActivityRecipient
                    {
                        UserId = share.UserId,
                        Impact = impact == 0 ? null : impact,
                        Currency = impact == 0 ? null : copy.Currency
                    });
                    notify.Add(share.UserId);
                }
                db.Activities.Add(activity);

                source.NextRepeatDate = Advance(source.NextRepeatDate!.Value, source.Repeat);
                created++;
            }
        }

        if (created > 0)
        {
            await db.SaveChangesAsync(ct);
            logger.LogInformation("Created {Count} repeating expenses", created);
            await notifier.NotifyAsync(notify, new RealtimeEvent("refresh", null, null, null), ct);
        }

        return created;
    }
}

internal sealed class RecurringExpenseWorker(IServiceScopeFactory scopes, ILogger<RecurringExpenseWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // Give the app (and database migrations) a moment to start.
        await Task.Delay(TimeSpan.FromSeconds(20), stoppingToken);
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(30));
        do
        {
            try
            {
                using var scope = scopes.CreateScope();
                var processor = scope.ServiceProvider.GetRequiredService<IRecurringExpenseProcessor>();
                await processor.ProcessDueAsync(DateTime.UtcNow, stoppingToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogError(ex, "Processing repeating expenses failed");
            }
        } while (await timer.WaitForNextTickAsync(stoppingToken));
    }
}
