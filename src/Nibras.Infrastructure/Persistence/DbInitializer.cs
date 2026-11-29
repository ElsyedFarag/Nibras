using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Hosting;
using Nibras.Application.Bookings;
using Nibras.Domain.Bookings;
using Nibras.Domain.Catalog;
using Nibras.Domain.Identity;
using Nibras.Domain.Payments;
using Nibras.Domain.Teachers;

namespace Nibras.Infrastructure.Persistence;

public static class DbInitializer
{
    /// <summary>
    /// يهيّئ قاعدة البيانات والأدوار. عند وجود ترحيلات يطبّقها؛ وإلا (أثناء التطوير قبل توليد أول ترحيل) ينشئ المخطط مباشرة.
    /// إنشاء مدير أولي يتم فقط إن حُدد Seed:AdminIdentifier وSeed:AdminPassword (للتطوير/التهيئة الأولى).
    /// </summary>
    public static async Task InitializeAsync(IServiceProvider services, CancellationToken ct = default)
    {
        using var scope = services.CreateScope();
        var sp = scope.ServiceProvider;
        var db = sp.GetRequiredService<NibrasDbContext>();
        var logger = sp.GetRequiredService<ILoggerFactory>().CreateLogger("DbInitializer");

        // الإنتاج لا يعتمد EnsureCreated/SchemaPatches أبدًا: بلا ترحيلات يفشل الإقلاع بدل أن ينشئ مخططًا غير قابل للترقية.
        if (db.Database.IsSqlServer() && sp.GetService<IHostEnvironment>()?.IsProduction() == true && !db.Database.GetMigrations().Any())
            throw new InvalidOperationException("لا توجد ترحيلات EF. ولّدها (scripts\\make-migration.ps1) وأضفها إلى المشروع قبل التشغيل في الإنتاج (docs/MIGRATIONS.md).");

        // الترحيلات مولَّدة لـ SQL Server؛ لا تُطبَّق على مزود آخر (SQLite في الاختبارات) فيُنشأ المخطط من النموذج مباشرة.
        if (db.Database.IsSqlServer() && db.Database.GetMigrations().Any()) await db.Database.MigrateAsync(ct);
        else await db.Database.EnsureCreatedAsync(ct);

        // المواءمة اليدوية لوضع EnsureCreated فقط؛ مع وجود ترحيلات يتولى EF المخطط وحده.
        if (db.Database.IsSqlServer() && !db.Database.GetMigrations().Any()) await SchemaPatches.ApplyAsync(db, ct);

        var roles = sp.GetRequiredService<RoleManager<AppRole>>();
        foreach (var name in Roles.All)
            if (!await roles.RoleExistsAsync(name))
                await roles.CreateAsync(new AppRole(name));

        await SeedCatalogAsync(db, ct);
        await SeedLedgerAccountsAsync(db, ct);
        await SeedAdminAsync(sp, logger);
        await SeedSandboxUsersAsync(sp, logger, ct);
        await SeedSupportAgentAsync(sp, logger);
    }

    /// <summary>حسابات دفتر الأستاذ الثابتة (تُضاف الناقصة فقط، لا تُعدَّل القائمة).</summary>
    private static async Task SeedLedgerAccountsAsync(NibrasDbContext db, CancellationToken ct)
    {
        var existing = await db.LedgerAccounts.Select(a => a.Code).ToListAsync(ct);
        var missing = LedgerCodes.All.Where(a => !existing.Contains(a.Code)).ToList();
        if (missing.Count == 0) return;

        foreach (var a in missing) db.LedgerAccounts.Add(new LedgerAccount { Code = a.Code, Name = a.Name, Type = a.Type });
        await db.SaveChangesAsync(ct);
    }

