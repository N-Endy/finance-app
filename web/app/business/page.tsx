"use client";

import { FormEvent, useEffect, useState } from "react";
import { Shell, Card, MoneyView } from "@/components/ui";
import { useBaseCurrency } from "@/components/currency-context";
import { api } from "@/lib/api";
import { failMessage } from "@/lib/feedback";
import { formatCurrency, POPULAR_CURRENCIES } from "@/lib/currency";
import type { Account, Business, Subscription, TaxReserveStatus } from "@/lib/types";

const CATEGORY_PRESETS = [
  "Hosting",
  "Domain",
  "Database",
  "AI / API",
  "Subscriptions",
  "Tools & Software",
  "Marketing & Ads",
  "Contractors",
  "Client Revenue",
  "Other"
];

export default function BusinessPage() {
  const { baseCurrency } = useBaseCurrency();
  const [businesses, setBusinesses] = useState<Business[]>([]);
  const [selectedSlug, setSelectedSlug] = useState<string>("");
  const [data, setData] = useState<Business | null>(null);
  const [subs, setSubs] = useState<Subscription[]>([]);
  const [accounts, setAccounts] = useState<Account[]>([]);
  const [taxStatus, setTaxStatus] = useState<TaxReserveStatus | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [message, setMessage] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);

  const [showAddForm, setShowAddForm] = useState(false);
  const [showTxModal, setShowTxModal] = useState(false);
  const [showTaxConfig, setShowTaxConfig] = useState(false);

  const [newBiz, setNewBiz] = useState({ name: "", slug: "", description: "", currency: baseCurrency, reinvest: 70, personal: 30 });
  const [splitEdit, setSplitEdit] = useState({ reinvest: 70, personal: 30 });
  const [taxForm, setTaxForm] = useState({ targetReservePercent: "25", taxSchedule: "Quarterly", nextTaxDeadline: "" });

  const [txForm, setTxForm] = useState({
    type: "Expense",
    category: "Hosting",
    customCategory: "",
    amount: "",
    currency: baseCurrency,
    accountId: "",
    date: new Date().toISOString().slice(0, 10),
    description: "",
    notes: ""
  });

  const [editingLine, setEditingLine] = useState<{
    category: string;
    amount: string;
    provenance: string;
    notes: string;
  } | null>(null);

  useEffect(() => {
    setNewBiz((prev) => ({ ...prev, currency: baseCurrency }));
  }, [baseCurrency]);

  async function load(currentSlug = selectedSlug) {
    try {
      const [allBiz, subscriptions, accs, taxDto] = await Promise.all([
        api.businesses().catch(() => []),
        api.subscriptions().catch(() => []),
        api.accounts().catch(() => []),
        api.taxReserveStatus().catch(() => null)
      ]);

      setBusinesses(allBiz);
      setSubs(subscriptions);
      setAccounts(accs);
      setTaxStatus(taxDto);
      if (taxDto) {
        setTaxForm({
          targetReservePercent: String(taxDto.targetReservePercent),
          taxSchedule: taxDto.taxSchedule || "Quarterly",
          nextTaxDeadline: taxDto.nextEstimatedTaxDeadline || ""
        });
      }

      if (!txForm.accountId && accs.length > 0) {
        setTxForm((prev) => ({ ...prev, accountId: accs[0].id }));
      }

      if (allBiz.length > 0) {
        const activeSlug = allBiz.some((b) => b.slug === currentSlug) ? currentSlug : (allBiz[0]?.slug ?? "");
        setSelectedSlug(activeSlug);
        const current = await api.business(activeSlug).catch(() => null);
        setData(current);
        if (current) {
          setSplitEdit({ reinvest: current.reinvestPercent, personal: current.personalPercent });
          setTxForm((prev) => ({ ...prev, currency: current.currency || baseCurrency }));
        }
      } else {
        setSelectedSlug("");
        setData(null);
      }
    } catch (err) {
      setError(failMessage(err));
    }
  }

  useEffect(() => {
    void load();
  }, []);

  async function handleSelectBusiness(slug: string) {
    setSelectedSlug(slug);
    setError(null);
    setMessage(null);
    try {
      const biz = await api.business(slug);
      setData(biz);
      setSplitEdit({ reinvest: biz.reinvestPercent, personal: biz.personalPercent });
      setTxForm((prev) => ({ ...prev, currency: biz.currency || baseCurrency }));
    } catch (err) {
      setError(failMessage(err));
    }
  }

  async function handleCreateBusiness(e: FormEvent) {
    e.preventDefault();
    if (!newBiz.name.trim()) return;
    setError(null);
    setMessage(null);
    setBusy(true);
    try {
      const created = await api.createBusiness({
        name: newBiz.name,
        slug: newBiz.slug || undefined,
        description: newBiz.description || undefined,
        currency: newBiz.currency,
        reinvestPercent: Number(newBiz.reinvest),
        personalPercent: Number(newBiz.personal)
      });
      setShowAddForm(false);
      setNewBiz({ name: "", slug: "", description: "", currency: baseCurrency, reinvest: 70, personal: 30 });
      setMessage(`Business "${created.name}" registered.`);
      await load(created.slug ?? "");
    } catch (err) {
      setError(failMessage(err));
    } finally {
      setBusy(false);
    }
  }

  async function handleSaveSplit(e: FormEvent) {
    e.preventDefault();
    if (!data?.slug) return;
    setError(null);
    setMessage(null);
    setBusy(true);
    try {
      await api.splitBusiness(data.slug, {
        reinvestPercent: Number(splitEdit.reinvest),
        personalPercent: Number(splitEdit.personal)
      });
      setMessage("Split configuration saved.");
      await load(data.slug);
    } catch (err) {
      setError(failMessage(err));
    } finally {
      setBusy(false);
    }
  }

  async function handleLogTransaction(e: FormEvent) {
    e.preventDefault();
    if (!data?.slug || !txForm.amount || !txForm.accountId) return;
    setError(null);
    setMessage(null);
    setBusy(true);

    const chosenCat = txForm.category === "Other" && txForm.customCategory.trim()
      ? txForm.customCategory.trim()
      : txForm.category;

    try {
      const updated = await api.logBusinessTx(data.slug, {
        type: txForm.type,
        category: chosenCat,
        amount: Number(txForm.amount),
        currency: txForm.currency || data.currency || baseCurrency,
        accountId: txForm.accountId,
        date: txForm.date,
        description: txForm.description.trim() || undefined,
        notes: txForm.notes.trim() || undefined
      });
      setData(updated);
      setTaxStatus(await api.taxReserveStatus().catch(() => taxStatus));
      setShowTxModal(false);
      setTxForm((prev) => ({ ...prev, amount: "", description: "", notes: "", customCategory: "" }));
      setMessage(`Logged ${txForm.type.toLowerCase()} of ${formatCurrency(Number(txForm.amount), txForm.currency || data.currency)} for ${chosenCat}.`);
    } catch (err) {
      setError(failMessage(err));
    } finally {
      setBusy(false);
    }
  }

  async function handleSaveBaselineLine(e: FormEvent) {
    e.preventDefault();
    if (!data?.slug || !editingLine) return;
    setError(null);
    setMessage(null);
    setBusy(true);
    try {
      const updated = await api.updateBusinessBaselineLine(data.slug, {
        category: editingLine.category,
        amountMajor: Number(editingLine.amount) || 0,
        currency: data.currency || baseCurrency,
        provenance: editingLine.provenance || "Confirmed",
        notes: editingLine.notes.trim() || undefined
      });
      setData(updated);
      setEditingLine(null);
      setMessage(`Updated baseline cost for ${editingLine.category}.`);
    } catch (err) {
      setError(failMessage(err));
    } finally {
      setBusy(false);
    }
  }

  async function handleSaveTaxSettings(e: FormEvent) {
    e.preventDefault();
    setError(null);
    setBusy(true);
    try {
      const updated = await api.updateTaxSettings({
        targetReservePercent: Number(taxForm.targetReservePercent),
        taxSchedule: taxForm.taxSchedule,
        nextTaxDeadline: taxForm.nextTaxDeadline || null
      });
      setTaxStatus(updated);
      setShowTaxConfig(false);
      setMessage("Tax reserve configuration updated.");
    } catch (err) {
      setError(failMessage(err));
    } finally {
      setBusy(false);
    }
  }

  const bizCcy = data?.currency || baseCurrency;

  return (
    <Shell>
      <div className="row" style={{ justifyContent: "space-between", alignItems: "flex-start", gap: 16 }}>
        <div>
          <h1>Business &amp; Venture P&amp;L</h1>
          <p className="lede">Keep venture revenue, operating costs, and tax reserves separate from personal spending.</p>
        </div>
        <div className="row" style={{ gap: 8 }}>
          {data && (
            <button className="btn" onClick={() => { setShowTxModal((v) => !v); setShowAddForm(false); setEditingLine(null); }}>
              {showTxModal ? "Close" : "+ Log Transaction"}
            </button>
          )}
          <button className="btn ghost" onClick={() => { setShowAddForm((v) => !v); setShowTxModal(false); setEditingLine(null); }}>
            {showAddForm ? "Cancel" : "+ Register Business"}
          </button>
        </div>
      </div>

      {message && <p className="sentence" style={{ color: "var(--accent)" }}>{message}</p>}
      {error && <p className="error">{error}</p>}

      {showTxModal && data && (
        <Card title={`Log Business Transaction for ${data.name} (${bizCcy})`}>
          <form className="stack" onSubmit={handleLogTransaction}>
            <div className="row" style={{ gap: 8 }}>
              <button type="button" className={`btn ${txForm.type === "Expense" ? "" : "ghost"}`} style={{ flex: 1 }} onClick={() => setTxForm({ ...txForm, type: "Expense" })}>
                Business Expense
              </button>
              <button type="button" className={`btn ${txForm.type === "Revenue" ? "" : "ghost"}`} style={{ flex: 1 }} onClick={() => setTxForm({ ...txForm, type: "Revenue" })}>
                Business Revenue
              </button>
            </div>

            <div className="grid two">
              <label>
                Category
                <select value={txForm.category} onChange={(e) => setTxForm({ ...txForm, category: e.target.value })} required>
                  {CATEGORY_PRESETS.map((cat) => <option key={cat} value={cat}>{cat}</option>)}
                </select>
              </label>

              {txForm.category === "Other" && (
                <label>
                  Custom Category Name
                  <input value={txForm.customCategory} onChange={(e) => setTxForm({ ...txForm, customCategory: e.target.value })} required />
                </label>
              )}

              <label>
                Amount ({txForm.currency})
                <input type="number" step="any" min="0.01" value={txForm.amount} onChange={(e) => setTxForm({ ...txForm, amount: e.target.value })} required />
              </label>

              <label>
                Currency
                <select value={txForm.currency} onChange={(e) => setTxForm({ ...txForm, currency: e.target.value })}>
                  {POPULAR_CURRENCIES.map((c) => <option key={c.code} value={c.code}>{c.code} ({c.symbol})</option>)}
                </select>
              </label>

              <label>
                Account
                <select value={txForm.accountId} onChange={(e) => setTxForm({ ...txForm, accountId: e.target.value })} required>
                  {accounts.map((acc) => <option key={acc.id} value={acc.id}>{acc.name} ({acc.currency})</option>)}
                </select>
              </label>

              <label>
                Date
                <input type="date" value={txForm.date} onChange={(e) => setTxForm({ ...txForm, date: e.target.value })} required />
              </label>

              <label>
                Description
                <input value={txForm.description} onChange={(e) => setTxForm({ ...txForm, description: e.target.value })} placeholder={`${data.name} ${txForm.category}`} />
              </label>
            </div>

            <div className="row" style={{ justifyContent: "flex-end", gap: 10 }}>
              <button type="button" className="btn ghost" onClick={() => setShowTxModal(false)} disabled={busy}>Cancel</button>
              <button className="btn" type="submit" disabled={busy || !txForm.amount}>Record {txForm.type}</button>
            </div>
          </form>
        </Card>
      )}

      {showAddForm && (
        <Card title="Register New Business or Venture">
          <form className="stack" onSubmit={handleCreateBusiness}>
            <div className="grid two">
              <label>Business Name *<input value={newBiz.name} onChange={(e) => setNewBiz({ ...newBiz, name: e.target.value })} placeholder="e.g. Acme Studio, Freelance Consulting" required /></label>
              <label>Operating Currency
                <select value={newBiz.currency} onChange={(e) => setNewBiz({ ...newBiz, currency: e.target.value })}>
                  {POPULAR_CURRENCIES.map((c) => <option key={c.code} value={c.code}>{c.code} ({c.symbol})</option>)}
                </select>
              </label>
            </div>
            <label>Short Description<input value={newBiz.description} onChange={(e) => setNewBiz({ ...newBiz, description: e.target.value })} placeholder="Products, services, or consulting focus" /></label>
            <div className="grid two">
              <label>Reinvestment %<input type="number" min="0" max="100" value={newBiz.reinvest} onChange={(e) => { const r = Number(e.target.value); setNewBiz({ ...newBiz, reinvest: r, personal: 100 - r }); }} /></label>
              <label>Personal Draw %<input type="number" min="0" max="100" value={newBiz.personal} onChange={(e) => { const p = Number(e.target.value); setNewBiz({ ...newBiz, personal: p, reinvest: 100 - p }); }} /></label>
            </div>
            <button className="btn" type="submit" disabled={busy}>Register Business</button>
          </form>
        </Card>
      )}

      {editingLine && data && (
        <Card title={`Configure Baseline Cost: ${editingLine.category} (${bizCcy})`}>
          <form className="stack" onSubmit={handleSaveBaselineLine}>
            <div className="grid two">
              <label>Monthly Amount ({bizCcy})<input type="number" step="any" min="0" value={editingLine.amount} onChange={(e) => setEditingLine({ ...editingLine, amount: e.target.value })} required /></label>
              <label>Status
                <select value={editingLine.provenance} onChange={(e) => setEditingLine({ ...editingLine, provenance: e.target.value })}>
                  <option value="Confirmed">Confirmed</option>
                  <option value="Estimate">Estimate</option>
                </select>
              </label>
            </div>
            <label>Notes<input value={editingLine.notes} onChange={(e) => setEditingLine({ ...editingLine, notes: e.target.value })} /></label>
            <div className="row" style={{ justifyContent: "flex-end", gap: 10 }}>
              <button type="button" className="btn ghost" onClick={() => setEditingLine(null)}>Cancel</button>
              <button className="btn" type="submit" disabled={busy}>Save Baseline</button>
            </div>
          </form>
        </Card>
      )}

      {businesses.length > 1 && (
        <div className="row" style={{ marginTop: 12, marginBottom: 8 }}>
          {businesses.map((biz) => (
            <button key={biz.slug ?? biz.name} className={`btn ${selectedSlug === biz.slug ? "" : "ghost"}`} onClick={() => void handleSelectBusiness(biz.slug ?? "")}>
              {biz.name} ({biz.currency})
            </button>
          ))}
        </div>
      )}

      {data ? (
        <>
          {taxStatus && (
            <div style={{
              marginTop: 16,
              padding: "1.25rem 1.5rem",
              borderRadius: "10px",
              background: taxStatus.isAdequatelyFunded ? "rgba(30,224,135,0.08)" : "rgba(224,168,74,0.08)",
              border: `1px solid ${taxStatus.isAdequatelyFunded ? "rgba(30,224,135,0.25)" : "rgba(224,168,74,0.3)"}`
            }}>
              <div style={{ display: "flex", justifyContent: "space-between", alignItems: "center", flexWrap: "wrap", gap: "0.75rem" }}>
                <div>
                  <div style={{ fontSize: "0.8rem", textTransform: "uppercase", letterSpacing: "0.05em", color: taxStatus.isAdequatelyFunded ? "var(--accent)" : "var(--watch)", fontWeight: 700 }}>
                    Tax Reserve Vault ({taxStatus.targetReservePercent}% · {taxStatus.taxSchedule})
                  </div>
                  <div style={{ fontSize: "1.35rem", fontWeight: 700, marginTop: "0.25rem" }}>
                    Vault: {taxStatus.currentTaxVaultBalance.formatted}{" "}
                    <span style={{ fontSize: "0.88rem", fontWeight: 400, color: "var(--muted)" }}>
                      / {taxStatus.targetTaxReserveRequired.formatted} required on {taxStatus.grossBusinessRevenueYtd.formatted} YTD revenue
                    </span>
                  </div>
                  <p className="sentence" style={{ margin: "0.3rem 0 0" }}>{taxStatus.actionableGuidance}</p>
                </div>
                <div style={{ textAlign: "right" }}>
                  <div style={{ fontSize: "0.75rem", color: "var(--muted)" }}>Next Deadline</div>
                  <div style={{ fontWeight: 700 }}>{taxStatus.nextEstimatedTaxDeadline}</div>
                  <button className="btn ghost" style={{ marginTop: 6, fontSize: "0.8rem" }} onClick={() => setShowTaxConfig((v) => !v)}>
                    {showTaxConfig ? "Close Tax Settings" : "Configure Tax Rule"}
                  </button>
                </div>
              </div>

              {showTaxConfig && (
                <form className="grid four" style={{ marginTop: 14, paddingTop: 12, borderTop: "1px solid var(--line)" }} onSubmit={handleSaveTaxSettings}>
                  <label>Reserve %<input type="number" min="0" max="80" step="0.5" value={taxForm.targetReservePercent} onChange={(e) => setTaxForm({ ...taxForm, targetReservePercent: e.target.value })} /></label>
                  <label>Schedule
                    <select value={taxForm.taxSchedule} onChange={(e) => setTaxForm({ ...taxForm, taxSchedule: e.target.value })}>
                      <option value="Quarterly">Quarterly</option>
                      <option value="Monthly">Monthly</option>
                      <option value="Annual">Annual</option>
                    </select>
                  </label>
                  <label>Custom Next Deadline<input type="date" value={taxForm.nextTaxDeadline} onChange={(e) => setTaxForm({ ...taxForm, nextTaxDeadline: e.target.value })} /></label>
                  <button className="btn" type="submit" disabled={busy} style={{ alignSelf: "end" }}>Save Rule</button>
                </form>
              )}
            </div>
          )}

          <div className="grid three" style={{ marginTop: 16 }}>
            <Card title={`${data.name} Revenue`}><MoneyView money={data.revenue} large /></Card>
            <Card title={`${data.name} Expenses`}><MoneyView money={data.expenses} large /></Card>
            <Card title="Net Result"><MoneyView money={data.net} large /></Card>
          </div>

          <div className="grid two" style={{ marginTop: 16 }}>
            <Card title="Cost &amp; Revenue Breakdown">
              {data.lines.length === 0 && <p className="lede">No operational lines logged yet. Log a business transaction or add a baseline cost.</p>}
              {data.lines.map((line) => {
                const isUnknown = line.amount.provenance === "unknown" || line.amount.minor === null;
                return (
                  <div key={line.category} style={{ marginBottom: 12, paddingBottom: 10, borderBottom: "1px solid var(--line)", display: "flex", justifyContent: "space-between", alignItems: "flex-start", gap: 12 }}>
                    <div style={{ minWidth: 0, flex: 1 }}>
                      <p className="sentence" style={{ fontWeight: 600 }}>{line.category}</p>
                      <MoneyView money={line.amount} />
                    </div>
                    <button
                      type="button"
                      className="btn ghost"
                      onClick={() => setEditingLine({ category: line.category, amount: line.amount.minor ? (line.amount.minor / 100).toString() : "", provenance: isUnknown ? "Confirmed" : "Estimate", notes: line.amount.needed ?? "" })}
                    >
                      {isUnknown ? "+ Set Cost" : "Edit"}
                    </button>
                  </div>
                );
              })}
            </Card>

            <Card title="Revenue Split Rule">
              <p className="sentence">
                {data.reinvestPercent}% retained for business growth &amp; tooling; {data.personalPercent}% flows to personal wealth.
              </p>
              <form className="stack" style={{ marginTop: 16 }} onSubmit={handleSaveSplit}>
                <div className="row">
                  <label style={{ flex: 1 }}>Reinvest %<input type="number" min="0" max="100" value={splitEdit.reinvest} onChange={(e) => { const r = Number(e.target.value); setSplitEdit({ reinvest: r, personal: 100 - r }); }} /></label>
                  <label style={{ flex: 1 }}>Personal %<input type="number" min="0" max="100" value={splitEdit.personal} onChange={(e) => { const p = Number(e.target.value); setSplitEdit({ personal: p, reinvest: 100 - p }); }} /></label>
                </div>
                <button className="btn ghost" type="submit" disabled={busy}>Save Split</button>
              </form>
            </Card>
          </div>

          <div style={{ marginTop: 16 }}>
            <Card title="Business Subscriptions &amp; Services">
              {subs.filter((s) => s.isBusiness).map((sub) => (
                <p key={sub.id} className="sentence" style={{ marginBottom: 8 }}>
                  <strong>{sub.name}</strong> · {sub.amount.formatted} ({sub.frequency}) · Next billing: {sub.nextBillingDate}
                </p>
              ))}
              {subs.filter((s) => s.isBusiness).length === 0 && (
                <p className="lede">No business subscriptions recorded yet. Add them from the Budget screen.</p>
              )}
            </Card>
          </div>
        </>
      ) : (
        <Card title="No Business Ventures Configured">
          <p className="sentence">
            Keep venture revenue, software costs, tax reserves, and profit splits distinct from your personal budget.
          </p>
          <button className="btn" type="button" onClick={() => setShowAddForm(true)}>+ Register Business or Venture</button>
        </Card>
      )}
    </Shell>
  );
}
