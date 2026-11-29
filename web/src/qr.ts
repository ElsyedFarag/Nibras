/**
 * مولّد باركود QR صغير بلا اعتماديات (وضع البايتات، تصحيح أخطاء M، الإصدارات 1–10 = حتى 213 بايت).
 * يكفي لرابط otpauth:// الخاص بتطبيقات المصادقة. يُعيد مصفوفة وحدات (true = داكنة) بلا هامش.
 */

// [بايتات البيانات الكلية، بايتات التصحيح لكل كتلة، كتل المجموعة 1، بايتات كتلة المجموعة 1، كتل المجموعة 2، بايتات كتلة المجموعة 2] — مستوى M
const M_TABLE: Record<number, [number, number, number, number, number, number]> = {
  1: [16, 10, 1, 16, 0, 0], 2: [28, 16, 1, 28, 0, 0], 3: [44, 26, 1, 44, 0, 0], 4: [64, 18, 2, 32, 0, 0], 5: [86, 24, 2, 43, 0, 0],
  6: [108, 16, 4, 27, 0, 0], 7: [124, 18, 4, 31, 0, 0], 8: [154, 22, 2, 38, 2, 39], 9: [182, 22, 3, 36, 2, 37], 10: [216, 26, 4, 43, 1, 44]
};
const ALIGN: Record<number, number[]> = {
  1: [], 2: [6, 18], 3: [6, 22], 4: [6, 26], 5: [6, 30], 6: [6, 34], 7: [6, 22, 38], 8: [6, 24, 42], 9: [6, 26, 46], 10: [6, 28, 50]
};
export const QR_MAX_BYTES = 213;

// حقل غالوا GF(256) بالمتعدد 0x11d
const EXP = new Uint8Array(512);
const LOG = new Uint8Array(256);
(() => { let x = 1; for (let i = 0; i < 255; i++) { EXP[i] = x; LOG[x] = i; x <<= 1; if (x & 0x100) x ^= 0x11d; } for (let i = 255; i < 512; i++) EXP[i] = EXP[i - 255]; })();
const mul = (a: number, b: number) => (a === 0 || b === 0 ? 0 : EXP[LOG[a] + LOG[b]]);

function generator(deg: number): number[] {
  let g = [1];
  for (let i = 0; i < deg; i++) {
    const next = new Array(g.length + 1).fill(0);
    for (let j = 0; j < g.length; j++) { next[j] ^= g[j]; next[j + 1] ^= mul(g[j], EXP[i]); }
    g = next;
  }
  return g;
}

function reedSolomon(data: number[], ecLen: number): number[] {
  const gen = generator(ecLen);
  const res = new Array(ecLen).fill(0);
  for (const b of data) {
    const factor = b ^ res[0];
    res.shift(); res.push(0);
    for (let i = 0; i < ecLen; i++) res[i] ^= mul(gen[i + 1], factor);
  }
  return res;
}

function pickVersion(len: number): number {
  for (let v = 1; v <= 10; v++) {
    const bits = 4 + (v < 10 ? 8 : 16) + len * 8;
    if (Math.ceil(bits / 8) <= M_TABLE[v][0]) return v;
  }
  throw new Error("النص أطول من أن يُرمَّز");
}

