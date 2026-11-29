using System.Text;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Nibras.Api.Infrastructure;
using Nibras.Application.Common;
using Nibras.Application.Payments;
using Nibras.Domain.Bookings;
using Nibras.Domain.Payments;
using Nibras.Domain.Teachers;

namespace Nibras.Api.Controllers;

// ───────────────────────── الدفع من جهة الطالب/ولي الأمر ─────────────────────────

[ApiController]
[Authorize(Policy = Policies.Customer)]
public sealed class PaymentsController(ISender mediator) : ControllerBase
{
    /// <summary>
    /// بدء دفع حجز بانتظار الدفع (FR-PAY-01). لا يستقبل مبلغًا ولا عملة: الخادم يحسبهما. ترويسة Idempotency-Key إلزامية.
    /// 201 لدفعة جديدة، 200 عند إعادة الطلب نفسه (النتيجة الأولى).
    /// </summary>
    [HttpPost("api/v1/bookings/{bookingId:guid}/payments")]
    public async Task<IActionResult> Create(Guid bookingId, [FromHeader(Name = "Idempotency-Key")] string? idempotencyKey, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(idempotencyKey))
            throw AppException.Validation("Idempotency-Key", "ترويسة Idempotency-Key مطلوبة.");

        var result = await mediator.Send(new CreateCheckoutCommand(bookingId, idempotencyKey), ct);
        return StatusCode(result.Replayed ? StatusCodes.Status200OK : StatusCodes.Status201Created, result.Payment);
    }

    /// <summary>الحالة المخزنة فقط. العودة من صفحة الدفع لا تُعد دليلًا على الدفع.</summary>
    [HttpGet("api/v1/payments/{id:guid}")]
    public async Task<IActionResult> Get(Guid id, CancellationToken ct) => Ok(await mediator.Send(new GetPaymentQuery(id), ct));

    /// <summary>استعلام من المزود عن دفعة معلقة لتغطية إشعار لم يصل (FR-PAY-02).</summary>
    [HttpPost("api/v1/payments/{id:guid}/sync")]
    public async Task<IActionResult> Sync(Guid id, CancellationToken ct) => Ok(await mediator.Send(new SyncPaymentCommand(id), ct));
}

// ───────────────────────── إشعارات المزود ─────────────────────────

[ApiController]
[AllowAnonymous] // الإشعار يُصادَق عليه بسر المزود لا بجلسة مستخدم
public sealed class PaymentWebhooksController(ISender mediator, ILogger<PaymentWebhooksController> logger) : ControllerBase
{
    private const int MaxBodyBytes = 64 * 1024;

    /// <summary>
    /// نقطة استقبال إشعارات الدفع (FR-PAY-02/03). تقرأ الجسم الخام وتسلّمه للتحقق قبل أي أثر.
    /// 200 للإشعار المعالج أو المكرر أو المتجاهَل ليتوقف المزود عن إعادة الإرسال؛ 401 لغير الصالح؛ 500 عند فشل المعالجة فيُعاد الإرسال.
    /// </summary>
    private static bool TryReadVerificationCode(string raw, out string code)
    {
        code = "";
        try
        {
            using var doc = System.Text.Json.JsonDocument.Parse(raw);
            var root = doc.RootElement;
            if (root.ValueKind != System.Text.Json.JsonValueKind.Object) return false;
            if (!root.TryGetProperty("type", out var t) || t.ValueKind != System.Text.Json.JsonValueKind.String
                || t.GetString() != "webhook_verification") return false;
            if (!root.TryGetProperty("data", out var d) || d.ValueKind != System.Text.Json.JsonValueKind.Object
                || !d.TryGetProperty("verification_code", out var c)) return false;
            var v = c.ValueKind == System.Text.Json.JsonValueKind.String ? c.GetString() : c.ToString();
            if (string.IsNullOrWhiteSpace(v) || v.Length > 12) return false;
            code = v;
            return true;
        }
        catch (System.Text.Json.JsonException) { return false; }
    }

