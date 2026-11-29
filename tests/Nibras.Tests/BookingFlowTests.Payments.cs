using System.Net;
using System.Text;
using System.Text.Json;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Nibras.Application.Payments;
using Nibras.Domain.Bookings;
using Nibras.Domain.Identity;
using Nibras.Domain.Payments;
using Nibras.Infrastructure.Persistence;

namespace Nibras.Tests;

/// <summary>
/// المرحلة 5: الدفع والعمولة والدفتر والاسترداد، على FakePaymentGateway وSQLite في الذاكرة.
/// هذه الاختبارات تثبت منطق المنصة تجاه مزود «كما تفهمه الوثائق»، ولا تثبت أن تكامل Moyasar الحقيقي يعمل (يلزم Sandbox فعلي).
/// ملاحظة: مثيل الاختبار يشارك FakePaymentGateway مع بقية اختبارات الفئة، فكل اختبار يتعامل مع فواتيره الخاصة فقط.
/// </summary>
public sealed partial class BookingFlowTests
{
    private sealed record PayCtx(TeacherCtx Teacher, string Student, Guid BookingId);

    private async Task<PayCtx> PayableBooking(decimal price = 120m)
    {
        var t = await TeacherWithSlots(price);
        var student = await RegisterLogin("Student");
        var id = (await Json(await Book(student, t))).GetProperty("id").GetGuid();
        (await _client.SendAsync(Req(HttpMethod.Post, $"/api/v1/bookings/{id}/accept", t.Token))).EnsureSuccessStatusCode();
        return new PayCtx(t, student, id);
    }

    private Task<HttpResponseMessage> Checkout(string token, Guid bookingId, string? key = null) =>
        _client.SendAsync(Req(HttpMethod.Post, $"/api/v1/bookings/{bookingId}/payments", token, null, key ?? Guid.NewGuid().ToString("N")));

    private async Task<Guid> StartCheckout(PayCtx c, string? key = null)
    {
        var r = await Checkout(c.Student, c.BookingId, key);
        r.IsSuccessStatusCode.Should().BeTrue();
        return (await Json(r)).GetProperty("id").GetGuid();
    }

    private Task<HttpResponseMessage> Webhook(string body, string provider = "Fake") =>
        _client.PostAsync($"/api/v1/webhooks/payments/{provider}", new StringContent(body, Encoding.UTF8, "application/json"));

    private async Task<T> Db<T>(Func<NibrasDbContext, Task<T>> f)
    {
        using var scope = factory.Services.CreateScope();
        return await f(scope.ServiceProvider.GetRequiredService<NibrasDbContext>());
    }

    private Task<Payment> PaymentRow(Guid id) => Db(d => d.Payments.AsNoTracking().SingleAsync(p => p.Id == id));
    private async Task<string> InvoiceOf(Guid paymentId) => (await PaymentRow(paymentId)).ProviderReference!;

    private Task<BookingStatus> BookingStatusOf(Guid id) =>
        Db(async d => (await d.Bookings.AsNoTracking().SingleAsync(b => b.Id == id)).Status);

    /// <summary>العميل يدفع فاتورة الدفعة لدى المزود ثم يصل إشعار payment_paid.</summary>
    private async Task<string> PayAndNotify(Guid paymentId, string? eventId = null)
    {
        var providerPaymentId = factory.Fake.SimulatePay(await InvoiceOf(paymentId));
        var resp = await Webhook(factory.Fake.BuildWebhook(eventId ?? Guid.NewGuid().ToString("N"), "payment_paid", providerPaymentId));
        resp.StatusCode.Should().Be(HttpStatusCode.OK);
        return providerPaymentId;
    }

    private async Task<PayCtx> PaidBooking(decimal price = 120m)
    {
        var c = await PayableBooking(price);
        var paymentId = await StartCheckout(c);
        await PayAndNotify(paymentId);
        (await BookingStatusOf(c.BookingId)).Should().Be(BookingStatus.Confirmed);
        return c;
    }

    private async Task<Guid> HeldPaymentOf(Guid bookingId) =>
        await Db(async d => (await d.Payments.AsNoTracking().Where(p => p.BookingId == bookingId && !p.IsDuplicate
            && (p.Status == PaymentStatus.Succeeded || p.Status == PaymentStatus.PartiallyRefunded || p.Status == PaymentStatus.Refunded)).SingleAsync()).Id);

    /// <summary>كل معاملة دفتر متوازنة (مدين = دائن)، وكل أطرافها أحادية الجانب.</summary>
    private async Task AssertLedgerBalanced()
    {
        var entries = await Db(d => d.LedgerEntries.AsNoTracking().ToListAsync());
        foreach (var g in entries.GroupBy(e => e.TransactionId))
            g.Sum(e => e.Debit).Should().Be(g.Sum(e => e.Credit), "every ledger transaction must balance");
        entries.Should().OnlyContain(e => (e.Debit == 0m) != (e.Credit == 0m));
    }

    /// <summary>صافي حساب لحجز (مدين − دائن).</summary>
    private async Task<decimal> NetDebit(string accountCode, Guid bookingId) => await Db(async d =>
    {
        var id = (await d.LedgerAccounts.AsNoTracking().SingleAsync(a => a.Code == accountCode)).Id;
        var rows = await d.LedgerEntries.AsNoTracking().Where(e => e.AccountId == id && e.BookingId == bookingId).ToListAsync();
        return rows.Sum(e => e.Debit - e.Credit);
    });

    private async Task<int> LedgerTxCount(Guid bookingId) =>
        await Db(d => d.LedgerTransactions.AsNoTracking().CountAsync(t => t.BookingId == bookingId));

    private string StaffAs(string role) => Staff(role);

    /// <summary>يضبط بدء الحصة بعد مدة محددة من الآن لجعل نسبة الاسترداد حتمية (لا ساعة وهمية في مصنع التكامل).</summary>
    private async Task SetBookingStartIn(Guid bookingId, TimeSpan from)
    {
        await Db(async d =>
        {
            var b = await d.Bookings.SingleAsync(x => x.Id == bookingId);
            b.StartUtc = DateTime.UtcNow.Add(from);
            b.EndUtc = b.StartUtc.AddMinutes(60);
            await d.SaveChangesAsync();
            return 0;
        });
    }

