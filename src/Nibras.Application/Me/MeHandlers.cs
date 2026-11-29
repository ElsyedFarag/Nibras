using FluentValidation;
using MediatR;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Nibras.Application.Abstractions;
using Nibras.Application.Auth;
using Nibras.Application.Common;
using Nibras.Domain.Identity;

namespace Nibras.Application.Me;

// ───────────────────────── الملف الشخصي ─────────────────────────

public sealed record ProfileDto(
    Guid Id, string FullName, string DisplayName, Gender? Gender,
    int? CityId, string Locale, string? Email, string? PhoneNumber, IReadOnlyList<string> Roles,
    bool HasAvatar = false, long? AvatarVersion = null, bool ShowAvatarInReviews = true,
    bool EmailVerified = false, bool PhoneVerified = false, string PrimaryContact = "Email", DateOnly? DateOfBirth = null);

public sealed record GetProfileQuery : IRequest<ProfileDto>;

internal sealed class GetProfileHandler(IAppDbContext db, UserManager<AppUser> users, ICurrentUser current)
    : IRequestHandler<GetProfileQuery, ProfileDto>
{
    public async Task<ProfileDto> Handle(GetProfileQuery q, CancellationToken ct)
    {
        var userId = current.UserId ?? throw AppException.Unauthenticated();
        var user = await users.FindByIdAsync(userId.ToString()) ?? throw AppException.NotFound();
        var profile = await db.UserProfiles.AsNoTracking().FirstOrDefaultAsync(p => p.UserId == userId, ct)
                      ?? throw AppException.NotFound();
        var roles = (await users.GetRolesAsync(user)).ToList();

        return new ProfileDto(user.Id, profile.FullName, profile.DisplayName, profile.Gender,
            profile.CityId, profile.Locale, user.Email, user.PhoneNumber, roles,
            HasAvatar: profile.AvatarFileId != null, ShowAvatarInReviews: profile.ShowAvatarInReviews,
            AvatarVersion: profile.AvatarUpdatedAtUtc is DateTime v ? new DateTimeOffset(DateTime.SpecifyKind(v, DateTimeKind.Utc)).ToUnixTimeSeconds() : null,
            EmailVerified: user.EmailConfirmed, PhoneVerified: user.PhoneNumberConfirmed, PrimaryContact: user.IsEmailPrimary() ? "Email" : "Phone", DateOfBirth: profile.DateOfBirth);
    }
}

/// <summary>Gender وDateOfBirth: null = بلا تغيير (العملاء القدامى لا يمسحونهما). الميلاد لا يُمسح، يُعدَّل فقط.</summary>
public sealed record UpdateProfileCommand(string FullName, string DisplayName, string Locale, int? CityId, Gender? Gender = null, DateOnly? DateOfBirth = null)
    : IRequest<ProfileDto>;

public sealed class UpdateProfileValidator : AbstractValidator<UpdateProfileCommand>
{
    public UpdateProfileValidator()
    {
        RuleFor(x => x.FullName).NotEmpty().MinimumLength(3).MaximumLength(150);
        RuleFor(x => x.DisplayName).NotEmpty().MaximumLength(60);
        RuleFor(x => x.Locale).Must(l => l is "ar" or "en").WithMessage("اللغة غير مدعومة.");
        RuleFor(x => x.CityId).GreaterThan(0).When(x => x.CityId.HasValue);
        RuleFor(x => x.Gender).IsInEnum().When(x => x.Gender.HasValue).WithMessage("النوع غير صحيح.");
        // حساب المستخدم للبالغين فقط (التسجيل يشترط ذلك)؛ الأبناء القاصرون يُسجَّلون من ولي الأمر
        RuleFor(x => x.DateOfBirth)
            .Must(d =>
            {
                var today = DateOnly.FromDateTime(DateTime.UtcNow);
                return d!.Value <= today.AddYears(-18) && d.Value >= today.AddYears(-110);
            })
            .When(x => x.DateOfBirth.HasValue)
            .WithMessage("تاريخ الميلاد غير صحيح. يجب أن يكون عمر صاحب الحساب 18 سنة فأكثر.");
    }
}

