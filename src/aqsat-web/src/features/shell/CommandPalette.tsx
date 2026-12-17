import { useEffect, useRef, useState } from "react";
import { useTabsStore } from "../../app/store/tabsStore";
import { useAuthStore } from "../../app/store/authStore";
import { api } from "../../lib/api";
import { fa, money } from "../../lib/persian";
import { toJalaliDisplay } from "../../lib/jalali";

interface CustomerHit {
  id: string;
  fullName: string;
  mobile: string | null;
  policyCount: number;
}

interface PolicyHit {
  id: string;
  policyNumber: string;
  customerFullName: string;
  insuranceLineNameFa: string;
}

interface InstallmentHit {
  installmentId: string;
  policyId: string;
  policyNumber: string;
  customerFullName: string;
  seqNo: number;
  dueDate: string;
  balance: number;
  urgency: string;
}

type Hit =
  | { kind: "customer"; id: string; title: string; sub: string }
  | { kind: "policy"; id: string; title: string; sub: string }
  | {
      kind: "installment";
      id: string;
      policyId: string;
      policyNumber: string;
      title: string;
      sub: string;
    };

const MAX_PER_KIND = 6;

/** Ctrl+K global search: one box over customers (name / mobile / national ID, via the existing
 * /customers?search=) and policies (number / customer, via /policies?search=). Reuses the list
 * endpoints, so agency scoping and permissions are exactly what those pages already enforce. */
