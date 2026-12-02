namespace SplitMate.Application.Common;

public sealed class JwtOptions
{
    public const string Section = "Jwt";
    public string Issuer { get; set; } = "SplitMate";
    public string Audience { get; set; } = "SplitMate";

    /// <summary>HMAC signing key, at least 32 characters. Set via the Jwt__Key environment variable in production.</summary>
    public string Key { get; set; } = string.Empty;
    public int AccessTokenMinutes { get; set; } = 30;
    public int RefreshTokenDays { get; set; } = 60;
}

public sealed class AppOptions
{
    public const string Section = "App";

    /// <summary>Public URL of the web client, used in emails (reset links, invites).</summary>
    public string ClientUrl { get; set; } = "http://localhost:4200";
    public string[] AllowedOrigins { get; set; } = ["http://localhost:4200", "http://localhost:8100"];

    /// <summary>
    /// Origins used by the packaged apps: Capacitor on iOS (capacitor://localhost) and Android (https://localhost),
    /// and the Electron desktop app (app://splitmate). Auth uses bearer tokens, not cookies, so allowing these is safe.
    /// </summary>
    public string[] AppShellOrigins { get; set; } =
        ["capacitor://localhost", "https://localhost", "http://localhost", "ionic://localhost", "app://splitmate"];
    public bool ApplyMigrationsOnStartup { get; set; } = true;
}

public sealed class EmailOptions
{
    public const string Section = "Email";
    public string? Host { get; set; }
    public int Port { get; set; } = 587;
    public string? UserName { get; set; }
    public string? Password { get; set; }
    public string FromEmail { get; set; } = "no-reply@splitmate.app";
    public string FromName { get; set; } = "SplitMate";
}

public sealed class GoogleAuthOptions
{
    public const string Section = "GoogleAuth";
    public string? ClientId { get; set; }
}

public static class Currencies
{
    public static readonly string[] Supported =
    [
        "USD", "EUR", "GBP", "INR", "AUD", "CAD", "JPY", "CNY", "SGD", "AED", "CHF", "NZD",
        "ZAR", "BRL", "MXN", "SEK", "NOK", "DKK", "HKD", "KRW", "THB", "MYR", "IDR", "PHP",
        "PKR", "BDT", "LKR", "NPR", "SAR", "QAR", "KWD", "TRY", "PLN", "CZK", "HUF", "ILS",
        "EGP", "NGN", "KES", "RUB", "ARS", "CLP", "COP", "PEN", "VND", "TWD"
    ];

    public static string Normalize(string? code, string fallback = "USD")
    {
        var value = (code ?? string.Empty).Trim().ToUpperInvariant();
        if (value.Length == 0) return fallback;
        if (!Supported.Contains(value)) throw new ValidationException($"Currency '{code}' is not supported.");
        return value;
    }
}

public static class Categories
{
    public static readonly string[] Supported =
    [
        "general",
        "dining", "groceries", "liquor", "food-other",
        "movies", "games", "music", "sports", "entertainment-other",
        "rent", "mortgage", "electronics", "furniture", "household", "maintenance", "pets", "services", "home-other",
        "childcare", "clothing", "education", "gifts", "insurance", "medical", "taxes", "life-other",
        "bus-train", "car", "fuel", "hotel", "parking", "plane", "taxi", "transport-other",
        "electricity", "heat-gas", "cleaning", "trash", "tv-phone-internet", "water", "utilities-other"
    ];

    public static string Normalize(string? category)
    {
        var value = (category ?? "general").Trim().ToLowerInvariant();
        return Supported.Contains(value) ? value : "general";
    }
}
