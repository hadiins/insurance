/** One place for the widths every page and dialog shares, so a layout decision changes here
 * instead of in sixteen separate `max-w-[...]` literals. */
export const DIALOG_WIDTH = {
  sm: "max-w-[400px]",
  md: "max-w-[480px]",
  lg: "max-w-[640px]",
  xl: "max-w-[900px]",
  "2xl": "max-w-[1200px]",
} as const;

export type DialogSize = keyof typeof DIALOG_WIDTH;
