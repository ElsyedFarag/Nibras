import type { BookingStatus, LessonMode, NoticeCategory, TicketCategory } from "./types";

export const bookingStatusAr: Record<BookingStatus, string> = {
  PendingTeacherApproval: "بانتظار موافقة المدرس", PendingPayment: "بانتظار الدفع", Confirmed: "مؤكد",
  InProgress: "جارية الآن", Completed: "مكتملة", Disputed: "قيد النزاع", Rejected: "مرفوض", Expired: "منتهي", Cancelled: "ملغى"
};
export const modeAr: Record<LessonMode, string> = { None: "—", Home: "منزلي", Online: "عن بُعد", Both: "منزلي وعن بُعد" };
export const categoryAr: Record<NoticeCategory, string> = {
  Bookings: "الحجوزات", Reminders: "التذكيرات", Payments: "المدفوعات", Reviews: "التقييمات", Support: "الدعم", Account: "الحساب"
};
export const ticketCategoryAr: Record<TicketCategory, string> = {
  Booking: "حجز", Payment: "دفع", Teacher: "مدرس", Safety: "سلامة", Technical: "مشكلة تقنية", Account: "حساب", Other: "أخرى"
};
export const ticketStatusAr: Record<string, string> = {
  Open: "مفتوحة", InProgress: "قيد المعالجة", WaitingUser: "بانتظار ردك", Resolved: "تم الحل", Closed: "مغلقة"
};
const errorAr: Record<string, string> = {
  OTP_INVALID: "رمز التحقق غير صحيح أو منتهي.",
  OUT_OF_SERVICE_AREA: "هذا المدرس لا يخدم الحي المحدد."
};
export const errorText = (code: string | undefined, fallback: string) => (code && errorAr[code]) || fallback;

const fmt = new Intl.DateTimeFormat("ar-SA", { weekday: "long", day: "numeric", month: "long", hour: "numeric", minute: "2-digit", timeZone: "Asia/Riyadh" });
export const formatWhen = (utcIso: string) => fmt.format(new Date(utcIso.endsWith("Z") ? utcIso : utcIso + "Z"));
export const formatMoney = (n: number, currency = "SAR") =>
  new Intl.NumberFormat("ar-SA", { style: "currency", currency }).format(n);
export const newKey = () => crypto.randomUUID();

export const verificationAr: Record<string, string> = {
  Draft: "مسودة", PendingReview: "قيد المراجعة", Approved: "معتمد", Rejected: "مرفوض", Suspended: "موقوف"
};
export const dayAr: Record<string, string> = {
  Sunday: "الأحد", Monday: "الاثنين", Tuesday: "الثلاثاء", Wednesday: "الأربعاء", Thursday: "الخميس", Friday: "الجمعة", Saturday: "السبت"
};

export const docTypeAr: Record<string, string> = {
  NationalIdOrIqama: "الهوية أو الإقامة", Qualification: "المؤهل", CriminalRecord: "صحيفة السوابق", Other: "أخرى"
};

/** أسماء الحقول في رسائل التحقق (الخادم يرجعها camelCase). */
export const fieldAr: Record<string, string> = {
  displayName: "الاسم المعروض", legalName: "الاسم القانوني", bio: "النبذة", experience: "الخبرة", qualification: "المؤهل",
  languages: "اللغات", lessonModes: "نمط الحصص", fullName: "الاسم الكامل", identifier: "الجوال أو البريد",
  password: "كلمة المرور", subject: "العنوان", description: "التفاصيل", body: "النص", title: "العنوان", linkUrl: "الرابط", linkLabel: "نص الزر", audience: "الجمهور", rules: "قواعد التوفر", offers: "العروض"
};

/** رموز اللغات المقبولة في الخادم (TeacherRules.AllowedLanguages) وأسماؤها. */
export const languageAr: Record<string, string> = { ar: "العربية", en: "الإنجليزية", ur: "الأردية", fr: "الفرنسية", tr: "التركية" };
export const languageName = (code: string) => languageAr[code.toLowerCase()] ?? code;

export const docStatusAr: Record<string, string> = { Pending: "قيد المراجعة", Approved: "مقبول", Rejected: "مرفوض" };

export const disputeReasonAr: Record<string, string> = {
  LessonNotHeld: "الحصة لم تُعقد", TeacherNoShow: "غاب المدرس", StudentNoShow: "غاب الطالب", QualityIssue: "مشكلة في جودة الحصة",
  SafetyConcern: "مخاوف تتعلق بالسلامة", BillingIssue: "مشكلة في المبلغ", Other: "أخرى"
};
export const disputeDecisionAr: Record<string, string> = { Rejected: "رُفض النزاع", FullRefund: "استرداد كامل", PartialRefund: "استرداد جزئي" };

