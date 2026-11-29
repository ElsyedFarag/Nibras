import { useState } from "react";
import { download, get, post, put } from "../api";
import { formatMoney, formatWhen, modeAr, reasonAr, reconStatusAr } from "../labels";
import type { BankReview, CommissionRule, Coupon, FinancialReport, Paged, Payout, ReconciliationRun, RefundItem } from "../types";
import { Busy, Empty, ErrorNote, Page, StatusPill, statusTone, useLoad } from "../ui";
import { useFeedback } from "../feedback";
import { Pager, useListQuery } from "../pager";

const PAGE_SIZE = 15;

const refundStatusAr: Record<string, string> = {
  PendingApproval: "بانتظار الاعتماد", Approved: "معتمد", Processing: "قيد التنفيذ", Succeeded: "نُفِّذ", Failed: "فشل", Rejected: "مرفوض"
};
const refundKindAr: Record<string, string> = {
  Policy: "إلغاء", LatePayment: "دفع متأخر", Manual: "يدوي", ExternalDetected: "مكتشف خارجيًا", DuplicatePayment: "دفع مكرر", Dispute: "نزاع"
};
const payoutStatusAr: Record<string, string> = { Pending: "معلقة", Processing: "قيد التحويل", Paid: "مدفوعة", Failed: "فشلت", OnHold: "موقوفة" };

function Refunds() {
  const fb = useFeedback();
  const [status, setStatus] = useState("PendingApproval");
  const [page, setPage] = useState(1);
  const list = useLoad(() => get<Paged<RefundItem>>(`/admin/refunds?status=${status}&pageSize=${PAGE_SIZE}&page=${page}`), [status, page]);
  const [error, setError] = useState<unknown>(null);
  const [reasons, setReasons] = useState<Record<string, string>>({});

  async function act(id: string, path: "approve" | "reject") {
    setError(null);
    const item = list.data?.items.find(x => x.id === id);
    if (path === "approve" && !(await fb.confirm({ title: "اعتماد الاسترداد؟", message: item ? `سيُصرف ${formatMoney(item.amount, item.currency)} للطالب عبر مزود الدفع، ولا يمكن التراجع بعد التنفيذ.` : "سيُصرف المبلغ للطالب ولا يمكن التراجع بعد التنفيذ.", confirmText: "اعتماد وتنفيذ" }))) return;
    if (path === "reject" && !(await fb.confirm({ title: "رفض طلب الاسترداد؟", message: "سيُغلق الطلب ولن يُصرف أي مبلغ للطالب.", confirmText: "رفض الطلب", tone: "danger" }))) return;
    try {
      await post(`/admin/refunds/${id}/${path}`, path === "reject" ? { reason: (reasons[id] ?? "").trim() || null } : undefined);
      fb.success(path === "approve" ? "اعتُمد الاسترداد وسيُنفَّذ لدى مزود الدفع." : "رُفض طلب الاسترداد.");
      list.reload();
    }
    catch (e) { setError(e); }
  }
  return (
    <div>
      <label>الحالة
        <select value={status} onChange={e => { setStatus(e.target.value); setPage(1); }}>
          {Object.entries(refundStatusAr).map(([k, v]) => <option key={k} value={k}>{v}</option>)}
        </select>
      </label>
      <ErrorNote error={list.error ?? error} />
      <Busy load={list} />
      {list.data && list.data.items.length === 0 && <Empty>لا استردادات في هذه الحالة.</Empty>}
      {list.data?.items.map(r => (
        <div className="card" key={r.id}>
          <strong>{formatMoney(r.amount, r.currency)}</strong> — {refundKindAr[r.kind] ?? r.kind}
          <span className="meta"> • <StatusPill tone={statusTone(r.status)}>{refundStatusAr[r.status] ?? r.status}</StatusPill> • {formatWhen(r.createdAtUtc)}</span>
          {reasonAr(r.reason) && <p className="hint">{reasonAr(r.reason)}</p>}
          {r.status === "PendingApproval" && (
            <>
              <label>سبب الرفض (اختياري)<input value={reasons[r.id] ?? ""} onChange={e => setReasons(s => ({ ...s, [r.id]: e.target.value }))} /></label>
              <div className="actions">
                <button className="primary" onClick={() => act(r.id, "approve")}>اعتماد</button>
                <button className="danger" onClick={() => act(r.id, "reject")}>رفض</button>
              </div>
              <p className="hint">قد يتطلب المبلغ الكبير معتمدًا ثانيًا مختلفًا عمّن طلب الاسترداد.</p>
            </>
          )}
        </div>
      ))}
      <Pager data={list.data} page={page} pageSize={PAGE_SIZE} onPage={setPage} />
    </div>
  );
}

