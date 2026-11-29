using System.Security.Cryptography;
using System.Text;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Nibras.Application.Abstractions;
using Nibras.Application.Common;
using Nibras.Application.Coupons;
using Nibras.Application.Payments;
using Nibras.Domain.Bookings;
using Nibras.Domain.Common;
using Nibras.Domain.Identity;
using Nibras.Domain.Teachers;

namespace Nibras.Application.Bookings;

// ───────────────────────── إنشاء الحجز (FR-BKG-03/04، LOC-03/05) ─────────────────────────

public sealed record CreateBookingResult(BookingDto Booking, bool Replayed);

public sealed record CreateBookingCommand(
    Guid SlotId, int SubjectId, int StageId, LessonMode Mode, Guid? AddressId, Guid? BeneficiaryId,
    bool GuardianAcknowledged, string IdempotencyKey, Guid? PackageId = null, Guid? SeriesId = null, string? CouponCode = null) : IRequest<CreateBookingResult>;

public sealed class CreateBookingValidator : AbstractValidator<CreateBookingCommand>
{
    public CreateBookingValidator()
    {
        RuleFor(x => x.SlotId).NotEmpty();
        RuleFor(x => x.SubjectId).GreaterThan(0);
        RuleFor(x => x.StageId).GreaterThan(0);
        RuleFor(x => x.Mode).Must(m => m is LessonMode.Home or LessonMode.Online).WithMessage("اختر نمط الحصة: منزلي أو عن بُعد.");
        RuleFor(x => x.IdempotencyKey).NotEmpty().MaximumLength(64)
            .Matches("^[A-Za-z0-9_-]+$").WithMessage("معرّف الطلب غير صالح. حدّث الصفحة وأعد المحاولة.");
    }
}

