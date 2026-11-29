using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Nibras.Application.Abstractions;
using Nibras.Application.Payments;
using Nibras.Infrastructure.Payments;
using Nibras.Domain.Identity;
using Nibras.Infrastructure.Meetings;
using Nibras.Infrastructure.Notifications;
using Nibras.Infrastructure.Persistence;
using Nibras.Infrastructure.Realtime;
using Nibras.Infrastructure.Security;
using Nibras.Infrastructure.Storage;

namespace Nibras.Infrastructure;

public static class DependencyInjection
{
    public static IServiceCollection AddInfrastructure(this IServiceCollection services)
    {
        // التنبيه الفوري: الافتراضي لا يفعل شيئًا؛ يستبدله Program.cs بتنفيذ SignalR.
        services.TryAddSingleton<IRealtimePublisher, NullRealtimePublisher>();
        services.AddOptions<PushOptions>();
        services.AddSingleton<IPushSender>(sp =>
            sp.GetRequiredService<Microsoft.Extensions.Options.IOptions<PushOptions>>().Value.IsConfigured
                ? ActivatorUtilities.CreateInstance<Nibras.Infrastructure.Push.WebPushSender>(sp)
                : new NullPushSender());
        services.AddSingleton<RealtimeSaveInterceptor>();
        services.AddDbContext<NibrasDbContext>((sp, o) =>
        {
            o.UseSqlServer(sp.GetRequiredService<IConfiguration>().GetConnectionString("Default"));
            o.AddInterceptors(sp.GetRequiredService<RealtimeSaveInterceptor>());
        });
        services.AddScoped<IAppDbContext>(sp => sp.GetRequiredService<NibrasDbContext>());

        services.AddIdentityCore<AppUser>(o =>
            {
                // سياسة كلمة المرور (FR-AUTH-03)
                o.Password.RequiredLength = 10;
                o.Password.RequireDigit = true;
                o.Password.RequireLowercase = true;
                o.Password.RequireUppercase = true;
                o.Password.RequireNonAlphanumeric = false;

                // القفل بعد 5 محاولات فاشلة لمدة 15 دقيقة (FR-AUTH-06)
                o.Lockout.AllowedForNewUsers = true;
                o.Lockout.MaxFailedAccessAttempts = 5;
                o.Lockout.DefaultLockoutTimeSpan = TimeSpan.FromMinutes(15);

                // UserName = المعرّف المطبّع (بريد أو +966...). التفرد عبر UserName.
                o.User.RequireUniqueEmail = false;
                o.User.AllowedUserNameCharacters =
                    "abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789-._@+";
            })
            .AddRoles<AppRole>()
            .AddEntityFrameworkStores<NibrasDbContext>()
            .AddDefaultTokenProviders();

        services.AddScoped<ITokenService, TokenService>();
        services.AddSingleton<IFieldCipher, DataProtectionFieldCipher>();

        // التخزين الخاص وفحص الملفات والروابط الموقعة (FR-TCH-04)
        services.AddSingleton<IFileStorage, LocalFileStorage>();
        services.AddSingleton<IFileScanner, BasicFileScanner>();
        services.AddSingleton<IFileUrlSigner, FileUrlSigner>();

        // SMS: Sms:Provider = Fake (افتراضي) أو Taqnyat. البريد بلا مزود بعد.
        services.AddHttpClient<ICaptchaVerifier, TurnstileCaptchaVerifier>(c => c.Timeout = TimeSpan.FromSeconds(8));
        services.AddSingleton<InMemoryOtpSender>();
        services.AddSingleton<InMemoryOutboundNotifier>();
        services.AddHttpClient(TaqnyatSmsClient.HttpClientName, (sp, client) =>
        {
            var o = sp.GetRequiredService<Microsoft.Extensions.Options.IOptions<SmsOptions>>().Value;
            client.BaseAddress = new Uri(o.BaseUrl.TrimEnd('/') + "/");
            client.Timeout = TimeSpan.FromSeconds(Math.Clamp(o.TimeoutSeconds, 3, 60));
        });
        services.AddSingleton<TaqnyatSmsClient>();
        services.AddSingleton<ISmsClient>(sp =>
            sp.GetRequiredService<Microsoft.Extensions.Options.IOptions<SmsOptions>>().Value.IsTaqnyat
                ? sp.GetRequiredService<TaqnyatSmsClient>()
                : bool.TryParse(sp.GetRequiredService<IConfiguration>()["Dev:LogOtpCodes"], out var devLog) && devLog
                    ? ActivatorUtilities.CreateInstance<DevLogSmsClient>(sp)
                    : new UnavailableSmsClient());

        // البريد: Email:Provider = None (افتراضي) أو Smtp. بدونه تبقى قناة البريد غير متاحة بوضوح.
        services.AddSingleton<SmtpEmailClient>();
        static IEmailClient? EmailOrNull(IServiceProvider sp) =>
            sp.GetRequiredService<Microsoft.Extensions.Options.IOptions<EmailOptions>>().Value.IsSmtp
                ? sp.GetRequiredService<SmtpEmailClient>()
                : null;

        services.AddSingleton(sp => new SmsOtpSender(
            sp.GetRequiredService<ISmsClient>(),
            sp.GetRequiredService<Microsoft.Extensions.Logging.ILogger<SmsOtpSender>>(),
            EmailOrNull(sp)));
        services.AddSingleton(sp => new SmsOutboundNotifier(
            sp.GetRequiredService<ISmsClient>(),
            sp.GetRequiredService<IServiceScopeFactory>(),
            sp.GetRequiredService<Microsoft.Extensions.Logging.ILogger<SmsOutboundNotifier>>(),
            EmailOrNull(sp)));

        // المرسلون الحقيقيون يُفعَّلون إذا فُعِّلت أي قناة (SMS أو بريد)، وإلا يبقى الوهمي (ممنوع في Production).
        static bool AnyRealChannel(IServiceProvider sp) =>
            sp.GetRequiredService<Microsoft.Extensions.Options.IOptions<SmsOptions>>().Value.IsTaqnyat
            || sp.GetRequiredService<Microsoft.Extensions.Options.IOptions<EmailOptions>>().Value.IsSmtp;

        services.AddSingleton<IOtpSender>(sp => AnyRealChannel(sp)
            ? sp.GetRequiredService<SmsOtpSender>()
            : sp.GetRequiredService<InMemoryOtpSender>());
        services.AddSingleton<IOutboundNotifier>(sp => AnyRealChannel(sp)
            ? sp.GetRequiredService<SmsOutboundNotifier>()
            : sp.GetRequiredService<InMemoryOutboundNotifier>());

        services.AddSingleton<FakeMeetingProvider>();
        services.AddSingleton<JitsiMeetingProvider>();
        services.AddSingleton<JaasMeetingProvider>();
        services.AddSingleton<IMeetingProvider>(sp =>
            sp.GetRequiredService<Microsoft.Extensions.Options.IOptions<MeetingOptions>>().Value switch
            {
                { IsJaas: true } => sp.GetRequiredService<JaasMeetingProvider>(),
                { IsJitsi: true } => sp.GetRequiredService<JitsiMeetingProvider>(),
                _ => sp.GetRequiredService<FakeMeetingProvider>()
            });

        AddPayments(services);
        return services;
    }