export function CommandPalette() {
  const [open, setOpen] = useState(false);
  const [query, setQuery] = useState("");
  const [hits, setHits] = useState<Hit[]>([]);
  const [active, setActive] = useState(0);
  const [loading, setLoading] = useState(false);
  const inputRef = useRef<HTMLInputElement>(null);
  const openTab = useTabsStore((s) => s.openTab);
  const permissions = useAuthStore((s) => s.user?.permissions ?? []);
  const canReadPolicies = permissions.includes("Policy.Read") || permissions.includes("Platform.Owner");

  useEffect(() => {
    function onKeyDown(e: KeyboardEvent) {
      if ((e.ctrlKey || e.metaKey) && (e.key === "k" || e.key === "K" || e.code === "KeyK")) {
        e.preventDefault();
        setOpen((currentlyOpen) => {
          const nextOpen = !currentlyOpen;
          if (nextOpen) {
            setQuery("");
            setHits([]);
            setActive(0);
            window.setTimeout(() => inputRef.current?.focus(), 0);
          }
          return nextOpen;
        });
      } else if (e.key === "Escape") {
        setOpen(false);
      }
    }
    window.addEventListener("keydown", onKeyDown);
    return () => window.removeEventListener("keydown", onKeyDown);
  }, []);


  useEffect(() => {
    const q = query.trim();
    if (!open || q.length < 2 || !canReadPolicies) {
      return;
    }
    let cancelled = false;
    const timer = setTimeout(async () => {
      setLoading(true);
      const enc = encodeURIComponent(q);
      const [customers, policies, installments] = await Promise.all([
        api.get<CustomerHit[]>(`/customers?search=${enc}`).catch(() => [] as CustomerHit[]),
        api.get<PolicyHit[]>(`/policies?search=${enc}`).catch(() => [] as PolicyHit[]),
        api.get<InstallmentHit[]>(`/installments?search=${enc}`).catch(() => [] as InstallmentHit[]),
      ]);
      if (cancelled) return;
      setHits([
        ...customers.slice(0, MAX_PER_KIND).map<Hit>((c) => ({
          kind: "customer",
          id: c.id,
          title: c.fullName,
          sub: `${c.mobile ? fa(c.mobile) + " · " : ""}${fa(c.policyCount)} بیمه‌نامه`,
        })),
        ...policies.slice(0, MAX_PER_KIND).map<Hit>((p) => ({
          kind: "policy",
          id: p.id,
          title: fa(p.policyNumber),
          sub: `${p.customerFullName} · ${p.insuranceLineNameFa}`,
        })),
        ...installments.slice(0, MAX_PER_KIND).map<Hit>((i) => ({
          kind: "installment",
          id: i.installmentId,
          policyId: i.policyId,
          policyNumber: i.policyNumber,
          title: `قسط ${fa(i.seqNo)} — ${fa(i.policyNumber)}`,
          sub: `${i.customerFullName} · سررسید ${toJalaliDisplay(i.dueDate)} · مانده ${money(i.balance)}`,
        })),
      ]);
      setActive(0);
      setLoading(false);
    }, 250);
    return () => {
      cancelled = true;
      clearTimeout(timer);
    };
  }, [query, open, canReadPolicies]);

  function choose(hit: Hit) {
    setOpen(false);
    if (hit.kind === "installment") {
      openTab({
        navType: "policy-file",
        page: "policy-file",
        kind: "multi-record",
        recordId: hit.policyId,
        title: fa(hit.policyNumber),
        payload: { policyId: hit.policyId },
      });
    } else if (hit.kind === "customer") {
      openTab({
        navType: "customer-file",
        page: "customer-file",
        kind: "multi-record",
        recordId: hit.id,
        title: hit.title,
        payload: { customerId: hit.id },
      });
    } else {
      openTab({
        navType: "policy-file",
        page: "policy-file",
        kind: "multi-record",
        recordId: hit.id,
        title: hit.title,
        payload: { policyId: hit.id },
      });
    }
  }

  if (!open) return null;

  return (
    <div className="fixed inset-0 z-50 flex items-start justify-center overflow-y-auto bg-black/40 px-2 pt-[max(1rem,8vh)] pb-4 sm:px-4 sm:pt-[12vh]" onClick={() => setOpen(false)} role="presentation">
      <div
        className="w-full max-w-[560px] overflow-hidden rounded-(--r-lg) border border-(--edge) bg-(--pane) shadow-2xl"
        onClick={(e) => e.stopPropagation()}
      >
        <input
          ref={inputRef}
          value={query}
          onChange={(e) => setQuery(e.target.value)}
          onKeyDown={(e) => {
            if (e.key === "ArrowDown") {
              e.preventDefault();
              setActive((a) => Math.min(a + 1, hits.length - 1));
            } else if (e.key === "ArrowUp") {
              e.preventDefault();
              setActive((a) => Math.max(a - 1, 0));
            } else if (e.key === "Enter" && hits[active]) {
              e.preventDefault();
              choose(hits[active]);
            }
          }}
          placeholder="جستجوی مشتری، موبایل، کد ملی، شمارهٔ بیمه‌نامه یا قسط…"
          className="w-full border-b border-(--edge) bg-transparent px-4 py-3 text-[13.5px] text-(--ice) outline-none"
        />
        <div className="max-h-[50vh] overflow-y-auto py-1">
          {query.trim().length < 2 ? (
            <div className="px-4 py-3 text-[12px] text-(--ice-3)">حداقل دو حرف بنویسید · Enter برای باز کردن · Esc برای بستن</div>
          ) : loading && hits.length === 0 ? (
            <div className="px-4 py-3 text-[12px] text-(--ice-3)">در حال جستجو…</div>
          ) : hits.length === 0 ? (
            <div className="px-4 py-3 text-[12px] text-(--ice-3)">نتیجهای پیدا نشد.</div>
          ) : (
            hits.map((h, i) => (
              <button
                key={`${h.kind}:${h.id}`}
                type="button"
                onMouseEnter={() => setActive(i)}
                onClick={() => choose(h)}
                className={`flex w-full items-center gap-3 px-4 py-2 text-start ${i === active ? "bg-(--hov)" : ""}`}
              >
                <span className="w-14 flex-none text-[10.5px] text-(--ice-3)">
                  {h.kind === "customer" ? "مشتری" : h.kind === "policy" ? "بیمه‌نامه" : "قسط"}
                </span>
                <span className="min-w-0 flex-1">
                  <span className="block truncate text-[12.5px] font-semibold text-(--ice)">{h.title}</span>
                  <span className="block truncate text-[11px] text-(--ice-3)">{h.sub}</span>
                </span>
              </button>
            ))
          )}
        </div>
      </div>
    </div>
  );
}
