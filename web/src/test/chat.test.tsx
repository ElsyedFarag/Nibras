import { render, screen } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { ChatSection, UnreadMessagesProvider } from "../pages/Chat";

const json = (status: number, body: unknown) =>
  new Response(JSON.stringify(body), { status, headers: { "Content-Type": "application/json" } });

describe("Booking chat", () => {
  const fetchMock = vi.fn();
  beforeEach(() => { vi.stubGlobal("fetch", fetchMock); fetchMock.mockReset(); });
  afterEach(() => vi.unstubAllGlobals());

  it("sends a trimmed message", async () => {
    fetchMock.mockImplementation(async (_u: string, init?: RequestInit) =>
      init?.method === "POST" ? json(201, {}) : json(200, [{ id: "m1", fromMe: false, senderRole: "Teacher", body: "أهلًا", createdAtUtc: "2030-01-01T10:00:00Z" }]));
    render(<ChatSection bookingId="b1" status="Confirmed" />);
    await userEvent.click(screen.getByRole("button", { name: "المحادثة" }));
    expect(await screen.findByText("أهلًا")).toBeInTheDocument();
    await userEvent.type(screen.getByLabelText("رسالتك"), "  مرحبًا  ");
    await userEvent.click(screen.getByRole("button", { name: "إرسال" }));
    const call = fetchMock.mock.calls.find(c => String(c[0]).endsWith("/bookings/b1/messages") && c[1]?.method === "POST");
    expect(JSON.parse(call![1].body)).toEqual({ body: "مرحبًا" });
  });

  it("is read-only once the booking is completed", async () => {
    fetchMock.mockResolvedValue(json(200, []));
    render(<ChatSection bookingId="b1" status="Completed" />);
    await userEvent.click(screen.getByRole("button", { name: "المحادثة" }));
    expect(await screen.findByText(/المحادثة مغلقة/)).toBeInTheDocument();
    expect(screen.queryByLabelText("رسالتك")).toBeNull();
  });

  it("marks the other party's messages read when the chat is shown", async () => {
    fetchMock.mockImplementation(async (_u: string, init?: RequestInit) =>
      init?.method === "POST" ? json(200, { message: "تم." }) : json(200, [{ id: "m1", fromMe: false, senderRole: "Teacher", body: "أهلًا", createdAtUtc: "2030-01-01T10:00:00Z" }]));
    render(<ChatSection bookingId="b1" status="Confirmed" />);
    await userEvent.click(screen.getByRole("button", { name: "المحادثة" }));
    expect(await screen.findByText("أهلًا")).toBeInTheDocument();
    await vi.waitFor(() => expect(fetchMock.mock.calls.some(c => String(c[0]).endsWith("/bookings/b1/messages/read") && c[1]?.method === "POST")).toBe(true));
  });

  it("shows an unread badge on the chat button from the shared counter", async () => {
    fetchMock.mockImplementation(async (u: string) =>
      String(u).endsWith("/me/unread-messages") ? json(200, [{ bookingId: "b1", count: 3 }]) : json(200, []));
    render(<UnreadMessagesProvider><ChatSection bookingId="b1" status="Confirmed" /><ChatSection bookingId="b2" status="Confirmed" /></UnreadMessagesProvider>);
    expect(await screen.findByLabelText("3 رسالة غير مقروءة")).toBeInTheDocument();
    expect(screen.queryAllByLabelText(/رسالة غير مقروءة/)).toHaveLength(1);
  });
});
