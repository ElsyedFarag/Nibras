using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Nibras.Application.Abstractions;
using Nibras.Application.Common;
using Nibras.Domain.Bookings;
using Nibras.Domain.Common;
using Nibras.Domain.Teachers;

namespace Nibras.Application.Bookings;

public sealed record BookingLocationDto(int DistrictId, string DistrictNameAr, string? Details);

public sealed record BookingDto(
    Guid Id, BookingStatus Status, string ViewerRole,
    Guid TeacherId, string TeacherDisplayName, string StudentDisplayName,
    int SubjectId, string SubjectNameAr, int StageId, string StageNameAr, LessonMode Mode,
    DateTime StartUtc, DateTime EndUtc, DateTime StartLocal, DateTime EndLocal,
    decimal Price, decimal TravelFee, decimal Total, string Currency,
    DateTime? ExpiresAtUtc, string? StatusReason, bool GuardianAcknowledged,
    BookingLocationDto? Location, string? StartCode, decimal? RefundAmount, DateTime CreatedAtUtc, bool TeacherEnded = false,
    Guid? SeriesId = null, int? PackageDiscountPercent = null, decimal? CouponDiscount = null, string? CouponCode = null);

public sealed record BookingListItemDto(
    Guid Id, BookingStatus Status, LessonMode Mode, DateTime StartUtc, DateTime EndUtc,
    decimal Total, string Currency, string SubjectNameAr, string CounterpartName, DateTime? ExpiresAtUtc,
    // حقول تحتاجها شاشات القوائم (كانت تُقرأ من الواجهة ولا تصل فتظهر فارغة/NaN)
    string StageNameAr = "", Guid TeacherId = default, string TeacherDisplayName = "", string StudentDisplayName = "",
    decimal Price = 0m, decimal TravelFee = 0m, string? StatusReason = null, decimal? RefundAmount = null, string? StartCode = null,
    bool TeacherEnded = false, Guid? SeriesId = null, int? PackageDiscountPercent = null,
    bool ViewerJoined = false);

internal static class BookingGuard
{
    /// <summary>الوصول لمن يملك الحجز فقط (الطالب/ولي الأمر أو المدرس). غيرهم 404 دون كشف (IDOR).</summary>
    public static async Task<Booking> LoadForParticipantAsync(IAppDbContext db, Guid id, Guid userId, CancellationToken ct) =>
        await db.Bookings.FirstOrDefaultAsync(b => b.Id == id && (b.StudentId == userId || b.TeacherId == userId), ct)
        ?? throw AppException.NotFound();

    public static async Task<Booking> LoadForTeacherAsync(IAppDbContext db, Guid id, Guid userId, CancellationToken ct) =>
        await db.Bookings.FirstOrDefaultAsync(b => b.Id == id && b.TeacherId == userId, ct) ?? throw AppException.NotFound();

    public static async Task<Booking> LoadForStudentAsync(IAppDbContext db, Guid id, Guid userId, CancellationToken ct) =>
        await db.Bookings.FirstOrDefaultAsync(b => b.Id == id && b.StudentId == userId, ct) ?? throw AppException.NotFound();

    /// <summary>تحرير الفترة المحجوزة (Held/Booked ← Open) مع زيادة رمز التزامن.</summary>
    public static async Task ReleaseSlotAsync(IAppDbContext db, Guid slotId, CancellationToken ct)
    {
        var slot = await db.AvailabilitySlots.FirstOrDefaultAsync(s => s.Id == slotId, ct);
        if (slot is null || slot.Status == SlotStatus.Open) return;
        slot.Status = SlotStatus.Open;
        slot.Version++;
    }

    public static CancellationTerms Terms(BookingOptions o) =>
        new(o.FullRefundHours, o.PartialRefundHours, o.PartialRefundPercent);

    /// <summary>المصدر الوحيد لحساب الاسترداد: يستخدمه الإلغاء الفعلي ومعاينته ليتطابق المعروض مع المسترد (FR-BKG-08).</summary>
    public static RefundDecision ComputeRefund(Booking b, bool byTeacher, DateTime now, BookingOptions o)
    {
        var price = new Money(b.PriceSnapshot, b.Currency);
        var travel = new Money(b.TravelFeeSnapshot, b.Currency);
        return byTeacher
            ? CancellationPolicy.ForTeacher(price, travel)
            : CancellationPolicy.ForStudent(price, travel, b.StartUtc, now, Terms(o));
    }
}

