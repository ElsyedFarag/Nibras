import { useState, type FormEvent } from "react";
import { del, get, post } from "../api";
import type { Address, City, District } from "../types";
import { Busy, Empty, ErrorNote, Page, useLoad, errorMessage } from "../ui";
import { useFeedback } from "../feedback";

export function Addresses() {
  const fb = useFeedback();
  const list = useLoad(() => get<Address[]>("/me/addresses"), []);
  const cities = useLoad(() => get<City[]>("/cities"), []);
  const [cityId, setCityId] = useState("");
  const districts = useLoad(() => (cityId ? get<District[]>(`/cities/${cityId}/districts`) : Promise.resolve([])), [cityId]);
  const [districtId, setDistrictId] = useState("");
  const [label, setLabel] = useState("");
  const [details, setDetails] = useState("");
  const [error, setError] = useState<unknown>(null);

  async function add(e: FormEvent) {
    e.preventDefault(); setError(null);
    try {
      await post("/me/addresses", { districtId: Number(districtId), label: label || null, details: details || null, isDefault: !list.data?.length });
      fb.success("أُضيف العنوان.");
      setLabel(""); setDetails(""); list.reload();
    } catch (err) { setError(err); }
  }

  async function removeAddress(id: string, name: string) {
    if (!(await fb.confirm({ title: `حذف العنوان «${name}»؟`, message: "لن يمكنك استخدامه في حجز جديد. الحجوزات القائمة لا تتأثر.", confirmText: "حذف", tone: "danger" }))) return;
    try { await del(`/me/addresses/${id}`); fb.success("حُذف العنوان."); list.reload(); } catch (err) { setError(err); fb.error(errorMessage(err)); }
  }

  return (
    <Page title="العناوين" lead="عناوينك للدروس المنزلية. لا يراها المدرس إلا بعد تأكيد الحجز.">
      <ErrorNote error={list.error ?? error} />
      <Busy load={list} />
      {list.data?.length === 0 && <Empty>لا توجد عناوين محفوظة.</Empty>}
      <ul className="cards">
        {list.data?.map(a => (
          <li key={a.id} className="card">
            <h2>{a.label ?? a.districtNameAr}{a.isDefault && <span className="badge">الافتراضي</span>}</h2>
            <p className="meta">{a.cityNameAr} — {a.districtNameAr}</p>
            <div className="actions"><button className="link" onClick={() => removeAddress(a.id, a.label ?? a.districtNameAr)}>حذف</button></div>
          </li>
        ))}
      </ul>
      <form onSubmit={add} className="form cols card">
        <h2 className="wide">إضافة عنوان</h2>
        <label>المدينة
          <select value={cityId} onChange={e => { setCityId(e.target.value); setDistrictId(""); }} required>
            <option value="">اختر</option>{cities.data?.map(c => <option key={c.id} value={c.id}>{c.nameAr}</option>)}
          </select>
        </label>
        <label>الحي
          <select value={districtId} onChange={e => setDistrictId(e.target.value)} required disabled={!cityId}>
            <option value="">اختر</option>{districts.data?.map(d => <option key={d.id} value={d.id}>{d.nameAr}</option>)}
          </select>
        </label>
        <label>اسم للعنوان (اختياري)<input value={label} onChange={e => setLabel(e.target.value)} /></label>
        <label>تفاصيل (اختياري)<input value={details} onChange={e => setDetails(e.target.value)} /></label>
        <ErrorNote error={error} />
        <button className="primary">حفظ العنوان</button>
      </form>
    </Page>
  );
}
