// يُستثنى من tsc (tsconfig) لأنه يقرأ ملفات public عبر node؛ يعمل تحت vitest فقط.
import { describe, expect, it } from "vitest";
import { readFileSync } from "node:fs";
import { resolve } from "node:path";

const pub = (f: string) => resolve(process.cwd(), "public", f);

function pngSize(file: string) {
  const b = readFileSync(pub(file));
  expect(b.subarray(1, 4).toString("ascii")).toBe("PNG");
  return [b.readUInt32BE(16), b.readUInt32BE(20)];
}

describe("PWA", () => {
  const manifest = JSON.parse(readFileSync(pub("manifest.webmanifest"), "utf8"));

  it("المانيفست عربي ومستقل", () => {
    expect(manifest.lang).toBe("ar");
    expect(manifest.dir).toBe("rtl");
    expect(manifest.display).toBe("standalone");
    expect(manifest.start_url).toBe("/");
  });

  it("كل الأيقونات موجودة بالمقاس المعلن", () => {
    for (const i of manifest.icons) {
      const [w, h] = i.sizes.split("x").map(Number);
      expect(pngSize(i.src.replace(/^\//, ""))).toEqual([w, h]);
    }
    expect(manifest.icons.some((i: { purpose: string }) => i.purpose === "maskable")).toBe(true);
    expect(pngSize("apple-touch-icon.png")).toEqual([180, 180]);
  });

  it("عامل الخدمة لا يلمس /api ولا /hubs ولا يخزّن إلا صفحة بلا اتصال", () => {
    const sw = readFileSync(pub("sw.js"), "utf8");
    expect(sw).toContain('"/api/"');
    expect(sw).toContain('"/hubs/"');
    expect(sw).toContain("c.add(OFFLINE)");
    expect(sw).not.toMatch(/cache\.put|\.put\(/);
  });

  it("صفحة بلا اتصال بلا سكربت (متوافقة مع CSP)", () => {
    expect(readFileSync(pub("offline.html"), "utf8")).not.toMatch(/<script/i);
  });

  it("index.html يربط المانيفست والأيقونات", () => {
    const html = readFileSync(resolve(process.cwd(), "index.html"), "utf8");
    expect(html).toContain('rel="manifest"');
    expect(html).toContain("apple-touch-icon");
  });
});
