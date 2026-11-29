// لقطات لكل صفحات الواجهة بواجهة خلفية محاكاة (بدون خادم ولا قاعدة بيانات).
// التشغيل:  1) npm i -D playwright   2) npx playwright install chromium
//          3) npm run dev (في نافذة أخرى)   4) node scripts/screenshots.mjs
// النتيجة: مجلد web/shots فيه PNG لكل صفحة بعرض الكمبيوتر والجوال. ضعه في zip وأرسله.
import { chromium } from "playwright";
import { mkdirSync, rmSync } from "node:fs";

const BASE = process.env.BASE ?? "http://localhost:5173";
const OUT = new URL("../shots/", import.meta.url).pathname.replace(/^\/([A-Za-z]:)/, "$1");
rmSync(OUT, { recursive: true, force: true }); mkdirSync(OUT, { recursive: true });

const now = Date.now();
const iso = (h = 0) => new Date(now + h * 3600e3).toISOString();
const D = (o = {}) => o;

// ───────── بيانات تجريبية ─────────
const subjects = [{ id: 1, nameAr: "الرياضيات", nameEn: "Math", category: "Science", isActive: true }, { id: 2, nameAr: "الفيزياء", nameEn: "Physics", category: "Science", isActive: true }, { id: 3, nameAr: "اللغة الإنجليزية", nameEn: "English", category: "Language", isActive: true }];
const stages = [{ id: 1, nameAr: "ابتدائي", nameEn: "Primary", track: null, sortOrder: 1, isActive: true }, { id: 2, nameAr: "متوسط", nameEn: "Middle", track: null, sortOrder: 2, isActive: true }, { id: 3, nameAr: "ثانوي", nameEn: "Secondary", track: null, sortOrder: 3, isActive: true }];
const cities = [{ id: 1, nameAr: "الجبيل الصناعية", nameEn: "Jubail", isActive: true }];
const districts = [{ id: 1, cityId: 1, nameAr: "الفناتير", nameEn: "Fanateer", isActive: true }, { id: 2, cityId: 1, nameAr: "الجبيل البلد", nameEn: "Jubail Balad", isActive: true }];
const teacherCards = [
  { id: "t1", displayName: "السيد فرج | MathTech", bioExcerpt: "مدرس رياضيات وتقنية وبرمجة، أقدم تجربة تعليمية مبسطة وتفاعلية تساعد الطلاب على فهم المفاهيم وتنمية مهارات التفكير وحل المشكلات.", gender: "Male", modes: "Both", subjects: [{ id: 1, nameAr: "الرياضيات" }, { id: 2, nameAr: "الفيزياء" }], minPrice: 85, currency: "SAR", ratingAverage: 4.8, ratingCount: 23, isVerified: true, nextAvailableUtc: iso(30) },
  { id: "t2", displayName: "نورة العتيبي", bioExcerpt: "معلمة لغة إنجليزية بخبرة 8 سنوات في التحضير للاختبارات.", gender: "Female", modes: "Online", subjects: [{ id: 3, nameAr: "اللغة الإنجليزية" }], minPrice: 70, currency: "SAR", ratingAverage: null, ratingCount: 0, isVerified: false, nextAvailableUtc: null }
];
const offers = [
  { subjectId: 1, subjectNameAr: "الرياضيات", subjectNameEn: "Math", stageId: 3, stageNameAr: "ثانوي", mode: "Online", price: 120, currency: "SAR", durationMinutes: 60 },
  { subjectId: 2, subjectNameAr: "الفيزياء", subjectNameEn: "Physics", stageId: 3, stageNameAr: "ثانوي", mode: "Home", price: 150, currency: "SAR", durationMinutes: 60 }
];
const teacherPublic = { id: "t1", displayName: "السيد فرج | MathTech", bio: "مدرس رياضيات وتقنية وبرمجة بخبرة 10 سنوات. أحرص على بناء الفهم قبل الحفظ.", experience: "10 سنوات في التدريس الخصوصي", languages: ["ar", "en"], gender: "Male", modes: "Both", offers, ratingAverage: 4.8, ratingCount: 23, isVerified: true };
const slots = [0, 1, 2, 3].map(i => ({ slotId: `s${i}`, startUtc: iso(24 + i * 2), endUtc: iso(25 + i * 2), startLocal: "2026-11-08T16:00:00", endLocal: "2026-11-08T17:00:00", durationMinutes: 60, mode: "Online" }));
const reviews = { items: [{ id: "r1", rating: 5, comment: "شرح ممتاز وصبر مع الطالب.", authorDisplayName: "ولي أمر", createdAtUtc: iso(-72), teacherReply: "شكرًا لك.", teacherReplyAtUtc: iso(-70) }, { id: "r2", rating: 4, comment: null, authorDisplayName: "طالب", createdAtUtc: iso(-200), teacherReply: null, teacherReplyAtUtc: null }], page: 1, pageSize: 20, totalCount: 2 };
const bk = (id, status, extra = {}) => ({ id, status, viewerRole: "Student", teacherId: "t1", teacherDisplayName: "السيد فرج | MathTech", studentDisplayName: "سارة", subjectNameAr: "الرياضيات", stageNameAr: "ثانوي", mode: "Online", startUtc: iso(30), endUtc: iso(31), startLocal: "2026-11-08T16:00:00", endLocal: "2026-11-08T17:00:00", price: 120, travelFee: 0, total: 120, currency: "SAR", expiresAtUtc: null, statusReason: null, startCode: null, refundAmount: null, createdAtUtc: iso(-5), ...extra });
const bookings = [bk("b1", "PendingPayment", { expiresAtUtc: iso(1) }), bk("b2", "Confirmed", { mode: "Home", travelFee: 30, total: 150, price: 120, startCode: "4821" }), bk("b3", "Completed", { startUtc: iso(-48) }), bk("b4", "PendingTeacherApproval"), bk("b5", "Cancelled", { statusReason: "ألغاه الطالب", refundAmount: 120 })];
const paged = items => ({ items, page: 1, pageSize: 30, totalCount: items.length });
const notices = { items: [{ id: "n1", type: "booking.confirmed", title: "تم تأكيد حجزك", body: "حجزك مع السيد فرج مؤكد.", bookingId: "b2", createdAtUtc: iso(-1), isRead: false }, { id: "n2", type: "booking.reminder_24h", title: "تذكير بالحصة", body: "حصتك غدًا الساعة 4 مساءً.", bookingId: "b2", createdAtUtc: iso(-30), isRead: true }], page: 1, pageSize: 30, totalCount: 2, unreadCount: 1 };
const noticePrefs = { note: "الرسائل النصية للتذكيرات المهمة فقط.", items: ["Bookings", "Reminders", "Payments", "Reviews", "Support", "Account"].map((c, i) => ({ category: c, email: true, sms: i < 2, smsAvailable: i < 3 })) };
const ticket = (id, status, subject) => ({ id, reference: "NB-" + id.toUpperCase(), category: "Booking", priority: "Normal", status, subject, description: "لم أتلقَّ رابط الحصة.", bookingId: null, createdAtUtc: iso(-10) });
const tickets = [ticket("a1", "Open", "لم يصلني رابط الحصة"), ticket("a2", "Resolved", "استفسار عن الاسترداد"), ticket("a3", "WaitingUser", "تعديل بيانات")];
const profile = { id: "u1", fullName: "سارة محمد", displayName: "سارة", gender: "Female", cityId: 1, locale: "ar", email: "sara@example.com", phoneNumber: null, roles: ["Student"] };
const myTeacher = { userId: "t1", displayName: "السيد فرج | MathTech", legalName: "فرج السيد", bio: "مدرس رياضيات", experience: "10 سنوات", qualification: "بكالوريوس رياضيات", languages: ["ar", "en"], lessonModes: "Both", status: "Approved", isPublished: true, statusReason: null, offers: offers.map((o, i) => ({ id: "o" + i, ...o })), submitBlockers: [], documents: [{ id: "d1", documentType: "NationalIdOrIqama", status: "Approved", uploadedAtUtc: iso(-400), rejectionReason: null }, { id: "d2", documentType: "Qualification", status: "Rejected", uploadedAtUtc: iso(-300), rejectionReason: "الصورة غير واضحة" }, { id: "d3", documentType: "Other", status: "Pending", uploadedAtUtc: iso(-100), rejectionReason: null }], serviceAreas: [{ cityId: 1, districtId: 1, districtNameAr: "الفناتير", travelFee: 20, isActive: true }] };
const wallet = { currency: "SAR", available: 102, holding: 59.5, inPayout: 0, paid: 340, minPayoutAmount: 0, holdHours: 48, canWithdraw: true, bankAccount: { holderName: "فرج السيد", ibanMasked: "SA•• •••• •••• •••• 7519" }, payouts: [{ id: "po1", teacherId: "t1", amount: 340, currency: "SAR", status: "Paid", providerReference: "BANK-REF-1", failureReason: null, itemCount: 4, requestedAtUtc: iso(-9), paidAtUtc: iso(-8) }, { id: "po2", teacherId: "t1", amount: 85, currency: "SAR", status: "Pending", providerReference: null, failureReason: null, itemCount: 1, requestedAtUtc: iso(-1), paidAtUtc: null }] };
const earnings = { currency: "SAR", holding: 59.5, available: 0, inPayout: 0, paid: 340, items: [{ bookingId: "b3", amount: 59.5, kind: "Lesson", recognizedAtUtc: iso(-5), state: "holding" }, { bookingId: "b6", amount: 102, kind: "Lesson", recognizedAtUtc: iso(-120), state: "paid" }, { bookingId: "b7", amount: 85, kind: "Lesson", recognizedAtUtc: iso(-200), state: "paid" }] };
const analytics = { from: "2026-10-08", to: "2026-11-06", totalBookings: 148, completed: 96, cancelled: 14, cancellationRate: 0.0946, activeTeachers: 23, grossAmount: 11840, commissionAmount: 1776, averageBookingValue: 123.33,
  byStatus: [{ status: "Confirmed", count: 20 }, { status: "Completed", count: 96 }, { status: "Cancelled", count: 14 }, { status: "PendingPayment", count: 18 }],
  daily: Array.from({ length: 30 }, (_, i) => ({ date: `2026-10-${String(i + 8).padStart(2, "0")}`, bookings: 2 + ((i * 7) % 9), completed: 1 + (i % 5) })),
  topDistricts: [{ districtId: 1, districtNameAr: "الفناتير", bookings: 31, completed: 22 }, { districtId: 2, districtNameAr: "الدفي", bookings: 24, completed: 17 }] };
