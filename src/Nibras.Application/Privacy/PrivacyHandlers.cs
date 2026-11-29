using FluentValidation;
using MediatR;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Nibras.Application.Abstractions;
using Nibras.Application.Auth;
using Nibras.Application.Common;
using Nibras.Domain.Bookings;
using Nibras.Domain.Identity;

namespace Nibras.Application.Privacy;

// القسم 12.3: إجراء لطلبات أصحاب البيانات (الاطلاع والتصحيح والحذف والاعتراض) بمهلة وسجل ومسؤول.
// الاطلاع له تصدير ذاتي فوري. الحذف يُنفَّذ بالإخفاء (anonymization) لا بالمسح، لأن سجلات الحجوزات والمدفوعات يلزم الاحتفاظ بها
// (القسم 8.2). المهل والأسس النظامية والمدد الدقيقة تؤكدها المراجعة القانونية.

public sealed class PrivacyOptions
{
    public const string Section = "Privacy";

    /// <summary>مهلة الرد على الطلب بالأيام (مقترح 30، غير معتمد قانونيًا).</summary>
    public int ResponseDays { get; set; } = 30;
}

public sealed record DataRequestDto(
    Guid Id, DataRequestType Type, DataRequestStatus Status, string Details, DateTime CreatedAtUtc, DateTime DueAtUtc,
    bool IsOverdue, string? ResolutionNote, DateTime? ResolvedAtUtc);

public sealed record AdminDataRequestDto(
    Guid Id, Guid UserId, DataRequestType Type, DataRequestStatus Status, string Details, DateTime CreatedAtUtc, DateTime DueAtUtc,
    bool IsOverdue, Guid? AssignedTo, string? ResolutionNote, DateTime? ResolvedAtUtc);

internal static class PrivacyViews
{
    private static DateTime Utc(DateTime d) => DateTime.SpecifyKind(d, DateTimeKind.Utc);

    public static bool Open(DataRequestStatus s) => s is DataRequestStatus.Open or DataRequestStatus.InProgress;

    public static DataRequestDto ToDto(DataSubjectRequest r, DateTime now) => new(
        r.Id, r.Type, r.Status, r.Details, Utc(r.CreatedAtUtc), Utc(r.DueAtUtc), Open(r.Status) && r.DueAtUtc < now,
        r.ResolutionNote, r.ResolvedAtUtc is DateTime d ? Utc(d) : null);

    public static AdminDataRequestDto ToAdminDto(DataSubjectRequest r, DateTime now) => new(
        r.Id, r.UserId, r.Type, r.Status, r.Details, Utc(r.CreatedAtUtc), Utc(r.DueAtUtc), Open(r.Status) && r.DueAtUtc < now,
        r.AssignedTo, r.ResolutionNote, r.ResolvedAtUtc is DateTime d ? Utc(d) : null);
}

// ───────────────────────── طلبات المستخدم ─────────────────────────

public sealed record CreateDataRequestCommand(DataRequestType Type, string Details) : IRequest<DataRequestDto>;

public sealed class CreateDataRequestValidator : AbstractValidator<CreateDataRequestCommand>
{
    public CreateDataRequestValidator()
    {
        RuleFor(x => x.Type).IsInEnum();
        RuleFor(x => x.Details).NotEmpty().MaximumLength(1000);
    }
}

