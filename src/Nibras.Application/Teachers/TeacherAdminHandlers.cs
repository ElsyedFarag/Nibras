using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Nibras.Application.Abstractions;
using Nibras.Application.Common;
using Nibras.Domain.Common;
using Nibras.Domain.Teachers;

namespace Nibras.Application.Teachers;

public enum TeacherDecision { Approve = 1, Reject = 2, Suspend = 3 }

public enum PendingReviewType { NewProfile = 1, ChangeRequest = 2 }

public sealed record PendingTeacherDto(
    Guid UserId, string DisplayName, string LegalName, PendingReviewType ReviewType,
    TeacherVerificationStatus Status, DateTime? WaitingSinceUtc);

public sealed record ListPendingTeachersQuery(int? Page, int? PageSize) : IRequest<PagedResult<PendingTeacherDto>>;

internal sealed class ListPendingTeachersHandler(IAppDbContext db)
    : IRequestHandler<ListPendingTeachersQuery, PagedResult<PendingTeacherDto>>
{
    public async Task<PagedResult<PendingTeacherDto>> Handle(ListPendingTeachersQuery q, CancellationToken ct)
    {
        var (page, size) = Paging.Normalize(q.Page, q.PageSize);

        var withChange = db.TeacherChangeRequests.AsNoTracking()
            .Where(c => c.Status == ChangeRequestStatus.Pending).Select(c => c.TeacherId);

        var query = db.TeacherProfiles.AsNoTracking().Where(p =>
            p.VerificationStatus == TeacherVerificationStatus.PendingReview ||
            (p.VerificationStatus == TeacherVerificationStatus.Approved && withChange.Contains(p.UserId)));

        var total = await query.CountAsync(ct);
        var items = await query
            .OrderBy(p => p.SubmittedAtUtc).ThenBy(p => p.UserId)
            .Skip((page - 1) * size).Take(size)
            .Select(p => new PendingTeacherDto(
                p.UserId, p.DisplayName, p.LegalName,
                p.VerificationStatus == TeacherVerificationStatus.PendingReview
                    ? PendingReviewType.NewProfile : PendingReviewType.ChangeRequest,
                p.VerificationStatus, p.SubmittedAtUtc))
            .ToListAsync(ct);

        return new PagedResult<PendingTeacherDto>(items, page, size, total);
    }
}

public sealed record GetTeacherForReviewQuery(Guid TeacherId) : IRequest<MyTeacherProfileDto>;

internal sealed class GetTeacherForReviewHandler(IAppDbContext db)
    : IRequestHandler<GetTeacherForReviewQuery, MyTeacherProfileDto>
{
    public async Task<MyTeacherProfileDto> Handle(GetTeacherForReviewQuery q, CancellationToken ct)
    {
        var p = await db.TeacherProfiles.AsNoTracking().FirstOrDefaultAsync(x => x.UserId == q.TeacherId, ct)
                ?? throw AppException.NotFound();
        return await TeacherViews.BuildMineAsync(db, p, ct);
    }
}

public sealed record TeacherDecisionCommand(Guid TeacherId, TeacherDecision Decision, string? Reason)
    : IRequest<MyTeacherProfileDto>;

public sealed class TeacherDecisionValidator : AbstractValidator<TeacherDecisionCommand>
{
    public TeacherDecisionValidator()
    {
        RuleFor(x => x.Decision).IsInEnum();
        RuleFor(x => x.Reason).MaximumLength(500);
        RuleFor(x => x.Reason).NotEmpty()
            .When(x => x.Decision is TeacherDecision.Reject or TeacherDecision.Suspend)
            .WithMessage("السبب مطلوب عند الرفض أو الإيقاف.");
    }
}