const dashboard = { generatedAtUtc: iso(), todayRiyadh: "2026-11-06", bookingsToday: { total: 12, awaitingTeacher: 3, awaitingPayment: 2, confirmed: 5, inProgress: 2 }, teacherReviewQueue: { pending: 4, oldestWaitingSinceUtc: iso(-80) }, openDisputes: 2, tickets: { open: 9, unassigned: 3, urgent: 1, awaitingFirstResponse: 2 }, payments: { failedLast24h: 1, needsReview: 2, refundsPendingApproval: 3, refundsFailed: 0 } };
const audit = { items: [{ id: "l1", createdAtUtc: iso(-1), actorId: "u", action: "teacher.approved", entityType: "Teacher", entityId: "3e988c70-b99a", correlationId: null }, { id: "l2", createdAtUtc: iso(-5), actorId: "u", action: "dispute.appeal_decided", entityType: "Dispute", entityId: "5593f1b4-78ad", correlationId: null }], page: 1, pageSize: 20, totalCount: 2 };
const adminDispute = { dispute: { id: "x1", bookingId: "b3", reason: "QualityIssue", details: "الحصة لم تكن بالجودة المتوقعة.", status: "Open", openedByRole: "Student", createdAtUtc: iso(-20), decision: null, decisionNote: null, refundAmount: null, decidedAtUtc: null }, bookingStatus: "Disputed", mode: "Online", startUtc: iso(-48), endUtc: iso(-47), lessonPrice: 120, travelFee: 0, lessonStartedAtUtc: iso(-48), lessonEndedAtUtc: iso(-47), completionSource: "Manual", history: [{ from: "Confirmed", to: "InProgress", atUtc: iso(-48), reason: null }, { from: "InProgress", to: "Disputed", atUtc: iso(-20), reason: "نزاع" }], payment: { status: "Succeeded", amount: 120, refundedAmount: 0, refundReserved: 0, currency: "SAR" } };
const refunds = [{ id: "rf1", paymentId: "p1", bookingId: "b3", amount: 120, currency: "SAR", kind: "Dispute", status: "PendingApproval", reason: "قرار نزاع", requestedBy: "support", approvedBy: null, providerReference: null, createdAtUtc: iso(-3), completedAtUtc: null }];
const payouts = [{ id: "po1", teacherId: "t1", amount: 340, currency: "SAR", status: "Pending", providerReference: null, failureReason: null, itemCount: 4, requestedAtUtc: iso(-6), paidAtUtc: null }];
const recon = [{ id: "rc1", runDate: "2026-11-05", provider: "Moyasar", matchedCount: 18, mismatchCount: 1, status: "Mismatches", details: null, createdAtUtc: iso(-12) }, { id: "rc2", runDate: "2026-11-04", provider: "Moyasar", matchedCount: 22, mismatchCount: 0, status: "Clean", details: null, createdAtUtc: iso(-36) }];
const report = { fromUtc: iso(-720), toUtc: iso(), ledgerBalanced: true, paymentsSucceeded: 62, paymentsTotal: 7440, refundsSucceeded: 4, refundsTotal: 480, commissionRecognized: 1044, teacherAmountRecognized: 5916, payoutsByStatus: { Paid: 5200, Pending: 340 } };
const rules = [{ id: "c1", rate: 0.15, appliesTo: null, effectiveFromUtc: iso(-2000), effectiveToUtc: null, isActive: true }];
const perms = [{ code: "dashboard.view", descriptionAr: "عرض لوحة الإدارة" }, { code: "catalog.manage", descriptionAr: "إدارة الأحياء" }, { code: "refunds.approve", descriptionAr: "اعتماد الاستردادات" }];
const rbacRoles = [{ name: "مشرف مالي", permissions: ["dashboard.view", "refunds.approve"], memberCount: 2 }, { name: "مشرف كتالوج", permissions: ["catalog.manage"], memberCount: 0 }];
const pendingTeachers = paged([{ userId: "t9", displayName: "خالد الدوسري", legalName: "خالد", reviewType: "NewProfile", status: "PendingReview", waitingSinceUtc: iso(-30) }, { userId: "t8", displayName: "ريم الشمري", legalName: "ريم", reviewType: "ChangeRequest", status: "PendingReview", waitingSinceUtc: null }]);
const adminTickets = paged(tickets.map((t, i) => ({ ...t, assignedTo: i ? "support" : null, updatedAtUtc: iso(-2), firstResponseAtUtc: null, priority: i ? "Normal" : "High" })));
const consents = [{ documentType: "Terms", version: "1.0" }];
const sessions = [{ familyId: "f1", deviceInfo: "Chrome على Windows", ipAddress: "1.1.1.1", lastActiveUtc: iso(-1), isCurrent: true }, { familyId: "f2", deviceInfo: "Safari على iPhone", ipAddress: null, lastActiveUtc: iso(-30), isCurrent: false }];
const deps = [{ id: "dp1", fullName: "ليان", gender: "Female", dateOfBirth: null, relationship: "Mother" }];
const addresses = [{ id: "ad1", cityId: 1, cityNameAr: "الجبيل الصناعية", districtId: 1, districtNameAr: "الفناتير", label: "المنزل", details: null, isDefault: true }];
const dataReqs = [{ id: "dr1", type: "Access", status: "InProgress", details: "نسخة من بياناتي", createdAtUtc: iso(-50), dueAtUtc: iso(500), isOverdue: false, resolutionNote: null, resolvedAtUtc: null }];
const availability = [{ id: "av1", dayOfWeek: "Sunday", startLocal: "16:00", endLocal: "20:00", slotMinutes: 60, bufferMinutes: 10, mode: "Online", validFrom: null, validTo: null }];

