using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Nibras.Application.Abstractions;
using Nibras.Application.Common;
using Nibras.Domain.Bookings;

namespace Nibras.Application.Bookings;

public sealed record AddressDto(
    Guid Id, int CityId, string CityNameAr, int DistrictId, string DistrictNameAr,
    string? Label, string? Details, bool IsDefault);

internal static class AddressViews
{
    public static async Task<List<AddressDto>> ForUserAsync(IAppDbContext db, IFieldCipher cipher, Guid userId, CancellationToken ct)
    {
        var rows = await (from a in db.StudentAddresses.AsNoTracking()
                          where a.UserId == userId
                          join c in db.Cities.AsNoTracking() on a.CityId equals c.Id
                          join d in db.Districts.AsNoTracking() on a.DistrictId equals d.Id
                          orderby a.CreatedAtUtc
                          select new { a.Id, a.CityId, CityName = c.NameAr, a.DistrictId, DistrictName = d.NameAr, a.Label, a.DetailsEnc, a.IsDefault })
            .ToListAsync(ct);

        return rows.Select(r => new AddressDto(r.Id, r.CityId, r.CityName, r.DistrictId, r.DistrictName, r.Label,
            r.DetailsEnc is null ? null : SafeUnprotect(cipher, r.DetailsEnc), r.IsDefault)).ToList();
    }

    /// <summary>مفتاح التشفير القديم مفقود: تبقى قائمة العناوين تعمل بلا تفاصيل بدل 500 على الصفحة كلها.</summary>
    private static string? SafeUnprotect(IFieldCipher cipher, string enc)
    {
        try { return cipher.Unprotect(enc); }
        catch (System.Security.Cryptography.CryptographicException) { return null; }
    }
}

public sealed record ListAddressesQuery : IRequest<IReadOnlyList<AddressDto>>;

internal sealed class ListAddressesHandler(IAppDbContext db, IFieldCipher cipher, ICurrentUser current)
    : IRequestHandler<ListAddressesQuery, IReadOnlyList<AddressDto>>
{
    public async Task<IReadOnlyList<AddressDto>> Handle(ListAddressesQuery q, CancellationToken ct) =>
        await AddressViews.ForUserAsync(db, cipher, current.UserId ?? throw AppException.Unauthenticated(), ct);
}

public sealed record SaveAddressCommand(Guid? Id, int DistrictId, string? Label, string? Details, bool IsDefault)
    : IRequest<AddressDto>;

public sealed class SaveAddressValidator : AbstractValidator<SaveAddressCommand>
{
    public SaveAddressValidator()
    {
        RuleFor(x => x.DistrictId).GreaterThan(0);
        RuleFor(x => x.Label).MaximumLength(50);
        RuleFor(x => x.Details).MaximumLength(300);
    }
}

internal sealed class SaveAddressHandler(
    IAppDbContext db, IFieldCipher cipher, ICurrentUser current, IOptions<BookingOptions> options,
    IAuditLogger audit, TimeProvider clock) : IRequestHandler<SaveAddressCommand, AddressDto>
{
    public async Task<AddressDto> Handle(SaveAddressCommand c, CancellationToken ct)
    {
        var userId = current.UserId ?? throw AppException.Unauthenticated();

        var district = await (from d in db.Districts.AsNoTracking()
                              join city in db.Cities.AsNoTracking() on d.CityId equals city.Id
                              where d.Id == c.DistrictId && d.IsActive && city.IsActive
                              select new { d.Id, d.CityId }).FirstOrDefaultAsync(ct)
                       ?? throw AppException.Validation("districtId", "الحي غير موجود أو غير مفعّل.");

        var mine = await db.StudentAddresses.Where(a => a.UserId == userId).ToListAsync(ct);

        StudentAddress entity;
        var isNew = c.Id is null;
        if (isNew)
        {
            if (mine.Count >= options.Value.MaxAddresses)
                throw AppException.Validation("districtId", $"الحد الأقصى {options.Value.MaxAddresses} عناوين.");
            entity = new StudentAddress { UserId = userId, CreatedAtUtc = clock.GetUtcNow().UtcDateTime };
            db.StudentAddresses.Add(entity);
            mine.Add(entity);
        }
        else
        {
            // IDOR: عنوان غيري = 404 دون كشف
            entity = mine.FirstOrDefault(a => a.Id == c.Id) ?? throw AppException.NotFound();
        }

        entity.CityId = district.CityId;
        entity.DistrictId = district.Id;
        entity.Label = string.IsNullOrWhiteSpace(c.Label) ? null : c.Label.Trim();
        entity.DetailsEnc = string.IsNullOrWhiteSpace(c.Details) ? null : cipher.Protect(c.Details.Trim());

        // عنوان افتراضي واحد دائمًا (FR-LOC-02): أول عنوان يصبح افتراضيًا
        if (c.IsDefault || mine.Count == 1)
        {
            foreach (var a in mine) a.IsDefault = ReferenceEquals(a, entity);
        }
        else if (!c.IsDefault && entity.IsDefault && mine.All(a => !a.IsDefault || ReferenceEquals(a, entity)))
        {
            // لا يُلغى الافتراضي الوحيد ضمنيًا
            entity.IsDefault = true;
        }

        // لا تُسجَّل تفاصيل العنوان في التدقيق (بيانات سرية)
        audit.Log(isNew ? "address.created" : "address.updated", nameof(StudentAddress), entity.Id.ToString(),
            after: new { entity.DistrictId, entity.IsDefault });
        await db.SaveChangesAsync(ct);

        return (await AddressViews.ForUserAsync(db, cipher, userId, ct)).First(a => a.Id == entity.Id);
    }
}

public sealed record DeleteAddressCommand(Guid Id) : IRequest;

internal sealed class DeleteAddressHandler(IAppDbContext db, ICurrentUser current, IAuditLogger audit)
    : IRequestHandler<DeleteAddressCommand>
{
    public async Task Handle(DeleteAddressCommand c, CancellationToken ct)
    {
        var userId = current.UserId ?? throw AppException.Unauthenticated();
        var mine = await db.StudentAddresses.Where(a => a.UserId == userId).ToListAsync(ct);
        var entity = mine.FirstOrDefault(a => a.Id == c.Id) ?? throw AppException.NotFound();

        // لا حذف لعنوان مرتبط بحجز نشط
        var inUse = await db.Bookings.AnyAsync(b => b.AddressId == entity.Id &&
            (b.Status == BookingStatus.PendingTeacherApproval || b.Status == BookingStatus.PendingPayment ||
             b.Status == BookingStatus.Confirmed || b.Status == BookingStatus.InProgress), ct);
        if (inUse) throw AppException.Of(409, ErrorCodes.InvalidStateTransition, "العنوان مرتبط بحجز نشط.");

        db.StudentAddresses.Remove(entity);
        if (entity.IsDefault)
        {
            var next = mine.Where(a => a.Id != entity.Id).OrderBy(a => a.CreatedAtUtc).FirstOrDefault();
            if (next is not null) next.IsDefault = true;
        }

        audit.Log("address.deleted", nameof(StudentAddress), entity.Id.ToString());
        await db.SaveChangesAsync(ct);
    }
}
