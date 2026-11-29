using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Nibras.Application.Abstractions;
using Nibras.Application.Auth;
using Nibras.Application.Common;
using Nibras.Domain.Identity;

namespace Nibras.Api.Controllers;

public sealed record RegisterRequest(
    string Identifier, string Password, string FullName, string Role, Gender Gender,
    bool ConfirmedAdult, string TermsVersion, string PrivacyVersion, string? ReferralCode = null, string? CaptchaToken = null);

public sealed record VerifyOtpRequest(string Identifier, string Code);
public sealed record IdentifierRequest(string Identifier, string? CaptchaToken = null);
public sealed record LoginRequest(string Identifier, string Password, string? TwoFactorCode);
public sealed record TwoFactorSetupRequest(string Identifier, string Password);
public sealed record TwoFactorEnableRequest(string Identifier, string Password, string Code);
public sealed record ResetPasswordRequest(string Identifier, string Code, string NewPassword);
public sealed record LoginResponse(string AccessToken, DateTime ExpiresAtUtc, UserSummary User, bool ConsentRequired);

[ApiController]
[Route("api/v1/auth")]
[AllowAnonymous]
public sealed class AuthController(ISender mediator, ICaptchaVerifier captcha) : ControllerBase
{
    private const string RefreshCookie = "nibras_rt";
    private const string ClientHeader = "X-Nibras-Client";
    private const string CookiePath = "/api/v1/auth";

    [HttpPost("register")]
    [EnableRateLimiting("auth")]
    public async Task<IActionResult> Register(RegisterRequest r, CancellationToken ct)
    {
        await RequireCaptcha(r.CaptchaToken, ct);
        var res = await mediator.Send(new RegisterCommand(
            r.Identifier, r.Password, r.FullName, r.Role, r.Gender, r.ConfirmedAdult, r.TermsVersion, r.PrivacyVersion, r.ReferralCode), ct);
        return Accepted(res);
    }

    [HttpPost("verify-otp")]
    [EnableRateLimiting("otp")]
    public async Task<IActionResult> VerifyOtp(VerifyOtpRequest r, CancellationToken ct) =>
        Ok(await mediator.Send(new VerifyOtpCommand(r.Identifier, r.Code), ct));

    [HttpPost("resend-otp")]
    [EnableRateLimiting("otp")]
    public async Task<IActionResult> ResendOtp(IdentifierRequest r, CancellationToken ct) =>
        Accepted(await mediator.Send(new ResendOtpCommand(r.Identifier), ct)); // محمي بالتهدئة وسقف الساعة، ويأتي بعد تحقق التسجيل/الاستعادة

    [HttpPost("login")]
    [EnableRateLimiting("auth")]
    public async Task<IActionResult> Login(LoginRequest r, CancellationToken ct)
    {
        var res = await mediator.Send(new LoginCommand(r.Identifier, r.Password, r.TwoFactorCode, null), ct);
        SetRefreshCookie(res);
        return Ok(ToResponse(res));
    }

    /// <summary>الخطوة 1: يعيد مفتاح تطبيق المصادقة (يُعرض مرة واحدة). حسابات الإدارة التي لم تفعّل الثنائية بعد فقط.</summary>
    [HttpPost("two-factor/setup")]
    [EnableRateLimiting("auth")]
    public async Task<IActionResult> TwoFactorSetup(TwoFactorSetupRequest r, CancellationToken ct) =>
        Ok(await mediator.Send(new TwoFactorSetupCommand(r.Identifier, r.Password), ct));

    /// <summary>الخطوة 2: تأكيد المفتاح برمز من التطبيق فتُفعَّل الثنائية.</summary>
    [HttpPost("two-factor/enable")]
    [EnableRateLimiting("auth")]
    public async Task<IActionResult> TwoFactorEnable(TwoFactorEnableRequest r, CancellationToken ct)
    {
        await mediator.Send(new TwoFactorEnableCommand(r.Identifier, r.Password, r.Code), ct);
        return NoContent();
    }

    /// <summary>تجديد الجلسة بتدوير الرمز. الرمز في كوكي HttpOnly ولا يظهر في الجسم.</summary>
    [HttpPost("refresh")]
    [EnableRateLimiting("auth")]
    public async Task<IActionResult> Refresh(CancellationToken ct)
    {
        RequireClientHeader();
        if (!Request.Cookies.TryGetValue(RefreshCookie, out var token) || string.IsNullOrWhiteSpace(token))
            throw AppException.Unauthenticated("الجلسة منتهية.");

        try
        {
            var res = await mediator.Send(new RefreshCommand(token, null), ct);
            SetRefreshCookie(res);
            return Ok(ToResponse(res));
        }
        catch (AppException ex) when (ex.StatusCode == 401)
        {
            DeleteRefreshCookie();
            throw;
        }
    }

