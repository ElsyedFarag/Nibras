using System.Diagnostics;
using System.Text.Json;
using FluentValidation;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Authorization.Policy;
using Nibras.Application.Abstractions;
using Nibras.Application.Common;
using Nibras.Domain.Common;
using Serilog.Context;

namespace Nibras.Api.Infrastructure;

/// <summary>الشكل الموحد للأخطاء (الملحق د): statusCode / message / errors[] / traceId.</summary>
public static class ApiErrorWriter
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public static object Body(HttpContext ctx, int status, string message, IReadOnlyList<ApiErrorItem> errors) => new
    {
        statusCode = status,
        message,
        errors,
        traceId = Activity.Current?.Id ?? ctx.TraceIdentifier
    };

    public static Task WriteAsync(HttpContext ctx, int status, string code, string message, string? field = null) =>
        WriteAsync(ctx, status, message, [new ApiErrorItem(code, message, field)]);

    public static async Task WriteAsync(HttpContext ctx, int status, string message, IReadOnlyList<ApiErrorItem> errors, int? retryAfterSeconds = null)
    {
        if (ctx.Response.HasStarted) return;
        ctx.Response.StatusCode = status;
        if (retryAfterSeconds is > 0)
        {
            ctx.Response.Headers.RetryAfter = retryAfterSeconds.Value.ToString(System.Globalization.CultureInfo.InvariantCulture);
            await ctx.Response.WriteAsJsonAsync(new
            {
                statusCode = status, message, errors, retryAfterSeconds = retryAfterSeconds.Value,
                traceId = Activity.Current?.Id ?? ctx.TraceIdentifier
            }, Json);
            return;
        }
        await ctx.Response.WriteAsJsonAsync(Body(ctx, status, message, errors), Json);
    }

    public static string? CamelCase(string? name) =>
        string.IsNullOrEmpty(name) ? name : char.ToLowerInvariant(name[0]) + name[1..];
}

public sealed class CorrelationIdMiddleware(RequestDelegate next)
{
    public const string Header = "X-Correlation-Id";
    public const string ItemKey = "CorrelationId";

    public async Task InvokeAsync(HttpContext ctx)
    {
        var incoming = ctx.Request.Headers[Header].ToString();
        var id = IsSafe(incoming) ? incoming : Guid.NewGuid().ToString("N");

        ctx.Items[ItemKey] = id;
        ctx.Response.Headers[Header] = id;

        using (LogContext.PushProperty("CorrelationId", id))
            await next(ctx);
    }

    private static bool IsSafe(string v) =>
        v.Length is > 0 and <= 64 && v.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_');
}

public sealed class ExceptionHandlingMiddleware(RequestDelegate next, ILogger<ExceptionHandlingMiddleware> logger, OpsAlerter alerter)
{
    public async Task InvokeAsync(HttpContext ctx)
    {
        try
        {
            await next(ctx);
        }
        catch (AppException ex)
        {
            // يُسجَّل سبب الرفض (رسالة الخطأ فقط، بلا بيانات شخصية) لتسهيل تشخيص 409/422 أثناء التطوير
            if (ex.StatusCode >= 409)
                logger.LogWarning("Request rejected {Status} on {Method} {Path}: {Reason}", ex.StatusCode, ctx.Request.Method, ctx.Request.Path.Value, ex.Message);
            await ApiErrorWriter.WriteAsync(ctx, ex.StatusCode, ex.Message, ex.Errors, ex.RetryAfterSeconds);
        }
        catch (ValidationException ex)
        {
            var errors = ex.Errors
                .Select(e => new ApiErrorItem(ErrorCodes.ValidationFailed, e.ErrorMessage, ApiErrorWriter.CamelCase(e.PropertyName)))
                .ToList();
            await ApiErrorWriter.WriteAsync(ctx, 400, "مدخلات غير صالحة.", errors);
        }
        catch (InvalidStateTransitionException ex)
        {
            logger.LogWarning("Invalid state transition on {Method} {Path}: {Reason}", ctx.Request.Method, ctx.Request.Path.Value, ex.Message);
            await ApiErrorWriter.WriteAsync(ctx, 409, ErrorCodes.InvalidStateTransition, "لا يمكن تنفيذ هذا الإجراء لأن حالة الطلب تغيّرت. حدّث الصفحة وتحقق من حالته ثم حاول مجددًا.");
        }
        catch (OperationCanceledException) when (ctx.RequestAborted.IsCancellationRequested)
        {
            ctx.Response.StatusCode = 499; // العميل أغلق الاتصال
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Unhandled exception");
            var type = ex.GetType().Name;
            alerter.Notify("500:" + type + ":" + ctx.Request.Path.Value,
                "[نبراس] خطأ 500 غير متوقع",
                $"نوع الاستثناء: {type}\nالطلب: {ctx.Request.Method} {ctx.Request.Path.Value}\nمعرّف الارتباط: {ctx.Response.Headers["X-Correlation-Id"]}\nالوقت (UTC): {DateTime.UtcNow:O}\n\nابحث عن معرّف الارتباط في سجل التطبيق. لا يتضمن هذا البريد بيانات مستخدمين.");
            await ApiErrorWriter.WriteAsync(ctx, 500, ErrorCodes.InternalError, "حدث خطأ غير متوقع. حاول لاحقًا.");
        }
    }
}