    /// <summary>
    /// بيانات كتالوج أولية من الملحق ب (تُعدَّل لاحقًا من لوحة الإدارة). المدن عينة فقط؛ مدينة التجربة قرار مفتوح (القسم 19)
    /// والأحياء تُضاف إداريًا. يعمل فقط حين يكون الجدول فارغًا.
    /// </summary>
    private static async Task SeedCatalogAsync(NibrasDbContext db, CancellationToken ct)
    {
        if (!await db.Subjects.AnyAsync(ct))
        {
            const string school = "مواد دراسية";
            const string exams = "اختبارات";
            db.Subjects.AddRange(
                S("الرياضيات", "Mathematics", school), S("الفيزياء", "Physics", school), S("الكيمياء", "Chemistry", school),
                S("الأحياء", "Biology", school), S("العلوم", "Science", school), S("اللغة العربية", "Arabic Language", school),
                S("اللغة الإنجليزية", "English Language", school), S("القرآن الكريم والتجويد", "Quran and Tajweed", school),
                S("الدراسات الإسلامية", "Islamic Studies", school), S("الحاسب", "Computer Science", school),
                S("المواد الاجتماعية", "Social Studies", school),
                S("القدرات العامة", "General Aptitude (Qudurat)", exams), S("التحصيلي", "Achievement Test (Tahsili)", exams),
                S("STEP", "STEP", exams), S("IELTS", "IELTS", exams), S("TOEFL", "TOEFL", exams), S("SAT", "SAT", exams));
        }

        if (!await db.EducationStages.AnyAsync(ct))
        {
            string[] ordinals = ["الأول", "الثاني", "الثالث", "الرابع", "الخامس", "السادس"];
            var order = 0;
            for (var i = 0; i < 6; i++)
                db.EducationStages.Add(G($"ابتدائي - الصف {ordinals[i]}", $"Primary - Grade {i + 1}", null, ++order));
            for (var i = 0; i < 3; i++)
                db.EducationStages.Add(G($"متوسط - الصف {ordinals[i]}", $"Intermediate - Grade {i + 1}", null, ++order));

            (string Ar, string En)[] tracks =
            [
                ("المسار العام", "General Track"), ("الصحة والحياة", "Health and Life"),
                ("علوم الحاسب والهندسة", "Computer Science and Engineering"),
                ("إدارة الأعمال", "Business Administration"), ("المسار الشرعي", "Sharia Track")
            ];
            foreach (var (ar, en) in tracks)
                db.EducationStages.Add(G($"ثانوي - {ar}", $"Secondary - {en}", ar, ++order));

            db.EducationStages.Add(G("جامعي", "University", null, ++order));
            db.EducationStages.Add(G("بالغون", "Adults", null, ++order));
        }

        if (!await db.Cities.AnyAsync(ct))
        {
            db.Cities.AddRange(
                new City { NameAr = "الرياض", NameEn = "Riyadh" }, new City { NameAr = "جدة", NameEn = "Jeddah" },
                new City { NameAr = "مكة المكرمة", NameEn = "Makkah" }, new City { NameAr = "المدينة المنورة", NameEn = "Madinah" },
                new City { NameAr = "الدمام", NameEn = "Dammam" }, new City { NameAr = "الخبر", NameEn = "Khobar" });
        }

        // المدينة التجريبية (قرار المالك): الجبيل الصناعية، المنطقة الشرقية. تُضاف مرة واحدة حتى لقواعد البيانات القائمة.
        // أحياء المدينة التجريبية بقائمة المالك؛ تُزرع مرة واحدة فقط (إن لم يكن للمدينة أي حي) فلا تُلغى تعديلات الإدارة لاحقًا.
        if (!await db.Cities.AnyAsync(c => c.NameEn == "Jubail Industrial City", ct))
            db.Cities.Add(new City { NameAr = "الجبيل الصناعية", NameEn = "Jubail Industrial City" });

        await db.SaveChangesAsync(ct);

        var jubail = await db.Cities.FirstAsync(c => c.NameEn == "Jubail Industrial City", ct);
        if (!await db.Districts.AnyAsync(d => d.CityId == jubail.Id, ct))
        {
            string[][] districts =
            [
                ["الفيحاء", "Al Fayhaa"], ["الفردوس", "Al Firdaws"], ["طيبة", "Taybah"], ["الحويلات", "Al Huwaylat"],
                ["الأندلس", "Al Andalus"], ["الأحساء", "Al Ahsa"], ["الخليج", "Al Khaleej"], ["المطرفية", "Al Mutrafiyah"],
                ["الشاطئ", "Al Shati"], ["اللؤلؤ", "Al Lulu"], ["العلا", "Al Ula"], ["الطائف", "Al Taif"],
                ["مكة", "Makkah"], ["الحجاز", "Al Hijaz"], ["الرياض", "Al Riyadh"], ["نجد", "Najd"],
                ["دارين", "Darin"], ["ينبع", "Yanbu"], ["القدس", "Al Quds"], ["جلمودة", "Jalmudah"],
                ["الفناتير", "Al Fanateer"], ["الدفي", "Al Dafi"], ["الفصل", "Al Fasl"], ["البحر", "Al Bahr"],
                ["مردومة", "Mardumah"], ["الرقة", "Al Raqqah"], ["السروج", "Al Surooj"], ["جزيرة الباطنة", "Batinah Island"],
                ["مركز المدينة", "City Center"]
            ];
            foreach (var d in districts) db.Districts.Add(new District { CityId = jubail.Id, NameAr = d[0], NameEn = d[1] });
            await db.SaveChangesAsync(ct);
        }

        static Subject S(string ar, string en, string cat) => new() { NameAr = ar, NameEn = en, Category = cat };
        static EducationStage G(string ar, string en, string? track, int order) =>
            new() { NameAr = ar, NameEn = en, Track = track, SortOrder = order };
    }

