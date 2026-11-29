import { render, screen } from "@testing-library/react";
import { describe, expect, it } from "vitest";
import { captchaEnabled, useCaptcha } from "../captcha";

function Probe() {
  const c = useCaptcha();
  return <div>{c.widget}<span>{c.ready ? "ready" : "blocked"}</span></div>;
}

describe("captcha", () => {
  it("is disabled without a site key and never blocks the form", () => {
    expect(captchaEnabled).toBe(false);
    render(<Probe />);
    expect(screen.getByText("ready")).toBeInTheDocument();
    expect(document.querySelector(".captcha")).toBeNull();
  });
});
