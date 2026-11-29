import { render, screen } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { MemoryRouter } from "react-router-dom";
import { beforeEach, describe, expect, it, vi } from "vitest";
import { Login } from "../pages/Auth";
import { formatMoney, bookingStatusAr } from "../labels";

const login = vi.fn();
vi.mock("../auth", () => ({ useAuth: () => ({ login }), isCustomer: () => true }));

describe("Login page", () => {
  beforeEach(() => login.mockReset());

  it("submits trimmed identifier and password", async () => {
    login.mockResolvedValue(undefined);
    render(<MemoryRouter><Login /></MemoryRouter>);
    await userEvent.type(screen.getByLabelText(/الجوال أو البريد/), "  +966500000000 ");
    await userEvent.type(screen.getByLabelText("كلمة المرور"), "Passw0rd123");
    await userEvent.click(screen.getByRole("button", { name: "تسجيل الدخول" }));
    expect(login).toHaveBeenCalledWith("+966500000000", "Passw0rd123");
  });
});

describe("labels", () => {
  it("covers every booking status in Arabic", () => {
    expect(Object.keys(bookingStatusAr)).toHaveLength(9);
  });
  it("formats SAR", () => {
    // ar-SA يعرض الأرقام هندية (١٥٠)، فنحوّلها قبل المقارنة
    const western = formatMoney(150).replace(/[٠-٩]/g, d => String("٠١٢٣٤٥٦٧٨٩".indexOf(d)));
    expect(western).toContain("150");
  });
});
