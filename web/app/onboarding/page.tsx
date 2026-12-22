"use client";

import { useEffect, useState } from "react";
import { useRouter } from "next/navigation";
import { api } from "@/lib/api";
import { useBaseCurrency } from "@/components/currency-context";
import { POPULAR_CURRENCIES } from "@/lib/currency";
import type { AuthStatus, OnboardingTemplate } from "@/lib/types";

export default function OnboardingPage() {
  const router = useRouter();
  const { setBaseCurrency } = useBaseCurrency();
  const [status, setStatus] = useState<AuthStatus | null>(null);
  const [templates, setTemplates] = useState<OnboardingTemplate[]>([]);
  const [loading, setLoading] = useState(true);
  const [submitting, setSubmitting] = useState(false);
  const [error, setError] = useState<string | null>(null);

  const [selectedCurrency, setSelectedCurrency] = useState("USD");
  const [customCurrency, setCustomCurrency] = useState("");
  const [selectedTemplate, setSelectedTemplate] = useState("zero_based");
  const [accountName, setAccountName] = useState("Primary Checking");
  const [initialBalance, setInitialBalance] = useState("0");

  useEffect(() => {
    void api.me()
      .then((me) => {
        setStatus(me);
        if (!me.authenticated) {
          router.replace("/login");
          return;
        }
        if (me.onboardingCompleted) {
          router.replace("/");
          return;
        }
        if (me.baseCurrency) {
          setSelectedCurrency(me.baseCurrency);
        }
        return api.onboardingTemplates();
      })
      .then((tmpl) => {
        if (tmpl) setTemplates(tmpl);
      })
      .catch((err) => {
        setError(err instanceof Error ? err.message : "Failed to load onboarding options.");
      })
      .finally(() => setLoading(false));
  }, [router]);

  const effectiveCurrency = (customCurrency.trim() || selectedCurrency).toUpperCase();

  async function handleComplete() {
    setError(null);
    setSubmitting(true);
    try {
      const balanceNum = parseFloat(initialBalance) || 0;
      const res = await api.applyOnboarding({
        templateKey: selectedTemplate,
        baseCurrency: effectiveCurrency,
        primaryAccountName: accountName,
        initialBalance: balanceNum
      });
      if (res?.baseCurrency) setBaseCurrency(res.baseCurrency);
      router.replace("/budget");
    } catch (err) {
      setError(err instanceof Error ? err.message : "Failed to apply configuration.");
      setSubmitting(false);
    }
  }

  if (loading) {
    return (
      <div style={{ minHeight: "100vh", display: "flex", alignItems: "center", justifyContent: "center" }}>
        <p className="lede">Preparing your financial workspace…</p>
      </div>
    );
  }

  return (
    <div style={{ minHeight: "100vh", padding: "2.5rem 1rem", background: "var(--paper)", color: "var(--ink)" }}>
      <div style={{ maxWidth: "760px", margin: "0 auto" }} className="stack">
        <header style={{ textAlign: "center", marginBottom: "1.5rem" }}>
          <h1 style={{ fontSize: "2rem", fontWeight: 700, letterSpacing: "-0.03em" }}>
            Initialize Your Financial OS
          </h1>
          <p className="lede" style={{ marginTop: "0.5rem", marginInline: "auto" }}>
            Welcome, {status?.displayName ?? "there"}! Configure your base currency, budgeting framework, and starting account.
          </p>
        </header>

        {error && <p className="error">{error}</p>}

        <section className="card stack" style={{ padding: "1.5rem" }}>
          <h2 style={{ fontSize: "1.15rem", fontWeight: 600, margin: 0 }}>1. Choose Your Base Currency</h2>
          <p className="lede" style={{ fontSize: "0.88rem", margin: 0 }}>
            Net worth, budgets, and reports will aggregate in this currency. Any ISO-4217 currency code is supported.
          </p>
          <div style={{ display: "grid", gridTemplateColumns: "repeat(auto-fit, minmax(120px, 1fr))", gap: "0.6rem", marginTop: "0.5rem" }}>
            {POPULAR_CURRENCIES.slice(0, 12).map((c) => {
              const active = !customCurrency.trim() && selectedCurrency === c.code;
              return (
                <button
                  key={c.code}
                  type="button"
                  onClick={() => { setSelectedCurrency(c.code); setCustomCurrency(""); }}
                  style={{
                    padding: "0.75rem",
                    borderRadius: "8px",
                    border: active ? "2px solid var(--accent)" : "1px solid var(--line)",
                    background: active ? "var(--accent-soft)" : "rgba(255,255,255,0.03)",
                    color: "var(--ink)",
                    textAlign: "center",
                    cursor: "pointer"
                  }}
                >
                  <div style={{ fontSize: "1.15rem", fontWeight: 700 }}>{c.symbol} {c.code}</div>
                  <div style={{ fontSize: "0.74rem", color: "var(--muted)", marginTop: "0.15rem" }}>{c.name}</div>
                </button>
              );
            })}
          </div>
          <div style={{ marginTop: "0.5rem", maxWidth: "280px" }}>
            <label style={{ display: "block", fontSize: "0.8rem", color: "var(--muted)", marginBottom: "0.3rem" }}>
              Or enter another ISO-4217 code (e.g. SEK, PLN, AED, BRL)
            </label>
            <input
              type="text"
              maxLength={5}
              placeholder="e.g. SEK"
              value={customCurrency}
              onChange={(e) => setCustomCurrency(e.target.value.toUpperCase())}
            />
          </div>
        </section>

        <section className="card stack" style={{ padding: "1.5rem" }}>
          <h2 style={{ fontSize: "1.15rem", fontWeight: 600, margin: 0 }}>2. Select Your Financial Framework</h2>
          <p className="lede" style={{ fontSize: "0.88rem", margin: 0 }}>
            Choose an archetype to initialize your starting accounts, envelopes, and monthly budget plan.
          </p>
          <div style={{ display: "grid", gap: "0.85rem", marginTop: "0.5rem" }}>
            {templates.map((t) => {
              const active = selectedTemplate === t.key;
              return (
                <div
                  key={t.key}
                  onClick={() => setSelectedTemplate(t.key)}
                  role="button"
                  tabIndex={0}
                  onKeyDown={(e) => { if (e.key === "Enter" || e.key === " ") setSelectedTemplate(t.key); }}
                  style={{
                    padding: "1rem 1.25rem",
                    borderRadius: "8px",
                    border: active ? "2px solid var(--accent)" : "1px solid var(--line)",
                    background: active ? "var(--accent-soft)" : "rgba(255,255,255,0.02)",
                    cursor: "pointer"
                  }}
                >
                  <div style={{ display: "flex", justifyContent: "space-between", alignItems: "center" }}>
                    <div style={{ fontWeight: 600, fontSize: "1.05rem" }}>{t.name}</div>
                    {active && <span className="badge confirmed">SELECTED</span>}
                  </div>
                  <div style={{ fontSize: "0.88rem", color: "var(--accent)", marginTop: "0.25rem", fontWeight: 500 }}>{t.tagline}</div>
                  <div style={{ fontSize: "0.82rem", color: "var(--muted)", marginTop: "0.4rem" }}>{t.description}</div>
                  <div style={{ display: "flex", flexWrap: "wrap", gap: "0.4rem", marginTop: "0.6rem" }}>
                    {t.initialEnvelopes.map((env, i) => (
                      <span key={i} className="badge">{env}</span>
                    ))}
                  </div>
                </div>
              );
            })}
          </div>
        </section>

        <section className="card stack" style={{ padding: "1.5rem" }}>
          <h2 style={{ fontSize: "1.15rem", fontWeight: 600, margin: 0 }}>3. Primary Account Setup</h2>
          <p className="lede" style={{ fontSize: "0.88rem", margin: 0 }}>
            Name your main operating account and enter its current verified balance.
          </p>
          <div className="grid two" style={{ gap: "1rem", marginTop: "0.5rem" }}>
            <label>
              Account Name
              <input
                type="text"
                value={accountName}
                onChange={(e) => setAccountName(e.target.value)}
                placeholder="e.g. Chase Checking, Barclays, Revolut"
              />
            </label>
            <label>
              Starting Balance ({effectiveCurrency})
              <input
                type="number"
                step="0.01"
                value={initialBalance}
                onChange={(e) => setInitialBalance(e.target.value)}
                placeholder="0.00"
              />
            </label>
          </div>
        </section>

        <div style={{ textAlign: "center", marginTop: "1rem" }}>
          <button
            type="button"
            className="btn"
            disabled={submitting}
            onClick={handleComplete}
            style={{ padding: "1rem 2.5rem", fontSize: "1.05rem", fontWeight: 700 }}
          >
            {submitting ? "Building Your Financial OS…" : "Launch My Financial OS →"}
          </button>
        </div>
      </div>
    </div>
  );
}