    [HttpPost("api/v1/webhooks/payments/{provider}")]
    [RequestSizeLimit(MaxBodyBytes)]
    public async Task<IActionResult> Receive(string provider, CancellationToken ct)
    {
        using var ms = new MemoryStream();
        await Request.Body.CopyToAsync(ms, ct);
        var raw = Encoding.UTF8.GetString(ms.ToArray());

        // حدث التحقق من الـ webhook (لوحة Moyasar تطلب كودًا من 6 أرقام يصل إلى هذا العنوان نفسه): نسجّل الكود مرة في السجل ليقرأه المدير
        // ويدخله في اللوحة. الكود قصير العمر (30 دقيقة) ولا يمنح أي صلاحية. لا أثر آخر ولا معالجة.
        if (TryReadVerificationCode(raw, out var code))
        {
            logger.LogWarning("Moyasar webhook verification code: {Code} (valid ~30 minutes; enter it in the Moyasar dashboard).", code);
            return Ok(new { outcome = "verification_logged" });
        }

        var headers = Request.Headers.ToDictionary(h => h.Key, h => h.Value.ToString(), StringComparer.OrdinalIgnoreCase);
        var result = await mediator.Send(new ProcessWebhookCommand(provider, headers, raw), ct);
        return Ok(new { outcome = result.Outcome });
    }
}

// ───────────────────────── محفظة المدرس ─────────────────────────

public sealed record SaveBankAccountRequest(string HolderName, string Iban);

[ApiController]
[Route("api/v1/teacher/wallet")]
[Authorize(Policy = Policies.Teacher)]
public sealed class TeacherWalletController(ISender mediator) : ControllerBase
{
    [HttpGet]
    public async Task<IActionResult> Get(CancellationToken ct) => Ok(await mediator.Send(new WalletQuery(), ct));

    [HttpPut("bank-account")]
    public async Task<IActionResult> SaveBank(SaveBankAccountRequest r, CancellationToken ct) =>
        Ok(await mediator.Send(new SaveBankAccountCommand(r.HolderName, r.Iban), ct));

    [HttpPost("withdraw")]
    public async Task<IActionResult> Withdraw(CancellationToken ct) => Ok(await mediator.Send(new WithdrawCommand(), ct));
}

// ───────────────────────── مستحقات المدرس ─────────────────────────

[ApiController]
[Route("api/v1/teacher/earnings")]
[Authorize(Policy = Policies.Teacher)]
public sealed class TeacherEarningsController(ISender mediator) : ControllerBase
{
    [HttpGet]
    public async Task<IActionResult> Get([FromQuery] string? state, [FromQuery] DateOnly? from, [FromQuery] DateOnly? to, CancellationToken ct)
        => Ok(await mediator.Send(new TeacherEarningsQuery(state, from, to), ct));

    /// <summary>تصدير بنود الأرباح (بنفس الفلاتر) CSV للمدرس نفسه فقط.</summary>
    [HttpGet("export")]
    public async Task<IActionResult> Export([FromQuery] string? state, [FromQuery] DateOnly? from, [FromQuery] DateOnly? to, CancellationToken ct)
    {
        var e = await mediator.Send(new TeacherEarningsQuery(state, from, to), ct);
        return File(Nibras.Application.Admin.CsvWriter.ForTeacherEarnings(e), "text/csv; charset=utf-8", "nibras-earnings.csv");
    }
}

// ───────────────────────── الإدارة المالية (دور المالية أو المدير مع MFA) ─────────────────────────

public sealed record ManualRefundRequest(decimal Amount, string? Reason);
public sealed record RejectRefundRequest(string? Reason);
public sealed record CommissionRuleRequest(decimal Rate, LessonMode? AppliesTo, DateTime EffectiveFromUtc, DateTime? EffectiveToUtc, bool IsActive);
public sealed record CouponRequest(
    string Code, string? Description, Nibras.Domain.Coupons.CouponKind Kind, decimal Value, DateTime ValidFromUtc, DateTime? ValidToUtc,
    int? MaxRedemptions, int PerUserLimit, bool FirstBookingOnly, bool IsActive);
public sealed record BankReviewRequest(string? Note);

public sealed record TransitionPayoutRequest(PayoutAction Action, string? ProviderReference, string? Reason);

