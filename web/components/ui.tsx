"use client";

import Link from "next/link";
import { usePathname } from "next/navigation";
import { useCallback, useEffect, useLayoutEffect, useRef, useState } from "react";
import type { Explain, Money } from "@/lib/types";
import { api } from "@/lib/api";

const nav = [
  { group: "Position", items: [["/", "Home"], ["/today", "Today"], ["/money", "Map"], ["/transactions", "Transactions"]] as const },
  { group: "Plan", items: [["/goals", "Goals"], ["/budget", "Budget"], ["/accounts", "Accounts"], ["/household", "Household"]] as const },
  { group: "Wealth", items: [["/investments", "Investments"], ["/business", "Business"], ["/debt", "Debt & Loans"]] as const },
  { group: "Review", items: [["/reports", "Reports"], ["/settings", "Settings"], ["/guide", "User Guide"]] as const }
];

const tabs = [
  ["/", "Home"],
  ["/today", "Today"],
  ["/money", "Map"],
  ["/transactions", "Transactions"]
] as const;

const moreGroups = nav.filter((group) => group.group !== "Position");

function isActive(path: string, href: string) {
  return path === href;
}

export function Shell({ children }: { children: React.ReactNode }) {
  const path = usePathname();
  const [moreOpen, setMoreOpen] = useState(false);
  const moreActive = moreGroups.some((group) => group.items.some(([href]) => path === href));

  useEffect(() => {
    if (!moreOpen) return;
    const onKey = (e: KeyboardEvent) => { if (e.key === "Escape") setMoreOpen(false); };
    window.addEventListener("keydown", onKey);
    return () => window.removeEventListener("keydown", onKey);
  }, [moreOpen]);

  return (
    <div className="app-shell">
      <a href="#main-content" className="skip-link">Skip to main content</a>
      <header className="top-bar">
        <div className="brand">Finance OS</div>
      </header>
      <nav className="side" aria-label="Sidebar">
        <div className="brand">Finance OS</div>
        {nav.map((group) => (
          <div key={group.group}>
            <div className="group">{group.group}</div>
            {group.items.map(([href, label]) => (
              <Link key={href} href={href} className={isActive(path, href) ? "active" : ""}>{label}</Link>
            ))}
          </div>
        ))}
        <div style={{ marginTop: "auto", paddingTop: "1.5rem" }}>
          <button
            type="button"
            className="side-signout"
            onClick={async () => {
              try {
                await api.logout();
              } finally {
                window.location.href = "/login";
              }
            }}
          >
            Sign Out
          </button>
        </div>
      </nav>
      <main id="main-content" tabIndex={-1}>{children}</main>
      <nav className="bottom-nav" aria-label="Primary">
        {tabs.map(([href, label]) => (
          <Link key={href} href={href} className={isActive(path, href) ? "active" : ""} onClick={() => setMoreOpen(false)}>
            {label}
          </Link>
        ))}
        <button
          type="button"
          className={moreActive || moreOpen ? "active" : ""}
          aria-expanded={moreOpen}
          onClick={() => setMoreOpen((open) => !open)}
        >
          More
        </button>
      </nav>
      {moreOpen && (
        <div className="more-backdrop" onClick={() => setMoreOpen(false)}>
          <div className="more-sheet" role="dialog" aria-label="More screens" onClick={(event) => event.stopPropagation()}>
            <p className="lede">More</p>
            {moreGroups.map((group) => (
              <div key={group.group}>
                <div className="group">{group.group}</div>
                {group.items.map(([href, label]) => (
                  <Link key={href} href={href} className={isActive(path, href) ? "active" : ""} onClick={() => setMoreOpen(false)}>
                    {label}
                  </Link>
                ))}
              </div>
            ))}
            <div style={{ marginTop: "1.5rem", paddingTop: "1rem", borderTop: "1px solid var(--line)" }}>
              <button
                type="button"
                onClick={async () => {
                  try {
                    await api.logout();
                  } finally {
                    window.location.href = "/login";
                  }
                }}
                style={{
                  width: "100%",
                  minHeight: "44px",
                  display: "flex",
                  alignItems: "center",
                  justifyContent: "center",
                  background: "rgba(240, 90, 74, 0.12)",
                  border: "1px solid rgba(240, 90, 74, 0.3)",
                  borderRadius: "8px",
                  color: "var(--alert, #f05a4a)",
                  cursor: "pointer",
                  fontSize: "0.92rem",
                  fontWeight: 600,
                  padding: "10px 16px"
                }}
              >
                Sign Out
              </button>
            </div>
          </div>
        </div>
      )}
    </div>
  );
}

export function MoneyView({ money, large }: { money: Money; large?: boolean }) {
  const provenance = money.provenance ?? money.provenanceLabel ?? "unknown";
  return (
    <div style={{ minWidth: 0, width: "100%" }}>
      <div className={`figure${large ? " large" : ""}`}>{money.formatted}</div>
      <div style={{ display: "flex", flexWrap: "wrap", gap: "4px", alignItems: "center" }}>
        <span className={`badge ${provenance}`}>{provenance.replace("_", " ")}</span>
        {money.asOf && <span className="badge">as of {money.asOf}</span>}
        {money.note && <span className="badge" style={{ backgroundColor: "rgba(30, 224, 135, 0.15)", color: "#1ee087" }}>live ledger</span>}
      </div>
      {money.note && <p className="sentence" style={{ marginTop: 4, fontSize: "0.8rem", color: "var(--muted)" }}>{money.note}</p>}
      {money.needed && <p className="sentence" style={{ marginTop: 8 }}>{money.needed}</p>}
    </div>
  );
}

