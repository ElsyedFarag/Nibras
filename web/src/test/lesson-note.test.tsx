import { render, screen } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { LessonNoteSection } from "../pages/LessonNote";

const json = (status: number, body: unknown) =>
  new Response(JSON.stringify(body), { status, headers: { "Content-Type": "application/json" } });

describe("Lesson note", () => {
  const fetchMock = vi.fn();
  beforeEach(() => { vi.stubGlobal("fetch", fetchMock); fetchMock.mockReset(); });
  afterEach(() => vi.unstubAllGlobals());

  it("lets the teacher write the summary and homework with PUT", async () => {
    fetchMock.mockImplementation(async (_u: string, init?: RequestInit) =>
      init?.method === "PUT" ? json(200, { bookingId: "b1", summary: "x", homework: null, updatedAtUtc: "2030-01-01T10:00:00Z" }) : new Response(null, { status: 204 }));
    render(<LessonNoteSection bookingId="b1" canWrite />);
    const save = await screen.findByRole("button", { name: "حفظ الملخص" });
    expect(save).toBeDisabled();

    await userEvent.type(screen.getByLabelText(/ماذا درسنا/), "راجعنا المعادلات الخطية");
    await userEvent.type(screen.getByLabelText(/الواجب/), "حل التمارين 1-5");
    await userEvent.click(save);

    const call = fetchMock.mock.calls.find(c => c[1]?.method === "PUT");
    expect(String(call![0])).toBe("/api/v1/bookings/b1/lesson-note");
    expect(JSON.parse(call![1].body)).toEqual({ summary: "راجعنا المعادلات الخطية", homework: "حل التمارين 1-5" });
  });

  it("shows the student the note read-only, and nothing when none exists", async () => {
    fetchMock.mockResolvedValueOnce(json(200, { bookingId: "b1", summary: "راجعنا المعادلات", homework: "حل التمارين", updatedAtUtc: "2030-01-01T10:00:00Z" }));
    const { unmount } = render(<LessonNoteSection bookingId="b1" canWrite={false} />);
    expect(await screen.findByText("راجعنا المعادلات")).toBeInTheDocument();
    expect(screen.getByText(/حل التمارين/)).toBeInTheDocument();
    expect(screen.queryByRole("button")).toBeNull();
    unmount();

    fetchMock.mockResolvedValueOnce(new Response(null, { status: 204 }));
    const { container } = render(<LessonNoteSection bookingId="b2" canWrite={false} />);
    await vi.waitFor(() => expect(fetchMock).toHaveBeenCalledTimes(2));
    expect(container).toBeEmptyDOMElement();
  });
});
