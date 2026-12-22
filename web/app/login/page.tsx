"use client";

import { FormEvent, useEffect, useState } from "react";
import { useRouter } from "next/navigation";
import { api } from "@/lib/api";
import { useBaseCurrency } from "@/components/currency-context";
import { POPULAR_CURRENCIES } from "@/lib/currency";
import type { AuthStatus } from "@/lib/types";

export default function LoginPage() {
  const router = useRouter();
  const { setBaseCurrency } = useBaseCurrency();
  const [status, setStatus] = useState<AuthStatus | null>(null);
  const [mode, setMode] = useState<"login" | "register">("login");
  const [nextPath, setNextPath] = useState<string | null>(null);

  const [name, setName] = useState("");
  const [email, setEmail] = useState("");
  const [password, setPassword] = useState("");
  const [baseCurrency, setSelectedBaseCurrency] = useState("USD");
  const [archetype, setArchetype] = useState("zero_based");

  const [error, setError] = useState<string | null>(null);
  const [loading, setLoading] = useState(false);

  useEffect(() => {
    let targetNext: string | null = null;
    if (typeof window !== "undefined") {
      const params = new URLSearchParams(window.location.search);
      const rawNext = params.get("next");
      if (rawNext && rawNext.startsWith("/") && !rawNext.startsWith("//")) {
        targetNext = rawNext;
        setNextPath(rawNext);
      }
    }

    void api.me().then((me: AuthStatus) => {
      setStatus(me);
      if (me.authenticated) {
        if (me.baseCurrency) setBaseCurrency(me.baseCurrency);
        if (targetNext) {
          router.replace(targetNext);
        } else if (!me.onboardingCompleted) {
          router.replace("/onboarding");
        } else {
          router.replace("/");
        }
      } else if (me.needsSetup) {
        setMode("register");
      }
    });
  }, [router, setBaseCurrency]);

  async function submit(event: FormEvent) {
    event.preventDefault();
    setError(null);
    setLoading(true);

    try {
      let res: AuthStatus | undefined;
      if (status?.needsSetup) {
        res = await api.setup({
          displayName: name || "User",
          email,
          password,
          baseCurrency,
          archetype
        });
      } else if (mode === "register") {
        res = await api.register({
          displayName: name || "User",
          email,
          password,
          baseCurrency,
          archetype
        });
      } else {
        res = await api.login({ email, password });
      }

      if (res?.baseCurrency) setBaseCurrency(res.baseCurrency);

      if (nextPath) {
        router.replace(nextPath);
      } else if (!res?.onboardingCompleted) {
        router.replace("/onboarding");
      } else {
        router.replace("/");
      }
    } catch (err) {
      setError(err instanceof Error ? err.message : "Authentication failed.");
    } finally {
      setLoading(false);
    }
  }

  if (status === null) {
    return (
      <div className="auth" style={{ minHeight: "100vh", display: "flex", alignItems: "center", justifyContent: "center", padding: "1.5rem" }}>
        <div className="card auth-card stack" style={{ maxWidth: "440px", width: "100%", padding: "2.5rem", textAlign: "center" }}>
          <h1 style={{ fontSize: "1.85rem", fontWeight: 700, letterSpacing: "-0.03em", margin: 0 }}>Finance OS</h1>
          <p className="lede" style={{ fontSize: "0.95rem", color: "var(--muted)", marginTop: "0.4rem" }}>
            Give every unit of currency a job.
          </p>
          <div style={{ marginTop: "2rem", opacity: 0.6, fontSize: "0.9rem" }}>Loading financial workspace…</div>
        </div>
      </div>
    );
  }

  const isSetup = status.needsSetup;

  return (
    <main className="auth" id="main-content" style={{ minHeight: "100vh", display: "flex", alignItems: "center", justifyContent: "center", padding: "1.5rem" }}>
      <div className="card auth-card stack" style={{ maxWidth: "440px", width: "100%", padding: "2rem" }}>
        <div style={{ textAlign: "center", marginBottom: "0.5rem" }}>
          <h1 style={{ fontSize: "1.85rem", fontWeight: 700, letterSpacing: "-0.03em", margin: 0 }}>Finance OS</h1>
          <p className="lede" style={{ fontSize: "0.95rem", color: "var(--muted)", marginTop: "0.4rem" }}>
            Global multi-currency financial operating system.
          </p>
        </div>

        {!isSetup && (
          <div style={{ display: "flex", background: "rgba(255,255,255,0.04)", borderRadius: "8px", padding: "4px", gap: "4px" }}>
            <button
              type="button"
              onClick={() => { setMode("login"); setError(null); }}
              style={{
                flex: 1,
                padding: "8px 12px",
                border: "none",
                borderRadius: "6px",
                cursor: "pointer",
                fontWeight: 600,
                fontSize: "0.85rem",
                background: mode === "login" ? "#16241e" : "transparent",
                color: mode === "login" ? "#fff" : "var(--muted)"
              }}
            >
              Sign In
            </button>
            <button
              type="button"
              onClick={() => { setMode("register"); setError(null); }}
              style={{
                flex: 1,
                padding: "8px 12px",
                border: "none",
                borderRadius: "6px",
                cursor: "pointer",
                fontWeight: 600,
                fontSize: "0.85rem",
                background: mode === "register" ? "#16241e" : "transparent",
                color: mode === "register" ? "#fff" : "var(--muted)"
              }}
            >
              Create Account
            </button>
          </div>
        )}

        <form onSubmit={submit} className="stack" style={{ gap: "1rem" }}>
          {(mode === "register" || isSetup) && (
            <label style={{ display: "block", fontSize: "0.82rem", fontWeight: 600, marginBottom: 0 }}>
              Full Name
              <input
                type="text"
                placeholder="Alex Morgan"
                value={name}
                onChange={(e) => setName(e.target.value)}
                required
                style={{ marginTop: "0.3rem" }}
              />
            </label>
          )}

          <label style={{ display: "block", fontSize: "0.82rem", fontWeight: 600, marginBottom: 0 }}>
            Email Address
            <input
              type="email"
              placeholder="you@example.com"
              value={email}
              onChange={(e) => setEmail(e.target.value)}
              required
              style={{ marginTop: "0.3rem" }}
            />
          </label>

          <label style={{ display: "block", fontSize: "0.82rem", fontWeight: 600, marginBottom: 0 }}>
            Password
            <input
              type="password"
              placeholder="At least 10 characters"
              value={password}
              onChange={(e) => setPassword(e.target.value)}
              minLength={10}
              required
              style={{ marginTop: "0.3rem" }}
            />
          </label>

          {(mode === "register" || isSetup) && (
            <>
              <label style={{ display: "block", fontSize: "0.82rem", fontWeight: 600, marginBottom: 0 }}>
                Primary Base Currency
                <select value={baseCurrency} onChange={(e) => setSelectedBaseCurrency(e.target.value)} style={{ marginTop: "0.3rem" }}>
                  {POPULAR_CURRENCIES.map((c) => (
                    <option key={c.code} value={c.code}>
                      {c.code} ({c.symbol}) — {c.name}
                    </option>
                  ))}
                </select>
              </label>

              <label style={{ display: "block", fontSize: "0.82rem", fontWeight: 600, marginBottom: 0 }}>
                Financial Framework
                <select value={archetype} onChange={(e) => setArchetype(e.target.value)} style={{ marginTop: "0.3rem" }}>
                  <option value="zero_based">Zero-Based Budgeting (Give Every Unit a Job)</option>
                  <option value="fifty_thirty_twenty">50 / 30 / 20 Framework (Needs, Wants, Savings)</option>
                  <option value="solopreneur">Solopreneur &amp; Freelance (Business, Tax &amp; Runway)</option>
                  <option value="blank">Blank Canvas (Custom Configuration)</option>
                </select>
              </label>
            </>
          )}

          {error && <p className="error" style={{ margin: 0 }}>{error}</p>}

          <button className="btn" type="submit" disabled={loading} style={{ width: "100%", padding: "0.85rem", fontWeight: 600, marginTop: "0.5rem" }}>
            {loading ? "Please wait…" : isSetup ? "Create Workspace" : mode === "register" ? "Create Account" : "Sign In"}
          </button>

          {!isSetup && (
            <div style={{ textAlign: "center", fontSize: "0.85rem", color: "var(--muted)" }}>
              {mode === "login" ? (
                <span>New to Finance OS? <button type="button" onClick={() => setMode("register")} style={{ background: "none", border: "none", color: "var(--accent)", cursor: "pointer", fontWeight: 600, textDecoration: "underline" }}>Create account</button></span>
              ) : (
                <span>Already have an account? <button type="button" onClick={() => setMode("login")} style={{ background: "none", border: "none", color: "var(--accent)", cursor: "pointer", fontWeight: 600, textDecoration: "underline" }}>Sign in</button></span>
              )}
            </div>
          )}
        </form>
      </div>
    </main>
  );
}
