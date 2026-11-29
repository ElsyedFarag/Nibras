import { useMemo, useState } from "react";
import { Link, useNavigate } from "react-router-dom";
import { get, post, qs } from "../api";
import { formatMoney, formatWhen, modeAr, newKey } from "../labels";
import type { Address, Package, PackageBooking, Slot } from "../types";
import { Empty, ErrorNote, Loading, useLoad, errorMessage } from "../ui";
import { useFeedback } from "../feedback";

/** شراء باقة: اختر عدد الحصص بالضبط، وتُنشأ كلها دفعة واحدة بسعر مخفّض (كلها أو لا شيء). */
export function PackageBuy({ teacherId, beneficiaryId }: { teacherId: string; beneficiaryId: string }) {
  const nav = useNavigate();
  const fb = useFeedback();
  const list = useLoad(() => get<Package[]>(`/teachers/${teacherId}/packages`).catch(() => [] as Package[]), [teacherId]);
  const [pickedId, setPickedId] = useState("");
  const [chosen, setChosen] = useState<string[]>([]);
  const [addressId, setAddressId] = useState("");
  const [ack, setAck] = useState(false);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<unknown>(null);
  const [key, setKey] = useState(newKey); // مفتاح لكل محاولة: الفاشلة تُلغى كاملة فلا يُعاد استخدام مفتاحها

  const pkg = list.data?.find(p => p.id === pickedId);
  const needsAddress = pkg?.mode === "Home";
  const addresses = useLoad(() => (needsAddress ? get<Address[]>("/me/addresses") : Promise.resolve([] as Address[])), [needsAddress]);
  const address = addresses.data?.find(a => a.id === addressId);
  const slots = useLoad(
    () => (!pkg || (needsAddress && !address) ? Promise.resolve([] as Slot[])
      : get<Slot[]>(`/teachers/${teacherId}/availability${qs({ mode: pkg.mode, districtId: needsAddress ? address?.districtId : undefined })}`)),
    [teacherId, pkg?.id, address?.districtId]
  );
  const options = useMemo(() => (slots.data ?? []).filter(s => s.durationMinutes === pkg?.durationMinutes), [slots.data, pkg]);

  if (!list.data || list.data.length === 0) return null;

  const pick = (id: string) => { setPickedId(id === pickedId ? "" : id); setChosen([]); setError(null); };
  const toggle = (id: string) => {
    if (!pkg) return;
    setChosen(c => c.includes(id) ? c.filter(x => x !== id) : c.length < pkg.sessions ? [...c, id] : c);
  };
  const ready = !!pkg && chosen.length === pkg.sessions && (!needsAddress || (ack && !!addressId));

  async function buy() {
    if (!pkg || !ready) return;
    setBusy(true); setError(null);
    try {
      const r = await post<PackageBooking>("/bookings/package", {
        packageId: pkg.id, slotIds: chosen, addressId: needsAddress ? addressId : null,
        beneficiaryId: beneficiaryId || null, guardianAcknowledged: ack
      }, { idempotencyKey: key });
      fb.success(`حُجزت ${r.bookings.length} حصص بخصم ${pkg.discountPercent}%. بانتظار قبول المدرس ثم تدفع كل حصة.`, { title: "تم حجز الباقة" });
      nav("/bookings", { state: { highlight: r.bookings[0]?.id } });
    } catch (e) { setError(e); fb.error(errorMessage(e)); setKey(newKey()); } finally { setBusy(false); }
  }

  return (
    <section className="package-box" aria-label="باقات التوفير">
      <h3>باقات التوفير</h3>
      <ul className="pkg-list">
        {list.data.map(p => (
          <li key={p.id} className={`pkg ${p.id === pickedId ? "on" : ""}`}>
            <button type="button" aria-pressed={p.id === pickedId} onClick={() => pick(p.id)}>
              <strong>{p.sessions} حصص</strong> <span className="badge">وفّر {p.discountPercent}%</span>
              <small className="meta">{p.subjectNameAr} — {p.stageNameAr} • {modeAr[p.mode]} • {p.durationMinutes} د</small>
              <span className="pkg-price">{formatMoney(p.total, p.currency)} <s>{formatMoney(p.listTotal, p.currency)}</s></span>
            </button>
          </li>
        ))}
      </ul>

      {pkg && (
        <div className="form">
          <p className="hint">اختر {pkg.sessions} فترات بالضبط ({chosen.length}/{pkg.sessions}). تصل الحصص إلى المدرس كطلبات، وتدفع كل حصة بعد قبولها، والإلغاء والاسترداد كالحجز العادي.</p>
          {needsAddress && (
            <label>عنوان الحصص
              <select value={addressId} onChange={e => { setAddressId(e.target.value); setChosen([]); }}>
                <option value="">اختر عنوانًا</option>
                {addresses.data?.map(a => <option key={a.id} value={a.id}>{a.label ?? a.districtNameAr} — {a.cityNameAr}</option>)}
              </select>
              {addresses.data?.length === 0 && <small className="hint">أضف عنوانًا من صفحة <Link to="/addresses">العناوين</Link> أولًا.</small>}
            </label>
          )}
          <fieldset className="slots">
            <legend>الأوقات (بالتوقيت المحلي)</legend>
            {slots.loading && <Loading />}
            <ErrorNote error={slots.error} />
            {!slots.loading && options.length === 0 && <Empty>{needsAddress && !address ? "اختر عنوانًا لعرض الأوقات." : "لا أوقات متاحة حاليًا."}</Empty>}
            {options.map(s => (
              <label key={s.slotId} className={`slot ${chosen.includes(s.slotId) ? "on" : ""}`}>
                <input type="checkbox" checked={chosen.includes(s.slotId)} onChange={() => toggle(s.slotId)}
                  disabled={!chosen.includes(s.slotId) && chosen.length >= pkg.sessions} />
                {formatWhen(s.startUtc)}
              </label>
            ))}
          </fieldset>
          {needsAddress && (
            <label className="check">
              <input type="checkbox" checked={ack} onChange={e => setAck(e.target.checked)} />
              أقرّ بأن الحصص المنزلية تتطلب وجود ولي أمر أو شخص بالغ في المنزل
            </label>
          )}
          <ErrorNote error={error} />
          <button className="primary" disabled={busy || !ready} onClick={buy}>
            {busy ? "جارٍ الحجز…" : `احجز الباقة — ${formatMoney(pkg.total, pkg.currency)}`}
          </button>
        </div>
      )}
    </section>
  );
}
