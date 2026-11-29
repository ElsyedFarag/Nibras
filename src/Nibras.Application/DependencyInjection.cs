using FluentValidation;
using Microsoft.Extensions.DependencyInjection;
using Nibras.Application.Auth;
using Nibras.Application.Common;

namespace Nibras.Application;

public static class DependencyInjection
{
    public static IServiceCollection AddApplication(this IServiceCollection services)
    {
        var assembly = typeof(DependencyInjection).Assembly;

        services.AddMediatR(cfg =>
        {
            cfg.RegisterServicesFromAssembly(assembly);
            cfg.AddOpenBehavior(typeof(ValidationBehavior<,>));
        });
        services.AddValidatorsFromAssembly(assembly, includeInternalTypes: true);

        services.AddScoped<IOtpService, OtpService>();
        services.AddScoped<IConsentService, ConsentService>();
        services.AddScoped<ISessionService, SessionService>();
        services.AddScoped<Abstractions.IAuditLogger, AuditLogger>();

        services.AddScoped<Abstractions.ITeacherSuspensionHook, Bookings.BookingSuspensionHook>();
        services.AddScoped<Bookings.ISlotGenerator, Bookings.SlotGenerator>();
        services.AddScoped<Bookings.IBookingMaintenance, Bookings.BookingMaintenance>();
        services.AddScoped<Teachers.ITeacherReliability, Teachers.TeacherReliability>();
        services.AddScoped<Bookings.IBookingReminders, Bookings.BookingReminders>();
        services.AddScoped<Bookings.INoShowNudges, Bookings.NoShowNudges>();
        services.AddScoped<Bookings.NoShowApplier>();
        services.AddScoped<Reviews.IReviewReminders, Reviews.ReviewReminders>();

        services.AddScoped<Abstractions.INotificationService, Notifications.NotificationService>();
        services.AddScoped<Notifications.IOutboxProcessor, Notifications.OutboxProcessor>();
        services.AddScoped<Payments.IRefundProcessor, Payments.RefundProcessor>();
        services.AddSingleton(TimeProvider.System);
        return services;
    }
}
