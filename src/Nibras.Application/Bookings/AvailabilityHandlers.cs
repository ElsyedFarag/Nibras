using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Nibras.Application.Abstractions;
using Nibras.Application.Common;
using Nibras.Application.Teachers;
using Nibras.Domain.Bookings;
using Nibras.Domain.Teachers;

namespace Nibras.Application.Bookings;

// ───────────────────────── تخطيط الفترات (دالة نقية قابلة للاختبار) ─────────────────────────

public readonly record struct PlannedSlot(DateTime StartUtc, DateTime EndUtc, LessonMode Mode);

public static class SlotPlanner
{
    /// <summary>
    /// يولّد الفترات من القواعد الأسبوعية بالتوقيت المحلي (الرياض) ويخزّنها UTC، مع استبعاد الاستثناءات والماضي.
    /// القواعد المتداخلة في النافذة نفسها لا تنتج فترات مكررة: الأولى تفوز وتُدمج الأنماط عند تطابق البداية.
    /// </summary>
    public static List<PlannedSlot> Plan(
        IReadOnlyList<AvailabilityRule> rules, IReadOnlyList<AvailabilityException> exceptions,
        DateOnly todayLocal, int weeks, DateTime nowUtc, int minLeadHours)
    {
        var result = new Dictionary<DateTime, PlannedSlot>();
        var earliest = nowUtc.AddHours(minLeadHours);

        for (var d = 0; d < weeks * 7; d++)
        {
            var date = todayLocal.AddDays(d);
            var dayExceptions = exceptions.Where(e => e.Date == date).ToList();

            foreach (var rule in rules.Where(r => r.DayOfWeek == date.DayOfWeek
                                                  && (r.ValidFrom is null || date >= r.ValidFrom)
                                                  && (r.ValidTo is null || date <= r.ValidTo)))
            {
                var t = rule.StartLocal.ToTimeSpan();
                var end = rule.EndLocal.ToTimeSpan();
                var len = TimeSpan.FromMinutes(rule.SlotMinutes);
                var step = TimeSpan.FromMinutes(rule.SlotMinutes + rule.BufferMinutes);

                while (t + len <= end)
                {
                    var slotStart = t;
                    var slotEnd = t + len;
                    t += step;

                    if (dayExceptions.Any(e => Blocks(e, slotStart, slotEnd))) continue;

                    var startUtc = Riyadh.ToUtc(date, TimeOnly.FromTimeSpan(slotStart));
                    if (startUtc < earliest) continue;

                    var endUtc = startUtc + len;
                    if (result.TryGetValue(startUtc, out var existing))
                    {
                        // نفس البداية والنهاية: دمج الأنماط. نهاية مختلفة: الأولى تفوز.
                        if (existing.EndUtc == endUtc) result[startUtc] = existing with { Mode = existing.Mode | rule.Mode };
                    }
                    else
                    {
                        result[startUtc] = new PlannedSlot(startUtc, endUtc, rule.Mode);
                    }
                }
            }
        }

        // إزالة التداخل بين فترات من قواعد مختلفة (الأبكر تفوز)
        var ordered = result.Values.OrderBy(s => s.StartUtc).ToList();
        var kept = new List<PlannedSlot>();
        foreach (var s in ordered)
        {
            if (kept.Count > 0 && s.StartUtc < kept[^1].EndUtc) continue;
            kept.Add(s);
        }
        return kept;
    }

    private static bool Blocks(AvailabilityException e, TimeSpan start, TimeSpan end)
    {
        if (e.StartLocal is null || e.EndLocal is null) return true; // يوم كامل
        return start < e.EndLocal.Value.ToTimeSpan() && end > e.StartLocal.Value.ToTimeSpan();
    }
}

public interface ISlotGenerator
{
    Task RegenerateAsync(Guid teacherId, CancellationToken ct);
    Task RegenerateAllAsync(CancellationToken ct);
}

