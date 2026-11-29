using System.Net;
using System.Text;
using System.Text.Json;
using FluentAssertions;
using Microsoft.Extensions.Options;
using Nibras.Application.Payments;
using Nibras.Domain.Bookings;
using Nibras.Domain.Common;
using Nibras.Domain.Payments;
using Nibras.Domain.Teachers;
using Nibras.Infrastructure.Payments;

namespace Nibras.Tests;

public sealed class PaymentUnitTests
{
    private static readonly DateTime Now = new(2026, 11, 1, 10, 0, 0, DateTimeKind.Utc);

    // ───── العمولة ─────

    [Theory]
    [InlineData(120, 20, 0.15, 18, 122)]   // مثال الوثيقة (القسم 5)
    [InlineData(100, 0, 0.15, 15, 85)]
    [InlineData(99.99, 0, 0.15, 15, 84.99)] // 14.9985 → 15.00 (AwayFromZero)
    [InlineData(80, 10, 0, 0, 90)]
    [InlineData(80, 10, 1, 80, 10)]
    public void Commission_is_taken_from_the_lesson_price_only_and_travel_goes_to_the_teacher(
        double lesson, double travel, double rate, double commission, double teacher)
    {
        var b = CommissionCalculator.Calculate(new Money((decimal)lesson), new Money((decimal)travel), (decimal)rate);
        b.Commission.Amount.Should().Be((decimal)commission);
        b.TeacherAmount.Amount.Should().Be((decimal)teacher);
        (b.Commission + b.TeacherAmount).Should().Be(b.Gross);
    }

    [Fact]
    public void Commission_rate_must_be_a_fraction()
    {
        var act = () => CommissionCalculator.Calculate(new Money(100m), Money.Zero(), 1.5m);
        act.Should().Throw<ArgumentOutOfRangeException>();
    }

    [Fact]
    public void Commission_rules_cover_by_date_and_mode_and_detect_overlaps()
    {
        var all = new CommissionRule { Rate = 0.15m, EffectiveFromUtc = Now };
        var home = new CommissionRule { Rate = 0.10m, AppliesTo = LessonMode.Home, EffectiveFromUtc = Now, EffectiveToUtc = Now.AddDays(10) };

        all.Covers(LessonMode.Online, Now).Should().BeTrue();
        all.Covers(LessonMode.Online, Now.AddSeconds(-1)).Should().BeFalse();
        home.Covers(LessonMode.Online, Now).Should().BeFalse();
        home.Covers(LessonMode.Home, Now.AddDays(10)).Should().BeFalse(); // النهاية حصرية

        all.Overlaps(home).Should().BeTrue();
        home.Overlaps(new CommissionRule { AppliesTo = LessonMode.Online, EffectiveFromUtc = Now }).Should().BeFalse();
        home.Overlaps(new CommissionRule { AppliesTo = LessonMode.Home, EffectiveFromUtc = Now.AddDays(10) }).Should().BeFalse();
    }

    // ───── الدفتر ─────

    [Fact]
    public void Ledger_lines_must_balance_and_be_one_sided()
    {
        LedgerRules.IsBalanced([new("1100", 120m, 0m), new("2100", 0m, 120m)], out _).Should().BeTrue();
        LedgerRules.IsBalanced([new("2100", 120m, 0m), new("2200", 0m, 102m), new("4100", 0m, 18m)], out _).Should().BeTrue();

        LedgerRules.IsBalanced([new("1100", 120m, 0m), new("2100", 0m, 119.99m)], out var p1).Should().BeFalse();
        p1.Should().Contain("Unbalanced");
        LedgerRules.IsBalanced([new("1100", 120m, 120m)], out _).Should().BeFalse();                              // طرفان في سطر
        LedgerRules.IsBalanced([new("1100", 0m, 0m), new("2100", 0m, 0m)], out _).Should().BeFalse();             // سطر فارغ
        LedgerRules.IsBalanced([new("1100", -5m, 0m), new("2100", 0m, -5m)], out _).Should().BeFalse();           // سالب
        LedgerRules.IsBalanced([new("1100", 10m, 0m)], out _).Should().BeFalse();                                 // سطر واحد
    }

    // ───── الدفعة والاسترداد ─────

    private static Payment Paid(decimal amount = 120m)
    {
        var p = new Payment { BookingId = Guid.NewGuid(), Provider = "Fake", Amount = amount, IdempotencyKey = "k" };
        p.MoveTo(PaymentStatus.Succeeded, "t", Now);
        return p;
    }

