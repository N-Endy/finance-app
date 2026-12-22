"use client";

import Link from "next/link";
import { useMemo, useState } from "react";
import { Shell, Card } from "@/components/ui";
import { useBaseCurrency } from "@/components/currency-context";
import { formatCurrency } from "@/lib/currency";

type FrameworkKey = "zero_based" | "fifty_thirty_twenty" | "solopreneur" | "blank";

interface FrameworkGuide {
  key: FrameworkKey;
  title: string;
  tagline: string;
  bestFor: string;
  starterAccounts: string[];
  starterEnvelopes: string[];
  steps: string[];
}

const FRAMEWORKS: FrameworkGuide[] = [
  {
    key: "zero_based",
    title: "Zero-Based Budgeting",
    tagline: "Give every unit of currency a job before the month begins.",
    bestFor: "Maximum precision over every bill, grocery run, sinking fund, and savings reserve.",
    starterAccounts: [
      "Primary Checking (DailySpending) — income deposits, bills, daily card spend",
      "Emergency Vault (SavingsVault) — 3–6 months untouchable safety reserve",
      "Sinking Fund Vault (StrategicBuffer) — annual bills, insurance, travel, repairs"
    ],
    starterEnvelopes: [
      "Housing & Rent",
      "Groceries & Nutrition",
      "Utilities & Bills",
      "Transportation & Transit",
      "Discretionary & Dining",
      "Emergency Vault Reserve",
      "Sinking Fund & Buffer"
    ],
    steps: [
      "Confirm your real bank balances on /accounts so balances move from UNKNOWN to CONFIRMED.",
      "Open /budget and save a Planned Monthly Target on each envelope.",
      "Assign your Unassigned Cash using AI Auto-Fill Allocation or Manual Allocation until Unassigned reaches 0.00.",
      "Check your envelope balance (not your bank balance) before spending.",
      "If one envelope runs over, click Roll with the punches (Rebalance envelopes) to move surplus from another envelope."
    ]
  },
  {
    key: "fifty_thirty_twenty",
    title: "50 / 30 / 20 Rule",
    tagline: "50% Needs, 30% Wants, 20% Savings & Future Wealth.",
    bestFor: "Simple, low-friction monthly discipline without managing 15 granular categories.",
    starterAccounts: [
      "Primary Checking (DailySpending) — covers monthly 50% Needs and 30% Wants",
      "Savings & Wealth Vault (SavingsVault) — holds 20% savings, emergency buffer, and investments"
    ],
    starterEnvelopes: ["Needs (50%)", "Wants (30%)", "Savings & Goals (20%)"],
    steps: [
      "Enter verified starting balances on /accounts.",
      "Set planned monthly targets on /budget matching 50%, 30%, and 20% of your monthly net income.",
      "Open /settings and set Monthly Discretionary Allowance equal to your 30% Wants budget to activate Watch (70%), Warning (85%), and Over-Budget (100%) alerts.",
      "Add your paycheck under Income Sources on /budget so your 30/60/90-day cash flow forecast projects surpluses.",
      "Review /reports weekly to confirm your Cash-Flow Sankey stays within 50/30/20 proportions."
    ]
  },
  {
    key: "solopreneur",
    title: "Solopreneur & Freelance",
    tagline: "Separate business revenue, tax liabilities, reinvestment, and personal draws.",
    bestFor: "Freelancers, agency founders, contractors, and indie creators managing both business and personal money.",
    starterAccounts: [
      "Personal Checking (DailySpending) — personal living and owner draws",
      "Business Operating (BusinessCard) — client invoices, hosting, software, contractors",
      "Tax Reserve Vault (SavingsVault) — quarantined tax withholding on gross business revenue",
      "Profit & Runway Vault (SavingsVault) — business runway and quarterly owner distributions"
    ],
    starterEnvelopes: [
      "Personal Living & Essentials",
      "Business Ops & Software",
      "Tax Reserve",
      "Owner Profit Share"
    ],
    steps: [
      "Open /business and configure your Target Tax Reserve %, Tax Schedule (Quarterly / Annual / Monthly), and Next Tax Deadline.",
      "Record client payments as BusinessRevenue — Tax Reserve is calculated strictly on business revenue, never inflated by expenses.",
      "Record software, cloud, and contractor costs as BusinessExpense to keep business P&L isolated from personal spending.",
      "Pay yourself by logging a Transfer from Business Operating to Personal Checking (transfers never double-count as expenses).",
      "Customize your Reinvest vs. Personal Draw split (default 70/30) per venture on /business or globally on /settings."
    ]
  },
  {
    key: "blank",
    title: "Blank Canvas",
    tagline: "Start completely clean and architect your own workspace from scratch.",
    bestFor: "Experienced budgeters or custom multi-account setups that do not fit a preset template.",
    starterAccounts: ["Primary Account (DailySpending) — general day-to-day finances"],
    starterEnvelopes: ["General Expenses"],
    steps: [
      "Add each of your real banks, wallets, vaults, or brokerages on /accounts with its native ISO-4217 currency and Role.",
      "Create your custom envelopes on /budget (+ Add Envelope) with Committed, Spend, Savings, Sinking, Emergency, Business, or Family classes.",
      "Add Income Sources, Holdings, Businesses, Goals, or Liabilities in their respective modules as needed."
    ]
  }
];