internal sealed class CreateBookingHandler(
    IAppDbContext db, ICurrentUser current, IFieldCipher cipher, IOptions<BookingOptions> options,
    IOptions<PaymentOptions> paymentOptions, INotificationService notifications, IAuditLogger audit, TimeProvider clock)
    : IRequestHandler<CreateBookingCommand, CreateBookingResult>
{
    public async Task<CreateBookingResult> Handle(CreateBookingCommand c, CancellationToken ct)
    {
        var userId = current.UserId ?? throw AppException.Unauthenticated();
        var o = options.Value;
        var now = clock.GetUtcNow().UtcDateTime;

        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
            $"{c.SlotId}|{c.SubjectId}|{c.StageId}|{(int)c.Mode}|{c.AddressId}|{c.BeneficiaryId}|{c.GuardianAcknowledged}"
            + (c.PackageId is null ? "" : $"|pkg:{c.PackageId}")
            + (string.IsNullOrWhiteSpace(c.CouponCode) ? "" : $"|cpn:{Nibras.Domain.Coupons.Coupon.Normalize(c.CouponCode)}"))));

        // Idempotency-Key (القسم 10.1): نفس المفتاح والطلب يعيد النتيجة الأولى، ومفتاح مستخدم بطلب مختلف = 409
        var replay = await TryReplayAsync(userId, c.IdempotencyKey, hash, now, o, ct);
        if (replay is not null) return replay;

        var slot = await db.AvailabilitySlots.FirstOrDefaultAsync(s => s.Id == c.SlotId, ct) ?? throw SlotGone();
        if (slot.Status != SlotStatus.Open || slot.StartUtc < now.AddHours(o.MinLeadHours) || (slot.Mode & c.Mode) == 0)
            throw SlotGone();

        var teacher = await db.TeacherProfiles.AsNoTracking().FirstOrDefaultAsync(t => t.UserId == slot.TeacherId, ct);
        if (teacher is null || !teacher.IsVisible)
            throw AppException.Of(422, ErrorCodes.TeacherNotApproved, "المدرس غير معتمد أو غير منشور.");
        if (teacher.UserId == userId) throw AppException.Validation("slotId", "لا يمكنك حجز حصة مع نفسك.");

        // السعر من الخادم فقط (القسم 12.1): لا مبلغ من العميل
        var offer = await db.TeacherSubjects.AsNoTracking().FirstOrDefaultAsync(x => x.TeacherId == teacher.UserId
            && x.SubjectId == c.SubjectId && x.StageId == c.StageId && (x.Mode & c.Mode) != 0, ct)
            ?? throw AppException.Validation("subjectId", "المدرس لا يقدّم هذه المادة والمرحلة بهذا النمط.");

        // الباقة: تحقق من الخادم أن الباقة فعّالة وتخص هذا المدرس وتطابق المادة والمرحلة والنمط، ثم يُثبَّت السعر بعد الخصم
        var price = offer.Price;
        int? discount = null;
        if (c.PackageId is Guid packageId)
        {
            var pkg = await db.TeacherPackages.AsNoTracking().FirstOrDefaultAsync(p => p.Id == packageId && p.IsActive, ct)
                ?? throw AppException.Validation("packageId", "الباقة غير متاحة.");
            if (pkg.TeacherId != teacher.UserId || pkg.SubjectId != c.SubjectId || pkg.StageId != c.StageId || pkg.Mode != c.Mode)
                throw AppException.Validation("packageId", "الباقة لا تطابق المدرس أو المادة أو المرحلة أو النمط المختار.");
            discount = pkg.DiscountPercent;
            price = Money.Round(offer.Price * (100 - pkg.DiscountPercent) / 100m);
        }

        // الكوبون (تموّله المنصة من عمولتها): السعر المدفوع ينقص ومستحق المدرس لا يتغير. لا يجتمع مع الباقة (خصمها قائم).
        Nibras.Domain.Coupons.Coupon? coupon = null;
        Nibras.Domain.Coupons.CouponQuote? couponQuote = null;
        if (!string.IsNullOrWhiteSpace(c.CouponCode))
        {
            if (c.PackageId is not null) throw AppException.Validation("couponCode", "لا يمكن الجمع بين الكوبون والباقة.");
            (coupon, couponQuote) = await CouponService.QuoteAsync(db, paymentOptions.Value, c.CouponCode, userId, price, c.Mode, now, ct);
            price = couponQuote.FinalPrice;
        }

        var slotMinutes = (int)(slot.EndUtc - slot.StartUtc).TotalMinutes;
        if (offer.DurationMinutes != slotMinutes)
            throw AppException.Validation("slotId", "مدة الحصة في عرض المدرس لا تطابق مدة الفترة المختارة.");

        // المستفيد: القاصر عبر ولي أمره فقط (FR-AUTH-07)
        var (beneficiaryId, beneficiaryGender, isMinor) = await ResolveBeneficiaryAsync(userId, c.BeneficiaryId, now, ct);

        Guid? addressId = null;
        decimal travelFee = 0m;
        if (c.Mode == LessonMode.Home)
        {
            if (c.AddressId is null) throw AppException.Validation("addressId", "العنوان مطلوب للدروس المنزلية.");

            // IDOR: عنوان غيري = 404
            var address = await db.StudentAddresses.AsNoTracking()
                .FirstOrDefaultAsync(a => a.Id == c.AddressId && a.UserId == userId, ct) ?? throw AppException.NotFound();

            var area = await db.TeacherServiceAreas.AsNoTracking().FirstOrDefaultAsync(a => a.TeacherId == teacher.UserId
                && a.DistrictId == address.DistrictId && a.IsActive, ct)
                ?? throw AppException.Of(422, ErrorCodes.OutOfServiceArea, "الحي خارج مناطق خدمة المدرس.", "addressId");

            travelFee = area.TravelFee;
            addressId = address.Id;

            await EnsureSafetyPolicyAsync(teacher.UserId, beneficiaryGender, isMinor, c.GuardianAcknowledged, o, ct);
        }

        var acceptBy = new[] { now.AddHours(o.AcceptanceHours), slot.StartUtc.AddHours(-o.AcceptanceMinHoursBeforeStart) }.Min();
        if (acceptBy <= now) throw SlotGone();

        var booking = new Booking
        {
            StudentId = userId, BeneficiaryId = beneficiaryId == userId ? null : beneficiaryId,
            TeacherId = teacher.UserId, SubjectId = c.SubjectId, StageId = c.StageId, SlotId = slot.Id,
            Mode = c.Mode, AddressId = addressId, StartUtc = slot.StartUtc, EndUtc = slot.EndUtc,
            PriceSnapshot = price, TravelFeeSnapshot = travelFee, Currency = Money.Sar,
            PackageId = c.PackageId, SeriesId = c.PackageId is null ? null : c.SeriesId, PackageDiscountPercent = discount,
            GuardianAcknowledged = c.Mode == LessonMode.Home && c.GuardianAcknowledged,
            ExpiresAtUtc = acceptBy, IdempotencyKey = c.IdempotencyKey, RequestHash = hash,
            CreatedAtUtc = now, UpdatedAtUtc = now
        };

        // لقطة العمولة وقت الحجز (FR-PAY-04): تعديل القاعدة لاحقًا لا يغيّر هذا الحجز
        await Settlement.StampCommissionAsync(db, paymentOptions.Value, booking, now, ct);
        if (coupon is not null && couponQuote is not null)
        {
            // نسبة عمولة فعلية تُبقي مستحق المدرس كما كان بالهللة؛ كل ما بعده (دفع/اعتراف/استرداد) يقرأ هذه اللقطة دون تعديل
            var br = Nibras.Domain.Payments.CommissionCalculator.Calculate(
                new Money(couponQuote.FinalPrice, booking.Currency), new Money(travelFee, booking.Currency), couponQuote.EffectiveRate);
            booking.CommissionRateSnapshot = couponQuote.EffectiveRate;
            booking.CommissionAmountSnapshot = br.Commission.Amount;
            booking.TeacherAmountSnapshot = br.TeacherAmount.Amount;
            booking.CouponId = coupon.Id;
            booking.DiscountSnapshot = couponQuote.Discount;
        }

        slot.Status = SlotStatus.Held;
        slot.Version++;

        db.Bookings.Add(booking);
        db.BookingStatusHistory.Add(booking.CreationHistory(userId, now));
        audit.Log("booking.created", nameof(Booking), booking.Id.ToString(),
            after: new { booking.TeacherId, booking.Mode, booking.StartUtc, booking.GuardianAcknowledged });

        try
        {
            // رمز التزامن على الفترة + الفهرس الفريد المُرشَّح على Bookings(SlotId): الأول ينجح والبقية SLOT_UNAVAILABLE (FR-BKG-04)
            BookingNotices.Requested(notifications, booking); // يُحفظ مع الحجز؛ الإعادة المتكررة (replay) لا تصل إلى هنا
            await db.SaveChangesAsync(ct);
        }
        catch (Exception ex) when (ex is DbUpdateConcurrencyException or DbUpdateException)
        {
            var again = await TryReplayAsync(userId, c.IdempotencyKey, hash, now, o, ct);
            if (again is not null) return again;
            throw SlotGone();
        }

        await notifications.FlushOutboundAsync(ct);
        return new CreateBookingResult(await BookingViews.BuildAsync(db, cipher, booking, userId, now, o, ct), false);
    }

    private static AppException SlotGone() =>
        AppException.Of(409, ErrorCodes.SlotUnavailable, "هذا الموعد لم يعد متاحًا.", "slotId");

    private async Task<CreateBookingResult?> TryReplayAsync(Guid userId, string key, string hash, DateTime now, BookingOptions o, CancellationToken ct)
    {
        var existing = await db.Bookings.AsNoTracking().FirstOrDefaultAsync(b => b.StudentId == userId && b.IdempotencyKey == key, ct);
        if (existing is null) return null;

        if (existing.RequestHash != hash)
            throw AppException.Of(409, ErrorCodes.DuplicateRequest, "تعذّر إتمام الطلب لأن طلبًا مختلفًا أُرسل بنفس المعرّف. حدّث الصفحة وأعد المحاولة.");

        return new CreateBookingResult(await BookingViews.BuildAsync(db, cipher, existing, userId, now, o, ct), true);
    }

    private async Task<(Guid Id, Gender? Gender, bool IsMinor)> ResolveBeneficiaryAsync(
        Guid userId, Guid? beneficiaryId, DateTime now, CancellationToken ct)
    {
        var subjectId = beneficiaryId ?? userId;

        if (beneficiaryId is not null && beneficiaryId != userId)
        {
            var linked = await db.ParentStudentLinks.AsNoTracking()
                .AnyAsync(l => l.ParentUserId == userId && l.StudentUserId == beneficiaryId && l.IsActive, ct);
            if (!linked) throw AppException.NotFound(); // لا كشف لوجود تابع لشخص آخر
        }

        var profile = await db.UserProfiles.AsNoTracking().FirstOrDefaultAsync(p => p.UserId == subjectId, ct);
        var today = DateOnly.FromDateTime(now);
        var isMinor = beneficiaryId is not null && beneficiaryId != userId
                      || profile?.DateOfBirth is DateOnly dob && dob > today.AddYears(-18);

        return (subjectId, profile?.Gender, isMinor);
    }

    /// <summary>
    /// FR-LOC-05 (القسم 5 «يحتاج اعتماد»): للطالبات والقاصرين مطابقة الجنس أو إقرار حضور ولي أمر بالغ.
    /// القاصر يتطلب الإقرار دائمًا افتراضيًا (قابل للضبط). جنس غير معروف = يتطلب الإقرار.
    /// </summary>
    private async Task EnsureSafetyPolicyAsync(Guid teacherId, Gender? beneficiaryGender, bool isMinor, bool ack, BookingOptions o, CancellationToken ct)
    {
        var teacherGender = await db.UserProfiles.AsNoTracking().Where(p => p.UserId == teacherId)
            .Select(p => (Gender?)p.Gender).FirstOrDefaultAsync(ct);

        var genderMatches = beneficiaryGender is not null && teacherGender == beneficiaryGender;
        var needsAck = isMinor
            ? o.MinorsAlwaysRequireGuardianAck || !genderMatches
            : beneficiaryGender is null || (beneficiaryGender == Gender.Female && teacherGender != Gender.Female);

        if (needsAck && !ack)
            throw AppException.Of(422, ErrorCodes.GuardianConsentRequired,
                "مطلوب إقرار بحضور ولي أمر بالغ في المنزل طوال الحصة.", "guardianAcknowledged");
    }
}

