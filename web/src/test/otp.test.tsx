import { render, screen } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { useState } from "react";
import { describe, expect, it } from "vitest";
import { digitsOnly, OtpInput } from "../otp";

function Harness() {
  const [v, setV] = useState("");
  return (<div><OtpInput value={v} onChange={setV} label="رمز التحقق" /><output data-testid="v">{v}</output></div>);
}
const value = () => screen.getByTestId("v").textContent;

describe("OtpInput", () => {
  it("has six boxes and accepts digits only, never more than six", async () => {
    render(<Harness />);
    expect(screen.getAllByRole("textbox")).toHaveLength(6);
    await userEvent.type(screen.getByLabelText("رمز التحقق"), "12ab-3 4٥6");
    expect(value()).toBe("123456");
    await userEvent.clear(screen.getAllByRole("textbox")[0]);
    await userEvent.click(screen.getAllByRole("textbox")[0]);
    await userEvent.paste("98765432109");
    expect(value()).toBe("987654");
  });

  it("distributes a pasted code across the boxes and drops non-digits", async () => {
    render(<Harness />);
    await userEvent.click(screen.getByLabelText("رمز التحقق"));
    await userEvent.paste(" 98-76 54 ");
    expect(value()).toBe("987654");
    expect(screen.getAllByRole("textbox").map(b => (b as HTMLInputElement).value).join("")).toBe("987654");
  });

  it("Backspace on an empty box removes the previous digit and steps back", async () => {
    render(<Harness />);
    await userEvent.type(screen.getByLabelText("رمز التحقق"), "123");
    expect(value()).toBe("123");
    await userEvent.keyboard("{Backspace}");
    expect(value()).toBe("12");
  });

  it("converts Arabic-Indic and Persian digits", () => {
    expect(digitsOnly("١٢٣٤٥٦")).toBe("123456");
    expect(digitsOnly("۱۲ab۳")).toBe("123");
  });
});