internal sealed class UpdateProfileHandler(IAppDbContext db, IMediator mediator, ICurrentUser current, IAuditLogger audit)
    : IRequestHandler<UpdateProfileCommand, ProfileDto>
{
    public async Task<ProfileDto> Handle(UpdateProfileCommand c, CancellationToken ct)
    {
        var userId = current.UserId ?? throw AppException.Unauthenticated();
        var profile = await db.UserProfiles.FirstOrDefaultAsync(p => p.UserId == userId, ct)
                      ?? throw AppException.NotFound();

        var before = new { profile.FullName, profile.DisplayName, profile.Locale, profile.CityId, profile.Gender, profile.DateOfBirth };
        profile.FullName = c.FullName.Trim();
        profile.DisplayName = c.DisplayName.Trim();
        profile.Locale = c.Locale;
        profile.CityId = c.CityId;
        if (c.Gender.HasValue) profile.Gender = c.Gender;
        if (c.DateOfBirth.HasValue) profile.DateOfBirth = c.DateOfBirth;

        audit.Log("profile.updated", nameof(UserProfile), userId.ToString(), before,
            new { profile.FullName, profile.DisplayName, profile.Locale, profile.CityId, profile.Gender, profile.DateOfBirth });
        await db.SaveChangesAsync(ct);

        return await mediator.Send(new GetProfileQuery(), ct);
    }
}

// ───────────────────────── الأبناء التابعون (FR-AUTH-07) ─────────────────────────

public sealed record DependentDto(Guid Id, string FullName, Gender? Gender, DateOnly? DateOfBirth, GuardianRelationship Relationship);

public sealed record ListDependentsQuery : IRequest<IReadOnlyList<DependentDto>>;

internal sealed class ListDependentsHandler(IAppDbContext db, ICurrentUser current)
    : IRequestHandler<ListDependentsQuery, IReadOnlyList<DependentDto>>
{
    public async Task<IReadOnlyList<DependentDto>> Handle(ListDependentsQuery q, CancellationToken ct)
    {
        var parentId = current.UserId ?? throw AppException.Unauthenticated();

        return await (
            from l in db.ParentStudentLinks.AsNoTracking()
            where l.ParentUserId == parentId && l.IsActive
            join p in db.UserProfiles.AsNoTracking() on l.StudentUserId equals p.UserId
            orderby l.CreatedAtUtc
            select new DependentDto(l.StudentUserId, p.FullName, p.Gender, p.DateOfBirth, l.Relationship)
        ).ToListAsync(ct);
    }
}

public sealed record CreateDependentCommand(
    string FullName, Gender Gender, DateOnly DateOfBirth, GuardianRelationship Relationship, string GuardianDataConsentVersion)
    : IRequest<DependentDto>;

public sealed class CreateDependentValidator : AbstractValidator<CreateDependentCommand>
{
    public CreateDependentValidator()
    {
        RuleFor(x => x.FullName).NotEmpty().MinimumLength(2).MaximumLength(150);
        RuleFor(x => x.Gender).IsInEnum();
        RuleFor(x => x.Relationship).IsInEnum();
        RuleFor(x => x.GuardianDataConsentVersion).NotEmpty();
    }
}