// ───────────────────────── الاستعلامات ─────────────────────────

public sealed record GetBookingQuery(Guid Id) : IRequest<BookingDto>;

internal sealed class GetBookingHandler(IAppDbContext db, ICurrentUser current, IFieldCipher cipher, IOptions<BookingOptions> options, TimeProvider clock)
    : IRequestHandler<GetBookingQuery, BookingDto>
{
    public async Task<BookingDto> Handle(GetBookingQuery q, CancellationToken ct)
    {
        var userId = current.UserId ?? throw AppException.Unauthenticated();
        var b = await BookingGuard.LoadForParticipantAsync(db, q.Id, userId, ct);
        return await BookingViews.BuildAsync(db, cipher, b, userId, clock.GetUtcNow().UtcDateTime, options.Value, ct);
    }
}

public sealed record ListBookingsQuery(bool AsTeacher, BookingStatus? Status, int? Page, int? PageSize)
    : IRequest<PagedResult<BookingListItemDto>>;

internal sealed class ListBookingsHandler(IAppDbContext db, ICurrentUser current, IFieldCipher cipher)
    : IRequestHandler<ListBookingsQuery, PagedResult<BookingListItemDto>>
{
    public async Task<PagedResult<BookingListItemDto>> Handle(ListBookingsQuery q, CancellationToken ct)
    {
        var userId = current.UserId ?? throw AppException.Unauthenticated();
        var (page, size) = Paging.Normalize(q.Page, q.PageSize);

        var bookings = db.Bookings.AsNoTracking()
            .Where(b => q.AsTeacher ? b.TeacherId == userId : b.StudentId == userId);
        if (q.Status is BookingStatus st) bookings = bookings.Where(b => b.Status == st);

        var total = await bookings.CountAsync(ct);

        var rows = await (from b in bookings
                          join s in db.Subjects.AsNoTracking() on b.SubjectId equals s.Id
                          join t in db.TeacherProfiles.AsNoTracking() on b.TeacherId equals t.UserId
                          join p in db.UserProfiles.AsNoTracking() on (b.BeneficiaryId ?? b.StudentId) equals p.UserId
                          join stage in db.EducationStages.AsNoTracking() on b.StageId equals stage.Id
                          orderby b.StartUtc descending, b.Id
                          select new
                          {
                              b.Id, b.Status, b.Mode, b.StartUtc, b.EndUtc, b.PriceSnapshot, b.TravelFeeSnapshot, b.Currency,
                              Subject = s.NameAr, Teacher = t.DisplayName, Student = p.DisplayName, b.ExpiresAtUtc,
                              Stage = stage.NameAr, b.TeacherId, b.StatusReason, b.RefundAmount, b.SeriesId, b.PackageDiscountPercent
                          })
            .Skip((page - 1) * size).Take(size).ToListAsync(ct);

        // رمز البدء للطالب/ولي الأمر فقط وللحضوري المؤكد (نفس قاعدة تفاصيل الحجز)
        var codes = new Dictionary<Guid, string>();
        if (!q.AsTeacher)
        {
            var ids = rows.Where(r => r.Mode == LessonMode.Home && r.Status == BookingStatus.Confirmed).Select(r => r.Id).ToList();
            if (ids.Count > 0)
                foreach (var row in await db.LessonSessions.AsNoTracking().Where(x => ids.Contains(x.BookingId) && x.StartCodeEnc != null)
                             .Select(x => new { x.BookingId, x.StartCodeEnc }).ToListAsync(ct))
                    { if (cipher.TryUnprotect(row.StartCodeEnc!) is { } plain) codes[row.BookingId] = plain; }
        }

        var inProgressIds = rows.Where(r => r.Status == BookingStatus.InProgress).Select(r => r.Id).ToList();
        var endedIds = inProgressIds.Count == 0 ? new HashSet<Guid>()
            : (await db.LessonSessions.AsNoTracking().Where(x => inProgressIds.Contains(x.BookingId) && x.EndedAtUtc != null)
                .Select(x => x.BookingId).ToListAsync(ct)).ToHashSet();

        // هل دخل المستخدم غرفة الحصة؟ (يُخفي الواجهة زر «لم يحضر» حتى يثبت حضوره)
        var onlineIds = rows.Where(r => r.Mode == LessonMode.Online && r.Status == BookingStatus.Confirmed).Select(r => r.Id).ToList();
        var joinedIds = onlineIds.Count == 0 ? new HashSet<Guid>()
            : (await db.LessonSessions.AsNoTracking()
                .Where(x => onlineIds.Contains(x.BookingId) && (q.AsTeacher ? x.TeacherJoinedAtUtc != null : x.StudentJoinedAtUtc != null))
                .Select(x => x.BookingId).ToListAsync(ct)).ToHashSet();

        var items = rows.Select(r => new BookingListItemDto(
            r.Id, r.Status, r.Mode, DateTime.SpecifyKind(r.StartUtc, DateTimeKind.Utc), DateTime.SpecifyKind(r.EndUtc, DateTimeKind.Utc),
            Money.Round(r.PriceSnapshot + r.TravelFeeSnapshot), r.Currency, r.Subject,
            q.AsTeacher ? r.Student : r.Teacher, r.ExpiresAtUtc,
            r.Stage, r.TeacherId, r.Teacher, r.Student, r.PriceSnapshot, r.TravelFeeSnapshot, r.StatusReason, r.RefundAmount,
            codes.TryGetValue(r.Id, out var code) ? code : null, endedIds.Contains(r.Id),
            r.SeriesId, r.PackageDiscountPercent, joinedIds.Contains(r.Id))).ToList();

        return new PagedResult<BookingListItemDto>(items, page, size, total);
    }
}