public sealed class SlotGenerator(IAppDbContext db, IOptions<BookingOptions> options, TimeProvider clock) : ISlotGenerator
{
    public async Task RegenerateAsync(Guid teacherId, CancellationToken ct)
    {
        var o = options.Value;
        var now = clock.GetUtcNow().UtcDateTime;

        var rules = await db.AvailabilityRules.AsNoTracking().Where(r => r.TeacherId == teacherId).ToListAsync(ct);
        var exceptions = await db.AvailabilityExceptions.AsNoTracking().Where(e => e.TeacherId == teacherId).ToListAsync(ct);
        var planned = SlotPlanner.Plan(rules, exceptions, Riyadh.TodayLocal(now), o.GenerationWeeks, now, o.MinLeadHours);

        var existing = await db.AvailabilitySlots.Where(s => s.TeacherId == teacherId && s.EndUtc > now).ToListAsync(ct);
        var plannedByStart = planned.ToDictionary(p => p.StartUtc);
        var locked = existing.Where(s => s.Status != SlotStatus.Open).ToList(); // محجوزة/معلقة: لا تُمسّ

        foreach (var slot in existing.Where(s => s.Status == SlotStatus.Open))
        {
            if (plannedByStart.TryGetValue(slot.StartUtc, out var p) && !Overlaps(p, locked))
            {
                if (slot.EndUtc != p.EndUtc || slot.Mode != p.Mode)
                {
                    slot.EndUtc = p.EndUtc; slot.Mode = p.Mode; slot.Version++;
                }
                plannedByStart.Remove(slot.StartUtc);
            }
            else
            {
                db.AvailabilitySlots.Remove(slot);
                plannedByStart.Remove(slot.StartUtc);
            }
        }

        var existingStarts = existing.Select(s => s.StartUtc).ToHashSet();
        foreach (var p in plannedByStart.Values.Where(p => !existingStarts.Contains(p.StartUtc) && !Overlaps(p, locked)))
        {
            db.AvailabilitySlots.Add(new AvailabilitySlot
            {
                TeacherId = teacherId, StartUtc = p.StartUtc, EndUtc = p.EndUtc, Mode = p.Mode
            });
        }

        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            throw AppException.Of(409, ErrorCodes.SlotUnavailable, "تعارض مع حجز متزامن أثناء تحديث التوفر. أعد المحاولة.");
        }
    }

    public async Task RegenerateAllAsync(CancellationToken ct)
    {
        var teacherIds = await db.AvailabilityRules.AsNoTracking().Select(r => r.TeacherId).Distinct().ToListAsync(ct);
        foreach (var id in teacherIds) await RegenerateAsync(id, ct);
    }

    private static bool Overlaps(PlannedSlot p, List<AvailabilitySlot> locked) =>
        locked.Any(l => p.StartUtc < l.EndUtc && p.EndUtc > l.StartUtc);
}

// ───────────────────────── قواعد التوفر (GET·PUT /teacher/availability-rules) ─────────────────────────

public sealed record RuleInput(
    DayOfWeek DayOfWeek, TimeOnly StartLocal, TimeOnly EndLocal, int SlotMinutes, int BufferMinutes,
    LessonMode Mode, DateOnly? ValidFrom, DateOnly? ValidTo);

public sealed record RuleDto(
    Guid Id, DayOfWeek DayOfWeek, TimeOnly StartLocal, TimeOnly EndLocal, int SlotMinutes, int BufferMinutes,
    LessonMode Mode, DateOnly? ValidFrom, DateOnly? ValidTo);

public sealed record GetAvailabilityRulesQuery : IRequest<IReadOnlyList<RuleDto>>;

internal sealed class GetAvailabilityRulesHandler(IAppDbContext db, ICurrentUser current)
    : IRequestHandler<GetAvailabilityRulesQuery, IReadOnlyList<RuleDto>>
{
    public async Task<IReadOnlyList<RuleDto>> Handle(GetAvailabilityRulesQuery q, CancellationToken ct)
    {
        var profile = await TeacherGuard.LoadAsync(db, current, ct);
        return await db.AvailabilityRules.AsNoTracking().Where(r => r.TeacherId == profile.UserId)
            .OrderBy(r => r.DayOfWeek).ThenBy(r => r.StartLocal)
            .Select(r => new RuleDto(r.Id, r.DayOfWeek, r.StartLocal, r.EndLocal, r.SlotMinutes, r.BufferMinutes, r.Mode, r.ValidFrom, r.ValidTo))
            .ToListAsync(ct);
    }
}

