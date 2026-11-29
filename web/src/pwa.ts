/** يسجّل عامل الخدمة (صفحة بلا اتصال + قابلية التثبيت) في الإنتاج فقط، وبعد اكتمال التحميل. */
export function registerServiceWorker(): void {
  const mode = (import.meta as unknown as { env?: { MODE?: string } }).env?.MODE;
  if (mode !== "production") return;
  if (typeof navigator === "undefined" || !("serviceWorker" in navigator)) return;
  window.addEventListener("load", () => {
    navigator.serviceWorker.register("/sw.js").catch(() => { /* التثبيت اختياري؛ الموقع يعمل بدونه */ });
  });
}
