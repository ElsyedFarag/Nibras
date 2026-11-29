using System.Text.RegularExpressions;
using FluentValidation;
using MediatR;
using Microsoft.AspNetCore.Identity;

namespace Nibras.Application.Common;

public static class ErrorCodes
{
    public const string ValidationFailed = "VALIDATION_FAILED";
    public const string Unauthenticated = "UNAUTHENTICATED";
    public const string Forbidden = "FORBIDDEN";
    public const string NotFound = "NOT_FOUND";
    public const string RateLimited = "RATE_LIMITED";
    public const string InternalError = "INTERNAL_ERROR";
    public const string GuardianConsentRequired = "GUARDIAN_CONSENT_REQUIRED";
    public const string InvalidStateTransition = "INVALID_STATE_TRANSITION";
    public const string TeacherNotApproved = "TEACHER_NOT_APPROVED";
    public const string SlotUnavailable = "SLOT_UNAVAILABLE";
    public const string DuplicateRequest = "DUPLICATE_REQUEST";
    public const string OutOfServiceArea = "OUT_OF_SERVICE_AREA";
    public const string StartCodeInvalid = "START_CODE_INVALID";
    public const string ContactInfoBlocked = "CONTACT_INFO_BLOCKED";
    public const string ConversationClosed = "CONVERSATION_CLOSED";
    public const string ReviewNotAllowed = "REVIEW_NOT_ALLOWED";
    public const string DisputeWindowClosed = "DISPUTE_WINDOW_CLOSED";
    public const string RescheduleNotAllowed = "RESCHEDULE_NOT_ALLOWED";
    public const string BookingNotPayable = "BOOKING_NOT_PAYABLE";
    public const string PaymentAlreadyCompleted = "PAYMENT_ALREADY_COMPLETED";
    public const string RefundExceedsPayment = "REFUND_EXCEEDS_PAYMENT";
    public const string WebhookInvalid = "WEBHOOK_INVALID";
    public const string PaymentProviderError = "PAYMENT_PROVIDER_ERROR";
    public const string PaymentsNotConfigured = "PAYMENTS_NOT_CONFIGURED";
    public const string CommissionRuleOverlap = "COMMISSION_RULE_OVERLAP";
    public const string MakerCheckerViolation = "MAKER_CHECKER_VIOLATION";

    // رموز جديدة مضافة في v2.1 (تُراجَع مع القسم 10.3)
    public const string OtpInvalid = "OTP_INVALID";
    public const string AccountLocked = "ACCOUNT_LOCKED";
    public const string AccountSuspended = "ACCOUNT_SUSPENDED";
    public const string AccountNotVerified = "ACCOUNT_NOT_VERIFIED";
    public const string TwoFactorRequired = "TWO_FACTOR_REQUIRED";
    public const string TwoFactorSetupRequired = "TWO_FACTOR_SETUP_REQUIRED";
}

/// <summary>
/// سياسة المصادقة الثنائية لحسابات الإدارة. الافتراضي اختياري: من فعّلها يُطلب منه الرمز عند كل دخول، ومن لم يفعّلها يدخل
/// وتُعرض عليه دعوة للتفعيل. اضبط Security:RequireStaffTwoFactor=true لجعلها إلزامية (يُنصح بذلك قبل تفعيل الدفع الحقيقي).
/// </summary>
public sealed class StaffSecurityOptions
{
    public const string Section = "Security";
    public bool RequireStaffTwoFactor { get; set; }
    /// <summary>اسم مختصر مطابق للحقل في الإعدادات.</summary>
    public bool RequireTwoFactor => RequireStaffTwoFactor;

    /// <summary>هل يكفي هذا الرمز لدخول مناطق الإدارة؟ mfa=true دائمًا؛ mfa=off (لم يفعّلها) فقط في الوضع الاختياري.</summary>
    public bool Accepts(System.Security.Claims.ClaimsPrincipal user) =>
        user.HasClaim("mfa", "true") || (!RequireStaffTwoFactor && user.HasClaim("mfa", "off"));
}

/// <summary>مدة بالعربية الصحيحة نحويًا: ثانية واحدة، ثانيتان، 5 ثوانٍ، 14 دقيقة، ساعة وربع...</summary>
public static class ArabicDuration
{
    public static string Format(TimeSpan t)
    {
        var secs = Math.Max(1, (int)Math.Ceiling(t.TotalSeconds));
        if (secs < 60) return Unit(secs, "ثانية", "ثانيتين", "ثوانٍ", "ثانية");
        var mins = (int)Math.Ceiling(secs / 60.0);
        if (mins < 60) return Unit(mins, "دقيقة", "دقيقتين", "دقائق", "دقيقة");
        var hours = (int)Math.Ceiling(mins / 60.0);
        return Unit(hours, "ساعة", "ساعتين", "ساعات", "ساعة");
    }

    private static string Unit(int n, string one, string two, string few, string many) =>
        n == 1 ? $"{one} واحدة" : n == 2 ? two : n <= 10 ? $"{n} {few}" : $"{n} {many}";
}

public sealed record ApiErrorItem(string Code, string Message, string? Field = null);