public sealed record ReplaceAvailabilityRulesCommand(IReadOnlyList<RuleInput> Rules) : IRequest<IReadOnlyList<RuleDto>>;

public sealed class ReplaceAvailabilityRulesValidator : AbstractValidator<ReplaceAvailabilityRulesCommand>
{
    public ReplaceAvailabilityRulesValidator() => RuleFor(x => x.Rules).NotNull().Must(r => r.Count <= 50).WithMessage("حتى 50 قاعدة.");
}

internal sealed class ReplaceAvailabilityRulesHandler(
    IAppDbContext db, ICurrentUser current, IOptions<TeacherRules> teacherRules, ISlotGenerator generator,
    IAuditLogger audit, IMediator mediator) : IRequestHandler<ReplaceAvailabilityRulesCommand, IReadOnlyList<RuleDto>>
{
    public async Task<IReadOnlyList<RuleDto>> Handle(ReplaceAvailabilityRulesCommand c, CancellationToken ct)
    {
        var profile = await TeacherGuard.LoadAsync(db, current, ct);
        if (profile.VerificationStatus == TeacherVerificationStatus.Suspended) throw TeacherGuard.Locked(profile);

        foreach (var r in c.Rules)
        {
            if (!Enum.IsDefined(r.DayOfWeek)) throw AppException.Validation("rules", "يوم غير صالح.");
            if (r.StartLocal >= r.EndLocal) throw AppException.Validation("rules", "وقت البداية يجب أن يسبق النهاية.");
            if (!teacherRules.Value.AllowedDurationsMinutes.Contains(r.SlotMinutes))
                throw AppException.Validation("rules", "طول الفترة غير مسموح. المسموح: " + string.Join("، ", teacherRules.Value.AllowedDurationsMinutes) + " دقيقة.");
            if (r.BufferMinutes is < 0 or > 60) throw AppException.Validation("rules", "الفاصل بين الحصص من 0 إلى 60 دقيقة.");
            if ((r.EndLocal.ToTimeSpan() - r.StartLocal.ToTimeSpan()).TotalMinutes < r.SlotMinutes)
                throw AppException.Validation("rules", "النافذة أقصر من طول الفترة.");
            if (r.Mode is not (LessonMode.Home or LessonMode.Online or LessonMode.Both) || (r.Mode & ~profile.LessonModes) != 0)
                throw AppException.Validation("rules", "نمط القاعدة غير مفعّل في ملفك.");
            if (r.ValidFrom is not null && r.ValidTo is not null && r.ValidFrom > r.ValidTo)
                throw AppException.Validation("rules", "تاريخ بداية السريان بعد نهايته.");
        }

        // لا تداخل بين نوافذ اليوم الواحد (يمنع فترات متراكبة قابلة للحجز المزدوج)
        foreach (var day in c.Rules.GroupBy(r => r.DayOfWeek))
        {
            var sorted = day.OrderBy(r => r.StartLocal).ToList();
            for (var i = 1; i < sorted.Count; i++)
                if (sorted[i].StartLocal < sorted[i - 1].EndLocal)
                    throw AppException.Validation("rules", "نوافذ متداخلة في اليوم نفسه.");
        }

        var existing = await db.AvailabilityRules.Where(r => r.TeacherId == profile.UserId).ToListAsync(ct);
        db.AvailabilityRules.RemoveRange(existing);
        foreach (var r in c.Rules)
        {
            db.AvailabilityRules.Add(new AvailabilityRule
            {
                TeacherId = profile.UserId, DayOfWeek = r.DayOfWeek, StartLocal = r.StartLocal, EndLocal = r.EndLocal,
                SlotMinutes = r.SlotMinutes, BufferMinutes = r.BufferMinutes, Mode = r.Mode,
                ValidFrom = r.ValidFrom, ValidTo = r.ValidTo
            });
        }

        audit.Log("availability.rules_replaced", nameof(AvailabilityRule), profile.UserId.ToString(), after: new { Count = c.Rules.Count });
        await db.SaveChangesAsync(ct);
        await generator.RegenerateAsync(profile.UserId, ct);

        return await mediator.Send(new GetAvailabilityRulesQuery(), ct);
    }
}

// ───────────────────────── الاستثناءات (POST·DELETE /teacher/availability-exceptions) ─────────────────────────

