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
    public string FromName { get; set; } = "Nuvoro";
}

/// <summary>
/// Web Push (VAPID) keys. Free: browsers deliver the notifications through their own push services.
/// Generate a pair with <c>dotnet SplitMate.API.dll --generate-vapid-keys</c>.
/// </summary>
public sealed class PushOptions
{
    public const string Section = "Push";
    public string? PublicKey { get; set; }
    public string? PrivateKey { get; set; }

    /// <summary>Contact for push services, e.g. <c>mailto:you@example.com</c> or your site URL.</summary>
    public string? Subject { get; set; }
    public bool IsConfigured => !string.IsNullOrWhiteSpace(PublicKey) && !string.IsNullOrWhiteSpace(PrivateKey);
}

/// <summary>
/// SMS delivery. <c>Provider</c>: <c>twilio</c> (needs AccountSid, AuthToken and From or MessagingServiceSid),
/// <c>log</c> (development: messages are written to the log), or empty to turn SMS off.
/// </summary>
public sealed class SmsOptions
{
    public const string Section = "Sms";
    public string? Provider { get; set; }
    public string? AccountSid { get; set; }
    public string? AuthToken { get; set; }
    public string? From { get; set; }
    public string? MessagingServiceSid { get; set; }
}

/// <summary>
/// Firebase Cloud Messaging for the Android app. Paste the whole service account key JSON
/// (Firebase console → Project settings → Service accounts → Generate new private key) into
/// <c>Firebase__ServiceAccountJson</c>.
/// </summary>
public sealed class FirebaseOptions
{
    public const string Section = "Firebase";
    public string? ServiceAccountJson { get; set; }
}

/// <summary>
/// WhatsApp Business Cloud API (Meta), used to send login and phone verification codes.
/// Set <c>WhatsApp__PhoneNumberId</c> and <c>WhatsApp__AccessToken</c>, and approve an "Authentication" message
/// template in WhatsApp Manager whose name goes in <c>WhatsApp__OtpTemplate</c>.
/// </summary>
public sealed class WhatsAppOptions
{
    public const string Section = "WhatsApp";
    public string? PhoneNumberId { get; set; }
    public string? AccessToken { get; set; }
    public string OtpTemplate { get; set; } = "login_code";
    public string TemplateLanguage { get; set; } = "en";
    /// <summary>Authentication templates have a "Copy code" button that must carry the code too.</summary>
    public bool CodeButton { get; set; } = true;
    public string ApiVersion { get; set; } = "v23.0";
    public bool IsConfigured => !string.IsNullOrWhiteSpace(PhoneNumberId) && !string.IsNullOrWhiteSpace(AccessToken);
}

/// <summary>
/// Cloudinary (free tier) for receipt photos. Set <c>Cloudinary__CloudName</c>, <c>Cloudinary__ApiKey</c> and
/// <c>Cloudinary__ApiSecret</c>, or a single <c>Cloudinary__Url</c> (cloudinary://key:secret@cloud).
/// </summary>
public sealed class CloudinaryOptions
{
    public const string Section = "Cloudinary";
    public string? Url { get; set; }
    public string? CloudName { get; set; }
    public string? ApiKey { get; set; }
    public string? ApiSecret { get; set; }
    public string Folder { get; set; } = "splitmate";

    /// <summary>Largest upload accepted, in bytes (the app compresses photos to well under this).</summary>
    public long MaxBytes { get; set; } = 8 * 1024 * 1024;

    public void ApplyUrl()
    {
        if (string.IsNullOrWhiteSpace(Url) || !Uri.TryCreate(Url.Trim(), UriKind.Absolute, out var uri) || uri.Scheme != "cloudinary") return;
        var parts = uri.UserInfo.Split(':', 2);
        ApiKey ??= Uri.UnescapeDataString(parts[0]);
        if (parts.Length > 1) ApiSecret ??= Uri.UnescapeDataString(parts[1]);
        CloudName ??= uri.Host;
    }

    public bool IsConfigured =>
        !string.IsNullOrWhiteSpace(CloudName) && !string.IsNullOrWhiteSpace(ApiKey) && !string.IsNullOrWhiteSpace(ApiSecret);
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

    /// <summary>Readable name, e.g. <c>food-other</c> → "Food (other)", <c>tv-phone-internet</c> → "TV/phone/internet".</summary>
    public static string Label(string category) => category switch
    {
        "tv-phone-internet" => "TV/phone/internet",
        "bus-train" => "Bus/train",
        "heat-gas" => "Heat/gas",
        _ when category.EndsWith("-other", StringComparison.Ordinal) =>
            char.ToUpperInvariant(category[0]) + category[1..^6] + " (other)",
        _ => char.ToUpperInvariant(category[0]) + category[1..].Replace('-', ' ')
    };
}
