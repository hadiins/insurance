import type { ReactNode } from "react";
import { Table, Td, Th, Tr } from "./Table";
import { EmptyState } from "./EmptyState";
import { ErrorState } from "./ErrorState";
import { SkeletonRows } from "./Skeleton";

export interface DataTableColumn<T> {
  header?: ReactNode;
  cell: (row: T) => ReactNode;
  className?: string;
  headerClassName?: string;
}

/** A list table that owns the loading/empty/error triad CLAUDE.md rule 16 requires, so no page
 * can render a blank table with no explanation: skeleton while loading, ErrorState (with retry)
 * on failure, the caller's EmptyState when there are no rows, and only then the rows. */
export function DataTable<T>({
  rows,
  columns,
  rowKey,
  isLoading = false,
  error = null,
  onRetry,
  empty,
  onRowClick,
  countLabel,
  skeletonRows = 5,
  className = "",
}: {
  /** `null` means "not loaded yet" and renders the skeleton. */
  rows: readonly T[] | null;
  columns: readonly DataTableColumn<T>[];
  rowKey: (row: T) => string;
  isLoading?: boolean;
  error?: string | null;
  onRetry?: () => void;
  empty?: ReactNode;
  onRowClick?: (row: T) => void;
  countLabel?: ReactNode;
  skeletonRows?: number;
  className?: string;
}) {
  if (error) return <ErrorState description={error} onRetry={onRetry} />;
  if (isLoading || rows === null) return <SkeletonRows rows={skeletonRows} cols={Math.min(columns.length, 5)} />;

  return (
    <div className={className}>
      {countLabel !== undefined && <div className="mb-2 text-[11.5px] text-(--ice-3)">{countLabel}</div>}
      {rows.length === 0 ? (
        (empty ?? <EmptyState title="موردی یافت نشد." />)
      ) : (
        <Table>
          <thead>
            <tr>
              {columns.map((column, index) => (
                <Th key={index} className={column.headerClassName}>
                  {column.header}
                </Th>
              ))}
            </tr>
          </thead>
          <tbody>
            {rows.map((row) => (
              <Tr key={rowKey(row)} onClick={onRowClick ? () => onRowClick(row) : undefined}>
                {columns.map((column, index) => (
                  <Td key={index} className={column.className}>
                    {column.cell(row)}
                  </Td>
                ))}
              </Tr>
            ))}
          </tbody>
        </Table>
      )}
    </div>
  );
}
