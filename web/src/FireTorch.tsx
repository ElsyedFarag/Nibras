import { useEffect, useRef } from "react";

/**
 * مشعل «نبراس» بنار متحركة تُرسم على canvas بنظام جسيمات (بلا مكتبات خارجية):
 * طبقات لهب بمزج إضافي (additive) تتدرج من الأبيض الأصفر إلى البرتقالي فالأحمر،
 * وشرر صاعد، وتمايل خفيف بالهواء، وتوهّج يومض. يحترم «تقليل الحركة»، ويتوقف خارج الشاشة وعند إخفاء التبويب.
 */
const W = 240, H = 360;          // إحداثيات الرسم المنطقية
const EX = 120, EY = 222;        // نقطة انبعاث النار (فوق فوهة المشعل)

interface Flame { x: number; y: number; dx: number; vy: number; age: number; life: number; size: number; seed: number }
interface Spark { x: number; y: number; vx: number; vy: number; age: number; life: number; size: number }

const lerp = (a: number, b: number, t: number) => a + (b - a) * t;
function flameColor(t: number): [number, number, number] {
  if (t < 0.18) return [255, lerp(246, 214, t / 0.18), lerp(205, 120, t / 0.18)];
  if (t < 0.55) { const k = (t - 0.18) / 0.37; return [255, lerp(214, 128, k), lerp(120, 30, k)]; }
  const k = Math.min(1, (t - 0.55) / 0.45); return [lerp(255, 150, k), lerp(128, 28, k), lerp(30, 18, k)];
}