public sealed class HttpCurrentUser(IHttpContextAccessor accessor) : ICurrentUser
{
    private HttpContext? Ctx => accessor.HttpContext;

    public Guid? UserId => Guid.TryParse(Ctx?.User.FindFirst("sub")?.Value, out var id) ? id : null;
    public Guid? SessionFamilyId => Guid.TryParse(Ctx?.User.FindFirst("sid")?.Value, out var id) ? id : null;
    public string? IpAddress => Ctx?.Connection.RemoteIpAddress?.ToString();

    public string? UserAgent
    {
        get
        {
            var ua = Ctx?.Request.Headers.UserAgent.ToString();
            return string.IsNullOrWhiteSpace(ua) ? null : ua;
        }
    }

    public string? CorrelationId => Ctx?.Items[CorrelationIdMiddleware.ItemKey] as string;
    public bool IsAdmin => Ctx?.User.IsInRole(Nibras.Domain.Identity.Roles.Admin) == true;
}

public sealed class RateLimitSettings
{
    public const string Section = "RateLimiting";
    public int AuthPermitPerMinute { get; set; } = 10;
    public int OtpPermitPer5Minutes { get; set; } = 5;
    public int GlobalPermitPerMinute { get; set; } = 300;
    public int SearchPermitPerMinute { get; set; } = 60;
}

/// <summary>يعيد 401/403 بالشكل الموحد بدل الاستجابات الفارغة الافتراضية.</summary>
public sealed class ApiAuthorizationResultHandler : IAuthorizationMiddlewareResultHandler
{
    public async Task HandleAsync(RequestDelegate next, HttpContext ctx, AuthorizationPolicy policy, PolicyAuthorizationResult result)
    {
        if (result.Challenged)
        {
            await ApiErrorWriter.WriteAsync(ctx, 401, ErrorCodes.Unauthenticated, "يلزم تسجيل الدخول.");
            return;
        }

        if (result.Forbidden)
        {
            await ApiErrorWriter.WriteAsync(ctx, 403, ErrorCodes.Forbidden, "غير مصرح لك بهذا الإجراء.");
            return;
        }

        await next(ctx);
    }
}

public static class Policies
{
    public const string Customer = "Customer";           // طالب أو ولي أمر
    public const string Participant = "Participant";     // أي طرف في حجز: طالب أو ولي أمر أو مدرس
    public const string Parent = "Parent";
    public const string Teacher = "Teacher";
    public const string Support = "Support";
    public const string TeacherReviewer = "TeacherReviewer";
    public const string Finance = "Finance";
    public const string FinanceStaff = "FinanceStaff";   // المالية أو المدير، مع مصادقة ثنائية
    public const string Admin = "Admin";
    public const string DisputeRead = "DisputeRead";       // قراءة النزاعات: الدعم أو المدير (ليرى المدير الاستئنافات)
    public const string TeacherReview = "TeacherReview"; // مراجع المدرسين أو المدير، مع مصادقة ثنائية
    public const string CatalogManage = "CatalogManage"; // المدير أو دور مخصص بصلاحية catalog.manage
    public const string AuditView = "AuditView";         // المدير أو دور مخصص بصلاحية audit.view
    public const string AccountSupport = "AccountSupport"; // الدعم أو المدير أو دور مخصص بصلاحية accounts.support
    public const string AccountManage = "AccountManage";   // المدير أو دور مخصص بصلاحية accounts.manage
    public const string DashboardView = "DashboardView"; // المدير أو دور مخصص بصلاحية dashboard.view
}