public sealed record ExceptionDto(Guid Id, DateOnly Date, TimeOnly? StartLocal, TimeOnly? EndLocal, AvailabilityExceptionType Type, string? Reason);

public sealed record ListAvailabilityExceptionsQuery : IRequest<IReadOnlyList<ExceptionDto>>;

internal sealed class ListAvailabilityExceptionsHandler(IAppDbContext db, ICurrentUser current)
    : IRequestHandler<ListAvailabilityExceptionsQuery, IReadOnlyList<ExceptionDto>>
{
    public async Task<IReadOnlyList<ExceptionDto>> Handle(ListAvailabilityExceptionsQuery q, CancellationToken ct)
    {
        var profile = await TeacherGuard.LoadAsync(db, current, ct);
        return await db.AvailabilityExceptions.AsNoTracking().Where(e => e.TeacherId == profile.UserId)
            .OrderBy(e => e.Date).ThenBy(e => e.StartLocal)
            .Select(e => new ExceptionDto(e.Id, e.Date, e.StartLocal, e.EndLocal, e.Type, e.Reason))
            .ToListAsync(ct);
    }
}

public sealed record AddAvailabilityExceptionCommand(
    DateOnly Date, TimeOnly? StartLocal, TimeOnly? EndLocal, AvailabilityExceptionType Type, string? Reason) : IRequest<ExceptionDto>;

public sealed class AddAvailabilityExceptionValidator : AbstractValidator<AddAvailabilityExceptionCommand>
{
    public AddAvailabilityExceptionValidator()
    {
        RuleFor(x => x.Type).IsInEnum();
        RuleFor(x => x.Reason).MaximumLength(200);
        RuleFor(x => x).Must(x => (x.StartLocal is null) == (x.EndLocal is null))
            .OverridePropertyName("startLocal").WithMessage("حدّد وقتي البداية والنهاية معًا أو اتركهما فارغين ليوم كامل.");
        RuleFor(x => x).Must(x => x.StartLocal is null || x.StartLocal < x.EndLocal)
            .OverridePropertyName("startLocal").WithMessage("وقت البداية يجب أن يسبق النهاية.");
    }
}

internal sealed class AddAvailabilityExceptionHandler(
    IAppDbContext db, ICurrentUser current, ISlotGenerator generator, IAuditLogger audit, TimeProvider clock)
    : IRequestHandler<AddAvailabilityExceptionCommand, ExceptionDto>
{
    public async Task<ExceptionDto> Handle(AddAvailabilityExceptionCommand c, CancellationToken ct)
    {
        var profile = await TeacherGuard.LoadAsync(db, current, ct);
        if (profile.VerificationStatus == TeacherVerificationStatus.Suspended) throw TeacherGuard.Locked(profile);

        if (c.Date < Riyadh.TodayLocal(clock.GetUtcNow().UtcDateTime))
            throw AppException.Validation("date", "لا يمكن إضافة استثناء بتاريخ ماضٍ.");
        if (await db.AvailabilityExceptions.CountAsync(e => e.TeacherId == profile.UserId, ct) >= 200)
            throw AppException.Validation("date", "بلغت الحد الأقصى للاستثناءات.");

        var e = new AvailabilityException
        {
            TeacherId = profile.UserId, Date = c.Date, StartLocal = c.StartLocal, EndLocal = c.EndLocal,
            Type = c.Type, Reason = string.IsNullOrWhiteSpace(c.Reason) ? null : c.Reason.Trim()
        };
        db.AvailabilityExceptions.Add(e);
        audit.Log("availability.exception_added", nameof(AvailabilityException), e.Id.ToString(), after: new { c.Date, c.Type });
        await db.SaveChangesAsync(ct);
        await generator.RegenerateAsync(profile.UserId, ct);

        return new ExceptionDto(e.Id, e.Date, e.StartLocal, e.EndLocal, e.Type, e.Reason);
    }
}

public sealed record DeleteAvailabilityExceptionCommand(Guid Id) : IRequest;

