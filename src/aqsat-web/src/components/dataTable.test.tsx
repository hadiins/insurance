// @vitest-environment jsdom
import { afterEach, describe, expect, it, vi } from "vitest";
import { cleanup, fireEvent, render, screen } from "@testing-library/react";
import { DataTable, type DataTableColumn } from "./DataTable";

afterEach(cleanup);

interface Row {
  id: string;
  name: string;
}

const columns: DataTableColumn<Row>[] = [{ header: "نام", cell: (row) => row.name }];
const rowKey = (row: Row) => row.id;

describe("DataTable loading / empty / error triad (CLAUDE.md rule 16)", () => {
  it("shows the skeleton while rows are not loaded", () => {
    render(<DataTable rows={null} columns={columns} rowKey={rowKey} />);

    expect(screen.getByRole("status", { name: "در حال بارگذاری" })).toBeTruthy();
    expect(screen.queryByRole("alert")).toBeNull();
  });

  it("error wins over rows and retries", () => {
    const onRetry = vi.fn();
    render(<DataTable rows={[]} columns={columns} rowKey={rowKey} error="ارتباط با سرور برقرار نشد." onRetry={onRetry} />);

    expect(screen.getByText("ارتباط با سرور برقرار نشد.")).toBeTruthy();
    fireEvent.click(screen.getByRole("button", { name: "تلاش دوباره" }));
    expect(onRetry).toHaveBeenCalledOnce();
  });

  it("empty renders the caller's empty state, not a blank table", () => {
    render(<DataTable rows={[]} columns={columns} rowKey={rowKey} empty={<div>هیچ مشتری‌ای ثبت نشده است.</div>} />);

    expect(screen.getByText("هیچ مشتری‌ای ثبت نشده است.")).toBeTruthy();
    expect(screen.queryByRole("table")).toBeNull();
  });

  it("renders rows and reports a row click", () => {
    const onClick = vi.fn();
    render(
      <DataTable
        rows={[{ id: "1", name: "مشتری الف" }]}
        columns={columns}
        rowKey={rowKey}
        onRowClick={onClick}
      />,
    );

    fireEvent.click(screen.getByText("مشتری الف"));
    expect(onClick).toHaveBeenCalledWith({ id: "1", name: "مشتری الف" });
  });

  it("shows the count label even when the list is empty", () => {
    render(<DataTable rows={[]} columns={columns} rowKey={rowKey} countLabel="۰ مشتری" />);

    expect(screen.getByText("۰ مشتری")).toBeTruthy();
  });
});