    public const string SandboxStudent = "sandbox.student@nibras.test";
    public const string SandboxTeacher = "sandbox.teacher@nibras.test";

    /// <summary>
    /// مستخدمان تجريبيان (طالب + مدرس معتمد ومنشور بمادة الرياضيات أونلاين 100 ر.س/60 دقيقة وتوفر يومي 16:00-20:00)
    /// لاختبار دورة الحجز والدفع على Sandbox. يعمل فقط في بيئة Development وعند Seed:SandboxUsers=true وبكلمة مرور من الإعدادات.
    /// </summary>
    private static async Task SeedSandboxUsersAsync(IServiceProvider sp, ILogger logger, CancellationToken ct)
    {
        var config = sp.GetRequiredService<IConfiguration>();
        if (!config.GetValue("Seed:SandboxUsers", false)) return;
        if (!sp.GetRequiredService<IHostEnvironment>().IsDevelopment())
        {
            logger.LogWarning("Seed:SandboxUsers ignored: allowed in Development only.");
            return;
        }

        var password = config["Seed:SandboxPassword"];
        if (string.IsNullOrWhiteSpace(password)) { logger.LogWarning("Seed:SandboxUsers ignored: Seed:SandboxPassword missing."); return; }

        var users = sp.GetRequiredService<UserManager<AppUser>>();
        var db = sp.GetRequiredService<NibrasDbContext>();
        var now = DateTime.UtcNow;

        async Task<AppUser> EnsureUserAsync(string id, string role, string name, Gender gender)
        {
            var u = await users.FindByNameAsync(id);
            if (u is not null) return u;
            u = new AppUser { UserName = id, Email = id, EmailConfirmed = true, LockoutEnabled = true, CreatedAtUtc = now };
            var r = await users.CreateAsync(u, password);
            if (!r.Succeeded) throw new InvalidOperationException("Sandbox seed failed: " + string.Join("; ", r.Errors.Select(e => e.Code)));
            await users.AddToRoleAsync(u, role);
            db.UserProfiles.Add(new UserProfile
            {
                UserId = u.Id, FullName = name, DisplayName = name, Gender = gender,
                DateOfBirth = new DateOnly(1990, 1, 1)
            });
            await db.SaveChangesAsync(ct);
            return u;
        }

        var student = await EnsureUserAsync(SandboxStudent, Roles.Student, "طالب تجريبي", Gender.Male);
        var teacher = await EnsureUserAsync(SandboxTeacher, Roles.Teacher, "مدرس تجريبي", Gender.Male);

        if (!await db.TeacherProfiles.AnyAsync(t => t.UserId == teacher.Id, ct))
        {
            var profile = new TeacherProfile
            {
                UserId = teacher.Id, DisplayName = "مدرس تجريبي", Bio = "حساب اختبار Sandbox", Experience = "—",
                LessonModes = LessonMode.Online, LegalName = "مدرس تجريبي", Qualification = "—",
                CreatedAtUtc = now, UpdatedAtUtc = now
            };
            profile.Submit(now);
            profile.Approve(student.Id, now);
            profile.Publish();
            db.TeacherProfiles.Add(profile);

            var subject = await db.Subjects.OrderBy(x => x.Id).FirstAsync(x => x.NameEn == "Mathematics", ct);
            var stage = await db.EducationStages.OrderBy(x => x.SortOrder).FirstAsync(ct);
            db.TeacherSubjects.Add(new TeacherSubject
            {
                TeacherId = teacher.Id, SubjectId = subject.Id, StageId = stage.Id,
                Mode = LessonMode.Online, Price = 100m, DurationMinutes = 60
            });
            foreach (var day in Enum.GetValues<DayOfWeek>())
                db.AvailabilityRules.Add(new AvailabilityRule
                {
                    TeacherId = teacher.Id, DayOfWeek = day, StartLocal = new TimeOnly(16, 0), EndLocal = new TimeOnly(20, 0),
                    SlotMinutes = 60, BufferMinutes = 0, Mode = LessonMode.Online
                });
            await db.SaveChangesAsync(ct);
        }

        await sp.GetRequiredService<ISlotGenerator>().RegenerateAsync(teacher.Id, ct);
        logger.LogWarning("Sandbox users ready: {Student} / {Teacher} (password from Seed:SandboxPassword).", SandboxStudent, SandboxTeacher);
    }

