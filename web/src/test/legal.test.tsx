import { render, screen } from "@testing-library/react";
import { MemoryRouter } from "react-router-dom";
import { describe, expect, it } from "vitest";
import { Policies, PrivacyPolicy, Terms } from "../pages/Legal";

describe("Legal pages", () => {
  it.each([
    ["شروط الاستخدام", <Terms key="t" />],
    ["سياسة الخصوصية", <PrivacyPolicy key="p" />],
    ["الإلغاء والاسترداد والنزاعات", <Policies key="c" />]
  ])("shows %s with the draft notice", (title, el) => {
    render(<MemoryRouter>{el}</MemoryRouter>);
    expect(screen.getByRole("heading", { level: 1, name: title })).toBeInTheDocument();
    expect(screen.getByRole("note")).toHaveTextContent("المراجعة القانونية");
  });
});