// ───────────────────────── قبول/رفض المدرس (FR-BKG-07) ─────────────────────────

public sealed record AcceptBookingCommand(Guid Id) : IRequest<BookingDto>;

internal sealed class AcceptBookingHandler(
    IAppDbContext db, ICurrentUser current, IFieldCipher cipher, IOptions<BookingOptions> options,
    INotificationService notifications, IAuditLogger audit, TimeProvider clock)
    : IRequestHandler<AcceptBookingCommand, BookingDto>
{
    public async Task<BookingDto> Handle(AcceptBookingCommand c, CancellationToken ct)
    {
        var userId = current.UserId ?? throw AppException.Unauthenticated();
        var o = options.Value;
        var now = clock.GetUtcNow().UtcDateTime;
        var b = await BookingGuard.LoadForTeacherAsync(db, c.Id, userId, ct);

        if (b.Status == BookingStatus.PendingTeacherApproval && b.ExpiresAtUtc <= now)
            throw AppException.Of(410, "BOOKING_EXPIRED", "انتهت مهلة قبول الطلب.");

        db.BookingStatusHistory.Add(b.MoveTo(BookingStatus.PendingPayment, userId, null, now));
        b.ExpiresAtUtc = now.AddMinutes(o.PaymentWindowMinutes); // مهلة الدفع؛ الفترة تبقى محجوزة خلالها
        audit.Log("booking.accepted", nameof(Booking), b.Id.ToString());
        BookingNotices.Accepted(notifications, b);
        await db.SaveChangesAsync(ct);
        await notifications.FlushOutboundAsync(ct);

        return await BookingViews.BuildAsync(db, cipher, b, userId, now, o, ct);
    }
}

public sealed record RejectBookingCommand(Guid Id, string? Reason) : IRequest<BookingDto>;

public sealed class RejectBookingValidator : AbstractValidator<RejectBookingCommand>
{
    public RejectBookingValidator() =>
        RuleFor(x => x.Reason).NotEmpty().MaximumLength(300).WithMessage("سبب الرفض مطلوب.");
}