export function Reveal({ children, watch }: { children: React.ReactNode; watch: unknown }) {
  const ref = useRef<HTMLDivElement>(null);
  useLayoutEffect(() => {
    const node = ref.current;
    if (!node) return;
    const reduced = typeof window !== "undefined" && window.matchMedia?.("(prefers-reduced-motion: reduce)").matches;
    const go = () => node.scrollIntoView({ behavior: reduced ? "auto" : "smooth", block: "start" });
    go();
    const timer = window.setTimeout(go, 280);
    return () => window.clearTimeout(timer);
  }, [watch]);
  return <div ref={ref} className="reveal">{children}</div>;
}

export function Card({ title, children, headingLevel = "h2" }: { title: string; children: React.ReactNode; headingLevel?: "h2" | "h3" }) {
  const Heading = headingLevel;
  return (
    <section className="card">
      <Heading>{title}</Heading>
      {children}
    </section>
  );
}

export function useLoad<T>(loader: () => Promise<T>) {
  const [data, setData] = useState<T | null>(null);
  const [error, setError] = useState<string | null>(null);
  const reload = useCallback(async () => {
    try {
      setError(null);
      setData(await loader());
    } catch (err) {
      setError(err instanceof Error ? err.message : "Something went wrong.");
    }
  }, [loader]);
  useEffect(() => { void reload(); }, [reload]);
  return { data, error, reload };
}

export function ConfirmModal({
  open,
  title,
  message,
  confirmLabel = "Confirm",
  danger = false,
  busy = false,
  onConfirm,
  onCancel
}: {
  open: boolean;
  title: string;
  message: string;
  confirmLabel?: string;
  danger?: boolean;
  busy?: boolean;
  onConfirm: () => void;
  onCancel: () => void;
}) {
  useEffect(() => {
    if (!open) return;
    const onKey = (e: KeyboardEvent) => { if (e.key === "Escape" && !busy) onCancel(); };
    window.addEventListener("keydown", onKey);
    return () => window.removeEventListener("keydown", onKey);
  }, [open, busy, onCancel]);

  if (!open) return null;
  return (
    <div
      role="dialog"
      aria-modal="true"
      aria-label={title}
      onClick={() => { if (!busy) onCancel(); }}
      style={{
        position: "fixed",
        inset: 0,
        background: "rgba(0, 0, 0, 0.78)",
        display: "flex",
        alignItems: "center",
        justifyContent: "center",
        zIndex: 1000,
        padding: "1.25rem"
      }}
    >
      <div
        className="card stack"
        onClick={(e) => e.stopPropagation()}
        style={{
          maxWidth: "440px",
          width: "100%",
          borderColor: danger ? "rgba(240, 90, 74, 0.5)" : "var(--line)"
        }}
      >
        <h3 style={{ margin: 0, color: danger ? "var(--alert)" : "var(--ink)" }}>{title}</h3>
        <p className="sentence" style={{ margin: 0 }}>{message}</p>
        <div className="row" style={{ justifyContent: "flex-end", gap: "0.75rem", marginTop: "0.5rem" }}>
          <button type="button" className="btn ghost" disabled={busy} onClick={onCancel}>Cancel</button>
          <button type="button" className={`btn ${danger ? "warn" : ""}`} disabled={busy} onClick={onConfirm}>
            {busy ? "Working…" : confirmLabel}
          </button>
        </div>
      </div>
    </div>
  );
}

export function ExplainModal({ metric, onClose }: { metric: string; onClose: () => void }) {
  const [data, setData] = useState<Explain | null>(null);
  const [error, setError] = useState<string | null>(null);
  useEffect(() => {
    setData(null);
    setError(null);
    void api.explain(metric).then(setData).catch((err: Error) => setError(err.message));
  }, [metric]);
  return (
    <Reveal watch={`${metric}:${data?.sentence ?? error ?? "loading"}`}>
      <div className="card" style={{ marginTop: 16 }}>
        <div className="row">
          <h3 style={{ margin: 0 }}>How this was calculated</h3>
          <button className="btn ghost" onClick={onClose}>Close</button>
        </div>
        {error && <p className="error">{error}</p>}
        {!data && !error && <p className="lede">Working out the arithmetic…</p>}
        {data && (
          <>
            <p className="sentence">{data.sentence}</p>
            <p className="lede">{data.formula}</p>
            <table className="table">
              <tbody>
                {data.lines.map((line) => (
                  <tr key={line.label}>
                    <td>{line.label}</td>
                    <td>{line.amount.formatted}</td>
                    <td>{line.note}</td>
                  </tr>
                ))}
              </tbody>
            </table>
          </>
        )}
      </div>
    </Reveal>
  );
}
