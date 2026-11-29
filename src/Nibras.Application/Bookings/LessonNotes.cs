using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Nibras.Application.Abstractions;
using Nibras.Application.Common;
using Nibras.Domain.Bookings;

namespace Nibras.Application.Bookings;

// ملخص الحصة والواجب: يكتبه المدرس بعد اكتمال الحصة، ويراه الطالب/ولي الأمر والمدرس فقط.

public sealed record LessonNoteDto(Guid BookingId, string Summary, string? Homework, DateTime UpdatedAtUtc);

public sealed record LessonNoteQuery(Guid BookingId) : IRequest<LessonNoteDto?>;

internal sealed class LessonNoteQueryHandler(IAppDbContext db, ICurrentUser current)
    : IRequestHandler<LessonNoteQuery, LessonNoteDto?>
{
    public async Task<LessonNoteDto?> Handle(LessonNoteQuery q, CancellationToken ct)
    {
        var userId = current.UserId ?? throw AppException.Unauthenticated();
        await BookingGuard.LoadForParticipantAsync(db, q.BookingId, userId, ct);
        return await db.LessonNotes.AsNoTracking().Where(n => n.BookingId == q.BookingId)
            .Select(n => new LessonNoteDto(n.BookingId, n.Summary, n.Homework, n.UpdatedAtUtc)).FirstOrDefaultAsync(ct);
    }
}

public sealed record SaveLessonNoteCommand(Guid BookingId, string? Summary, string? Homework) : IRequest<LessonNoteDto>;

public sealed class SaveLessonNoteValidator : AbstractValidator<SaveLessonNoteCommand>
{
    public SaveLessonNoteValidator()
    {
        RuleFor(x => x.Summary).NotEmpty().WithMessage("اكتب ملخصًا للحصة.")
            .MinimumLength(10).WithMessage("الملخص قصير جدًا (10 أحرف على الأقل).")
            .MaximumLength(2000).WithMessage("الملخص طويل (2000 حرف كحد أقصى).");
        RuleFor(x => x.Homework).MaximumLength(2000).WithMessage("نص الواجب طويل (2000 حرف كحد أقصى).");
    }
}

internal sealed class SaveLessonNoteHandler(IAppDbContext db, ICurrentUser current, INotificationService notifications, TimeProvider clock)
    : IRequestHandler<SaveLessonNoteCommand, LessonNoteDto>
{
    public async Task<LessonNoteDto> Handle(SaveLessonNoteCommand c, CancellationToken ct)
    {
        var userId = current.UserId ?? throw AppException.Unauthenticated();
        var b = await BookingGuard.LoadForTeacherAsync(db, c.BookingId, userId, ct);
        if (b.Status != BookingStatus.Completed)
            throw AppException.Validation("booking", "يمكن كتابة ملخص الحصة بعد اكتمالها فقط.");

        var now = clock.GetUtcNow().UtcDateTime;
        var homework = string.IsNullOrWhiteSpace(c.Homework) ? null : c.Homework.Trim();
        var note = await db.LessonNotes.FirstOrDefaultAsync(n => n.BookingId == b.Id, ct);
        var first = note is null;
        if (first)
        {
            note = new LessonNote { BookingId = b.Id, TeacherId = userId, CreatedAtUtc = now };
            db.LessonNotes.Add(note);
        }

        note!.Summary = c.Summary!.Trim();
        note.Homework = homework;
        note.UpdatedAtUtc = now;

        // إشعار الطالب عند أول نشر فقط، حتى لا تتكرر الإشعارات مع كل تعديل
        if (first)
            notifications.Add(b.StudentId, "lesson.note", "ملخص الحصة جاهز",
                homework is null ? "كتب المدرس ملخص الحصة." : "كتب المدرس ملخص الحصة وواجبًا جديدًا.");

        await db.SaveChangesAsync(ct);
        if (first) await notifications.FlushOutboundAsync(ct);
        return new LessonNoteDto(note.BookingId, note.Summary, note.Homework, note.UpdatedAtUtc);
    }
}