const users = {
  anon: null,
  student: { id: "u1", displayName: "سارة", roles: ["Student"], permissions: [] },
  teacher: { id: "t1", displayName: "السيد فرج", roles: ["Teacher"], permissions: [] },
  admin: { id: "a1", displayName: "Admin", roles: ["Admin", "Support", "Finance", "TeacherReviewer"], permissions: [] }
};

// ───────── محاكاة الواجهة الخلفية ─────────
const ok = (body, status = 200) => ({ status, contentType: "application/json", body: JSON.stringify(body) });
const rules_ = [
  [/^\/cities$/, () => cities], [/^\/cities\/\d+\/districts$/, () => districts], [/^\/subjects$/, () => subjects], [/^\/education-stages$/, () => stages],
  [/^\/teachers$/, () => paged(teacherCards)], [/^\/teachers\/[^/]+$/, () => teacherPublic], [/^\/teachers\/[^/]+\/reviews$/, () => reviews], [/^\/teachers\/[^/]+\/availability$/, () => slots],
  [/^\/bookings\/me$/, () => paged(bookings)], [/^\/teacher\/bookings$/, () => paged(bookings.map(b => ({ ...b, viewerRole: "Teacher" })))],
  [/^\/bookings\/[^/]+\/disputes$/, () => null], [/^\/bookings\/[^/]+\/messages$/, () => []], [/^\/bookings\/[^/]+\/reschedule-requests$/, () => []],
  [/^\/me\/notifications$/, () => notices], [/^\/me\/notification-preferences$/, () => noticePrefs],
  [/^\/me\/profile$/, () => profile], [/^\/me\/consents\/required$/, () => consents], [/^\/me\/sessions$/, () => sessions], [/^\/me\/data-requests$/, () => dataReqs],
  [/^\/me\/dependents$/, () => deps], [/^\/me\/addresses$/, () => addresses], [/^\/me\/favorites\/teachers$/, () => paged(teacherCards)],
  [/^\/support\/tickets$/, () => paged(tickets)], [/^\/support\/tickets\/[^/]+$/, () => ({ ticket: tickets[0], messages: [{ id: "m1", isStaff: false, body: "لم أتلقَّ رابط الحصة.", createdAtUtc: iso(-9) }, { id: "m2", isStaff: true, body: "نراجع الأمر الآن.", createdAtUtc: iso(-8) }] })],
  [/^\/teacher\/profile$/, () => myTeacher], [/^\/teacher\/wallet$/, () => wallet], [/^\/teacher\/earnings/, () => earnings], [/^\/teacher\/documents$/, () => myTeacher.documents], [/^\/teacher\/subjects$/, () => myTeacher.offers],
  [/^\/teacher\/service-areas$/, () => myTeacher.serviceAreas], [/^\/teacher\/availability-rules$/, () => availability], [/^\/teacher\/reviews$/, () => reviews],
  [/^\/admin\/dashboard$/, () => dashboard], [/^\/admin\/dashboard\/analytics$/, () => analytics], [/^\/admin\/audit-logs$/, () => audit], [/^\/admin\/teachers\/pending$/, () => pendingTeachers], [/^\/admin\/teachers\/[^/]+$/, () => ({ ...myTeacher, documents: myTeacher.documents })],
  [/^\/admin\/disputes$/, () => paged([{ id: "x1", bookingId: "b3", reason: "QualityIssue", status: "Open", decision: null, openedByRole: "Student", createdAtUtc: iso(-20) }])], [/^\/admin\/disputes\/[^/]+$/, () => adminDispute],
  [/^\/admin\/support\/tickets$/, () => adminTickets], [/^\/admin\/review-reports$/, () => paged([{ id: "rr1", reviewId: "r1", rating: 1, comment: "تعليق مسيء", reviewStatus: "Published", reason: "إساءة", status: "Open", createdAtUtc: iso(-3) }])],
  [/^\/admin\/message-reports$/, () => paged([{ id: "mr1", bookingId: "b3", messageId: "m", reason: "محتوى غير لائق", status: "Open", createdAtUtc: iso(-4) }])],
  [/^\/admin\/data-requests$/, () => paged(dataReqs.map(r => ({ ...r, userId: "u1", assignedTo: null })))],
  [/^\/admin\/refunds$/, () => paged(refunds)], [/^\/admin\/payouts$/, () => paged(payouts)], [/^\/admin\/commission-rules$/, () => rules], [/^\/admin\/reconciliation$/, () => paged(recon)], [/^\/admin\/financial-report$/, () => report],
  [/^\/admin\/rbac\/permissions$/, () => perms], [/^\/admin\/rbac\/roles$/, () => rbacRoles], [/^\/admin\/rbac\/users/, () => []],
  [/^\/admin\/catalog\/districts/, () => districts]
];
const unmatched = new Set();

