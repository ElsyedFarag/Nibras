import { afterEach, describe, expect, it } from "vitest";
import { applySeo, truncate } from "../seo";

const content = (sel: string) => document.head.querySelector(sel)?.getAttribute("content");

describe("seo head updates", () => {
  afterEach(() => { document.head.innerHTML = ""; document.title = ""; });

  it("sets title, description, open graph and canonical for the current page", () => {
    applySeo({ title: "مدرس رياضيات — نبراس", description: "وصف قصير" });
    expect(document.title).toBe("مدرس رياضيات — نبراس");
    expect(content('meta[name="description"]')).toBe("وصف قصير");
    expect(content('meta[property="og:title"]')).toBe("مدرس رياضيات — نبراس");
    expect(content('meta[property="og:description"]')).toBe("وصف قصير");
    expect((document.head.querySelector('link[rel="canonical"]') as HTMLLinkElement).href).toBe(window.location.origin + window.location.pathname);
  });

  it("updates existing tags in place instead of duplicating them", () => {
    applySeo({ title: "أ", description: "أول" });
    applySeo({ title: "ب", description: "ثان" });
    expect(document.head.querySelectorAll('meta[name="description"]').length).toBe(1);
    expect(document.head.querySelectorAll('link[rel="canonical"]').length).toBe(1);
    expect(content('meta[name="description"]')).toBe("ثان");
  });

  it("keeps a server-provided robots tag unless told otherwise, and can add or remove noindex", () => {
    document.head.innerHTML = '<meta name="robots" content="noindex" />';
    applySeo({ title: "x" });
    expect(content('meta[name="robots"]')).toBe("noindex");
    applySeo({ title: "x", noindex: false });
    expect(document.head.querySelector('meta[name="robots"]')).toBeNull();
    applySeo({ title: "x", noindex: true });
    expect(content('meta[name="robots"]')).toBe("noindex");
  });

  it("truncates long descriptions on a word boundary", () => {
    const long = Array.from({ length: 80 }, () => "كلمة").join(" ");
    const out = truncate(long, 100);
    expect(out.length).toBeLessThanOrEqual(101);
    expect(out.endsWith("…")).toBe(true);
    expect(truncate("قصير", 100)).toBe("قصير");
  });
});