const bankStatusAr: Record<string, string> = { Pending: "بانتظار التوثيق", Verified: "موثّقة", Rejected: "مرفوضة" };

/** توثيق الحسابات البنكية: قبل أول تحويل تتحقق المالية أن الحساب باسم صاحبه المعتمد الهوية. */
function BankAccounts() {
  const fb = useFeedback();
  const [status, setStatus] = useState("Pending");
  const list = useLoad(() => get<BankReview[]>(`/admin/bank-accounts?status=${status}`), [status]);
  const [error, setError] = useState<unknown>(null);
  const [iban, setIban] = useState<Record<string, string>>({});
  const [notes, setNotes] = useState<Record<string, string>>({});

  async function showIban(id: string) {
    setError(null);
    try { const d = await get<{ iban: string }>(`/admin/bank-accounts/${id}/details`); setIban(s => ({ ...s, [id]: d.iban })); }
    catch (e) { setError(e); }
  }
  async function verify(r: BankReview) {
    setError(null);
    if (!(await fb.confirm({ title: "توثيق الحساب البنكي؟", message: "تأكد أن الـIBAN مطابق للمستند البنكي وأن الحساب باسم المدرس. بعد التوثيق تُصرف الأرباح إلى هذا الحساب.", confirmText: "توثيق" }))) return;
    try { await post(`/admin/bank-accounts/${r.teacherId}/verify`, { note: notes[r.teacherId]?.trim() || null }); fb.success("تم توثيق الحساب."); list.reload(); }
    catch (e) { setError(e); }
  }
  async function reject(r: BankReview) {
    setError(null);
    try { await post(`/admin/bank-accounts/${r.teacherId}/reject`, { note: notes[r.teacherId]?.trim() || null }); fb.success("رُفض الحساب وأُبلغ المدرس."); list.reload(); }
    catch (e) { setError(e); }
  }
  return (
    <div>
      <p className="hint">لا تُصرف أرباح إلى حساب غير موثّق. أي تغيير يجريه المدرس في الـIBAN أو الاسم يعيد الحساب إلى الانتظار.</p>
      <label>الحالة
        <select value={status} onChange={e => setStatus(e.target.value)}>
          {Object.entries(bankStatusAr).map(([k, v]) => <option key={k} value={k}>{v}</option>)}
        </select>
      </label>
      <ErrorNote error={list.error ?? error} />
      <Busy load={list} />
      {list.data && list.data.length === 0 && <Empty>لا حسابات في هذه الحالة.</Empty>}
      {list.data?.map(r => (
        <div className="card" key={r.teacherId}>
          <strong>{r.teacherName || r.legalName}</strong>
          <span className="meta"> • {bankStatusAr[r.status] ?? r.status} • آخر تعديل {formatWhen(r.updatedAtUtc)}</span>
          <p>الاسم القانوني: {r.legalName || "—"}</p>
          <p>صاحب الحساب: {r.holderName} <StatusPill tone={r.nameMatches ? "ok" : "warn"}>{r.nameMatches ? "الاسم مطابق" : "الاسم غير مطابق"}</StatusPill></p>
          <p className="meta">
            <StatusPill tone={r.teacherApproved ? "ok" : "bad"}>{r.teacherApproved ? "المدرس معتمد" : "المدرس غير معتمد"}</StatusPill>{" "}
            <StatusPill tone={r.identityApproved ? "ok" : "bad"}>{r.identityApproved ? "الهوية معتمدة" : "الهوية غير معتمدة"}</StatusPill>
          </p>
          <p dir="ltr" className="meta">{iban[r.teacherId] ?? `SA•• •••• •••• •••• ${r.ibanLast4}`}</p>
          {r.reviewNote && <p className="hint">ملاحظة: {r.reviewNote}</p>}
          {r.status !== "Verified" && (
            <>
              <label>{r.nameMatches ? "ملاحظة (اختياري، وإلزامية عند الرفض)" : "سبب القبول رغم عدم تطابق الاسم، أو سبب الرفض"}
                <input value={notes[r.teacherId] ?? ""} onChange={e => setNotes(s => ({ ...s, [r.teacherId]: e.target.value }))} maxLength={300} />
              </label>
              <div className="actions">
                {!iban[r.teacherId] && <button onClick={() => showIban(r.teacherId)}>عرض الـIBAN كاملًا</button>}
                <button className="primary" disabled={!r.teacherApproved || !r.identityApproved} onClick={() => verify(r)}>توثيق</button>
                {r.status === "Pending" && <button className="danger" onClick={() => reject(r)}>رفض</button>}
              </div>
            </>
          )}
        </div>
      ))}
    </div>
  );
}

