using System.Text;
using System.Text.Json.Serialization;
using System.Threading.RateLimiting;
using FluentValidation;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;
using Nibras.Api.Infrastructure;
using Nibras.Api.Realtime;
using Nibras.Application;
using Nibras.Application.Abstractions;
using Nibras.Application.Auth;
using Nibras.Application.Common;
using Nibras.Domain.Identity;
using Nibras.Infrastructure;
using Nibras.Infrastructure.Notifications;
using Nibras.Infrastructure.Persistence;
using Nibras.Infrastructure.Security;
using Nibras.Infrastructure.Storage;
using Nibras.Application.Teachers;
using Nibras.Application.Bookings;
using Nibras.Application.Payments;
using Microsoft.AspNetCore.DataProtection;
using Serilog;

var builder = WebApplication.CreateBuilder(args);

// ملف أسرار على الخادم (استضافة IIS بلا متغيرات بيئة): App_Data/secrets.json. لا يُنشر مع الحزمة ولا يُخدَّم (App_Data مقطع مخفي في IIS).
// يُضاف بعد المصادر الافتراضية فيتفوق عليها (appsettings ومتغيرات البيئة). غير موجود = لا شيء يتغير.
builder.Configuration.AddJsonFile(Path.Combine(builder.Environment.ContentRootPath, "App_Data", "secrets.json"), optional: true, reloadOnChange: false);

builder.Host.UseSerilog((ctx, cfg) => cfg
    .ReadFrom.Configuration(ctx.Configuration)
    .Enrich.FromLogContext()
    .WriteTo.Console());

// رسائل FluentValidation بالعربية
ValidatorOptions.Global.LanguageManager.Culture = new System.Globalization.CultureInfo("ar");

// ── الخيارات (تُتحقق عند الإقلاع؛ الأسرار من المتغيرات/الخزنة وليس من Git) ──
builder.Services.AddOptions<JwtOptions>()
    .Bind(builder.Configuration.GetSection(JwtOptions.Section))
    .Validate(o => o.SigningKey.Length >= 32, "Jwt:SigningKey must be at least 32 characters.")
    .Validate(o => !string.IsNullOrWhiteSpace(o.Issuer) && !string.IsNullOrWhiteSpace(o.Audience),
        "Jwt:Issuer and Jwt:Audience are required.")
    .ValidateOnStart();

builder.Services.AddOptions<OtpOptions>()
    .Bind(builder.Configuration.GetSection(OtpOptions.Section))
    .Validate(o => o.HmacKey.Length >= 32, "Otp:HmacKey must be at least 32 characters.")
    .ValidateOnStart();

builder.Services.AddOptions<StorageOptions>()
    .Bind(builder.Configuration.GetSection(StorageOptions.Section))
    .Validate(o => o.UrlSigningKey.Length >= 32, "Storage:UrlSigningKey must be at least 32 characters.")
    .ValidateOnStart();

builder.Services.AddOptions<PushOptions>().Bind(builder.Configuration.GetSection(PushOptions.Section));
builder.Services.AddOptions<BookingOptions>().Bind(builder.Configuration.GetSection(BookingOptions.Section));
builder.Services.AddOptions<Nibras.Application.Reviews.ReviewOptions>().Bind(builder.Configuration.GetSection(Nibras.Application.Reviews.ReviewOptions.Section));
builder.Services.AddOptions<Nibras.Application.Privacy.PrivacyOptions>().Bind(builder.Configuration.GetSection(Nibras.Application.Privacy.PrivacyOptions.Section));
builder.Services.AddOptions<Nibras.Application.Support.SupportOptions>().Bind(builder.Configuration.GetSection(Nibras.Application.Support.SupportOptions.Section));
builder.Services.AddOptions<PaymentOptions>()
    .Bind(builder.Configuration.GetSection(PaymentOptions.Section))
    .Validate(o => o.Provider.Equals("Fake", StringComparison.OrdinalIgnoreCase) || o.Provider.Equals("Moyasar", StringComparison.OrdinalIgnoreCase),
        "Payments:Provider must be Fake or Moyasar.")
    .Validate(o => !o.Provider.Equals("Moyasar", StringComparison.OrdinalIgnoreCase) || (o.ApiKey.Length >= 20 && o.WebhookSecret.Length >= 16),
        "Payments:ApiKey and Payments:WebhookSecret (>= 16 chars) are required for Moyasar.")
    // مفتاح حي لا يُقبل إلا بتفعيل صريح؛ الإعداد الافتراضي false حتى تُستوفى شروط المزود والقرارات التجارية والتنظيمية
    .Validate(o => !o.ApiKey.StartsWith("sk_live_", StringComparison.Ordinal) || o.RealPaymentsEnabled,
        "A live payment key requires Payments:RealPaymentsEnabled=true (blocked by default).")
    .Validate(o => o.DefaultCommissionRate is >= 0m and <= 1m, "Payments:DefaultCommissionRate must be between 0 and 1.")
    .ValidateOnStart();

