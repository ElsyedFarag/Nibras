import { render, screen } from "@testing-library/react";
import { describe, expect, it } from "vitest";
import { BrandedQr } from "../brandedQr";

describe("Branded QR", () => {
  it("draws the code with the logo, the caption and a download button", () => {
    const { container } = render(<BrandedQr value="https://nibras.test/teachers/0b1c2d3e-0000-4000-8000-123456789abc" label="باركود" />);
    expect(screen.getByRole("img", { name: "باركود" })).toBeInTheDocument();
    expect(container.querySelectorAll("rect").length).toBeGreaterThan(100); // وحدات
    expect(container.querySelector("text")?.textContent).toBe("نبراس");
    expect(screen.getByRole("button", { name: /تنزيل/ })).toBeInTheDocument();
  });
  it("keeps the center clear for the logo", () => {
    const { container } = render(<BrandedQr value="https://nibras.test/teachers/abc" label="x" />);
    const vb = container.querySelector("svg")!.getAttribute("viewBox")!.split(" ").map(Number);
    const mid = (vb[2]) / 2;
    const near = [...container.querySelectorAll("rect")].filter(r => r.getAttribute("rx") === "0.3")
      .some(r => Math.abs(Number(r.getAttribute("x")) - mid) < 1 && Math.abs(Number(r.getAttribute("y")) - mid) < 1);
    expect(near).toBe(false);
  });
});
