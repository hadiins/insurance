// @vitest-environment jsdom
import { afterEach, describe, expect, it, vi } from "vitest";
import { cleanup, fireEvent, render, screen } from "@testing-library/react";
import { ReceiptIcon } from "@phosphor-icons/react";
import { EmptyState } from "./EmptyState";
import { ErrorBanner, ErrorState } from "./ErrorState";
import { SkeletonRows } from "./Skeleton";

afterEach(cleanup);

describe("loading / empty / error triad (CLAUDE.md rule 16)", () => {
  it("loading announces a status and is neither an alert nor an empty list", () => {
    render(<SkeletonRows rows={3} cols={2} />);

    expect(screen.getByRole("status", { name: "در حال بارگذاری" })).toBeTruthy();
    expect(screen.queryByRole("alert")).toBeNull();
    expect(screen.queryByText("موردی یافت نشد")).toBeNull();
  });

  it("error states the failure in Persian and retries", () => {
    const onRetry = vi.fn();
    render(<ErrorState description="ارتباط با سرور برقرار نشد." onRetry={onRetry} />);

    expect(screen.getByText("بارگذاری اطلاعات ناموفق بود")).toBeTruthy();
    expect(screen.getByText("ارتباط با سرور برقرار نشد.")).toBeTruthy();
    fireEvent.click(screen.getByRole("button", { name: "تلاش دوباره" }));
    expect(onRetry).toHaveBeenCalledOnce();
  });

  it("error without a retry handler offers no dead button", () => {
    render(<ErrorState />);

    expect(screen.queryByRole("button")).toBeNull();
  });

  it("inline error renders nothing without a message and an alert with one", () => {
    const { container, rerender } = render(<ErrorBanner message={null} />);
    expect(container.innerHTML).toBe("");

    rerender(<ErrorBanner message="ثبت پرداخت ناموفق بود." />);
    expect(screen.getByRole("alert").textContent).toContain("ثبت پرداخت ناموفق بود.");
  });

  it("empty state explains itself and runs its action", () => {
    const onClick = vi.fn();
    render(
      <EmptyState
        icon={ReceiptIcon}
        title="موردی یافت نشد"
        description="هیچ قسطی با این فیلترها مطابقت ندارد."
        action={{ label: "پاک کردن فیلترها", onClick }}
      />,
    );

    expect(screen.getByText("موردی یافت نشد")).toBeTruthy();
    expect(screen.getByText("هیچ قسطی با این فیلترها مطابقت ندارد.")).toBeTruthy();
    expect(screen.queryByRole("alert")).toBeNull();
    fireEvent.click(screen.getByRole("button", { name: "پاک کردن فیلترها" }));
    expect(onClick).toHaveBeenCalledOnce();
  });
});