builder.Services.AddOptions<Nibras.Infrastructure.Notifications.SmsOptions>()
    .Bind(builder.Configuration.GetSection(Nibras.Infrastructure.Notifications.SmsOptions.Section))
    .Validate(o => o.Provider.Equals("Fake", StringComparison.OrdinalIgnoreCase) || o.IsTaqnyat,
        "Sms:Provider must be Fake or Taqnyat.")
    .Validate(o => !o.IsTaqnyat || (o.ApiKey.Length >= 16 && !string.IsNullOrWhiteSpace(o.SenderName)),
        "Sms:ApiKey (>= 16 chars) and Sms:SenderName are required for Taqnyat.")
    .Validate(o => Uri.TryCreate(o.BaseUrl, UriKind.Absolute, out var u) && u.Scheme == Uri.UriSchemeHttps,
        "Sms:BaseUrl must be an absolute https URL.")
    .ValidateOnStart();
builder.Services.AddOptions<Nibras.Infrastructure.CaptchaOptions>()
    .Bind(builder.Configuration.GetSection(Nibras.Infrastructure.CaptchaOptions.Section))
    .Validate(o => o.Provider.Equals("None", StringComparison.OrdinalIgnoreCase) || o.IsTurnstile,
        "Captcha:Provider must be None or Turnstile (with Captcha:Secret).")
    .ValidateOnStart();
builder.Services.AddOptions<Nibras.Infrastructure.Meetings.MeetingOptions>()
    .Bind(builder.Configuration.GetSection(Nibras.Infrastructure.Meetings.MeetingOptions.Section))
    .Validate(o => o.Problem() is null, "Meetings settings are invalid (see Meetings:Provider, BaseUrl, Jwt*/Jaas* in docs/HANDOVER.md).")
    .ValidateOnStart();
builder.Services.AddOptions<Nibras.Infrastructure.Notifications.EmailOptions>()
    .Bind(builder.Configuration.GetSection(Nibras.Infrastructure.Notifications.EmailOptions.Section))
    .Validate(o => o.Provider.Equals("None", StringComparison.OrdinalIgnoreCase) || o.IsSmtp,
        "Email:Provider must be None or Smtp.")
    .Validate(o => !o.IsSmtp || (!string.IsNullOrWhiteSpace(o.Host) && o.Port is > 0 and < 65536
                                 && System.Net.Mail.MailAddress.TryCreate(o.FromAddress, out _)),
        "Email:Host, Email:Port and a valid Email:FromAddress are required for Smtp.")
    .Validate(o => !o.IsSmtp || string.IsNullOrEmpty(o.Username) || !string.IsNullOrEmpty(o.Password),
        "Email:Password is required when Email:Username is set (use the Email__Password environment variable).")
    .ValidateOnStart();
builder.Services.AddOptions<TeacherRules>().Bind(builder.Configuration.GetSection(TeacherRules.Section));
builder.Services.AddOptions<SearchRankingOptions>().Bind(builder.Configuration.GetSection(SearchRankingOptions.Section));
builder.Services.AddOptions<Nibras.Application.Auth.SessionOptions>()
    .Bind(builder.Configuration.GetSection(Nibras.Application.Auth.SessionOptions.Section));
builder.Services.AddOptions<ConsentOptions>().Bind(builder.Configuration.GetSection(ConsentOptions.Section));
builder.Services.AddOptions<RateLimitSettings>().Bind(builder.Configuration.GetSection(RateLimitSettings.Section));

