import { useState, type FormEvent } from "react";
import { get, put } from "../api";
import type { City } from "../types";
import { Busy, Empty, ErrorNote, Page, useLoad } from "../ui";
import { useFeedback } from "../feedback";

interface Field { key: string; label: string; number?: boolean; ltr?: boolean; optional?: boolean }
interface Kind { id: string; title: string; list: string; save: string; needsCity?: boolean; fields: Field[]; noun: string }
type Row = { id: number; isActive: boolean } & Record<string, unknown>;

const nameFields: Field[] = [
  { key: "nameAr", label: "الاسم بالعربية" },
  { key: "nameEn", label: "الاسم بالإنجليزية", ltr: true }
];

const KINDS: Kind[] = [
  { id: "subjects", title: "المواد", noun: "مادة", list: "/admin/catalog/subjects", save: "/admin/catalog/subjects", fields: [...nameFields, { key: "category", label: "التصنيف (مثل: مواد دراسية، لغات)" }] },
  { id: "stages", title: "المراحل", noun: "مرحلة", list: "/admin/catalog/education-stages", save: "/admin/catalog/education-stages", fields: [...nameFields, { key: "track", label: "المسار (اختياري)", optional: true }, { key: "sortOrder", label: "الترتيب", number: true }] },
  { id: "cities", title: "المدن", noun: "مدينة", list: "/admin/catalog/cities", save: "/admin/catalog/cities", fields: nameFields },
  { id: "districts", title: "الأحياء", noun: "حي", list: "/admin/catalog/districts", save: "/admin/catalog/districts", needsCity: true, fields: nameFields }
];

const toDraft = (fields: Field[], row?: Row) => Object.fromEntries(fields.map(f => [f.key, row ? String(row[f.key] ?? "") : f.number ? "0" : ""]));

function payload(kind: Kind, draft: Record<string, string>, base: { id: number | null; isActive: boolean }, cityId: string) {
  const body: Record<string, unknown> = { id: base.id, isActive: base.isActive };
  for (const f of kind.fields) {
    const v = (draft[f.key] ?? "").trim();
    body[f.key] = f.number ? Number(v || 0) : f.optional && v === "" ? null : v;
  }
  if (kind.needsCity) body.cityId = Number(cityId);
  return body;
}

function KindEditor({ kind, cities }: { kind: Kind; cities: City[] }) {
  const fb = useFeedback();
  const [cityId, setCityId] = useState("");
  const blocked = kind.needsCity && !cityId;
  const list = useLoad(
    () => (blocked ? Promise.resolve([] as Row[]) : get<Row[]>(`${kind.list}${kind.needsCity ? `?cityId=${cityId}` : ""}`)),
    [kind.id, cityId]
  );
  const [draft, setDraft] = useState(() => toDraft(kind.fields));
  const [editing, setEditing] = useState<number | null>(null);
  const [editDraft, setEditDraft] = useState<Record<string, string>>({});
  const [error, setError] = useState<unknown>(null);

  async function save(body: Record<string, unknown>) {
    setError(null);
    try { await put(kind.save, body); fb.success("تم حفظ التغيير."); list.reload(); return true; } catch (err) { setError(err); return false; }
  }
  async function add(e: FormEvent) {
    e.preventDefault();
    if (await save(payload(kind, draft, { id: null, isActive: true }, cityId))) setDraft(toDraft(kind.fields));
  }
  async function saveEdit(row: Row) {
    if (await save(payload(kind, editDraft, { id: row.id, isActive: row.isActive }, cityId))) setEditing(null);
  }
  const toggle = (row: Row) =>
    save(payload(kind, toDraft(kind.fields, row), { id: row.id, isActive: !row.isActive }, cityId));

  const inputs = (d: Record<string, string>, set: (v: Record<string, string>) => void) =>
    kind.fields.map(f => (
      <label key={f.key}>{f.label}
        <input value={d[f.key] ?? ""} onChange={e => set({ ...d, [f.key]: e.target.value })}
          type={f.number ? "number" : "text"} dir={f.ltr ? "ltr" : undefined} required={!f.optional} />
      </label>
    ));

  return (
    <div className="catalog-tab">
      {kind.needsCity && (
        <div className="toolbar">
          <label>المدينة
            <select value={cityId} onChange={e => { setCityId(e.target.value); setEditing(null); }}>
              <option value="">اختر مدينة</option>{cities.map(c => <option key={c.id} value={c.id}>{c.nameAr}{c.isActive ? "" : " (معطّلة)"}</option>)}
            </select>
          </label>
        </div>
      )}
      <ErrorNote error={list.error ?? error} />
      <Busy load={list} />
      {blocked && <Empty>اختر مدينة لعرض أحيائها.</Empty>}
      {!blocked && list.data?.length === 0 && <Empty>لا توجد عناصر بعد. أضف أول {kind.noun} من النموذج أدناه.</Empty>}
      <ul className="cards catalog-list">
        {list.data?.map(row => (
          <li key={row.id} className={`card catalog-row ${row.isActive ? "" : "off"}`}>
            {editing === row.id ? (
              <form className="form cols" onSubmit={e => { e.preventDefault(); void saveEdit(row); }}>
                {inputs(editDraft, setEditDraft)}
                <div className="actions wide">
                  <button className="primary">حفظ</button>
                  <button type="button" className="link" onClick={() => setEditing(null)}>إلغاء</button>
                </div>
              </form>
            ) : (
              <>
                <div>
                  <h2>{String(row.nameAr)} <span className="hint" dir="ltr">{String(row.nameEn)}</span></h2>
                  <p className="meta">
                    {typeof row.category === "string" && row.category}
                    {typeof row.track === "string" && row.track && ` • ${row.track}`}
                    {typeof row.sortOrder === "number" && ` • ترتيب ${row.sortOrder}`}
                  </p>
                </div>
                <span className={`pill ${row.isActive ? "ok" : "off"}`}>{row.isActive ? "نشط" : "معطّل"}</span>
                <div className="actions">
                  <button className="link" onClick={() => { setEditing(row.id); setEditDraft(toDraft(kind.fields, row)); }}>تعديل</button>
                  <button className="link" onClick={() => toggle(row)}>{row.isActive ? "تعطيل" : "تفعيل"}</button>
                </div>
              </>
            )}
          </li>
        ))}
      </ul>
      {!blocked && (
        <form onSubmit={add} className="form cols card">
          <h2 className="wide">{kind.noun} جديدة</h2>
          {inputs(draft, setDraft)}
          <button className="primary">إضافة</button>
        </form>
      )}
    </div>
  );
}

/** إدارة الكتالوج: المواد والمراحل والمدن والأحياء. التعطيل يخفي العنصر من الاختيار دون حذف الحجوزات السابقة. */
export function AdminCatalog() {
  const cities = useLoad(() => get<City[]>("/admin/catalog/cities"), []);
  const [tab, setTab] = useState(KINDS[0].id);
  const kind = KINDS.find(k => k.id === tab) ?? KINDS[0];
  return (
    <Page title="الكتالوج" lead="إدارة المواد والمراحل الدراسية والمدن والأحياء. التعطيل يخفي العنصر دون حذف الحجوزات السابقة.">
      <div role="tablist" className="tabs" aria-label="أقسام الكتالوج">
        {KINDS.map(k => (
          <button key={k.id} role="tab" aria-selected={tab === k.id} className={tab === k.id ? "on" : ""} onClick={() => setTab(k.id)}>{k.title}</button>
        ))}
      </div>
      <KindEditor key={kind.id} kind={kind} cities={cities.data ?? []} />
    </Page>
  );
}