internal sealed class CreateDataRequestHandler(
    IAppDbContext db, ICurrentUser current, IOptions<PrivacyOptions> options, IAuditLogger audit, TimeProvider clock)
    : IRequestHandler<CreateDataRequestCommand, DataRequestDto>
{
    public async Task<DataRequestDto> Handle(CreateDataRequestCommand c, CancellationToken ct)
    {
        var userId = current.UserId ?? throw AppException.Unauthenticated();
        var now = clock.GetUtcNow().UtcDateTime;

        if (await db.DataSubjectRequests.AnyAsync(r => r.UserId == userId && r.Type == c.Type
                && (r.Status == DataRequestStatus.Open || r.Status == DataRequestStatus.InProgress), ct))
            throw AppException.Of(409, ErrorCodes.DuplicateRequest, "لديك طلب مفتوح من هذا النوع بالفعل.");

        var request = new DataSubjectRequest
        {
            UserId = userId, Type = c.Type, Details = c.Details.Trim(), CreatedAtUtc = now,
            DueAtUtc = now.AddDays(Math.Clamp(options.Value.ResponseDays, 1, 90))
        };
        db.DataSubjectRequests.Add(request);
        audit.Log("privacy.request_created", nameof(DataSubjectRequest), request.Id.ToString(),
            after: new { Type = c.Type.ToString() }, actorId: userId);
        await db.SaveChangesAsync(ct);
        return PrivacyViews.ToDto(request, now);
    }
}

public sealed record ListMyDataRequestsQuery : IRequest<IReadOnlyList<DataRequestDto>>;

internal sealed class ListMyDataRequestsHandler(IAppDbContext db, ICurrentUser current, TimeProvider clock)
    : IRequestHandler<ListMyDataRequestsQuery, IReadOnlyList<DataRequestDto>>
{
    public async Task<IReadOnlyList<DataRequestDto>> Handle(ListMyDataRequestsQuery q, CancellationToken ct)
    {
        var userId = current.UserId ?? throw AppException.Unauthenticated();
        var now = clock.GetUtcNow().UtcDateTime;
        var rows = await db.DataSubjectRequests.AsNoTracking().Where(r => r.UserId == userId)
            .OrderByDescending(r => r.CreatedAtUtc).ThenByDescending(r => r.Id).ToListAsync(ct);
        return rows.Select(r => PrivacyViews.ToDto(r, now)).ToList();
    }
}

// ───────────────────────── التصدير الذاتي (الاطلاع) ─────────────────────────

public sealed record ExportMyDataQuery : IRequest<object>;

