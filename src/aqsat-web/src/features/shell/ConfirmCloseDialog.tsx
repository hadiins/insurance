import { useTabsStore } from "../../app/store/tabsStore";
import { FormDialog } from "../../components/FormDialog";

export function ConfirmCloseDialog() {
  const pendingCloseKey = useTabsStore((s) => s.pendingCloseKey);
  const confirmClose = useTabsStore((s) => s.confirmClose);
  const cancelClose = useTabsStore((s) => s.cancelClose);

  return (
    <FormDialog
      open={pendingCloseKey !== null}
      onOpenChange={(open) => !open && cancelClose()}
      title="کار ذخیرهنشده دارید"
      description="این تب تغییرات ذخیرهنشده دارد. اگر ببندید، اطلاعات از دست میرود."
      size="sm"
      footer={
        <>
          <button
            type="button"
            onClick={cancelClose}
            className="rounded-(--r) border border-(--mint) bg-(--mint) px-4 py-2 text-[12.5px] font-semibold text-(--on-mint) shadow-[var(--gl-mint)] transition-colors hover:brightness-105"
          >
            برگرد و ذخیره کن
          </button>
          <button
            type="button"
            onClick={confirmClose}
            className="rounded-(--r) border border-(--edge-2) bg-(--btn-bg) px-4 py-2 text-[12.5px] font-semibold text-(--ice-2) transition-colors hover:bg-(--btn-hov) hover:text-(--ice)"
          >
            بستن بدون ذخیره
          </button>
        </>
      }
    >
      <></>
    </FormDialog>
  );
}