const SCREENS = [
  {
    href: "/",
    name: "Home Dashboard",
    summary: "Executive overview: Confirmed Net Worth, Actually Spendable Cash, Daily Spending Velocity, Still-to-Enter checklist, and Ask the Ledger.",
    tip: "Click Confirmed Net Worth, Actually Spendable, or Housing cards to open a line-by-line arithmetic breakdown."
  },
  {
    href: "/today",
    name: "Today & Runway Radar",
    summary: "30/60/90-day cash flow forecast, liquid runway status, ranked alerts, rule violations, and daily action queue (Complete / Skip / Snooze).",
    tip: "Add Income Sources and Subscriptions on /budget so your 90-day forecast captures every expected inflow and bill."
  },
  {
    href: "/money",
    name: "Visual Money Map",
    summary: "Interactive map of every account, envelope, and goal showing its exact job, usage rule, and consequence if spent.",
    tip: "Click any node card to reveal its full operating rules."
  },
  {
    href: "/accounts",
    name: "Accounts & Reconciliation",
    summary: "Manage multi-currency accounts by role, record opening/current bank snapshots, and run true reconciliation delta checks.",
    tip: "SavingsVault and GoalVault balances count toward Confirmed Net Worth while staying protected from spendable cash."
  },
  {
    href: "/budget",
    name: "Budget, Income & Subscriptions",
    summary: "Zero-Based Unassigned Cash, AI Auto-Fill or Manual allocation, live Burn Velocity Radar, Rebalance envelopes, Income Sources, Subscriptions, and Family Support.",
    tip: "Use Roll with the punches whenever an envelope overspends so your overall budget stays balanced."
  },
  {
    href: "/transactions",
    name: "Transactions & CSV Import",
    summary: "Natural-language AI Co-Pilot entry, full Detailed Entry (all 12 transaction types), inline edit/void, Universal Bank CSV statement parser, and Offline Queue.",
    tip: "Internal movements between your own accounts should always use Type = Transfer so they never inflate expenses."
  },
  {
    href: "/goals",
    name: "Goals & Sinking Funds",
    summary: "Track Emergency, Housing, Sinking Fund, Rent, Education, Retirement, or Operating Reserve targets with optional linked funding accounts and deadline pacing.",
    tip: "Link a goal to a SavingsVault account to track real progress automatically from confirmed balances."
  },
  {
    href: "/investments",
    name: "Investments, Fixed Assets & FX",
    summary: "Portfolio holdings CRUD with units, cost basis & unrealized P&L, depreciated fixed assets, multi-pair FX sync, pension balance, and FIRE simulator.",
    tip: "Click Sync Published Rates whenever you add an account or holding in a foreign currency."
  },
  {
    href: "/business",
    name: "Business & Tax Reserve",
    summary: "Multi-venture native-currency P&L, reinvestment vs. personal draw splits, baseline cost lines, and customizable Tax Reserve % & schedule.",
    tip: "Tax obligations are computed strictly on BusinessRevenue — expenses and internal transfers never inflate taxes."
  },
  {
    href: "/debt",
    name: "Debt & Counterparty Loans",
    summary: "Track liabilities deducted from Net Worth, run Snowball vs. Avalanche extra-payment payoff simulations, and track money lent out to others.",
    tip: "Enter an Extra Monthly Payment in the Debt Payoff Accelerator to compare interest saved under Avalanche vs. Snowball."
  },
  {
    href: "/household",
    name: "Household Collaboration",
    summary: "Generate secure /join?token=... invite links to collaborate with a spouse or partner while keeping individual logins and account deletion boundaries separate.",
    tip: "Deleting a partner account never deletes the primary owner's workspace or data."
  },
  {
    href: "/reports",
    name: "Reports & Analytics",
    summary: "Monthly Cash-Flow Sankey chart, 12-Month Net Worth Trajectory, FIRE Simulator, and 7 date-ranged tabular ledger statements.",
    tip: "Run the reconciliation and net-worth statements at month-end to verify ledger integrity."
  },
  {
    href: "/settings",
    name: "Settings, Security & Portability",
    summary: "Switch Workspace Base Currency, configure Monthly Discretionary Allowance & Alert Bands, change password, export CSV/JSON/Excel, reset workspace, or purge account.",
    tip: "Always download a Full Ledger Export (JSON) before clearing figures or resetting your workspace."
  }
];

