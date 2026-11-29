import { useEffect, useRef, useState } from "react";
import { useInRouterContext, useSearchParams } from "react-router-dom";
import type { Paged } from "./types";

/** مرشّحات القائمة ورقم الصفحة في عنوان الصفحة (?status=..&page=..): يعمل زر الرجوع وتُشارَك الصفحة كما هي.
 *  أي تغيير في مرشّح يعيد الترقيم إلى 1، ويُكتب العنوان بتحديث واحد حتى لا يضيع تغيير. */
export function useListQuery<K extends string>(defaults: Record<K, string>, allowed?: Partial<Record<K, string[]>>) {
  // داخل Router: العنوان هو المصدر. خارجه (اختبارات/صفحات معزولة): حالة محلية بالسلوك نفسه.
  // inRouter ثابتة طوال عمر المكوّن فلا يتغير ترتيب الـ hooks.
  const inRouter = useInRouterContext();
  // eslint-disable-next-line react-hooks/rules-of-hooks
  const [params, setParams] = inRouter ? useSearchParams() : useLocalParams();
  const values = {} as Record<K, string>;
  for (const k of Object.keys(defaults) as K[]) {
    const v = params.get(k) ?? defaults[k];
    values[k] = allowed?.[k] && !allowed[k]!.includes(v) ? defaults[k] : v;
  }
  const rawPage = parseInt(params.get("page") ?? "1", 10);
  const page = Number.isFinite(rawPage) && rawPage > 0 ? rawPage : 1;
  const update = (patch: Partial<Record<K, string>> & { page?: number }) => setParams(prev => {
    const n = new URLSearchParams(prev);
    for (const k of Object.keys(patch) as (K | "page")[]) {
      if (k === "page") continue;
      const v = patch[k] as string;
      if (v === defaults[k as K]) n.delete(k); else n.set(k, v);
    }
    const next = patch.page ?? 1;
    if (next <= 1) n.delete("page"); else n.set("page", String(next));
    return n;
  }, { replace: true });
  return { values, page, update };
}

type SetParams = (fn: (prev: URLSearchParams) => URLSearchParams, opts?: { replace?: boolean }) => void;
function useLocalParams(): [URLSearchParams, SetParams] {
  const [p, setP] = useState(() => new URLSearchParams());
  return [p, fn => setP(prev => fn(prev))];
}

export interface ChipOption { value: string; label: string }

/** أزرار تصفية سريعة (حالة واحدة نشطة). */
export function FilterChips({ label, value, options, onChange }: { label: string; value: string; options: ChipOption[]; onChange: (v: string) => void }) {
  return (
    <div className="chips" role="group" aria-label={label}>
      {options.map(o => (
        <button key={o.value} type="button" className={`chip${o.value === value ? " on" : ""}`} aria-pressed={o.value === value} onClick={() => onChange(o.value)}>
          {o.label}
        </button>
      ))}
    </div>
  );
}

/** ترقيم: السابق/التالي مع "عرض x–y من N". يصحّح نفسه إذا فرغت الصفحة بعد حذف/تغيير (يرجع لآخر صفحة موجودة). */
export function Pager<T>({ data, page, onPage, pageSize }: { data: Paged<T> | null | undefined; page: number; onPage: (p: number) => void; pageSize: number }) {
  const total = data?.totalCount ?? 0;
  const pages = Math.max(1, Math.ceil(total / pageSize));
  const rootRef = useRef<HTMLElement>(null);
  const first = useRef(true);

  useEffect(() => {
    if (data && page > pages) onPage(pages);
  }, [data, page, pages]); // eslint-disable-line react-hooks/exhaustive-deps

  // عند تغيير الصفحة يعود المستخدم إلى أول القائمة بدل أن يبقى في أسفلها
  useEffect(() => {
    if (first.current) { first.current = false; return; }
    const el = rootRef.current?.parentElement;
    if (el && typeof el.scrollIntoView === "function") el.scrollIntoView({ block: "start", behavior: "smooth" });
  }, [page]);

  if (!data || total <= pageSize) return total > 0 ? <p className="pager-count" ref={rootRef as never}>{total} نتيجة</p> : null;
  const from = (page - 1) * pageSize + 1;
  const to = Math.min(total, page * pageSize);
  return (
    <nav className="pager" aria-label="الصفحات" ref={rootRef}>
      <button type="button" disabled={page <= 1} onClick={() => onPage(page - 1)}>السابق</button>
      <span className="pager-info" aria-live="polite">صفحة {page} من {pages} <small>(عرض {from}–{to} من {total})</small></span>
      <button type="button" disabled={page >= pages} onClick={() => onPage(page + 1)}>التالي</button>
    </nav>
  );
}
