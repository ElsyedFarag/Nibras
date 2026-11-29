import { describe, expect, it } from "vitest";
import { qrMatrix, QR_MAX_BYTES } from "../qr";

const rows = (m: boolean[][]) => m.map(r => r.map(v => (v ? "#" : ".")).join(""));

describe("qrMatrix", () => {
  it("matches a reference code that was decoded successfully with an independent QR reader", () => {
    expect(rows(qrMatrix("hello"))).toEqual([
      "#######..##...#######", "#.....#.##....#.....#", "#.###.#..#.##.#.###.#", "#.###.#...##..#.###.#", "#.###.#.##..#.#.###.#",
      "#.....#.....#.#.....#", "#######.#.#.#.#######", "..........###........", "#.#.#.#..#.#....#..#.", "..#.##....#...#....##",
      ".#.#..#.###.#...#####", "##..#.........#....#.", ".##.#.##..#.#.#.#....", "........####.#.#..###", "#######...##.###..###",
      "#.....#...####.##....", "#.###.#.#.##.###...##", "#.###.#..#....##..##.", "#.###.#.###.#...#.#.#", "#.....#..#....#.#..#.", "#######.###.#.##...##"
    ]);
  });

  it("grows the version with the text length and stops at the limit", () => {
    const size = (n: number) => qrMatrix("a".repeat(n)).length;
    expect(size(14)).toBe(21);
    expect(size(15)).toBe(25);
    expect(size(26)).toBe(25);
    expect(size(27)).toBe(29);
    expect(size(QR_MAX_BYTES)).toBe(57);
    expect(() => qrMatrix("a".repeat(QR_MAX_BYTES + 1))).toThrow();
  });

  it("draws the three finder patterns and the timing lines", () => {
    const m = qrMatrix("otpauth://totp/Nibras:admin%40example.com?secret=ABCDEFGHIJKLMNOPQRSTUVWXYZ234567&issuer=Nibras&digits=6");
    const n = m.length;
    for (const [r0, c0] of [[0, 0], [0, n - 7], [n - 7, 0]]) {
      for (let i = 0; i < 7; i++) {
        expect(m[r0][c0 + i]).toBe(true); expect(m[r0 + 6][c0 + i]).toBe(true);
        expect(m[r0 + i][c0]).toBe(true); expect(m[r0 + i][c0 + 6]).toBe(true);
      }
      expect(m[r0 + 3][c0 + 3]).toBe(true);
      expect(m[r0 + 1][c0 + 1]).toBe(false);
    }
    for (let i = 8; i < n - 8; i++) { expect(m[6][i]).toBe(i % 2 === 0); expect(m[i][6]).toBe(i % 2 === 0); }
    expect(m[n - 8][8]).toBe(true); // الوحدة الداكنة الثابتة
  });

  it("is deterministic and supports every mask", () => {
    const text = "otpauth://totp/Nibras:x?secret=JBSWY3DPEHPK3PXP";
    expect(rows(qrMatrix(text))).toEqual(rows(qrMatrix(text)));
    const masks = new Set(Array.from({ length: 8 }, (_, k) => rows(qrMatrix(text, k)).join("|")));
    expect(masks.size).toBe(8);
  });

  it("encodes Arabic text as UTF-8 bytes", () => {
    expect(qrMatrix("مرحبا").length).toBe(21);
  });
});