    /// <summary>
    /// خروج idempotent يعتمد كوكي التجديد (لا يتطلب Access Token صالحًا)؛ انحراف مقصود عن جدول 10.2 ("مسجل").
    /// </summary>
    [HttpPost("logout")]
    public async Task<IActionResult> Logout(CancellationToken ct)
    {
        RequireClientHeader();
        Request.Cookies.TryGetValue(RefreshCookie, out var token);
        await mediator.Send(new LogoutCommand(token), ct);
        DeleteRefreshCookie();
        return NoContent();
    }

    [HttpPost("forgot-password")]
    [EnableRateLimiting("otp")]
    public async Task<IActionResult> ForgotPassword(IdentifierRequest r, CancellationToken ct)
    {
        await RequireCaptcha(r.CaptchaToken, ct);
        return Accepted(await mediator.Send(new ForgotPasswordCommand(r.Identifier), ct));
    }

    private async Task RequireCaptcha(string? token, CancellationToken ct)
    {
        if (!captcha.Enabled) return;
        if (!await captcha.VerifyAsync(token, HttpContext.Connection.RemoteIpAddress?.ToString(), ct))
            throw AppException.Of(400, "CAPTCHA_FAILED", "تعذّر التحقق من أنك لست روبوتًا. أعد المحاولة.", "captchaToken");
    }

    [HttpPost("reset-password")]
    [EnableRateLimiting("otp")]
    public async Task<IActionResult> ResetPassword(ResetPasswordRequest r, CancellationToken ct) =>
        Ok(await mediator.Send(new ResetPasswordCommand(r.Identifier, r.Code, r.NewPassword), ct));

    // ───────── مساعدات ─────────

    /// <summary>
    /// حماية CSRF إضافية فوق SameSite=Strict: الترويسة المخصصة تفرض Preflight في CORS،
    /// فلا تستطيع صفحة خارجية إرسال الطلب.
    /// </summary>
    private void RequireClientHeader()
    {
        if (!Request.Headers.ContainsKey(ClientHeader))
            throw AppException.Of(403, ErrorCodes.Forbidden, "طلب غير مصرح به.");
    }

    private static LoginResponse ToResponse(AuthResult r) =>
        new(r.AccessToken, r.AccessTokenExpiresAtUtc, r.User, r.ConsentRequired);

    private CookieOptions CookieOpts(DateTimeOffset? expires = null) => new()
    {
        HttpOnly = true,
        Secure = true,
        SameSite = SameSiteMode.Strict,
        Path = CookiePath,
        Expires = expires
    };

    private void SetRefreshCookie(AuthResult r) =>
        Response.Cookies.Append(RefreshCookie, r.RefreshToken,
            CookieOpts(new DateTimeOffset(DateTime.SpecifyKind(r.RefreshTokenExpiresAtUtc, DateTimeKind.Utc))));

    private void DeleteRefreshCookie() => Response.Cookies.Delete(RefreshCookie, CookieOpts());
}

public sealed record MyTwoFactorSetupRequest(string? Password);
public sealed record MyTwoFactorEnableRequest(string? Password, string? Code);
public sealed record MyTwoFactorDisableRequest(string? Password, string? Code);

/// <summary>
/// المصادقة الثنائية للمستخدم المسجّل دخوله (اختيارية للإدارة): الحالة، ثم المفتاح والباركود بعد إعادة إدخال كلمة المرور، ثم التأكيد برمز.
/// بعد التفعيل يُطلب من المستخدم تسجيل الدخول من جديد بالرمز.
/// </summary>
[ApiController]
[Route("api/v1/me/two-factor")]
public sealed class MeTwoFactorController(ISender mediator) : ControllerBase
{
    [HttpGet]
    public async Task<IActionResult> Status(CancellationToken ct) => Ok(await mediator.Send(new MyTwoFactorStatusQuery(), ct));

    [HttpPost("setup")]
    [EnableRateLimiting("auth")]
    public async Task<IActionResult> Setup(MyTwoFactorSetupRequest r, CancellationToken ct) =>
        Ok(await mediator.Send(new MyTwoFactorSetupCommand(r.Password), ct));

    [HttpPost("enable")]
    [EnableRateLimiting("auth")]
    public async Task<IActionResult> Enable(MyTwoFactorEnableRequest r, CancellationToken ct)
    {
        await mediator.Send(new MyTwoFactorEnableCommand(r.Password, r.Code), ct);
        return NoContent();
    }

    [HttpPost("disable")]
    [EnableRateLimiting("auth")]
    public async Task<IActionResult> Disable(MyTwoFactorDisableRequest r, CancellationToken ct)
    {
        await mediator.Send(new MyTwoFactorDisableCommand(r.Password, r.Code), ct);
        return NoContent();
    }
}