    private static async Task SeedAdminAsync(IServiceProvider sp, ILogger logger)
    {
        var config = sp.GetRequiredService<IConfiguration>();
        var identifier = config["Seed:AdminIdentifier"];
        var password = config["Seed:AdminPassword"];
        if (string.IsNullOrWhiteSpace(identifier) || string.IsNullOrWhiteSpace(password)) return;

        var users = sp.GetRequiredService<UserManager<AppUser>>();
        var db = sp.GetRequiredService<NibrasDbContext>();
        var existing = await users.FindByNameAsync(identifier.ToLowerInvariant());
        if (existing is not null)
        {
            // استرداد قفل المدير (ضاع مفتاح التطبيق): Seed:ResetAdminTwoFactor=true يعطّل الثنائية لهذا المدير فقط ويعيد توليد المفتاح،
            // فيدخل بكلمة المرور ثم يفعّلها من جديد في /two-factor-setup (يظهر المفتاح على الشاشة، لا في السجل). أزل الإعداد بعد الاستعمال.
            if (string.Equals(config["Seed:ResetAdminTwoFactor"], "true", StringComparison.OrdinalIgnoreCase))
            {
                await users.SetTwoFactorEnabledAsync(existing, false);
                await users.ResetAuthenticatorKeyAsync(existing);
                await users.ResetAccessFailedCountAsync(existing);
                await users.SetLockoutEndDateAsync(existing, null);
                logger.LogWarning("Admin two-factor reset for {Identifier}. Sign in, then enable it again at /two-factor-setup. Remove Seed:ResetAdminTwoFactor now.", identifier);
            }
            return;
        }

        var admin = new AppUser
        {
            UserName = identifier.ToLowerInvariant(),
            Email = identifier.ToLowerInvariant(),
            EmailConfirmed = true,
            LockoutEnabled = true,
            CreatedAtUtc = DateTime.UtcNow
        };

        var created = await users.CreateAsync(admin, password);
        if (!created.Succeeded)
            throw new InvalidOperationException("Admin seed failed: " + string.Join("; ", created.Errors.Select(e => e.Code)));

        await users.AddToRoleAsync(admin, Roles.Admin);
        db.UserProfiles.Add(new UserProfile { UserId = admin.Id, FullName = "System Admin", DisplayName = "Admin" });
        await db.SaveChangesAsync();

        // المصادقة الثنائية اختيارية: لا تُفعَّل هنا ولا يُكتب أي مفتاح في السجل. يُعرض على المدير عرض تفعيلها (بالمفتاح والباركود) عند أول دخول.
        logger.LogWarning("Seeded admin {Identifier}. Two-factor is optional: you will be offered to enable it at first sign-in.", identifier);
    }

    /// <summary>
    /// موظف دعم للتطوير فقط (Development) لتجربة شاشة النزاعات والتذاكر. يتطلب Seed:SupportIdentifier وSeed:SupportPassword،
    /// وتُفعَّل له المصادقة الثنائية (سياسة Support تشترطها) ويظهر مفتاح TOTP مرة واحدة في السجل.
    /// </summary>
    private static async Task SeedSupportAgentAsync(IServiceProvider sp, ILogger logger)
    {
        var config = sp.GetRequiredService<IConfiguration>();
        var identifier = config["Seed:SupportIdentifier"];
        var password = config["Seed:SupportPassword"];
        if (string.IsNullOrWhiteSpace(identifier) || string.IsNullOrWhiteSpace(password)) return;
        if (!sp.GetRequiredService<IHostEnvironment>().IsDevelopment())
        {
            logger.LogWarning("Seed:SupportIdentifier ignored: allowed in Development only.");
            return;
        }

        var users = sp.GetRequiredService<UserManager<AppUser>>();
        var db = sp.GetRequiredService<NibrasDbContext>();
        var name = identifier.Trim().ToLowerInvariant();
        if (await users.FindByNameAsync(name) is not null) return;

        var agent = new AppUser { UserName = name, Email = name, EmailConfirmed = true, LockoutEnabled = true, CreatedAtUtc = DateTime.UtcNow };
        var created = await users.CreateAsync(agent, password);
        if (!created.Succeeded)
            throw new InvalidOperationException("Support seed failed: " + string.Join("; ", created.Errors.Select(e => e.Code)));

        await users.AddToRoleAsync(agent, Roles.Support);
        db.UserProfiles.Add(new UserProfile { UserId = agent.Id, FullName = "Support Agent", DisplayName = "الدعم" });
        await db.SaveChangesAsync();

        await users.ResetAuthenticatorKeyAsync(agent);
        var key = await users.GetAuthenticatorKeyAsync(agent);
        await users.SetTwoFactorEnabledAsync(agent, true);
        logger.LogWarning("Seeded support agent {Identifier}. Authenticator key (shown once): {Key}", name, key);
    }
}