// ── تشفير الحقول: مفاتيح Data Protection دائمة (فقدانها = فقدان قراءة العناوين ورموز البدء) ──
var keysPath = builder.Configuration["DataProtection:KeysPath"]
               ?? Path.Combine(builder.Environment.ContentRootPath, "App_Data", "dp-keys");
var dataProtection = builder.Services.AddDataProtection().SetApplicationName("Nibras").PersistKeysToFileSystem(new DirectoryInfo(keysPath));

// تشفير المفاتيح على القرص بشهادة (DataProtection:CertificatePath + DataProtection:CertificatePassword من متغيرات البيئة).
// بدونها تُحفظ المفاتيح غير مشفّرة (تحذير "No XML encryptor")، ويجب حينها حماية المجلد نفسه. في Production نشترط الشهادة.
var dpCertPath = builder.Configuration["DataProtection:CertificatePath"];
if (!string.IsNullOrWhiteSpace(dpCertPath))
{
    var dpCert = System.Security.Cryptography.X509Certificates.X509CertificateLoader.LoadPkcs12FromFile(
        dpCertPath, builder.Configuration["DataProtection:CertificatePassword"]);
    dataProtection.ProtectKeysWithCertificate(dpCert);
}
else if (builder.Environment.IsProduction() && !builder.Configuration.GetValue<bool>("DataProtection:AllowUnencryptedKeys"))
{
    throw new InvalidOperationException(
        "DataProtection:CertificatePath is required in Production to encrypt keys at rest " +
        "(or set DataProtection:AllowUnencryptedKeys=true knowingly, with the key folder protected by the platform).");
}

// ── الخدمات ──
builder.Services.AddHttpContextAccessor();
builder.Services.AddScoped<ICurrentUser, HttpCurrentUser>();
builder.Services.AddApplication();
builder.Services.AddInfrastructure();

// ── التحديث الفوري (SignalR): الخادم يبث أحداثًا خفيفة بعد حفظ إشعار/حجز/رسالة. ينزل تلقائيًا إلى SSE ثم Long Polling إن لم تتوفر WebSockets في الاستضافة. ──
builder.Services.AddSignalR(o =>
{
    o.MaximumReceiveMessageSize = 4 * 1024; // العميل لا يرسل شيئًا
    o.KeepAliveInterval = TimeSpan.FromSeconds(15);
    o.ClientTimeoutInterval = TimeSpan.FromSeconds(45);
});
builder.Services.AddSingleton<IRealtimePublisher, SignalRRealtimePublisher>();

builder.Services.AddControllers()
    .AddJsonOptions(o => o.JsonSerializerOptions.Converters.Add(new JsonStringEnumConverter()))
    .ConfigureApiBehaviorOptions(o =>
    {
        o.InvalidModelStateResponseFactory = ctx =>
        {
            var errors = ctx.ModelState
                .Where(kv => kv.Value is { Errors.Count: > 0 })
                .SelectMany(kv => kv.Value!.Errors.Select(_ =>
                    new ApiErrorItem(ErrorCodes.ValidationFailed, "قيمة غير صالحة.", ApiErrorWriter.CamelCase(kv.Key))))
                .ToList();
            return new ObjectResult(ApiErrorWriter.Body(ctx.HttpContext, 400, "مدخلات غير صالحة.", errors)) { StatusCode = 400 };
        };
    });

if (builder.Configuration.GetValue("Jobs:Enabled", true))
    builder.Services.AddHostedService<BookingBackgroundService>();

builder.Services.AddOpenApi();
builder.Services.AddHealthChecks().AddCheck<DatabaseReadyCheck>("database", tags: ["ready"]);

// تنبيه المسؤول بالبريد عند 500 (Alerts:Email). معطّل إن لم يُضبط البريد أو لم يُفعَّل Email:Provider=Smtp.
builder.Services.AddSingleton(sp => builder.Configuration.GetSection(AlertOptions.Section).Get<AlertOptions>() ?? new AlertOptions());
builder.Services.AddSingleton(sp => new OpsAlerter(
    sp.GetRequiredService<AlertOptions>(),
    sp.GetRequiredService<IOptions<EmailOptions>>().Value.IsSmtp ? sp.GetRequiredService<SmtpEmailClient>() : null,
    sp.GetRequiredService<TimeProvider>(),
    sp.GetRequiredService<ILogger<OpsAlerter>>()));

