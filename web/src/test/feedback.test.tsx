import { act, render, screen, waitFor, within } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { useState } from "react";
import { beforeEach, describe, expect, it } from "vitest";
import { FeedbackProvider, useFeedback } from "../feedback";
import { setSoundEnabled, soundEnabled } from "../sound";

function Harness() {
  const fb = useFeedback();
  const [answer, setAnswer] = useState("");
  return (
    <div>
      <button onClick={() => fb.success("تم الحفظ")}>نجاح</button>
      <button onClick={() => fb.error("تعذر الحفظ")}>خطأ</button>
      <button onClick={async () => setAnswer((await fb.confirm({ title: "حذف؟", message: "لا رجعة", tone: "danger" })) ? "نعم" : "لا")}>اسأل</button>
      <button onClick={() => fb.setSoundOn(false)}>اكتم</button>
      <output>{answer}</output>
    </div>
  );
}

describe("Feedback (toasts and confirm dialogs)", () => {
  beforeEach(() => { try { localStorage.clear(); } catch { /* غير متاح */ } });

  it("shows a status toast and an alert toast for errors, and closes on demand", async () => {
    render(<FeedbackProvider><Harness /></FeedbackProvider>);
    await userEvent.click(screen.getByRole("button", { name: "نجاح" }));
    // نحصر البحث في حاوية التنبيهات (عنصر <output> في الاختبار نفسه له الدور status أيضًا)
    const box = await screen.findByLabelText("التنبيهات");
    expect(await within(box).findByRole("status")).toHaveTextContent("تم الحفظ");
    await userEvent.click(screen.getByRole("button", { name: "خطأ" }));
    expect(await within(box).findByRole("alert")).toHaveTextContent("تعذر الحفظ");
    await userEvent.click(screen.getAllByRole("button", { name: "إغلاق التنبيه" })[0]);
    await waitFor(() => expect(screen.queryByText("تم الحفظ")).toBeNull());
  });

  it("confirm resolves false on cancel, true on confirm, false on Escape", async () => {
    render(<FeedbackProvider><Harness /></FeedbackProvider>);

    await userEvent.click(screen.getByRole("button", { name: "اسأل" }));
    const dlg = await screen.findByRole("alertdialog");
    expect(dlg).toHaveTextContent("حذف؟");
    await userEvent.click(screen.getByRole("button", { name: "تراجع" }));
    expect(await screen.findByText("لا")).toBeInTheDocument();
    expect(screen.queryByRole("alertdialog")).toBeNull();

    await userEvent.click(screen.getByRole("button", { name: "اسأل" }));
    await userEvent.click(await screen.findByRole("button", { name: "تأكيد" }));
    expect(await screen.findByText("نعم")).toBeInTheDocument();

    await userEvent.click(screen.getByRole("button", { name: "اسأل" }));
    await screen.findByRole("alertdialog");
    await act(async () => { await userEvent.keyboard("{Escape}"); });
    expect(await screen.findByText("لا")).toBeInTheDocument();
  });

  it("without a provider, confirm answers yes so flows are not blocked", async () => {
    render(<Harness />);
    await userEvent.click(screen.getByRole("button", { name: "اسأل" }));
    expect(await screen.findByText("نعم")).toBeInTheDocument();
  });

  it("remembers the muted preference", async () => {
    render(<FeedbackProvider><Harness /></FeedbackProvider>);
    expect(soundEnabled()).toBe(true);
    await userEvent.click(screen.getByRole("button", { name: "اكتم" }));
    expect(soundEnabled()).toBe(false);
    setSoundEnabled(true);
    expect(soundEnabled()).toBe(true);
  });
});