internal sealed class RejectBookingHandler(
    IAppDbContext db, ICurrentUser current, IFieldCipher cipher, IOptions<BookingOptions> options,
    INotificationService notifications, IAuditLogger audit, TimeProvider clock)
    : IRequestHandler<RejectBookingCommand, BookingDto>
{
    public async Task<BookingDto> Handle(RejectBookingCommand c, CancellationToken ct)
    {
        var userId = current.UserId ?? throw AppException.Unauthenticated();
        var now = clock.GetUtcNow().UtcDateTime;
        var b = await BookingGuard.LoadForTeacherAsync(db, c.Id, userId, ct);

        db.BookingStatusHistory.Add(b.MoveTo(BookingStatus.Rejected, userId, c.Reason!.Trim(), now));
        b.ExpiresAtUtc = null;
        await BookingGuard.ReleaseSlotAsync(db, b.SlotId, ct);
        audit.Log("booking.rejected", nameof(Booking), b.Id.ToString(), after: new { Reason = c.Reason });
        BookingNotices.Rejected(notifications, b);
        await db.SaveChangesAsync(ct);
        await notifications.FlushOutboundAsync(ct);

        return await BookingViews.BuildAsync(db, cipher, b, userId, now, options.Value, ct);
    }
}

// ───────────────────────── الإلغاء ومعاينته (FR-BKG-08) ─────────────────────────

public sealed record CancellationPreviewDto(
    bool CanCancel, int LessonRefundPercent, decimal LessonRefund, decimal TravelRefund, decimal TotalRefund, string Currency);

public sealed record CancellationPreviewQuery(Guid Id) : IRequest<CancellationPreviewDto>;

internal sealed class CancellationPreviewHandler(IAppDbContext db, ICurrentUser current, IOptions<BookingOptions> options, TimeProvider clock)
    : IRequestHandler<CancellationPreviewQuery, CancellationPreviewDto>
{
    public async Task<CancellationPreviewDto> Handle(CancellationPreviewQuery q, CancellationToken ct)
    {
        var userId = current.UserId ?? throw AppException.Unauthenticated();
        var b = await BookingGuard.LoadForParticipantAsync(db, q.Id, userId, ct);
        var byTeacher = userId == b.TeacherId;

        var can = CancelRule.CanCancel(b.Status, byTeacher);
        if (b.Status != BookingStatus.Confirmed)
            return new CancellationPreviewDto(can, 0, 0m, 0m, 0m, b.Currency); // لا مبلغ مدفوع قبل التأكيد

        var r = BookingGuard.ComputeRefund(b, byTeacher, clock.GetUtcNow().UtcDateTime, options.Value);
        return new CancellationPreviewDto(can, r.LessonRefundPercent, r.LessonRefund.Amount, r.TravelRefund.Amount, r.Total.Amount, b.Currency);
    }
}

internal static class CancelRule
{
    /// <summary>من يستطيع الإلغاء في أي حالة (القسم 7.1): الطالب قبل القبول أو بعد التأكيد، والمدرس بعد التأكيد فقط.</summary>
    public static bool CanCancel(BookingStatus s, bool byTeacher) =>
        byTeacher ? s == BookingStatus.Confirmed
                  : s is BookingStatus.PendingTeacherApproval or BookingStatus.Confirmed;
}

public sealed record CancelBookingCommand(Guid Id, string? Reason) : IRequest<BookingDto>;

public sealed class CancelBookingValidator : AbstractValidator<CancelBookingCommand>
{
    public CancelBookingValidator() => RuleFor(x => x.Reason).MaximumLength(300);
}

internal sealed class CancelBookingHandler(
    IAppDbContext db, ICurrentUser current, IFieldCipher cipher, IOptions<BookingOptions> options,
    IOptions<PaymentOptions> paymentOptions, IRefundProcessor refunds, INotificationService notifications, IAuditLogger audit, TimeProvider clock)
    : IRequestHandler<CancelBookingCommand, BookingDto>
{
    public async Task<BookingDto> Handle(CancelBookingCommand c, CancellationToken ct)
    {
        var userId = current.UserId ?? throw AppException.Unauthenticated();
        var o = options.Value;
        var now = clock.GetUtcNow().UtcDateTime;
        var b = await BookingGuard.LoadForParticipantAsync(db, c.Id, userId, ct);
        var byTeacher = userId == b.TeacherId;

        if (!CancelRule.CanCancel(b.Status, byTeacher))
            throw new InvalidStateTransitionException("Booking", b.Status.ToString(), BookingStatus.Cancelled.ToString());

        if (byTeacher && string.IsNullOrWhiteSpace(c.Reason))
            throw AppException.Validation("reason", "سبب الإلغاء مطلوب على المدرس.");

        var wasConfirmed = b.Status == BookingStatus.Confirmed;
        RefundDecision? refund = wasConfirmed ? BookingGuard.ComputeRefund(b, byTeacher, now, o) : null;

        db.BookingStatusHistory.Add(b.MoveTo(BookingStatus.Cancelled, userId, c.Reason?.Trim(), now));
        b.CancelledBy = userId;
        b.ExpiresAtUtc = null;
        b.RefundAmount = refund?.Total.Amount; // التنفيذ المالي الفعلي في المرحلة 5 اعتمادًا على هذا المبلغ
        if (b.StartUtc > now) await BookingGuard.ReleaseSlotAsync(db, b.SlotId, ct);
        await RescheduleGuard.CancelPendingAsync(db, b.Id, now, ct); // لا تبقى فترة مقترحة محجوزة

        // المرحلة 5: التزام الاسترداد يُحفظ مع الإلغاء في معاملة واحدة، وتنفيذه لدى المزود بعد الحفظ (ADR-004)
        var queued = wasConfirmed
            ? await Settlement.OnCancelledAsync(db, paymentOptions.Value, b, byTeacher, refund, userId, now, ct)
            : null;

        audit.Log("booking.cancelled", nameof(Booking), b.Id.ToString(),
            after: new { ByTeacher = byTeacher, RefundAmount = b.RefundAmount, RefundPercent = refund?.LessonRefundPercent });
        BookingNotices.Cancelled(notifications, b, byTeacher);
        await db.SaveChangesAsync(ct);
        await notifications.FlushOutboundAsync(ct);

        if (queued is not null) await refunds.TryProcessAsync(queued.Id, ct); // فشله لا يُفشل الإلغاء: يُعاد من المهمة الدورية

        return await BookingViews.BuildAsync(db, cipher, b, userId, now, o, ct);
    }
}