// ── المصادقة (JWT قصير العمر) ──
builder.Services.AddOptions<JwtBearerOptions>(JwtBearerDefaults.AuthenticationScheme)
    .Configure<IOptions<JwtOptions>>((o, jwtOptions) =>
    {
        var jwt = jwtOptions.Value;
        o.MapInboundClaims = false;
        // WebSockets/SSE لا يضيفان ترويسة Authorization: يُقبل الرمز من الاستعلام على مسار القناة الفورية فقط.
        o.Events = new JwtBearerEvents
        {
            OnMessageReceived = ctx =>
            {
                var token = ctx.Request.Query["access_token"];
                if (!string.IsNullOrEmpty(token) && ctx.HttpContext.Request.Path.StartsWithSegments("/hubs/live"))
                    ctx.Token = token;
                return Task.CompletedTask;
            }
        };
        o.TokenValidationParameters = new TokenValidationParameters
        {
            ValidateIssuer = true,
            ValidIssuer = jwt.Issuer,
            ValidateAudience = true,
            ValidAudience = jwt.Audience,
            ValidateIssuerSigningKey = true,
            IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(jwt.SigningKey)),
            ValidAlgorithms = [SecurityAlgorithms.HmacSha256],
            ValidateLifetime = true,
            ClockSkew = TimeSpan.FromSeconds(30),
            NameClaimType = "sub",
            RoleClaimType = "role"
        };
    });
builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme).AddJwtBearer();

var staffSecurity = new Nibras.Application.Common.StaffSecurityOptions();
builder.Configuration.GetSection(Nibras.Application.Common.StaffSecurityOptions.Section).Bind(staffSecurity);
builder.Services.AddOptions<Nibras.Application.Common.StaffSecurityOptions>().Bind(builder.Configuration.GetSection(Nibras.Application.Common.StaffSecurityOptions.Section));

// ── الصلاحيات بسياسات (FR-AUTH-05). افتراضيًا كل نقطة تتطلب مصادقة؛ العامة تُعلَّم AllowAnonymous. ──
builder.Services.AddAuthorization(o =>
{
    o.FallbackPolicy = new AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build();

    o.AddPolicy(Policies.Customer, p => p.RequireRole(Roles.Student, Roles.Parent));
    o.AddPolicy(Policies.Participant, p => p.RequireRole(Roles.Student, Roles.Parent, Roles.Teacher));
    o.AddPolicy(Policies.Parent, p => p.RequireRole(Roles.Parent));
    o.AddPolicy(Policies.Teacher, p => p.RequireRole(Roles.Teacher));

    // أدوار الإدارة: الدور + إثبات المصادقة الثنائية في الرمز (FR-AUTH-08)
    // FR-ADM-09: الدور الثابت أو صلاحية دقيقة يحملها دور مخصص (مطالبة perm في الرمز). المصادقة الثنائية شرط في الحالتين.
    void RoleOrPermission(AuthorizationPolicyBuilder p, string[] roles, string? permission) =>
        p.RequireAssertion(c => roles.Any(c.User.IsInRole) || (permission is not null && c.User.HasClaim(Permissions.ClaimType, permission)))
         .RequireAssertion(c => staffSecurity.Accepts(c.User));

    o.AddPolicy(Policies.Support, p => RoleOrPermission(p, [Roles.Support], Permissions.SupportManage));
    o.AddPolicy(Policies.DisputeRead, p => RoleOrPermission(p, [Roles.Support, Roles.Admin], Permissions.SupportManage));
    o.AddPolicy(Policies.TeacherReviewer, p => RoleOrPermission(p, [Roles.TeacherReviewer], null));
    o.AddPolicy(Policies.Finance, p => RoleOrPermission(p, [Roles.Finance], null));
    o.AddPolicy(Policies.FinanceStaff, p => RoleOrPermission(p, [Roles.Finance, Roles.Admin], Permissions.FinanceManage));
    o.AddPolicy(Policies.Admin, p => RoleOrPermission(p, [Roles.Admin], null));
    o.AddPolicy(Policies.TeacherReview, p => RoleOrPermission(p, [Roles.TeacherReviewer, Roles.Admin], Permissions.TeachersReview));
    o.AddPolicy(Policies.CatalogManage, p => RoleOrPermission(p, [Roles.Admin], Permissions.CatalogManage));
    o.AddPolicy(Policies.AuditView, p => RoleOrPermission(p, [Roles.Admin], Permissions.AuditView));
    o.AddPolicy(Policies.AccountSupport, p => RoleOrPermission(p, [Roles.Support, Roles.Admin], Permissions.AccountSupport));
    o.AddPolicy(Policies.AccountManage, p => RoleOrPermission(p, [Roles.Admin], Permissions.AccountManage));
    o.AddPolicy(Policies.DashboardView, p => RoleOrPermission(p, [Roles.Admin], Permissions.DashboardView));
});
builder.Services.AddSingleton<IAuthorizationMiddlewareResultHandler, ApiAuthorizationResultHandler>();