internal static class BookingViews
{
    private static DateTime Utc(DateTime d) => DateTime.SpecifyKind(d, DateTimeKind.Utc);

    public static async Task<BookingDto> BuildAsync(
        IAppDbContext db, IFieldCipher cipher, Booking b, Guid viewerId, DateTime now, BookingOptions options, CancellationToken ct)
    {
        var isStudentSide = viewerId == b.StudentId;

        var teacherName = await db.TeacherProfiles.AsNoTracking().Where(t => t.UserId == b.TeacherId)
            .Select(t => t.DisplayName).FirstOrDefaultAsync(ct) ?? "";
        var studentName = await db.UserProfiles.AsNoTracking().Where(p => p.UserId == (b.BeneficiaryId ?? b.StudentId))
            .Select(p => p.DisplayName).FirstOrDefaultAsync(ct) ?? "";
        var subjectName = await db.Subjects.AsNoTracking().Where(s => s.Id == b.SubjectId).Select(s => s.NameAr).FirstOrDefaultAsync(ct) ?? "";
        var stageName = await db.EducationStages.AsNoTracking().Where(s => s.Id == b.StageId).Select(s => s.NameAr).FirstOrDefaultAsync(ct) ?? "";

        BookingLocationDto? location = null;
        if (b.Mode == LessonMode.Home && b.AddressId is Guid addressId)
        {
            var addr = await db.StudentAddresses.AsNoTracking().FirstOrDefaultAsync(a => a.Id == addressId, ct);
            if (addr is not null)
            {
                var districtName = await db.Districts.AsNoTracking().Where(d => d.Id == addr.DistrictId)
                    .Select(d => d.NameAr).FirstOrDefaultAsync(ct) ?? "";

                // FR-LOC-04: العنوان التفصيلي للمدرس فقط بعد تأكيد الدفع وحتى N يومًا بعد الحصة
                var teacherMayView = b.Status is BookingStatus.Confirmed or BookingStatus.InProgress
                                         or BookingStatus.Completed or BookingStatus.Disputed
                                     && now <= b.EndUtc.AddDays(options.AddressHideAfterDays);

                var details = (isStudentSide || teacherMayView) && addr.DetailsEnc is not null
                    ? cipher.TryUnprotect(addr.DetailsEnc) : null;
                location = new BookingLocationDto(addr.DistrictId, districtName, details);
            }
        }

        // رمز البدء للطالب/ولي الأمر فقط، قبل الحصة (الحضوري)
        string? startCode = null;
        if (isStudentSide && b.Mode == LessonMode.Home && b.Status == BookingStatus.Confirmed)
        {
            var enc = await db.LessonSessions.AsNoTracking().Where(s => s.BookingId == b.Id)
                .Select(s => s.StartCodeEnc).FirstOrDefaultAsync(ct);
            if (enc is not null) startCode = cipher.TryUnprotect(enc);
        }

        // إنهاء الحصة خطوتان: المدرس يسجّل الإنهاء ثم الطالب يؤكد الاكتمال؛ نُظهر الحالة الوسيطة للواجهتين
        var teacherEnded = b.Status == BookingStatus.InProgress
            && await db.LessonSessions.AsNoTracking().AnyAsync(s => s.BookingId == b.Id && s.EndedAtUtc != null, ct);

        string? couponCode = null;
        if (b.CouponId is Guid cid && isStudentSide)
            couponCode = await db.Coupons.AsNoTracking().Where(x => x.Id == cid).Select(x => x.Code).FirstOrDefaultAsync(ct);

        return new BookingDto(
            b.Id, b.Status, isStudentSide ? "Student" : "Teacher",
            b.TeacherId, teacherName, studentName,
            b.SubjectId, subjectName, b.StageId, stageName, b.Mode,
            Utc(b.StartUtc), Utc(b.EndUtc), Riyadh.ToLocal(b.StartUtc), Riyadh.ToLocal(b.EndUtc),
            b.PriceSnapshot, b.TravelFeeSnapshot, b.Total, b.Currency,
            b.ExpiresAtUtc is null ? null : Utc(b.ExpiresAtUtc.Value), b.StatusReason, b.GuardianAcknowledged,
            location, startCode, b.RefundAmount, Utc(b.CreatedAtUtc), teacherEnded, b.SeriesId, b.PackageDiscountPercent,
            // الخصم يظهر للدافع فقط؛ المدرس يرى السعر المدفوع ومستحقه كما هو
            isStudentSide && b.DiscountSnapshot > 0m ? b.DiscountSnapshot : null, couponCode);
    }
}