// ───────────────────────── تأكيد الدفع (تستدعيه المرحلة 5 من Webhook؛ ليس نقطة API) ─────────────────────────

public sealed record ConfirmBookingPaymentCommand(Guid BookingId) : IRequest;

internal sealed class ConfirmBookingPaymentHandler(IAppDbContext db, IFieldCipher cipher, IAuditLogger audit, TimeProvider clock)
    : IRequestHandler<ConfirmBookingPaymentCommand>
{
    public async Task Handle(ConfirmBookingPaymentCommand c, CancellationToken ct)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        var b = await db.Bookings.FirstOrDefaultAsync(x => x.Id == c.BookingId, ct) ?? throw AppException.NotFound();

        await BookingConfirmation.ApplyAsync(db, cipher, b, now, ct);
        audit.Log("booking.confirmed", nameof(Booking), b.Id.ToString());
        await db.SaveChangesAsync(ct);
    }
}

/// <summary>
/// تأكيد الحجز بعد دفع مؤكد: الحالة والفترة ورمز البدء. لا يحفظ؛ يستدعيه معالج الإشعار داخل معاملة الدفع نفسها
/// ليتأكد الحجز ويُسجَّل الدفع والدفتر معًا أو لا شيء (FR-PAY-02).
/// </summary>
internal static class BookingConfirmation
{
    public static async Task ApplyAsync(IAppDbContext db, IFieldCipher cipher, Booking b, DateTime now, CancellationToken ct)
    {
        db.BookingStatusHistory.Add(b.MoveTo(BookingStatus.Confirmed, null, "payment_succeeded", now));
        b.ExpiresAtUtc = null;

        var slot = await db.AvailabilitySlots.FirstOrDefaultAsync(s => s.Id == b.SlotId, ct);
        if (slot is not null) { slot.Status = SlotStatus.Booked; slot.Version++; }

        // رمز بدء الحصة (4 أرقام) للحضوري عند التأكيد (FR-LOC-06)، مشفّر
        var code = b.Mode == LessonMode.Home ? RandomNumberGenerator.GetInt32(0, 10_000).ToString("D4") : null;
        db.LessonSessions.Add(new LessonSession { BookingId = b.Id, StartCodeEnc = code is null ? null : cipher.Protect(code) });
    }
}

// ───────────────────────── بدء الحصة وإنهاؤها (FR-LSN-01/02، LOC-06) ─────────────────────────

public sealed record StartBookingCommand(Guid Id, string? StartCode) : IRequest<BookingDto>;

internal sealed class StartBookingHandler(
    IAppDbContext db, ICurrentUser current, IFieldCipher cipher, IOptions<BookingOptions> options, IAuditLogger audit,
    INotificationService notifications, TimeProvider clock)
    : IRequestHandler<StartBookingCommand, BookingDto>
{
    public async Task<BookingDto> Handle(StartBookingCommand c, CancellationToken ct)
    {
        var userId = current.UserId ?? throw AppException.Unauthenticated();
        var o = options.Value;
        var now = clock.GetUtcNow().UtcDateTime;
        var b = await BookingGuard.LoadForTeacherAsync(db, c.Id, userId, ct);

        if (b.Status != BookingStatus.Confirmed)
        {
            var why = b.Status switch
            {
                BookingStatus.InProgress => "الحصة بدأت بالفعل.",
                BookingStatus.Completed or BookingStatus.Disputed => "هذه الحصة انتهت بالفعل.",
                BookingStatus.PendingPayment => "لا يمكن بدء الحصة قبل أن يدفع الطالب ويتأكد الحجز.",
                BookingStatus.PendingTeacherApproval => "اقبل الطلب أولًا، ثم يدفع الطالب، ثم تبدأ الحصة.",
                _ => "هذا الحجز لم يعد قائمًا (ملغى أو مرفوض أو منتهٍ)، فلا يمكن بدء الحصة."
            };
            throw AppException.Of(409, ErrorCodes.InvalidStateTransition, why);
        }

        var opens = b.StartUtc.AddMinutes(-o.StartWindowEarlyMinutes);
        if (now < opens)
            throw AppException.Of(409, ErrorCodes.InvalidStateTransition,
                $"لا يمكن بدء الحصة الآن. موعدها {Riyadh.DayLabel(b.StartUtc, now)} الساعة {Riyadh.Time12(b.StartUtc)}، " +
                $"ويُتاح الزر قبل الموعد بـ {o.StartWindowEarlyMinutes} دقيقة، أي من الساعة {Riyadh.Time12(opens)}.");
        if (now > b.EndUtc)
            throw AppException.Of(409, ErrorCodes.InvalidStateTransition,
                $"انتهى وقت هذه الحصة (الساعة {Riyadh.Time12(b.EndUtc)}) فلا يمكن بدؤها الآن. إن كانت قد جرت فعلًا فتواصل مع الدعم.");

        var session = await db.LessonSessions.FirstOrDefaultAsync(s => s.BookingId == b.Id, ct);
        if (session is null)
        {
            session = new LessonSession { BookingId = b.Id };
            db.LessonSessions.Add(session);
        }

        if (b.Mode == LessonMode.Home)
        {
            if (session.FailedStartAttempts >= o.MaxStartCodeAttempts)
                throw AppException.Of(422, ErrorCodes.StartCodeInvalid, "تجاوزت عدد المحاولات. تواصل مع الدعم لبدء الحصة.", "startCode");

            var expected = session.StartCodeEnc is null ? "" : cipher.Unprotect(session.StartCodeEnc);
            var given = (c.StartCode ?? "").Trim();
            var ok = expected.Length > 0 && CryptographicOperations.FixedTimeEquals(
                Encoding.UTF8.GetBytes(expected), Encoding.UTF8.GetBytes(given));

            if (!ok)
            {
                session.FailedStartAttempts++;
                audit.Log("booking.start_code_failed", nameof(Booking), b.Id.ToString(), after: new { session.FailedStartAttempts });
                if (session.FailedStartAttempts >= o.MaxStartCodeAttempts)
                {
                    // تنبيه الدعم بعد 3 محاولات خاطئة (سيناريو القبول 10)
                    session.SupportAlertAtUtc = now;
                    audit.Log("booking.start_code_support_alert", nameof(Booking), b.Id.ToString());
                }
                await db.SaveChangesAsync(ct);
                var left = Math.Max(0, o.MaxStartCodeAttempts - session.FailedStartAttempts);
                throw AppException.Of(422, ErrorCodes.StartCodeInvalid,
                    left > 0 ? $"رمز البدء غير صحيح. اطلبه من الطالب (يظهر في صفحة حجوزاته). تبقّت لك {left} محاولات."
                             : "تجاوزت عدد المحاولات. تواصل مع الدعم لبدء الحصة.", "startCode");
            }
        }

        db.BookingStatusHistory.Add(b.MoveTo(BookingStatus.InProgress, userId, null, now));
        session.StartedAtUtc = now;
        audit.Log("booking.started", nameof(Booking), b.Id.ToString());
        await GuardianAlerts.QueueAsync(db, notifications, b, GuardianAlerts.Started, now, ct); // FR-LOC-07
        await db.SaveChangesAsync(ct);
        await notifications.FlushOutboundAsync(ct);

        return await BookingViews.BuildAsync(db, cipher, b, userId, now, o, ct);
    }
}

