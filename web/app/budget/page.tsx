"use client";

import { FormEvent, useEffect, useState } from "react";
import { Shell, Card, Reveal, ConfirmModal } from "@/components/ui";
import { useBaseCurrency } from "@/components/currency-context";
import { api } from "@/lib/api";
import { failMessage } from "@/lib/feedback";
import { POPULAR_CURRENCIES } from "@/lib/currency";
import type {
  Account, BudgetItem, CalendarItem, Envelope, FamilyRow, IncomePreview, IncomeSource,
  Rule, Subscription, UnassignedCash, BurnVelocityRadar, AiPaydayAllocationPlan
} from "@/lib/types";

function major(value: number | null | undefined) {
  return value == null ? "" : String(value);
}

export default function BudgetPage() {
  const { baseCurrency } = useBaseCurrency();
  const [items, setItems] = useState<BudgetItem[]>([]);
  const [envelopes, setEnvelopes] = useState<Envelope[]>([]);
  const [accounts, setAccounts] = useState<Account[]>([]);
  const [unassigned, setUnassigned] = useState<UnassignedCash | null>(null);
  const [incomeSources, setIncomeSources] = useState<IncomeSource[]>([]);
  const [subscriptions, setSubscriptions] = useState<Subscription[]>([]);
  const [family, setFamily] = useState<FamilyRow[]>([]);
  const [calendar, setCalendar] = useState<CalendarItem[]>([]);
  const [rules, setRules] = useState<Rule[]>([]);
  const [preview, setPreview] = useState<{ slug: string; data: IncomePreview } | null>(null);
  const [drafts, setDrafts] = useState<Record<string, string>>({});
  const [familyDrafts, setFamilyDrafts] = useState<Record<string, string>>({});
  const [message, setMessage] = useState<string | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [busy, setBusy] = useState<string | null>(null);

  const [showRebalance, setShowRebalance] = useState(false);
  const [fromEnvelopeId, setFromEnvelopeId] = useState("");
  const [toEnvelopeId, setToEnvelopeId] = useState("");
  const [rebalanceAmount, setRebalanceAmount] = useState("");
  const [rebalanceNotes, setRebalanceNotes] = useState("");

  const [showPaydayAssign, setShowPaydayAssign] = useState(false);
  const [paydayAmounts, setPaydayAmounts] = useState<Record<string, string>>({});
  const [selectedFundingAccount, setSelectedFundingAccount] = useState("");
  const [radar, setRadar] = useState<BurnVelocityRadar | null>(null);
  const [aiPlan, setAiPlan] = useState<AiPaydayAllocationPlan | null>(null);

  const [showAddEnvelope, setShowAddEnvelope] = useState(false);
  const [newEnvName, setNewEnvName] = useState("");
  const [newEnvClass, setNewEnvClass] = useState("Spend");
  const [newEnvBudget, setNewEnvBudget] = useState("");
  const [newEnvPurpose, setNewEnvPurpose] = useState("");

  const [editingEnvelope, setEditingEnvelope] = useState<{
    id: string; name: string; class: string; plannedAmount: string; purpose: string;
  } | null>(null);
  const [envelopeToDelete, setEnvelopeToDelete] = useState<Envelope | null>(null);

  // Dynamic Income Source form
  const [showAddIncome, setShowAddIncome] = useState(false);
  const [incomeForm, setIncomeForm] = useState({
    name: "", expectedAmount: "", currency: baseCurrency, expectedDayOfMonth: "1",
    reliability: "Reliable", destinationAccountId: "", rule: ""
  });

  // Dynamic Subscription form
  const [showAddSub, setShowAddSub] = useState(false);
  const [subForm, setSubForm] = useState({
    name: "", amount: "", currency: baseCurrency, frequency: "Monthly",
    paymentAccountId: "", nextBillingDate: new Date().toISOString().slice(0, 10), category: "Subscriptions", isBusiness: false
  });

  // Dynamic Family Recipient form
  const [showAddFamily, setShowAddFamily] = useState(false);
  const [familyForm, setFamilyForm] = useState({ name: "", amount: "", purpose: "" });

  const today = new Date();
  const date = today.toISOString().slice(0, 10);

  useEffect(() => {
    setIncomeForm((prev) => ({ ...prev, currency: baseCurrency }));
    setSubForm((prev) => ({ ...prev, currency: baseCurrency }));
  }, [baseCurrency]);

  async function load() {
    const [budgetItems, envs, accs, unassignedDto, sources, subs, familyRows, calendarItems, planRules, radarDto] = await Promise.all([
      api.budget(),
      api.envelopes(),
      api.accounts(),
      api.unassignedCash().catch(() => null),
      api.incomeSources().catch(() => []),
      api.subscriptions().catch(() => []),
      api.family().catch(() => []),
      api.calendar(today.getFullYear(), today.getMonth() + 1).catch(() => []),
      api.rules().catch(() => []),
      api.velocityRadar().catch(() => null)
    ]);
    setItems(budgetItems);
    setEnvelopes(envs);
    setAccounts(accs);
    setUnassigned(unassignedDto);
    setIncomeSources(sources);
    setSubscriptions(subs);
    setFamily(familyRows);
    setCalendar(calendarItems);
    setRules(planRules);
    setRadar(radarDto);
    setDrafts(Object.fromEntries(budgetItems.map((item) => [item.category, major(item.budget.major)])));
    setFamilyDrafts(Object.fromEntries(familyRows.filter((row) => row.kind === "Recurring").map((row) => [row.id, major(row.amount.major)])));
    if (!fromEnvelopeId && envs.length > 0) setFromEnvelopeId(envs[0].id);
    if (!toEnvelopeId && envs.length > 1) setToEnvelopeId(envs[1].id);
    if (!selectedFundingAccount && accs.length > 0) {
      const positiveAcc = accs.find((a) => (a.latestBalance?.minor ?? 0) > 0) ?? accs[0];
      setSelectedFundingAccount(positiveAcc.id);
    }
    if (!subForm.paymentAccountId && accs.length > 0) {
      setSubForm((prev) => ({ ...prev, paymentAccountId: accs[0].id }));
    }
    if (!incomeForm.destinationAccountId && accs.length > 0) {
      setIncomeForm((prev) => ({ ...prev, destinationAccountId: accs[0].id }));
    }
  }

  useEffect(() => {
    void load().catch((err) => setError(failMessage(err)));
  }, []);

  async function handleAiRecommend() {
    setError(null);
    setMessage(null);
    setBusy("ai-alloc");
    try {
      const plan = await api.aiRecommendAllocations();
      setAiPlan(plan);
      const newAmounts: Record<string, string> = {};
      plan.recommendations.forEach((r) => {
        if (r.recommendedAmount > 0) newAmounts[r.envelopeId] = r.recommendedAmount.toFixed(2);
      });
      setPaydayAmounts(newAmounts);
      setShowPaydayAssign(true);
      setMessage(`AI Co-Pilot generated a zero-based allocation: ${plan.summaryRationale}`);
    } catch (err) {
      setError(failMessage(err));
    } finally {
      setBusy(null);
    }
  }

  async function handleBatchAssign() {
    if (!selectedFundingAccount) {
      setError("Select a funding account with available balance.");
      return;
    }
    const assignments = Object.entries(paydayAmounts)
      .map(([envId, amountStr]) => ({
        envelopeId: envId,
        amount: parseFloat(amountStr) || 0,
        accountId: selectedFundingAccount,
        asOf: date,
        notes: "Payday allocation"
      }))
      .filter((a) => a.amount > 0);

    if (assignments.length === 0) {
      setError("Enter at least one envelope allocation amount.");
      return;
    }

    setError(null);
    setMessage(null);
    setBusy("payday-assign");
    try {
      await api.batchAssign(assignments);
      await load();
      setShowPaydayAssign(false);
      setPaydayAmounts({});
      setMessage(`Assigned funds across ${assignments.length} envelope(s).`);
    } catch (err) {
      setError(failMessage(err));
    } finally {
      setBusy(null);
    }
  }

  async function handleRebalance(event: FormEvent) {
    event.preventDefault();
    if (!fromEnvelopeId || !toEnvelopeId || !rebalanceAmount) {
      setError("Pick both source and target envelopes and enter an amount.");
      return;
    }
    setError(null);
    setMessage(null);
    setBusy("rebalance");
    try {
      await api.rebalanceBudget({
        fromEnvelopeId,
        toEnvelopeId,
        amount: Number(rebalanceAmount),
        notes: rebalanceNotes || "Envelope rebalance"
      });
      await load();
      setShowRebalance(false);
      setRebalanceAmount("");
      setRebalanceNotes("");
      setMessage("Rebalanced envelopes. Zero-sum balance preserved.");
    } catch (err) {
      setError(failMessage(err));
    } finally {
      setBusy(null);
    }
  }

  async function saveBudget(event: FormEvent, category: string) {
    event.preventDefault();
    setError(null);
    setMessage(null);
    setBusy(category);
    try {
      await api.updateBudget(category, { amount: Number(drafts[category]) });
      await load();
      setMessage(`${category} budget saved.`);
    } catch (err) {
      setError(failMessage(err));
    } finally {
      setBusy(null);
    }
  }

  async function saveNewEnvelope(e: FormEvent) {
    e.preventDefault();
    if (!newEnvName.trim()) return;
    setError(null);
    setBusy("create-envelope");
    try {
      await api.createEnvelope({
        name: newEnvName.trim(),
        class: newEnvClass,
        plannedAmount: newEnvBudget ? parseFloat(newEnvBudget) : 0,
        purpose: newEnvPurpose.trim() || undefined
      });
      setShowAddEnvelope(false);
      setNewEnvName("");
      setNewEnvBudget("");
      setNewEnvPurpose("");
      await load();
      setMessage("Envelope created successfully.");
    } catch (err) {
      setError(failMessage(err));
    } finally {
      setBusy(null);
    }
  }

  async function handleSaveEditEnvelope(e: FormEvent) {
    e.preventDefault();
    if (!editingEnvelope || !editingEnvelope.name.trim()) return;
    setError(null);
    setMessage(null);
    setBusy("edit-envelope");
    try {
      await api.updateEnvelope(editingEnvelope.id, {
        name: editingEnvelope.name.trim(),
        class: editingEnvelope.class,
        plannedAmount: editingEnvelope.plannedAmount !== "" ? parseFloat(editingEnvelope.plannedAmount) : undefined,
        purpose: editingEnvelope.purpose.trim() || undefined
      });
      const updatedName = editingEnvelope.name;
      setEditingEnvelope(null);
      await load();
      setMessage(`Envelope "${updatedName}" updated.`);
    } catch (err) {
      setError(failMessage(err));
    } finally {
      setBusy(null);
    }
  }

  async function confirmDeleteEnvelope() {
    if (!envelopeToDelete) return;
    const env = envelopeToDelete;
    setError(null);
    setMessage(null);
    setBusy(`delete-${env.id}`);
    try {
      await api.deleteEnvelope(env.id);
      setEnvelopeToDelete(null);
      await load();
      setMessage(`Envelope "${env.name}" was removed/archived.`);
    } catch (err) {
      setError(failMessage(err));
    } finally {
      setBusy(null);
    }
  }

  async function handleCreateIncomeSource(e: FormEvent) {
    e.preventDefault();
    if (!incomeForm.name.trim()) return;
    setError(null);
    setBusy("create-income");
    try {
      await api.createIncomeSource({
        name: incomeForm.name.trim(),
        expectedAmount: Number(incomeForm.expectedAmount) || 0,
        currency: incomeForm.currency,
        expectedDayOfMonth: Number(incomeForm.expectedDayOfMonth) || 1,
        reliability: incomeForm.reliability,
        destinationAccountId: incomeForm.destinationAccountId || null,
        rule: incomeForm.rule.trim() || undefined
      });
      setShowAddIncome(false);
      setIncomeForm({ name: "", expectedAmount: "", currency: baseCurrency, expectedDayOfMonth: "1", reliability: "Reliable", destinationAccountId: accounts[0]?.id ?? "", rule: "" });
      await load();
      setMessage("Income source added.");
    } catch (err) {
      setError(failMessage(err));
    } finally {
      setBusy(null);
    }
  }

  async function handlePreviewIncome(slug: string) {
    setError(null);
    setBusy(`preview-${slug}`);
    try {
      setPreview({ slug, data: await api.incomePreview(slug, date) });
    } catch (err) {
      setError(failMessage(err));
    } finally {
      setBusy(null);
    }
  }

  async function handleConfirmIncome() {
    if (!preview) return;
    setError(null);
    setBusy("confirm-income");
    try {
      await api.incomeConfirm(preview.slug, date);
      setPreview(null);
      await load();
      setMessage("Income receipt and planned allocation transfers recorded.");
    } catch (err) {
      setError(failMessage(err));
    } finally {
      setBusy(null);
    }
  }

  async function handleCreateSubscription(e: FormEvent) {
    e.preventDefault();
    if (!subForm.name.trim() || !subForm.paymentAccountId) return;
    setError(null);
    setBusy("create-sub");
    try {
      await api.createSubscription({
        name: subForm.name.trim(),
        amount: Number(subForm.amount) || 0,
        currency: subForm.currency,
        frequency: subForm.frequency,
        paymentAccountId: subForm.paymentAccountId,
        nextBillingDate: subForm.nextBillingDate,
        category: subForm.category || "Subscriptions",
        isBusiness: subForm.isBusiness,
        isActive: true
      });
      setShowAddSub(false);
      setSubForm({ name: "", amount: "", currency: baseCurrency, frequency: "Monthly", paymentAccountId: accounts[0]?.id ?? "", nextBillingDate: date, category: "Subscriptions", isBusiness: false });
      await load();
      setMessage("Subscription added.");
    } catch (err) {
      setError(failMessage(err));
    } finally {
      setBusy(null);
    }
  }

  async function handleCreateFamily(e: FormEvent) {
    e.preventDefault();
    if (!familyForm.name.trim()) return;
    setError(null);
    setBusy("create-family");
    try {
      await api.createFamilyRecipient({
        name: familyForm.name.trim(),
        recurringAmount: familyForm.amount ? Number(familyForm.amount) : null,
        currency: baseCurrency,
        purpose: familyForm.purpose.trim() || "Monthly support",
        isRecurring: true
      });
      setShowAddFamily(false);
      setFamilyForm({ name: "", amount: "", purpose: "" });
      await load();
      setMessage("Family support recipient added.");
    } catch (err) {
      setError(failMessage(err));
    } finally {
      setBusy(null);
    }
  }

  async function saveFamily(event: FormEvent, row: FamilyRow) {
    event.preventDefault();
    setError(null);
    setMessage(null);
    setBusy(row.id);
    try {
      await api.updateFamily(row.id, { amount: Number(familyDrafts[row.id]), purpose: row.purpose });
      await load();
      setMessage(`${row.recipient} saved.`);
    } catch (err) {
      setError(failMessage(err));
    } finally {
      setBusy(null);
    }
  }

  return (
    <Shell>
      <div style={{ display: "flex", justifyContent: "space-between", alignItems: "flex-start", flexWrap: "wrap", gap: "1rem", marginBottom: "0.5rem" }}>
        <div>
          <h1>Zero-Based Envelope Budgeting</h1>
          <p className="lede">Give every unit of {baseCurrency} a job. Manage envelopes, income streams, subscriptions, and pacing.</p>
        </div>
        <button className="btn" onClick={() => setShowAddEnvelope(!showAddEnvelope)}>
          {showAddEnvelope ? "Cancel" : "+ Add Envelope"}
        </button>
      </div>

      {showAddEnvelope && (
        <Card title="Add a New Spending Envelope">
          <form className="stack" onSubmit={saveNewEnvelope}>
            <div className="grid two">
              <label>
                Envelope Name *
                <input required placeholder="e.g. Groceries, Gym, Dining Out" value={newEnvName} onChange={(e) => setNewEnvName(e.target.value)} />
              </label>
              <label>
                Envelope Class
                <select value={newEnvClass} onChange={(e) => setNewEnvClass(e.target.value)}>
                  <option value="Spend">Spend (Daily discretionary & lifestyle)</option>
                  <option value="Committed">Committed (Rent, utilities, fixed bills)</option>
                  <option value="Sinking">Sinking Fund (Planned irregular expenses)</option>
                  <option value="Savings">Savings (Long-term goals)</option>
                  <option value="Emergency">Emergency Reserve</option>
                  <option value="Business">Business Operating</option>
                  <option value="Investment">Investment & Wealth</option>
                </select>
              </label>
            </div>
            <div className="grid two">
              <label>
                Monthly Planned Budget ({baseCurrency})
                <input type="number" step="any" min="0" placeholder="0.00" value={newEnvBudget} onChange={(e) => setNewEnvBudget(e.target.value)} />
              </label>
              <label>
                Purpose or Operating Rule
                <input placeholder="e.g. Weekly groceries and household supplies" value={newEnvPurpose} onChange={(e) => setNewEnvPurpose(e.target.value)} />
              </label>
            </div>
            <div className="row">
              <button className="btn" type="submit" disabled={busy === "create-envelope"}>Create Envelope</button>
              <button className="btn ghost" type="button" onClick={() => setShowAddEnvelope(false)}>Cancel</button>
            </div>
          </form>
        </Card>
      )}

      {editingEnvelope && (
        <Card title={`Edit Envelope: ${editingEnvelope.name}`}>
          <form className="stack" onSubmit={handleSaveEditEnvelope}>
            <div className="grid two">
              <label>
                Envelope Name *
                <input required value={editingEnvelope.name} onChange={(e) => setEditingEnvelope({ ...editingEnvelope, name: e.target.value })} />
              </label>
              <label>
                Envelope Class
                <select value={editingEnvelope.class} onChange={(e) => setEditingEnvelope({ ...editingEnvelope, class: e.target.value })}>
                  <option value="Spend">Spend</option>
                  <option value="Committed">Committed</option>
                  <option value="Sinking">Sinking</option>
                  <option value="Savings">Savings</option>
                  <option value="Emergency">Emergency</option>
                  <option value="Business">Business</option>
                  <option value="Investment">Investment</option>
                </select>
              </label>
            </div>
            <div className="grid two">
              <label>
                Monthly Planned Budget ({baseCurrency})
                <input type="number" step="any" min="0" value={editingEnvelope.plannedAmount} onChange={(e) => setEditingEnvelope({ ...editingEnvelope, plannedAmount: e.target.value })} />
              </label>
              <label>
                Purpose
                <input value={editingEnvelope.purpose} onChange={(e) => setEditingEnvelope({ ...editingEnvelope, purpose: e.target.value })} />
              </label>
            </div>
            <div className="row">
              <button className="btn" type="submit" disabled={busy === "edit-envelope"}>Save Changes</button>
              <button className="btn ghost" type="button" onClick={() => setEditingEnvelope(null)}>Cancel</button>
            </div>
          </form>
        </Card>
      )}

      {message && <p className="sentence">{message}</p>}
      {error && <p className="error">{error}</p>}

      {unassigned && (
        <div style={{
          padding: "1.25rem 1.5rem",
          borderRadius: "10px",
          background: (unassigned.unassignedCash.minor ?? 0) > 0 ? "rgba(30, 224, 135, 0.1)" : unassigned.isFullyAssigned ? "rgba(255,255,255,0.03)" : "rgba(240, 90, 74, 0.1)",
          border: `1px solid ${(unassigned.unassignedCash.minor ?? 0) > 0 ? "rgba(30, 224, 135, 0.3)" : unassigned.isFullyAssigned ? "var(--line)" : "rgba(240, 90, 74, 0.35)"}`,
          marginBottom: "1.25rem"
        }}>
          <div style={{ display: "flex", justifyContent: "space-between", alignItems: "center", flexWrap: "wrap", gap: "1rem" }}>
            <div>
              <div style={{ fontSize: "0.78rem", textTransform: "uppercase", letterSpacing: "0.06em", color: "var(--muted)", fontWeight: 600 }}>
                Zero-Based Cash Allocation Status
              </div>
              <div style={{ fontSize: "1.5rem", fontWeight: 700, marginTop: "0.2rem" }}>
                {unassigned.unassignedCash.formatted}{" "}
                <span style={{ fontSize: "0.85rem", fontWeight: 400, color: "var(--muted)" }}>unassigned</span>
              </div>
              <p className="sentence" style={{ margin: "0.3rem 0 0" }}>{unassigned.sentence}</p>
            </div>
            {(unassigned.unassignedCash.minor ?? 0) > 0 && (
              <div className="row" style={{ gap: "0.5rem" }}>
                <button type="button" className="btn" disabled={busy === "ai-alloc"} onClick={() => void handleAiRecommend()}>
                  {busy === "ai-alloc" ? "Consulting AI…" : "AI Auto-Fill Allocation"}
                </button>
                <button type="button" className="btn ghost" onClick={() => setShowPaydayAssign((v) => !v)}>
                  {showPaydayAssign ? "Hide Tool" : "Manual Allocation"}
                </button>
              </div>
            )}
          </div>

          {showPaydayAssign && (
            <div style={{ marginTop: "1.25rem", paddingTop: "1.25rem", borderTop: "1px solid var(--line)" }}>
              {aiPlan && (
                <p className="sentence" style={{ color: "var(--accent)", marginBottom: "0.75rem" }}>
                  AI Strategy: {aiPlan.summaryRationale}
                </p>
              )}
              <div style={{ marginBottom: "1rem", maxWidth: "340px" }}>
                <label>
                  Funding Account
                  <select value={selectedFundingAccount} onChange={(e) => setSelectedFundingAccount(e.target.value)}>
                    {accounts.map((a) => (
                      <option key={a.id} value={a.id}>{a.name} ({a.latestBalance?.formatted ?? "No balance"})</option>
                    ))}
                  </select>
                </label>
              </div>
              <div style={{ display: "grid", gridTemplateColumns: "repeat(auto-fit, minmax(220px, 1fr))", gap: "0.75rem", marginBottom: "1rem" }}>
                {envelopes.map((env) => {
                  const rec = aiPlan?.recommendations.find((r) => r.envelopeId === env.id);
                  return (
                    <div key={env.id} style={{ background: "rgba(0,0,0,0.2)", padding: "0.75rem", borderRadius: "6px", border: "1px solid var(--line)" }}>
                      <div style={{ fontWeight: 600, fontSize: "0.88rem" }}>{env.name}</div>
                      <div style={{ fontSize: "0.75rem", color: "var(--muted)", marginBottom: "0.4rem" }}>{env.purpose || env.class}</div>
                      <input
                        type="number"
                        step="0.01"
                        placeholder="0.00"
                        value={paydayAmounts[env.id] ?? ""}
                        onChange={(e) => setPaydayAmounts((prev) => ({ ...prev, [env.id]: e.target.value }))}
                      />
                      {rec && rec.recommendedAmount > 0 && (
                        <div style={{ marginTop: "0.35rem", fontSize: "0.72rem", color: "var(--accent)" }}>{rec.rationale}</div>
                      )}
                    </div>
                  );
                })}
              </div>
              <div className="row" style={{ gap: "0.75rem" }}>
                <button type="button" className="btn" disabled={busy === "payday-assign"} onClick={() => void handleBatchAssign()}>
                  {busy === "payday-assign" ? "Assigning…" : "Confirm & Assign"}
                </button>
                <button type="button" className="btn ghost" onClick={() => { setPaydayAmounts({}); setShowPaydayAssign(false); setAiPlan(null); }}>Cancel</button>
              </div>
            </div>
          )}
        </div>
      )}

      {radar && radar.items.length > 0 && (
        <Card title="Burn Velocity Radar">
          <p className="sentence" style={{ margin: "0 0 1rem" }}>
            {radar.overallAssessment} (Day {radar.daysElapsedInMonth} of {radar.totalDaysInMonth})
          </p>
          <div style={{ display: "grid", gridTemplateColumns: "repeat(auto-fit, minmax(260px, 1fr))", gap: "0.75rem" }}>
            {radar.items.map((item) => {
              const isCrit = item.status === "Critical";
              const isCaut = item.status === "Caution";
              const badgeColor = isCrit ? "var(--alert)" : isCaut ? "var(--watch)" : "var(--accent)";
              const borderColor = isCrit ? "rgba(240,90,74,0.4)" : isCaut ? "rgba(224,168,74,0.4)" : "var(--line)";
              return (
                <div key={item.envelopeId} style={{ background: "rgba(0,0,0,0.2)", padding: "0.85rem", borderRadius: "8px", border: `1px solid ${borderColor}` }}>
                  <div style={{ display: "flex", justifyContent: "space-between", alignItems: "center", marginBottom: "0.3rem" }}>
                    <strong style={{ fontSize: "0.92rem" }}>{item.envelopeName}</strong>
                    <span className="badge" style={{ color: badgeColor }}>{item.status.toUpperCase()}</span>
                  </div>
                  <div style={{ fontSize: "0.78rem", color: "var(--muted)", marginBottom: "0.35rem" }}>
                    {item.remainingAmount.formatted} left / {item.budgetedAmount.formatted} assigned
                  </div>
                  <div style={{ fontSize: "0.8rem", color: isCrit ? "#fca5a5" : isCaut ? "#fde68a" : "var(--muted)" }}>
                    {item.message}
                  </div>
                </div>
              );
            })}
          </div>
        </Card>
      )}

      <div className="row" style={{ gap: 8, margin: "16px 0" }}>
        <button className="btn ghost" onClick={() => setShowRebalance((v) => !v)}>
          {showRebalance ? "Hide Rebalance" : "Roll with the punches (Rebalance envelopes)"}
        </button>
      </div>

      {showRebalance && (
        <Reveal watch={showRebalance}>
          <Card title="Roll with the punches (Envelope rebalance)">
            <form className="stack" onSubmit={handleRebalance}>
              <div className="grid two">
                <label>
                  Move money from
                  <select value={fromEnvelopeId} onChange={(e) => setFromEnvelopeId(e.target.value)}>
                    {envelopes.map((e) => <option key={e.id} value={e.id}>{e.name} ({e.class})</option>)}
                  </select>
                </label>
                <label>
                  To envelope
                  <select value={toEnvelopeId} onChange={(e) => setToEnvelopeId(e.target.value)}>
                    {envelopes.filter((e) => e.id !== fromEnvelopeId).map((e) => <option key={e.id} value={e.id}>{e.name} ({e.class})</option>)}
                  </select>
                </label>
              </div>
              <div className="grid two">
                <input value={rebalanceAmount} onChange={(e) => setRebalanceAmount(e.target.value)} placeholder={`Amount (${baseCurrency})`} inputMode="decimal" />
                <input value={rebalanceNotes} onChange={(e) => setRebalanceNotes(e.target.value)} placeholder="Notes (optional)" />
              </div>
              <button className="btn" type="submit" disabled={busy === "rebalance"}>Execute Zero-Sum Rebalance</button>
            </form>
          </Card>
        </Reveal>
      )}

      <div className="grid two">
        {items.map((item) => {
          const env = envelopes.find((e) => (item.envelopeId && e.id === item.envelopeId) || e.name.toLowerCase() === item.category.toLowerCase());
          return (
            <Card key={item.category} title={item.category}>
              <div style={{ display: "flex", justifyContent: "space-between", alignItems: "center", marginBottom: "0.5rem" }}>
                <span className={`badge ${item.status.toLowerCase()}`}>{item.status}</span>
                {env && <span style={{ fontSize: "0.75rem", color: "var(--muted)" }}>{env.class}</span>}
              </div>
              <p className="sentence">{item.sentence}</p>
              <p className="lede">Actual {item.actual.formatted} · remaining {item.remaining.formatted} · {item.percentUsed}</p>
              <form className="row" onSubmit={(event) => saveBudget(event, item.category)}>
                <input
                  value={drafts[item.category] ?? ""}
                  onChange={(e) => setDrafts((current) => ({ ...current, [item.category]: e.target.value }))}
                  inputMode="decimal"
                  aria-label={`${item.category} budget`}
                />
                <button className="btn" type="submit" disabled={busy === item.category}>Save</button>
              </form>
              {env && (
                <div className="row" style={{ marginTop: "0.75rem", justifyContent: "space-between", borderTop: "1px solid var(--line)", paddingTop: "0.5rem" }}>
                  <button
                    type="button"
                    className="btn ghost"
                    onClick={() => setEditingEnvelope({ id: env.id, name: env.name, class: env.class || "Spend", plannedAmount: item.budget.major != null ? String(item.budget.major) : "", purpose: env.purpose || "" })}
                  >
                    Edit
                  </button>
                  <button type="button" className="btn ghost" style={{ color: "var(--alert)" }} onClick={() => setEnvelopeToDelete(env)}>
                    Delete
                  </button>
                </div>
              )}
            </Card>
          );
        })}
      </div>

      {/* Dynamic Income Sources & Payday Waterfall */}
      <div style={{ marginTop: 24 }}>
        <Card title="Income Sources & Payday Schedule">
          <div className="row" style={{ justifyContent: "space-between", marginBottom: 12 }}>
            <p className="lede" style={{ margin: 0 }}>Configure your expected paychecks or retainers to power the 30/60/90-day forecast and payday allocation previews.</p>
            <button className="btn ghost" onClick={() => setShowAddIncome((v) => !v)}>
              {showAddIncome ? "Cancel" : "+ Add Income Source"}
            </button>
          </div>

          {showAddIncome && (
            <form className="stack" onSubmit={handleCreateIncomeSource} style={{ marginBottom: 16 }}>
              <div className="grid three">
                <label>Name *<input required placeholder="e.g. Monthly Salary" value={incomeForm.name} onChange={(e) => setIncomeForm({ ...incomeForm, name: e.target.value })} /></label>
                <label>Expected Amount *<input type="number" step="any" required placeholder="4500" value={incomeForm.expectedAmount} onChange={(e) => setIncomeForm({ ...incomeForm, expectedAmount: e.target.value })} /></label>
                <label>Currency
                  <select value={incomeForm.currency} onChange={(e) => setIncomeForm({ ...incomeForm, currency: e.target.value })}>
                    {POPULAR_CURRENCIES.map((c) => <option key={c.code} value={c.code}>{c.code}</option>)}
                  </select>
                </label>
              </div>
              <div className="grid three">
                <label>Expected Day (1–31)<input type="number" min="1" max="31" value={incomeForm.expectedDayOfMonth} onChange={(e) => setIncomeForm({ ...incomeForm, expectedDayOfMonth: e.target.value })} /></label>
                <label>Reliability
                  <select value={incomeForm.reliability} onChange={(e) => setIncomeForm({ ...incomeForm, reliability: e.target.value })}>
                    <option value="Reliable">Reliable (Primary lifestyle)</option>
                    <option value="Strategic">Strategic / Variable</option>
                  </select>
                </label>
                <label>Deposit Account
                  <select value={incomeForm.destinationAccountId} onChange={(e) => setIncomeForm({ ...incomeForm, destinationAccountId: e.target.value })}>
                    <option value="">Select account</option>
                    {accounts.map((a) => <option key={a.id} value={a.id}>{a.name}</option>)}
                  </select>
                </label>
              </div>
              <button className="btn" type="submit" disabled={busy === "create-income"}>Save Income Source</button>
            </form>
          )}

          {incomeSources.length === 0 ? (
            <p className="lede">No income sources configured yet.</p>
          ) : (
            <table className="table">
              <thead><tr><th>Source</th><th>Expected</th><th>Payday</th><th>Reliability</th><th>Actions</th></tr></thead>
              <tbody>
                {incomeSources.map((src) => (
                  <tr key={src.id}>
                    <td><strong>{src.name}</strong></td>
                    <td>{src.expectedAmount.formatted}</td>
                    <td>Day {src.expectedDayOfMonth}</td>
                    <td><span className="badge">{src.reliability}</span></td>
                    <td>
                      <div className="row" style={{ gap: 6 }}>
                        <button className="btn ghost" disabled={busy === `preview-${src.slug}`} onClick={() => void handlePreviewIncome(src.slug)}>Preview Payday</button>
                        <button className="btn ghost" style={{ color: "var(--alert)" }} onClick={async () => { await api.deleteIncomeSource(src.id); await load(); }}>Delete</button>
                      </div>
                    </td>
                  </tr>
                ))}
              </tbody>
            </table>
          )}
        </Card>
      </div>

      {preview && (
        <Reveal watch={preview.slug}>
          <Card title={preview.data.planName}>
            <p className="sentence">{preview.data.sentence}</p>
            <ul>{preview.data.lines.map((line) => <li key={line.label}>{line.label}: {line.amount.formatted}</li>)}</ul>
            <div className="row" style={{ gap: 8 }}>
              {preview.data.canConfirm && <button className="btn" disabled={busy === "confirm-income"} onClick={() => void handleConfirmIncome()}>Confirm & Record Income</button>}
              <button className="btn ghost" onClick={() => setPreview(null)}>Close</button>
            </div>
          </Card>
        </Reveal>
      )}

      {/* Subscriptions & Recurring Bills */}
      <div style={{ marginTop: 16 }}>
        <Card title="Subscriptions & Recurring Bills">
          <div className="row" style={{ justifyContent: "space-between", marginBottom: 12 }}>
            <p className="lede" style={{ margin: 0 }}>Track upcoming renewals so Cash Flow Forecast and funding alerts stay accurate.</p>
            <button className="btn ghost" onClick={() => setShowAddSub((v) => !v)}>
              {showAddSub ? "Cancel" : "+ Add Subscription"}
            </button>
          </div>

          {showAddSub && (
            <form className="stack" onSubmit={handleCreateSubscription} style={{ marginBottom: 16 }}>
              <div className="grid three">
                <label>Name *<input required placeholder="e.g. Spotify, Cloud Hosting" value={subForm.name} onChange={(e) => setSubForm({ ...subForm, name: e.target.value })} /></label>
                <label>Amount *<input type="number" step="any" required placeholder="15.00" value={subForm.amount} onChange={(e) => setSubForm({ ...subForm, amount: e.target.value })} /></label>
                <label>Currency
                  <select value={subForm.currency} onChange={(e) => setSubForm({ ...subForm, currency: e.target.value })}>
                    {POPULAR_CURRENCIES.map((c) => <option key={c.code} value={c.code}>{c.code}</option>)}
                  </select>
                </label>
              </div>
              <div className="grid three">
                <label>Payment Account *
                  <select required value={subForm.paymentAccountId} onChange={(e) => setSubForm({ ...subForm, paymentAccountId: e.target.value })}>
                    <option value="">Select account</option>
                    {accounts.map((a) => <option key={a.id} value={a.id}>{a.name}</option>)}
                  </select>
                </label>
                <label>Next Billing Date<input type="date" value={subForm.nextBillingDate} onChange={(e) => setSubForm({ ...subForm, nextBillingDate: e.target.value })} /></label>
                <label>Frequency
                  <select value={subForm.frequency} onChange={(e) => setSubForm({ ...subForm, frequency: e.target.value })}>
                    <option value="Monthly">Monthly</option>
                    <option value="Yearly">Yearly</option>
                    <option value="Weekly">Weekly</option>
                  </select>
                </label>
              </div>
              <label style={{ display: "flex", alignItems: "center", gap: 8 }}>
                <input type="checkbox" checked={subForm.isBusiness} onChange={(e) => setSubForm({ ...subForm, isBusiness: e.target.checked })} style={{ width: "auto" }} />
                <span>Business subscription</span>
              </label>
              <button className="btn" type="submit" disabled={busy === "create-sub"}>Save Subscription</button>
            </form>
          )}

          {subscriptions.length === 0 ? (
            <p className="lede">No active subscriptions recorded.</p>
          ) : (
            <table className="table">
              <thead><tr><th>Name</th><th>Amount</th><th>Frequency</th><th>Next Billing</th><th>Actions</th></tr></thead>
              <tbody>
                {subscriptions.map((sub) => (
                  <tr key={sub.id}>
                    <td><strong>{sub.name}</strong> {sub.isBusiness && <span className="badge">Business</span>}</td>
                    <td>{sub.amount.formatted}</td>
                    <td>{sub.frequency}</td>
                    <td>{sub.nextBillingDate}</td>
                    <td>
                      <button className="btn ghost" style={{ color: "var(--alert)" }} onClick={async () => { await api.deleteSubscription(sub.id); await load(); }}>Delete</button>
                    </td>
                  </tr>
                ))}
              </tbody>
            </table>
          )}
        </Card>
      </div>

      {/* Family Support */}
      <div style={{ marginTop: 16 }}>
        <Card title="Family Commitments & Support">
          <div className="row" style={{ justifyContent: "space-between", marginBottom: 12 }}>
            <p className="lede" style={{ margin: 0 }}>Track recurring family stipends separately from one-off gifts.</p>
            <button className="btn ghost" onClick={() => setShowAddFamily((v) => !v)}>
              {showAddFamily ? "Cancel" : "+ Add Family Line"}
            </button>
          </div>
          {showAddFamily && (
            <form className="stack" onSubmit={handleCreateFamily} style={{ marginBottom: 14 }}>
              <div className="grid three">
                <input required placeholder="Recipient name" value={familyForm.name} onChange={(e) => setFamilyForm({ ...familyForm, name: e.target.value })} />
                <input type="number" step="any" placeholder={`Monthly amount (${baseCurrency})`} value={familyForm.amount} onChange={(e) => setFamilyForm({ ...familyForm, amount: e.target.value })} />
                <input placeholder="Purpose (e.g. Tuition, Allowance)" value={familyForm.purpose} onChange={(e) => setFamilyForm({ ...familyForm, purpose: e.target.value })} />
              </div>
              <button className="btn" type="submit" disabled={busy === "create-family"}>Save Family Recipient</button>
            </form>
          )}
          {family.length === 0 ? (
            <p className="lede">No family support commitments configured.</p>
          ) : family.map((row) => (
            <div key={row.id} className="stack" style={{ marginBottom: 12 }}>
              <p className="sentence">{row.recipient} · {row.kind} · {row.amount.formatted} · {row.purpose}</p>
              {row.kind === "Recurring" && (
                <form className="row" onSubmit={(event) => saveFamily(event, row)}>
                  <input value={familyDrafts[row.id] ?? ""} onChange={(e) => setFamilyDrafts((c) => ({ ...c, [row.id]: e.target.value }))} inputMode="decimal" />
                  <button className="btn" type="submit" disabled={busy === row.id}>Save</button>
                  <button className="btn ghost" type="button" style={{ color: "var(--alert)" }} onClick={async () => { await api.deleteFamilyRecipient(row.id); await load(); }}>Delete</button>
                </form>
              )}
            </div>
          ))}
        </Card>
      </div>

      {calendar.length > 0 && (
        <div style={{ marginTop: 16 }}>
          <Card title="This month's cash-flow calendar">
            <table className="table">
              <tbody>
                {calendar.map((c, idx) => (
                  <tr key={`${c.date}-${c.title}-${idx}`}>
                    <td>{c.date}</td>
                    <td>{c.title}</td>
                    <td><span className="badge">{c.kind}</span></td>
                    <td>{c.amount?.formatted ?? "—"}</td>
                  </tr>
                ))}
              </tbody>
            </table>
          </Card>
        </div>
      )}

      {rules.length > 0 && (
        <div style={{ marginTop: 16 }}>
          <Card title="Active financial discipline rules">
            {rules.map((r) => (
              <p key={r.id} className="sentence"><strong>{r.title}.</strong> {r.action} ({r.control})</p>
            ))}
          </Card>
        </div>
      )}

      <ConfirmModal
        open={envelopeToDelete !== null}
        title={`Delete "${envelopeToDelete?.name ?? ""}"?`}
        message="If transactions are linked to this envelope, it will be safely archived. Otherwise it will be permanently deleted."
        confirmLabel="Remove Envelope"
        danger
        busy={busy === `delete-${envelopeToDelete?.id}`}
        onConfirm={() => void confirmDeleteEnvelope()}
        onCancel={() => setEnvelopeToDelete(null)}
      />
    </Shell>
  );
}