    /// <summary>
    /// بوابة الدفع حسب Payments:Provider. الافتراضي Fake (لا مال حقيقي). Moyasar يتطلب مفتاحًا من الخزنة/المتغيرات؛
    /// ومنع المفتاح الحي ما لم تُفعَّل Payments:RealPaymentsEnabled يتم عند الإقلاع في Program.cs.
    /// </summary>
    private static void AddPayments(IServiceCollection services)
    {
        services.AddSingleton<FakePaymentGateway>();
        services.AddHttpClient<MoyasarPaymentGateway>((sp, client) =>
        {
            var o = sp.GetRequiredService<Microsoft.Extensions.Options.IOptions<PaymentOptions>>().Value;
            client.BaseAddress = new Uri(o.BaseUrl.TrimEnd('/') + "/");
            client.Timeout = TimeSpan.FromSeconds(20);
        });

        services.AddScoped<IPaymentGateway>(sp =>
        {
            var provider = sp.GetRequiredService<Microsoft.Extensions.Options.IOptions<PaymentOptions>>().Value.Provider;
            return provider.ToLowerInvariant() switch
            {
                "moyasar" => sp.GetRequiredService<MoyasarPaymentGateway>(),
                "fake" => sp.GetRequiredService<FakePaymentGateway>(),
                _ => throw new InvalidOperationException($"Unknown payment provider '{provider}'.")
            };
        });
    }
}