internal sealed class ExportMyDataHandler(
    IAppDbContext db, UserManager<AppUser> users, ICurrentUser current, IFieldCipher cipher, IAuditLogger audit, TimeProvider clock)
    : IRequestHandler<ExportMyDataQuery, object>
{
    public async Task<object> Handle(ExportMyDataQuery q, CancellationToken ct)
    {
        var userId = current.UserId ?? throw AppException.Unauthenticated();
        var now = clock.GetUtcNow().UtcDateTime;
        var user = await users.FindByIdAsync(userId.ToString()) ?? throw AppException.NotFound();

        var profile = await db.UserProfiles.AsNoTracking().Where(p => p.UserId == userId).FirstOrDefaultAsync(ct);

        var addressRows = await db.StudentAddresses.AsNoTracking().Where(a => a.UserId == userId).ToListAsync(ct);
        var addresses = addressRows.Select(a => new
        {
            a.Id, a.CityId, a.DistrictId, a.Label, Details = a.DetailsEnc is null ? null : cipher.Unprotect(a.DetailsEnc), a.IsDefault
        }).ToList();

        var dependentIds = await db.ParentStudentLinks.AsNoTracking().Where(l => l.ParentUserId == userId && l.IsActive)
            .Select(l => l.StudentUserId).ToListAsync(ct);
        var dependents = await db.UserProfiles.AsNoTracking().Where(p => dependentIds.Contains(p.UserId))
            .Select(p => new { p.UserId, p.FullName, p.DisplayName, p.DateOfBirth }).ToListAsync(ct);

        // الإسقاط يتم في قاعدة البيانات بقيم خام ثم تُحوَّل التسميات في الذاكرة (ترجمة ToString للتعداد تختلف بين المزودات)
        var bookingRows = await db.Bookings.AsNoTracking().Where(b => b.StudentId == userId)
            .OrderByDescending(b => b.CreatedAtUtc)
            .Select(b => new { b.Id, b.TeacherId, b.SubjectId, b.StageId, b.Mode, b.Status, b.StartUtc, b.EndUtc,
                Price = b.PriceSnapshot, TravelFee = b.TravelFeeSnapshot, b.Currency, b.RefundAmount, b.CreatedAtUtc })
            .ToListAsync(ct);
        var bookings = bookingRows.Select(b => new { b.Id, b.TeacherId, b.SubjectId, b.StageId, Mode = b.Mode.ToString(),
            Status = b.Status.ToString(), b.StartUtc, b.EndUtc, b.Price, b.TravelFee, b.Currency, b.RefundAmount, b.CreatedAtUtc }).ToList();

        var paymentRows = await db.Payments.AsNoTracking()
            .Where(p => db.Bookings.Any(b => b.Id == p.BookingId && b.StudentId == userId))
            .Select(p => new { p.Id, p.BookingId, p.Provider, p.Amount, p.Currency, p.Status, p.RefundedAmount })
            .ToListAsync(ct);
        var payments = paymentRows.Select(p => new { p.Id, p.BookingId, p.Provider, p.Amount, p.Currency,
            Status = p.Status.ToString(), p.RefundedAmount }).ToList();

        var consentRows = await db.ConsentRecords.AsNoTracking().Where(c => c.UserId == userId)
            .Select(c => new { c.DocumentType, c.Version, c.AcceptedAtUtc }).ToListAsync(ct);
        var consents = consentRows.Select(c => new { DocumentType = c.DocumentType.ToString(), c.Version, c.AcceptedAtUtc }).ToList();

        var requestRows = await db.DataSubjectRequests.AsNoTracking().Where(r => r.UserId == userId)
            .Select(r => new { r.Id, r.Type, r.Status, r.CreatedAtUtc, r.ResolvedAtUtc }).ToListAsync(ct);
        var requests = requestRows.Select(r => new { r.Id, Type = r.Type.ToString(), Status = r.Status.ToString(), r.CreatedAtUtc, r.ResolvedAtUtc }).ToList();

        audit.Log("privacy.data_exported", nameof(AppUser), userId.ToString(), actorId: userId);
        await db.SaveChangesAsync(ct);

        return new
        {
            generatedAtUtc = now,
            account = new { user.Id, Identifier = user.UserName, user.Email, user.PhoneNumber, user.CreatedAtUtc },
            profile,
            addresses,
            dependents,
            bookings,
            payments,
            consents,
            dataRequests = requests,
            note = "يشمل هذا التصدير بياناتك الأساسية وحجوزاتك ومدفوعاتك وموافقاتك. بيانات إضافية (مثل محتوى الرسائل والتقييمات) تُطلب عبر طلب اطلاع للدعم."
        };
    }
}

// ───────────────────────── إدارة الطلبات (الدعم) ─────────────────────────

public sealed record ListDataRequestsQuery(DataRequestStatus? Status, int? Page, int? PageSize) : IRequest<PagedResult<AdminDataRequestDto>>;

internal sealed class ListDataRequestsHandler(IAppDbContext db, TimeProvider clock)
    : IRequestHandler<ListDataRequestsQuery, PagedResult<AdminDataRequestDto>>
{
    public async Task<PagedResult<AdminDataRequestDto>> Handle(ListDataRequestsQuery q, CancellationToken ct)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        var (page, size) = Paging.Normalize(q.Page, q.PageSize);
        var query = db.DataSubjectRequests.AsNoTracking().AsQueryable();
        if (q.Status is DataRequestStatus s) query = query.Where(r => r.Status == s);

        var total = await query.CountAsync(ct);
        var rows = await query.OrderBy(r => r.DueAtUtc).ThenBy(r => r.Id).Skip((page - 1) * size).Take(size).ToListAsync(ct);
        return new PagedResult<AdminDataRequestDto>(rows.Select(r => PrivacyViews.ToAdminDto(r, now)).ToList(), page, size, total);
    }
}

public sealed record ResolveDataRequestCommand(Guid Id, DataRequestStatus Status, string? Note) : IRequest<AdminDataRequestDto>;

