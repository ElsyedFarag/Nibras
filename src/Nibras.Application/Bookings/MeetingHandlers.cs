using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Nibras.Application.Abstractions;
using Nibras.Application.Common;
using Nibras.Domain.Bookings;
using Nibras.Domain.Teachers;

namespace Nibras.Application.Bookings;

// FR-ONL-01..06: رابط اجتماع فريد لكل حجز أونلاين مؤكد، يظهر للطرفين قبل الموعد بـ StartWindowEarlyMinutes ويُغلق بعد النهاية بساعتين،
// ويُسجَّل أول دخول لكل طرف. لا يُخزَّن الرابط إلا مشفّرًا، ولا يُسجَّل في التدقيق أو السجلات.

public sealed record MeetingAccessDto(string Url, DateTime OpensAtUtc, DateTime ExpiresAtUtc, string JoinedAs);

public sealed record JoinMeetingCommand(Guid BookingId) : IRequest<MeetingAccessDto>;

internal sealed class JoinMeetingHandler(
    IAppDbContext db, ICurrentUser current, IFieldCipher cipher, IMeetingProvider meetings, IOptions<BookingOptions> options,
    IAuditLogger audit, INotificationService notifications, TimeProvider clock)
    : IRequestHandler<JoinMeetingCommand, MeetingAccessDto>
{
    private static DateTime Utc(DateTime d) => DateTime.SpecifyKind(d, DateTimeKind.Utc);

    public async Task<MeetingAccessDto> Handle(JoinMeetingCommand c, CancellationToken ct)
    {
        var userId = current.UserId ?? throw AppException.Unauthenticated();
        var o = options.Value;
        var now = clock.GetUtcNow().UtcDateTime;
        var b = await BookingGuard.LoadForParticipantAsync(db, c.BookingId, userId, ct);

        if (b.Mode != LessonMode.Online)
            throw AppException.Of(409, ErrorCodes.InvalidStateTransition, "رابط الاجتماع للدروس الأونلاين فقط.");
        if (b.Status is not (BookingStatus.Confirmed or BookingStatus.InProgress or BookingStatus.Completed))
            throw AppException.Of(409, ErrorCodes.InvalidStateTransition, "الرابط يتوفر بعد تأكيد الحجز بالدفع.");

        var opens = b.StartUtc.AddMinutes(-o.StartWindowEarlyMinutes);
        var expires = b.EndUtc.AddHours(o.MeetingExpiryHoursAfterEnd);
        if (now < opens)
            throw AppException.Of(409, ErrorCodes.InvalidStateTransition,
                $"يظهر الرابط قبل موعد الحصة بـ {o.StartWindowEarlyMinutes} دقيقة.");
        if (now > expires)
            throw AppException.Of(409, ErrorCodes.InvalidStateTransition, "انتهت صلاحية رابط هذه الحصة.");

        var session = await db.LessonSessions.FirstOrDefaultAsync(s => s.BookingId == b.Id, ct);
        if (session is null)
        {
            session = new LessonSession { BookingId = b.Id };
            db.LessonSessions.Add(session);
            await db.SaveChangesAsync(ct);
        }

        string url;
        if (session.MeetingUrlEnc is null)
        {
            var room = await meetings.CreateRoomAsync(b.Id, b.StartUtc, b.EndUtc, ct);
            var enc = cipher.Protect(room.Url);

            // حجز ذري: ينجح طرف واحد فقط في كتابة الغرفة، والآخر يقرأ ما كتبه الفائز فيبقى رابط واحد لكل حجز
            var claimed = await db.LessonSessions
                .Where(s => s.BookingId == b.Id && s.MeetingUrlEnc == null)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.MeetingId, room.Id).SetProperty(x => x.MeetingUrlEnc, enc), ct);
            if (claimed == 1)
            {
                url = room.Url;
                audit.Log("meeting.room_created", nameof(Booking), b.Id.ToString());
            }
            else
            {
                var winner = await db.LessonSessions.AsNoTracking().Where(s => s.BookingId == b.Id)
                    .Select(s => s.MeetingUrlEnc).FirstAsync(ct);
                url = cipher.Unprotect(winner!);
            }
        }
        else url = cipher.Unprotect(session.MeetingUrlEnc);

        var asTeacher = userId == b.TeacherId;
        if (asTeacher)
        {
            if (session.TeacherJoinedAtUtc is null)
            {
                session.TeacherJoinedAtUtc = now;
                audit.Log("meeting.joined", nameof(Booking), b.Id.ToString(), after: new { Side = "Teacher" }, actorId: userId);

                // FR-ONL-06: ولي الأمر (صاحب الحجز) يُخطَر عند دخول المدرس لحصة القاصر
                if (b.BeneficiaryId is not null)
                    notifications.Add(b.StudentId, "lesson.online_joined", "دخل المدرس الحصة الأونلاين",
                        "دخل المدرس غرفة الحصة. يمكنكم الدخول من صفحة حجوزاتكم.", b.Id);
            }
        }
        else if (session.StudentJoinedAtUtc is null)
        {
            session.StudentJoinedAtUtc = now;
            audit.Log("meeting.joined", nameof(Booking), b.Id.ToString(), after: new { Side = "Student" }, actorId: userId);
        }

        await db.SaveChangesAsync(ct);
        await notifications.FlushOutboundAsync(ct);

        // رابط شخصي برمز قصير العمر (إن كان المزود يدعم JWT): المدرس مشرف والطالب مشارك، والتسجيل غير مفعّل
        var name = await db.UserProfiles.AsNoTracking().Where(x => x.UserId == userId).Select(x => x.DisplayName).FirstOrDefaultAsync(ct);
        var personal = meetings.JoinUrl(url, new MeetingParticipant(userId, name ?? "", asTeacher), Utc(expires));
        return new MeetingAccessDto(personal, Utc(opens), Utc(expires), asTeacher ? "Teacher" : "Student");
    }
}
