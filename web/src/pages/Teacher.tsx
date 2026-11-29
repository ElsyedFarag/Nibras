import { useEffect, useMemo, useState } from "react";
import { Link, useNavigate, useParams } from "react-router-dom";
import { Avatar, TeacherAvatar } from "../avatar";
import { get, post, qs } from "../api";
import { isCustomer, useAuth } from "../auth";
import { formatMoney, formatWhen, languageName, modeAr, newKey } from "../labels";
import type { Address, Booking, CouponPreview, Dependent, LessonMode, Paged, Review, Slot, TeacherPublic } from "../types";
import { Empty, ErrorNote, Page, useLoad, Loading, errorMessage } from "../ui";
import { PackageBuy } from "./PackageBuy";
import { truncate, useSeo } from "../seo";
import { ShareProfile } from "../share";
import { track } from "../analytics";
import { useFeedback } from "../feedback";
import { FavoriteButton, GuestPrompt } from "../authui";

export function TeacherPage() {
  const { id = "" } = useParams();
  const { user } = useAuth();
  const nav = useNavigate();
  const teacher = useLoad(() => get<TeacherPublic>(`/teachers/${id}`), [id]);
  const t0 = teacher.data;
  useEffect(() => { if (t0) track("teacher_view"); }, [!!t0]); // eslint-disable-line react-hooks/exhaustive-deps
  const subjectsText = t0 ? [...new Set(t0.offers.map(o => o.subjectNameAr))].slice(0, 3).join("، ") : "";
  useSeo(t0
    ? { title: `${t0.displayName} — مدرس ${subjectsText || "دروس خصوصية"} | نبراس`, description: truncate(`${t0.displayName}: مدرس ${subjectsText || "دروس خصوصية"} على نبراس. ${t0.bio}`, 158), noindex: false }
    : teacher.error ? { title: "المدرس غير موجود — نبراس", noindex: true } : { title: "نبراس" });
  const [offerIdx, setOfferIdx] = useState(0);
  const [addressId, setAddressId] = useState("");
  const [slotId, setSlotId] = useState("");
  const [ack, setAck] = useState(false);
  const [beneficiaryId, setBeneficiaryId] = useState("");
  const fb = useFeedback();
  const [error, setError] = useState<unknown>(null);
  const [busy, setBusy] = useState(false);
  const [bookingKey, setBookingKey] = useState(newKey); // مفتاح ثابت لمحاولة الحجز: إعادة الضغط لا تنشئ حجزًا مكررًا
  const [couponInput, setCouponInput] = useState("");
  const [coupon, setCoupon] = useState<CouponPreview | null>(null);
  const [couponError, setCouponError] = useState("");
  const [couponBusy, setCouponBusy] = useState(false);

  const reviews = useLoad(() => get<Paged<Review>>(`/teachers/${id}/reviews?pageSize=10`), [id]);
  const offer = teacher.data?.offers[offerIdx];
  const customer = isCustomer(user);
  const isParent = !!user?.roles.includes("Parent");
  const dependents = useLoad(() => (customer && isParent ? get<Dependent[]>("/me/dependents") : Promise.resolve([] as Dependent[])), [customer, isParent]);
  const addresses = useLoad(() => (customer && offer?.mode === "Home" ? get<Address[]>("/me/addresses") : Promise.resolve([])), [customer, offer?.mode]);
  const address = addresses.data?.find(a => a.id === addressId);
  const mode: LessonMode | undefined = offer?.mode;
  const needsAddress = mode === "Home";

  const slots = useLoad(
    () => (!offer || (needsAddress && !address) ? Promise.resolve([] as Slot[])
      : get<Slot[]>(`/teachers/${id}/availability${qs({ mode: offer.mode, districtId: needsAddress ? address?.districtId : undefined })}`)),
    [id, offer?.mode, offer?.subjectId, address?.districtId]
  );
  const slotsForOffer = useMemo(() => (slots.data ?? []).filter(s => s.durationMinutes === offer?.durationMinutes), [slots.data, offer]);

  // الخصم يُحسب من الخادم ويرتبط بالحصة المختارة؛ أي تغيير في الخيار أو الوقت يلغيه فيُعاد تطبيقه
  function clearCoupon() { setCoupon(null); setCouponError(""); setBookingKey(newKey()); }

  async function applyCoupon() {
    if (!offer || !slotId || !couponInput.trim()) return;
    setCouponBusy(true); setCouponError("");
    try {
      const p = await post<CouponPreview>("/bookings/coupon-preview", {
        slotId, subjectId: offer.subjectId, stageId: offer.stageId, mode: offer.mode, code: couponInput.trim()
      });
      setCoupon(p); setBookingKey(newKey());
    } catch (e) { setCoupon(null); setCouponError(errorMessage(e)); } finally { setCouponBusy(false); }
  }

  async function book() {
    if (!offer || !slotId) return;
    track("booking_start");
    setBusy(true); setError(null);
    try {
      const b = await post<Booking>("/bookings", {
        slotId, subjectId: offer.subjectId, stageId: offer.stageId, mode: offer.mode,
        addressId: needsAddress ? addressId : null, beneficiaryId: beneficiaryId || null, guardianAcknowledged: ack,
        couponCode: coupon?.code ?? null
      }, { idempotencyKey: bookingKey });
      fb.success("أُرسل طلب الحجز إلى المدرس. ستدفع بعد موافقته.", { title: "تم إرسال الطلب" });
      nav("/bookings", { state: { highlight: b.id } });
    } catch (e) { setError(e); fb.error(errorMessage(e)); } finally { setBusy(false); }
  }

  const t = teacher.data;
  return (
    <Page title={t?.displayName ?? "المدرس"}>
      <ErrorNote error={teacher.error} />
      {t && (
        <div className="teacher-layout">
          <div className="card">
          <div className="profile">
            <TeacherAvatar id={t.id} name={t.displayName} has={t.hasAvatar} className="big" />
            <div>
              <p className="meta">
                {t.isVerified && <span className="badge">موثّق</span>}
                {t.ratingAverage != null && <span className="rating">{t.ratingAverage.toFixed(1)} <small className="meta">({t.ratingCount} تقييم)</small></span>}
                <span className="chip mode">{modeAr[t.modes]}</span>
              </p>
              <p>{t.bio}</p>
              <p className="meta">{t.experience} {t.languages.length > 0 && <>• اللغات: {t.languages.map(languageName).join("، ")}</>}</p>
              <FavoriteButton teacherId={t.id} label />
            </div>
          </div>
            <ShareProfile teacherId={t.id} name={t.displayName} />
          </div>

          <aside className="booking-box card" aria-label="احجز حصة">
          <h2>احجز حصة</h2>
          {offer && <p className="booking-price"><span className="price">{formatMoney(offer.price, offer.currency)}</span> <small className="meta">/ {offer.durationMinutes} دقيقة • {modeAr[offer.mode]}</small></p>}
          {!user && <GuestPrompt title="سجّل الدخول لحجز هذه الحصة" compact>الحجز مجاني حتى يوافق المدرس، ولا تدفع قبل ذلك.</GuestPrompt>}
          {user && !customer && <p className="hint">الحجز متاح لحسابات الطلاب وأولياء الأمور.</p>}
          {customer && (
            <div className="form">
              <label>المادة والمرحلة
                <select value={offerIdx} onChange={e => { setOfferIdx(Number(e.target.value)); setSlotId(""); clearCoupon(); }}>
                  {t.offers.map((o, i) => (
                    <option key={i} value={i}>{o.subjectNameAr} — {o.stageNameAr} — {modeAr[o.mode]} — {formatMoney(o.price, o.currency)} / {o.durationMinutes} د</option>
                  ))}
                </select>
              </label>
              {isParent && (
                <label>الحصة لمن؟
                  <select value={beneficiaryId} onChange={e => setBeneficiaryId(e.target.value)}>
                    <option value="">لي أنا</option>
                    {dependents.data?.map(d => <option key={d.id} value={d.id}>{d.fullName}</option>)}
                  </select>
                  {dependents.data?.length === 0 && <small className="hint">أضف أبناءك من صفحة <Link to="/account">حسابي</Link> ليُحجز لهم.</small>}
                </label>
              )}
              {needsAddress && (
                <label>عنوان الحصة
                  <select value={addressId} onChange={e => { setAddressId(e.target.value); setSlotId(""); }}>
                    <option value="">اختر عنوانًا</option>
                    {addresses.data?.map(a => <option key={a.id} value={a.id}>{a.label ?? a.districtNameAr} — {a.cityNameAr}</option>)}
                  </select>
                  {addresses.data?.length === 0 && <small className="hint">لا توجد عناوين محفوظة. أضف عنوانًا من صفحة <Link to="/addresses">العناوين</Link> أولًا.</small>}
                </label>
              )}
              <fieldset className="slots">
                <legend>الأوقات المتاحة (بالتوقيت المحلي)</legend>
                {slots.loading && <Loading />}
                <ErrorNote error={slots.error} />
                {!slots.loading && slotsForOffer.length === 0 && <Empty>{needsAddress && !address ? "اختر عنوانًا لعرض الأوقات." : "لا أوقات متاحة لهذا الخيار حاليًا."}</Empty>}
                {slotsForOffer.map(s => (
                  <label key={s.slotId} className={`slot ${slotId === s.slotId ? "on" : ""}`}>
                    <input type="radio" name="slot" checked={slotId === s.slotId} onChange={() => { setSlotId(s.slotId); if (coupon) clearCoupon(); }} />
                    {formatWhen(s.startUtc)}
                  </label>
                ))}
              </fieldset>
              {needsAddress && (
                <label className="check">
                  <input type="checkbox" checked={ack} onChange={e => setAck(e.target.checked)} />
                  أقرّ بأن الحصة المنزلية تتطلب وجود ولي أمر أو شخص بالغ في المنزل
                </label>
              )}
              <div className="coupon">
                <label>كوبون خصم (اختياري)
                  <span className="coupon-row">
                    <input value={couponInput} dir="ltr" maxLength={32} autoComplete="off" disabled={!!coupon}
                      onChange={e => { setCouponInput(e.target.value); setCouponError(""); }} />
                    {coupon
                      ? <button type="button" onClick={() => { clearCoupon(); setCouponInput(""); }}>إزالة</button>
                      : <button type="button" disabled={!slotId || !couponInput.trim() || couponBusy} onClick={applyCoupon}>{couponBusy ? "جارٍ التحقق…" : "تطبيق"}</button>}
                  </span>
                </label>
                {!slotId && couponInput.trim() && !coupon && <small className="hint">اختر وقتًا أولًا ثم اضغط «تطبيق».</small>}
                {couponError && <p className="error" role="alert">{couponError}</p>}
                {coupon && (
                  <p className="hint coupon-ok" role="status">
                    تم تطبيق الكوبون: تدفع {formatMoney(coupon.finalPrice, coupon.currency)} بدل {formatMoney(coupon.originalPrice, coupon.currency)} (خصم {formatMoney(coupon.discount, coupon.currency)}).
                    {coupon.capped && " هذا أقصى خصم ممكن على هذه الحصة."}
                  </p>
                )}
              </div>
              <ErrorNote error={error} />
              <button className="primary" disabled={busy || !slotId || (needsAddress && (!ack || !addressId))} onClick={book}>
                {busy ? "جارٍ الإرسال…" : "أرسل طلب الحجز"}
              </button>
              <p className="hint">يصل الطلب إلى المدرس أولًا، وتدفع بعد موافقته.</p>
            </div>
          )}
          {customer && <PackageBuy teacherId={id} beneficiaryId={beneficiaryId} />}
          </aside>
          <section className="reviews-box" aria-label="التقييمات">
      <h2>التقييمات</h2>
      {reviews.data?.items.length === 0 && <Empty>لا توجد تقييمات بعد.</Empty>}
      <ul className="cards">
        {reviews.data?.items.map(r => (
          <li key={r.id} className="card">
            <div className="review-head">
              <Avatar name={r.authorDisplayName} src={r.authorHasAvatar ? `/api/v1/reviews/${r.id}/author-avatar` : null} className="sm" />
              <div>
                <strong className="stars" aria-label={`${r.rating} من 5`}>{"★".repeat(r.rating)}{"☆".repeat(5 - r.rating)}</strong>
                <p className="meta">{r.authorDisplayName} • {formatWhen(r.createdAtUtc)}</p>
              </div>
            </div>
            {r.comment && <p>{r.comment}</p>}
            {r.teacherReply && <p className="hint">رد المدرس: {r.teacherReply}</p>}
          </li>
        ))}
      </ul>
          </section>
        </div>
      )}
    </Page>
  );
}

