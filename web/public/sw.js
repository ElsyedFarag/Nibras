/* نبراس — عامل خدمة بسيط: صفحة بلا اتصال فقط.
   لا يخزّن أي استجابة من /api أو /hubs أبدًا (بيانات حساسة وفورية). */
const CACHE = "nibras-shell-v2";
const OFFLINE = "/offline.html";

self.addEventListener("install", (event) => {
  event.waitUntil(caches.open(CACHE).then((c) => c.add(OFFLINE)).then(() => self.skipWaiting()));
});

self.addEventListener("activate", (event) => {
  event.waitUntil(
    caches.keys()
      .then((keys) => Promise.all(keys.filter((k) => k !== CACHE).map((k) => caches.delete(k))))
      .then(() => self.clients.claim())
  );
});

self.addEventListener("fetch", (event) => {
  const req = event.request;
  if (req.method !== "GET" || req.mode !== "navigate") return;
  const url = new URL(req.url);
  if (url.origin !== self.location.origin) return;
  if (url.pathname.startsWith("/api/") || url.pathname.startsWith("/hubs/")) return;
  event.respondWith(
    fetch(req).catch(() => caches.match(OFFLINE).then((r) => r || Response.error()))
  );
});

/* Web Push: الحمولة عنوان عام فقط. إن كانت نافذة الموقع ظاهرة للمستخدم فلا نكرر التنبيه (الإشعار ظاهر داخل الصفحة لحظيًا). */
self.addEventListener("push", (event) => {
  let data = {};
  try { data = event.data ? event.data.json() : {}; } catch { data = {}; }
  const title = typeof data.title === "string" && data.title ? data.title : "نبراس";
  const body = typeof data.body === "string" ? data.body : "لديك إشعار جديد.";
  const url = typeof data.url === "string" && data.url.startsWith("/") ? data.url : "/notifications";
  event.waitUntil(
    self.clients.matchAll({ type: "window", includeUncontrolled: true }).then((list) => {
      if (list.some((c) => c.visibilityState === "visible")) return;
      return self.registration.showNotification(title, { body, icon: "/icon-192.png", badge: "/icon-192.png", dir: "rtl", lang: "ar", data: { url } });
    })
  );
});

self.addEventListener("notificationclick", (event) => {
  event.notification.close();
  const url = (event.notification.data && event.notification.data.url) || "/notifications";
  event.waitUntil(
    self.clients.matchAll({ type: "window", includeUncontrolled: true }).then((list) => {
      for (const c of list) { if ("focus" in c) { c.navigate(url).catch(() => {}); return c.focus(); } }
      return self.clients.openWindow(url);
    })
  );
});