    private async Task<JsonElement> CreateManualRefund(string staff, Guid paymentId, decimal amount, string key, string reason = "تعويض")
    {
        var r = await _client.SendAsync(Req(HttpMethod.Post, $"/api/v1/admin/payments/{paymentId}/refunds", staff, new { amount, reason }, key));
        r.StatusCode.Should().Be(HttpStatusCode.Created);
        return await Json(r);
    }

    // ───────── بدء الدفع (FR-PAY-01) ─────────

    [Fact]
    public async Task Checkout_amount_comes_from_the_server_and_requests_are_idempotent()
    {
        var c = await PayableBooking(120m);
        var key = Guid.NewGuid().ToString("N");

        var first = await Checkout(c.Student, c.BookingId, key);
        first.StatusCode.Should().Be(HttpStatusCode.Created);
        var p = await Json(first);
        p.GetProperty("amount").GetDecimal().Should().Be(120m);
        p.GetProperty("currency").GetString().Should().Be("SAR");
        p.GetProperty("status").GetString().Should().Be("Pending");
        p.GetProperty("checkoutUrl").GetString().Should().StartWith("https://");
        var id = p.GetProperty("id").GetGuid();

        // نفس المفتاح: النتيجة الأولى دون نداء ثانٍ للمزود
        var calls = factory.Fake.CheckoutCalls;
        var replay = await Checkout(c.Student, c.BookingId, key);
        replay.StatusCode.Should().Be(HttpStatusCode.OK);
        (await Json(replay)).GetProperty("id").GetGuid().Should().Be(id);

        // مفتاح جديد لنفس الحجز مع دفعة معلقة صالحة: تُعاد المعلقة ولا تُنشأ ثانية
        var other = await Checkout(c.Student, c.BookingId);
        other.StatusCode.Should().Be(HttpStatusCode.OK);
        (await Json(other)).GetProperty("id").GetGuid().Should().Be(id);
        factory.Fake.CheckoutCalls.Should().Be(calls);

        // المفتاح نفسه لحجز آخر = تعارض
        var c2 = await PayableBooking();
        var clash = await Checkout(c2.Student, c2.BookingId, key);
        (await Db(d => d.Payments.CountAsync(x => x.IdempotencyKey == key))).Should().Be(1);
        clash.StatusCode.Should().Be(HttpStatusCode.Conflict);
    }