const SETTINGS_GUIDE = [
  {
    name: "Workspace Base Currency",
    defaultVal: "Chosen at signup",
    impact: "Reporting currency for Dashboard Net Worth, Spendable Cash, Charts, Forecasts, and Reports. Switch anytime without losing data, then sync FX rates on /investments."
  },
  {
    name: "Monthly Discretionary Allowance",
    defaultVal: "Unset (UNKNOWN)",
    impact: "Personal monthly ceiling for discretionary spend. Powers Spending Velocity and Account Health warnings."
  },
  {
    name: "Watch / Warning / Over-Budget Bands",
    defaultVal: "70% / 85% / 100%",
    impact: "Thresholds that escalate spending status from On Track → Watch → Warning → Over Budget."
  },
  {
    name: "Business Reinvest / Personal Draw Split",
    defaultVal: "70% / 30%",
    impact: "Default split of net business profit between retained venture reinvestment and personal owner draws (always totals 100%)."
  },
  {
    name: "Security & Password",
    defaultVal: "10+ chars at signup",
    impact: "Updates your login password immediately in-app (requires current password and new 8+ character password)."
  },
  {
    name: "Clear Entered Figures vs. Reset Workspace vs. Delete Account",
    defaultVal: "3 distinct scopes",
    impact: "Clear Figures keeps accounts/envelopes/plans and removes balances & transactions. Reset Workspace clears structure and re-opens /onboarding while keeping your login. Permanent Delete (requires typing DELETE) irreversibly purges only your own account and data."
  }
];

const FAQS = [
  {
    q: "Why does an account show UNKNOWN balance?",
    a: "Finance OS never guesses balances. Open /accounts, click Enter opening balance (or Enter current balance), and save the verified balance from your banking app."
  },
  {
    q: "Why isn't my foreign-currency account included in Base Currency Net Worth?",
    a: "Foreign currencies are never summed 1:1. Open /investments → FX Rates and click Sync Published Rates (or record a manual pair). Direct, inverse, and USD cross-rates convert automatically."
  },
  {
    q: "A transfer between my own banks showed up as an expense.",
    a: "Open /transactions, click Edit on that entry, change Type to Transfer, and pick the Destination Account. It will immediately be excluded from personal expenses."
  },
  {
    q: "Daily Spending Velocity shows Pool exhausted right after setup.",
    a: "Confirm at least one DailySpending account balance on /accounts, then assign cash to a Spend-class envelope on /budget so your daily burn pool has funds."
  },
  {
    q: "Can I switch frameworks or base currency later without deleting my login?",
    a: "To switch Base Currency while keeping all data, change it directly on /settings. To switch templates cleanly from scratch while keeping your login, use Reset Workspace & Re-Run Setup on /settings."
  },
  {
    q: "How do I log expenses when I have no internet connection?",
    a: "Install Finance OS as a PWA on your phone or browser. When offline, open /transactions → Show detailed entry (Offline Ready) and click Save to Offline Queue. Entries sync automatically when connectivity returns."
  }
];