public sealed class AppException(int statusCode, string message, IReadOnlyList<ApiErrorItem> errors)
    : Exception(message)
{
    public int StatusCode { get; } = statusCode;
    public IReadOnlyList<ApiErrorItem> Errors { get; } = errors;

    /// <summary>للقفل المؤقت وتجاوز الحد: كم ثانية يجب الانتظار (يصير ترويسة Retry-After وحقلًا في الرد).</summary>
    public int? RetryAfterSeconds { get; init; }

    /// <summary>429 مع الزمن المتبقي مكتوبًا في الرسالة: «… حاول بعد 14 دقيقة.»</summary>
    public static AppException TooMany(string code, string message, TimeSpan wait)
    {
        var secs = Math.Max(1, (int)Math.Ceiling(wait.TotalSeconds));
        var text = $"{message} حاول بعد {ArabicDuration.Format(TimeSpan.FromSeconds(secs))}.";
        return new(429, text, [new ApiErrorItem(code, text)]) { RetryAfterSeconds = secs };
    }

    public static AppException Of(int status, string code, string message, string? field = null) =>
        new(status, message, [new ApiErrorItem(code, message, field)]);

    public static AppException Unauthenticated(string message = "بيانات الدخول غير صحيحة.") =>
        Of(401, ErrorCodes.Unauthenticated, message);

    public static AppException NotFound(string message = "لم يُعثر على المطلوب. قد يكون حُذف أو لا تملك صلاحية الوصول إليه.") =>
        Of(404, ErrorCodes.NotFound, message);

    public static AppException Validation(string field, string message) =>
        Of(400, ErrorCodes.ValidationFailed, message, field);

    public static AppException FromIdentity(IEnumerable<IdentityError> errors)
    {
        var items = errors
            .Select(e => new ApiErrorItem(ErrorCodes.ValidationFailed, e.Description, e.Code.StartsWith("Password") ? "password" : null))
            .ToList();
        return new AppException(400, "مدخلات غير صالحة.", items);
    }
}

public sealed record MessageResponse(string Message);

/// <summary>تحقق FluentValidation قبل كل أمر/استعلام (Pipeline Behavior).</summary>
public sealed class ValidationBehavior<TRequest, TResponse>(IEnumerable<IValidator<TRequest>> validators)
    : IPipelineBehavior<TRequest, TResponse> where TRequest : notnull
{
    public async Task<TResponse> Handle(TRequest request, RequestHandlerDelegate<TResponse> next, CancellationToken ct)
    {
        if (validators.Any())
        {
            var context = new ValidationContext<TRequest>(request);
            var results = await Task.WhenAll(validators.Select(v => v.ValidateAsync(context, ct)));
            var failures = results.SelectMany(r => r.Errors).Where(f => f is not null).ToList();
            if (failures.Count != 0) throw new ValidationException(failures);
        }

        return await next();
    }
}

public enum IdentifierKind { Email, Phone }

public readonly record struct ParsedIdentifier(IdentifierKind Kind, string Value);

/// <summary>تطبيع المعرّف: بريد (أحرف صغيرة) أو جوال سعودي بصيغة +9665XXXXXXXX (FR-AUTH-01).</summary>
public static partial class IdentifierParser
{
    [GeneratedRegex(@"^[^@\s]+@[^@\s]+\.[^@\s]+$")]
    private static partial Regex EmailRegex();

    [GeneratedRegex(@"^5\d{8}$")]
    private static partial Regex SaudiMobileRegex();

    public static bool TryParse(string? raw, out ParsedIdentifier result)
    {
        result = default;
        if (string.IsNullOrWhiteSpace(raw)) return false;

        var trimmed = raw.Trim();
        if (trimmed.Contains('@'))
        {
            var email = trimmed.ToLowerInvariant();
            if (email.Length > 256 || !EmailRegex().IsMatch(email)) return false;
            result = new ParsedIdentifier(IdentifierKind.Email, email);
            return true;
        }

        if (TryNormalizeSaudiMobile(trimmed, out var phone))
        {
            result = new ParsedIdentifier(IdentifierKind.Phone, phone);
            return true;
        }

        return false;
    }

    public static bool TryNormalizeSaudiMobile(string raw, out string e164)
    {
        e164 = "";
        var s = ToWesternDigits(raw)
            .Replace(" ", "").Replace("-", "").Replace("(", "").Replace(")", "");

        if (s.StartsWith('+')) s = s[1..];
        else if (s.StartsWith("00")) s = s[2..];

        if (s.StartsWith("966")) s = s[3..];
        else if (s.StartsWith('0')) s = s[1..];

        if (!SaudiMobileRegex().IsMatch(s)) return false;

        e164 = "+966" + s;
        return true;
    }

    private static string ToWesternDigits(string input)
    {
        var chars = input.ToCharArray();
        for (var i = 0; i < chars.Length; i++)
        {
            var c = chars[i];
            if (c is >= '٠' and <= '٩') chars[i] = (char)('0' + (c - '٠')); // أرقام عربية-هندية
            else if (c is >= '۰' and <= '۹') chars[i] = (char)('0' + (c - '۰')); // فارسية
        }
        return new string(chars);
    }
}
