using System.Net.Http.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Nibras.Application.Abstractions;

namespace Nibras.Infrastructure;

public sealed class CaptchaOptions
{
    public const string Section = "Captcha";
    /// <summary>None (افتراضي) أو Turnstile.</summary>
    public string Provider { get; set; } = "None";
    public string SiteKey { get; set; } = "";
    public string Secret { get; set; } = "";
    public bool IsTurnstile => string.Equals(Provider, "Turnstile", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(Secret);
}

public sealed class TurnstileCaptchaVerifier(HttpClient http, IOptions<CaptchaOptions> options, ILogger<TurnstileCaptchaVerifier> log) : ICaptchaVerifier
{
    public const string Endpoint = "https://challenges.cloudflare.com/turnstile/v0/siteverify";

    public bool Enabled => options.Value.IsTurnstile;

    public async Task<bool> VerifyAsync(string? token, string? remoteIp, CancellationToken ct)
    {
        if (!Enabled) return true;
        if (string.IsNullOrWhiteSpace(token) || token.Length > 2048) return false;
        try
        {
            var form = new Dictionary<string, string> { ["secret"] = options.Value.Secret, ["response"] = token };
            if (!string.IsNullOrWhiteSpace(remoteIp)) form["remoteip"] = remoteIp;
            using var resp = await http.PostAsync(Endpoint, new FormUrlEncodedContent(form), ct);
            if (!resp.IsSuccessStatusCode) return false;
            var body = await resp.Content.ReadFromJsonAsync<SiteVerifyResponse>(cancellationToken: ct);
            return body?.Success == true;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException)
        {
            log.LogWarning(ex, "Captcha verification failed to complete.");
            return false; // عند تعذّر التحقق نرفض (الحماية أولى)؛ يعيد المستخدم المحاولة
        }
    }

    private sealed record SiteVerifyResponse([property: JsonPropertyName("success")] bool Success);
}