    [Fact]
    public void Refund_reservations_can_never_exceed_the_paid_amount()
    {
        var p = Paid(120m);
        p.TryReserveRefund(50m, Now).Should().BeTrue();
        p.TryReserveRefund(70.01m, Now).Should().BeFalse();
        p.TryReserveRefund(70m, Now).Should().BeTrue();
        p.TryReserveRefund(0.01m, Now).Should().BeFalse();
        p.Refundable.Should().Be(0m);

        p.ReleaseRefund(70m, Now);
        p.Refundable.Should().Be(70m);
    }

    [Fact]
    public void Refund_is_impossible_for_a_payment_that_never_succeeded()
    {
        var p = new Payment { Amount = 120m };
        p.TryReserveRefund(10m, Now).Should().BeFalse();
        var failed = new Payment { Amount = 120m };
        failed.MoveTo(PaymentStatus.Failed, null, Now);
        failed.TryReserveRefund(10m, Now).Should().BeFalse();
    }

    [Fact]
    public void Payment_state_machine_allows_late_success_but_not_other_resurrections()
    {
        PaymentStateMachine.IsAllowed(PaymentStatus.Pending, PaymentStatus.Succeeded).Should().BeTrue();
        PaymentStateMachine.IsAllowed(PaymentStatus.Failed, PaymentStatus.Succeeded).Should().BeTrue();   // نجاح متأخر
        PaymentStateMachine.IsAllowed(PaymentStatus.Cancelled, PaymentStatus.Succeeded).Should().BeTrue();
        PaymentStateMachine.IsAllowed(PaymentStatus.Succeeded, PaymentStatus.Failed).Should().BeFalse();
        PaymentStateMachine.IsAllowed(PaymentStatus.Refunded, PaymentStatus.Succeeded).Should().BeFalse();
        PaymentStateMachine.IsAllowed(PaymentStatus.Succeeded, PaymentStatus.Pending).Should().BeFalse();

        var p = Paid();
        var act = () => p.MoveTo(PaymentStatus.Pending, null, Now);
        act.Should().Throw<InvalidStateTransitionException>();
    }

    [Fact]
    public void Refund_state_machine_has_no_way_back_from_final_states()
    {
        RefundStateMachine.IsAllowed(RefundStatus.PendingApproval, RefundStatus.Approved).Should().BeTrue();
        RefundStateMachine.IsAllowed(RefundStatus.Approved, RefundStatus.Processing).Should().BeTrue();
        RefundStateMachine.IsAllowed(RefundStatus.Processing, RefundStatus.Succeeded).Should().BeTrue();
        RefundStateMachine.IsAllowed(RefundStatus.Succeeded, RefundStatus.Failed).Should().BeFalse();
        RefundStateMachine.IsAllowed(RefundStatus.Failed, RefundStatus.Approved).Should().BeFalse();
        RefundStateMachine.IsAllowed(RefundStatus.Rejected, RefundStatus.Approved).Should().BeFalse();
        RefundStateMachine.IsAllowed(RefundStatus.PendingApproval, RefundStatus.Succeeded).Should().BeFalse();
    }

    [Fact]
    public void Payout_cannot_be_marked_paid_without_a_confirmation_reference()
    {
        var payout = new TeacherPayout { Amount = 102m };
        payout.MoveTo(PayoutStatus.Processing, Now);

        var act = () => payout.MoveTo(PayoutStatus.Paid, Now);
        act.Should().Throw<InvalidOperationException>();

        payout.ProviderReference = "BANK-REF";
        payout.MoveTo(PayoutStatus.Paid, Now);
        payout.Status.Should().Be(PayoutStatus.Paid);
        payout.PaidAtUtc.Should().Be(Now);
    }

    [Theory]
    [InlineData(120, 12000)]
    [InlineData(0.01, 1)]
    [InlineData(99.99, 9999)]
    [InlineData(1234.5, 123450)]
    public void Minor_units_round_trip(double amount, long minor)
    {
        MinorUnits.ToMinor((decimal)amount).Should().Be(minor);
        MinorUnits.FromMinor(minor).Should().Be((decimal)amount);
    }