public sealed record CompleteBookingCommand(Guid Id) : IRequest<BookingDto>;

/// <summary>المدرس يسجّل الإنهاء؛ تبقى الحالة InProgress حتى تأكيد الطالب أو مرور 24 ساعة (القسم 7.1).</summary>
internal sealed class CompleteBookingHandler(
    IAppDbContext db, ICurrentUser current, IFieldCipher cipher, IOptions<BookingOptions> options, IAuditLogger audit,
    INotificationService notifications, TimeProvider clock)
    : IRequestHandler<CompleteBookingCommand, BookingDto>
{
    public async Task<BookingDto> Handle(CompleteBookingCommand c, CancellationToken ct)
    {
        var userId = current.UserId ?? throw AppException.Unauthenticated();
        var now = clock.GetUtcNow().UtcDateTime;
        var b = await BookingGuard.LoadForTeacherAsync(db, c.Id, userId, ct);

        var session = await db.LessonSessions.FirstOrDefaultAsync(s => s.BookingId == b.Id, ct);
        if (b.Status != BookingStatus.InProgress || session?.StartedAtUtc is null || session.EndedAtUtc is not null)
            throw new InvalidStateTransitionException("Booking", b.Status.ToString(), BookingStatus.Completed.ToString());

        session.EndedAtUtc = now;
        audit.Log("booking.teacher_ended", nameof(Booking), b.Id.ToString());
        await GuardianAlerts.QueueAsync(db, notifications, b, GuardianAlerts.Ended, now, ct); // FR-LOC-07
        await db.SaveChangesAsync(ct);
        await notifications.FlushOutboundAsync(ct);

        return await BookingViews.BuildAsync(db, cipher, b, userId, now, options.Value, ct);
    }
}

public sealed record ConfirmCompletionCommand(Guid Id) : IRequest<BookingDto>;

internal sealed class ConfirmCompletionHandler(
    IAppDbContext db, ICurrentUser current, IFieldCipher cipher, IOptions<BookingOptions> options,
    IOptions<PaymentOptions> paymentOptions, INotificationService notifications, IAuditLogger audit, TimeProvider clock)
    : IRequestHandler<ConfirmCompletionCommand, BookingDto>
{
    public async Task<BookingDto> Handle(ConfirmCompletionCommand c, CancellationToken ct)
    {
        var userId = current.UserId ?? throw AppException.Unauthenticated();
        var now = clock.GetUtcNow().UtcDateTime;
        var b = await BookingGuard.LoadForStudentAsync(db, c.Id, userId, ct);

        var session = await db.LessonSessions.FirstOrDefaultAsync(s => s.BookingId == b.Id, ct);
        if (session?.EndedAtUtc is null)
            throw AppException.Of(409, ErrorCodes.InvalidStateTransition, "لم يسجّل المدرس إنهاء الحصة بعد.");

        db.BookingStatusHistory.Add(b.MoveTo(BookingStatus.Completed, userId, null, now));
        session.CompletionSource = CompletionSource.Manual;
        await Settlement.OnCompletedAsync(db, paymentOptions.Value, b, now, ct);
        await Nibras.Application.Coupons.Referrals.RewardAsync(db, notifications, b, now, ct);
        audit.Log("booking.completed", nameof(Booking), b.Id.ToString(), after: new { Source = "Manual" });
        BookingNotices.ReviewRequested(notifications, b);
        await db.SaveChangesAsync(ct);
        await notifications.FlushOutboundAsync(ct);

        return await BookingViews.BuildAsync(db, cipher, b, userId, now, options.Value, ct);
    }
}

// ───────────────────────── المهام الدورية: انتهاء المهل والاكتمال التلقائي (FR-BKG-06، LSN-02) ─────────────────────────

public sealed record MaintenanceResult(int Expired, int AutoCompleted, int RescheduleClosed = 0);

public interface IBookingMaintenance
{
    Task<MaintenanceResult> RunAsync(CancellationToken ct);
}

