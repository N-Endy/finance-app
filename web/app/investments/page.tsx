"use client";

import { FormEvent, useEffect, useState } from "react";
import { Shell, Card, MoneyView, Reveal, ConfirmModal } from "@/components/ui";
import { useBaseCurrency } from "@/components/currency-context";
import { NetWorthTrajectoryChart, FireSimulatorWidget } from "@/components/charts";
import { api } from "@/lib/api";
import { failMessage } from "@/lib/feedback";
import { formatCurrency, POPULAR_CURRENCIES } from "@/lib/currency";
import type { Dashboard, ExchangeRate, FixedAsset, Holding, Pension, Retirement } from "@/lib/types";

export default function InvestmentsPage() {
  const { baseCurrency } = useBaseCurrency();
  const [holdings, setHoldings] = useState<Holding[]>([]);
  const [fixedAssets, setFixedAssets] = useState<FixedAsset[]>([]);
  const [dashboard, setDashboard] = useState<Dashboard | null>(null);
  const [pension, setPension] = useState<Pension | null>(null);
  const [retirement, setRetirement] = useState<Retirement | null>(null);
  const [rates, setRates] = useState<ExchangeRate[]>([]);
  const [rateForm, setRateForm] = useState({ from: "EUR", to: baseCurrency, rate: "" });
  const [rsa, setRsa] = useState("");
  const [balances, setBalances] = useState<Record<string, string>>({});
  const [holdingToDelete, setHoldingToDelete] = useState<Holding | null>(null);
  const [message, setMessage] = useState<string | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [busy, setBusy] = useState<string | null>(null);

  // Add Holding form
  const [showAddHolding, setShowAddHolding] = useState(false);
  const [newHolding, setNewHolding] = useState({
    name: "", currency: baseCurrency, amount: "", symbol: "", assetClass: "Stock",
    unitsHeld: "", costBasisMajor: "", currentUnitPrice: "", purpose: "Long-term investment"
  });

  // Unit valuation inline edit
  const [editUnitHolding, setEditUnitHolding] = useState<Holding | null>(null);
  const [unitForm, setUnitForm] = useState({
    unitsHeld: "", costBasisMajor: "", currentUnitPrice: "", symbol: "", assetClass: "Stock"
  });

  // Fixed Asset form
  const [showAddAsset, setShowAddAsset] = useState(false);
  const [assetForm, setAssetForm] = useState({
    name: "", category: "Equipment", currency: baseCurrency, purchasePrice: "", currentValuation: "",
    purchaseDate: new Date().toISOString().slice(0, 10), usefulLifeMonths: "36", salvageValue: "0",
    notes: "", includeInNetWorth: true
  });

  useEffect(() => {
    setNewHolding((prev) => ({ ...prev, currency: baseCurrency }));
    setAssetForm((prev) => ({ ...prev, currency: baseCurrency }));
    setRateForm((prev) => ({ ...prev, to: baseCurrency, from: baseCurrency === "EUR" ? "USD" : "EUR" }));
  }, [baseCurrency]);

  async function load() {
    const [rows, assets, dash, pen, ret, fxList] = await Promise.all([
      api.holdings(),
      api.fixedAssets(),
      api.dashboard(),
      api.pension(),
      api.retirement(),
      api.rates().catch(() => [])
    ]);
    setHoldings(rows);
    setFixedAssets(assets);
    setDashboard(dash);
    setPension(pen);
    setRetirement(ret);
    setRates(fxList);
    setBalances(Object.fromEntries(rows.map((h) => [h.id, h.amount.major == null ? "" : String(h.amount.major)])));
  }

  useEffect(() => {
    void load().catch((err) => setError(failMessage(err)));
  }, []);

  async function handleAddHolding(event: FormEvent) {
    event.preventDefault();
    if (!newHolding.name.trim()) return;
    setError(null);
    setMessage(null);
    setBusy("add_holding");
    try {
      await api.createHolding({
        name: newHolding.name.trim(),
        currency: newHolding.currency,
        amount: newHolding.amount ? Number(newHolding.amount) : 0,
        provenance: "Confirmed",
        purpose: newHolding.purpose.trim() || "Long-term investment",
        symbol: newHolding.symbol.trim() || null,
        assetClass: newHolding.assetClass,
        unitsHeld: newHolding.unitsHeld ? Number(newHolding.unitsHeld) : null,
        costBasisMajor: newHolding.costBasisMajor ? Number(newHolding.costBasisMajor) : null,
        currentUnitPrice: newHolding.currentUnitPrice ? Number(newHolding.currentUnitPrice) : null
      });
      setShowAddHolding(false);
      setNewHolding({ name: "", currency: baseCurrency, amount: "", symbol: "", assetClass: "Stock", unitsHeld: "", costBasisMajor: "", currentUnitPrice: "", purpose: "Long-term investment" });
      await load();
      setMessage("Investment holding added.");
    } catch (err) {
      setError(failMessage(err));
    } finally {
      setBusy(null);
    }
  }

  async function confirmDeleteHolding() {
    if (!holdingToDelete) return;
    setError(null);
    setBusy(holdingToDelete.id);
    try {
      await api.deleteHolding(holdingToDelete.id);
      setHoldingToDelete(null);
      await load();
      setMessage("Holding deleted.");
    } catch (err) {
      setError(failMessage(err));
    } finally {
      setBusy(null);
    }
  }

  async function saveRate(event: FormEvent) {
    event.preventDefault();
    setError(null);
    setMessage(null);
    setBusy("rate");
    try {
      await api.addRate({
        from: rateForm.from,
        to: rateForm.to,
        rate: Number(rateForm.rate),
        asOf: new Date().toISOString().slice(0, 10),
        source: "manual"
      });
      setRateForm((prev) => ({ ...prev, rate: "" }));
      await load();
      setMessage("Exchange rate saved.");
    } catch (err) {
      setError(failMessage(err));
    } finally {
      setBusy(null);
    }
  }

  async function syncPublishedRates() {
    setError(null);
    setMessage(null);
    setBusy("sync_fx");
    try {
      const synced = await api.syncRates({ baseCurrency });
      await load();
      setMessage(`Synced ${synced.length} published FX rate(s) against ${baseCurrency}.`);
    } catch (err) {
      setError(failMessage(err));
    } finally {
      setBusy(null);
    }
  }

  async function savePension(event: FormEvent) {
    event.preventDefault();
    setError(null);
    setMessage(null);
    setBusy("rsa");
    try {
      await api.updatePension({ balance: Number(rsa), employee: null, employer: null, retirementAge: null });
      await load();
      setMessage("Retirement / pension balance saved.");
    } catch (err) {
      setError(failMessage(err));
    } finally {
      setBusy(null);
    }
  }

  async function saveHolding(event: FormEvent, holding: Holding) {
    event.preventDefault();
    setError(null);
    setMessage(null);
    setBusy(holding.id);
    try {
      await api.updateHolding(holding.id, {
        amount: Number(balances[holding.id]),
        provenance: "Confirmed",
        asOf: new Date().toISOString().slice(0, 10)
      });
      await load();
      setMessage(`${holding.name} saved.`);
    } catch (err) {
      setError(failMessage(err));
    } finally {
      setBusy(null);
    }
  }

  function openUnitEdit(holding: Holding) {
    setEditUnitHolding(holding);
    setUnitForm({
      unitsHeld: holding.unitsHeld != null ? String(holding.unitsHeld) : "",
      costBasisMajor: holding.costBasisMajor != null ? String(holding.costBasisMajor) : "",
      currentUnitPrice: holding.currentUnitPrice != null ? String(holding.currentUnitPrice) : "",
      symbol: holding.symbol ?? "",
      assetClass: holding.assetClass ?? "Stock"
    });
  }

  async function saveUnitValuation(event: FormEvent) {
    event.preventDefault();
    if (!editUnitHolding) return;
    setError(null);
    setMessage(null);
    setBusy("unit_save");
    try {
      await api.updateHoldingValuation(editUnitHolding.id, {
        unitsHeld: unitForm.unitsHeld ? Number(unitForm.unitsHeld) : null,
        costBasisMajor: unitForm.costBasisMajor ? Number(unitForm.costBasisMajor) : null,
        currentUnitPrice: unitForm.currentUnitPrice ? Number(unitForm.currentUnitPrice) : null,
        symbol: unitForm.symbol || null,
        assetClass: unitForm.assetClass || null,
        asOf: new Date().toISOString().slice(0, 10)
      });
      setEditUnitHolding(null);
      await load();
      setMessage("Unit valuation saved.");
    } catch (err) {
      setError(failMessage(err));
    } finally {
      setBusy(null);
    }
  }

  async function handleAddAsset(event: FormEvent) {
    event.preventDefault();
    setError(null);
    setMessage(null);
    setBusy("add_asset");
    try {
      await api.createFixedAsset({
        name: assetForm.name.trim(),
        category: assetForm.category,
        purchasePrice: Number(assetForm.purchasePrice),
        currentValuation: Number(assetForm.currentValuation || assetForm.purchasePrice),
        currency: assetForm.currency,
        purchaseDate: assetForm.purchaseDate,
        usefulLifeMonths: Number(assetForm.usefulLifeMonths || 36),
        salvageValue: Number(assetForm.salvageValue || 0),
        notes: assetForm.notes || null,
        includeInNetWorth: assetForm.includeInNetWorth
      });
      setShowAddAsset(false);
      setAssetForm({
        name: "", category: "Equipment", currency: baseCurrency, purchasePrice: "", currentValuation: "",
        purchaseDate: new Date().toISOString().slice(0, 10), usefulLifeMonths: "36", salvageValue: "0",
        notes: "", includeInNetWorth: true
      });
      await load();
      setMessage("Fixed asset recorded.");
    } catch (err) {
      setError(failMessage(err));
    } finally {
      setBusy(null);
    }
  }

  const confirmedNetWorth = dashboard?.netWorth.major ?? 0;
  const currentInvestmentsTotal = holdings.filter((h) => h.currency === baseCurrency).reduce((sum, h) => sum + (h.amount.major ?? 0), 0);

  return (
    <Shell>
      <h1>Investments, Assets & Retirement</h1>
      <p className="lede">
        Multi-currency holdings with unit/cost-basis P&amp;L, depreciating fixed assets, multi-pair FX rates, and FIRE modeling ({baseCurrency}).
      </p>

      {message && <p className="sentence">{message}</p>}
      {error && <p className="error">{error}</p>}

      <NetWorthTrajectoryChart currentNetWorth={confirmedNetWorth} currencyCode={baseCurrency} />

      <div style={{ display: "flex", justifyContent: "space-between", alignItems: "center", marginTop: 24, marginBottom: 12 }}>
        <h2 style={{ margin: 0, fontSize: "1.25rem" }}>Investment Holdings &amp; Portfolios</h2>
        <button className="btn" onClick={() => setShowAddHolding((v) => !v)}>
          {showAddHolding ? "Cancel" : "+ Add Holding"}
        </button>
      </div>

      {showAddHolding && (
        <Reveal watch={showAddHolding}>
          <Card title="Add Investment Holding">
            <form className="stack" onSubmit={handleAddHolding}>
              <div className="grid three">
                <label>Name *<input required placeholder="e.g. Vanguard S&P 500, Bitcoin" value={newHolding.name} onChange={(e) => setNewHolding({ ...newHolding, name: e.target.value })} /></label>
                <label>Symbol<input placeholder="e.g. VOO, AAPL, BTC" value={newHolding.symbol} onChange={(e) => setNewHolding({ ...newHolding, symbol: e.target.value })} /></label>
                <label>Currency
                  <select value={newHolding.currency} onChange={(e) => setNewHolding({ ...newHolding, currency: e.target.value })}>
                    {POPULAR_CURRENCIES.map((c) => <option key={c.code} value={c.code}>{c.code} ({c.symbol})</option>)}
                  </select>
                </label>
              </div>
              <div className="grid three">
                <label>Asset Class
                  <select value={newHolding.assetClass} onChange={(e) => setNewHolding({ ...newHolding, assetClass: e.target.value })}>
                    <option value="Stock">Stock / Equity</option>
                    <option value="ETF">ETF / Index Fund</option>
                    <option value="Crypto">Crypto / Digital Asset</option>
                    <option value="MutualFund">Money Market / Bond</option>
                    <option value="RealEstate">Real Estate</option>
                  </select>
                </label>
                <label>Total Valuation ({newHolding.currency})<input type="number" step="any" placeholder="Or enter units below" value={newHolding.amount} onChange={(e) => setNewHolding({ ...newHolding, amount: e.target.value })} /></label>
                <label>Purpose<input value={newHolding.purpose} onChange={(e) => setNewHolding({ ...newHolding, purpose: e.target.value })} /></label>
              </div>
              <div className="grid three">
                <label>Units Held (optional)<input type="number" step="any" placeholder="e.g. 15" value={newHolding.unitsHeld} onChange={(e) => setNewHolding({ ...newHolding, unitsHeld: e.target.value })} /></label>
                <label>Avg Cost / Unit<input type="number" step="any" placeholder="e.g. 410" value={newHolding.costBasisMajor} onChange={(e) => setNewHolding({ ...newHolding, costBasisMajor: e.target.value })} /></label>
                <label>Current Price / Unit<input type="number" step="any" placeholder="e.g. 465" value={newHolding.currentUnitPrice} onChange={(e) => setNewHolding({ ...newHolding, currentUnitPrice: e.target.value })} /></label>
              </div>
              <button className="btn" type="submit" disabled={busy === "add_holding"}>Save Holding</button>
            </form>
          </Card>
        </Reveal>
      )}

      {holdings.length === 0 && !showAddHolding ? (
        <Card title="No Investment Holdings Recorded">
          <p className="sentence">Add stocks, ETFs, crypto, money market funds, or real estate holdings in any currency to track portfolio P&amp;L and Net Worth.</p>
          <button className="btn" onClick={() => setShowAddHolding(true)}>+ Add Your First Holding</button>
        </Card>
      ) : (
        <div className="grid two" style={{ marginTop: 12 }}>
          {holdings.map((holding) => {
            const hasUnits = holding.unitsHeld != null && holding.currentUnitPrice != null;
            const pnl = holding.unrealizedPnLMajor;
            const hCcy = holding.currency || baseCurrency;
            return (
              <Card key={holding.id} title={`${holding.name} (${hCcy})`}>
                <MoneyView money={holding.amount} />
                <p className="sentence">{holding.purpose}{holding.statusNote ? `. ${holding.statusNote}` : ""}</p>
                {holding.isExpectedReceivable && <span className="badge expected">expected receivable</span>}

                {hasUnits && (
                  <div style={{ padding: "10px 12px", borderRadius: 6, backgroundColor: "rgba(255,255,255,0.03)", border: "1px solid var(--line)", fontSize: "0.85rem", margin: "10px 0" }}>
                    <div className="grid two" style={{ gap: 8 }}>
                      <div>Units: <strong>{holding.unitsHeld?.toLocaleString()}</strong> {holding.symbol && `(${holding.symbol})`}</div>
                      <div>Unit Price: <strong>{formatCurrency(holding.currentUnitPrice ?? 0, hCcy)}</strong></div>
                      <div>Cost Basis: <strong>{formatCurrency(holding.costBasisMajor ?? 0, hCcy)}</strong></div>
                      <div>
                        Unrealized P&amp;L:{" "}
                        <strong style={{ color: (pnl ?? 0) >= 0 ? "var(--accent)" : "var(--alert)" }}>
                          {(pnl ?? 0) >= 0 ? "+" : ""}{formatCurrency(pnl ?? 0, hCcy)}
                        </strong>
                      </div>
                    </div>
                  </div>
                )}

                <div className="row" style={{ marginTop: 10, gap: 8 }}>
                  <button className="btn ghost" onClick={() => openUnitEdit(holding)}>
                    {hasUnits ? "Edit Units" : "Configure Units"}
                  </button>
                  <button className="btn ghost" style={{ color: "var(--alert)", marginLeft: "auto" }} onClick={() => setHoldingToDelete(holding)}>
                    Delete
                  </button>
                </div>

                <form className="row" style={{ marginTop: 10 }} onSubmit={(event) => saveHolding(event, holding)}>
                  <input
                    value={balances[holding.id] ?? ""}
                    onChange={(e) => setBalances((current) => ({ ...current, [holding.id]: e.target.value }))}
                    placeholder={`Total value (${hCcy})`}
                    inputMode="decimal"
                  />
                  <button className="btn" type="submit" disabled={busy === holding.id}>Save</button>
                </form>
              </Card>
            );
          })}
        </div>
      )}

      {editUnitHolding && (
        <Reveal watch={editUnitHolding.id}>
          <Card title={`Unit Valuation: ${editUnitHolding.name} (${editUnitHolding.currency})`}>
            <form className="stack" onSubmit={saveUnitValuation}>
              <div className="grid two">
                <label>Asset Class
                  <select value={unitForm.assetClass} onChange={(e) => setUnitForm({ ...unitForm, assetClass: e.target.value })}>
                    <option value="Stock">Stock</option>
                    <option value="ETF">ETF</option>
                    <option value="Crypto">Crypto</option>
                    <option value="MutualFund">Mutual Fund</option>
                    <option value="RealEstate">Real Estate</option>
                  </select>
                </label>
                <label>Symbol<input value={unitForm.symbol} onChange={(e) => setUnitForm({ ...unitForm, symbol: e.target.value })} /></label>
              </div>
              <div className="grid three">
                <label>Units Held<input value={unitForm.unitsHeld} onChange={(e) => setUnitForm({ ...unitForm, unitsHeld: e.target.value })} inputMode="decimal" /></label>
                <label>Avg Cost / Unit ({editUnitHolding.currency})<input value={unitForm.costBasisMajor} onChange={(e) => setUnitForm({ ...unitForm, costBasisMajor: e.target.value })} inputMode="decimal" /></label>
                <label>Current Price / Unit ({editUnitHolding.currency})<input value={unitForm.currentUnitPrice} onChange={(e) => setUnitForm({ ...unitForm, currentUnitPrice: e.target.value })} inputMode="decimal" /></label>
              </div>
              <div className="row" style={{ gap: 8 }}>
                <button className="btn" type="submit" disabled={busy === "unit_save"}>Save unit valuation</button>
                <button className="btn ghost" type="button" onClick={() => setEditUnitHolding(null)}>Cancel</button>
              </div>
            </form>
          </Card>
        </Reveal>
      )}

      {/* Fixed Assets */}
      <div style={{ display: "flex", justifyContent: "space-between", alignItems: "center", marginTop: 32, marginBottom: 12 }}>
        <h2 style={{ margin: 0, fontSize: "1.25rem" }}>Physical Fixed Assets &amp; Depreciation</h2>
        <button className="btn ghost" onClick={() => setShowAddAsset((v) => !v)}>
          {showAddAsset ? "Close" : "+ Add Fixed Asset"}
        </button>
      </div>

      {showAddAsset && (
        <Reveal watch={showAddAsset}>
          <Card title="Register Fixed Asset">
            <form className="stack" onSubmit={handleAddAsset}>
              <div className="grid three">
                <label>Asset Name *<input required placeholder="e.g. MacBook Pro, Vehicle" value={assetForm.name} onChange={(e) => setAssetForm({ ...assetForm, name: e.target.value })} /></label>
                <label>Category
                  <select value={assetForm.category} onChange={(e) => setAssetForm({ ...assetForm, category: e.target.value })}>
                    <option value="Gadget">Gadget / Tech</option>
                    <option value="Equipment">Work Equipment</option>
                    <option value="Vehicle">Vehicle</option>
                    <option value="Property">Land / Property</option>
                  </select>
                </label>
                <label>Currency
                  <select value={assetForm.currency} onChange={(e) => setAssetForm({ ...assetForm, currency: e.target.value })}>
                    {POPULAR_CURRENCIES.map((c) => <option key={c.code} value={c.code}>{c.code}</option>)}
                  </select>
                </label>
              </div>
              <div className="grid three">
                <label>Purchase Price ({assetForm.currency}) *<input required inputMode="decimal" value={assetForm.purchasePrice} onChange={(e) => setAssetForm({ ...assetForm, purchasePrice: e.target.value })} /></label>
                <label>Current Book Value ({assetForm.currency})<input inputMode="decimal" value={assetForm.currentValuation} onChange={(e) => setAssetForm({ ...assetForm, currentValuation: e.target.value })} /></label>
                <label>Purchase Date<input type="date" value={assetForm.purchaseDate} onChange={(e) => setAssetForm({ ...assetForm, purchaseDate: e.target.value })} /></label>
              </div>
              <div className="grid two">
                <label>Useful Life (Months)<input inputMode="numeric" value={assetForm.usefulLifeMonths} onChange={(e) => setAssetForm({ ...assetForm, usefulLifeMonths: e.target.value })} /></label>
                <label>Salvage Value ({assetForm.currency})<input inputMode="decimal" value={assetForm.salvageValue} onChange={(e) => setAssetForm({ ...assetForm, salvageValue: e.target.value })} /></label>
              </div>
              <button className="btn" type="submit" disabled={busy === "add_asset"}>Save Fixed Asset</button>
            </form>
          </Card>
        </Reveal>
      )}

      {fixedAssets.length > 0 ? (
        <table className="table" style={{ marginTop: 12 }}>
          <thead>
            <tr><th>Asset</th><th>Category</th><th>Purchase Date</th><th>Cost</th><th>Book Value</th><th>Depreciation / Mo</th><th></th></tr>
          </thead>
          <tbody>
            {fixedAssets.map((asset) => {
              const cost = asset.purchasePrice.major ?? 0;
              const salvage = asset.salvageValue.major ?? 0;
              const months = asset.usefulLifeMonths || 36;
              const monthlyDep = (cost - salvage) / months;
              return (
                <tr key={asset.id}>
                  <td><strong>{asset.name}</strong></td>
                  <td><span className="badge">{asset.category}</span></td>
                  <td>{asset.purchaseDate}</td>
                  <td>{asset.purchasePrice.formatted}</td>
                  <td style={{ fontWeight: 700, color: "var(--accent)" }}>{asset.currentValuation.formatted}</td>
                  <td>{formatCurrency(monthlyDep, asset.currency)}/mo</td>
                  <td><button className="btn ghost" style={{ color: "var(--alert)" }} onClick={async () => { await api.deleteFixedAsset(asset.id); await load(); }}>Delete</button></td>
                </tr>
              );
            })}
          </tbody>
        </table>
      ) : (
        <Card title="No physical fixed assets recorded">
          <p className="sentence">Record laptops, equipment, vehicles, or property to include their depreciated book value in Net Worth.</p>
        </Card>
      )}

      {/* Multi-Pair FX Rates */}
      <h2 style={{ marginTop: 32, fontSize: "1.25rem" }}>Multi-Currency FX Rates &amp; Retirement</h2>
      <Card title={`FX Rates (Base Currency: ${baseCurrency})`}>
        <div className="row" style={{ justifyContent: "space-between", marginBottom: 12 }}>
          <p className="lede" style={{ margin: 0 }}>
            Foreign-currency accounts and holdings convert into {baseCurrency} only when a rate is recorded or synced.
          </p>
          <button className="btn ghost" disabled={busy === "sync_fx"} onClick={() => void syncPublishedRates()}>
            {busy === "sync_fx" ? "Syncing…" : `Sync Published Rates → ${baseCurrency}`}
          </button>
        </div>

        {rates.length > 0 && (
          <table className="table" style={{ marginBottom: 16 }}>
            <thead><tr><th>Pair</th><th>Rate</th><th>As Of</th><th>Source</th></tr></thead>
            <tbody>
              {rates.slice(0, 10).map((r, i) => (
                <tr key={`${r.from}-${r.to}-${r.asOf}-${i}`}>
                  <td><strong>1 {r.from} → {r.to}</strong></td>
                  <td>{r.rate.toLocaleString("en-US", { maximumFractionDigits: 6 })}</td>
                  <td>{r.asOf}</td>
                  <td>{r.source}</td>
                </tr>
              ))}
            </tbody>
          </table>
        )}

        <form className="grid four" onSubmit={saveRate}>
          <select aria-label="Source currency" value={rateForm.from} onChange={(e) => setRateForm({ ...rateForm, from: e.target.value })}>
            {POPULAR_CURRENCIES.map((c) => <option key={c.code} value={c.code}>From {c.code}</option>)}
          </select>
          <select aria-label="Target currency" value={rateForm.to} onChange={(e) => setRateForm({ ...rateForm, to: e.target.value })}>
            {POPULAR_CURRENCIES.map((c) => <option key={c.code} value={c.code}>To {c.code}</option>)}
          </select>
          <input aria-label="Observed exchange rate" required inputMode="decimal" value={rateForm.rate} onChange={(e) => setRateForm({ ...rateForm, rate: e.target.value })} placeholder="Observed rate" />
          <button className="btn" type="submit" disabled={busy === "rate"}>Save FX Rate</button>
        </form>
      </Card>

      {pension && (
        <div style={{ marginTop: 16 }}>
          <Card title="Pension / Retirement Account">
            <MoneyView money={pension.balance} />
            <p className="sentence">{pension.sentence}</p>
            <form className="row" onSubmit={savePension}>
              <input aria-label="Verified retirement account balance" value={rsa} onChange={(e) => setRsa(e.target.value)} placeholder={`Verified retirement balance (${baseCurrency})`} inputMode="decimal" />
              <button className="btn" type="submit" disabled={busy === "rsa"}>Save balance</button>
            </form>
          </Card>
        </div>
      )}

      <div style={{ marginTop: 16 }}>
        <FireSimulatorWidget currentInvestments={currentInvestmentsTotal} currencyCode={baseCurrency} />
      </div>

      {retirement && (
        <div style={{ marginTop: 16 }}>
          <Card title="Retirement assumptions &amp; scenarios">
            <p className="sentence">{retirement.sentence}</p>
            {retirement.scenarios.map((s) => <p key={s.name} className="lede">{s.name}: {s.sentence}</p>)}
          </Card>
        </div>
      )}

      <ConfirmModal
        open={holdingToDelete !== null}
        title={`Delete "${holdingToDelete?.name ?? ""}"?`}
        message="This holding will be removed from your portfolio and Confirmed Net Worth."
        confirmLabel="Delete Holding"
        danger
        busy={busy === holdingToDelete?.id}
        onConfirm={() => void confirmDeleteHolding()}
        onCancel={() => setHoldingToDelete(null)}
      />
    </Shell>
  );
}
