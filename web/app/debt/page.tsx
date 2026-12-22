"use client";

import { FormEvent, useEffect, useState } from "react";
import { Shell, Card, MoneyView, ConfirmModal } from "@/components/ui";
import { useBaseCurrency } from "@/components/currency-context";
import { api } from "@/lib/api";
import { POPULAR_CURRENCIES, formatMinorUnits } from "@/lib/currency";
import { failMessage } from "@/lib/feedback";
import type { CounterpartyLoan, Liability, DebtPayoffSimulation } from "@/lib/types";

export default function DebtPage() {
  const { baseCurrency } = useBaseCurrency();
  const [liabilities, setLiabilities] = useState<Liability[]>([]);
  const [loans, setLoans] = useState<CounterpartyLoan[]>([]);
  const [simulation, setSimulation] = useState<DebtPayoffSimulation | null>(null);
  const [extraMonthly, setExtraMonthly] = useState<string>("0");
  const [activeStrategy, setActiveStrategy] = useState<"Snowball" | "Avalanche">("Avalanche");
  const [error, setError] = useState<string | null>(null);
  const [message, setMessage] = useState<string | null>(null);
  const [busy, setBusy] = useState<string | null>(null);
  const [confirmDeleteLiability, setConfirmDeleteLiability] = useState<Liability | null>(null);

  const [showAddLiability, setShowAddLiability] = useState(false);
  const [newLiability, setNewLiability] = useState({
    name: "",
    lender: "",
    principal: "",
    balance: "",
    currency: baseCurrency,
    interestRatePercent: "0",
    monthlyPayment: "",
    dueDate: "",
    notes: ""
  });

  const [showAddLoan, setShowAddLoan] = useState(false);
  const [newLoan, setNewLoan] = useState({
    borrowerName: "",
    amount: "",
    balanceRemaining: "",
    currency: baseCurrency,
    lentDate: new Date().toISOString().slice(0, 10),
    expectedRepaymentDate: "",
    notes: ""
  });

  const [updatingLiabilityId, setUpdatingLiabilityId] = useState<string | null>(null);
  const [updatedBalance, setUpdatedBalance] = useState("");

  const [updatingLoanId, setUpdatingLoanId] = useState<string | null>(null);
  const [updatedLoanBalance, setUpdatedLoanBalance] = useState("");
  const [updatedLoanStatus, setUpdatedLoanStatus] = useState("Active");

  useEffect(() => {
    setNewLiability((prev) => ({ ...prev, currency: baseCurrency }));
    setNewLoan((prev) => ({ ...prev, currency: baseCurrency }));
  }, [baseCurrency]);

  async function load() {
    try {
      const extraVal = parseFloat(extraMonthly) || 0;
      const [liabList, loanList, sim] = await Promise.all([
        api.liabilities().catch(() => []),
        api.counterpartyLoans().catch(() => []),
        api.simulateDebtPayoff(extraVal).catch(() => null)
      ]);
      setLiabilities(liabList);
      setLoans(loanList);
      setSimulation(sim);
    } catch (err) {
      setError(failMessage(err));
    }
  }

  async function runSimulation(extra: number) {
    try {
      const sim = await api.simulateDebtPayoff(extra);
      setSimulation(sim);
    } catch (err) {
      setError(failMessage(err));
    }
  }

  useEffect(() => {
    void load();
  }, []);

  async function handleCreateLiability(e: FormEvent) {
    e.preventDefault();
    if (!newLiability.name.trim() || !newLiability.balance) return;
    setError(null);
    setMessage(null);
    setBusy("create-liability");
    try {
      await api.createLiability({
        name: newLiability.name.trim(),
        lender: newLiability.lender.trim() || "Direct",
        principal: Number(newLiability.principal || newLiability.balance),
        balance: Number(newLiability.balance),
        currency: newLiability.currency,
        interestRatePercent: Number(newLiability.interestRatePercent || 0),
        monthlyPayment: Number(newLiability.monthlyPayment || 0),
        dueDate: newLiability.dueDate || null,
        notes: newLiability.notes || null
      });
      setShowAddLiability(false);
      setNewLiability({
        name: "",
        lender: "",
        principal: "",
        balance: "",
        currency: baseCurrency,
        interestRatePercent: "0",
        monthlyPayment: "",
        dueDate: "",
        notes: ""
      });
      setMessage("Liability recorded.");
      await load();
    } catch (err) {
      setError(failMessage(err));
    } finally {
      setBusy(null);
    }
  }

  async function handleUpdateLiability(id: string, balanceOverride?: number) {
    const targetBalance = balanceOverride !== undefined ? balanceOverride : Number(updatedBalance);
    if (Number.isNaN(targetBalance) || (balanceOverride === undefined && updatedBalance === "")) return;
    setError(null);
    setMessage(null);
    setBusy(id);
    try {
      await api.updateLiability(id, { balance: targetBalance });
      setUpdatingLiabilityId(null);
      setUpdatedBalance("");
      setMessage("Liability balance updated.");
      await load();
    } catch (err) {
      setError(failMessage(err));
    } finally {
      setBusy(null);
    }
  }

  async function handleDeleteLiability(item: Liability) {
    setError(null);
    setMessage(null);
    setBusy(`del-${item.id}`);
    try {
      await api.deleteLiability(item.id);
      setConfirmDeleteLiability(null);
      setMessage(`Liability "${item.name}" deleted.`);
      await load();
    } catch (err) {
      setError(failMessage(err));
    } finally {
      setBusy(null);
    }
  }

  async function handleCreateLoan(e: FormEvent) {
    e.preventDefault();
    if (!newLoan.borrowerName.trim() || !newLoan.amount) return;
    setError(null);
    setMessage(null);
    setBusy("create-loan");
    try {
      await api.createCounterpartyLoan({
        borrowerName: newLoan.borrowerName.trim(),
        amount: Number(newLoan.amount),
        balanceRemaining: Number(newLoan.balanceRemaining || newLoan.amount),
        currency: newLoan.currency,
        lentDate: newLoan.lentDate,
        expectedRepaymentDate: newLoan.expectedRepaymentDate || null,
        notes: newLoan.notes || null
      });
      setShowAddLoan(false);
      setNewLoan({
        borrowerName: "",
        amount: "",
        balanceRemaining: "",
        currency: baseCurrency,
        lentDate: new Date().toISOString().slice(0, 10),
        expectedRepaymentDate: "",
        notes: ""
      });
      setMessage("Loan to counterparty recorded.");
      await load();
    } catch (err) {
      setError(failMessage(err));
    } finally {
      setBusy(null);
    }
  }

  async function handleUpdateLoan(id: string, balanceOverride?: number, statusOverride?: string) {
    const targetBalance = balanceOverride !== undefined ? balanceOverride : Number(updatedLoanBalance);
    if (Number.isNaN(targetBalance) || (balanceOverride === undefined && updatedLoanBalance === "")) return;
    const targetStatus = statusOverride ?? updatedLoanStatus;
    setError(null);
    setMessage(null);
    setBusy(id);
    try {
      await api.updateCounterpartyLoan(id, {
        balanceRemaining: targetBalance,
        status: targetStatus
      });
      setUpdatingLoanId(null);
      setUpdatedLoanBalance("");
      setMessage("Counterparty loan updated.");
      await load();
    } catch (err) {
      setError(failMessage(err));
    } finally {
      setBusy(null);
    }
  }

  const receivablesByCurrency = loans.reduce<Record<string, number>>((acc, loan) => {
    const cur = loan.balanceRemaining.currency || baseCurrency;
    acc[cur] = (acc[cur] ?? 0) + (loan.balanceRemaining.minor ?? 0);
    return acc;
  }, {});
  const receivableCurrencies = Object.keys(receivablesByCurrency);
  const totalDebtDisplay = simulation?.totalDebtBalance.formatted
    ?? formatMinorUnits(
      liabilities
        .filter((l) => (l.balance.currency || baseCurrency) === baseCurrency)
        .reduce((sum, l) => sum + (l.balance.minor ?? 0), 0),
      baseCurrency
    );
  const totalReceivablesDisplay = receivableCurrencies.length === 0
    ? formatMinorUnits(0, baseCurrency)
    : receivableCurrencies
        .map((cur) => formatMinorUnits(receivablesByCurrency[cur], cur))
        .join(" + ");

  return (
    <Shell>
      <div className="row" style={{ justifyContent: "space-between", alignItems: "flex-start" }}>
        <div>
          <h1>Liabilities, Debts &amp; Receivables</h1>
          <p className="lede">Complete visibility into obligations you owe and money lent out to counterparties. Never hidden, always accounted.</p>
        </div>
        <div className="row">
          <button className="btn ghost" onClick={() => setShowAddLiability((v) => !v)}>
            {showAddLiability ? "Cancel" : "+ Add Liability"}
          </button>
          <button className="btn ghost" onClick={() => setShowAddLoan((v) => !v)}>
            {showAddLoan ? "Cancel" : "+ Lent Out Money"}
          </button>
        </div>
      </div>

      {message && <p className="sentence" style={{ color: "var(--accent)" }}>{message}</p>}
      {error && <p className="error">{error}</p>}

      <div className="grid two" style={{ marginTop: 16 }}>
        <Card title={`Total Confirmed Debt (${baseCurrency})`}>
          <div className="figure large">{totalDebtDisplay}</div>
          <p className="sentence">Directly subtracted from your Confirmed Net Worth using recorded FX rates.</p>
        </Card>
        <Card title="Total Receivables (Lent Out)">
          <div className="figure large">{totalReceivablesDisplay}</div>
          <p className="sentence">Tracked in native currency as expected receivables until repaid; not spendable cash.</p>
        </Card>
      </div>

      {simulation && (simulation.totalDebtBalance.minor ?? 0) > 0 && (
        <Card title="Debt Payoff Accelerator (Snowball vs. Avalanche)">
          <p className="sentence" style={{ margin: "0 0 1rem", fontSize: "0.88rem" }}>
            {simulation.strategicRecommendation}
          </p>

          <div style={{
            display: "flex",
            alignItems: "center",
            gap: "1rem",
            padding: "0.85rem 1rem",
            background: "rgba(0,0,0,0.25)",
            borderRadius: "8px",
            border: "1px solid rgba(255,255,255,0.08)",
            marginBottom: "1rem",
            flexWrap: "wrap"
          }}>
            <div style={{ flex: 1, minWidth: "220px" }}>
              <label style={{ fontSize: "0.8rem", color: "var(--muted, #8e9e96)", display: "block", marginBottom: "0.25rem" }}>
                Extra Monthly Payment Towards Principal ({baseCurrency}):
              </label>
              <div style={{ display: "flex", gap: "0.5rem" }}>
                <input
                  type="number"
                  step="10"
                  min="0"
                  value={extraMonthly}
                  onChange={(e) => {
                    setExtraMonthly(e.target.value);
                    void runSimulation(parseFloat(e.target.value) || 0);
                  }}
                  placeholder="0.00"
                  style={{ width: "160px", padding: "0.45rem" }}
                />
                <span style={{ fontSize: "0.85rem", alignSelf: "center", color: "var(--muted, #8e9e96)" }}>
                  Total Monthly Pool: <strong>{simulation.totalMonthlyPayment.formatted}</strong>
                </span>
              </div>
            </div>

            <div style={{ display: "flex", gap: "0.5rem" }}>
              <button
                type="button"
                className={`btn ${activeStrategy === "Avalanche" ? "" : "ghost"}`}
                onClick={() => setActiveStrategy("Avalanche")}
                style={{ fontWeight: 600 }}
              >
                Avalanche (Min Interest)
              </button>
              <button
                type="button"
                className={`btn ${activeStrategy === "Snowball" ? "" : "ghost"}`}
                onClick={() => setActiveStrategy("Snowball")}
                style={{ fontWeight: 600 }}
              >
                Snowball (Quickest Win)
              </button>
            </div>
          </div>

          <div className="grid two" style={{ gap: "1rem", marginBottom: "1.25rem" }}>
            <div style={{
              padding: "1rem",
              borderRadius: "8px",
              background: activeStrategy === "Avalanche" ? "rgba(16,185,129,0.08)" : "rgba(0,0,0,0.2)",
              border: activeStrategy === "Avalanche" ? "1px solid rgba(16,185,129,0.3)" : "1px solid rgba(255,255,255,0.06)"
            }}>
              <div style={{ display: "flex", justifyContent: "space-between", alignItems: "center", marginBottom: "0.4rem" }}>
                <span style={{ fontWeight: 700, fontSize: "0.95rem" }}>Avalanche Method</span>
                {(simulation.interestSavedWithAvalanche.minor ?? 0) > 0 && (
                  <span style={{ fontSize: "0.72rem", background: "rgba(16,185,129,0.15)", color: "#10b981", padding: "0.2rem 0.5rem", borderRadius: "4px", fontWeight: 700 }}>
                    Saves {simulation.interestSavedWithAvalanche.formatted}
                  </span>
                )}
              </div>
              <div style={{ fontSize: "1.3rem", fontWeight: 700, marginTop: "0.2rem" }}>
                Debt-Free: {new Date(simulation.avalanche.debtFreeDate).toLocaleDateString("en-US", { month: "short", year: "numeric" })}
              </div>
              <div style={{ fontSize: "0.82rem", color: "var(--muted, #8e9e96)", marginTop: "0.25rem" }}>
                {simulation.avalanche.totalMonthsToDebtFree} months · Total interest: {simulation.avalanche.totalInterestPaid.formatted}
              </div>
            </div>

            <div style={{
              padding: "1rem",
              borderRadius: "8px",
              background: activeStrategy === "Snowball" ? "rgba(56,189,248,0.08)" : "rgba(0,0,0,0.2)",
              border: activeStrategy === "Snowball" ? "1px solid rgba(56,189,248,0.3)" : "1px solid rgba(255,255,255,0.06)"
            }}>
              <div style={{ display: "flex", justifyContent: "space-between", alignItems: "center", marginBottom: "0.4rem" }}>
                <span style={{ fontWeight: 700, fontSize: "0.95rem" }}>Snowball Method</span>
                <span style={{ fontSize: "0.72rem", background: "rgba(56,189,248,0.15)", color: "#38bdf8", padding: "0.2rem 0.5rem", borderRadius: "4px", fontWeight: 700 }}>
                  Smallest Balance First
                </span>
              </div>
              <div style={{ fontSize: "1.3rem", fontWeight: 700, marginTop: "0.2rem" }}>
                Debt-Free: {new Date(simulation.snowball.debtFreeDate).toLocaleDateString("en-US", { month: "short", year: "numeric" })}
              </div>
              <div style={{ fontSize: "0.82rem", color: "var(--muted, #8e9e96)", marginTop: "0.25rem" }}>
                {simulation.snowball.totalMonthsToDebtFree} months · Total interest: {simulation.snowball.totalInterestPaid.formatted}
              </div>
            </div>
          </div>

          <div style={{ fontSize: "0.85rem", fontWeight: 600, marginBottom: "0.5rem" }}>
            Target Elimination Sequence ({activeStrategy}):
          </div>
          <div style={{ display: "grid", gridTemplateColumns: "repeat(auto-fit, minmax(220px, 1fr))", gap: "0.5rem" }}>
            {(activeStrategy === "Avalanche" ? simulation.avalanche.payoffSteps : simulation.snowball.payoffSteps).map((step, idx) => (
              <div
                key={step.liabilityId}
                style={{
                  padding: "0.6rem 0.8rem",
                  borderRadius: "6px",
                  background: "rgba(0,0,0,0.2)",
                  border: "1px solid rgba(255,255,255,0.05)"
                }}
              >
                <div style={{ fontWeight: 600, fontSize: "0.88rem" }}>
                  #{idx + 1} {step.liabilityName}
                </div>
                <div style={{ fontSize: "0.75rem", color: "var(--muted, #8e9e96)" }}>
                  {step.startingBalance.formatted} ({step.interestRatePercent}% APR)
                </div>
                <div style={{ fontSize: "0.78rem", color: "#10b981", marginTop: "0.2rem" }}>
                  Eliminated in Month {step.monthEliminated} ({new Date(step.payoffDate).toLocaleDateString("en-US", { month: "short", year: "numeric" })})
                </div>
              </div>
            ))}
          </div>
        </Card>
      )}

      {showAddLiability && (
        <Card title="Record New Debt or Liability">
          <form className="stack" onSubmit={handleCreateLiability}>
            <div className="grid two">
              <label>
                Liability Name
                <input
                  value={newLiability.name}
                  onChange={(e) => setNewLiability({ ...newLiability, name: e.target.value })}
                  placeholder="e.g. Auto Loan, Credit Card, Equipment Lease"
                  required
                />
              </label>
              <label>
                Lender / Creditor
                <input
                  value={newLiability.lender}
                  onChange={(e) => setNewLiability({ ...newLiability, lender: e.target.value })}
                  placeholder="e.g. Chase, Barclays, Direct Vendor"
                />
              </label>
            </div>
            <div className="grid three">
              <label>
                Original Principal
                <input
                  type="number"
                  step="any"
                  value={newLiability.principal}
                  onChange={(e) => setNewLiability({ ...newLiability, principal: e.target.value })}
                  placeholder="Amount borrowed"
                />
              </label>
              <label>
                Current Remaining Balance
                <input
                  type="number"
                  step="any"
                  value={newLiability.balance}
                  onChange={(e) => setNewLiability({ ...newLiability, balance: e.target.value })}
                  placeholder="Current balance"
                  required
                />
              </label>
              <label>
                Currency
                <select
                  value={newLiability.currency}
                  onChange={(e) => setNewLiability({ ...newLiability, currency: e.target.value })}
                >
                  {POPULAR_CURRENCIES.map((c) => (
                    <option key={c.code} value={c.code}>{c.code} ({c.symbol})</option>
                  ))}
                </select>
              </label>
            </div>
            <div className="grid three">
              <label>
                Annual Interest Rate (%)
                <input
                  type="number"
                  step="0.01"
                  value={newLiability.interestRatePercent}
                  onChange={(e) => setNewLiability({ ...newLiability, interestRatePercent: e.target.value })}
                  placeholder="e.g. 18.5"
                />
              </label>
              <label>
                Monthly Minimum Payment
                <input
                  type="number"
                  step="any"
                  value={newLiability.monthlyPayment}
                  onChange={(e) => setNewLiability({ ...newLiability, monthlyPayment: e.target.value })}
                  placeholder="e.g. 250"
                />
              </label>
              <label>
                Target Payoff / Due Date
                <input
                  type="date"
                  value={newLiability.dueDate}
                  onChange={(e) => setNewLiability({ ...newLiability, dueDate: e.target.value })}
                />
              </label>
            </div>
            <label>
              Notes / Payoff Terms
              <input
                value={newLiability.notes}
                onChange={(e) => setNewLiability({ ...newLiability, notes: e.target.value })}
                placeholder="Specific terms, penalty clauses, or payoff notes"
              />
            </label>
            <button className="btn" type="submit" disabled={busy === "create-liability"}>Record Liability</button>
          </form>
        </Card>
      )}

      {showAddLoan && (
        <Card title="Record Money Lent Out to Others">
          <form className="stack" onSubmit={handleCreateLoan}>
            <div className="grid two">
              <label>
                Borrower / Recipient Name
                <input
                  value={newLoan.borrowerName}
                  onChange={(e) => setNewLoan({ ...newLoan, borrowerName: e.target.value })}
                  placeholder="e.g. Alex, Jordan"
                  required
                />
              </label>
              <label>
                Currency
                <select
                  value={newLoan.currency}
                  onChange={(e) => setNewLoan({ ...newLoan, currency: e.target.value })}
                >
                  {POPULAR_CURRENCIES.map((c) => (
                    <option key={c.code} value={c.code}>{c.code} ({c.symbol})</option>
                  ))}
                </select>
              </label>
            </div>
            <div className="grid two">
              <label>
                Amount Lent
                <input
                  type="number"
                  step="any"
                  value={newLoan.amount}
                  onChange={(e) => setNewLoan({ ...newLoan, amount: e.target.value })}
                  placeholder="e.g. 1000"
                  required
                />
              </label>
              <label>
                Remaining Balance Owed
                <input
                  type="number"
                  step="any"
                  value={newLoan.balanceRemaining}
                  onChange={(e) => setNewLoan({ ...newLoan, balanceRemaining: e.target.value })}
                  placeholder="If partial repayment already occurred"
                />
              </label>
            </div>
            <div className="grid two">
              <label>
                Date Lent
                <input
                  type="date"
                  value={newLoan.lentDate}
                  onChange={(e) => setNewLoan({ ...newLoan, lentDate: e.target.value })}
                  required
                />
              </label>
              <label>
                Expected Repayment Date
                <input
                  type="date"
                  value={newLoan.expectedRepaymentDate}
                  onChange={(e) => setNewLoan({ ...newLoan, expectedRepaymentDate: e.target.value })}
                />
              </label>
            </div>
            <label>
              Context / Notes
              <input
                value={newLoan.notes}
                onChange={(e) => setNewLoan({ ...newLoan, notes: e.target.value })}
                placeholder="Reason or agreed timeline"
              />
            </label>
            <button className="btn" type="submit" disabled={busy === "create-loan"}>Record Lent Money</button>
          </form>
        </Card>
      )}

      <h2 style={{ marginTop: 24 }}>Liabilities &amp; Debt Obligations</h2>
      {liabilities.length === 0 ? (
        <Card title="No Outstanding Liabilities">
          <p className="lede">You have no active liabilities or debts recorded. Any debts you enter will be deducted from your Confirmed Net Worth.</p>
        </Card>
      ) : (
        <div className="grid two">
          {liabilities.map((item) => (
            <Card key={item.id} title={`${item.name} (${item.lender})`}>
              <MoneyView money={item.balance} large />
              <p className="sentence">
                Principal: {item.principal.formatted} · Interest: {item.interestRatePercent}% · Monthly: {item.monthlyPayment.formatted}
              </p>
              {item.dueDate && <p className="sentence">Due Date: {item.dueDate}</p>}
              {item.notes && <p className="lede" style={{ marginTop: 6 }}>{item.notes}</p>}

              {updatingLiabilityId === item.id ? (
                <div className="row" style={{ marginTop: 12 }}>
                  <input
                    type="number"
                    step="any"
                    value={updatedBalance}
                    onChange={(e) => setUpdatedBalance(e.target.value)}
                    placeholder="New balance"
                    style={{ flex: 1 }}
                  />
                  <button className="btn" onClick={() => void handleUpdateLiability(item.id)} disabled={busy === item.id}>Save</button>
                  <button className="btn ghost" onClick={() => setUpdatingLiabilityId(null)}>Cancel</button>
                </div>
              ) : (
                <div className="row" style={{ marginTop: 12 }}>
                  <button
                    className="btn ghost"
                    onClick={() => {
                      setUpdatingLiabilityId(item.id);
                      setUpdatedBalance(String(item.balance.major ?? ""));
                    }}
                  >
                    Update Balance
                  </button>
                  <button
                    className="btn ghost"
                    disabled={busy === item.id}
                    onClick={() => void handleUpdateLiability(item.id, 0)}
                  >
                    Mark as Paid Off
                  </button>
                  <button
                    className="btn ghost"
                    style={{ color: "var(--alert)" }}
                    disabled={busy === `del-${item.id}`}
                    onClick={() => setConfirmDeleteLiability(item)}
                  >
                    Delete
                  </button>
                </div>
              )}
            </Card>
          ))}
        </div>
      )}

      <h2 style={{ marginTop: 32 }}>Counterparty Loans (Money Lent Out)</h2>
      {loans.length === 0 ? (
        <Card title="No Outstanding Receivables">
          <p className="lede">You have no recorded loans out to friends, family, or colleagues.</p>
        </Card>
      ) : (
        <div className="grid two">
          {loans.map((loan) => (
            <Card key={loan.id} title={`Owed by ${loan.borrowerName}`}>
              <MoneyView money={loan.balanceRemaining} large />
              <p className="sentence">
                Original amount: {loan.amount.formatted} · Lent on: {loan.lentDate}
              </p>
              {loan.expectedRepaymentDate && (
                <p className="sentence">Expected repayment: {loan.expectedRepaymentDate}</p>
              )}
              <span className={`badge ${loan.status.toLowerCase()}`}>{loan.status}</span>
              {loan.notes && <p className="lede" style={{ marginTop: 6 }}>{loan.notes}</p>}

              {updatingLoanId === loan.id ? (
                <div className="stack" style={{ marginTop: 12 }}>
                  <div className="row">
                    <input
                      type="number"
                      step="any"
                      value={updatedLoanBalance}
                      onChange={(e) => setUpdatedLoanBalance(e.target.value)}
                      placeholder="Remaining balance"
                      style={{ flex: 1 }}
                    />
                    <select
                      value={updatedLoanStatus}
                      onChange={(e) => setUpdatedLoanStatus(e.target.value)}
                      style={{ width: "auto" }}
                    >
                      <option value="Active">Active</option>
                      <option value="Repaid">Repaid</option>
                      <option value="Defaulted">Defaulted</option>
                    </select>
                  </div>
                  <div className="row">
                    <button className="btn" onClick={() => void handleUpdateLoan(loan.id)} disabled={busy === loan.id}>Save</button>
                    <button className="btn ghost" onClick={() => setUpdatingLoanId(null)}>Cancel</button>
                  </div>
                </div>
              ) : (
                <div className="row" style={{ marginTop: 12 }}>
                  <button
                    className="btn ghost"
                    onClick={() => {
                      setUpdatingLoanId(loan.id);
                      setUpdatedLoanBalance(String(loan.balanceRemaining.major ?? ""));
                      setUpdatedLoanStatus(loan.status);
                    }}
                  >
                    Record Payment
                  </button>
                  <button
                    className="btn ghost"
                    disabled={busy === loan.id}
                    onClick={() => void handleUpdateLoan(loan.id, 0, "Repaid")}
                  >
                    Mark as Settled
                  </button>
                </div>
              )}
            </Card>
          ))}
        </div>
      )}

      <ConfirmModal
        open={confirmDeleteLiability != null}
        title="Delete Liability"
        message={confirmDeleteLiability ? `Remove "${confirmDeleteLiability.name}" (${confirmDeleteLiability.balance.formatted}) from your liabilities list?` : ""}
        confirmLabel="Delete Liability"
        danger
        busy={confirmDeleteLiability != null && busy === `del-${confirmDeleteLiability.id}`}
        onCancel={() => setConfirmDeleteLiability(null)}
        onConfirm={() => { if (confirmDeleteLiability) void handleDeleteLiability(confirmDeleteLiability); }}
      />
    </Shell>
  );
}
