import { useEffect } from "react";

/** يحدّث وسوم الرأس عند التنقل داخل التطبيق (الخادم يحقنها للتحميل الأول). يتجنب بقاء وصف أو رابط أساسي لصفحة سابقة. */
function meta(attr: "name" | "property", key: string, value: string) {
  let el = document.head.querySelector<HTMLMetaElement>(`meta[${attr}="${key}"]`);
  if (!el) { el = document.createElement("meta"); el.setAttribute(attr, key); document.head.appendChild(el); }
  el.setAttribute("content", value);
}

export interface SeoInput { title: string; description?: string; noindex?: boolean }

export function applySeo({ title, description, noindex }: SeoInput) {
  document.title = title;
  meta("property", "og:title", title);
  meta("name", "twitter:title", title);
  if (description) {
    meta("name", "description", description);
    meta("property", "og:description", description);
    meta("name", "twitter:description", description);
  }
  const url = window.location.origin + window.location.pathname;
  meta("property", "og:url", url);
  let link = document.head.querySelector<HTMLLinkElement>('link[rel="canonical"]');
  if (!link) { link = document.createElement("link"); link.rel = "canonical"; document.head.appendChild(link); }
  link.href = url;
  // undefined = لا تلمس الوسم (يبقى ما حقنه الخادم)
  if (noindex === true) meta("name", "robots", "noindex");
  else if (noindex === false) document.head.querySelector('meta[name="robots"]')?.remove();
}

export function truncate(s: string, max: number): string {
  const t = s.replace(/\s+/g, " ").trim();
  if (t.length <= max) return t;
  const cut = t.slice(0, max);
  const sp = cut.lastIndexOf(" ");
  return (sp > max / 2 ? cut.slice(0, sp) : cut) + "…";
}

export function useSeo(input: SeoInput) {
  useEffect(() => { applySeo(input); }, [input.title, input.description, input.noindex]); // eslint-disable-line react-hooks/exhaustive-deps
}
