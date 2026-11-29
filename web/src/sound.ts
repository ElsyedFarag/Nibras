// أصوات الواجهة: تُولَّد بـ Web Audio (بلا ملفات صوت). تُكتم بتفضيل محفوظ، وتتجاهل البيئات التي لا تدعمها.
export type SoundKind = "success" | "error" | "info" | "warning" | "notify" | "confirm";

const KEY = "nibras.sound";
let ctx: AudioContext | null = null;
let unlocked = false;

export function soundEnabled(): boolean {
  try { return localStorage.getItem(KEY) !== "off"; } catch { return true; }
}
export function setSoundEnabled(on: boolean) {
  try { localStorage.setItem(KEY, on ? "on" : "off"); } catch { /* التخزين غير متاح */ }
}

function context(): AudioContext | null {
  try {
    if (ctx) return ctx;
    const C = (window as unknown as { AudioContext?: typeof AudioContext; webkitAudioContext?: typeof AudioContext });
    const Ctor = C.AudioContext ?? C.webkitAudioContext;
    if (!Ctor) return null;
    ctx = new Ctor();
    return ctx;
  } catch { return null; }
}

/** المتصفحات تمنع الصوت قبل أول تفاعل: نفتح السياق عند أول نقرة أو لمسة أو ضغطة مفتاح. */
export function unlockAudioOnFirstGesture() {
  if (unlocked || typeof window === "undefined") return;
  const go = () => {
    unlocked = true;
    context()?.resume?.().catch(() => undefined);
    for (const ev of ["pointerdown", "keydown", "touchstart"]) window.removeEventListener(ev, go);
  };
  for (const ev of ["pointerdown", "keydown", "touchstart"]) window.addEventListener(ev, go, { once: true, passive: true });
}

interface Note { f: number; at: number; dur: number; type?: OscillatorType; gain?: number }

const PATTERNS: Record<SoundKind, Note[]> = {
  success: [{ f: 659.25, at: 0, dur: .12 }, { f: 880, at: .1, dur: .22 }],
  error: [{ f: 220, at: 0, dur: .16, type: "square", gain: .05 }, { f: 165, at: .14, dur: .26, type: "square", gain: .05 }],
  warning: [{ f: 440, at: 0, dur: .14, type: "triangle" }, { f: 440, at: .2, dur: .14, type: "triangle" }],
  info: [{ f: 740, at: 0, dur: .18 }],
  notify: [{ f: 987.77, at: 0, dur: .14 }, { f: 1318.5, at: .13, dur: .34 }],
  confirm: [{ f: 392, at: 0, dur: .1, type: "triangle" }, { f: 523.25, at: .09, dur: .16, type: "triangle" }]
};

export function playSound(kind: SoundKind) {
  if (!soundEnabled()) return;
  const c = context();
  if (!c || c.state === "suspended" && !unlocked) return;
  try {
    c.resume?.().catch(() => undefined);
    const t0 = c.currentTime + .01;
    for (const n of PATTERNS[kind]) {
      const osc = c.createOscillator();
      const g = c.createGain();
      const peak = n.gain ?? .09;
      osc.type = n.type ?? "sine";
      osc.frequency.setValueAtTime(n.f, t0 + n.at);
      g.gain.setValueAtTime(0.0001, t0 + n.at);
      g.gain.exponentialRampToValueAtTime(peak, t0 + n.at + .015);
      g.gain.exponentialRampToValueAtTime(0.0001, t0 + n.at + n.dur);
      osc.connect(g).connect(c.destination);
      osc.start(t0 + n.at);
      osc.stop(t0 + n.at + n.dur + .05);
    }
  } catch { /* الصوت تحسين فقط؛ لا يُسقط الواجهة */ }
}
