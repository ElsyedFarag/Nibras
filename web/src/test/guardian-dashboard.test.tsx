import { render, screen, within } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { MemoryRouter } from "react-router-dom";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { AuthProvider } from "../auth";
import { GuardianDashboard } from "../pages/GuardianDashboard";

const json = (status: number, body: unknown) => new Response(JSON.stringify(body), { status, headers: { "Content-Type": "application/json" } });
const lesson = (over = {}) => ({
  bookingId: "b1", startUtc: "2026-11-20T10:00:00Z", endUtc: "2026-11-20T11:00:00Z", subjectName: "الرياضيات", teacherName: "أ. سارة",
  mode: "Online", status: "Completed", summary: null, homework: null, noteAtUtc: null, ...over
});
const child = (over = {}) => ({
  id: "c1", fullName: "ريان أحمد", gender: "Male", dateOfBirth: "2014-05-01", relationship: "Mother",
  completedLessons: 2, completedHours: 2, upcomingCount: 1, pendingHomework: 1, teachers: ["أ. سارة"],
  upcoming: [lesson({ bookingId: "u1", status: "Confirmed", startUtc: "2099-01-01T10:00:00Z" })],
  recent: [lesson({ summary: "راجعنا الكسور", homework: "حل التمارين 1-5" })], ...over
});

describe("Guardian dashboard", () => {
  const fetchMock = vi.fn();
  beforeEach(() => { fetchMock.mockReset(); vi.stubGlobal("fetch", fetchMock); });
  afterEach(() => vi.unstubAllGlobals());

  function setup(body: unknown) {
    fetchMock.mockImplementation(async (url: string) => {
      if (url.endsWith("/auth/refresh")) return json(401, { statusCode: 401, message: "x", errors: [] });
      if (url.endsWith("/me/guardian/dashboard")) return json(200, body);
      return json(200, {});
    });
    render(<MemoryRouter><AuthProvider><GuardianDashboard /></AuthProvider></MemoryRouter>);
  }

  it("shows each child with stats and switches to the latest teacher reports", async () => {
    setup({ children: [child(), child({ id: "c2", fullName: "لين أحمد", upcoming: [], upcomingCount: 0 })], totalUpcoming: 1, totalCompleted: 4 });
    const card = await screen.findByRole("region", { name: "ريان أحمد" });
    expect(within(card).getByText("حصص مكتملة").nextSibling).toHaveTextContent("2");
    expect(screen.getByRole("status")).toHaveTextContent("2 من الأبناء");
    await userEvent.click(within(card).getByRole("tab", { name: "التقارير الأخيرة" }));
    expect(within(card).getByText(/راجعنا الكسور/)).toBeInTheDocument();
    expect(within(card).getByText(/حل التمارين 1-5/)).toBeInTheDocument();
    // الابنة بلا حصص قادمة فتفتح على التقارير
    expect(screen.getByRole("region", { name: "لين أحمد" })).toBeInTheDocument();
  });

  it("explains how to add a child when there are none", async () => {
    setup({ children: [], totalUpcoming: 0, totalCompleted: 0 });
    expect(await screen.findByRole("link", { name: /أضف ابنك أو ابنتك/ })).toHaveAttribute("href", "/account");
  });
});