public sealed class ResolveDataRequestValidator : AbstractValidator<ResolveDataRequestCommand>
{
    public ResolveDataRequestValidator()
    {
        RuleFor(x => x.Status).IsInEnum().NotEqual(DataRequestStatus.Open).WithMessage("الحالة الجديدة: قيد المعالجة أو مكتمل أو مرفوض.");
        RuleFor(x => x.Note).MaximumLength(1000);
        RuleFor(x => x.Note).NotEmpty().When(x => x.Status == DataRequestStatus.Rejected).WithMessage("سبب الرفض مطلوب.");
    }
}

internal sealed class ResolveDataRequestHandler(
    IAppDbContext db, ICurrentUser current, IAuditLogger audit, INotificationService notifications, TimeProvider clock)
    : IRequestHandler<ResolveDataRequestCommand, AdminDataRequestDto>
{
    public async Task<AdminDataRequestDto> Handle(ResolveDataRequestCommand c, CancellationToken ct)
    {
        var staff = current.UserId ?? throw AppException.Unauthenticated();
        var now = clock.GetUtcNow().UtcDateTime;
        var r = await db.DataSubjectRequests.FirstOrDefaultAsync(x => x.Id == c.Id, ct) ?? throw AppException.NotFound();

        if (!PrivacyViews.Open(r.Status))
            throw AppException.Of(409, ErrorCodes.InvalidStateTransition, "الطلب مُغلق مسبقًا.");
        if (r.Status == c.Status)
            throw AppException.Of(409, ErrorCodes.InvalidStateTransition, "الطلب في هذه الحالة بالفعل.");
        if (r.Type == DataRequestType.Deletion && c.Status == DataRequestStatus.Completed)
            throw AppException.Of(409, ErrorCodes.InvalidStateTransition, "يُكمَل طلب الحذف بتنفيذ الإخفاء من المدير، لا بتغيير الحالة.");

        var before = r.Status;
        r.Status = c.Status;
        r.AssignedTo ??= staff;
        r.ResolutionNote = c.Note?.Trim();
        if (!PrivacyViews.Open(c.Status)) r.ResolvedAtUtc = now;

        notifications.Add(r.UserId, "privacy.request_updated", "تحديث على طلب بياناتك",
            c.Status switch
            {
                DataRequestStatus.InProgress => "بدأت معالجة طلبك.",
                DataRequestStatus.Completed => "اكتملت معالجة طلبك.",
                _ => "تعذّر تنفيذ طلبك. راجع سبب الرفض في صفحة حسابك."
            });
        audit.Log("privacy.request_updated", nameof(DataSubjectRequest), r.Id.ToString(),
            before: new { Status = before.ToString() }, after: new { Status = c.Status.ToString() }, actorId: staff);

        await db.SaveChangesAsync(ct);
        await notifications.FlushOutboundAsync(ct);
        return PrivacyViews.ToAdminDto(r, now);
    }
}

// ───────────────────────── تنفيذ الحذف بالإخفاء (المدير) ─────────────────────────

public sealed record AnonymizeAccountCommand(Guid RequestId) : IRequest<AdminDataRequestDto>;