internal sealed class DeleteAvailabilityExceptionHandler(
    IAppDbContext db, ICurrentUser current, ISlotGenerator generator, IAuditLogger audit)
    : IRequestHandler<DeleteAvailabilityExceptionCommand>
{
    public async Task Handle(DeleteAvailabilityExceptionCommand c, CancellationToken ct)
    {
        var profile = await TeacherGuard.LoadAsync(db, current, ct);
        var e = await db.AvailabilityExceptions.FirstOrDefaultAsync(x => x.Id == c.Id && x.TeacherId == profile.UserId, ct)
                ?? throw AppException.NotFound();

        db.AvailabilityExceptions.Remove(e);
        audit.Log("availability.exception_removed", nameof(AvailabilityException), c.Id.ToString());
        await db.SaveChangesAsync(ct);
        await generator.RegenerateAsync(profile.UserId, ct);
    }
}

// ───────────────────────── المواعيد المتاحة للعامة (GET /teachers/{id}/availability) ─────────────────────────

public sealed record SlotDto(
    Guid SlotId, DateTime StartUtc, DateTime EndUtc, DateTime StartLocal, DateTime EndLocal, int DurationMinutes, LessonMode Mode);

public sealed record GetTeacherAvailabilityQuery(Guid TeacherId, LessonMode? Mode, int? DistrictId, DateOnly? From, DateOnly? To)
    : IRequest<IReadOnlyList<SlotDto>>;

public sealed class GetTeacherAvailabilityValidator : AbstractValidator<GetTeacherAvailabilityQuery>
{
    public GetTeacherAvailabilityValidator()
    {
        RuleFor(x => x.Mode).Must(m => m is null or LessonMode.Home or LessonMode.Online).WithMessage("اختر نمط الحصة: منزلي أو عن بُعد.");
        RuleFor(x => x).Must(x => x.From is null || x.To is null || (x.From <= x.To && x.To.Value.DayNumber - x.From.Value.DayNumber <= 60))
            .OverridePropertyName("from").WithMessage("النطاق الزمني غير صالح (الحد الأقصى 60 يومًا).");
    }
}

internal sealed class GetTeacherAvailabilityHandler(IAppDbContext db, IOptions<BookingOptions> options, TimeProvider clock)
    : IRequestHandler<GetTeacherAvailabilityQuery, IReadOnlyList<SlotDto>>
{
    public async Task<IReadOnlyList<SlotDto>> Handle(GetTeacherAvailabilityQuery q, CancellationToken ct)
    {
        var visible = await db.TeacherProfiles.AsNoTracking().AnyAsync(t => t.UserId == q.TeacherId
            && t.VerificationStatus == TeacherVerificationStatus.Approved && t.IsPublished, ct);
        if (!visible) throw AppException.NotFound();

        if (q.Mode == LessonMode.Home && q.DistrictId is int did &&
            !await db.TeacherServiceAreas.AnyAsync(a => a.TeacherId == q.TeacherId && a.DistrictId == did && a.IsActive, ct))
            throw AppException.Of(422, ErrorCodes.OutOfServiceArea, "الحي خارج مناطق خدمة المدرس.", "districtId");

        var now = clock.GetUtcNow().UtcDateTime;
        var earliest = now.AddHours(options.Value.MinLeadHours);
        var today = Riyadh.TodayLocal(now);
        var from = q.From ?? today;
        var to = q.To ?? from.AddDays(14);
        var fromUtc = Riyadh.ToUtc(from, TimeOnly.MinValue);
        var toUtc = Riyadh.ToUtc(to.AddDays(1), TimeOnly.MinValue);

        var slots = db.AvailabilitySlots.AsNoTracking().Where(s => s.TeacherId == q.TeacherId
            && s.Status == SlotStatus.Open && s.StartUtc >= earliest && s.StartUtc >= fromUtc && s.StartUtc < toUtc);

        if (q.Mode is LessonMode m) slots = slots.Where(s => (s.Mode & m) != 0);

        var rows = await slots.OrderBy(s => s.StartUtc).Take(500).ToListAsync(ct);
        return rows.Select(s => new SlotDto(
            s.Id, Utc(s.StartUtc), Utc(s.EndUtc), Riyadh.ToLocal(s.StartUtc), Riyadh.ToLocal(s.EndUtc),
            (int)(s.EndUtc - s.StartUtc).TotalMinutes, s.Mode)).ToList();
    }

    private static DateTime Utc(DateTime d) => DateTime.SpecifyKind(d, DateTimeKind.Utc);
}
