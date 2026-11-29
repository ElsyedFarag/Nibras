import { useMemo, useRef } from "react";
import { qrMatrix } from "./qr";

const NIGHT = "#161b3d", AMBER = "#f0b23a";
const QUIET = 4;       // الهامش الأبيض حول الرمز (وحدات)
const BAND = 5;        // شريط الاسم أسفل الرمز (وحدات)
const LOGO_FRAC = 0.2; // عرض الشعار نسبة إلى عرض الرمز: مساحة ≈ 4% فقط، ضمن قدرة تصحيح الأخطاء (مستوى M ≈ 15%)

/** باركود QR بهوية نبراس: وحدات مستديرة، عيون زوايا مخصّصة، شعار في المنتصف، وشريط اسم. يُرسم SVG مستقلًا يمكن تنزيله كصورة. */
export function BrandedQr({ value, label, caption = "نبراس", fileName = "nibras-qr" }: { value: string; label: string; caption?: string; fileName?: string }) {
  const svgRef = useRef<SVGSVGElement>(null);
  const shape = useMemo(() => {
    try {
      const m = qrMatrix(value);
      const n = m.length;
      const logo = Math.max(5, Math.round(n * LOGO_FRAC) | 1); // مربع الشعار (فردي ليتمركز)
      const lo = Math.floor((n - logo) / 2), hi = lo + logo - 1;
      const inFinder = (r: number, c: number) => (r < 7 && c < 7) || (r < 7 && c >= n - 7) || (r >= n - 7 && c < 7);
      const dots: { r: number; c: number }[] = [];
      for (let r = 0; r < n; r++) for (let c = 0; c < n; c++) {
        if (!m[r][c] || inFinder(r, c)) continue;
        if (r >= lo - 1 && r <= hi + 1 && c >= lo - 1 && c <= hi + 1) continue; // منطقة الشعار + حافة بيضاء
        dots.push({ r, c });
      }
      return { n, logo, lo, dots };
    } catch { return null; }
  }, [value]);
  if (!shape) return null;

  const { n, logo, lo, dots } = shape;
  const W = n + 2 * QUIET, H = W + BAND;
  const eye = (x: number, y: number) => (
    <g key={`${x}-${y}`} transform={`translate(${x + QUIET} ${y + QUIET})`}>
      <rect x=".5" y=".5" width="6" height="6" rx="1.8" fill="none" stroke={NIGHT} strokeWidth="1" />
      <rect x="2" y="2" width="3" height="3" rx="1" fill={NIGHT} />
    </g>
  );

  return (
    <div className="bqr">
      <svg ref={svgRef} xmlns="http://www.w3.org/2000/svg" viewBox={`0 0 ${W} ${H}`} role="img" aria-label={label} className="bqr-svg">
        <rect width={W} height={H} rx="2.5" fill="#fff" />
        <g shapeRendering="geometricPrecision">
          {dots.map(d => <rect key={`${d.r}-${d.c}`} x={d.c + QUIET + 0.06} y={d.r + QUIET + 0.06} width="0.88" height="0.88" rx="0.3" fill={NIGHT} />)}
          {eye(0, 0)}{eye(n - 7, 0)}{eye(0, n - 7)}
        </g>
        {/* شعار نبراس في المنتصف */}
        <g transform={`translate(${lo + QUIET} ${lo + QUIET})`}>
          <rect width={logo} height={logo} rx={logo * 0.22} fill={NIGHT} />
          <g transform={`scale(${logo / 32})`}>
            <path d="M16 3.5c2.4 3 5 5.3 5 8.9a5 5 0 0 1-10 0C11 8.8 13.6 6.5 16 3.5Z" fill={AMBER} />
            <path d="M10.4 18.4h11.2l-1.3 7.6a1.9 1.9 0 0 1-1.9 1.5h-4.8a1.9 1.9 0 0 1-1.9-1.5l-1.3-7.6Z" fill="none" stroke="#fff" strokeWidth="1.7" strokeLinejoin="round" />
            <path d="M12.8 29.6h6.4" stroke="#fff" strokeWidth="1.7" strokeLinecap="round" />
          </g>
        </g>
        {/* شريط الاسم */}
        <rect x="0" y={W - 0.5} width={W} height={BAND + 0.5} rx="2.5" fill={NIGHT} />
        <rect x="0" y={W - 0.5} width={W} height="3" fill={NIGHT} />
        <text x={W / 2} y={W + BAND / 2 + 1.1} textAnchor="middle" fontSize="2.6" fontWeight="700" fill="#fff" fontFamily="system-ui, 'Segoe UI', Tahoma, sans-serif">{caption}</text>
      </svg>
      <button type="button" className="bqr-dl" onClick={() => svgRef.current && void downloadPng(svgRef.current, fileName)}>تنزيل الباركود (صورة)</button>
    </div>
  );
}

/** يحوّل الـSVG إلى PNG بدقة عالية للطباعة ويُنزّله. لا شيء يغادر المتصفح. */
export async function downloadPng(svg: SVGSVGElement, fileName: string, px = 1024): Promise<void> {
  try {
    const vb = svg.viewBox.baseVal;
    const w = px, h = Math.round(px * vb.height / vb.width);
    const xml = new XMLSerializer().serializeToString(svg);
    const url = URL.createObjectURL(new Blob([xml], { type: "image/svg+xml;charset=utf-8" }));
    const img = new Image();
    await new Promise<void>((ok, bad) => { img.onload = () => ok(); img.onerror = () => bad(new Error("svg")); img.src = url; });
    const canvas = document.createElement("canvas"); canvas.width = w; canvas.height = h;
    const ctx = canvas.getContext("2d"); if (!ctx) return;
    ctx.drawImage(img, 0, 0, w, h); URL.revokeObjectURL(url);
    const blob = await new Promise<Blob | null>(res => canvas.toBlob(res, "image/png"));
    if (!blob) return;
    const a = document.createElement("a"); a.href = URL.createObjectURL(blob); a.download = `${fileName}.png`;
    document.body.appendChild(a); a.click(); a.remove(); setTimeout(() => URL.revokeObjectURL(a.href), 2000);
  } catch { /* التنزيل اختياري */ }
}