export default function GuidePage() {
  const { baseCurrency } = useBaseCurrency();
  const [selectedFramework, setSelectedFramework] = useState<FrameworkKey>("zero_based");
  const [currencyMode, setCurrencyMode] = useState<"single" | "multi">("single");
  const [search, setSearch] = useState("");

  const activeFramework = FRAMEWORKS.find((f) => f.key === selectedFramework) ?? FRAMEWORKS[0];
  const query = search.trim().toLowerCase();

  const filteredScreens = useMemo(() => {
    if (!query) return SCREENS;
    return SCREENS.filter(
      (s) =>
        s.name.toLowerCase().includes(query) ||
        s.summary.toLowerCase().includes(query) ||
        s.tip.toLowerCase().includes(query) ||
        s.href.toLowerCase().includes(query)
    );
  }, [query]);

  const filteredFaqs = useMemo(() => {
    if (!query) return FAQS;
    return FAQS.filter((f) => f.q.toLowerCase().includes(query) || f.a.toLowerCase().includes(query));
  }, [query]);

  return (
    <Shell>
      <div className="row" style={{ justifyContent: "space-between", alignItems: "flex-start" }}>
        <div>
          <h1>Finance OS User Guide &amp; Operating Manual</h1>
          <p className="lede">
            Complete reference for every framework, currency setup, and workspace setting — currently tailored to your{" "}
            <strong>{baseCurrency}</strong> workspace.
          </p>
        </div>
        <Link href="/settings" className="btn ghost">
          Open Settings
        </Link>
      </div>

      {/* Quick Search & Section Jump Bar */}
      <div className="stack" style={{ marginTop: 16 }}>
        <label style={{ marginBottom: 0 }}>
          Filter Screens &amp; Troubleshooting
          <input
            type="search"
            value={search}
            onChange={(e) => setSearch(e.target.value)}
            placeholder="Search e.g. FX, tax, transfer, offline, reconciliation, snowball, delete..."
            style={{ marginTop: 6 }}
          />
        </label>

        <nav aria-label="Guide sections" className="row" style={{ gap: 8 }}>
          <a href="#principles" className="btn ghost" style={{ padding: "8px 12px", fontSize: "0.85rem" }}>Principles</a>
          <a href="#frameworks" className="btn ghost" style={{ padding: "8px 12px", fontSize: "0.85rem" }}>Frameworks</a>
          <a href="#currency" className="btn ghost" style={{ padding: "8px 12px", fontSize: "0.85rem" }}>Currency &amp; FX</a>
          <a href="#settings-guide" className="btn ghost" style={{ padding: "8px 12px", fontSize: "0.85rem" }}>Settings</a>
          <a href="#screens" className="btn ghost" style={{ padding: "8px 12px", fontSize: "0.85rem" }}>All Screens</a>
          <a href="#cadence" className="btn ghost" style={{ padding: "8px 12px", fontSize: "0.85rem" }}>Cadence</a>
          <a href="#faq" className="btn ghost" style={{ padding: "8px 12px", fontSize: "0.85rem" }}>FAQ</a>
        </nav>
      </div>

      {/* 1. Core Principles */}
      <div id="principles" style={{ marginTop: 20 }}>
        <Card title="The Five Non-Negotiable Principles">
          <div className="grid two" style={{ marginTop: 8 }}>
            <div>
              <p className="sentence"><strong>1. Bank balances are not spendable cash.</strong> Cash in a bank already has jobs (bills, tax reserve, emergency fund). Spend from envelopes, not account totals.</p>
              <p className="sentence" style={{ marginTop: 8 }}><strong>2. Transfers are never expenses.</strong> Moving money between your own accounts never inflates spending or distorts net worth.</p>
              <p className="sentence" style={{ marginTop: 8 }}><strong>3. Missing facts stay UNKNOWN.</strong> Unentered balances, rates, and projections are never fabricated.</p>
            </div>
            <div>
              <p className="sentence"><strong>4. Strict multi-currency FX discipline.</strong> Foreign balances are never summed 1:1 into {baseCurrency}; conversion happens only with recorded or synced FX rates.</p>
              <p className="sentence" style={{ marginTop: 8 }}><strong>5. Provenance is always visible.</strong> Every figure is badged as <span className="badge confirmed">confirmed</span> <span className="badge expected">expected</span> <span className="badge last_known">last known</span> or <span className="badge unknown">unknown</span>.</p>
            </div>
          </div>
        </Card>
      </div>

      {/* 2. Interactive Framework Selector */}
      <div id="frameworks" style={{ marginTop: 20 }}>
        <Card title="Choose Your Financial Framework Playbook">
          <p className="lede" style={{ marginBottom: 12 }}>
            Select any of the 4 onboarding frameworks below to see its exact accounts, envelopes, and step-by-step operating workflow:
          </p>

          <div className="row" role="tablist" aria-label="Financial frameworks" style={{ marginBottom: 16 }}>
            {FRAMEWORKS.map((fw) => (
              <button
                key={fw.key}
                type="button"
                role="tab"
                aria-selected={selectedFramework === fw.key}
                className={`btn ${selectedFramework === fw.key ? "" : "ghost"}`}
                onClick={() => setSelectedFramework(fw.key)}
              >
                {fw.title}
              </button>
            ))}
          </div>

          <div
            role="tabpanel"
            style={{
              padding: "16px",
              borderRadius: 8,
              background: "rgba(0,0,0,0.22)",
              border: "1px solid var(--line)"
            }}
          >
            <h3 style={{ margin: "0 0 4px", fontSize: "1.1rem", color: "var(--ink)", textTransform: "none", letterSpacing: 0 }}>
              {activeFramework.title}
            </h3>
            <p className="sentence" style={{ color: "var(--accent)", marginBottom: 6 }}>{activeFramework.tagline}</p>
            <p className="lede" style={{ marginBottom: 14 }}><strong>Best for:</strong> {activeFramework.bestFor}</p>

            <div className="grid two" style={{ marginBottom: 14 }}>
              <div>
                <h4 style={{ margin: "0 0 6px", fontSize: "0.82rem", textTransform: "uppercase", color: "var(--muted)", letterSpacing: "0.08em" }}>
                  Starter Accounts Seeded
                </h4>
                <ul style={{ margin: 0, paddingLeft: 18, lineHeight: 1.6 }}>
                  {activeFramework.starterAccounts.map((acc) => (
                    <li key={acc} className="sentence">{acc}</li>
                  ))}
                </ul>
              </div>
              <div>
                <h4 style={{ margin: "0 0 6px", fontSize: "0.82rem", textTransform: "uppercase", color: "var(--muted)", letterSpacing: "0.08em" }}>
                  Starter Envelopes Seeded
                </h4>
                <div className="row" style={{ gap: 6 }}>
                  {activeFramework.starterEnvelopes.map((env) => (
                    <span key={env} className="badge confirmed">{env}</span>
                  ))}
                </div>
              </div>
            </div>

            <h4 style={{ margin: "0 0 6px", fontSize: "0.82rem", textTransform: "uppercase", color: "var(--muted)", letterSpacing: "0.08em" }}>
              Step-by-Step Operating Workflow
            </h4>
            <ol style={{ margin: 0, paddingLeft: 20, lineHeight: 1.65 }}>
              {activeFramework.steps.map((step) => (
                <li key={step} className="sentence">{step}</li>
              ))}
            </ol>
          </div>
        </Card>
      </div>

      {/* 3. Currency & Multi-Currency FX Setup */}
      <div id="currency" style={{ marginTop: 20 }}>
        <Card title={`Currency & Multi-Currency FX Setup (Active Base: ${baseCurrency})`}>
          <div className="row" style={{ marginBottom: 14 }}>
            <button
              type="button"
              className={`btn ${currencyMode === "single" ? "" : "ghost"}`}
              onClick={() => setCurrencyMode("single")}
            >
              Single-Currency Setup
            </button>
            <button
              type="button"
              className={`btn ${currencyMode === "multi" ? "" : "ghost"}`}
              onClick={() => setCurrencyMode("multi")}
            >
              Multi-Currency Global Setup
            </button>
          </div>

          {currencyMode === "single" ? (
            <div className="stack">
              <p className="sentence">
                All accounts, envelopes, charts, reports, and forecasts format natively in <strong>{baseCurrency}</strong> (e.g.,{" "}
                <strong>{formatCurrency(2500, baseCurrency)}</strong>).
              </p>
              <p className="lede" style={{ margin: 0 }}>
                Need to relocate or switch reporting currencies later? Change <strong>Workspace Base Currency</strong> directly on Settings — no data reset required.
              </p>
              <div>
                <Link href="/settings" className="action-link">Go to Settings →</Link>
              </div>
            </div>
          ) : (
            <div className="stack">
              <p className="sentence">
                Hold accounts, investment holdings, businesses, liabilities, or loans in any ISO-4217 currency (plus <code>USDT</code> / <code>USDC</code>):
              </p>
              <ol style={{ margin: 0, paddingLeft: 20, lineHeight: 1.65 }}>
                <li className="sentence">Select each account&apos;s own native currency when adding it on <code>/accounts</code>.</li>
                <li className="sentence">Open <code>/investments</code> → <strong>FX Rates</strong> and click <strong>Sync Published Rates → {baseCurrency}</strong> (or record a manual bank/broker rate).</li>
                <li className="sentence">Direct rates, inverse rates, and USD cross-rates convert automatically into {baseCurrency} Net Worth. Any foreign balance without a rate stays safely excluded and labelled until rated.</li>
                <li className="sentence">When exchanging money between two of your own accounts, log it as a <strong>Transfer</strong> so it never distorts expenses.</li>
              </ol>
            </div>
          )}
        </Card>
      </div>

      {/* 4. Complete Settings Reference */}
      <div id="settings-guide" style={{ marginTop: 20 }}>
        <Card title="Every Setting Explained (/settings)">
          <table className="table">
            <thead>
              <tr>
                <th style={{ width: "24%" }}>Setting</th>
                <th style={{ whiteSpace: "nowrap" }}>Default</th>
                <th>What It Controls</th>
              </tr>
            </thead>
            <tbody>
              {SETTINGS_GUIDE.map((row) => (
                <tr key={row.name}>
                  <td><strong>{row.name}</strong></td>
                  <td style={{ whiteSpace: "nowrap" }}><span className="badge">{row.defaultVal}</span></td>
                  <td>{row.impact}</td>
                </tr>
              ))}
            </tbody>
          </table>
        </Card>
      </div>

      {/* 5. Screen-by-Screen Reference */}
      <div id="screens" style={{ marginTop: 20 }}>
        <Card title={`Screen-by-Screen Reference (${filteredScreens.length} of ${SCREENS.length})`}>
          {filteredScreens.length === 0 ? (
            <p className="lede">No screens match &quot;{search}&quot;. Clear the filter to view all 13 workspace screens.</p>
          ) : (
            <div className="grid two" style={{ marginTop: 8 }}>
              {filteredScreens.map((screen) => (
                <div
                  key={screen.href}
                  style={{
                    padding: 16,
                    borderRadius: 8,
                    border: "1px solid var(--line)",
                    background: "rgba(0,0,0,0.2)",
                    display: "flex",
                    flexDirection: "column",
                    justifyContent: "space-between",
                    gap: 10
                  }}
                >
                  <div>
                    <div className="row" style={{ justifyContent: "space-between", marginBottom: 6 }}>
                      <strong style={{ fontSize: "1rem" }}>{screen.name}</strong>
                      <span className="badge">{screen.href}</span>
                    </div>
                    <p className="sentence" style={{ fontSize: "0.9rem" }}>{screen.summary}</p>
                    <p className="lede" style={{ fontSize: "0.82rem", margin: "8px 0 0" }}>
                      <strong>Tip:</strong> {screen.tip}
                    </p>
                  </div>
                  <div>
                    <Link href={screen.href} className="action-link">
                      Open {screen.name} →
                    </Link>
                  </div>
                </div>
              ))}
            </div>
          )}
        </Card>
      </div>

      {/* 6. Recommended Operating Cadence & Offline / Household */}
      <div id="cadence" className="grid two" style={{ marginTop: 20 }}>
        <Card title="Recommended Operating Cadence">
          <table className="table">
            <thead>
              <tr>
                <th style={{ whiteSpace: "nowrap", width: "92px" }}>Rhythm</th>
                <th>Checklist</th>
              </tr>
            </thead>
            <tbody>
              <tr>
                <td style={{ whiteSpace: "nowrap" }}><strong>Daily</strong><br /><span className="lede" style={{ fontSize: "0.8rem" }}>2 min</span></td>
                <td>Log card/cash spend on <code>/transactions</code> (or offline queue). Check Daily Spending Velocity on <code>/</code>.</td>
              </tr>
              <tr>
                <td style={{ whiteSpace: "nowrap" }}><strong>Payday</strong><br /><span className="lede" style={{ fontSize: "0.8rem" }}>5 min</span></td>
                <td>Confirm income on <code>/budget</code>. Assign Unassigned Cash down to <code>0.00</code>. If solopreneur, transfer Tax Reserve % to your Tax Vault.</td>
              </tr>
              <tr>
                <td style={{ whiteSpace: "nowrap" }}><strong>Weekly</strong><br /><span className="lede" style={{ fontSize: "0.8rem" }}>10 min</span></td>
                <td>Import CSV bank statements (deselecting duplicates), inspect Burn Velocity Radar, and check 7-day bills on <code>/today</code>.</td>
              </tr>
              <tr>
                <td style={{ whiteSpace: "nowrap" }}><strong>Monthly</strong><br /><span className="lede" style={{ fontSize: "0.8rem" }}>20 min</span></td>
                <td>Reconcile every account on <code>/accounts</code>, update investment unit prices &amp; FX rates on <code>/investments</code>, and export a JSON backup on <code>/settings</code>.</td>
              </tr>
            </tbody>
          </table>
        </Card>

        <Card title="Household Collaboration & Offline PWA">
          <div className="stack">
            <div>
              <h3 style={{ margin: "0 0 6px", fontSize: "0.85rem", color: "var(--accent)", textTransform: "uppercase", letterSpacing: "0.08em" }}>
                Household Partner Invites
              </h3>
              <p className="sentence" style={{ fontSize: "0.9rem" }}>
                Open <code>/household</code> to generate a direct <code>/join?token=...</code> invite link. Partners sign in or register with their own credentials and join shared household visibility without risking the primary owner&apos;s workspace if they later leave or delete their own account.
              </p>
            </div>

            <div>
              <h3 style={{ margin: "0 0 6px", fontSize: "0.85rem", color: "var(--accent)", textTransform: "uppercase", letterSpacing: "0.08em" }}>
                Offline-First PWA Queue
              </h3>
              <p className="sentence" style={{ fontSize: "0.9rem" }}>
                Install Finance OS to your home screen. When offline, open <code>/transactions</code> → <strong>Show detailed entry (Offline Ready)</strong> to queue transactions locally in IndexedDB; they automatically sync to your ledger the moment connectivity returns.
              </p>
            </div>

            <div className="row">
              <Link href="/household" className="btn ghost">Open Household</Link>
              <Link href="/transactions" className="btn ghost">Open Transactions</Link>
            </div>
          </div>
        </Card>
      </div>

      {/* 7. Troubleshooting & FAQ */}
      <div id="faq" style={{ marginTop: 20 }}>
        <Card title={`Troubleshooting & FAQ (${filteredFaqs.length} of ${FAQS.length})`}>
          {filteredFaqs.length === 0 ? (
            <p className="lede">No FAQ items match &quot;{search}&quot;.</p>
          ) : (
            <div className="stack" style={{ gap: 14 }}>
              {filteredFaqs.map((item) => (
                <div key={item.q} style={{ borderBottom: "1px solid var(--line)", paddingBottom: 12 }}>
                  <p className="sentence" style={{ fontWeight: 700, marginBottom: 4 }}>{item.q}</p>
                  <p className="lede" style={{ margin: 0 }}>{item.a}</p>
                </div>
              ))}
            </div>
          )}
        </Card>
      </div>
    </Shell>
  );
}