    // ───── محوّل Moyasar (مقابل فهمنا للوثائق، لا مقابل الخدمة الحقيقية) ─────

    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public List<(HttpRequestMessage Request, string Body)> Calls { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Calls.Add((request, request.Content is null ? "" : await request.Content.ReadAsStringAsync(ct)));
            return respond(request);
        }
    }

    private static MoyasarPaymentGateway Moyasar(StubHandler h, string key = "sk_test_abcdefghijklmnopqrstuv", string secret = "whsec-0123456789abcdef") =>
        new(new HttpClient(h) { BaseAddress = new Uri("https://api.moyasar.com/v1/") },
            Options.Create(new PaymentOptions { Provider = "Moyasar", ApiKey = key, WebhookSecret = secret }));

    private static HttpResponseMessage Json(HttpStatusCode code, string body) =>
        new(code) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    [Fact]
    public async Task Moyasar_checkout_sends_basic_auth_integer_minor_units_and_returns_the_hosted_url()
    {
        var h = new StubHandler(_ => Json(HttpStatusCode.Created, """{"id":"inv-1","status":"initiated","url":"https://checkout.moyasar.com/invoices/inv-1"}"""));
        var result = await Moyasar(h).CreateCheckoutAsync(
            new CheckoutRequest(Guid.NewGuid(), Guid.NewGuid(), 12_000, "SAR", "Nibras booking", Now.AddMinutes(30), "https://s.invalid", "https://b.invalid"), default);

        result.ProviderReference.Should().Be("inv-1");
        result.CheckoutUrl.Should().Be("https://checkout.moyasar.com/invoices/inv-1");

        var (req, body) = h.Calls.Single();
        req.Method.Should().Be(HttpMethod.Post);
        req.RequestUri!.ToString().Should().Be("https://api.moyasar.com/v1/invoices");
        req.Headers.Authorization!.Scheme.Should().Be("Basic");
        Encoding.UTF8.GetString(Convert.FromBase64String(req.Headers.Authorization.Parameter!)).Should().Be("sk_test_abcdefghijklmnopqrstuv:");

        using var doc = JsonDocument.Parse(body);
        doc.RootElement.GetProperty("amount").GetInt64().Should().Be(12_000);
        doc.RootElement.GetProperty("currency").GetString().Should().Be("SAR");
        doc.RootElement.GetProperty("expired_at").GetString().Should().Be("2026-11-01T10:30:00Z");
        body.Should().NotContain("sk_test_"); // المفتاح لا يظهر في الجسم
    }

    [Fact]
    public async Task Moyasar_errors_are_classified_transient_or_final_and_do_not_leak_the_body()
    {
        var gw5xx = Moyasar(new StubHandler(_ => Json(HttpStatusCode.BadGateway, """{"type":"api_error","message":"secret detail 4111111111111111"}""")));
        var ex1 = await Assert.ThrowsAsync<PaymentProviderException>(() => gw5xx.FetchPaymentAsync("p1", default));
        ex1.Transient.Should().BeTrue();
        ex1.Message.Should().NotContain("4111");

        var gw429 = Moyasar(new StubHandler(_ => Json((HttpStatusCode)429, "{}")));
        (await Assert.ThrowsAsync<PaymentProviderException>(() => gw429.FetchPaymentAsync("p1", default))).Transient.Should().BeTrue();

        var gw400 = Moyasar(new StubHandler(_ => Json(HttpStatusCode.BadRequest, """{"type":"invalid_request_error","message":"x"}""")));
        var ex3 = await Assert.ThrowsAsync<PaymentProviderException>(() => gw400.RefundAsync("p1", 100, "k", default));
        ex3.Transient.Should().BeFalse();
        ex3.Message.Should().Contain("400");

        var gw401 = Moyasar(new StubHandler(_ => Json(HttpStatusCode.Unauthorized, "{}")));
        (await Assert.ThrowsAsync<PaymentProviderException>(() => gw401.CreateCheckoutAsync(
            new CheckoutRequest(Guid.NewGuid(), Guid.NewGuid(), 100, "SAR", "x", Now, "https://a.invalid", "https://b.invalid"), default))).Transient.Should().BeFalse();

        var gwNone = new MoyasarPaymentGateway(new HttpClient(new StubHandler(_ => Json(HttpStatusCode.OK, "{}"))) { BaseAddress = new Uri("https://x.invalid/") },
            Options.Create(new PaymentOptions()));
        (await Assert.ThrowsAsync<PaymentProviderException>(() => gwNone.FetchPaymentAsync("p", default))).Transient.Should().BeFalse(); // لا مفتاح
    }

    [Fact]
    public async Task Moyasar_fetch_parses_the_payment_and_not_found_is_null()
    {
        var h = new StubHandler(r => r.RequestUri!.AbsolutePath.EndsWith("/missing")
            ? Json(HttpStatusCode.NotFound, """{"type":"invalid_request_error","message":"record_not_found"}""")
            : Json(HttpStatusCode.OK, """{"id":"pay-1","status":"paid","amount":12000,"refunded":3000,"fee":300,"currency":"SAR","invoice_id":"inv-1","created_at":"2026-11-01T10:00:00.000Z"}"""));
        var gw = Moyasar(h);

        var p = (await gw.FetchPaymentAsync("pay-1", default))!;
        p.Status.Should().Be(ProviderPaymentStatus.Paid);
        p.AmountMinor.Should().Be(12_000);
        p.RefundedMinor.Should().Be(3_000);
        p.FeeMinor.Should().Be(300);
        p.InvoiceId.Should().Be("inv-1");
        p.Currency.Should().Be("SAR");

        (await gw.FetchPaymentAsync("missing", default)).Should().BeNull();
    }

    [Fact]
    public async Task Moyasar_refund_posts_the_amount_and_reports_the_provider_confirmed_total()
    {
        var h = new StubHandler(_ => Json(HttpStatusCode.OK, """{"id":"pay-1","status":"refunded","amount":12000,"refunded":12000,"currency":"SAR"}"""));
        var r = await Moyasar(h).RefundAsync("pay-1", 12_000, "idem", default);

        r.RefundedTotalMinor.Should().Be(12_000);
        var (req, body) = h.Calls.Single();
        req.RequestUri!.AbsolutePath.Should().EndWith("/payments/pay-1/refund");
        JsonDocument.Parse(body).RootElement.GetProperty("amount").GetInt64().Should().Be(12_000);
    }

    [Fact]
    public async Task Moyasar_list_follows_pagination()
    {
        var h = new StubHandler(r => r.RequestUri!.Query.Contains("page=1")
            ? Json(HttpStatusCode.OK, """{"payments":[{"id":"a","status":"paid","amount":100,"refunded":0,"currency":"SAR"}],"meta":{"current_page":1,"next_page":2}}""")
            : Json(HttpStatusCode.OK, """{"payments":[{"id":"b","status":"failed","amount":100,"refunded":0,"currency":"SAR"}],"meta":{"current_page":2,"next_page":null}}"""));
        var all = await Moyasar(h).ListPaymentsAsync(Now.AddDays(-1), Now, default);
        all.Select(p => p.Id).Should().Equal("a", "b");
    }

    [Fact]
    public void Moyasar_webhook_is_authenticated_by_the_secret_token_in_the_body_and_the_environment_must_match()
    {
        var gw = Moyasar(new StubHandler(_ => Json(HttpStatusCode.OK, "{}")), key: "sk_test_abcdefghijklmnopqrstuv", secret: "whsec-0123456789abcdef");
        string Body(string secret, bool live = false) =>
            JsonSerializer.Serialize(new { id = "evt-1", type = "payment_paid", secret_token = secret, live, data = new { id = "pay-1" } });
        var none = new Dictionary<string, string>();

        var ok = gw.VerifyWebhook(none, Body("whsec-0123456789abcdef"));
        ok.IsValid.Should().BeTrue();
        ok.Envelope!.EventId.Should().Be("evt-1");
        ok.Envelope.ProviderPaymentId.Should().Be("pay-1");

        gw.VerifyWebhook(none, Body("wrong")).IsValid.Should().BeFalse();
        gw.VerifyWebhook(none, Body("")).IsValid.Should().BeFalse();
        gw.VerifyWebhook(none, Body("whsec-0123456789abcdef", live: true)).Failure.Should().Be("environment_mismatch"); // إشعار حي بمفتاح تجريبي
        gw.VerifyWebhook(none, "[]").IsValid.Should().BeFalse();
        gw.VerifyWebhook(none, """{"type":"payment_paid"}""").IsValid.Should().BeFalse();                              // بلا id

        var unconfigured = Moyasar(new StubHandler(_ => Json(HttpStatusCode.OK, "{}")), secret: "");
        unconfigured.VerifyWebhook(none, Body("")).IsValid.Should().BeFalse(); // سر غير مضبوط = رفض لا قبول
    }

    [Fact]
    public void Real_payments_flag_is_off_by_default_and_the_default_provider_is_fake()
    {
        var o = new PaymentOptions();
        o.RealPaymentsEnabled.Should().BeFalse();
        o.Provider.Should().Be("Fake");
        o.ApiKey.Should().BeEmpty();
        o.WebhookSecret.Should().BeEmpty();
    }
}
