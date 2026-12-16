// @vitest-environment jsdom
import { useState } from "react";
import { afterEach, describe, expect, it } from "vitest";
import { cleanup, fireEvent, render, screen } from "@testing-library/react";
import { MoneyInput } from "./MoneyInput";

afterEach(cleanup);

function Harness({ seen }: { seen: string[] }) {
  const [value, setValue] = useState("");
  return (
    <MoneyInput
      value={value}
      onChange={(v) => {
        seen.push(v);
        setValue(v);
      }}
      placeholder="مبلغ"
    />
  );
}

function setup() {
  const seen: string[] = [];
  render(<Harness seen={seen} />);
  return { seen, input: screen.getByPlaceholderText("مبلغ") as HTMLInputElement };
}

describe("MoneyInput", () => {
  it("sends raw Latin digits while showing Persian digits grouped by ٬", () => {
    const { seen, input } = setup();

    fireEvent.change(input, { target: { value: "۱۲٬۵۰۰٬۰۰۰" } });

    expect(seen.at(-1)).toBe("12500000");
    expect(input.value).toBe("۱۲٬۵۰۰٬۰۰۰");
  });

  it("drops separators, Arabic-Indic digits and stray text instead of failing", () => {
    const { seen, input } = setup();

    fireEvent.change(input, { target: { value: "٣,٥٠٠ تومان" } });

    expect(seen.at(-1)).toBe("3500");
    expect(input.value).toBe("۳٬۵۰۰");
  });

  it("never produces a sign or a fraction", () => {
    const { seen, input } = setup();

    fireEvent.change(input, { target: { value: "-1200.5" } });

    expect(seen.at(-1)).toBe("12005");
  });

  it("clearing the field sends an empty string and shows nothing", () => {
    const { seen, input } = setup();

    fireEvent.change(input, { target: { value: "۵۰۰" } });
    fireEvent.change(input, { target: { value: "" } });

    expect(seen.at(-1)).toBe("");
    expect(input.value).toBe("");
  });

  it("asks for the numeric keypad", () => {
    const { input } = setup();

    expect(input.inputMode).toBe("numeric");
  });
});
