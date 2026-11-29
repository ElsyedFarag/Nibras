import { describe, expect, it } from "vitest";
import { groupBookings } from "../pages/Bookings";
import type { Booking } from "../types";

const mk = (id: string, startUtc: string, seriesId?: string) => ({ id, startUtc, seriesId } as unknown as Booking);

describe("groupBookings", () => {
  it("collapses a package's bookings into one entry, ordered by start, keeping singles in place", () => {
    const g = groupBookings([mk("a", "2026-11-20T10:00:00Z"), mk("p2", "2026-11-23T10:00:00Z", "S"), mk("p1", "2026-11-16T10:00:00Z", "S"), mk("b", "2026-11-25T10:00:00Z")]);
    expect(g.map(e => e.kind)).toEqual(["single", "series", "single"]);
    const s = g[1] as { items: Booking[] };
    expect(s.items.map(x => x.id)).toEqual(["p1", "p2"]);
  });
});