async function makeContext(browser, role, mobile) {
  const ctx = await browser.newContext({ viewport: mobile ? { width: 390, height: 844 } : { width: 1280, height: 800 }, locale: "ar-SA", timezoneId: "Asia/Riyadh", deviceScaleFactor: mobile ? 2 : 1 });
  await ctx.route("**/api/v1/**", async route => {
    const url = new URL(route.request().url()); const path = url.pathname.replace("/api/v1", ""); const method = route.request().method();
    if (path === "/auth/refresh") return users[role] ? route.fulfill(ok({ accessToken: "x", expiresAtUtc: iso(1), user: users[role], consentRequired: false })) : route.fulfill(ok({ message: "no session", errors: [] }, 401));
    if (method !== "GET") return route.fulfill(ok({}));
    for (const [re, h] of rules_) if (re.test(path)) { const b = h(); return b === null ? route.fulfill(ok({ message: "لا يوجد", errors: [{ code: "NOT_FOUND", message: "لا يوجد" }] }, 404)) : route.fulfill(ok(b)); }
    unmatched.add(path); return route.fulfill(ok({ message: "غير مُحاكى", errors: [] }, 404));
  });
  return ctx;
}

const plan = [
  ["anon", [["home", "/"], ["login", "/login"], ["register", "/register"], ["forgot", "/forgot-password"], ["terms", "/terms"], ["policies", "/policies"]]],
  ["student", [["teacher-profile", "/teachers/t1"], ["account", "/account"], ["bookings", "/bookings"], ["favorites", "/favorites"], ["addresses", "/addresses"], ["notifications", "/notifications"], ["support", "/support"]]],
  ["teacher", [["teacher-area", "/teacher"]]],
  ["admin", [["admin-dashboard", "/admin/dashboard"], ["admin-teachers", "/admin/teachers"], ["admin-districts", "/admin/districts"], ["admin-roles", "/admin/roles"], ["admin-finance", "/admin/finance"], ["admin-support", "/admin/support"]]]
];

const browser = await chromium.launch();
let count = 0;
for (const mobile of [false, true]) {
  for (const [role, pages] of plan) {
    const ctx = await makeContext(browser, role, mobile);
    const page = await ctx.newPage();
    page.on("pageerror", e => console.log("PAGE ERROR", role, e.message.slice(0, 160)));
    for (const [name, path] of pages) {
      await page.goto(BASE + path, { waitUntil: "networkidle" }).catch(() => {});
      await page.waitForTimeout(400);
      const size = mobile ? "mob" : "desk";
      await page.screenshot({ path: `${OUT}${name}-${size}.png`, fullPage: true }); count++;
      const tabs = page.getByRole("tab");
      const n = await tabs.count();
      for (let i = 1; i < n; i++) {
        await tabs.nth(i).click().catch(() => {}); await page.waitForTimeout(350);
        await page.screenshot({ path: `${OUT}${name}-tab${i + 1}-${size}.png`, fullPage: true }); count++;
      }
    }
    await ctx.close();
  }
}
await browser.close();
console.log(`تم: ${count} لقطة في ${OUT}`);
if (unmatched.size) console.log("مسارات لم تُحاكَ:", [...unmatched].join(" | "));