function buildCodewords(bytes: number[], version: number): number[] {
  const [total, ecLen, g1, len1, g2, len2] = M_TABLE[version];
  const bits: number[] = [];
  const push = (value: number, count: number) => { for (let i = count - 1; i >= 0; i--) bits.push((value >>> i) & 1); };
  push(0b0100, 4); push(bytes.length, version < 10 ? 8 : 16);
  for (const b of bytes) push(b, 8);
  push(0, Math.min(4, total * 8 - bits.length));
  while (bits.length % 8) bits.push(0);
  const data: number[] = [];
  for (let i = 0; i < bits.length; i += 8) data.push(parseInt(bits.slice(i, i + 8).join(""), 2));
  for (let pad = 0xec; data.length < total; pad ^= 0xec ^ 0x11) data.push(pad);

  const blocks: number[][] = [];
  let at = 0;
  for (let i = 0; i < g1 + g2; i++) { const n = i < g1 ? len1 : len2; blocks.push(data.slice(at, at + n)); at += n; }
  const ecs = blocks.map(b => reedSolomon(b, ecLen));
  const out: number[] = [];
  const maxLen = Math.max(len1, len2);
  for (let i = 0; i < maxLen; i++) for (const b of blocks) if (i < b.length) out.push(b[i]);
  for (let i = 0; i < ecLen; i++) for (const e of ecs) out.push(e[i]);
  return out;
}

const MASKS: ((r: number, c: number) => boolean)[] = [
  (r, c) => (r + c) % 2 === 0, (r) => r % 2 === 0, (_r, c) => c % 3 === 0, (r, c) => (r + c) % 3 === 0,
  (r, c) => (Math.floor(r / 2) + Math.floor(c / 3)) % 2 === 0, (r, c) => ((r * c) % 2) + ((r * c) % 3) === 0,
  (r, c) => (((r * c) % 2) + ((r * c) % 3)) % 2 === 0, (r, c) => (((r + c) % 2) + ((r * c) % 3)) % 2 === 0
];

function bch(value: number, poly: number, polyBits: number): number {
  let v = value << polyBits;
  const top = (n: number) => 31 - Math.clz32(n);
  while (v !== 0 && top(v) >= polyBits) v ^= poly << (top(v) - polyBits);
  return v;
}

function makeMatrix(codewords: number[], version: number, mask: number): boolean[][] {
  const size = 17 + 4 * version;
  const m: (boolean | null)[][] = Array.from({ length: size }, () => new Array<boolean | null>(size).fill(null));
  const set = (r: number, c: number, v: boolean) => { if (r >= 0 && r < size && c >= 0 && c < size) m[r][c] = v; };

  const finder = (r0: number, c0: number) => {
    for (let r = -1; r <= 7; r++) for (let c = -1; c <= 7; c++) {
      const inside = r >= 0 && r <= 6 && c >= 0 && c <= 6;
      const dark = inside && (r === 0 || r === 6 || c === 0 || c === 6 || (r >= 2 && r <= 4 && c >= 2 && c <= 4));
      set(r0 + r, c0 + c, dark);
    }
  };
  finder(0, 0); finder(0, size - 7); finder(size - 7, 0);
  for (let i = 8; i < size - 8; i++) { set(6, i, i % 2 === 0); set(i, 6, i % 2 === 0); }
  const pos = ALIGN[version];
  for (const r of pos) for (const c of pos) {
    if ((r === 6 && c === 6) || (r === 6 && c === pos[pos.length - 1]) || (r === pos[pos.length - 1] && c === 6)) continue;
    for (let dr = -2; dr <= 2; dr++) for (let dc = -2; dc <= 2; dc++) set(r + dr, c + dc, Math.max(Math.abs(dr), Math.abs(dc)) !== 1);
  }
  set(size - 8, 8, true); // الوحدة الداكنة الثابتة

  // نسخة (7+): 18 بت BCH
  const reserved = m.map(row => row.map(v => v !== null));
  const markFormat = () => {
    for (let i = 0; i < 9; i++) { reserved[8][i] = true; reserved[i][8] = true; }
    for (let i = 0; i < 8; i++) { reserved[8][size - 1 - i] = true; reserved[size - 1 - i][8] = true; }
  };
  markFormat();
  if (version >= 7) {
    const info = (version << 12) | bch(version, 0x1f25, 12);
    for (let i = 0; i < 18; i++) {
      const bit = ((info >> i) & 1) === 1;
      const a = size - 11 + (i % 3), b = Math.floor(i / 3);
      m[b][a] = bit; m[a][b] = bit; reserved[b][a] = true; reserved[a][b] = true;
    }
  }

  // البيانات بنمط التعرج
  const bits: boolean[] = [];
  for (const cw of codewords) for (let i = 7; i >= 0; i--) bits.push(((cw >> i) & 1) === 1);
  let bi = 0, up = true;
  for (let col = size - 1; col > 0; col -= 2) {
    if (col === 6) col--;
    for (let k = 0; k < size; k++) {
      const r = up ? size - 1 - k : k;
      for (const c of [col, col - 1]) {
        if (reserved[r][c]) continue;
        const bit = bi < bits.length ? bits[bi++] : false;
        m[r][c] = MASKS[mask](r, c) ? !bit : bit;
      }
    }
    up = !up;
  }

  // معلومات الصيغة: مستوى M = 00، مع القناع
  const fmt = ((((0b00 << 3) | mask) << 10) | bch((0b00 << 3) | mask, 0x537, 10)) ^ 0x5412;
  const fbit = (i: number) => ((fmt >> i) & 1) === 1;
  for (let i = 0; i <= 5; i++) m[i][8] = fbit(i);
  m[7][8] = fbit(6); m[8][8] = fbit(7); m[8][7] = fbit(8);
  for (let i = 9; i < 15; i++) m[8][14 - i] = fbit(i);
  for (let i = 0; i < 8; i++) m[8][size - 1 - i] = fbit(i);
  for (let i = 8; i < 15; i++) m[size - 15 + i][8] = fbit(i);
  m[size - 8][8] = true;

  return m.map(row => row.map(v => v === true));
}