function Payouts() {
  const fb = useFeedback();
  const [pStatus, setPStatus] = useState("");
  const [page, setPage] = useState(1);
  const list = useLoad(() => get<Paged<Payout>>(`/admin/payouts?pageSize=${PAGE_SIZE}&page=${page}${pStatus ? `&status=${pStatus}` : ""}`), [page, pStatus]);
  const [error, setError] = useState<unknown>(null);
  const [refs, setRefs] = useState<Record<string, string>>({});
  const [msg, setMsg] = useState("");
  const [bank, setBank] = useState<Record<string, { holderName: string; iban: string }>>({});

  async function showBank(id: string) {
    setError(null);
    try { const b = await get<{ holderName: string; iban: string }>(`/admin/payouts/${id}/bank-details`); setBank(s => ({ ...s, [id]: b })); }
    catch (e) { setError(e); }
  }
  async function exportPending() {
    setError(null);
    try { await download("/admin/payouts/export?status=Pending", "nibras-payouts.csv"); }
    catch (e) { setError(e); }
  }

  async function transition(id: string, action: string, extra?: { providerReference?: string; reason?: string }) {
    setError(null);
    const warn: Record<string, string> = {
      Paid: "سيُسجَّل هذا المستحق «مدفوعًا» بمرجع التحويل المدخل. تأكد أن التحويل نُفّذ فعلًا.",
      Failed: "سيُسجَّل فشل التحويل ويمكن إعادة المحاولة لاحقًا.",
      Hold: "سيُوقَف هذا المستحق حتى يُرفع الإيقاف."
    };
    if (warn[action] && !(await fb.confirm({ title: "تأكيد الإجراء", message: warn[action], confirmText: "متابعة", tone: action === "Paid" ? undefined : "danger" }))) return;
    try { await post(`/admin/payouts/${id}/transition`, { action, providerReference: null, reason: null, ...extra }); fb.success("تم تحديث حالة المستحق."); list.reload(); }
    catch (e) { setError(e); }
  }
  async function generate() {
    setError(null); setMsg("");
    try { await post("/admin/payouts/generate", {}); fb.success("تم توليد سجلات المستحقات المتاحة."); list.reload(); }
    catch (e) { setError(e); }
  }
  return (
    <div>
      <div className="actions">
        <button className="primary" onClick={generate}>توليد مستحقات المدرسين</button>
        <button onClick={exportPending}>تصدير المعلّقة CSV للبنك</button>
      </div>
      <p className="hint">التوليد ينشئ سجلات داخلية فقط ولا يحوّل مالًا؛ التحويل الفعلي يتم خارج المنصة ثم تُسجَّل «مدفوعة» بمرجع التحويل.</p>
      {msg && <p role="status" className="hint">{msg}</p>}
      <label>الحالة
        <select value={pStatus} onChange={e => { setPStatus(e.target.value); setPage(1); }}>
          <option value="">الكل</option>
          {Object.entries(payoutStatusAr).map(([k, v]) => <option key={k} value={k}>{v}</option>)}
        </select>
      </label>
      <ErrorNote error={list.error ?? error} />
      <Busy load={list} />
      {list.data && list.data.items.length === 0 && <Empty>لا مستحقات.</Empty>}
      {list.data?.items.map(p => (
        <div className="card" key={p.id}>
          <strong>{formatMoney(p.amount, p.currency)}</strong> — {p.itemCount} حصة
          <span className="meta"> • <StatusPill tone={statusTone(p.status)}>{payoutStatusAr[p.status] ?? p.status}</StatusPill> • {formatWhen(p.requestedAtUtc)}</span>
          {p.providerReference && <p className="hint">مرجع التحويل: <span dir="ltr">{p.providerReference}</span></p>}
          {reasonAr(p.failureReason) && <p className="hint">{reasonAr(p.failureReason)}</p>}
          {bank[p.id] && (
            <p className="hint">الحساب: {bank[p.id].holderName} — <span dir="ltr">{bank[p.id].iban}</span></p>
          )}
          <div className="actions">
            {(p.status === "Pending" || p.status === "Processing") && !bank[p.id] && <button onClick={() => showBank(p.id)}>بيانات التحويل</button>}
            {p.status === "Pending" && <button onClick={() => transition(p.id, "Processing")}>بدء التحويل</button>}
            {p.status === "Processing" && (
              <>
                <input aria-label="مرجع التحويل" placeholder="مرجع تأكيد التحويل" dir="ltr" value={refs[p.id] ?? ""} onChange={e => setRefs(s => ({ ...s, [p.id]: e.target.value }))} />
                <button className="primary" disabled={!(refs[p.id] ?? "").trim()} onClick={() => transition(p.id, "Paid", { providerReference: refs[p.id].trim() })}>تأكيد الدفع</button>
                <button onClick={() => transition(p.id, "Failed", { reason: "فشل التحويل" })}>فشل</button>
              </>
            )}
            {p.status === "Failed" && <button onClick={() => transition(p.id, "Retry")}>إعادة المحاولة</button>}
            {p.status === "Pending" && <button onClick={() => transition(p.id, "Hold", { reason: "إيقاف إداري" })}>إيقاف</button>}
            {p.status === "OnHold" && <button onClick={() => transition(p.id, "Release")}>رفع الإيقاف</button>}
          </div>
        </div>
      ))}
      <Pager data={list.data} page={page} pageSize={PAGE_SIZE} onPage={setPage} />
    </div>
  );
}

