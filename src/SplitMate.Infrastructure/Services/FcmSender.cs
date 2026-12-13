using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Google.Apis.Auth.OAuth2;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using SplitMate.Application.Common;
using PushSubscriptionEntity = SplitMate.Domain.Entities.PushSubscription;

namespace SplitMate.Infrastructure.Services;

/// <summary>
/// Firebase Cloud Messaging (free) for the Android/iOS apps, which can't use Web Push.
/// Device tokens are stored as push subscriptions whose endpoint is "fcm:" + token.
/// </summary>
internal sealed class FcmSender
{
    public const string EndpointPrefix = "fcm:";
    private static readonly string[] Scopes = ["https://www.googleapis.com/auth/firebase.messaging"];

    private readonly HttpClient http;
    private readonly ILogger<FcmSender> logger;
    private readonly ITokenAccess? credential;
    private readonly string? projectId;

    public FcmSender(HttpClient http, IOptions<FirebaseOptions> options, ILogger<FcmSender> logger)
    {
        this.http = http;
        this.logger = logger;
        var json = options.Value.ServiceAccountJson;
        if (string.IsNullOrWhiteSpace(json)) return;
        try
        {
            using var doc = JsonDocument.Parse(json);
            projectId = doc.RootElement.GetProperty("project_id").GetString();
            credential = CredentialFactory.FromJson<ServiceAccountCredential>(json).ToGoogleCredential().CreateScoped(Scopes);
        }
        catch (Exception ex)
        {
            // A bad key must not take the API down; app push is simply off.
            logger.LogError(ex, "App push notifications are disabled: Firebase__ServiceAccountJson is not a valid service account key");
            credential = null;
        }
    }

    public bool IsEnabled => credential is not null && !string.IsNullOrEmpty(projectId);

    public static bool IsFcm(PushSubscriptionEntity s) => s.Endpoint.StartsWith(EndpointPrefix, StringComparison.Ordinal);

    public async Task<PushResult> SendAsync(PushSubscriptionEntity subscription, string title, string body, string path, string tag, CancellationToken ct)
    {
        if (!IsEnabled) return PushResult.Failed;
        var token = subscription.Endpoint[EndpointPrefix.Length..];
        var payload = new
        {
            message = new
            {
                token,
                notification = new { title, body },
                data = new Dictionary<string, string> { ["path"] = path },
                android = new { priority = "high", notification = new { tag, color = "#1aa37a", channel_id = "expenses" } },
                apns = new { payload = new { aps = new { sound = "default", thread_id = tag } } }
            }
        };

        try
        {
            var accessToken = await credential!.GetAccessTokenForRequestAsync(cancellationToken: ct);
            using var request = new HttpRequestMessage(HttpMethod.Post, $"https://fcm.googleapis.com/v1/projects/{projectId}/messages:send")
            {
                Content = JsonContent.Create(payload)
            };
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
            using var response = await http.SendAsync(request, ct);
            if (response.IsSuccessStatusCode) return PushResult.Delivered;

            var error = await response.Content.ReadAsStringAsync(ct);
            // The app was uninstalled or the token rotated: forget this device.
            if (response.StatusCode == HttpStatusCode.NotFound || error.Contains("UNREGISTERED", StringComparison.Ordinal))
                return PushResult.Gone;
            logger.LogWarning("FCM returned {Status}: {Body}", (int)response.StatusCode, error[..Math.Min(error.Length, 300)]);
            return PushResult.Failed;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "FCM push failed");
            return PushResult.Failed;
        }
    }
}