public sealed class BookingMaintenance(
    IAppDbContext db, IOptions<BookingOptions> options, IOptions<PaymentOptions> paymentOptions,
    INotificationService notifications, IAuditLogger audit, TimeProvider clock)
    : IBookingMaintenance
{
    private const int BatchSize = 200;

    public async Task<MaintenanceResult> RunAsync(CancellationToken ct)
    {
        var now = clock.GetUtcNow().UtcDateTime;

        var expiring = await db.Bookings
            .Where(b => (b.Status == BookingStatus.PendingTeacherApproval || b.Status == BookingStatus.PendingPayment)
                        && b.ExpiresAtUtc != null && b.ExpiresAtUtc <= now)
            .OrderBy(b => b.ExpiresAtUtc).Take(BatchSize).ToListAsync(ct);

        foreach (var b in expiring)
        {
            db.BookingStatusHistory.Add(b.MoveTo(BookingStatus.Expired, null, "timeout", now));
            b.ExpiresAtUtc = null;
            await BookingGuard.ReleaseSlotAsync(db, b.SlotId, ct);
            await Settlement.CancelPendingPaymentsAsync(db, b.Id, "booking_expired", now, ct);
            audit.Log("booking.expired", nameof(Booking), b.Id.ToString());
            BookingNotices.Expired(notifications, b, "timeout");
        }

        var threshold = now.AddHours(-options.Value.AutoCompleteHours);
        var due = await (from s in db.LessonSessions
                         join b in db.Bookings on s.BookingId equals b.Id
                         where b.Status == BookingStatus.InProgress && s.EndedAtUtc != null && s.EndedAtUtc <= threshold
                         orderby s.EndedAtUtc
                         select new { Session = s, Booking = b }).Take(BatchSize).ToListAsync(ct);

        foreach (var x in due)
        {
            db.BookingStatusHistory.Add(x.Booking.MoveTo(BookingStatus.Completed, null, "auto_after_24h", now));
            x.Session.CompletionSource = CompletionSource.Auto;
            await Settlement.OnCompletedAsync(db, paymentOptions.Value, x.Booking, now, ct);
            await Nibras.Application.Coupons.Referrals.RewardAsync(db, notifications, x.Booking, now, ct);
            audit.Log("booking.completed", nameof(Booking), x.Booking.Id.ToString(), after: new { Source = "Auto" });
            BookingNotices.ReviewRequested(notifications, x.Booking);
        }

        // طلبات إعادة الجدولة: انتهت مهلتها، أو لم يعد حجزها مؤكدًا ⇒ تُغلق وتُحرَّر فتراتها المقترحة
        var staleRequests = await (from r in db.RescheduleRequests
                                   join bk in db.Bookings on r.BookingId equals bk.Id
                                   where r.Status == RescheduleStatus.Pending
                                         && (r.ExpiresAtUtc <= now || bk.Status != BookingStatus.Confirmed)
                                   orderby r.ExpiresAtUtc
                                   select r).Take(BatchSize).ToListAsync(ct);
        foreach (var r in staleRequests)
        {
            var timedOut = r.ExpiresAtUtc <= now;
            await RescheduleGuard.CloseAsync(db, r, timedOut ? RescheduleStatus.Expired : RescheduleStatus.Cancelled, null,
                timedOut ? "timeout" : "booking_not_confirmed", now, ct);
        }

        if (expiring.Count + due.Count + staleRequests.Count > 0)
        {
            try
            {
                await db.SaveChangesAsync(ct);
                await notifications.FlushOutboundAsync(ct);
            }
            catch (DbUpdateConcurrencyException) { /* تعارض مع حجز متزامن: تُعاد المحاولة في الدورة التالية */ }
        }

        return new MaintenanceResult(expiring.Count, due.Count, staleRequests.Count);
    }
}

// ───────────────────────── إيقاف المدرس (FR-TCH-08) ─────────────────────────

/// <summary>تنفيذ ITeacherSuspensionHook: تنتهي الطلبات المعلقة، وتُحال المؤكدة للمراجعة اليدوية. يحفظها قرار الإيقاف نفسه.</summary>
public sealed class BookingSuspensionHook(IAppDbContext db, INotificationService notifications, IAuditLogger audit, TimeProvider clock)
    : ITeacherSuspensionHook
{
    public async Task OnSuspendedAsync(Guid teacherId, CancellationToken ct)
    {
        var now = clock.GetUtcNow().UtcDateTime;

        var pending = await db.Bookings.Where(b => b.TeacherId == teacherId &&
            (b.Status == BookingStatus.PendingTeacherApproval || b.Status == BookingStatus.PendingPayment)).ToListAsync(ct);
        foreach (var b in pending)
        {
            db.BookingStatusHistory.Add(b.MoveTo(BookingStatus.Expired, null, "teacher_suspended", now));
            b.ExpiresAtUtc = null;
            await BookingGuard.ReleaseSlotAsync(db, b.SlotId, ct);
            await Settlement.CancelPendingPaymentsAsync(db, b.Id, "teacher_suspended", now, ct);
            BookingNotices.Expired(notifications, b, "teacher_suspended");
        }

        var confirmed = await db.Bookings.Where(b => b.TeacherId == teacherId &&
            (b.Status == BookingStatus.Confirmed || b.Status == BookingStatus.InProgress)).ToListAsync(ct);
        foreach (var b in confirmed)
        {
            b.NeedsManualReview = true;
            b.UpdatedAtUtc = now;
        }

        audit.Log("teacher.suspension_bookings_handled", "TeacherProfile", teacherId.ToString(),
            after: new { Expired = pending.Count, FlaggedForReview = confirmed.Count });
    }
}