function penalty(m: boolean[][]): number {
  const n = m.length;
  let p = 0;
  const line = (get: (i: number) => boolean) => {
    let run = 1;
    for (let i = 1; i < n; i++) {
      if (get(i) === get(i - 1)) { run++; if (run === 5) p += 3; else if (run > 5) p++; } else run = 1;
    }
  };
  for (let r = 0; r < n; r++) line(i => m[r][i]);
  for (let c = 0; c < n; c++) line(i => m[i][c]);
  for (let r = 0; r < n - 1; r++) for (let c = 0; c < n - 1; c++) {
    if (m[r][c] === m[r][c + 1] && m[r][c] === m[r + 1][c] && m[r][c] === m[r + 1][c + 1]) p += 3;
  }
  const pat = [true, false, true, true, true, false, true, false, false, false, false];
  const rev = [...pat].reverse();
  const match = (get: (i: number) => boolean, start: number, q: boolean[]) => q.every((v, i) => get(start + i) === v);
  for (let a = 0; a < n; a++) for (let s = 0; s <= n - 11; s++) {
    if (match(i => m[a][i], s, pat) || match(i => m[a][i], s, rev)) p += 40;
    if (match(i => m[i][a], s, pat) || match(i => m[i][a], s, rev)) p += 40;
  }
  let dark = 0;
  for (const row of m) for (const v of row) if (v) dark++;
  p += Math.floor(Math.abs((dark * 100) / (n * n) - 50) / 5) * 10;
  return p;
}

/** يرمّز النص إلى مصفوفة وحدات. mask اختياري للاختبار؛ الافتراضي أقل غرامة. */
export function qrMatrix(text: string, forcedMask?: number): boolean[][] {
  const bytes = Array.from(new TextEncoder().encode(text));
  if (bytes.length > QR_MAX_BYTES) throw new Error("النص أطول من أن يُرمَّز");
  const version = pickVersion(bytes.length);
  const codewords = buildCodewords(bytes, version);
  if (forcedMask !== undefined) return makeMatrix(codewords, version, forcedMask);
  let best: boolean[][] | null = null, bestScore = Infinity;
  for (let mask = 0; mask < 8; mask++) {
    const m = makeMatrix(codewords, version, mask);
    const s = penalty(m);
    if (s < bestScore) { bestScore = s; best = m; }
  }
  return best!;
}
