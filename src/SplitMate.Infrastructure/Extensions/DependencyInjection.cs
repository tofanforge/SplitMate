using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using SplitMate.Application.Common;
using SplitMate.Infrastructure.Identity;
using SplitMate.Infrastructure.Persistence.Context;
using SplitMate.Infrastructure.Services;

namespace SplitMate.Infrastructure.Extensions;

public static class DependencyInjection
{
    public static IServiceCollection AddInfrastructure(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        var connectionString = configuration
            .GetConnectionString("DefaultConnection");

        if (string.IsNullOrWhiteSpace(connectionString))
        {
            throw new InvalidOperationException(
                "Database connection string 'DefaultConnection' was not found.");
        }

        services.AddDbContext<SplitMateDbContext>(options =>
            options.UseSqlServer(
                connectionString,
                sqlOptions =>
                {
                    // Azure SQL's free serverless tier pauses when idle; retries cover the resume delay.
                    sqlOptions.EnableRetryOnFailure(maxRetryCount: 6, maxRetryDelay: TimeSpan.FromSeconds(10), errorNumbersToAdd: null);
                    sqlOptions.CommandTimeout(60);
                }));

        services
            .AddIdentityCore<ApplicationUser>(options =>
            {
                options.User.RequireUniqueEmail = true;
                options.User.AllowedUserNameCharacters = string.Empty; // user names are emails
                options.Password.RequiredLength = 8;
                options.Password.RequireDigit = false;
                options.Password.RequireLowercase = false;
                options.Password.RequireUppercase = false;
                options.Password.RequireNonAlphanumeric = false;
                options.Lockout.MaxFailedAccessAttempts = 5;
                options.Lockout.DefaultLockoutTimeSpan = TimeSpan.FromMinutes(10);
                options.Lockout.AllowedForNewUsers = true;
            })
            .AddEntityFrameworkStores<SplitMateDbContext>()
            .AddDefaultTokenProviders();

        services.Configure<JwtOptions>(configuration.GetSection(JwtOptions.Section));
        services.Configure<AppOptions>(configuration.GetSection(AppOptions.Section));
        services.Configure<EmailOptions>(configuration.GetSection(EmailOptions.Section));
        services.Configure<GoogleAuthOptions>(configuration.GetSection(GoogleAuthOptions.Section));
        services.Configure<PushOptions>(configuration.GetSection(PushOptions.Section));
        services.Configure<SmsOptions>(configuration.GetSection(SmsOptions.Section));

        services.AddSingleton<IEmailSender, SmtpEmailSender>();
        services.AddScoped<UserDirectory>();
        services.AddScoped<ActivityRecorder>();
        services.AddScoped<BalanceLoader>();
        services.AddScoped<ExpenseService>();
        services.AddScoped<IExpenseService>(sp => sp.GetRequiredService<ExpenseService>());
        services.AddScoped<IAuthService, AuthService>();
        services.AddScoped<IGroupService, GroupService>();
        services.AddScoped<IFriendService, FriendService>();
        services.AddScoped<IBalanceService, BalanceService>();
        services.AddScoped<IActivityService, ActivityService>();
        services.AddScoped<IRecurringExpenseProcessor, RecurringExpenseProcessor>();

        // Pro features: receipt photos (Cloudinary), exchange rates, insights and budgets.
        services.Configure<CloudinaryOptions>(configuration.GetSection(CloudinaryOptions.Section));
        services.AddHttpClient<IImageStorage, CloudinaryImageStorage>(c => c.Timeout = TimeSpan.FromSeconds(60));
        services.AddHttpClient(ExchangeRateService.HttpClientName, c => c.Timeout = TimeSpan.FromSeconds(15));
        services.AddSingleton<IExchangeRateService, ExchangeRateService>();
        services.AddScoped<IStatsService, StatsService>();
        services.AddScoped<BudgetService>();
        services.AddScoped<IBudgetService>(sp => sp.GetRequiredService<BudgetService>());
        services.AddHostedService<RecurringExpenseWorker>();

        // Notifications: email, SMS and Web Push, sent in the background after each change.
        services.AddHttpClient<ISmsSender, SmsSender>(c => c.Timeout = TimeSpan.FromSeconds(20));

        // Phone login and phone verification codes: WhatsApp Business Cloud API, SMS as a fallback.
        services.Configure<WhatsAppOptions>(configuration.GetSection(WhatsAppOptions.Section));
        services.AddHttpClient<WhatsAppSender>(c => c.Timeout = TimeSpan.FromSeconds(20));
        services.AddScoped<IOtpSender, OtpSender>();
        services.AddMemoryCache();
        services.TryAddSingleton(TimeProvider.System);
        services.AddSingleton<PhoneCodeStore>();
        services.AddHttpClient<WebPushSender>(c => c.Timeout = TimeSpan.FromSeconds(20));
        services.Configure<FirebaseOptions>(configuration.GetSection(FirebaseOptions.Section));
        services.AddHttpClient<FcmSender>(c => c.Timeout = TimeSpan.FromSeconds(20));
        services.AddSingleton<NotificationQueue>();
        services.AddScoped<NotificationDispatcher>();
        services.AddScoped<INotificationSettingsService, NotificationSettingsService>();
        services.AddHostedService<NotificationWorker>();

        return services;
    }

    /// <summary>Creates a VAPID key pair for Web Push.</summary>
    public static (string PublicKey, string PrivateKey) GenerateVapidKeys() => WebPushSender.GenerateKeys();

    public static async Task MigrateDatabaseAsync(this IServiceProvider services)
    {
        using var scope = services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<SplitMateDbContext>();
        await db.Database.MigrateAsync();
    }
}