internal sealed class TeacherDecisionHandler(
    IAppDbContext db, ICurrentUser current, IOptions<TeacherRules> rules,
    ITeacherSuspensionHook suspensionHook, INotificationService notifications, IAuditLogger audit, TimeProvider clock)
    : IRequestHandler<TeacherDecisionCommand, MyTeacherProfileDto>
{
    public async Task<MyTeacherProfileDto> Handle(TeacherDecisionCommand c, CancellationToken ct)
    {
        var reviewer = current.UserId ?? throw AppException.Unauthenticated();
        var now = clock.GetUtcNow().UtcDateTime;
        var reason = c.Reason?.Trim();

        var profile = await db.TeacherProfiles.FirstOrDefaultAsync(p => p.UserId == c.TeacherId, ct)
                      ?? throw AppException.NotFound();

        var before = profile.VerificationStatus;
        var action = c.Decision.ToString().ToLowerInvariant();

        switch (c.Decision)
        {
            case TeacherDecision.Approve when before == TeacherVerificationStatus.Approved:
            {
                // اعتماد تعديل جوهري معلّق (FR-TCH-07)
                var change = await TeacherViews.PendingChangeAsync(db, profile.UserId, ct)
                             ?? throw new InvalidStateTransitionException("TeacherProfile", before.ToString(), "Approved");
                await ApplyChangeAsync(profile, change, reviewer, now, ct);
                action = "approve_change";
                break;
            }

            case TeacherDecision.Approve:
                profile.Approve(reviewer, now); // PendingReview أو Suspended؛ غير ذلك يرمي 409
                if (before == TeacherVerificationStatus.PendingReview)
                    await ReviewPendingDocumentsAsync(profile.UserId, DocumentReviewStatus.Approved, null, reviewer, now, ct);
                break;

            case TeacherDecision.Reject when before == TeacherVerificationStatus.Approved:
            {
                var change = await TeacherViews.PendingChangeAsync(db, profile.UserId, ct)
                             ?? throw new InvalidStateTransitionException("TeacherProfile", before.ToString(), "Rejected");
                change.Status = ChangeRequestStatus.Rejected;
                change.ReviewedBy = reviewer;
                change.ReviewedAtUtc = now;
                change.Reason = reason;
                action = "reject_change";
                break;
            }

            case TeacherDecision.Reject:
                profile.Reject(reviewer, reason!, now);
                await ReviewPendingDocumentsAsync(profile.UserId, DocumentReviewStatus.Rejected, reason, reviewer, now, ct);
                break;

            case TeacherDecision.Suspend:
                profile.Suspend(reviewer, reason!, now);
                // FR-TCH-08: إلغاء الطلبات المعلقة وإحالة المؤكدة للمراجعة اليدوية (تُنفَّذ في المرحلة 4 ضمن نفس الحفظ)
                await suspensionHook.OnSuspendedAsync(profile.UserId, ct);
                break;

            default:
                throw AppException.Validation("decision", "قرار غير صالح.");
        }

        audit.Log($"teacher.decision.{action}", nameof(TeacherProfile), profile.UserId.ToString(),
            before: new { Status = before.ToString() },
            after: new { Status = profile.VerificationStatus.ToString(), profile.IsPublished, Reason = reason });

        // قرار الاعتماد/الرفض/الإيقاف إشعار نظامي للمدرس (الملحق ج)؛ سبب الرفض يراه المدرس أصلًا في ملفه
        var (type, title, body) = c.Decision switch
        {
            TeacherDecision.Approve => ("teacher.approved", "تم اعتماد حسابك", "اعتُمد ملفك كمدرس. يمكنك إدارة النشر من لوحتك."),
            TeacherDecision.Reject => ("teacher.rejected", "لم يُعتمد طلبك", $"لم يُعتمد طلبك أو تعديلك. السبب: {reason}"),
            _ => ("teacher.suspended", "تم إيقاف حسابك مؤقتًا", "أُوقف حسابك مؤقتًا. راجع ملفك أو تواصل مع الدعم.")
        };
        notifications.Add(profile.UserId, type, title, body);
        await db.SaveChangesAsync(ct);
        await notifications.FlushOutboundAsync(ct);

        return await TeacherViews.BuildMineAsync(db, profile, ct);
    }

    private async Task ApplyChangeAsync(TeacherProfile profile, TeacherChangeRequest change, Guid reviewer, DateTime now, CancellationToken ct)
    {
        var payload = TeacherViews.Deserialize(change.PayloadJson);

        if (payload.Offers is not null)
        {
            await OfferRules.ValidateAsync(db, rules.Value, profile.LessonModes, payload.Offers, ct);
            await OfferRules.ReplaceAsync(db, profile.UserId, payload.Offers, ct);
        }

        if (payload.LegalName is not null) profile.LegalName = payload.LegalName;
        if (payload.Qualification is not null) profile.Qualification = payload.Qualification;

        profile.UpdatedAtUtc = now;
        change.Status = ChangeRequestStatus.Approved;
        change.ReviewedBy = reviewer;
        change.ReviewedAtUtc = now;
    }

    private async Task ReviewPendingDocumentsAsync(
        Guid teacherId, DocumentReviewStatus status, string? reason, Guid reviewer, DateTime now, CancellationToken ct)
    {
        var docs = await db.TeacherDocuments
            .Where(d => d.TeacherId == teacherId && d.Status == DocumentReviewStatus.Pending).ToListAsync(ct);

        foreach (var d in docs)
        {
            d.Status = status;
            d.ReviewedBy = reviewer;
            d.ReviewedAt = now;
            d.RejectionReason = status == DocumentReviewStatus.Rejected ? reason : null;
        }
    }
}
