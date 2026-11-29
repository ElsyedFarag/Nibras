using Nibras.Application.Bookings;
using Nibras.Application.Notifications;
using Nibras.Application.Payments;

namespace Nibras.Api.Infrastructure;

/// <summary>
/// مهام دورية: كل دقيقة انتهاء المهل والاكتمال التلقائي (يحرر الفترة خلال دقيقتين — FR-BKG-06)،
/// وكل ساعة تجديد نافذة التوفر 8 أسابيع. الأخطاء تُسجَّل ولا توقف الخدمة.
/// تعمل في نسخة واحدة؛ عند التوسع لعدة نسخ تحتاج قفلًا موزعًا (انظر README).
/// </summary>
public sealed class BookingBackgroundService(IServiceScopeFactory scopes, ILogger<BookingBackgroundService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(1));
        var tick = 0;

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                using var scope = scopes.CreateScope();
                var result = await scope.ServiceProvider.GetRequiredService<IBookingMaintenance>().RunAsync(stoppingToken);
                if (result.Expired + result.AutoCompleted > 0)
                    logger.LogInformation("Booking maintenance: expired={Expired} autoCompleted={Auto}", result.Expired, result.AutoCompleted);

                var outboxSent = await scope.ServiceProvider.GetRequiredService<IOutboxProcessor>().ProcessDueAsync(stoppingToken);
                if (outboxSent > 0) logger.LogInformation("Outbox retry sent {Count} notification(s)", outboxSent);

                var reminders = await scope.ServiceProvider.GetRequiredService<IBookingReminders>().RunAsync(stoppingToken);
                if (reminders > 0) logger.LogInformation("Sent {Count} lesson reminder(s)", reminders);

                var nudges = await scope.ServiceProvider.GetRequiredService<INoShowNudges>().RunAsync(stoppingToken);
                if (nudges > 0) logger.LogInformation("Sent {Count} no-show nudge(s)", nudges);

                var reviewReminders = await scope.ServiceProvider.GetRequiredService<Nibras.Application.Reviews.IReviewReminders>().RunAsync(stoppingToken);
                if (reviewReminders > 0) logger.LogInformation("Sent {Count} review reminder(s)", reviewReminders);

                // إعادة محاولة الاستردادات المعلقة/قيد المعالجة (نجاح المزود مع فشل الحفظ أو انقطاع الشبكة) — لا تكرار لدى المزود
                var refundsDone = await scope.ServiceProvider.GetRequiredService<IRefundProcessor>().ProcessDueAsync(stoppingToken);
                if (refundsDone > 0) logger.LogInformation("Refund retry job completed {Count} refund(s)", refundsDone);

                if (tick++ % 60 == 0)
                {
                    await scope.ServiceProvider.GetRequiredService<ISlotGenerator>().RegenerateAllAsync(stoppingToken);
                    var rel = await scope.ServiceProvider.GetRequiredService<Nibras.Application.Teachers.ITeacherReliability>().RecomputeAllAsync(stoppingToken);
                    if (rel > 0) logger.LogInformation("Teacher reliability updated for {Count} profile(s)", rel);
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Booking background job failed");
            }

            try
            {
                if (!await timer.WaitForNextTickAsync(stoppingToken)) break;
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }
}