function Commission() {
  const fb = useFeedback();
  const list = useLoad(() => get<CommissionRule[]>("/admin/commission-rules"), []);
  const [f, setF] = useState({ pct: "15", appliesTo: "", from: new Date().toISOString().slice(0, 10) });
  const [error, setError] = useState<unknown>(null);
  async function create() {
    setError(null);
    try {
      await post("/admin/commission-rules", {
        rate: Number(f.pct) / 100, appliesTo: f.appliesTo || null,
        effectiveFromUtc: new Date(f.from + "T00:00:00Z").toISOString(), effectiveToUtc: null, isActive: true
      });
      fb.success("أُضيفت قاعدة العمولة.");
      list.reload();
    } catch (e) { setError(e); }
  }
  async function toggle(r: CommissionRule) {
    setError(null);
    try {
      await put(`/admin/commission-rules/${r.id}`, {
        rate: r.rate, appliesTo: r.appliesTo, effectiveFromUtc: r.effectiveFromUtc, effectiveToUtc: r.effectiveToUtc, isActive: !r.isActive
      });
      fb.success(r.isActive ? "عُطّلت قاعدة العمولة." : "فُعّلت قاعدة العمولة.");
      list.reload();
    } catch (e) { setError(e); }
  }
  return (
    <div>
      <ErrorNote error={list.error ?? error} />
      <Busy load={list} />
      {list.data && list.data.length === 0 && <Empty>لا قواعد عمولة.</Empty>}
      {list.data?.map(r => (
        <div className="card" key={r.id}>
          <strong>{(r.rate * 100).toFixed(1)}%</strong> — {r.appliesTo ? modeAr[r.appliesTo] : "كل الأنماط"}
          <span className="meta"> • من {formatWhen(r.effectiveFromUtc)}{r.effectiveToUtc ? ` إلى ${formatWhen(r.effectiveToUtc)}` : ""} • {r.isActive ? "فعّالة" : "متوقفة"}</span>
          <div className="actions"><button onClick={() => toggle(r)}>{r.isActive ? "إيقاف" : "تفعيل"}</button></div>
        </div>
      ))}
      <div className="form card">
        <h3>قاعدة جديدة</h3>
        <label>النسبة %<input type="number" min="0" max="100" step="0.5" value={f.pct} onChange={e => setF({ ...f, pct: e.target.value })} /></label>
        <label>تنطبق على
          <select value={f.appliesTo} onChange={e => setF({ ...f, appliesTo: e.target.value })}>
            <option value="">كل الأنماط</option><option value="Online">{modeAr.Online}</option><option value="Home">{modeAr.Home}</option>
          </select>
        </label>
        <label>تسري من<input type="date" value={f.from} onChange={e => setF({ ...f, from: e.target.value })} /></label>
        <button className="primary" disabled={!(Number(f.pct) >= 0 && Number(f.pct) <= 100)} onClick={create}>إضافة</button>
        <p className="hint">تؤثر القاعدة على الحجوزات التي تُنشأ بعد سريانها فقط؛ ما سُجِّل سابقًا لا يتغير.</p>
      </div>
    </div>
  );
}