internal sealed class CreateDependentHandler(
    UserManager<AppUser> users,
    IAppDbContext db,
    IConsentService consents,
    ICurrentUser current,
    IAuditLogger audit,
    TimeProvider clock) : IRequestHandler<CreateDependentCommand, DependentDto>
{
    public async Task<DependentDto> Handle(CreateDependentCommand c, CancellationToken ct)
    {
        var parentId = current.UserId ?? throw AppException.Unauthenticated();
        var now = clock.GetUtcNow().UtcDateTime;
        var today = DateOnly.FromDateTime(now);

        // التابع قاصر فقط: أقل من 18 سنة، وتاريخ الميلاد ليس في المستقبل
        if (c.DateOfBirth > today || c.DateOfBirth <= today.AddYears(-18))
            throw AppException.Validation("dateOfBirth", "التابع يجب أن يكون دون 18 سنة. البالغ يسجّل بحسابه الخاص.");

        // موافقة ولي الأمر على بيانات القاصر (القسم 12.3)
        await consents.AcceptAsync(parentId, ConsentDocumentType.GuardianData, c.GuardianDataConsentVersion, ct);

        await using var tx = await db.Database.BeginTransactionAsync(ct);

        var dependent = new AppUser
        {
            UserName = $"dependent-{Guid.NewGuid():N}",
            IsDependent = true,
            LockoutEnabled = true,
            LockoutEnd = DateTimeOffset.MaxValue, // لا دخول مباشر لحساب تابع
            CreatedAtUtc = now
        };

        var created = await users.CreateAsync(dependent);
        if (!created.Succeeded) throw AppException.FromIdentity(created.Errors);
        await users.AddToRoleAsync(dependent, Roles.Student);

        var name = c.FullName.Trim();
        db.UserProfiles.Add(new UserProfile
        {
            UserId = dependent.Id, FullName = name,
            DisplayName = name.Split(' ', StringSplitOptions.RemoveEmptyEntries)[0],
            Gender = c.Gender, DateOfBirth = c.DateOfBirth
        });
        db.ParentStudentLinks.Add(new ParentStudentLink
        {
            ParentUserId = parentId, StudentUserId = dependent.Id,
            Relationship = c.Relationship, CreatedAtUtc = now
        });

        audit.Log("dependent.created", nameof(ParentStudentLink), dependent.Id.ToString(),
            after: new { ParentId = parentId, c.Relationship });
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);

        return new DependentDto(dependent.Id, name, c.Gender, c.DateOfBirth, c.Relationship);
    }
}

// ───────────────────────── الموافقات (FR-AUTH-09) ─────────────────────────

public sealed record GetRequiredConsentsQuery : IRequest<IReadOnlyList<RequiredConsent>>;

internal sealed class GetRequiredConsentsHandler(IConsentService consents, ICurrentUser current)
    : IRequestHandler<GetRequiredConsentsQuery, IReadOnlyList<RequiredConsent>>
{
    public Task<IReadOnlyList<RequiredConsent>> Handle(GetRequiredConsentsQuery q, CancellationToken ct) =>
        consents.GetMissingAsync(current.UserId ?? throw AppException.Unauthenticated(), ct);
}

public sealed record AcceptConsentCommand(ConsentDocumentType DocumentType, string Version) : IRequest<MessageResponse>;

public sealed class AcceptConsentValidator : AbstractValidator<AcceptConsentCommand>
{
    public AcceptConsentValidator()
    {
        RuleFor(x => x.DocumentType).IsInEnum();
        RuleFor(x => x.Version).NotEmpty().MaximumLength(20);
    }
}

internal sealed class AcceptConsentHandler(IConsentService consents, ICurrentUser current, IAuditLogger audit, IAppDbContext db)
    : IRequestHandler<AcceptConsentCommand, MessageResponse>
{
    public async Task<MessageResponse> Handle(AcceptConsentCommand c, CancellationToken ct)
    {
        var userId = current.UserId ?? throw AppException.Unauthenticated();
        await consents.AcceptAsync(userId, c.DocumentType, c.Version, ct);
        audit.Log("consent.accepted", nameof(ConsentRecord), userId.ToString(), after: new { c.DocumentType, c.Version });
        await db.SaveChangesAsync(ct);
        return new MessageResponse("تم تسجيل الموافقة.");
    }
}
