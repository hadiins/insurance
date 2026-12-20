import type { ReactNode } from "react";

const COLS = {
  1: "grid grid-cols-1 gap-3",
  2: "grid grid-cols-1 gap-3 sm:grid-cols-2",
  3: "grid grid-cols-1 gap-3 sm:grid-cols-2 lg:grid-cols-3",
  4: "grid grid-cols-1 gap-3 sm:grid-cols-2 lg:grid-cols-4",
} as const;

/** The standard field grid: one column on a phone, then the requested column count.
 * Pages used fourteen different grid-cols combinations before this. */
export function FormGrid({
  cols = 2,
  className = "",
  children,
}: {
  cols?: 1 | 2 | 3 | 4;
  className?: string;
  children: ReactNode;
}) {
  return <div className={`${COLS[cols]} ${className}`}>{children}</div>;
}

/** A field that spans the whole grid row: address, notes, or a wide money figure. */
export function FormRow({ className = "", children }: { className?: string; children: ReactNode }) {
  return <div className={`col-span-full ${className}`}>{children}</div>;
}