function Coupons() {
  const fb = useFeedback();
  const list = useLoad(() => get<Coupon[]>("/admin/coupons"), []);
  const blank = { code: "", description: "", kind: "Percent" as "Percent" | "Fixed", value: "10", to: "", max: "", perUser: "1", firstOnly: false };
  const [f, setF] = useState(blank);
  const [error, setError] = useState<unknown>(null);
  const valueOk = Number(f.value) > 0 && (f.kind === "Fixed" || Number(f.value) <= 100);

  async function create() {
    setError(null);
    try {
      await post("/admin/coupons", ({
        code: f.code.trim(), description: f.description.trim() || null, kind: f.kind, value: Number(f.value),
        validFromUtc: new Date().toISOString(), validToUtc: f.to ? new Date(f.to + "T23:59:59Z").toISOString() : null,
        maxRedemptions: f.max ? Number(f.max) : null, perUserLimit: Number(f.perUser) || 1, firstBookingOnly: f.firstOnly, isActive: true
      }));
      fb.success("أُضيف الكوبون.");
      setF(blank);
      list.reload();
    } catch (e) { setError(e); }
  }
  async function toggle(c: Coupon) {
    setError(null);
    try {
      await put(`/admin/coupons/${c.id}`, ({
        code: c.code, description: c.description, kind: c.kind, value: c.value, validFromUtc: c.validFromUtc, validToUtc: c.validToUtc,
        maxRedemptions: c.maxRedemptions, perUserLimit: c.perUserLimit, firstBookingOnly: c.firstBookingOnly, isActive: !c.isActive
      }));
      fb.success(c.isActive ? "عُطّل الكوبون." : "فُعّل الكوبون.");
      list.reload();
    } catch (e) { setError(e); }
  }
  return (
    <div>
      <ErrorNote error={list.error ?? error} />
      <Busy load={list} />
      <p className="hint">الكوبون يُخصم من عمولة المنصة فقط: الطالب يدفع أقل ومستحق المدرس لا يتغيّر، ولا يتجاوز الخصم عمولة الحجز (مثلًا 15% من سعر الحصة). كوبون 50% على حصة بعمولة 15% يُطبَّق كـ15% فقط.</p>
      {list.data && list.data.length === 0 && <Empty>لا كوبونات.</Empty>}
      {list.data?.map(c => (
        <div className="card" key={c.id}>
          <strong dir="ltr">{c.code}</strong> — {c.kind === "Percent" ? `${c.value}%` : formatMoney(c.value)}
          {c.description && <span className="meta"> • {c.description}</span>}
          <p className="meta">
            استُخدم {c.used}{c.maxRedemptions ? ` من ${c.maxRedemptions}` : ""} مرة • إجمالي الخصم {formatMoney(c.totalDiscount)} • لكل مستخدم {c.perUserLimit}
            {c.firstBookingOnly ? " • للحجز الأول فقط" : ""}{c.validToUtc ? ` • ينتهي ${formatWhen(c.validToUtc)}` : ""} • {c.isActive ? "فعّال" : "متوقف"}
          </p>
          <div className="actions"><button onClick={() => toggle(c)}>{c.isActive ? "إيقاف" : "تفعيل"}</button></div>
        </div>
      ))}
      <div className="form card">
        <h3>كوبون جديد</h3>
        <label>الكود (إنجليزي)<input dir="ltr" maxLength={32} value={f.code} onChange={e => setF({ ...f, code: e.target.value })} /></label>
        <label>الوصف (اختياري)<input maxLength={200} value={f.description} onChange={e => setF({ ...f, description: e.target.value })} /></label>
        <label>النوع
          <select value={f.kind} onChange={e => setF({ ...f, kind: e.target.value as "Percent" | "Fixed" })}>
            <option value="Percent">نسبة مئوية</option><option value="Fixed">مبلغ ثابت (ريال)</option>
          </select>
        </label>
        <label>{f.kind === "Percent" ? "النسبة %" : "المبلغ (ريال)"}<input type="number" min="0" step="0.5" value={f.value} onChange={e => setF({ ...f, value: e.target.value })} /></label>
        <label>ينتهي في (اختياري)<input type="date" value={f.to} onChange={e => setF({ ...f, to: e.target.value })} /></label>
        <label>أقصى عدد استخدامات (اختياري)<input type="number" min="1" value={f.max} onChange={e => setF({ ...f, max: e.target.value })} /></label>
        <label>الحد لكل مستخدم<input type="number" min="1" max="100" value={f.perUser} onChange={e => setF({ ...f, perUser: e.target.value })} /></label>
        <label className="check"><input type="checkbox" checked={f.firstOnly} onChange={e => setF({ ...f, firstOnly: e.target.checked })} />للحجز الأول للطالب فقط</label>
        <button className="primary" disabled={f.code.trim().length < 3 || !valueOk} onClick={create}>إضافة الكوبون</button>
      </div>
    </div>
  );
}