export const priorityAr: Record<string, string> = { Low: "منخفضة", Normal: "عادية", High: "عالية", Urgent: "عاجلة" };

export const paymentStatusAr: Record<string, string> = {
  Pending: "بانتظار الدفع", Succeeded: "مدفوعة", Failed: "فشلت", Cancelled: "ملغاة", PartiallyRefunded: "مستردة جزئيًا", Refunded: "مستردة"
};
export const reconStatusAr: Record<string, string> = { Clean: "مطابقة", Mismatches: "بها فروق", Failed: "فشلت" };
export const userStatusAr: Record<string, string> = { Active: "نشط", Suspended: "موقوف", Unverified: "غير مفعّل" };
export const roleAr: Record<string, string> = { Student: "الطالب", Parent: "ولي الأمر", Teacher: "المدرس", Admin: "الإدارة", Support: "الدعم", Finance: "المالية", TeacherReviewer: "مراجع المدرسين" };

export const payoutStatusAr: Record<string, string> = {
  Pending: "بانتظار الاعتماد", Processing: "قيد التحويل", Paid: "تم التحويل", Failed: "فشل التحويل", OnHold: "معلّقة"
};

const reasonCodesAr: Record<string, string> = {
  payment_succeeded: "تم الدفع بنجاح",
  teacher_suspended: "أُلغي الحجز لإيقاف حساب المدرس",
  timeout: "انتهت مهلة الإجراء",
  expired: "انتهت المهلة",
  package_rollback: "أُلغي لتعذر حجز كل حصص الباقة",
  auto_after_24h: "اكتملت تلقائيًا بعد 24 ساعة",
  dispute_appeal_overturned: "قُبل الاستئناف على قرار النزاع",
  booking_cancelled_by_teacher: "ألغى المدرس الحجز",
  booking_cancelled_by_student: "ألغى الطالب الحجز",
  booking_paid_by_other_payment: "دُفع الحجز بعملية دفع أخرى",
  duplicate_payment_for_booking: "دفعة مكررة لنفس الحجز",
  amount_or_currency_mismatch: "المبلغ أو العملة لا يطابق ما سُجّل",
  provider_checkout_error: "تعذّر بدء الدفع لدى مزود الدفع",
  provider_failed: "فشلت العملية لدى مزود الدفع",
  provider_paid: "أكّد مزود الدفع السداد",
  provider_voided: "أُلغيت العملية لدى مزود الدفع",
  refund_detected_at_provider: "استرداد رُصد لدى مزود الدفع",
  refund_performed_outside_platform: "استرداد نُفّذ خارج المنصة",
  refund_rejected_by_provider: "رفض مزود الدفع الاسترداد",
  provider_refunded_total_below_recorded: "إجمالي المسترد لدى المزود أقل من المسجّل",
  late_cancellation_retained_amount_unassigned: "إلغاء متأخر: المبلغ المحتجز بانتظار تحديد وجهته",
  student_no_show_retained_amount_unassigned: "غياب الطالب: المبلغ المحتجز بانتظار تحديد وجهته"
};
const HEX_ID = /^[0-9a-f]{32}$/;
/** رموز بصيغة «بادئة:قيمة» (مثل dispute:QualityIssue أو dispute_appeal:<معرّف>). */
function prefixedReasonAr(prefix: string, value: string): string | null {
  const isId = HEX_ID.test(value);
  switch (prefix) {
    case "dispute": return isId ? "استرداد بقرار نزاع" : `نزاع: ${disputeReasonAr[value] ?? "مشكلة في الحصة"}`;
    case "dispute_decision": return `قرار النزاع: ${disputeDecisionAr[value] ?? "صدر قرار"}`;
    case "dispute_appeal": return "استرداد بقرار استئناف نزاع";
    case "dispute_appeal_overturned": return "قُبل الاستئناف على قرار النزاع";
    case "refund": return "استرداد";
    case "auto": return "استرداد تلقائي";
    default: return null;
  }
}
/** سبب الحالة: الرموز الداخلية (إنجليزية) تُترجم، وما لا نعرفه يُخفى؛ وما كتبه المستخدم بنص حر يظهر كما هو. */
export function reasonAr(reason?: string | null): string | null {
  if (!reason) return null;
  const m = /^([a-z0-9_]+):([A-Za-z0-9_]+)$/.exec(reason);
  if (m) return prefixedReasonAr(m[1], m[2]);
  if (/^[a-z0-9_]+$/.test(reason)) return reasonCodesAr[reason] ?? null;
  return reason;
}
