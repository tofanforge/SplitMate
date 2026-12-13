using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using SplitMate.Application.Common;

namespace SplitMate.Infrastructure.Services;

/// <summary>Phone number helpers shared by phone login and phone verification.</summary>
public static partial class PhoneNumbers
{
    /// <summary>Accounts created with only a phone number get this internal, undeliverable email (RFC 2606 ".invalid").</summary>
    public const string PhoneOnlyEmailDomain = "phone.nuvoro.invalid";

    [GeneratedRegex(@"^\+[1-9]\d{7,14}$")]
    private static partial Regex E164();

    /// <summary>"+91 98765-43210" → "+919876543210". Throws when the number has no country code.</summary>
    public static string Normalize(string? phone)
    {
        var digits = new string((phone ?? string.Empty).Where(c => char.IsDigit(c) || c == '+').ToArray());
        if (!E164().IsMatch(digits))
            throw new ValidationException("Enter your number with the country code, e.g. +919876543210.");
        return digits;
    }

    public static string PhoneOnlyEmail(string e164) => $"{e164.TrimStart('+')}@{PhoneOnlyEmailDomain}";

    public static bool IsPhoneOnlyEmail(string? email) =>
        email is not null && email.EndsWith("@" + PhoneOnlyEmailDomain, StringComparison.OrdinalIgnoreCase);

    /// <summary>The email to show people: empty for phone-only accounts.</summary>
    public static string VisibleEmail(string? email) => IsPhoneOnlyEmail(email) ? string.Empty : email ?? string.Empty;
}

/// <summary>Sends authentication-template messages through the WhatsApp Business Cloud API.</summary>
internal sealed class WhatsAppSender(HttpClient http, IOptions<WhatsAppOptions> options, ILogger<WhatsAppSender> logger)
{
    private readonly WhatsAppOptions settings = options.Value;

    public bool IsEnabled => settings.IsConfigured;

    public async Task SendCodeAsync(string toE164, string code, CancellationToken ct)
    {
        var components = new List<object>
        {
            new { type = "body", parameters = new[] { new { type = "text", text = code } } }
        };
        if (settings.CodeButton)
            components.Add(new { type = "button", sub_type = "url", index = "0", parameters = new[] { new { type = "text", text = code } } });

        var payload = new
        {
            messaging_product = "whatsapp",
            to = toE164.TrimStart('+'),
            type = "template",
            template = new { name = settings.OtpTemplate, language = new { code = settings.TemplateLanguage }, components }
        };

        using var request = new HttpRequestMessage(HttpMethod.Post,
            $"https://graph.facebook.com/{settings.ApiVersion}/{Uri.EscapeDataString(settings.PhoneNumberId!)}/messages")
        {
            Content = JsonContent.Create(payload)
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", settings.AccessToken);

        using var response = await http.SendAsync(request, ct);
        if (!response.IsSuccessStatusCode)
        {
            var body = await response.Content.ReadAsStringAsync(ct);
            logger.LogError("WhatsApp returned {Status} for {To}: {Body}", (int)response.StatusCode, SmsSender.Mask(toE164),
                body[..Math.Min(body.Length, 500)]);
            throw new ValidationException("We couldn't send the code on WhatsApp. Check the number has WhatsApp and try again.");
        }
    }
}

/// <summary>WhatsApp first; SMS (or the development log) when WhatsApp isn't set up.</summary>
internal sealed class OtpSender(WhatsAppSender whatsApp, ISmsSender sms) : IOtpSender
{
    public bool IsEnabled => whatsApp.IsEnabled || sms.IsEnabled;

    public string Channel => whatsApp.IsEnabled ? "whatsapp" : sms.IsEnabled ? "sms" : "none";

    public Task SendCodeAsync(string toE164, string code, CancellationToken ct = default)
    {
        if (whatsApp.IsEnabled) return whatsApp.SendCodeAsync(toE164, code, ct);
        if (sms.IsEnabled) return sms.SendAsync(toE164, $"Your Nuvoro code is {code}. It expires in 5 minutes. Don't share it.", ct);
        throw new ValidationException("Phone codes aren't set up on this server yet.");
    }
}

/// <summary>
/// Short-lived login codes kept in memory (hashed). A restart only means asking for a new code.
/// Limits: one code per 30 seconds and 5 per hour per number, 5 wrong tries per code.
/// </summary>
internal sealed class PhoneCodeStore(IMemoryCache cache, TimeProvider clock)
{
    public static readonly TimeSpan CodeLifetime = TimeSpan.FromMinutes(5);
    public static readonly TimeSpan ResendAfter = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan RegistrationLifetime = TimeSpan.FromMinutes(15);
    private const int MaxTries = 5;
    private const int MaxSendsPerHour = 5;

    private sealed class Entry
    {
        public required string Hash { get; set; }
        public DateTimeOffset ExpiresAt { get; set; }
        public DateTimeOffset SentAt { get; set; }
        public int Tries { get; set; }
    }

    private sealed class SendCount
    {
        public int Count { get; set; }
    }

    /// <summary>Creates a new 6-digit code for the number, or explains how long to wait.</summary>
    public string Issue(string phone)
    {
        var now = clock.GetUtcNow();
        if (cache.TryGetValue($"otp:{phone}", out Entry? last) && last!.SentAt + ResendAfter > now)
        {
            var wait = (int)Math.Ceiling((last.SentAt + ResendAfter - now).TotalSeconds);
            throw new ValidationException($"Please wait {wait} seconds before asking for another code.");
        }

        var sends = cache.GetOrCreate($"otp-sends:{phone}", e =>
        {
            e.AbsoluteExpirationRelativeToNow = TimeSpan.FromHours(1);
            return new SendCount();
        })!;
        if (sends.Count >= MaxSendsPerHour)
            throw new ValidationException("Too many codes for this number. Try again in an hour.");
        sends.Count++;

        var code = RandomNumberGenerator.GetInt32(0, 1_000_000).ToString("D6");
        cache.Set($"otp:{phone}", new Entry { Hash = Hash(phone, code), ExpiresAt = now + CodeLifetime, SentAt = now }, CodeLifetime);
        return code;
    }

    /// <summary>Checks a code once; a correct code can't be used again.</summary>
    public bool Verify(string phone, string? code)
    {
        if (!cache.TryGetValue($"otp:{phone}", out Entry? entry) || entry is null) return false;
        if (entry.ExpiresAt < clock.GetUtcNow() || ++entry.Tries > MaxTries)
        {
            cache.Remove($"otp:{phone}");
            return false;
        }

        var given = Encoding.UTF8.GetBytes(Hash(phone, (code ?? string.Empty).Trim()));
        if (!CryptographicOperations.FixedTimeEquals(given, Encoding.UTF8.GetBytes(entry.Hash))) return false;
        cache.Remove($"otp:{phone}");
        return true;
    }

    /// <summary>A one-time ticket proving the number was verified, so a new user can finish signing up.</summary>
    public string CreateRegistration(string phone)
    {
        var token = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        cache.Set($"phone-reg:{token}", phone, RegistrationLifetime);
        return token;
    }

    public string? TakeRegistration(string? token)
    {
        if (string.IsNullOrWhiteSpace(token) || !cache.TryGetValue($"phone-reg:{token}", out string? phone)) return null;
        cache.Remove($"phone-reg:{token}");
        return phone;
    }

    private static string Hash(string phone, string code) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{phone}:{code}")));
}