const riyadhDay = (d: string, addDays = 0) => new Date(new Date(`${d}T00:00:00+03:00`).getTime() + addDays * 86_400_000).toISOString();
const dayAr = new Intl.DateTimeFormat("ar", { dateStyle: "medium", timeZone: "Asia/Riyadh" });
const Money = ({ n }: { n: number }) => <bdi dir="ltr">{formatMoney(n)}</bdi>; // يمنع انقلاب الأرقام و«ر.س» داخل النص العربي

function Reports() {
  const [from, setFrom] = useState("");
  const [to, setTo] = useState("");
  const rangeOk = !from || !to || from <= to;
  const path = `/admin/financial-report${from || to ? `?${new URLSearchParams({ ...(from && { from: riyadhDay(from) }), ...(to && { to: riyadhDay(to, 1) }) })}` : ""}`;
  const rep = useLoad(() => (rangeOk ? get<FinancialReport>(path) : Promise.resolve(null)), [path, rangeOk]);
  const runs = useLoad(() => get<Paged<ReconciliationRun>>("/admin/reconciliation?pageSize=10"), []);
  const [error, setError] = useState<unknown>(null);
  const [day, setDay] = useState(new Date().toISOString().slice(0, 10));
  const range = new URLSearchParams({ ...(from && { from }), ...(to && { to }) }).toString();
  const withRange = (p: string) => (range ? `${p}${p.includes("?") ? "&" : "?"}${range}` : p);
  const dl = async (p: string, name: string) => { setError(null); try { await download(withRange(p), name); } catch (e) { setError(e); } };
  const x = rep.data;
  const net = x ? x.paymentsTotal - x.refundsTotal : 0;
  return (
    <div className="reports">
      <ErrorNote error={rep.error ?? runs.error ?? error} />

      <div className="inline-filters">
        <label>من تاريخ<input type="date" value={from} max={to || undefined} onChange={e => setFrom(e.target.value)} /></label>
        <label>إلى تاريخ<input type="date" value={to} min={from || undefined} onChange={e => setTo(e.target.value)} /></label>
        {(from || to) && <button type="button" onClick={() => { setFrom(""); setTo(""); }}>آخر 30 يومًا</button>}
      </div>
      {!rangeOk && <p className="error" role="alert">نهاية الفترة يجب ألا تسبق بدايتها.</p>}

      <Busy load={rep} />
      {x && (
        <section aria-label="الملخص المالي">
          <p className="report-period">
            الفترة: <strong>{dayAr.format(new Date(x.fromUtc))}</strong> — <strong>{dayAr.format(new Date(new Date(x.toUtc).getTime() - 1))}</strong>
            {" "}<StatusPill tone={x.ledgerBalanced ? "ok" : "bad"}>{x.ledgerBalanced ? "دفتر الأستاذ متوازن" : "دفتر الأستاذ غير متوازن، راجع فورًا"}</StatusPill>
          </p>
          <ul className="report-kpis">
            <li className="card"><span>المدفوعات الناجحة</span><strong><Money n={x.paymentsTotal} /></strong><small>{x.paymentsSucceeded} عملية</small></li>
            <li className="card"><span>الاستردادات</span><strong><Money n={x.refundsTotal} /></strong><small>{x.refundsSucceeded} عملية</small></li>
            <li className="card"><span>صافي المدفوعات</span><strong><Money n={net} /></strong><small>المدفوعات − الاستردادات</small></li>
            <li className="card"><span>عمولة المنصة</span><strong><Money n={x.commissionRecognized} /></strong><small>معترف بها</small></li>
            <li className="card"><span>مستحق المدرسين</span><strong><Money n={x.teacherAmountRecognized} /></strong><small>معترف به</small></li>
          </ul>
        </section>
      )}

      <div className="card">
        <h3>تصدير CSV</h3>
        <p className="hint">{from || to ? "يُطبَّق نطاق التاريخ أعلاه." : "بلا نطاق: يُصدَّر الافتراضي (آخر 30 يومًا)."} الملفات بلا بيانات شخصية.</p>
        <div className="actions">
          <button onClick={() => dl("/admin/reports/export/bookings", "bookings.csv")}>الحجوزات</button>
          <button onClick={() => dl("/admin/reports/export/payments", "payments.csv")}>المدفوعات</button>
          <button onClick={() => dl("/admin/reports/commission?groupBy=Day&format=csv", "commission-day.csv")}>العمولة يوميًا</button>
        </div>
      </div>

      <div className="card">
        <h3>التسوية مع المزود</h3>
        <p className="hint">تقارن عمليات المزود في اليوم بسجلاتنا. تكشف الفروق ولا تُصلحها؛ راجع كل فرق يدويًا.</p>
        <div className="inline-filters">
          <label>اليوم<input type="date" value={day} onChange={e => setDay(e.target.value)} /></label>
          <button className="primary" onClick={async () => { setError(null); try { await post(`/admin/reconciliation/${day}`, {}); runs.reload(); } catch (e) { setError(e); } }}>تشغيل التسوية</button>
        </div>
        {runs.data && runs.data.items.length > 0 && (
          <div className="table-wrap">
            <table>
              <thead><tr><th>اليوم</th><th>المزود</th><th>مطابق</th><th>فروق</th><th>الحالة</th></tr></thead>
              <tbody>
                {runs.data.items.map(r => (
                  <tr key={r.id}><td>{r.runDate}</td><td>{r.provider}</td><td>{r.matchedCount}</td><td>{r.mismatchCount > 0 ? <strong>{r.mismatchCount}</strong> : 0}</td><td><StatusPill tone={statusTone(r.status)}>{reconStatusAr[r.status] ?? r.status}</StatusPill></td></tr>
                ))}
              </tbody>
            </table>
          </div>
        )}
      </div>
    </div>
  );
}