internal sealed class AnonymizeAccountHandler(
    IAppDbContext db, UserManager<AppUser> users, ICurrentUser current, ISessionService sessions, IAuditLogger audit, TimeProvider clock)
    : IRequestHandler<AnonymizeAccountCommand, AdminDataRequestDto>
{
    private static readonly BookingStatus[] Active =
    [
        BookingStatus.PendingTeacherApproval, BookingStatus.PendingPayment, BookingStatus.Confirmed,
        BookingStatus.InProgress, BookingStatus.Disputed
    ];

    public async Task<AdminDataRequestDto> Handle(AnonymizeAccountCommand c, CancellationToken ct)
    {
        var admin = current.UserId ?? throw AppException.Unauthenticated();
        var now = clock.GetUtcNow().UtcDateTime;
        var r = await db.DataSubjectRequests.FirstOrDefaultAsync(x => x.Id == c.RequestId, ct) ?? throw AppException.NotFound();

        if (r.Type != DataRequestType.Deletion)
            throw AppException.Of(409, ErrorCodes.InvalidStateTransition, "هذا ليس طلب حذف.");
        if (r.Status != DataRequestStatus.InProgress)
            throw AppException.Of(409, ErrorCodes.InvalidStateTransition, "ابدأ معالجة الطلب (قيد المعالجة) قبل التنفيذ.");

        var user = await users.FindByIdAsync(r.UserId.ToString()) ?? throw AppException.NotFound();
        var roles = await users.GetRolesAsync(user);
        if (roles.Any(x => x is Roles.Teacher || Roles.IsStaffRole(x)))
            throw AppException.Of(409, ErrorCodes.InvalidStateTransition,
                "حسابات المدرسين والموظفين تُعالج يدويًا (التزامات مالية وتشغيلية).");

        var dependentIds = await db.ParentStudentLinks.Where(l => l.ParentUserId == user.Id).Select(l => l.StudentUserId).ToListAsync(ct);
        var owners = dependentIds.Append(user.Id).ToList();

        if (await db.Bookings.AnyAsync(b => (b.StudentId == user.Id || (b.BeneficiaryId != null && owners.Contains(b.BeneficiaryId.Value)))
                && Active.Contains(b.Status), ct))
            throw AppException.Of(409, ErrorCodes.InvalidStateTransition, "لدى الحساب حجوزات أو نزاعات جارية. أنهِها أو ألغِها قبل الحذف.");

        // الإخفاء: لا مسح لسجلات الحجوزات والمدفوعات (احتفاظ نظامي)، وتُزال كل بيانات التعريف
        var tag = "deleted-" + user.Id.ToString("N");
        await Scrub(user, tag, ct);
        foreach (var depId in dependentIds)
            if (await users.FindByIdAsync(depId.ToString()) is AppUser dep) await Scrub(dep, "deleted-" + dep.Id.ToString("N"), ct);

        foreach (var a in await db.StudentAddresses.Where(x => x.UserId == user.Id).ToListAsync(ct))
        {
            a.Label = null;
            a.DetailsEnc = null;
        }
        db.FavoriteTeachers.RemoveRange(await db.FavoriteTeachers.Where(f => f.UserId == user.Id).ToListAsync(ct));
        db.InAppNotifications.RemoveRange(await db.InAppNotifications.Where(n => n.UserId == user.Id).ToListAsync(ct));
        await sessions.RevokeAllForUserAsync(user.Id, ct);

        r.Status = DataRequestStatus.Completed;
        r.AssignedTo ??= admin;
        r.ResolvedAtUtc = now;
        r.ResolutionNote = "نُفِّذ الحذف بإخفاء بيانات التعريف مع الاحتفاظ بسجلات الحجوزات والمدفوعات نظاميًا.";

        audit.Log("privacy.account_anonymized", nameof(AppUser), user.Id.ToString(), after: new { r.Id }, actorId: admin);
        await db.SaveChangesAsync(ct);
        return PrivacyViews.ToAdminDto(r, now);
    }

    private async Task Scrub(AppUser u, string tag, CancellationToken ct)
    {
        await users.SetUserNameAsync(u, tag);
        await users.SetEmailAsync(u, null);
        await users.SetPhoneNumberAsync(u, null);
        await users.RemovePasswordAsync(u);
        await users.SetLockoutEnabledAsync(u, true);
        await users.SetLockoutEndDateAsync(u, DateTimeOffset.MaxValue);
        await users.UpdateSecurityStampAsync(u);
        u.IsSuspended = true;
        await users.UpdateAsync(u);

        var profile = await db.UserProfiles.FirstOrDefaultAsync(p => p.UserId == u.Id, ct);
        if (profile is not null)
        {
            profile.FullName = "مستخدم محذوف";
            profile.DisplayName = "مستخدم محذوف";
            profile.DateOfBirth = null;
            profile.Gender = null;
            profile.CityId = null;
        }
    }
}
