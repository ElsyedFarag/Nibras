import { render, screen, waitFor } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { MemoryRouter } from "react-router-dom";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { AdminAnnouncements, fromLocalInput, toLocalInput } from "../pages/AdminAnnouncements";

const fetchMock = vi.fn();
const json = (s: number, b: unknown) => new Response(s === 204 ? null : JSON.stringify(b), { status: s, headers: { "Content-Type": "application/json" } });
const row = { id: "x1", title: "عرض قائم", body: "نص", level: "Info", audience: "All", linkUrl: null, linkLabel: null, dismissible: true,
  updatedAtUtc: "2026-11-01T00:00:00Z", startsAtUtc: "2026-11-01T00:00:00Z", endsAtUtc: null, isActive: true, priority: 3, isLive: true };
const renderIt = () => render(<MemoryRouter><AdminAnnouncements /></MemoryRouter>);

describe("Admin announcements", () => {
  beforeEach(() => {
    fetchMock.mockReset();
    fetchMock.mockImplementation(async (_url: string, init?: RequestInit) => {
      const m = init?.method ?? "GET";
      if (m === "GET") return json(200, [row]);
      if (m === "DELETE") return json(204, null);
      return json(m === "POST" ? 201 : 200, row);
    });
    vi.stubGlobal("fetch", fetchMock);
    vi.stubGlobal("scrollTo", vi.fn());
  });
  afterEach(() => vi.unstubAllGlobals());
  const calls = (m: string) => fetchMock.mock.calls.filter(c => (c[1]?.method ?? "GET") === m);

  it("converts local datetime fields to UTC and back", () => {
    expect(fromLocalInput("")).toBeNull();
    const iso = fromLocalInput("2026-11-27T20:30")!;
    expect(iso.endsWith("Z")).toBe(true);
    expect(toLocalInput(iso)).toBe("2026-11-27T20:30");
  });

  it("previews live, needs title and text, then publishes with the chosen level and audience", async () => {
    renderIt();
    expect(await screen.findByText("عرض قائم")).toBeInTheDocument();
    const publish = screen.getByRole("button", { name: "نشر الإعلان" });
    expect(publish).toBeDisabled();
    await userEvent.type(screen.getByLabelText("العنوان"), "صيانة مجدولة");
    await userEvent.type(screen.getByLabelText(/^النص/), "قد يتوقف الدفع قليلًا الليلة");
    expect(screen.getAllByText("صيانة مجدولة").length).toBeGreaterThan(0); // المعاينة
    await userEvent.selectOptions(screen.getByLabelText("المستوى"), "Warning");
    await userEvent.selectOptions(screen.getByLabelText("الجمهور"), "Teachers");
    await userEvent.click(publish);
    await waitFor(() => expect(calls("POST")).toHaveLength(1));
    const sent = JSON.parse(String(calls("POST")[0][1].body));
    expect(sent).toMatchObject({ title: "صيانة مجدولة", level: "Warning", audience: "Teachers", linkUrl: null, linkLabel: null, dismissible: true, isActive: true });
    expect(typeof sent.startsAtUtc).toBe("string");
  });

  it("a link needs a button label before publishing", async () => {
    renderIt();
    await screen.findByText("عرض قائم");
    await userEvent.type(screen.getByLabelText("العنوان"), "عرض");
    await userEvent.type(screen.getByLabelText(/^النص/), "نص");
    await userEvent.type(screen.getByLabelText(/^الرابط/), "/teachers");
    expect(screen.getByRole("button", { name: "نشر الإعلان" })).toBeDisabled();
    await userEvent.type(screen.getByLabelText("نص الزر"), "تصفّح");
    expect(screen.getByRole("button", { name: "نشر الإعلان" })).toBeEnabled();
  });

  it("edits with PUT, toggles off, and deletes after confirmation", async () => {
    renderIt();
    await screen.findByText("عرض قائم");
    await userEvent.click(screen.getByRole("button", { name: "تعديل" }));
    expect(screen.getByLabelText("العنوان")).toHaveValue("عرض قائم");
    await userEvent.click(screen.getByRole("button", { name: "حفظ التعديل" }));
    await waitFor(() => expect(calls("PUT")).toHaveLength(1));
    expect(String(calls("PUT")[0][0])).toContain("/admin/announcements/x1");

    await userEvent.click(screen.getByRole("button", { name: "إيقاف" }));
    await waitFor(() => expect(calls("PUT")).toHaveLength(2));
    expect(JSON.parse(String(calls("PUT")[1][1].body)).isActive).toBe(false);

    await userEvent.click(screen.getByRole("button", { name: "حذف" }));
    await waitFor(() => expect(calls("DELETE")).toHaveLength(1));
  });
});
