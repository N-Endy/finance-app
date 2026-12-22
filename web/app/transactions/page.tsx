"use client";

import { ChangeEvent, FormEvent, useEffect, useState } from "react";
import { Shell, Card, Reveal } from "@/components/ui";
import { useBaseCurrency } from "@/components/currency-context";
import { AskLedger } from "@/components/ask-ledger";
import { OfflineIndicator } from "@/components/offline-indicator";
import { api } from "@/lib/api";
import { failMessage } from "@/lib/feedback";
import { formatCurrency, POPULAR_CURRENCIES } from "@/lib/currency";
import { savePendingTransaction, useOfflineQueue } from "@/lib/offline-queue";
import type { Account, Category, Preview, StatementParseResult, Transaction, NaturalLanguageParseResult } from "@/lib/types";

const ACCOUNTS_CACHE_KEY = "financeos:cached-accounts";
const CATEGORIES_CACHE_KEY = "financeos:cached-categories";

export default function TransactionsPage() {
  const { baseCurrency } = useBaseCurrency();
  const [rows, setRows] = useState<Transaction[]>([]);
  const [accounts, setAccounts] = useState<Account[]>([]);
  const [categories, setCategories] = useState<Category[]>([]);
  const [text, setText] = useState("");
  const [preview, setPreview] = useState<Preview | null>(null);
  const [aiParsed, setAiParsed] = useState<NaturalLanguageParseResult | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [message, setMessage] = useState<string | null>(null);
  const [busy, setBusy] = useState<string | null>(null);
  const [showDetail, setShowDetail] = useState(false);
  const [activeTab, setActiveTab] = useState<"quick" | "statement">("quick");

  const { isOnline } = useOfflineQueue();

  // Statement Ingestion State
  const [statementText, setStatementText] = useState("");
  const [bankFormat, setBankFormat] = useState("auto");
  const [selectedAccountId, setSelectedAccountId] = useState("");
  const [parseResult, setParseResult] = useState<StatementParseResult | null>(null);
  const [selectedDraftIndices, setSelectedDraftIndices] = useState<Set<number>>(new Set());

  // Detailed entry state (supports true offline queueing)
  const [detail, setDetail] = useState({
    date: new Date().toISOString().slice(0, 10),
    type: "Expense",
    accountId: "",
    counterpartyAccountId: "",
    categoryId: "",
    currency: baseCurrency,
    amount: "",
    fee: "0",
    description: "",
    isBusiness: false
  });

  // Inline edit state (preserves full metadata!)
  const [editingTx, setEditingTx] = useState<Transaction | null>(null);
  const [editForm, setEditForm] = useState({
    date: "",
    type: "Expense",
    accountId: "",
    counterpartyAccountId: "",
    categoryId: "",
    currency: baseCurrency,
    amount: "",
    fee: "0",
    description: ""
  });

  useEffect(() => {
    setDetail((prev) => ({ ...prev, currency: prev.accountId ? prev.currency : baseCurrency }));
  }, [baseCurrency]);

  async function load() {
    try {
      const [txs, accs, cats] = await Promise.all([
        api.transactions(),
        api.accounts(),
        api.categories().catch(() => [])
      ]);
      setRows(txs);
      setAccounts(accs);
      setCategories(cats);
      if (typeof window !== "undefined") {
        window.localStorage.setItem(ACCOUNTS_CACHE_KEY, JSON.stringify(accs));
        window.localStorage.setItem(CATEGORIES_CACHE_KEY, JSON.stringify(cats));
      }
      if (!selectedAccountId && accs.length > 0) setSelectedAccountId(accs[0].id);
      if (!detail.accountId && accs.length > 0) {
        setDetail((prev) => ({ ...prev, accountId: accs[0].id, currency: accs[0].currency || baseCurrency }));
      }
    } catch (err) {
      if (!navigator.onLine && typeof window !== "undefined") {
        const cachedAccs = JSON.parse(window.localStorage.getItem(ACCOUNTS_CACHE_KEY) || "[]") as Account[];
        const cachedCats = JSON.parse(window.localStorage.getItem(CATEGORIES_CACHE_KEY) || "[]") as Category[];
        setAccounts(cachedAccs);
        setCategories(cachedCats);
        setShowDetail(true);
        if (cachedAccs.length > 0 && !detail.accountId) {
          setDetail((prev) => ({ ...prev, accountId: cachedAccs[0].id, currency: cachedAccs[0].currency || baseCurrency }));
        }
      } else {
        setError(failMessage(err));
      }
    }
  }

  useEffect(() => {
    void load();
  }, []);

  async function previewQuick(event: FormEvent) {
    event.preventDefault();
    setError(null);
    setBusy("preview");
    try {
      setPreview(await api.preview({ text }));
      setAiParsed(null);
    } catch (err) {
      setError(failMessage(err));
    } finally {
      setBusy(null);
    }
  }

  async function handleAiParse(event?: FormEvent) {
    if (event) event.preventDefault();
    if (!text.trim()) return;
    if (!isOnline) {
      setShowDetail(true);
      setMessage("You are offline — use the Detailed Entry form below to queue transactions locally.");
      return;
    }
    setError(null);
    setMessage(null);
    setBusy("ai-parse");
    try {
      const res = await api.aiParseTx(text);
      setAiParsed(res);
      setPreview(null);
      if (!res.success) setError(res.summary);
    } catch (err) {
      setError(failMessage(err));
    } finally {
      setBusy(null);
    }
  }

  async function confirmAiParse() {
    if (!aiParsed?.proposedTransaction) return;
    setError(null);
    setMessage(null);
    setBusy("confirm-ai");
    try {
      if (!isOnline) {
        await savePendingTransaction(aiParsed.proposedTransaction, aiParsed.summary);
        setAiParsed(null);
        setText("");
        setMessage("Saved to offline queue. Will sync automatically when connected.");
      } else {
        await api.createTx(aiParsed.proposedTransaction);
        setAiParsed(null);
        setText("");
        await load();
        setMessage("Recorded successfully via AI Co-Pilot.");
      }
    } catch (err) {
      try {
        await savePendingTransaction(aiParsed.proposedTransaction, aiParsed.summary);
        setAiParsed(null);
        setText("");
        setMessage("Network unavailable — saved to offline queue.");
      } catch (e2) {
        setError(failMessage(e2));
      }
    } finally {
      setBusy(null);
    }
  }

  function populateDetailFromAi() {
    if (!aiParsed?.proposedTransaction) return;
    const p = aiParsed.proposedTransaction;
    setDetail({
      date: p.date,
      type: p.type,
      accountId: p.accountId,
      counterpartyAccountId: p.counterpartyAccountId ?? "",
      categoryId: p.categoryId ?? "",
      currency: p.currency || baseCurrency,
      amount: String(p.amount),
      fee: "0",
      description: p.description,
      isBusiness: p.isBusiness
    });
    setShowDetail(true);
  }

  async function confirm() {
    if (!preview?.proposed || !preview.canCommit) return;
    setError(null);
    setMessage(null);
    setBusy("confirm");
    try {
      if (!isOnline) {
        await savePendingTransaction(preview.proposed, preview.summary);
        setPreview(null);
        setText("");
        setMessage("Saved to offline queue. Will sync automatically when connected.");
      } else {
        await api.createTx(preview.proposed);
        setPreview(null);
        setText("");
        await load();
        setMessage("Recorded.");
      }
    } catch {
      await savePendingTransaction(preview.proposed, preview.summary);
      setPreview(null);
      setText("");
      setMessage("Network unreachable — transaction queued locally for sync.");
    } finally {
      setBusy(null);
    }
  }

  async function submitDetail(event: FormEvent) {
    event.preventDefault();
    if (!detail.accountId || !detail.amount) {
      setError("Select an account and enter an amount.");
      return;
    }
    if (detail.type === "Transfer" && !detail.counterpartyAccountId) {
      setError("Select a destination account for transfers.");
      return;
    }
    setError(null);
    setMessage(null);
    setBusy("detail");

    const selectedCat = categories.find((c) => c.id === detail.categoryId);
    const payload = {
      date: detail.date,
      type: detail.type,
      accountId: detail.accountId,
      counterpartyAccountId: detail.type === "Transfer" ? (detail.counterpartyAccountId || null) : null,
      amount: Number(detail.amount),
      fee: Number(detail.fee) || 0,
      currency: detail.currency || baseCurrency,
      categoryId: detail.categoryId || null,
      envelopeId: selectedCat?.envelopeId || null,
      goalId: null,
      businessId: null,
      familyRecipientId: null,
      description: detail.description || `${detail.type} entry`,
      merchant: null,
      notes: null,
      tags: null,
      isBusiness: detail.isBusiness,
      isRecurring: false
    };

    // True offline-first capture: bypass server preview when offline!
    if (!isOnline) {
      try {
        const summary = `${detail.type} ${formatCurrency(Number(detail.amount), payload.currency)} — ${payload.description}`;
        await savePendingTransaction(payload, summary);
        setDetail((prev) => ({ ...prev, amount: "", fee: "0", description: "" }));
        setMessage("Queued offline in IndexedDB. Will sync automatically when back online.");
      } catch (err) {
        setError(failMessage(err));
      } finally {
        setBusy(null);
      }
      return;
    }

    try {
      setPreview(await api.preview({ detailed: payload }));
    } catch {
      const summary = `${detail.type} ${formatCurrency(Number(detail.amount), payload.currency)} — ${payload.description}`;
      await savePendingTransaction(payload, summary);
      setDetail((prev) => ({ ...prev, amount: "", fee: "0", description: "" }));
      setMessage("Ledger unreachable — transaction queued locally for sync.");
    } finally {
      setBusy(null);
    }
  }

  async function voidRow(id: string) {
    setError(null);
    setMessage(null);
    setBusy(id);
    try {
      await api.voidTx(id);
      await load();
      setMessage("Transaction voided and live balance restored.");
    } catch (err) {
      setError(failMessage(err));
    } finally {
      setBusy(null);
    }
  }

  function startEdit(row: Transaction) {
    setEditingTx(row);
    setEditForm({
      date: row.date,
      type: row.type,
      accountId: row.accountId,
      counterpartyAccountId: row.counterpartyAccountId ?? "",
      categoryId: row.categoryId ?? "",
      currency: row.currency || row.amount.currencyCode || baseCurrency,
      amount: row.amount.major != null ? String(row.amount.major) : "",
      fee: row.fee.major != null ? String(row.fee.major) : "0",
      description: row.description
    });
  }

  async function saveEdit() {
    if (!editingTx) return;
    setError(null);
    setMessage(null);
    setBusy(`edit-${editingTx.id}`);
    try {
      const chosenCat = categories.find((c) => c.id === editForm.categoryId);
      await api.updateTx(editingTx.id, {
        date: editForm.date,
        type: editForm.type,
        accountId: editForm.accountId,
        counterpartyAccountId: editForm.type === "Transfer" ? (editForm.counterpartyAccountId || null) : null,
        amount: Number(editForm.amount),
        fee: Number(editForm.fee) || 0,
        currency: editForm.currency || editingTx.currency || baseCurrency,
        categoryId: editForm.categoryId || null,
        envelopeId: chosenCat?.envelopeId ?? editingTx.envelopeId ?? null,
        goalId: null,
        businessId: null,
        familyRecipientId: null,
        description: editForm.description,
        merchant: editingTx.merchant ?? null,
        notes: editingTx.notes ?? null,
        tags: editingTx.tags ?? null,
        isBusiness: editingTx.isBusiness,
        isRecurring: editingTx.isRecurring
      });
      setEditingTx(null);
      await load();
      setMessage("Transaction updated. Balances and metadata preserved.");
    } catch (err) {
      setError(failMessage(err));
    } finally {
      setBusy(null);
    }
  }

  function handleFileUpload(e: ChangeEvent<HTMLInputElement>) {
    const file = e.target.files?.[0];
    if (!file) return;
    const reader = new FileReader();
    reader.onload = (event) => {
      const content = event.target?.result as string;
      if (content) {
        setStatementText(content);
        setMessage(`Loaded file: ${file.name} (${Math.max(1, Math.round(file.size / 1024))} KB)`);
      }
    };
    reader.readAsText(file);
  }

  async function handleParseStatement(event: FormEvent) {
    event.preventDefault();
    if (!statementText.trim()) {
      setError("Please paste statement content or select a file first.");
      return;
    }
    setError(null);
    setMessage(null);
    setBusy("parse");
    try {
      const result = await api.parseStatement({
        content: statementText,
        bankFormat: bankFormat === "auto" ? undefined : bankFormat,
        defaultAccountId: selectedAccountId || undefined
      });
      setParseResult(result);
      const defaultSelected = new Set<number>();
      result.items.forEach((item) => {
        if (!item.isDuplicate) defaultSelected.add(item.tempIndex);
      });
      setSelectedDraftIndices(defaultSelected);
      setMessage(`Parsed ${result.totalParsed} rows (${result.transfersCount} transfers, ${result.duplicatesCount} potential duplicates).`);
    } catch (err) {
      setError(failMessage(err));
    } finally {
      setBusy(null);
    }
  }

  function toggleSelect(index: number) {
    const next = new Set(selectedDraftIndices);
    if (next.has(index)) next.delete(index);
    else next.add(index);
    setSelectedDraftIndices(next);
  }

  async function handleCommitStatement() {
    if (!parseResult || selectedDraftIndices.size === 0) return;
    const selectedItems = parseResult.items.filter((item) => selectedDraftIndices.has(item.tempIndex));
    const txPayloads = selectedItems.map((item) => {
      const matchedAcc = accounts.find((a) => a.id === (item.accountId || selectedAccountId));
      const ccy = item.currency || matchedAcc?.currency || baseCurrency;
      return {
        date: item.date,
        type: item.type,
        accountId: item.accountId || selectedAccountId || accounts[0]?.id,
        counterpartyAccountId: item.counterpartyAccountId,
        amount: item.amount,
        fee: 0,
        currency: ccy,
        categoryId: item.categoryId,
        envelopeId: null,
        goalId: null,
        businessId: null,
        familyRecipientId: null,
        description: item.description,
        merchant: null,
        notes: item.rawNarration !== item.description ? item.rawNarration : null,
        tags: item.isTransfer ? "transfer,statement" : "statement",
        isBusiness: false,
        isRecurring: false
      };
    });

    setError(null);
    setMessage(null);
    setBusy("commit_statement");
    try {
      const res = await api.commitStatement(txPayloads);
      setMessage(`Successfully committed ${res.committed} transactions to your ledger.`);
      setParseResult(null);
      setStatementText("");
      await load();
    } catch (err) {
      setError(failMessage(err));
    } finally {
      setBusy(null);
    }
  }

  return (
    <Shell>
      <h1>Where did my money go?</h1>
      <p className="lede">Record transactions naturally, import CSV statements from any bank worldwide, or log offline.</p>

      <OfflineIndicator />

      {message && <p className="sentence">{message}</p>}
      {error && <p className="error">{error}</p>}

      <div className="row" style={{ gap: 8, marginBottom: 16 }}>
        <button className={`btn ${activeTab === "quick" ? "" : "ghost"}`} onClick={() => setActiveTab("quick")}>
          Single Entry
        </button>
        <button className={`btn ${activeTab === "statement" ? "" : "ghost"}`} onClick={() => setActiveTab("statement")}>
          Statement Ingestion
        </button>
      </div>

      {activeTab === "quick" && (
        <>
          <Card title="Quick entry & AI Co-Pilot">
            <p className="sentence" style={{ margin: "0 0 0.75rem", fontSize: "0.85rem" }}>
              Enter natural language in any currency (e.g. <em>&quot;Spent $42.50 on groceries yesterday&quot;</em> or <em>&quot;Moved €500 from Primary Checking to Emergency Vault&quot;</em>).
            </p>
            <form className="stack" onSubmit={handleAiParse}>
              <input
                aria-label="Quick transaction entry"
                value={text}
                onChange={(e) => setText(e.target.value)}
                placeholder={`e.g. Spent ${formatCurrency(35, baseCurrency)} on groceries`}
              />
              <div className="row" style={{ gap: "0.5rem" }}>
                <button className="btn" type="submit" disabled={busy === "ai-parse" || !isOnline}>
                  {busy === "ai-parse" ? "Parsing with AI…" : "Parse with AI Co-Pilot"}
                </button>
                <button className="btn ghost" type="button" disabled={busy === "preview" || !isOnline} onClick={previewQuick}>
                  {busy === "preview" ? "Checking…" : "Standard Parse"}
                </button>
              </div>
            </form>
          </Card>

          <p>
            <button className="btn ghost" onClick={() => setShowDetail((v) => !v)}>
              {showDetail ? "Hide" : "Show"} detailed entry {!isOnline ? "(Offline Ready)" : ""}
            </button>
          </p>

          {showDetail && (
            <Reveal watch={showDetail}>
              <Card title={`Detailed entry${!isOnline ? " (Offline Queue Mode)" : ""}`}>
                <form className="stack" onSubmit={submitDetail}>
                  <div className="grid three">
                    <label>
                      Date
                      <input type="date" value={detail.date} onChange={(e) => setDetail({ ...detail, date: e.target.value })} required />
                    </label>
                    <label>
                      Type
                      <select value={detail.type} onChange={(e) => setDetail({ ...detail, type: e.target.value })}>
                        {["Expense", "Income", "Transfer", "Fee", "Savings", "Investment", "Refund", "Withdrawal", "Deposit", "Adjustment", "BusinessExpense", "BusinessRevenue"].map((t) => <option key={t}>{t}</option>)}
                      </select>
                    </label>
                    <label>
                      Currency
                      <select value={detail.currency} onChange={(e) => setDetail({ ...detail, currency: e.target.value })}>
                        {POPULAR_CURRENCIES.map((c) => <option key={c.code} value={c.code}>{c.code} ({c.symbol})</option>)}
                      </select>
                    </label>
                  </div>

                  <div className="grid two">
                    <label>
                      Account *
                      <select
                        value={detail.accountId}
                        onChange={(e) => {
                          const acc = accounts.find((a) => a.id === e.target.value);
                          setDetail({ ...detail, accountId: e.target.value, currency: acc?.currency || detail.currency });
                        }}
                        required
                      >
                        <option value="">Select account</option>
                        {accounts.map((a) => <option key={a.id} value={a.id}>{a.name} ({a.currency})</option>)}
                      </select>
                    </label>

                    {detail.type === "Transfer" ? (
                      <label>
                        Destination Account *
                        <select value={detail.counterpartyAccountId} onChange={(e) => setDetail({ ...detail, counterpartyAccountId: e.target.value })} required>
                          <option value="">Destination account</option>
                          {accounts.filter((a) => a.id !== detail.accountId).map((a) => <option key={a.id} value={a.id}>{a.name} ({a.currency})</option>)}
                        </select>
                      </label>
                    ) : (
                      <label>
                        Category
                        <select value={detail.categoryId} onChange={(e) => setDetail({ ...detail, categoryId: e.target.value })}>
                          <option value="">Uncategorized</option>
                          {categories.map((c) => <option key={c.id} value={c.id}>{c.name}</option>)}
                        </select>
                      </label>
                    )}
                  </div>

                  <div className="grid three">
                    <label>
                      Amount *
                      <input type="number" step="any" min="0.01" required value={detail.amount} onChange={(e) => setDetail({ ...detail, amount: e.target.value })} placeholder="0.00" />
                    </label>
                    <label>
                      Fee
                      <input type="number" step="any" min="0" value={detail.fee} onChange={(e) => setDetail({ ...detail, fee: e.target.value })} placeholder="0.00" />
                    </label>
                    <label>
                      Description *
                      <input required value={detail.description} onChange={(e) => setDetail({ ...detail, description: e.target.value })} placeholder="e.g. Weekly groceries" />
                    </label>
                  </div>

                  <button className="btn" type="submit" disabled={busy === "detail"}>
                    {!isOnline ? "Save to Offline Queue" : "Preview detailed entry"}
                  </button>
                </form>
              </Card>
            </Reveal>
          )}
        </>
      )}

      {activeTab === "statement" && (
        <Card title="Universal bank & statement parser">
          <p className="sentence">
            Upload or paste CSV statement exports from any global bank or fintech. Transfers between your accounts and potential duplicates are automatically flagged.
          </p>

          <form className="stack" onSubmit={handleParseStatement} style={{ marginTop: 12 }}>
            <div className="grid two">
              <label>
                Bank Format
                <select value={bankFormat} onChange={(e) => setBankFormat(e.target.value)}>
                  <option value="auto">Auto-detect format (Universal)</option>
                  <option value="generic">Universal Bank CSV (Date, Description, Amount / Debit & Credit)</option>
                  <option value="chase">Chase / BofA / Wells Fargo</option>
                  <option value="revolut">Revolut</option>
                  <option value="wise">Wise</option>
                  <option value="monzo">Monzo</option>
                  <option value="stanbic">Stanbic IBTC</option>
                  <option value="opay">OPay</option>
                  <option value="kuda">Kuda</option>
                  <option value="access">Access Bank</option>
                </select>
              </label>

              <label>
                Target Account
                <select value={selectedAccountId} onChange={(e) => setSelectedAccountId(e.target.value)}>
                  <option value="">Auto-match from statement</option>
                  {accounts.map((a) => <option key={a.id} value={a.id}>{a.name} ({a.currency})</option>)}
                </select>
              </label>
            </div>

            <label>
              Upload statement file (.csv or .txt)
              <input type="file" accept=".csv,.txt" onChange={handleFileUpload} />
            </label>

            <label>
              Or paste CSV text
              <textarea
                rows={5}
                value={statementText}
                onChange={(e) => setStatementText(e.target.value)}
                placeholder="Date,Description,Amount,Currency..."
              />
            </label>

            <button className="btn" type="submit" disabled={busy === "parse" || !statementText.trim()}>
              {busy === "parse" ? "Analyzing Statement…" : "Parse & Analyze Statement"}
            </button>
          </form>

          {parseResult && (
            <div style={{ marginTop: 24, borderTop: "1px solid var(--line)", paddingTop: 16 }}>
              <div className="row" style={{ justifyContent: "space-between", marginBottom: 14 }}>
                <div>
                  <h3 style={{ margin: 0 }}>Review Parsed Transactions</h3>
                  <p className="sentence" style={{ margin: "2px 0 0 0" }}>
                    Format: <strong style={{ textTransform: "capitalize" }}>{parseResult.detectedBank}</strong> · {parseResult.totalParsed} rows · {parseResult.transfersCount} transfers · {parseResult.duplicatesCount} duplicates
                  </p>
                </div>
                <div className="row" style={{ gap: 8 }}>
                  <button className="btn ghost" onClick={() => setSelectedDraftIndices(new Set(parseResult.items.map((i) => i.tempIndex)))}>Select all</button>
                  <button className="btn ghost" onClick={() => setSelectedDraftIndices(new Set(parseResult.items.filter((i) => !i.isDuplicate).map((i) => i.tempIndex)))}>Deselect duplicates</button>
                  <button className="btn" disabled={selectedDraftIndices.size === 0 || busy === "commit_statement"} onClick={() => void handleCommitStatement()}>
                    {busy === "commit_statement" ? "Committing…" : `Commit ${selectedDraftIndices.size} to Ledger`}
                  </button>
                </div>
              </div>

              <div style={{ overflowX: "auto" }}>
                <table className="table">
                  <thead>
                    <tr>
                      <th style={{ width: 40 }}></th>
                      <th>Date</th>
                      <th>Type</th>
                      <th>Amount</th>
                      <th>Description</th>
                      <th>Account</th>
                      <th>Flags</th>
                    </tr>
                  </thead>
                  <tbody>
                    {parseResult.items.map((item) => {
                      const isChecked = selectedDraftIndices.has(item.tempIndex);
                      return (
                        <tr key={item.tempIndex} style={{ opacity: isChecked ? 1 : 0.45 }}>
                          <td><input type="checkbox" checked={isChecked} onChange={() => toggleSelect(item.tempIndex)} /></td>
                          <td style={{ whiteSpace: "nowrap" }}>{item.date}</td>
                          <td><span className="badge">{item.type}</span></td>
                          <td style={{ whiteSpace: "nowrap", fontWeight: 600 }}>
                            {formatCurrency(item.amount, item.currency || baseCurrency)}
                          </td>
                          <td>{item.description}</td>
                          <td>{item.accountName || "Default"}</td>
                          <td>
                            {item.isTransfer && <span className="badge confirmed">Transfer</span>}
                            {item.isDuplicate && <span className="badge watch" title={item.duplicateReason || "Duplicate"}>Duplicate</span>}
                            {item.needsReview && !item.isTransfer && !item.isDuplicate && <span className="badge">Uncategorized</span>}
                          </td>
                        </tr>
                      );
                    })}
                  </tbody>
                </table>
              </div>
            </div>
          )}
        </Card>
      )}

      <AskLedger />

      {aiParsed && (
        <Reveal watch={aiParsed.summary}>
          <Card title="AI Co-Pilot Transaction Extraction">
            <p className="sentence" style={{ fontWeight: 600 }}>{aiParsed.summary}</p>
            {aiParsed.clarifications.map((c, i) => <p key={i} className="lede">{c}</p>)}
            {aiParsed.proposedTransaction && (
              <div className="grid three" style={{ gap: "0.5rem", marginBottom: "1rem", fontSize: "0.85rem" }}>
                <div>Amount: <strong>{formatCurrency(aiParsed.proposedTransaction.amount, aiParsed.proposedTransaction.currency)}</strong></div>
                <div>Type: <strong>{aiParsed.proposedTransaction.type}</strong></div>
                <div>Account: <strong>{aiParsed.accountName}</strong></div>
                <div>Date: <strong>{aiParsed.proposedTransaction.date}</strong></div>
                <div>Envelope: <strong>{aiParsed.envelopeName || "Unassigned"}</strong></div>
                <div>Category: <strong>{aiParsed.categoryName || "General"}</strong></div>
              </div>
            )}
            <div className="row" style={{ gap: "0.75rem" }}>
              {aiParsed.proposedTransaction && (
                <button className="btn" disabled={busy === "confirm-ai"} onClick={() => void confirmAiParse()}>
                  {busy === "confirm-ai" ? "Recording…" : "Confirm & Commit"}
                </button>
              )}
              {aiParsed.proposedTransaction && (
                <button className="btn ghost" type="button" onClick={populateDetailFromAi}>Edit in Detailed Form</button>
              )}
              <button className="btn ghost" type="button" onClick={() => setAiParsed(null)}>Dismiss</button>
            </div>
          </Card>
        </Reveal>
      )}

      {preview && (
        <Reveal watch={preview.summary}>
          <Card title="Confirm before anything is recorded">
            <p className="sentence">{preview.summary}</p>
            {preview.questions.map((q) => <p key={q} className="error">{q}</p>)}
            {preview.balanceImpacts.map((q) => <p key={q}>{q}</p>)}
            {preview.canCommit && <button className="btn" disabled={busy === "confirm"} onClick={() => void confirm()}>Confirm and record</button>}
          </Card>
        </Reveal>
      )}

      <div style={{ overflowX: "auto", marginTop: 24 }}>
        <table className="table">
          <thead>
            <tr><th>Date</th><th>Account</th><th>Type</th><th>Category</th><th>Description</th><th>Amount</th><th>Actions</th></tr>
          </thead>
          <tbody>
            {rows.map((row) => (
              editingTx?.id === row.id ? (
                <tr key={row.id}>
                  <td><input type="date" value={editForm.date} onChange={(e) => setEditForm({ ...editForm, date: e.target.value })} /></td>
                  <td>
                    <select value={editForm.accountId} onChange={(e) => setEditForm({ ...editForm, accountId: e.target.value })}>
                      {accounts.map((a) => <option key={a.id} value={a.id}>{a.name}</option>)}
                    </select>
                  </td>
                  <td>
                    <select value={editForm.type} onChange={(e) => setEditForm({ ...editForm, type: e.target.value })}>
                      {["Expense", "Income", "Transfer", "Fee", "Savings", "Investment", "Refund", "Withdrawal", "Deposit", "Adjustment", "BusinessExpense", "BusinessRevenue"].map((t) => (
                        <option key={t}>{t}</option>
                      ))}
                    </select>
                  </td>
                  <td>
                    <select value={editForm.categoryId} onChange={(e) => setEditForm({ ...editForm, categoryId: e.target.value })}>
                      <option value="">Uncategorized</option>
                      {categories.map((c) => <option key={c.id} value={c.id}>{c.name}</option>)}
                    </select>
                  </td>
                  <td><input value={editForm.description} onChange={(e) => setEditForm({ ...editForm, description: e.target.value })} /></td>
                  <td>
                    <div style={{ display: "flex", gap: 4 }}>
                      <input type="number" step="0.01" value={editForm.amount} onChange={(e) => setEditForm({ ...editForm, amount: e.target.value })} style={{ width: 90 }} />
                      <select value={editForm.currency} onChange={(e) => setEditForm({ ...editForm, currency: e.target.value })} style={{ width: 76 }}>
                        {POPULAR_CURRENCIES.map((c) => <option key={c.code} value={c.code}>{c.code}</option>)}
                      </select>
                    </div>
                  </td>
                  <td>
                    <div className="row" style={{ gap: 6 }}>
                      <button className="btn" disabled={busy === `edit-${row.id}`} onClick={() => void saveEdit()}>Save</button>
                      <button className="btn ghost" onClick={() => setEditingTx(null)}>Cancel</button>
                    </div>
                  </td>
                </tr>
              ) : (
                <tr key={row.id}>
                  <td style={{ whiteSpace: "nowrap" }}>{row.date}</td>
                  <td>{row.accountName}</td>
                  <td>{row.type}{row.isTransfer ? " · transfer" : ""}{row.isBetting ? " · betting" : ""}</td>
                  <td>{row.category || "—"}</td>
                  <td>{row.description}</td>
                  <td style={{ whiteSpace: "nowrap" }}>{row.amount.formatted}</td>
                  <td>
                    <div className="row" style={{ gap: 6 }}>
                      <button className="btn ghost" onClick={() => startEdit(row)}>Edit</button>
                      <button className="btn ghost" disabled={busy === row.id} onClick={() => void voidRow(row.id)}>Void</button>
                    </div>
                  </td>
                </tr>
              )
            ))}
            {rows.length === 0 && (
              <tr><td colSpan={7} className="lede">No transactions recorded yet.</td></tr>
            )}
          </tbody>
        </table>
      </div>
    </Shell>
  );
}