export function FireTorch({ className = "" }: { className?: string }) {
  const ref = useRef<HTMLCanvasElement>(null);

  useEffect(() => {
    const canvas = ref.current;
    if (!canvas) return;
    if (typeof navigator !== "undefined" && /jsdom/i.test(navigator.userAgent)) return; // الاختبارات: بلا canvas
    let ctx: CanvasRenderingContext2D | null = null;
    try { ctx = canvas.getContext("2d"); } catch { ctx = null; }
    if (!ctx) return; // بيئات بلا canvas (مثل الاختبارات): يبقى المشعل ثابتًا

    const dpr = Math.min(window.devicePixelRatio || 1, 2);
    canvas.width = W * dpr; canvas.height = H * dpr;
    ctx.scale(dpr, dpr);

    const flames: Flame[] = [], sparks: Spark[] = [];
    let flameAcc = 0, sparkAcc = 0, time = 0;

    const spawnFlame = () => flames.push({
      x: EX, y: EY + 6, dx: (Math.random() - 0.5) * 38, vy: 95 + Math.random() * 80,
      age: 0, life: 1.0 + Math.random() * 0.8, size: 19 + Math.random() * 17, seed: Math.random() * 100
    });
    const spawnSpark = () => sparks.push({
      x: EX + (Math.random() - 0.5) * 26, y: EY - 4, vx: (Math.random() - 0.5) * 26, vy: 55 + Math.random() * 80,
      age: 0, life: 1.1 + Math.random() * 1.4, size: 0.8 + Math.random() * 1.6
    });

    function step(dt: number) {
      time += dt;
      flameAcc += dt * 85; while (flameAcc >= 1) { spawnFlame(); flameAcc -= 1; }
      sparkAcc += dt * 7; while (sparkAcc >= 1) { spawnSpark(); sparkAcc -= 1; }
      for (let i = flames.length - 1; i >= 0; i--) {
        const f = flames[i]; f.age += dt;
        if (f.age >= f.life) { flames.splice(i, 1); continue; }
        f.y -= f.vy * dt * (1 - (f.age / f.life) * 0.35);
      }
      for (let i = sparks.length - 1; i >= 0; i--) {
        const s = sparks[i]; s.age += dt;
        if (s.age >= s.life) { sparks.splice(i, 1); continue; }
        s.x += (s.vx + Math.sin(time * 3 + s.life * 9) * 14) * dt; s.y -= s.vy * dt; s.vy *= 1 - 0.25 * dt;
      }
    }

    function draw() {
      const c = ctx!;
      c.clearRect(0, 0, W, H);
      c.globalCompositeOperation = "lighter";
      const wind = Math.sin(time * 1.7) * 6 + Math.sin(time * 4.1) * 2.5;
      for (const f of flames) {
        const t = f.age / f.life, ease = t * t;
        // تتقارب الجسيمات نحو المحور كلما صعدت فيتكوّن شكل اللسان، ويتمايل الطرف بالهواء
        const x = f.x + f.dx * (1 - t * 0.85) + wind * ease * 2.2 + Math.sin(time * 5 + f.seed) * 3 * t;
        const r = f.size * (1 - t * 0.7);
        const [R, G, B] = flameColor(t);
        const a = Math.pow(1 - t, 1.25) * 0.42;
        const g = c.createRadialGradient(x, f.y, 0, x, f.y, r);
        g.addColorStop(0, `rgba(${R | 0},${G | 0},${B | 0},${a})`);
        g.addColorStop(1, `rgba(${R | 0},${G | 0},${B | 0},0)`);
        c.fillStyle = g; c.beginPath(); c.arc(x, f.y, r, 0, Math.PI * 2); c.fill();
      }
      for (const s of sparks) {
        const t = s.age / s.life, a = (1 - t) * (0.6 + 0.4 * Math.sin(time * 30 + s.x));
        c.fillStyle = `rgba(255,${(200 - t * 90) | 0},90,${Math.max(0, a)})`;
        c.beginPath(); c.arc(s.x, s.y, s.size * (1 - t * 0.5), 0, Math.PI * 2); c.fill();
      }
      c.globalCompositeOperation = "source-over";
    }

    const reduced = window.matchMedia?.("(prefers-reduced-motion: reduce)").matches;
    if (reduced) { for (let i = 0; i < 90; i++) step(1 / 60); draw(); return; }

    let raf = 0, last = performance.now(), visible = true;
    const loop = (now: number) => {
      const dt = Math.min(0.05, (now - last) / 1000); last = now;
      step(dt); draw();
      raf = requestAnimationFrame(loop);
    };
    const start = () => { if (!raf && visible && !document.hidden) { last = performance.now(); raf = requestAnimationFrame(loop); } };
    const stop = () => { if (raf) { cancelAnimationFrame(raf); raf = 0; } };

    const io = typeof IntersectionObserver !== "undefined"
      ? new IntersectionObserver(([e]) => { visible = e.isIntersecting; visible ? start() : stop(); })
      : null;
    io?.observe(canvas);
    const onVis = () => (document.hidden ? stop() : start());
    document.addEventListener("visibilitychange", onVis);
    start();
    return () => { stop(); io?.disconnect(); document.removeEventListener("visibilitychange", onVis); };
  }, []);

  return (
    <div className={`fire-torch ${className}`.trim()} aria-hidden="true">
      <span className="torch-glow" />
      <svg viewBox={`0 0 ${W} ${H}`} focusable="false">
        <defs>
          <linearGradient id="torchMetal" x1="0" y1="0" x2="1" y2="0">
            <stop offset="0" stopColor="#3b3326" /><stop offset=".45" stopColor="#c9a25a" /><stop offset=".6" stopColor="#8a6a32" /><stop offset="1" stopColor="#2c251a" />
          </linearGradient>
          <linearGradient id="torchHandle" x1="0" y1="0" x2="1" y2="0">
            <stop offset="0" stopColor="#2a2118" /><stop offset=".5" stopColor="#6d5230" /><stop offset="1" stopColor="#221a12" />
          </linearGradient>
          <radialGradient id="torchEmber" cx=".5" cy=".5" r=".5">
            <stop offset="0" stopColor="#ffd27a" /><stop offset="1" stopColor="#d9601a" />
          </radialGradient>
        </defs>
        {/* المقبض */}
        <path d="M108 262h24l-4 92a8 8 0 0 1-16 0l-4-92Z" fill="url(#torchHandle)" />
        <path d="M105 296h30M106 322h28" stroke="#c9a25a" strokeOpacity=".55" strokeWidth="3" strokeLinecap="round" />
        {/* الوعاء */}
        <path d="M76 226h88l-16 40a14 14 0 0 1-13 9h-30a14 14 0 0 1-13-9L76 226Z" fill="url(#torchMetal)" />
        <ellipse cx="120" cy="226" rx="44" ry="9" fill="#1a1410" />
        <ellipse cx="120" cy="226" rx="38" ry="6" fill="url(#torchEmber)" opacity=".95" />
        <path d="M84 240h72" stroke="#1a1410" strokeOpacity=".35" strokeWidth="2" />
      </svg>
      <canvas ref={ref} />
    </div>
  );
}