// ── حدود المعدل (FR-AUTH-06) ──
builder.Services.AddRateLimiter(o =>
{
    o.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    o.OnRejected = (ctx, _) =>
    {
        // الزمن المتبقي لتجديد النافذة يُكتب في الرسالة وفي Retry-After كي تعرض الواجهة عدًّا تنازليًا
        if (ctx.Lease.TryGetMetadata(MetadataName.RetryAfter, out var wait) && wait > TimeSpan.Zero)
        {
            var secs = Math.Max(1, (int)Math.Ceiling(wait.TotalSeconds));
            var msg = $"تجاوزت الحد المسموح من الطلبات. حاول بعد {ArabicDuration.Format(TimeSpan.FromSeconds(secs))}.";
            return new ValueTask(ApiErrorWriter.WriteAsync(ctx.HttpContext, 429, msg, [new ApiErrorItem(ErrorCodes.RateLimited, msg)], secs));
        }
        return new ValueTask(ApiErrorWriter.WriteAsync(
            ctx.HttpContext, 429, ErrorCodes.RateLimited, "تجاوزت الحد المسموح من الطلبات. حاول بعد قليل."));
    };

    static string Key(HttpContext c) => c.Connection.RemoteIpAddress?.ToString() ?? "unknown";
    static RateLimitSettings Settings(HttpContext c) => c.RequestServices.GetRequiredService<IOptions<RateLimitSettings>>().Value;

    o.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(c =>
        RateLimitPartition.GetFixedWindowLimiter("g:" + Key(c), _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = Settings(c).GlobalPermitPerMinute, Window = TimeSpan.FromMinutes(1), QueueLimit = 0
        }));

    o.AddPolicy("auth", c =>
        RateLimitPartition.GetFixedWindowLimiter("a:" + Key(c), _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = Settings(c).AuthPermitPerMinute, Window = TimeSpan.FromMinutes(1), QueueLimit = 0
        }));

    o.AddPolicy("search", c =>
        RateLimitPartition.GetFixedWindowLimiter("s:" + Key(c), _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = Settings(c).SearchPermitPerMinute, Window = TimeSpan.FromMinutes(1), QueueLimit = 0
        }));

    o.AddPolicy("otp", c =>
        RateLimitPartition.GetFixedWindowLimiter("o:" + Key(c), _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = Settings(c).OtpPermitPer5Minutes, Window = TimeSpan.FromMinutes(5), QueueLimit = 0
        }));
});

// ── CORS محدود بأصول مسماة، مع الكوكي ──
var origins = builder.Configuration.GetSection("Cors:AllowedOrigins").Get<string[]>() ?? [];
builder.Services.AddCors(o => o.AddDefaultPolicy(p => p
    .WithOrigins(origins)
    .WithMethods("GET", "POST", "PUT", "DELETE")
    .WithHeaders("Content-Type", "Authorization", "X-Nibras-Client", "X-Correlation-Id", "Idempotency-Key")
    .AllowCredentials()));