    [Fact]
    public async Task Checkout_requires_key_ownership_and_a_payable_booking()
    {
        var c = await PayableBooking();

        (await _client.SendAsync(Req(HttpMethod.Post, $"/api/v1/bookings/{c.BookingId}/payments", c.Student)))
            .StatusCode.Should().Be(HttpStatusCode.BadRequest);                                   // لا Idempotency-Key

        var stranger = await RegisterLogin("Student");
        (await Checkout(stranger, c.BookingId)).StatusCode.Should().Be(HttpStatusCode.NotFound);  // IDOR
        (await Checkout(c.Teacher.Token, c.BookingId)).StatusCode.Should().Be(HttpStatusCode.Forbidden);

        // حجز لم يقبله المدرس بعد ليس قابلًا للدفع
        var t = await TeacherWithSlots();
        var s = await RegisterLogin("Student");
        var pending = (await Json(await Book(s, t))).GetProperty("id").GetGuid();
        var notPayable = await Checkout(s, pending);
        notPayable.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await ErrorCode(notPayable)).Should().Be("BOOKING_NOT_PAYABLE");
    }

    [Fact]
    public async Task Provider_failure_on_checkout_returns_503_and_leaves_the_booking_payable()
    {
        var c = await PayableBooking();
        factory.Fake.FailNextCheckout = true;

        var failed = await Checkout(c.Student, c.BookingId);
        failed.StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable);
        (await ErrorCode(failed)).Should().Be("PAYMENT_PROVIDER_ERROR");
        (await BookingStatusOf(c.BookingId)).Should().Be(BookingStatus.PendingPayment);

        (await Checkout(c.Student, c.BookingId)).StatusCode.Should().Be(HttpStatusCode.Created); // المحاولة التالية تنجح
    }

    // ───────── النجاح والعودة من صفحة الدفع (FR-PAY-02) ─────────

    [Fact]
    public async Task Returning_from_the_checkout_page_does_not_mark_paid_until_the_provider_confirms()
    {
        var c = await PayableBooking();
        var paymentId = await StartCheckout(c);

        factory.Fake.SimulatePay(await InvoiceOf(paymentId)); // العميل دفع لكن لم يصل إشعار

        var viewed = await Json(await _client.SendAsync(Req(HttpMethod.Get, $"/api/v1/payments/{paymentId}", c.Student)));
        viewed.GetProperty("status").GetString().Should().Be("Pending");
        (await BookingStatusOf(c.BookingId)).Should().Be(BookingStatus.PendingPayment);

        // استعلام رسمي من المزود يحسم الحالة
        var synced = await Json(await _client.SendAsync(Req(HttpMethod.Post, $"/api/v1/payments/{paymentId}/sync", c.Student)));
        synced.GetProperty("status").GetString().Should().Be("Succeeded");
        (await BookingStatusOf(c.BookingId)).Should().Be(BookingStatus.Confirmed);

        // الحالة يجب أن تُحفظ في القاعدة فعلًا (لا في الاستجابة فقط): كان تتبّع الكيان يضيع فتبقى الدفعة Pending
        var stored = await PaymentRow(paymentId);
        stored.Status.Should().Be(PaymentStatus.Succeeded);
        stored.PaidAtUtc.Should().NotBeNull();
        await AssertLedgerBalanced();
    }

    [Fact]
    public async Task Paid_webhook_confirms_the_booking_and_posts_a_balanced_ledger_entry()
    {
        var c = await PayableBooking(120m);
        var paymentId = await StartCheckout(c);
        await PayAndNotify(paymentId);

        var p = await PaymentRow(paymentId);
        p.Status.Should().Be(PaymentStatus.Succeeded);
        p.PaidAtUtc.Should().NotBeNull();
        p.ProviderPaymentId.Should().NotBeNullOrEmpty();
        (await BookingStatusOf(c.BookingId)).Should().Be(BookingStatus.Confirmed);

        (await NetDebit(LedgerCodes.ProviderClearing, c.BookingId)).Should().Be(120m);
        (await NetDebit(LedgerCodes.FundsHeld, c.BookingId)).Should().Be(-120m);
        await AssertLedgerBalanced();

        // حالة الدفع محفوظة بتاريخ لا يُعدَّل
        (await Db(d => d.PaymentStatusHistory.AsNoTracking().CountAsync(h => h.PaymentId == paymentId))).Should().BeGreaterThanOrEqualTo(2);
    }

    [Fact]
    public async Task Already_paid_booking_cannot_start_another_payment()
    {
        var c = await PaidBooking();
        var again = await Checkout(c.Student, c.BookingId);
        again.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await ErrorCode(again)).Should().Be("PAYMENT_ALREADY_COMPLETED");
    }

    // ───────── الإشعارات: التوقيع والتكرار والترتيب (FR-PAY-02/03) ─────────

    [Fact]
    public async Task Webhook_with_a_wrong_secret_or_a_malformed_body_is_rejected_without_any_effect()
    {
        var c = await PayableBooking();
        var paymentId = await StartCheckout(c);
        var pp = factory.Fake.SimulatePay(await InvoiceOf(paymentId));
        var eventId = Guid.NewGuid().ToString("N");

        var forged = await Webhook(factory.Fake.BuildWebhook(eventId, "payment_paid", pp, secretOverride: "not-the-secret"));
        forged.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        (await ErrorCode(forged)).Should().Be("WEBHOOK_INVALID");

        (await Webhook("{ not json")).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        (await Webhook("{\"id\":\"x\",\"type\":\"payment_paid\"}")).StatusCode.Should().Be(HttpStatusCode.Unauthorized); // بلا secret_token

        (await Db(d => d.PaymentWebhookEvents.CountAsync(e => e.EventId == eventId))).Should().Be(0); // لم يُسجَّل شيء
        (await PaymentRow(paymentId)).Status.Should().Be(PaymentStatus.Pending);
        (await BookingStatusOf(c.BookingId)).Should().Be(BookingStatus.PendingPayment);
        (await Webhook(factory.Fake.BuildWebhook("e", "payment_paid", pp), provider: "Unknown")).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Duplicate_webhook_is_processed_once_and_a_new_event_for_the_same_payment_changes_nothing()
    {
        var c = await PayableBooking();
        var paymentId = await StartCheckout(c);
        var pp = factory.Fake.SimulatePay(await InvoiceOf(paymentId));
        var eventId = Guid.NewGuid().ToString("N");
        var body = factory.Fake.BuildWebhook(eventId, "payment_paid", pp);

        var first = await Json(await Webhook(body));
        first.GetProperty("outcome").GetString().Should().Be("processed");
        var second = await Json(await Webhook(body));
        second.GetProperty("outcome").GetString().Should().Be("duplicate");

        (await Db(d => d.PaymentWebhookEvents.CountAsync(e => e.EventId == eventId))).Should().Be(1);
        (await LedgerTxCount(c.BookingId)).Should().Be(1);

        // إشعار آخر بمعرّف مختلف لنفس الدفعة (مثلًا payment_captured): لا قيد مالي جديد
        (await Webhook(factory.Fake.BuildWebhook(Guid.NewGuid().ToString("N"), "payment_captured", pp))).StatusCode.Should().Be(HttpStatusCode.OK);
        (await LedgerTxCount(c.BookingId)).Should().Be(1);
        (await PaymentRow(paymentId)).Status.Should().Be(PaymentStatus.Succeeded);
        await AssertLedgerBalanced();
    }

    [Fact]
    public async Task Unknown_payment_and_unsupported_event_types_are_acknowledged_and_ignored()
    {
        var req = new CheckoutRequest(Guid.NewGuid(), Guid.NewGuid(), 10_000, "SAR", "x", DateTime.UtcNow.AddHours(1), "https://a.invalid", "https://b.invalid");
        var foreign = await factory.Fake.CreateCheckoutAsync(req, CancellationToken.None);
        var pp = factory.Fake.SimulatePay(foreign.ProviderReference);

        var eventId = Guid.NewGuid().ToString("N");
        var unknown = await Json(await Webhook(factory.Fake.BuildWebhook(eventId, "payment_paid", pp)));
        unknown.GetProperty("outcome").GetString().Should().Be("ignored");
        (await Db(d => d.PaymentWebhookEvents.AsNoTracking().SingleAsync(e => e.EventId == eventId))).ProcessingStatus
            .Should().Be(WebhookProcessingStatus.Ignored);

        var other = await Json(await Webhook(factory.Fake.BuildWebhook(Guid.NewGuid().ToString("N"), "card_auth_authenticated", pp)));
        other.GetProperty("outcome").GetString().Should().Be("ignored");
    }

    [Fact]
    public async Task Failed_payment_keeps_the_booking_payable_and_a_late_success_of_the_first_attempt_still_confirms_it()
    {
        var c = await PayableBooking();
        var first = await StartCheckout(c);

        var failedAttempt = factory.Fake.SimulateFailedAttempt(await InvoiceOf(first));
        (await Webhook(factory.Fake.BuildWebhook(Guid.NewGuid().ToString("N"), "payment_faild", failedAttempt))).StatusCode.Should().Be(HttpStatusCode.OK);

        (await PaymentRow(first)).Status.Should().Be(PaymentStatus.Failed);
        (await BookingStatusOf(c.BookingId)).Should().Be(BookingStatus.PendingPayment);

        var second = await StartCheckout(c); // محاولة جديدة بدفعة جديدة
        second.Should().NotBe(first);

        // نجاح متأخر/خارج الترتيب لفاتورة الدفعة الأولى
        await PayAndNotify(first);
        (await PaymentRow(first)).Status.Should().Be(PaymentStatus.Succeeded);
        (await PaymentRow(first)).ProviderPaymentId.Should().NotBe(failedAttempt); // معرّف المحاولة الدافعة هو المرجع
        (await PaymentRow(second)).Status.Should().Be(PaymentStatus.Cancelled);
        (await BookingStatusOf(c.BookingId)).Should().Be(BookingStatus.Confirmed);
        await AssertLedgerBalanced();
    }

    [Fact]
    public async Task Voided_payment_is_cancelled_and_never_confirms_the_booking()
    {
        var c = await PayableBooking();
        var paymentId = await StartCheckout(c);
        var pp = factory.Fake.SimulateInitiated(await InvoiceOf(paymentId));
        factory.Fake.SimulateStatus(pp, ProviderPaymentStatus.Voided);

        (await Webhook(factory.Fake.BuildWebhook(Guid.NewGuid().ToString("N"), "payment_voided", pp))).StatusCode.Should().Be(HttpStatusCode.OK);
        (await PaymentRow(paymentId)).Status.Should().Be(PaymentStatus.Cancelled);
        (await BookingStatusOf(c.BookingId)).Should().Be(BookingStatus.PendingPayment);
        (await LedgerTxCount(c.BookingId)).Should().Be(0);
    }

    [Fact]
    public async Task Amount_or_currency_mismatch_is_rejected_and_flagged_for_review()
    {
        var c = await PayableBooking(120m);
        var paymentId = await StartCheckout(c);
        var pp = factory.Fake.SimulatePay(await InvoiceOf(paymentId), amountMinorOverride: 10_000); // 100 بدل 120

        var resp = await Json(await Webhook(factory.Fake.BuildWebhook(Guid.NewGuid().ToString("N"), "payment_paid", pp)));
        resp.GetProperty("outcome").GetString().Should().Be("rejected");

        var p = await PaymentRow(paymentId);
        p.Status.Should().Be(PaymentStatus.Pending);
        p.NeedsReview.Should().BeTrue();
        (await BookingStatusOf(c.BookingId)).Should().Be(BookingStatus.PendingPayment);
        (await LedgerTxCount(c.BookingId)).Should().Be(0);
    }

    [Fact]
    public async Task A_second_payment_for_an_already_paid_booking_is_refunded_automatically()
    {
        var c = await PayableBooking(120m);
        var a = await StartCheckout(c);
        var failedAttempt = factory.Fake.SimulateFailedAttempt(await InvoiceOf(a));
        await Webhook(factory.Fake.BuildWebhook(Guid.NewGuid().ToString("N"), "payment_faild", failedAttempt));
        var b = await StartCheckout(c);

        await PayAndNotify(b);                                  // B يؤكد الحجز
        var lateProviderPayment = await PayAndNotify(a);        // A تصل متأخرة: المال وصل مرتين

        var rowA = await PaymentRow(a);
        rowA.IsDuplicate.Should().BeTrue();
        rowA.NeedsReview.Should().BeTrue();
        rowA.Status.Should().Be(PaymentStatus.Refunded);
        factory.Fake.RefundedMinorOf(lateProviderPayment).Should().Be(12_000);

        var refund = await Db(d => d.Refunds.AsNoTracking().SingleAsync(r => r.PaymentId == a));
        refund.Kind.Should().Be(RefundKind.DuplicatePayment);
        refund.Status.Should().Be(RefundStatus.Succeeded);

        (await BookingStatusOf(c.BookingId)).Should().Be(BookingStatus.Confirmed);
        (await HeldPaymentOf(c.BookingId)).Should().Be(b);       // دفعة واحدة فقط تحمل الحجز
        (await NetDebit(LedgerCodes.ProviderClearing, c.BookingId)).Should().Be(120m);
        (await NetDebit(LedgerCodes.FundsHeld, c.BookingId)).Should().Be(-120m);
        await AssertLedgerBalanced();
    }

    // ───────── قيود قاعدة البيانات ─────────

    [Fact]
    public async Task Database_rejects_a_second_pending_or_a_second_money_holding_payment_for_the_same_booking()
    {
        var c = await PayableBooking();
        var now = DateTime.UtcNow;

        Payment New(string key) => new()
        {
            BookingId = c.BookingId, Provider = "Fake", Amount = 120m, IdempotencyKey = key, ExpiresAtUtc = now.AddMinutes(30),
            CreatedAtUtc = now, UpdatedAtUtc = now
        };

        await Db(async d => { d.Payments.Add(New("k-pending-1")); await d.SaveChangesAsync(); return 0; });
        Func<Task> secondPending = async () => await Db(async d => { d.Payments.Add(New("k-pending-2")); await d.SaveChangesAsync(); return 0; });
        await secondPending.Should().ThrowAsync<DbUpdateException>();

        // دفعتان تحملان المال (غير مكررتين) لحجز واحد
        await Db(async d =>
        {
            var p = await d.Payments.SingleAsync(x => x.IdempotencyKey == "k-pending-1");
            p.MoveTo(PaymentStatus.Succeeded, "test", now);
            await d.SaveChangesAsync();
            return 0;
        });
        Func<Task> secondHeld = async () => await Db(async d =>
        {
            var p = New("k-held-2");
            p.MoveTo(PaymentStatus.Succeeded, "test", now);
            d.Payments.Add(p);
            await d.SaveChangesAsync();
            return 0;
        });
        await secondHeld.Should().ThrowAsync<DbUpdateException>();
    }

    [Fact]
    public async Task Ledger_commission_and_payment_history_are_append_only()
    {
        var c = await PaidBooking();
        Func<Task> editLedger = async () => await Db(async d =>
        {
            var e = await d.LedgerEntries.FirstAsync(x => x.BookingId == c.BookingId);
            e.Debit += 1m;
            await d.SaveChangesAsync();
            return 0;
        });
        await editLedger.Should().ThrowAsync<InvalidOperationException>();

        Func<Task> deleteHistory = async () => await Db(async d =>
        {
            d.PaymentStatusHistory.Remove(await d.PaymentStatusHistory.FirstAsync());
            await d.SaveChangesAsync();
            return 0;
        });
        await deleteHistory.Should().ThrowAsync<InvalidOperationException>();
    }

    // ───────── العمولة وصافي المدرس (FR-PAY-04/05) ─────────

    [Fact]
    public async Task Completed_lesson_recognizes_commission_and_teacher_net_once_with_a_rate_snapshot()
    {
        var c = await PaidBooking(120m);

        var snapshot = await Db(async d => (await d.Bookings.AsNoTracking().SingleAsync(b => b.Id == c.BookingId)).CommissionRateSnapshot);
        snapshot.Should().Be(0.15m);

        await MoveBookingToNow(c.BookingId);
        (await _client.SendAsync(Req(HttpMethod.Post, $"/api/v1/bookings/{c.BookingId}/start", c.Teacher.Token, new { startCode = "" }))).EnsureSuccessStatusCode();
        (await _client.SendAsync(Req(HttpMethod.Post, $"/api/v1/bookings/{c.BookingId}/complete", c.Teacher.Token))).EnsureSuccessStatusCode();
        (await LedgerTxCount(c.BookingId)).Should().Be(1);                                         // لا أثر مالي قبل تأكيد الاكتمال

        (await _client.SendAsync(Req(HttpMethod.Post, $"/api/v1/bookings/{c.BookingId}/confirm-completion", c.Student))).EnsureSuccessStatusCode();

        var tx = await Db(d => d.CommissionTransactions.AsNoTracking().SingleAsync(t => t.BookingId == c.BookingId));
        tx.GrossAmount.Should().Be(120m);
        tx.CommissionAmount.Should().Be(18m);
        tx.TeacherAmount.Should().Be(102m);
        tx.RateSnapshot.Should().Be(0.15m);
        tx.Kind.Should().Be(RecognitionKind.Completed);

        (await NetDebit(LedgerCodes.FundsHeld, c.BookingId)).Should().Be(0m);
        (await NetDebit(LedgerCodes.TeacherPayable, c.BookingId)).Should().Be(-102m);
        (await NetDebit(LedgerCodes.CommissionRevenue, c.BookingId)).Should().Be(-18m);
        await AssertLedgerBalanced();

        // تأكيد ثانٍ لا يكرر الأثر
        (await _client.SendAsync(Req(HttpMethod.Post, $"/api/v1/bookings/{c.BookingId}/confirm-completion", c.Student))).StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await Db(d => d.CommissionTransactions.CountAsync(t => t.BookingId == c.BookingId))).Should().Be(1);

        var earnings = await Json(await _client.SendAsync(Req(HttpMethod.Get, "/api/v1/teacher/earnings", c.Teacher.Token)));
        earnings.GetProperty("items").GetArrayLength().Should().Be(1);
        earnings.GetProperty("items")[0].GetProperty("amount").GetDecimal().Should().Be(102m);
        (await _client.SendAsync(Req(HttpMethod.Get, "/api/v1/teacher/earnings", c.Student))).StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task Changing_the_commission_rule_later_does_not_change_an_existing_booking()
    {
        var c = await PayableBooking(120m);
        var finance = StaffAs(Roles.Finance);

        var created = await _client.SendAsync(Req(HttpMethod.Post, "/api/v1/admin/commission-rules", finance, new
        {
            rate = 0.20m, appliesTo = (string?)null, effectiveFromUtc = DateTime.UtcNow.AddMinutes(-1), effectiveToUtc = (DateTime?)null, isActive = true
        }));
        created.StatusCode.Should().Be(HttpStatusCode.Created);

        var snapshot = await Db(async d => (await d.Bookings.AsNoTracking().SingleAsync(b => b.Id == c.BookingId)).CommissionRateSnapshot);
        snapshot.Should().Be(0.15m); // لقطة وقت الحجز (قبل تغيير القاعدة)

        var later = await PayableBooking(120m);
        (await Db(async d => (await d.Bookings.AsNoTracking().SingleAsync(b => b.Id == later.BookingId)).CommissionRateSnapshot)).Should().Be(0.20m);

        // قاعدة متداخلة مرفوضة
        var overlap = await _client.SendAsync(Req(HttpMethod.Post, "/api/v1/admin/commission-rules", finance, new
        {
            rate = 0.10m, appliesTo = (string?)null, effectiveFromUtc = DateTime.UtcNow, effectiveToUtc = (DateTime?)null, isActive = true
        }));
        overlap.StatusCode.Should().NotBe(HttpStatusCode.Created);

        // نعطّل القاعدة الجديدة كي لا تتأثر بقية الاختبارات في المثيل المشترك
        var rules = await Json(await _client.SendAsync(Req(HttpMethod.Get, "/api/v1/admin/commission-rules", finance)));
        var id = rules.EnumerateArray().First(r => r.GetProperty("rate").GetDecimal() == 0.20m).GetProperty("id").GetGuid();
        (await _client.SendAsync(Req(HttpMethod.Put, $"/api/v1/admin/commission-rules/{id}", finance, new
        {
            rate = 0.20m, appliesTo = (string?)null, effectiveFromUtc = DateTime.UtcNow.AddMinutes(-1), effectiveToUtc = (DateTime?)null, isActive = false
        }))).EnsureSuccessStatusCode();
    }

    // ───────── الاسترداد (FR-PAY-07/13) ─────────

    [Fact]
    public async Task Cancelling_a_paid_booking_refunds_the_policy_amount_at_the_provider_and_balances_the_ledger()
    {
        var c = await PaidBooking(120m);
        await SetBookingStartIn(c.BookingId, TimeSpan.FromDays(3)); // أكثر من 24 ساعة: استرداد كامل
        var pp = (await PaymentRow(await HeldPaymentOf(c.BookingId))).ProviderPaymentId!;

        var preview = await Json(await _client.SendAsync(Req(HttpMethod.Get, $"/api/v1/bookings/{c.BookingId}/cancellation-preview", c.Student)));
        var expected = preview.GetProperty("totalRefund").GetDecimal();
        expected.Should().Be(120m);

        (await _client.SendAsync(Req(HttpMethod.Post, $"/api/v1/bookings/{c.BookingId}/cancel", c.Student, new { reason = "ظرف" }))).EnsureSuccessStatusCode();

        var refund = await Db(d => d.Refunds.AsNoTracking().SingleAsync(r => r.BookingId == c.BookingId));
        refund.Amount.Should().Be(expected);
        refund.Kind.Should().Be(RefundKind.Policy);
        refund.Status.Should().Be(RefundStatus.Succeeded);
        refund.ProviderReference.Should().NotBeNullOrEmpty();
        factory.Fake.RefundedMinorOf(pp).Should().Be((long)(expected * 100m));

        var payment = await PaymentRow(await HeldPaymentOf(c.BookingId));
        payment.RefundedAmount.Should().Be(expected);
        payment.Status.Should().Be(expected >= 120m ? PaymentStatus.Refunded : PaymentStatus.PartiallyRefunded);
        (await NetDebit(LedgerCodes.ProviderClearing, c.BookingId)).Should().Be(120m - expected);
        await AssertLedgerBalanced();
    }

    [Fact]
    public async Task Late_student_cancellation_refunds_half_and_recognizes_the_retained_half_for_the_teacher()
    {
        var c = await PaidBooking(120m);
        await SetBookingStartIn(c.BookingId, TimeSpan.FromHours(12)); // بين 6 و24 ساعة: 50% من سعر الحصة

        (await _client.SendAsync(Req(HttpMethod.Post, $"/api/v1/bookings/{c.BookingId}/cancel", c.Student, new { reason = "ظرف" }))).EnsureSuccessStatusCode();

        (await Db(d => d.Refunds.AsNoTracking().SingleAsync(r => r.BookingId == c.BookingId))).Amount.Should().Be(60m);
        var tx = await Db(d => d.CommissionTransactions.AsNoTracking().SingleAsync(t => t.BookingId == c.BookingId));
        tx.Kind.Should().Be(RecognitionKind.LateCancellation);
        tx.GrossAmount.Should().Be(60m);
        tx.CommissionAmount.Should().Be(9m);
        tx.TeacherAmount.Should().Be(51m);

        (await NetDebit(LedgerCodes.ProviderClearing, c.BookingId)).Should().Be(60m);  // يبقى لدى المزود ما احتُجز فقط
        (await NetDebit(LedgerCodes.FundsHeld, c.BookingId)).Should().Be(0m);
        (await NetDebit(LedgerCodes.TeacherPayable, c.BookingId)).Should().Be(-51m);
        (await NetDebit(LedgerCodes.CommissionRevenue, c.BookingId)).Should().Be(-9m);
        await AssertLedgerBalanced();
    }

    [Fact]
    public async Task Teacher_cancellation_refunds_in_full_and_a_second_cancel_creates_no_second_refund()
    {
        var c = await PaidBooking(120m);
        (await _client.SendAsync(Req(HttpMethod.Post, $"/api/v1/bookings/{c.BookingId}/cancel", c.Teacher.Token, new { reason = "ظرف" }))).EnsureSuccessStatusCode();
        (await _client.SendAsync(Req(HttpMethod.Post, $"/api/v1/bookings/{c.BookingId}/cancel", c.Teacher.Token, new { reason = "ظرف" })))
            .StatusCode.Should().Be(HttpStatusCode.Conflict);

        var refunds = await Db(d => d.Refunds.AsNoTracking().Where(r => r.BookingId == c.BookingId).ToListAsync());
        refunds.Should().ContainSingle().Which.Amount.Should().Be(120m);
        (await PaymentRow(await HeldPaymentOf(c.BookingId))).Status.Should().Be(PaymentStatus.Refunded);
        (await NetDebit(LedgerCodes.ProviderClearing, c.BookingId)).Should().Be(0m);
        (await NetDebit(LedgerCodes.FundsHeld, c.BookingId)).Should().Be(0m);
        await AssertLedgerBalanced();
    }

    [Fact]
    public async Task Manual_partial_then_full_refund_needs_a_second_approver_and_cannot_exceed_the_refundable_amount()
    {
        var c = await PaidBooking(120m);
        var paymentId = await HeldPaymentOf(c.BookingId);
        var maker = StaffAs(Roles.Finance);
        var checker = StaffAs(Roles.Finance);

        (await _client.SendAsync(Req(HttpMethod.Post, $"/api/v1/admin/payments/{paymentId}/refunds", c.Student, new { amount = 10m, reason = "x" }, "k")))
            .StatusCode.Should().Be(HttpStatusCode.Forbidden);

        var key = "man-" + Guid.NewGuid().ToString("N");
        var partial = await CreateManualRefund(maker, paymentId, 50m, key);
        partial.GetProperty("status").GetString().Should().Be("PendingApproval");
        var partialId = partial.GetProperty("id").GetGuid();

        // نفس المفتاح يعيد الطلب نفسه ولا ينشئ آخر
        var replay = await CreateManualRefund(maker, paymentId, 50m, key);
        replay.GetProperty("id").GetGuid().Should().Be(partialId);

        // المنشئ لا يعتمد طلبه
        var selfApprove = await _client.SendAsync(Req(HttpMethod.Post, $"/api/v1/admin/refunds/{partialId}/approve", maker));
        selfApprove.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await ErrorCode(selfApprove)).Should().Be("MAKER_CHECKER_VIOLATION");

        var approved = await Json(await _client.SendAsync(Req(HttpMethod.Post, $"/api/v1/admin/refunds/{partialId}/approve", checker)));
        approved.GetProperty("status").GetString().Should().Be("Succeeded");
        var afterPartial = await PaymentRow(paymentId);
        afterPartial.Status.Should().Be(PaymentStatus.PartiallyRefunded);
        afterPartial.RefundedAmount.Should().Be(50m);

        // يتبقى 70 فقط
        var tooMuch = await _client.SendAsync(Req(HttpMethod.Post, $"/api/v1/admin/payments/{paymentId}/refunds", maker, new { amount = 80m, reason = "x" }, "man-" + Guid.NewGuid().ToString("N")));
        tooMuch.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await ErrorCode(tooMuch)).Should().Be("REFUND_EXCEEDS_PAYMENT");

        var rest = await CreateManualRefund(maker, paymentId, 70m, "man-" + Guid.NewGuid().ToString("N"));
        (await _client.SendAsync(Req(HttpMethod.Post, $"/api/v1/admin/refunds/{rest.GetProperty("id").GetGuid()}/approve", checker))).EnsureSuccessStatusCode();

        var final = await PaymentRow(paymentId);
        final.Status.Should().Be(PaymentStatus.Refunded);
        final.RefundedAmount.Should().Be(120m);
        (await NetDebit(LedgerCodes.ProviderClearing, c.BookingId)).Should().Be(0m);
        (await NetDebit(LedgerCodes.FundsHeld, c.BookingId)).Should().Be(0m);
        await AssertLedgerBalanced();

        // لا استرداد بعد الاسترداد الكامل
        (await _client.SendAsync(Req(HttpMethod.Post, $"/api/v1/admin/payments/{paymentId}/refunds", maker, new { amount = 1m, reason = "x" }, "man-" + Guid.NewGuid().ToString("N"))))
            .StatusCode.Should().Be(HttpStatusCode.Conflict);
    }

    [Fact]
    public async Task Rejected_manual_refund_releases_nothing_at_the_provider_and_keeps_the_amount_refundable()
    {
        var c = await PaidBooking(120m);
        var paymentId = await HeldPaymentOf(c.BookingId);
        var maker = StaffAs(Roles.Finance);
        var checker = StaffAs(Roles.Finance);

        var r = await CreateManualRefund(maker, paymentId, 120m, "man-" + Guid.NewGuid().ToString("N"));
        var id = r.GetProperty("id").GetGuid();
        (await PaymentRow(paymentId)).RefundReserved.Should().Be(120m); // المبلغ محجوز أثناء الانتظار

        var rejected = await Json(await _client.SendAsync(Req(HttpMethod.Post, $"/api/v1/admin/refunds/{id}/reject", checker, new { reason = "غير مبرر" })));
        rejected.GetProperty("status").GetString().Should().Be("Rejected");
        var p = await PaymentRow(paymentId);
        p.RefundReserved.Should().Be(0m);
        p.RefundedAmount.Should().Be(0m);
        p.Status.Should().Be(PaymentStatus.Succeeded);
    }

    [Fact]
    public async Task Refund_confirmed_by_the_provider_but_not_saved_is_completed_on_retry_without_refunding_twice()
    {
        var c = await PaidBooking(120m);
        var paymentId = await HeldPaymentOf(c.BookingId);
        var pp = (await PaymentRow(paymentId)).ProviderPaymentId!;
        var maker = StaffAs(Roles.Finance);
        var checker = StaffAs(Roles.Finance);

        var r = await CreateManualRefund(maker, paymentId, 50m, "man-" + Guid.NewGuid().ToString("N"));
        var refundId = r.GetProperty("id").GetGuid();
        var callsBefore = factory.Fake.RefundCalls;

        factory.FailRefundCommit.ArmNext = true; // المزود ينجح ثم يفشل حفظنا
        var approve = await Json(await _client.SendAsync(Req(HttpMethod.Post, $"/api/v1/admin/refunds/{refundId}/approve", checker)));

        approve.GetProperty("status").GetString().Should().Be("Processing"); // الحالة المحفوظة، لا «نجاح» غير مؤكد محليًا
        factory.Fake.RefundCalls.Should().Be(callsBefore + 1);
        factory.Fake.RefundedMinorOf(pp).Should().Be(5_000);
        (await PaymentRow(paymentId)).RefundedAmount.Should().Be(0m);
        (await Db(d => d.LedgerTransactions.CountAsync(t => t.RefundId == refundId))).Should().Be(0);

        // مهمة إعادة المحاولة: تسأل المزود أولًا فتجد الاسترداد منفَّذًا وتكمل الحالة محليًا دون نداء ثانٍ
        using (var scope = factory.Services.CreateScope())
            (await scope.ServiceProvider.GetRequiredService<IRefundProcessor>().ProcessAsync(refundId, CancellationToken.None))
                .Should().Be(RefundProcessOutcome.Completed);

        factory.Fake.RefundCalls.Should().Be(callsBefore + 1);
        factory.Fake.RefundedMinorOf(pp).Should().Be(5_000);
        (await Db(d => d.Refunds.AsNoTracking().SingleAsync(x => x.Id == refundId))).Status.Should().Be(RefundStatus.Succeeded);
        var p = await PaymentRow(paymentId);
        p.RefundedAmount.Should().Be(50m);
        p.Status.Should().Be(PaymentStatus.PartiallyRefunded);
        (await Db(d => d.LedgerTransactions.CountAsync(t => t.RefundId == refundId))).Should().Be(1);
        await AssertLedgerBalanced();
    }

    [Fact]
    public async Task Lost_provider_response_and_transient_failures_are_retried_without_double_refunding()
    {
        var c = await PaidBooking(120m);
        var paymentId = await HeldPaymentOf(c.BookingId);
        var pp = (await PaymentRow(paymentId)).ProviderPaymentId!;
        var maker = StaffAs(Roles.Finance);
        var checker = StaffAs(Roles.Finance);

        // (أ) خطأ عابر قبل أي أثر لدى المزود: يبقى قيد المعالجة ثم ينجح عند المحاولة التالية
        var a = (await CreateManualRefund(maker, paymentId, 30m, "man-" + Guid.NewGuid().ToString("N"))).GetProperty("id").GetGuid();
        factory.Fake.FailNextRefundsTransient = 1;
        (await Json(await _client.SendAsync(Req(HttpMethod.Post, $"/api/v1/admin/refunds/{a}/approve", checker)))).GetProperty("status").GetString().Should().Be("Processing");
        factory.Fake.RefundedMinorOf(pp).Should().Be(0);
        await RetryRefund(a);
        factory.Fake.RefundedMinorOf(pp).Should().Be(3_000);

        // (ب) المزود نفّذ لكن الرد ضاع (مهلة): إعادة المحاولة لا ترسل استردادًا ثانيًا
        var b = (await CreateManualRefund(maker, paymentId, 20m, "man-" + Guid.NewGuid().ToString("N"))).GetProperty("id").GetGuid();
        factory.Fake.LoseNextRefundResponse = true;
        (await Json(await _client.SendAsync(Req(HttpMethod.Post, $"/api/v1/admin/refunds/{b}/approve", checker)))).GetProperty("status").GetString().Should().Be("Processing");
        factory.Fake.RefundedMinorOf(pp).Should().Be(5_000);
        var calls = factory.Fake.RefundCalls;
        await RetryRefund(b);
        factory.Fake.RefundCalls.Should().Be(calls);
        factory.Fake.RefundedMinorOf(pp).Should().Be(5_000);

        (await PaymentRow(paymentId)).RefundedAmount.Should().Be(50m);
        await AssertLedgerBalanced();
    }

    private async Task RetryRefund(Guid refundId)
    {
        using var scope = factory.Services.CreateScope();
        (await scope.ServiceProvider.GetRequiredService<IRefundProcessor>().ProcessAsync(refundId, CancellationToken.None))
            .Should().Be(RefundProcessOutcome.Completed);
    }

    [Fact]
    public async Task Provider_rejecting_a_refund_fails_it_releases_the_reservation_and_flags_review()
    {
        var c = await PaidBooking(120m);
        var paymentId = await HeldPaymentOf(c.BookingId);
        var maker = StaffAs(Roles.Finance);
        var checker = StaffAs(Roles.Finance);

        var id = (await CreateManualRefund(maker, paymentId, 40m, "man-" + Guid.NewGuid().ToString("N"))).GetProperty("id").GetGuid();
        factory.Fake.RejectNextRefund = true;
        var resp = await Json(await _client.SendAsync(Req(HttpMethod.Post, $"/api/v1/admin/refunds/{id}/approve", checker)));
        resp.GetProperty("status").GetString().Should().Be("Failed");

        var p = await PaymentRow(paymentId);
        p.RefundReserved.Should().Be(0m);
        p.RefundedAmount.Should().Be(0m);
        p.NeedsReview.Should().BeTrue();
        (await Db(d => d.LedgerTransactions.CountAsync(t => t.RefundId == id))).Should().Be(0);
    }

    [Fact]
    public async Task Refund_made_directly_at_the_provider_is_detected_once_and_flagged()
    {
        var c = await PaidBooking(120m);
        var paymentId = await HeldPaymentOf(c.BookingId);
        var pp = (await PaymentRow(paymentId)).ProviderPaymentId!;

        factory.Fake.SimulateExternalRefund(pp, 3_000);
        var body = factory.Fake.BuildWebhook(Guid.NewGuid().ToString("N"), "payment_refunded", pp);
        (await Webhook(body)).StatusCode.Should().Be(HttpStatusCode.OK);
        (await Webhook(factory.Fake.BuildWebhook(Guid.NewGuid().ToString("N"), "payment_refunded", pp))).StatusCode.Should().Be(HttpStatusCode.OK); // إشعار ثانٍ للحالة نفسها

        var refunds = await Db(d => d.Refunds.AsNoTracking().Where(r => r.PaymentId == paymentId).ToListAsync());
        refunds.Should().ContainSingle();
        refunds[0].Kind.Should().Be(RefundKind.ExternalDetected);
        refunds[0].Amount.Should().Be(30m);
        var p = await PaymentRow(paymentId);
        p.NeedsReview.Should().BeTrue();
        p.RefundedAmount.Should().Be(30m);
        await AssertLedgerBalanced();
    }

    // ───────── الإدارة والمطابقة ─────────

    [Fact]
    public async Task Finance_endpoints_are_restricted_to_finance_staff_with_mfa()
    {
        var student = await RegisterLogin("Student");
        var teacher = await RegisterLogin("Teacher");

        foreach (var url in new[] { "/api/v1/admin/payments", "/api/v1/admin/refunds", "/api/v1/admin/payouts", "/api/v1/admin/commission-rules", "/api/v1/admin/financial-report" })
        {
            (await _client.GetAsync(url)).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
            (await _client.SendAsync(Req(HttpMethod.Get, url, student))).StatusCode.Should().Be(HttpStatusCode.Forbidden);
            (await _client.SendAsync(Req(HttpMethod.Get, url, teacher))).StatusCode.Should().Be(HttpStatusCode.Forbidden);
            (await _client.SendAsync(Req(HttpMethod.Get, url, Staff(Roles.Support)))).StatusCode.Should().Be(HttpStatusCode.Forbidden);
            (await _client.SendAsync(Req(HttpMethod.Get, url, StaffAs(Roles.Finance)))).StatusCode.Should().Be(HttpStatusCode.OK);
        }

        var report = await Json(await _client.SendAsync(Req(HttpMethod.Get, "/api/v1/admin/financial-report", StaffAs(Roles.Admin))));
        report.GetProperty("ledgerBalanced").GetBoolean().Should().BeTrue();
    }

    [Fact]
    public async Task Reconciliation_reports_a_provider_payment_that_the_platform_never_recorded()
    {
        var c = await PayableBooking();
        var paymentId = await StartCheckout(c);
        factory.Fake.SimulatePay(await InvoiceOf(paymentId)); // دُفعت لدى المزود ولم يصل إشعار ولا مزامنة

        var today = DateOnly.FromDateTime(DateTime.UtcNow.AddHours(3)).ToString("yyyy-MM-dd");
        var run = await Json(await _client.SendAsync(Req(HttpMethod.Post, $"/api/v1/admin/reconciliation/{today}", StaffAs(Roles.Finance))));
        run.GetProperty("status").GetString().Should().Be("Mismatches");
        run.GetProperty("mismatchCount").GetInt32().Should().BeGreaterThan(0);
        run.GetProperty("details").GetString().Should().Contain("not_succeeded_at_platform");

        (await _client.SendAsync(Req(HttpMethod.Post, "/api/v1/admin/reconciliation/not-a-date", StaffAs(Roles.Finance))))
            .StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Payouts_are_recorded_internally_and_never_paid_without_a_provider_confirmation_reference()
    {
        var c = await PaidBooking(120m);
        await MoveBookingToNow(c.BookingId);
        (await _client.SendAsync(Req(HttpMethod.Post, $"/api/v1/bookings/{c.BookingId}/start", c.Teacher.Token, new { startCode = "" }))).EnsureSuccessStatusCode();
        (await _client.SendAsync(Req(HttpMethod.Post, $"/api/v1/bookings/{c.BookingId}/complete", c.Teacher.Token))).EnsureSuccessStatusCode();
        (await _client.SendAsync(Req(HttpMethod.Post, $"/api/v1/bookings/{c.BookingId}/confirm-completion", c.Student))).EnsureSuccessStatusCode();

        var finance = StaffAs(Roles.Finance);
        await EnsureBankAccount(c.Teacher.Id);
        // المصنع يضبط PayoutHoldHours=0 فالمستحق المعترف به جاهز فورًا
        var created = await Json(await _client.SendAsync(Req(HttpMethod.Post, "/api/v1/admin/payouts/generate", finance)));
        var payout = created.EnumerateArray().Single(p => p.GetProperty("teacherId").GetGuid() == c.Teacher.Id);
        payout.GetProperty("amount").GetDecimal().Should().Be(102m);
        payout.GetProperty("status").GetString().Should().Be("Pending");
        var id = payout.GetProperty("id").GetGuid();

        // لا تتكرر المستحقات للحجز نفسه
        var again = await Json(await _client.SendAsync(Req(HttpMethod.Post, "/api/v1/admin/payouts/generate", finance)));
        again.EnumerateArray().Where(p => p.GetProperty("teacherId").GetGuid() == c.Teacher.Id).Should().BeEmpty();

        (await _client.SendAsync(Req(HttpMethod.Post, $"/api/v1/admin/payouts/{id}/transition", finance, new { action = "Processing" }))).EnsureSuccessStatusCode();
        var noRef = await _client.SendAsync(Req(HttpMethod.Post, $"/api/v1/admin/payouts/{id}/transition", finance, new { action = "Paid" }));
        noRef.StatusCode.Should().Be(HttpStatusCode.BadRequest); // «مدفوع» بلا مرجع تأكيد مرفوض

        var paid = await Json(await _client.SendAsync(Req(HttpMethod.Post, $"/api/v1/admin/payouts/{id}/transition", finance, new { action = "Paid", providerReference = "BANK-REF-1" })));
        paid.GetProperty("status").GetString().Should().Be("Paid");
        await AssertLedgerBalanced();
    }
}
