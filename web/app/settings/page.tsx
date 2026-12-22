"use client";

import { FormEvent, useEffect, useState } from "react";
import { Shell, Card, ConfirmModal } from "@/components/ui";
import { useBaseCurrency } from "@/components/currency-context";
import { api } from "@/lib/api";
import { POPULAR_CURRENCIES } from "@/lib/currency";
import { failMessage } from "@/lib/feedback";
import type { Settings, AuthStatus } from "@/lib/types";

export default function SettingsPage() {
  const { setBaseCurrency } = useBaseCurrency();
  const [settings, setSettings] = useState<Settings | null>(null);
  const [user, setUser] = useState<AuthStatus | null>(null);

  const [currencyDraft, setCurrencyDraft] = useState("USD");
  const [allowance, setAllowance] = useState("");
  const [watchPercent, setWatchPercent] = useState("70");
  const [warningPercent, setWarningPercent] = useState("85");
  const [overBudgetPercent, setOverBudgetPercent] = useState("100");
  const [businessReinvestPercent, setBusinessReinvestPercent] = useState("70");
  const [businessPersonalPercent, setBusinessPersonalPercent] = useState("30");

  const [currentPassword, setCurrentPassword] = useState("");
  const [newPassword, setNewPassword] = useState("");
  const [confirmPassword, setConfirmPassword] = useState("");

  const [confirmClear, setConfirmClear] = useState(false);
  const [confirmResetWorkspace, setConfirmResetWorkspace] = useState(false);
  const [deleteModalOpen, setDeleteModalOpen] = useState(false);
  const [deleteConfirmText, setDeleteConfirmText] = useState("");
  const [deleteBusy, setDeleteBusy] = useState(false);
  const [deleteError, setDeleteError] = useState<string | null>(null);
  const [message, setMessage] = useState<string | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [busy, setBusy] = useState<string | null>(null);

  function hydrateSettings(row: Settings) {
    setSettings(row);
    setCurrencyDraft(row.baseCurrency || "USD");
    setAllowance(row.monthlyAllowance?.major != null ? String(row.monthlyAllowance.major) : "");
    setWatchPercent(String(row.watchPercent));
    setWarningPercent(String(row.warningPercent));
    setOverBudgetPercent(String(row.overBudgetPercent));
    setBusinessReinvestPercent(String(row.businessReinvestPercent));
    setBusinessPersonalPercent(String(row.businessPersonalPercent));
    if (row.baseCurrency) setBaseCurrency(row.baseCurrency);
  }

  useEffect(() => {
    void api.settings().then(hydrateSettings).catch((err) => setError(failMessage(err)));
    void api.me().then((me) => {
      setUser(me);
      if (me.baseCurrency) setBaseCurrency(me.baseCurrency);
    }).catch(() => {});
  }, []);

  async function savePreferences(event: FormEvent) {
    event.preventDefault();
    setError(null);
    setMessage(null);
    setBusy("preferences");
    try {
      await api.updateSettings({
        baseCurrency: currencyDraft.trim().toUpperCase() || undefined,
        monthlyAllowance: allowance !== "" ? Number(allowance) : undefined,
        watchPercent: Number(watchPercent),
        warningPercent: Number(warningPercent),
        overBudgetPercent: Number(overBudgetPercent),
        businessReinvestPercent: Number(businessReinvestPercent),
        businessPersonalPercent: Number(businessPersonalPercent)
      });
      const updated = await api.settings();
      hydrateSettings(updated);
      setUser((prev) => prev ? { ...prev, baseCurrency: updated.baseCurrency } : prev);
      setMessage("Workspace preferences, base currency, and alert thresholds saved.");
    } catch (err) {
      setError(failMessage(err));
    } finally {
      setBusy(null);
    }
  }

  async function handleChangePassword(event: FormEvent) {
    event.preventDefault();
    setError(null);
    setMessage(null);
    if (newPassword.length < 8) {
      setError("New password must be at least 8 characters long.");
      return;
    }
    if (newPassword !== confirmPassword) {
      setError("New password and confirmation do not match.");
      return;
    }
    setBusy("password");
    try {
      await api.changePassword({ currentPassword, newPassword });
      setCurrentPassword("");
      setNewPassword("");
      setConfirmPassword("");
      setMessage("Password updated successfully.");
    } catch (err) {
      setError(failMessage(err));
    } finally {
      setBusy(null);
    }
  }

  async function resetLedger() {
    setError(null);
    setMessage(null);
    setBusy("delete");
    try {
      await api.deleteAll();
      setConfirmClear(false);
      setMessage("Entered figures cleared. Your accounts, income sources, and allocation plan remain intact.");
    } catch (err) {
      setError(failMessage(err));
    } finally {
      setBusy(null);
    }
  }

  async function handleResetWorkspace() {
    setBusy("reset-workspace");
    setError(null);
    try {
      await api.resetWorkspace();
      window.location.href = "/onboarding";
    } catch (err) {
      setError(failMessage(err));
      setBusy(null);
      setConfirmResetWorkspace(false);
    }
  }

  return (
    <Shell>
      <h1>Settings</h1>
      <p className="lede">Account session, base currency, discretionary spending limits, password security, data export, and lifecycle management.</p>
      {message && <p className="sentence" style={{ color: "var(--accent)" }}>{message}</p>}
      {error && <p className="error">{error}</p>}

      <Card title="Account &amp; Active Session">
        <div style={{ display: "flex", justifyContent: "space-between", alignItems: "center", flexWrap: "wrap", gap: "1rem" }}>
          <div>
            <p className="sentence" style={{ fontSize: "1.1rem", fontWeight: 600, color: "var(--ink)", margin: 0 }}>
              {user?.displayName || "Account Owner"}
            </p>
            <p className="lede" style={{ margin: "4px 0 0", fontSize: "0.88rem" }}>
              {user?.email || "Authenticated"} · Base Currency: <strong>{settings?.baseCurrency || user?.baseCurrency || "USD"}</strong>
            </p>
          </div>
          <button
            type="button"
            className="btn ghost"
            onClick={async () => {
              try {
                await api.logout();
              } finally {
                window.location.href = "/login";
              }
            }}
            style={{ borderColor: "rgba(255, 255, 255, 0.15)" }}
          >
            Sign Out
          </button>
        </div>
      </Card>

      {settings && (
        <Card title="Base Currency, Monthly Allowance &amp; Alert Bands">
          <p className="sentence">
            Current discretionary spending ceiling: <strong>{settings.monthlyAllowance?.formatted ?? "Not set"}</strong>. Alerts fire as monthly discretionary spend approaches this limit.
          </p>
          <form className="stack" onSubmit={savePreferences} style={{ marginTop: 12 }}>
            <div className="grid two">
              <label>
                Workspace Base Currency
                <select value={currencyDraft} onChange={(e) => setCurrencyDraft(e.target.value)}>
                  {POPULAR_CURRENCIES.map((c) => (
                    <option key={c.code} value={c.code}>{c.code} — {c.name} ({c.symbol})</option>
                  ))}
                </select>
              </label>
              <label>
                Monthly Discretionary Allowance ({currencyDraft})
                <input
                  value={allowance}
                  onChange={(e) => setAllowance(e.target.value)}
                  type="number"
                  min="0"
                  step="any"
                  placeholder="e.g. 500"
                />
              </label>
            </div>
            <div className="grid three">
              <label>
                Watch Band (%)
                <input type="number" min="1" max="100" value={watchPercent} onChange={(e) => setWatchPercent(e.target.value)} />
              </label>
              <label>
                Warning Band (%)
                <input type="number" min="1" max="150" value={warningPercent} onChange={(e) => setWarningPercent(e.target.value)} />
              </label>
              <label>
                Over-Budget Band (%)
                <input type="number" min="1" max="200" value={overBudgetPercent} onChange={(e) => setOverBudgetPercent(e.target.value)} />
              </label>
            </div>
            <div className="grid two">
              <label>
                Business Reinvest Split (%)
                <input
                  type="number"
                  min="0"
                  max="100"
                  value={businessReinvestPercent}
                  onChange={(e) => {
                    const v = Number(e.target.value);
                    setBusinessReinvestPercent(e.target.value);
                    if (!Number.isNaN(v) && v >= 0 && v <= 100) {
                      setBusinessPersonalPercent(String(100 - v));
                    }
                  }}
                />
              </label>
              <label>
                Business Personal Draw Split (%)
                <input
                  type="number"
                  min="0"
                  max="100"
                  value={businessPersonalPercent}
                  onChange={(e) => {
                    const v = Number(e.target.value);
                    setBusinessPersonalPercent(e.target.value);
                    if (!Number.isNaN(v) && v >= 0 && v <= 100) {
                      setBusinessReinvestPercent(String(100 - v));
                    }
                  }}
                />
              </label>
            </div>
            <div className="row">
              <button className="btn" type="submit" disabled={busy === "preferences"}>
                {busy === "preferences" ? "Saving..." : "Save Preferences"}
              </button>
            </div>
          </form>
        </Card>
      )}

      <Card title="Security &amp; Password">
        <p className="sentence">Update the password used to sign in to your Finance OS account.</p>
        <form className="stack" onSubmit={handleChangePassword} style={{ marginTop: 12 }}>
          <div className="grid three">
            <label>
              Current Password
              <input
                type="password"
                autoComplete="current-password"
                required
                value={currentPassword}
                onChange={(e) => setCurrentPassword(e.target.value)}
                placeholder="Enter current password"
              />
            </label>
            <label>
              New Password (8+ chars)
              <input
                type="password"
                autoComplete="new-password"
                required
                minLength={8}
                value={newPassword}
                onChange={(e) => setNewPassword(e.target.value)}
                placeholder="Enter new password"
              />
            </label>
            <label>
              Confirm New Password
              <input
                type="password"
                autoComplete="new-password"
                required
                minLength={8}
                value={confirmPassword}
                onChange={(e) => setConfirmPassword(e.target.value)}
                placeholder="Re-enter new password"
              />
            </label>
          </div>
          <div className="row">
            <button className="btn" type="submit" disabled={busy === "password"}>
              {busy === "password" ? "Updating..." : "Change Password"}
            </button>
          </div>
        </form>
      </Card>

      <Card title="Workspace Structure &amp; Clean Start">
        <p className="sentence">
          Want to start over with fresh accounts, a new base currency, or a different budgeting framework?
        </p>
        <p className="lede">
          This clears all existing bank accounts, envelopes, and transactions, and opens the 3-step setup wizard so you can reconfigure your workspace cleanly. Your login credentials remain active.
        </p>
        <div style={{ marginTop: 12 }}>
          <button
            type="button"
            className="btn ghost"
            style={{ color: "var(--watch)", borderColor: "rgba(224, 168, 74, 0.4)" }}
            onClick={() => setConfirmResetWorkspace(true)}
          >
            Reset Workspace &amp; Re-Run Setup
          </button>
        </div>
      </Card>

      <Card title="Export &amp; Data Portability">
        <p className="sentence">Download your complete financial records in multiple formats for your own records or portability.</p>
        <div className="row" style={{ marginTop: 8 }}>
          <a className="btn" href={api.exportUrl("csv")}>CSV Summary</a>
          <a className="btn ghost" href={api.exportUrl("json")}>JSON Summary</a>
          <a className="btn ghost" href={api.exportUrl("xlsx")}>Excel</a>
          <a className="btn ghost" href={api.exportDataUrl()} download="financeos-ledger-export.json">Full Ledger Export (JSON)</a>
        </div>
      </Card>

      <Card title="Account Lifecycle &amp; Privacy">
        <p className="sentence">
          GDPR &amp; Privacy Controls: Permanently purge your account, accounts, transactions, and envelopes from the database.
        </p>
        <div style={{ marginTop: 8 }}>
          <button
            className="btn warn"
            type="button"
            onClick={() => {
              setDeleteConfirmText("");
              setDeleteError(null);
              setDeleteModalOpen(true);
            }}
          >
            Permanently Delete My Account &amp; All Data
          </button>
        </div>
      </Card>

      <Card title="Clear entered figures">
        {!confirmClear ? (
          <button className="btn warn" disabled={busy === "delete"} onClick={() => setConfirmClear(true)}>Clear entered figures and keep the plan</button>
        ) : (
          <div className="stack">
            <p className="sentence">This removes balances, holdings, transactions, and FX. The plan stays.</p>
            <div className="row">
              <button className="btn warn" disabled={busy === "delete"} onClick={() => void resetLedger()}>Confirm clear</button>
              <button className="btn ghost" disabled={busy === "delete"} onClick={() => setConfirmClear(false)}>Cancel</button>
            </div>
          </div>
        )}
        <p className="lede">Removes balances, holdings, transactions, and FX you entered. Accounts, income sources, and allocation plan lines stay. You fill the figures again.</p>
      </Card>

      <ConfirmModal
        open={confirmResetWorkspace}
        title="Reset Workspace & Re-Run Setup"
        message="All existing accounts, envelopes, goals, and transactions will be cleared so you can reconfigure your workspace from scratch. Your login credentials remain active."
        confirmLabel="Reset Workspace"
        danger
        busy={busy === "reset-workspace"}
        onCancel={() => setConfirmResetWorkspace(false)}
        onConfirm={() => void handleResetWorkspace()}
      />

      {deleteModalOpen && (
        <div
          role="dialog"
          aria-modal="true"
          aria-labelledby="delete-modal-title"
          style={{
            position: "fixed",
            inset: 0,
            background: "rgba(0, 0, 0, 0.85)",
            backdropFilter: "blur(6px)",
            WebkitBackdropFilter: "blur(6px)",
            display: "flex",
            alignItems: "center",
            justifyContent: "center",
            zIndex: 1000,
            padding: "1.5rem"
          }}
          onClick={() => {
            if (!deleteBusy) {
              setDeleteModalOpen(false);
              setDeleteConfirmText("");
              setDeleteError(null);
            }
          }}
        >
          <div
            className="stack"
            style={{
              background: "var(--card, #0d1c16)",
              border: "1px solid rgba(240, 90, 74, 0.5)",
              borderRadius: "12px",
              padding: "2rem",
              maxWidth: "520px",
              width: "100%",
              boxShadow: "0 24px 48px rgba(0, 0, 0, 0.7)"
            }}
            onClick={(e) => e.stopPropagation()}
          >
            <div style={{ display: "flex", alignItems: "center", gap: "0.75rem" }}>
              <div
                style={{
                  width: "42px",
                  height: "42px",
                  borderRadius: "8px",
                  background: "rgba(240, 90, 74, 0.15)",
                  color: "var(--alert, #f05a4a)",
                  display: "flex",
                  alignItems: "center",
                  justifyContent: "center",
                  fontSize: "1.3rem",
                  fontWeight: 700
                }}
              >
                ⚠️
              </div>
              <div>
                <h3 id="delete-modal-title" style={{ margin: 0, fontSize: "1.25rem", color: "var(--alert, #f05a4a)" }}>
                  Permanently Delete Account
                </h3>
                <p className="lede" style={{ margin: 0, fontSize: "0.85rem" }}>
                  Irreversible Cascade Purge
                </p>
              </div>
            </div>

            <p className="sentence" style={{ color: "var(--ink)", lineHeight: 1.5, margin: "0.5rem 0" }}>
              This will permanently delete your account and immediately purge all data across the entire database:
            </p>

            <ul style={{ margin: 0, paddingLeft: "1.25rem", color: "var(--muted)", fontSize: "0.88rem", lineHeight: 1.6 }}>
              <li>All financial accounts, live balances, and snapshots</li>
              <li>Every income, expense, and transfer transaction</li>
              <li>All budget envelopes, allocation rules, and category splits</li>
              <li>Debt payoff plans, tax reserves, and financial goals</li>
              <li>Household workspaces owned by you (disbands joint view)</li>
              <li>Your security credentials, login identity, and audit logs</li>
            </ul>

            <div style={{ marginTop: "0.5rem" }}>
              <label style={{ display: "block", fontSize: "0.84rem", fontWeight: 600, color: "var(--ink)", marginBottom: "0.4rem" }}>
                To confirm, type <strong style={{ color: "var(--alert, #f05a4a)", letterSpacing: "0.05em" }}>DELETE</strong> below:
              </label>
              <input
                type="text"
                placeholder="Type DELETE"
                value={deleteConfirmText}
                onChange={(e) => setDeleteConfirmText(e.target.value)}
                disabled={deleteBusy}
                autoFocus
                style={{
                  width: "100%",
                  padding: "0.75rem 1rem",
                  borderRadius: "6px",
                  border: "1px solid rgba(255, 255, 255, 0.15)",
                  background: "rgba(0, 0, 0, 0.3)",
                  color: "#fff",
                  fontSize: "0.95rem"
                }}
              />
            </div>

            {deleteError && <p className="error" style={{ margin: 0 }}>{deleteError}</p>}

            <div className="row" style={{ marginTop: "1rem", justifyContent: "flex-end", gap: "0.75rem" }}>
              <button
                type="button"
                className="btn ghost"
                disabled={deleteBusy}
                onClick={() => {
                  setDeleteModalOpen(false);
                  setDeleteConfirmText("");
                  setDeleteError(null);
                }}
              >
                Cancel
              </button>
              <button
                type="button"
                className="btn warn"
                disabled={deleteConfirmText.trim().toUpperCase() !== "DELETE" || deleteBusy}
                onClick={async () => {
                  setDeleteBusy(true);
                  setDeleteError(null);
                  try {
                    await api.deleteAccount();
                    window.location.href = "/login";
                  } catch (err) {
                    setDeleteError(failMessage(err));
                    setDeleteBusy(false);
                  }
                }}
                style={{
                  opacity: deleteConfirmText.trim().toUpperCase() === "DELETE" && !deleteBusy ? 1 : 0.45,
                  cursor: deleteConfirmText.trim().toUpperCase() === "DELETE" && !deleteBusy ? "pointer" : "not-allowed"
                }}
              >
                {deleteBusy ? "Purging Account…" : "Delete Everything"}
              </button>
            </div>
          </div>
        </div>
      )}
    </Shell>
  );
}
