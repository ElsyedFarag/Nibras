import { useId, useRef, type ClipboardEvent, type KeyboardEvent } from "react";

const LENGTH = 6;

/** أرقام فقط: يحوّل الهندية والفارسية إلى لاتينية ويحذف كل ما سواها (حروف، رموز، مسافات). */
export function digitsOnly(s: string): string {
  return s
    .replace(/[٠-٩]/g, d => String(d.charCodeAt(0) - 0x0660))
    .replace(/[۰-۹]/g, d => String(d.charCodeAt(0) - 0x06f0))
    .replace(/\D/g, "");
}

interface Props {
  value: string;
  onChange: (v: string) => void;
  label: string;
  autoFocus?: boolean;
  disabled?: boolean;
}

/**
 * رمز تحقق من 6 خانات: أرقام فقط، انتقال تلقائي، Backspace يرجع للخلف، ولصق الرمز كاملًا يتوزع على الخانات،
 * ويدعم الملء التلقائي من الرسالة (one-time-code). القيمة نص أرقام بطول 0..6.
 */
export function OtpInput({ value, onChange, label, autoFocus, disabled }: Props) {
  const base = useId();
  const refs = useRef<(HTMLInputElement | null)[]>([]);
  const focus = (i: number) => {
    const el = refs.current[Math.max(0, Math.min(LENGTH - 1, i))];
    el?.focus();
    el?.select();
  };

  function change(i: number, raw: string) {
    let digits = digitsOnly(raw);
    const old = value[i];
    if (digits.length === 0) {
      // مسح الخانة (أو إدخال غير رقمي يُتجاهل): الخانة الفارغة تُزال والباقي يتقدم
      if (raw === "" && old !== undefined) onChange(value.slice(0, i) + value.slice(i + 1));
      return;
    }
    // الكتابة فوق خانة ممتلئة دون تحديد: نُسقط الرقم القديم ونبقي الجديد
    if (digits.length > 1 && old !== undefined) {
      const k = digits.indexOf(old);
      if (k >= 0) digits = digits.slice(0, k) + digits.slice(k + 1);
    }
    const chars = value.split("");
    chars.splice(i, old === undefined ? 0 : 1, ...digits.split(""));
    const next = chars.join("").slice(0, LENGTH);
    onChange(next);
    focus(Math.min(i + digits.length, LENGTH - 1));
  }

  function paste(i: number, e: ClipboardEvent<HTMLInputElement>) {
    const digits = digitsOnly(e.clipboardData.getData("text"));
    e.preventDefault();
    if (!digits) return;
    const next = (value.slice(0, i) + digits).slice(0, LENGTH);
    onChange(next);
    focus(Math.min(next.length, LENGTH - 1));
  }

  function keyDown(i: number, e: KeyboardEvent<HTMLInputElement>) {
    if (e.key === "Backspace" && value[i] === undefined && i > 0) {
      e.preventDefault();
      onChange(value.slice(0, i - 1) + value.slice(i));
      focus(i - 1);
    } else if (e.key === "ArrowLeft") { e.preventDefault(); focus(i - 1); }
    else if (e.key === "ArrowRight") { e.preventDefault(); focus(i + 1); }
    else if (e.key === "Home") { e.preventDefault(); focus(0); }
    else if (e.key === "End") { e.preventDefault(); focus(Math.min(value.length, LENGTH - 1)); }
  }

  return (
    <div className="otp-field">
      <label className="otp-label" htmlFor={`${base}-0`}>{label}</label>
      <div className="otp" dir="ltr" role="group">
        {Array.from({ length: LENGTH }, (_, i) => (
          <input
            key={i}
            id={`${base}-${i}`}
            ref={el => { refs.current[i] = el; }}
            className={`${value[i] ? "filled" : ""}${i === 2 ? " gap-after" : ""}`}
            value={value[i] ?? ""}
            inputMode="numeric"
            pattern="[0-9]*"
            autoComplete={i === 0 ? "one-time-code" : "off"}
            aria-label={i === 0 ? undefined : `الخانة ${i + 1} من ${LENGTH}`}
            autoFocus={autoFocus && i === 0}
            disabled={disabled}
            required
            onChange={e => change(i, e.target.value)}
            onKeyDown={e => keyDown(i, e)}
            onPaste={e => paste(i, e)}
            onFocus={e => e.target.select()}
          />
        ))}
      </div>
    </div>
  );
}

export const OTP_LENGTH = LENGTH;
