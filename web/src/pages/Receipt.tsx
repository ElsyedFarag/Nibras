import { Link, useParams } from "react-router-dom";
import { get } from "../api";
import { formatMoney, formatWhen, modeAr } from "../labels";
import type { Receipt } from "../types";
import { ErrorNote, Page, useLoad, Busy } from "../ui";

const statusAr: Record<string, string> = {
  Succeeded: "مدفوع", PartiallyRefunded: "مدفوع (استرداد جزئي)", Refunded: "مُسترد بالكامل"
};

/** إيصال دفع قابل للطباعة أو الحفظ PDF. ليس فاتورة ضريبية (التنبيه ظاهر في الإيصال). */
export function ReceiptPage() {
  const { id = "" } = useParams();
  const r = useLoad(() => get<Receipt>(`/bookings/${id}/receipt`), [id]);
  const d = r.data;
  return (
    <Page title="إيصال الدفع">
      <ErrorNote error={r.error} /><Busy load={r} />
      {d && (
        <>
          <article className="receipt card" aria-label="إيصال الدفع">
            <header>
              <div><strong className="receipt-brand">نبراس</strong><p className="meta">منصة الدروس الخصوصية</p></div>
              <div className="receipt-no"><small>رقم الإيصال</small><strong dir="ltr">{d.receiptNumber}</strong><small>{formatWhen(d.issuedAtUtc)}</small></div>
            </header>
            <dl className="receipt-rows">
              <dt>الدافع</dt><dd>{d.payerName}</dd>
              <dt>المدرس</dt><dd>{d.teacherName}</dd>
              <dt>المادة</dt><dd>{d.subjectNameAr}</dd>
              <dt>نوع الحصة</dt><dd>{modeAr[d.mode]}</dd>
              <dt>موعد الحصة</dt><dd>{formatWhen(d.lessonStartUtc)}</dd>
              <dt>حالة الدفع</dt><dd>{statusAr[d.paymentStatus] ?? d.paymentStatus}</dd>
            </dl>
            <table className="receipt-total">
              <tbody>
                <tr><th>المبلغ المدفوع</th><td>{formatMoney(d.amount, d.currency)}</td></tr>
                {d.refundedAmount > 0 && <tr><th>المبلغ المُسترد</th><td>− {formatMoney(d.refundedAmount, d.currency)}</td></tr>}
                <tr className="net"><th>الصافي</th><td>{formatMoney(d.netAmount, d.currency)}</td></tr>
              </tbody>
            </table>
            <p className="receipt-note">{d.notice}</p>
          </article>
          <p className="actions no-print">
            <button className="primary" onClick={() => window.print()}>طباعة / حفظ PDF</button>
            <Link to="/bookings">العودة إلى حجوزاتي</Link>
          </p>
        </>
      )}
    </Page>
  );
}