// خلف وكيل عكسي (إنهاء TLS): نثق بترويسات X-Forwarded-* فقط عند التفعيل صراحةً، ويجب ألا تكون الحاوية متاحة إلا للوكيل.
// بدونها يرى الخادم HTTP وعنوان الوكيل: تتعطل إعادة التوجيه لـHTTPS وتُحتسب حدود المعدل على IP الوكيل.
var trustForwardedHeaders = builder.Configuration.GetValue("Proxy:TrustForwardedHeaders", false);
if (trustForwardedHeaders)
{
    builder.Services.Configure<Microsoft.AspNetCore.Builder.ForwardedHeadersOptions>(o =>
    {
        o.ForwardedHeaders = Microsoft.AspNetCore.HttpOverrides.ForwardedHeaders.XForwardedFor | Microsoft.AspNetCore.HttpOverrides.ForwardedHeaders.XForwardedProto;
        o.KnownIPNetworks.Clear();
        o.KnownProxies.Clear();
        o.ForwardLimit = 1;
    });
}

var app = builder.Build();

if (trustForwardedHeaders) app.UseForwardedHeaders();

// حماية: لا تشغيل في Production بمرسل OTP تجريبي
if (app.Environment.IsProduction() && app.Services.GetRequiredService<IOtpSender>() is InMemoryOtpSender)
    throw new InvalidOperationException("IOtpSender is the in-memory fake. Register a real SMS/email provider before running in Production.");

if (app.Environment.IsProduction() && app.Services.GetRequiredService<IOutboundNotifier>() is InMemoryOutboundNotifier)
    throw new InvalidOperationException("IOutboundNotifier is the in-memory fake. Register a real notification provider before running in Production (FR-LOC-07).");

// حماية: لا روابط اجتماعات وهمية في Production
if (app.Environment.IsProduction() && app.Services.GetRequiredService<IMeetingProvider>() is Nibras.Infrastructure.Meetings.FakeMeetingProvider)
    throw new InvalidOperationException("Meetings:Provider is Fake. Configure Meetings:Provider=Jitsi (or another approved provider) before running in Production.");

// حماية: لا بوابة دفع تجريبية في Production (لا يُقبل «نجاح» مزيف). Moyasar بمفتاح تجريبي مسموح لتجربة Sandbox فقط.
if (app.Environment.IsProduction() && app.Services.GetRequiredService<IOptions<PaymentOptions>>().Value.Provider.Equals("Fake", StringComparison.OrdinalIgnoreCase))
    throw new InvalidOperationException("Payments:Provider is Fake. Configure a real, approved payment provider before running in Production.");

if (app.Configuration.GetValue("Database:AutoInitialize", app.Environment.IsDevelopment()))
    await DbInitializer.InitializeAsync(app.Services);

app.UseMiddleware<CorrelationIdMiddleware>();
app.UseSerilogRequestLogging();
app.UseMiddleware<ExceptionHandlingMiddleware>();

// استضافة الواجهة من نفس الأصل (الكوكي SameSite=Strict يتطلب ذلك): تُفعَّل فقط إن وُجد wwwroot/index.html (يضعه سكربت النشر).
var spaIndex = Path.Combine(app.Environment.WebRootPath ?? Path.Combine(app.Environment.ContentRootPath, "wwwroot"), "index.html");
var serveSpa = File.Exists(spaIndex);
const string SpaCsp = "default-src 'self'; script-src 'self' https://challenges.cloudflare.com; frame-src 'self' https://challenges.cloudflare.com; style-src 'self' 'unsafe-inline' https://fonts.googleapis.com; font-src 'self' https://fonts.gstatic.com; img-src 'self' data: blob:; media-src 'self' data: blob:; connect-src 'self'; frame-ancestors 'none'; base-uri 'self'; form-action 'self'; object-src 'none'";

app.Use(async (ctx, next) =>
{
    var h = ctx.Response.Headers;
    h["X-Content-Type-Options"] = "nosniff";
    h["X-Frame-Options"] = "DENY";
    h["Referrer-Policy"] = "no-referrer";
    var isApi = !serveSpa || ctx.Request.Path.StartsWithSegments("/api") || ctx.Request.Path.StartsWithSegments("/health") || ctx.Request.Path.StartsWithSegments("/hubs");
    h["Content-Security-Policy"] = isApi ? "default-src 'none'; frame-ancestors 'none'" : SpaCsp;
    if (!isApi) h["Permissions-Policy"] = "camera=(), microphone=(), geolocation=(), payment=()";
    h["Cache-Control"] = "no-store";
    await next();
});