export function AdminFinance() {
  const q = useListQuery({ tab: "refunds" }, { tab: ["refunds", "payouts", "banks", "commission", "coupons", "reports"] });
  const tab = q.values.tab as "refunds" | "payouts" | "banks" | "commission" | "coupons" | "reports";
  const setTab = (t: typeof tab) => q.update({ tab: t });
  return (
    <Page title="المالية" lead="الاستردادات ومستحقات المدرسين والعمولات والتقارير.">
      <div className="tabs" role="tablist">
        <button role="tab" aria-selected={tab === "refunds"} onClick={() => setTab("refunds")}>الاستردادات</button>
        <button role="tab" aria-selected={tab === "payouts"} onClick={() => setTab("payouts")}>مستحقات المدرسين</button>
        <button role="tab" aria-selected={tab === "banks"} onClick={() => setTab("banks")}>الحسابات البنكية</button>
        <button role="tab" aria-selected={tab === "commission"} onClick={() => setTab("commission")}>العمولات</button>
        <button role="tab" aria-selected={tab === "coupons"} onClick={() => setTab("coupons")}>الكوبونات</button>
        <button role="tab" aria-selected={tab === "reports"} onClick={() => setTab("reports")}>التقارير</button>
      </div>
      {tab === "refunds" ? <Refunds /> : tab === "payouts" ? <Payouts /> : tab === "banks" ? <BankAccounts /> : tab === "commission" ? <Commission /> : tab === "coupons" ? <Coupons /> : <Reports />}
    </Page>
  );
}