[ApiController]
[Route("api/v1/admin")]
[Authorize(Policy = Policies.FinanceStaff)]
public sealed class AdminFinanceController(ISender mediator) : ControllerBase
{
    [HttpGet("payments")]
    public async Task<IActionResult> Payments(
        [FromQuery] PaymentStatus? status, [FromQuery] Guid? bookingId, [FromQuery] bool? needsReview,
        [FromQuery] int? page, [FromQuery] int? pageSize, CancellationToken ct) =>
        Ok(await mediator.Send(new ListAdminPaymentsQuery(status, bookingId, needsReview, page, pageSize), ct));

    [HttpGet("refunds")]
    public async Task<IActionResult> Refunds(
        [FromQuery] RefundStatus? status, [FromQuery] Guid? paymentId, [FromQuery] int? page, [FromQuery] int? pageSize, CancellationToken ct) =>
        Ok(await mediator.Send(new ListRefundsQuery(status, paymentId, page, pageSize), ct));

    /// <summary>استرداد يدوي (كامل أو جزئي). ما فوق الحد المضبوط يحتاج معتمدًا ثانيًا مختلفًا (FR-PAY-13).</summary>
    [HttpPost("payments/{paymentId:guid}/refunds")]
    public async Task<IActionResult> CreateRefund(
        Guid paymentId, ManualRefundRequest r, [FromHeader(Name = "Idempotency-Key")] string? idempotencyKey, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(idempotencyKey))
            throw AppException.Validation("Idempotency-Key", "ترويسة Idempotency-Key مطلوبة.");
        return StatusCode(StatusCodes.Status201Created,
            await mediator.Send(new CreateManualRefundCommand(paymentId, r.Amount, r.Reason, idempotencyKey), ct));
    }

    [HttpPost("refunds/{id:guid}/approve")]
    public async Task<IActionResult> Approve(Guid id, CancellationToken ct) => Ok(await mediator.Send(new ApproveRefundCommand(id), ct));

    [HttpPost("refunds/{id:guid}/reject")]
    public async Task<IActionResult> Reject(Guid id, RejectRefundRequest r, CancellationToken ct) =>
        Ok(await mediator.Send(new RejectRefundCommand(id, r.Reason), ct));

    [HttpGet("commission-rules")]
    public async Task<IActionResult> Rules(CancellationToken ct) => Ok(await mediator.Send(new ListCommissionRulesQuery(), ct));

    [HttpPost("commission-rules")]
    public async Task<IActionResult> CreateRule(CommissionRuleRequest r, CancellationToken ct) =>
        StatusCode(StatusCodes.Status201Created,
            await mediator.Send(new UpsertCommissionRuleCommand(null, r.Rate, r.AppliesTo, r.EffectiveFromUtc, r.EffectiveToUtc, r.IsActive), ct));

    [HttpPut("commission-rules/{id:guid}")]
    public async Task<IActionResult> UpdateRule(Guid id, CommissionRuleRequest r, CancellationToken ct) =>
        Ok(await mediator.Send(new UpsertCommissionRuleCommand(id, r.Rate, r.AppliesTo, r.EffectiveFromUtc, r.EffectiveToUtc, r.IsActive), ct));

    /// <summary>كوبونات خصم تموّلها المنصة من عمولتها (لا يتجاوز الخصم عمولة الحجز ولا يتغير مستحق المدرس).</summary>
    [HttpGet("coupons")]
    public async Task<IActionResult> Coupons(CancellationToken ct) => Ok(await mediator.Send(new Nibras.Application.Coupons.ListCouponsQuery(), ct));

    [HttpPost("coupons")]
    public async Task<IActionResult> CreateCoupon(CouponRequest r, CancellationToken ct) =>
        StatusCode(StatusCodes.Status201Created, await mediator.Send(new Nibras.Application.Coupons.UpsertCouponCommand(
            null, r.Code, r.Description, r.Kind, r.Value, r.ValidFromUtc, r.ValidToUtc, r.MaxRedemptions, r.PerUserLimit, r.FirstBookingOnly, r.IsActive), ct));

    [HttpPut("coupons/{id:guid}")]
    public async Task<IActionResult> UpdateCoupon(Guid id, CouponRequest r, CancellationToken ct) =>
        Ok(await mediator.Send(new Nibras.Application.Coupons.UpsertCouponCommand(
            id, r.Code, r.Description, r.Kind, r.Value, r.ValidFromUtc, r.ValidToUtc, r.MaxRedemptions, r.PerUserLimit, r.FirstBookingOnly, r.IsActive), ct));

    [HttpGet("financial-report")]
    public async Task<IActionResult> Report([FromQuery] DateTime? from, [FromQuery] DateTime? to, CancellationToken ct) =>
        Ok(await mediator.Send(new FinancialReportQuery(from, to), ct));

    [HttpGet("payouts")]
    public async Task<IActionResult> Payouts(
        [FromQuery] PayoutStatus? status, [FromQuery] Guid? teacherId, [FromQuery] int? page, [FromQuery] int? pageSize, CancellationToken ct) =>
        Ok(await mediator.Send(new ListPayoutsQuery(status, teacherId, page, pageSize), ct));

    /// <summary>يولّد سجلات مستحقات معلقة داخليًا. لا يحوّل أموالًا؛ التحويل الفعلي خارج المنصة حتى اعتماد خدمة التسوية.</summary>
    [HttpPost("payouts/generate")]
    public async Task<IActionResult> GeneratePayouts(CancellationToken ct) => Ok(await mediator.Send(new GeneratePayoutsCommand(), ct));

    /// <summary>IBAN كامل لدفعة واحدة (للمالية فقط، ويُسجَّل الاطلاع).</summary>
    [HttpGet("payouts/{id:guid}/bank-details")]
    public async Task<IActionResult> PayoutBank(Guid id, CancellationToken ct) => Ok(await mediator.Send(new PayoutBankDetailsQuery(id), ct));

    /// <summary>CSV لدفعات حالة معيّنة (الافتراضي المعلّقة) للتحويل الجماعي من البنك.</summary>
    [HttpGet("payouts/export")]
    public async Task<IActionResult> ExportPayouts([FromQuery] PayoutStatus? status, CancellationToken ct) =>
        File(await mediator.Send(new PayoutsExportQuery(status), ct), "text/csv; charset=utf-8", "nibras-payouts.csv");

    // ── توثيق الحسابات البنكية للمدرسين قبل أول تحويل ──
    [HttpGet("bank-accounts")]
    public async Task<IActionResult> BankAccounts([FromQuery] BankVerificationStatus? status, CancellationToken ct) =>
        Ok(await mediator.Send(new ListBankAccountsQuery(status), ct));

    [HttpGet("bank-accounts/{teacherId:guid}/details")]
    public async Task<IActionResult> BankAccountDetails(Guid teacherId, CancellationToken ct) =>
        Ok(await mediator.Send(new BankAccountDetailsQuery(teacherId), ct));

    [HttpPost("bank-accounts/{teacherId:guid}/verify")]
    public async Task<IActionResult> VerifyBank(Guid teacherId, BankReviewRequest r, CancellationToken ct) =>
        Ok(await mediator.Send(new VerifyBankAccountCommand(teacherId, r.Note), ct));

    [HttpPost("bank-accounts/{teacherId:guid}/reject")]
    public async Task<IActionResult> RejectBank(Guid teacherId, BankReviewRequest r, CancellationToken ct)
    {
        await mediator.Send(new RejectBankAccountCommand(teacherId, r.Note), ct);
        return NoContent();
    }

    [HttpPost("payouts/{id:guid}/transition")]
    public async Task<IActionResult> Transition(Guid id, TransitionPayoutRequest r, CancellationToken ct) =>
        Ok(await mediator.Send(new TransitionPayoutCommand(id, r.Action, r.ProviderReference, r.Reason), ct));

    [HttpGet("reconciliation")]
    public async Task<IActionResult> Reconciliations([FromQuery] int? page, [FromQuery] int? pageSize, CancellationToken ct) =>
        Ok(await mediator.Send(new ListReconciliationRunsQuery(page, pageSize), ct));

    [HttpPost("reconciliation/{date}")]
    public async Task<IActionResult> Reconcile(string date, CancellationToken ct)
    {
        if (!DateOnly.TryParseExact(date, "yyyy-MM-dd", out var d))
            throw AppException.Validation("date", "التاريخ بالصيغة yyyy-MM-dd.");
        return Ok(await mediator.Send(new RunReconciliationCommand(d), ct));
    }
}