if (!app.Environment.IsDevelopment())
{
    app.UseHsts();
    app.UseHttpsRedirection();
}

if (serveSpa)
{
    app.UseStaticFiles(new StaticFileOptions
    {
        OnPrepareResponse = c =>
        {
            // ملفات assets/ مُبصَّمة بالمحتوى فتُخزَّن طويلًا؛ غيرها (index.html) لا يُخزَّن
            if (c.Context.Request.Path.StartsWithSegments("/assets"))
                c.Context.Response.Headers["Cache-Control"] = "public, max-age=31536000, immutable";
        }
    });
}

app.UseCors();
app.UseRateLimiter();
app.UseAuthentication();
app.UseAuthorization();

app.MapControllers();
app.MapHub<LiveHub>("/hubs/live");
// /health = حياة خفيفة بلا قاعدة (مناسب لـ UptimeRobot ويُبقي الموقع مستيقظًا)؛ /health/ready = جاهزية مع فحص القاعدة.
app.MapHealthChecks("/health", new Microsoft.AspNetCore.Diagnostics.HealthChecks.HealthCheckOptions { Predicate = _ => false }).AllowAnonymous();
app.MapHealthChecks("/health/ready", new Microsoft.AspNetCore.Diagnostics.HealthChecks.HealthCheckOptions { Predicate = c => c.Tags.Contains("ready") }).AllowAnonymous();
// وسوم SEO ومعاينات المشاركة وsitemap وrobots: تُسجَّل قبل fallback فتتقدم على index.html العادي.
if (serveSpa) Nibras.Api.Seo.SeoEndpoints.Map(app, spaIndex);
// أي مسار غير API يعيد index.html (توجيه React). مسارات /api غير الموجودة تبقى 404 حقيقية.
// المسارات ذات الامتداد (ملف مفقود مثل /assets/x.js) تبقى 404 حقيقية بدل أن تعيد index.html فتظهر كخطأ MIME مضلل.
if (serveSpa) app.MapFallbackToFile("{*path:regex(^(?!api/|health|hubs/)(?!.*\\.[A-Za-z0-9]+$).*$)}", "index.html").AllowAnonymous();
if (app.Environment.IsDevelopment()) app.MapOpenApi().AllowAnonymous();

// أداة تطوير فقط: تُسجَّل حصرًا في Development ومع Payments:Provider=Fake. تحاكي "العميل دفع الفاتورة" لدى البوابة الوهمية
// ثم تستعلم منصتنا بالمسار الرسمي (SyncPaymentCommand) فيتأكد الحجز. لا وجود لها في Production ولا مع Moyasar.
if (app.Environment.IsDevelopment()
    && app.Services.GetRequiredService<IOptions<PaymentOptions>>().Value.Provider.Equals("Fake", StringComparison.OrdinalIgnoreCase))
{
    app.MapPost("/api/v1/dev/payments/{id:guid}/simulate-paid",
            async (Guid id, IAppDbContext db, ICurrentUser me, Nibras.Infrastructure.Payments.FakePaymentGateway fake,
                MediatR.IMediator mediator, CancellationToken ct) =>
            {
                var userId = me.UserId ?? throw AppException.Unauthenticated();
                var invoice = await (from pay in db.Payments.AsNoTracking()
                                     join b in db.Bookings.AsNoTracking() on pay.BookingId equals b.Id
                                     where pay.Id == id && b.StudentId == userId
                                     select pay.ProviderReference).FirstOrDefaultAsync(ct);
                if (string.IsNullOrEmpty(invoice)) throw AppException.NotFound();
                fake.SimulatePay(invoice);
                return Results.Ok(await mediator.Send(new SyncPaymentCommand(id), ct));
            })
        .RequireAuthorization(Nibras.Api.Infrastructure.Policies.Customer);
}

app.Run();

// مطلوب لـ WebApplicationFactory في الاختبارات
public partial class Program;
