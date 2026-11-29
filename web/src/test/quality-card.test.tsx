import { render, screen } from "@testing-library/react";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { QualityCard } from "../pages/TeacherArea";

const json = (status: number, body: unknown) =>
  new Response(JSON.stringify(body), { status, headers: { "Content-Type": "application/json" } });

describe("QualityCard", () => {
  const fetchMock = vi.fn();
  beforeEach(() => { vi.stubGlobal("fetch", fetchMock); fetchMock.mockReset(); });
  afterEach(() => vi.unstubAllGlobals());

  it("shows level, counts and the tip", async () => {
    fetchMock.mockResolvedValue(json(200, {
      windowDays: 90, completed: 12, cancelledByMe: 2, noResponse: 1, score: 0.72, level: "Good",
      ratingAverage: 4.8, ratingCount: 9, tip: "ارفض الطلب بدل تجاهله"
    }));
    render(<QualityCard />);
    expect(await screen.findByText(/مؤشر التزامك: جيد/)).toBeInTheDocument();
    expect(screen.getByText(/أكملت 12 حصة، وألغيت 2/)).toBeInTheDocument();
    expect(screen.getByText("ارفض الطلب بدل تجاهله")).toBeInTheDocument();
  });

  it("renders nothing when the request fails", async () => {
    fetchMock.mockResolvedValue(json(500, { errors: [{ code: "X", message: "x" }] }));
    const { container } = render(<QualityCard />);
    await new Promise(r => setTimeout(r, 20));
    expect(container).toBeEmptyDOMElement();
  });
});
