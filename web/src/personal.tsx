/** حقلا النوع وتاريخ الميلاد للبالغين (حساب المستخدم 18 سنة فأكثر). مشتركان بين «ملفي» و«حسابي». */
export const adultMaxDate = (now = new Date()) => {
  const d = new Date(now.getFullYear() - 18, now.getMonth(), now.getDate());
  const p = (n: number) => String(n).padStart(2, "0");
  return `${d.getFullYear()}-${p(d.getMonth() + 1)}-${p(d.getDate())}`;
};

export function GenderField({ value, onChange }: { value: string; onChange: (v: string) => void }) {
  return (
    <label>النوع
      <select value={value} onChange={e => onChange(e.target.value)}>
        {!value && <option value="">غير محدد</option>}
        <option value="Male">ذكر</option>
        <option value="Female">أنثى</option>
      </select>
    </label>
  );
}

export function BirthDateField({ value, onChange }: { value: string; onChange: (v: string) => void }) {
  return (
    <label>تاريخ الميلاد
      <input type="date" dir="ltr" value={value} onChange={e => onChange(e.target.value)} max={adultMaxDate()} min="1915-01-01" />
    </label>
  );
}

/** الحقول الاختيارية تُرسل فقط إن كانت مُدخلة: الفارغ يعني «بلا تغيير» في الخادم. */
export const personalBody = (gender: string, dob: string) => ({ ...(gender ? { gender } : {}), ...(dob ? { dateOfBirth: dob } : {}) });
