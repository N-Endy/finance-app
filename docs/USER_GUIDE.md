# Finance OS — Complete User Guide & Operating Manual

**Finance OS** is a multi-tenant, multi-currency personal & solopreneur financial operating system. Regardless of which currency, budgeting framework, or settings you choose, the entire application obeys five non-negotiable financial laws:

> [!IMPORTANT]
> 1. **Bank balances are never treated as spendable cash.** Cash sitting in an account already has jobs (rent, tax reserve, emergency fund, sinking funds). Only unassigned or spend-envelope cash is truly spendable.
> 2. **Transfers between your own accounts are never expenses** and never inflate or distort your net worth.
> 3. **Missing facts always stay `UNKNOWN`.** Finance OS never invents balances, tax numbers, or returns.
> 4. **Foreign currencies are never summed 1:1.** Multi-currency balances only convert into your Base Currency when an explicit or synced FX rate exists.
> 5. **You stay in complete control.** Finance OS tracks, models, and warns — it never automatically moves money at a bank.

---

## Table of Contents

1. [Getting Started & Choosing Your Initial Setup](#1-getting-started--choosing-your-initial-setup)
2. [How Each Financial Framework Works (All 4 Archetypes)](#2-how-each-financial-framework-works-all-4-archetypes)
3. [Currency & Multi-Currency FX Configuration](#3-currency--multi-currency-fx-configuration)
4. [Complete Guide to Every Setting (`/settings`)](#4-complete-guide-to-every-setting-settings)
5. [Screen-by-Screen Operating Reference (All 15 Screens)](#5-screen-by-screen-operating-reference-all-15-screens)
6. [Household & Partner Collaboration (`/household` & `/join`)](#6-household--partner-collaboration-household--join)
7. [Offline-First PWA Usage (Mobile & Low-Connectivity)](#7-offline-first-pwa-usage-mobile--low-connectivity)
8. [Recommended Operating Cadence (Daily, Payday, Weekly, Monthly)](#8-recommended-operating-cadence-daily-payday-weekly-monthly)
9. [Troubleshooting & FAQ Matrix](#9-troubleshooting--faq-matrix)

---

## 1. Getting Started & Choosing Your Initial Setup

### Step 1: Create Your Account (`/login`)
1. Open the app (`https://finance-planner.up.railway.app/login` or `http://localhost:3000/login`).
2. Select **Create Account** (on a brand-new deployment, the registration form opens automatically).
3. Enter your **Full Name**, **Email Address**, and a **Password** (minimum 10 characters).
4. Pick your **Primary Base Currency** (e.g., `USD`, `EUR`, `GBP`, `CAD`, `AUD`, `NGN`, `KES`, `ZAR`, `GHS`, `INR`, `JPY`, `CHF`, `BRL`, `MXN`, `SGD`, `AED`, `USDT`, `USDC`). You can also enter any custom ISO-4217 code during `/onboarding` or change your base currency later in `/settings`.
5. Choose one of the **4 Financial Frameworks** (detailed in Section 2 below).
6. Submit to initialize your isolated private workspace.

### Step 2: Confirm Your Real Starting Balances (`/accounts`)
Every new workspace starts cleanly with zero fabricated balances. On Day 1:
- Any starter account created by your template shows `UNKNOWN` until you enter its real balance.
- Click **Enter opening balance** (or **Enter current balance**) on each account card, or click **`+ Add Account`** to add your real banks, wallets, credit cards, cash drawers, or brokerages with their verified **Opening Balance**.
- Once an opening balance is entered, it immediately becomes a **`CONFIRMED`** live balance and flows into your Confirmed Net Worth, Cash Flow Forecast, and Unassigned Cash pool.

### Understanding Provenance Badges Across the App

Every financial number carries a badge showing *how trustworthy* that figure is:

| Badge | Meaning |
|---|---|
| `CONFIRMED` | Verified directly from your confirmed opening balance, manual bank snapshot, or recorded ledger transactions. |
| `LAST KNOWN` | Derived from an older snapshot that should be re-verified against your bank app. |
| `EXPECTED` | Planned future inflow or receivable (e.g., money lent out to a friend) — **never counted as spendable cash**. |
| `PLAN` / `ESTIMATE` | Target allocation or model projection (e.g., retirement or FIRE forecast). |
| `UNKNOWN` | No verified figure has been entered yet. Follow the prompt on the Home screen's **Still to enter** card to confirm it. |

---

## 2. How Each Financial Framework Works (All 4 Archetypes)

You choose a framework when registering (or whenever you run **Reset Workspace & Re-Run Setup** in `/settings`). You are never locked in — you can add, rename, or delete any account, envelope, category, or rule afterward.

```mermaid
flowchart LR
    Signup["Register & Pick Base Currency"] --> Choice{"Choose Framework"}
    Choice --> ZBB["Zero-Based Budgeting"]
    Choice --> FTT["50 / 30 / 20 Rule"]
    Choice --> Solo["Solopreneur & Freelance"]
    Choice --> Blank["Blank Canvas"]
    ZBB --> Live["Customize Any Account, Envelope, Income, Holding, or Tax Rule"]
    FTT --> Live
    Solo --> Live
    Blank --> Live
```

### Option A: Zero-Based Budgeting (`zero_based`)
**Best for:** Maximum control over every unit of currency before you spend it.

- **Starter Accounts Seeded:**
  - `Primary Checking` (`DailySpending`) — income deposits, bills, daily card spend
  - `Emergency Vault` (`SavingsVault`) — 3–6 months untouchable emergency reserve
  - `Sinking Fund Vault` (`StrategicBuffer`) — irregular/annual costs (insurance, travel, repairs)
- **Starter Envelopes Seeded:** `Housing & Rent`, `Groceries & Nutrition`, `Utilities & Bills`, `Transportation & Transit`, `Discretionary & Dining`, `Emergency Vault Reserve`, `Sinking Fund & Buffer`.
- **How to Operate It:**
  1. Confirm your bank balances on `/accounts`.
  2. Open `/budget` and set a **Planned Monthly Target** on each envelope (hit **Save**).
  3. Look at the **Zero-Based Cash Allocation Status** card at the top of `/budget` — it shows your **Unassigned Cash** waiting for a job.
  4. Click **AI Auto-Fill Allocation** (for a recommended split) or **Manual Allocation** to assign cash to envelopes until Unassigned Cash reaches `0.00`.
  5. Before spending, check the envelope's remaining balance — not your bank balance.
  6. If you overspend an envelope, click **Roll with the punches (Rebalance envelopes)** to shift surplus cash from another envelope to cover the deficit.

### Option B: 50 / 30 / 20 Rule (`fifty_thirty_twenty`)
**Best for:** Low-friction discipline without micromanaging 15 categories.

- **Starter Accounts Seeded:**
  - `Primary Checking` (`DailySpending`) — 50% Needs + 30% Wants
  - `Savings & Wealth Vault` (`SavingsVault`) — 20% Savings, Emergency Fund, Investments
- **Starter Envelopes Seeded:** `Needs (50%)`, `Wants (30%)`, `Savings & Goals (20%)`.
- **How to Operate It:**
  1. Go to `/budget` and set monthly targets matching `50%`, `30%`, and `20%` of your monthly take-home income.
  2. Go to `/settings` and set **Monthly Discretionary Allowance** equal to your `30% Wants` figure so Finance OS alerts you at your Watch (`70%`), Warning (`85%`), and Over-Budget (`100%`) bands.
  3. Add your regular paycheck under **Income Sources & Payday Schedule** on `/budget` so your 30/60/90-day forecast projects future surpluses automatically.
  4. Review `/reports` weekly to verify your Cash-Flow Distribution Sankey stays aligned with 50/30/20.

### Option C: Solopreneur & Freelance (`solopreneur`)
**Best for:** Freelancers, agencies, consultants, creators, and indie founders who need strict separation between business revenue, tax liabilities, reinvestment, and personal draws.

- **Starter Accounts Seeded:**
  - `Personal Checking` (`DailySpending`) — personal household living and owner draws
  - `Business Operating` (`BusinessCard`) — client invoices, SaaS hosting, contractors
  - `Tax Reserve Vault` (`SavingsVault`) — quarantined tax withholding
  - `Profit & Runway Vault` (`SavingsVault`) — retained business runway and quarterly distributions
- **Starter Envelopes Seeded:** `Personal Living & Essentials`, `Business Ops & Software`, `Tax Reserve`, `Owner Profit Share`.
- **Starter Business Seeded:** `Primary Venture` (default `70%` Reinvest / `30%` Personal Draw split — fully customizable).
- **How to Operate It:**
  1. Open `/business` and configure your **Tax Reserve Policy** (Target Tax Reserve %, Tax Schedule: Quarterly / Annual / Monthly, and Next Tax Deadline).
  2. Record client payments as **`BusinessRevenue`** (via `/business` or `/transactions`). Finance OS calculates your required Tax Reserve **strictly on confirmed Business Revenue** — business expenses never inflate tax obligations.
  3. Record business software/hosting/contractor costs as **`BusinessExpense`** so business P&L stays separate from personal spending.
  4. When paying yourself, record a **`Transfer`** from `Business Operating` → `Personal Checking` (preserving accurate net worth and avoiding double-counting expenses).
  5. Use `/business` to add multiple ventures (each in its own native currency) and track monthly baseline operating costs.

### Option D: Blank Canvas (`blank`)
**Best for:** Experienced budgeters or specialized setups who want to build every account, envelope, and category from scratch.

- **Starter Accounts Seeded:** `Primary Account` (`DailySpending`).
- **Starter Envelopes Seeded:** `General Expenses`.
- **How to Operate It:**
  1. Add your exact accounts on `/accounts` (assigning the right `Role` and native `Currency` to each).
  2. Build your custom envelopes on `/budget` using **`+ Add Envelope`**, choosing each envelope's class (`Committed`, `Spend`, `Savings`, `Sinking`, `Emergency`, `Business`, `Family`).
  3. Add any income streams, investment holdings, businesses, goals, or debts in their respective modules.

---

## 3. Currency & Multi-Currency FX Configuration

Finance OS supports **any valid ISO-4217 currency code** plus `USDT` and `USDC`.

### Single-Currency Setup
- Set your **Base Currency** at registration (or update it anytime in `/settings`).
- Every account, envelope, chart, report, and forecast automatically formats in your chosen currency symbol and minor units (e.g., `$1,250.00`, `€1,250.00`, `£1,250.00`, `₦1,250.00`, `¥1,250`, `CA$1,250.00`).

### Multi-Currency Global Setup (Expats, Remote Workers, Global Investors)
Suppose your Base Currency is `USD`, and you hold:
- Chase Checking (`USD`)
- Revolut (`EUR`)
- Wise (`GBP`)
- Vanguard ETF (`USD`) or Local Savings (`NGN`)

How Finance OS handles this:
1. **Native Currency Storage:** Each account, holding, business, liability, and counterparty loan stores its balances and transactions in its own native currency.
2. **Strict No-Guess FX Policy:** Until an FX rate exists for a foreign currency pair (e.g., `EUR → USD`), Finance OS **excludes** that foreign balance from the single Base Currency Net Worth total and explicitly tells you which currency needs an FX rate. It never silently adds `€1,000 + $1,000 = $2,000`.
3. **Syncing or Entering FX Rates (`/investments`):**
   - Click **`Sync Published Rates → <Your Base Currency>`** to fetch live reference FX rates automatically from `open.er-api.com`.
   - Or manually record an observed rate (e.g., `From EUR`, `To USD`, `Rate 1.09`) if you want to lock a specific bank/broker conversion rate.
   - **Automatic Inverse & USD Cross-Rates:** If you enter `USD → NGN`, Finance OS automatically resolves `NGN → USD` (inverse). If you have `EUR → USD` and `USD → CAD`, it can automatically resolve `EUR → CAD` via USD cross-rate.
4. **Recording Cross-Currency Transfers (`/transactions`):**
   - When moving money between accounts of different currencies, record the transaction as type **`Transfer`**, selecting both source and destination accounts. It will never distort personal spending reports.

---

## 4. Complete Guide to Every Setting (`/settings`)

Every preference in `/settings` takes effect immediately across your workspace without losing data:

| Setting | Default | What It Controls & When to Adjust It |
|---|---|---|
| **Workspace Base Currency** | Chosen at signup | Reporting currency for Dashboard Net Worth, Spendable Cash, Reports, Charts, and Cash-Flow Forecasts. Change anytime if you relocate or switch reporting currencies; then sync FX rates on `/investments`. |
| **Monthly Discretionary Allowance** | `UNKNOWN` (unset) | Your personal monthly ceiling for discretionary spending. Once set, Daily Spending Velocity and Account Health evaluate your pace against this cap. |
| **Watch Band (%)** | `70%` | Triggers an early **Watch** status when monthly discretionary spending reaches this % of your allowance. Lower to `60%` for stricter early warnings. |
| **Warning Band (%)** | `85%` | Escalates alerts to **Warning** when spending nears your cap. |
| **Over-Budget Band (%)** | `100%` | Marks spending as **Over Budget / Attention** once exceeded. |
| **Business Reinvest Split (%)** | `70%` | Default percentage of net business profit retained for growth, tools, and runway. Automatically complements Personal Draw Split (`reinvest + personal = 100%`). |
| **Business Personal Draw Split (%)** | `30%` | Default percentage of net business profit earmarked for personal owner draws. |
| **Security & Password** | — | Change your login password in-app at any time (requires current password + new password of 8+ characters). Old password is invalidated immediately. |

### Comparing the Three Reset / Export / Delete Controls on `/settings`

Choose carefully — each action has a distinct scope:

| Action | What Is Removed | What Is Preserved | Reversible? |
|---|---|---|---|
| **Export (CSV / JSON / Excel / Full Ledger JSON)** | Nothing (read-only download) | Everything | N/A (Always export first!) |
| **Clear entered figures and keep the plan** | Balances, snapshots, transactions, holdings, FX rates | Login, accounts, envelopes, income sources, allocation plan structure | Re-enter figures |
| **Reset Workspace & Re-Run Setup** | All accounts, envelopes, goals, businesses, transactions | Your login email & password (opens `/onboarding` immediately to choose a new framework/currency) | No (data cleared) |
| **Permanently Delete My Account & All Data** | **Everything** belonging to your user account, credentials, audit logs, and any household workspace you own (requires typing **`DELETE`**). Household partners' own accounts remain completely intact. | Nothing | **Irreversible** |

---

## 5. Screen-by-Screen Operating Reference (All 15 Screens)

### `/` — Home Dashboard ("How am I doing financially?")
- **Still to enter**: Actionable checklist of any accounts or targets still `UNKNOWN`. Click any link to enter the missing figure.
- **Daily Spending Velocity**: Displays your **Allowed Burn / Day Remaining**, actual daily burn rate, days remaining in the month, spendable pool remaining, and projected month-end spend.
- **Interactive KPI Cards** (`Confirmed net worth`, `Actually spendable`, `Housing`): Click any card to open **"How this was calculated"** — a transparent line-by-line arithmetic breakdown showing every account, holding, and liability in the formula.
- **This month summary & narrative**: Shows Income, Personal Spending, Savings Recorded, Family Support, Career/Business totals, Transfers (explicitly noted as movements of capital, not expenses), and Savings Rate.
- **Ask the Ledger**: Natural-language Q&A grounded strictly in your recorded ledger facts (never hallucinates missing numbers).

### `/today` — Daily Action Center ("What should I do today?")
- **30 / 60 / 90-Day Cash Flow Radar & Runway**: Projects liquid cash balances 30, 60, and 90 days ahead using your confirmed liquid accounts, dynamic Income Sources, recurring bills, and subscriptions. Displays runway status (`INFINITE`, `HEALTHY`, `CAUTION`, `CRITICAL`) and upcoming scheduled commitments.
- **Ranked Alerts & Open Violations**: Surfaces rule violations (e.g., emergency reserve withdrawal or over-budget envelope) prioritized by urgency.
- **Recommended Action Queue**: Click **Complete**, **Skip**, or **Snooze** (until tomorrow) on daily financial actions.

### `/money` — Visual Money Map ("Where is my money?")
- Interactive grid of every account, envelope, and goal node. Click any node to inspect its **Purpose**, **When it can be used**, and **What happens if you spend it**.

### `/accounts` — Accounts & True Reconciliation
- **Account Roles Explained:**
  - `DailySpending` — liquid accounts counted in spendable cash & runway
  - `SavingsVault` / `GoalVault` / `StrategicBuffer` — protected reserves included in Confirmed Net Worth, excluded from everyday spendable cash
  - `BusinessCard` / `Business` — business operating accounts separated from personal spend
  - `Investment` — brokerage / wealth accounts
  - `TaxReserve` — quarantined tax cash
- **Opening Balance vs. Current Balance Snapshot:**
  - Use **Enter opening balance** once when first adding an account.
  - Use **Enter current balance** periodically to record the real balance shown in your banking app.
- **Show reconciliation**: Compares `Opening Balance + Recorded Transactions` against your latest verified bank balance snapshot and flags the exact discrepancy (`$0.00` = Reconciled; non-zero = Unreconciled variance to investigate).

### `/budget` — Zero-Based Envelopes, Income Sources, Subscriptions & Family
- **Zero-Based Allocation Status**: Shows total unassigned liquid cash. Use **AI Auto-Fill Allocation** or **Manual Allocation** to assign funds to envelopes.
- **Burn Velocity Radar**: Monitors each funded envelope against the calendar day of the month (`ONTRACK`, `CAUTION`, `CRITICAL`).
- **Roll with the punches (Rebalance envelopes)**: Move assigned funds cleanly from an under-spent envelope to cover an over-spent one.
- **Envelope Cards**: Set/save Planned Monthly Target, click **Edit** to change name/class/funding account, or **Delete** to remove.
- **Income Sources & Payday Schedule**: Add salaries, retainers, or freelance payout schedules (`+ Add Income Source`) with expected amount, currency, payday of month, and reliability. Click **Preview Payday** → **Confirm Payday** to execute your allocation plan when money lands.
- **Subscriptions & Recurring Bills**: Full add/edit/delete for recurring software, streaming, rent, or utilities — automatically feeding `/today`'s 30/60/90-day forecast.
- **Family Commitments & Support**: Track recurring family stipends separately from everyday personal spending.

### `/transactions` — Single Entry, AI Co-Pilot & Universal Statement Ingestion
- **Single Entry Tab:**
  - **Quick Entry & AI Co-Pilot**: Type naturally in any currency (e.g., *"Spent €42.50 on groceries yesterday"*, *"Received $3,200 client invoice"*, *"Moved £500 from Checking to Vault"*). Click **Parse with AI Co-Pilot** (or **Standard Parse**), verify the preview, and **Confirm**.
  - **Show detailed entry**: Full structured form supporting all 12 transaction types (`Expense`, `Income`, `Transfer`, `Fee`, `Savings`, `Investment`, `Refund`, `Withdrawal`, `Deposit`, `Adjustment`, `BusinessExpense`, `BusinessRevenue`), fees, currency, destination account (for transfers), and category.
  - **Edit & Void**: Inline editing preserves all metadata (currency, fee, category, business/recurring flags); **Void** reverses the ledger balance impact without destroying audit history.
- **Statement Ingestion Tab:**
  - Upload `.csv`/`.txt` or paste raw CSV bank statements.
  - Supports **Auto-detect (Universal)** plus Chase, BofA, Wells Fargo, Revolut, Wise, Monzo, Stanbic IBTC, OPay, Kuda, Access, and any standard `Date, Description, Amount` or `Debit/Credit` CSV.
  - Automatically flags **Internal Transfers** (so they never count as expenses) and **Potential Duplicates** (one-click **Deselect Duplicates** before **Commit to Ledger**).

### `/goals` — Savings Targets & Sinking Funds
- Create goals across 7 kinds (`SinkingFund`, `Emergency`, `Housing`, `NextRent`, `Children`, `Retirement`, `OperatingReserve`).
- Optionally link a goal to a specific **Funding Account** (progress updates live from that account's confirmed balance) or leave unassigned against general net worth.
- Set a **Target Completion Deadline** to see the exact **Required Monthly Pacing** needed to hit the date on time.
- Mark long-term targets as **Aspiration** to keep them visible without distorting short-term alerts.

### `/investments` — Holdings, Fixed Assets, FX Rates & Retirement
- **Investment Holdings (`+ Add Holding`)**: Track stocks, ETFs, crypto, money market funds, bonds, or real estate in any currency. Enter **Units Held**, **Avg Cost / Unit**, and **Current Price / Unit** to track live Valuation and **Unrealized P&L**. Update unit prices anytime via **Edit Units**.
- **Fixed Assets**: Track laptops, vehicles, equipment, or property with purchase date, salvage value, and useful life (months) to compute straight-line monthly depreciation and current book value.
- **Multi-Pair FX Rates**: Sync live rates (`Sync Published Rates`) or enter manual currency pairs.
- **Pension / Retirement & Actuarial FIRE Simulator**: Record verified pension balances and model Financial Independence targets adjusting annual spend, monthly contribution, expected return %, inflation %, and Safe Withdrawal Rate (SWR %).

### `/business` — Multi-Business Hub & Tax Reserve
- Create and manage one or multiple businesses (`+ Add Business`), each with its own native currency, Reinvest vs. Personal Draw split, and baseline recurring cost lines.
- Log **`BusinessRevenue`** and **`BusinessExpense`** transactions directly against each venture to see live Revenue, Costs, Net Profit, Reinvest Pool, and Personal Draw allowance.
- **Tax Reserve Card**: Customize **Target Tax Reserve (%)**, **Tax Schedule** (`Quarterly`, `Annual`, `Monthly`), and **Next Tax Deadline**. Tracks YTD Gross Business Revenue, Target Tax Reserve Required, and current shortfall/surplus.

### `/debt` — Debt Payoff Engine & Receivables
- **Liabilities (`+ Add Liability`)**: Record credit cards, auto loans, student loans, or vendor debt in any currency with principal, remaining balance, APR %, minimum monthly payment, and due date. Deducted directly from Confirmed Net Worth.
- **Debt Payoff Accelerator (Snowball vs. Avalanche)**: Enter any **Extra Monthly Payment** toward principal to compare:
  - **Avalanche** (highest APR first — minimizes total interest paid and highlights exact interest saved)
  - **Snowball** (smallest balance first — fastest early wins)
  - Displays exact debt-free date, total months, total interest, and target elimination order.
- **Counterparty Loans (`+ Lent Out Money`)**: Track money lent to friends/family/colleagues in native currency with partial repayment tracking (`Active`, `Repaid`, `Defaulted`). Treated as expected receivables, never spendable cash.

### `/reports` — Visual Analytics & Ledger Statements
- **Monthly Cash-Flow Distribution (Sankey Chart)**, **12-Month Net Worth Trajectory**, and **Actuarial FIRE Simulator** — all dynamically formatted in your workspace Base Currency.
- **Ledger Statement Generator**: Generate date-ranged tabular statements for 7 report types: `cash-flow`, `spending`, `family`, `business`, `reconciliation`, `net-worth`, and `monthly`.

---

## 6. Household & Partner Collaboration (`/household` & `/join`)

Share financial visibility with a spouse or partner while keeping individual logins and account lifecycle boundaries intact:

1. **Primary Owner** opens `/household` and clicks **Generate Partner Invite Link**.
2. Copy the generated `/join?token=...` URL and send it to your partner.
3. **Partner** opens the link:
   - If not signed in, they are redirected to `/login?next=/join?token=...` to sign in or create their own account, then returned automatically to `/join`.
   - Click **Accept & Join Household** to connect to the shared household workspace.
4. **Safety Guarantee:** Each partner retains their own login and security controls. If a partner deletes their own account from `/settings`, **only** their own user account is deleted — the primary owner's workspace and financial records remain completely untouched.

---

## 7. Offline-First PWA Usage (Mobile & Low-Connectivity)

Finance OS is installable as a **Progressive Web App (PWA)** on iOS Safari (*Share → Add to Home Screen*), Android Chrome (*Install App*), and desktop browsers:

- **Offline Detection:** When your device loses internet connectivity, an **Offline mode** banner appears on `/today` and `/transactions`.
- **Offline Entry:** Open `/transactions` → **Show detailed entry (Offline Ready)** to log transactions using your locally cached accounts and categories. Clicking **Save to Offline Queue** stores the transaction safely in browser IndexedDB.
- **Automatic Sync:** The moment connectivity returns, Finance OS displays the count of queued transactions and syncs them automatically to your ledger (or click **Sync to ledger** manually).

---

## 8. Recommended Operating Cadence

| Cadence | Time | Exact Checklist |
|---|---|---|
| **Daily** | 2 min | Log card/cash spend via `/transactions` Quick Entry (or offline queue). Glance at Daily Spending Velocity on `/`. |
| **Every Payday** | 5 min | Record income (or click **Confirm Payday** on `/budget`). Assign **Unassigned Cash** down to `0.00` across envelopes. If solopreneur, move your Tax Reserve % to your Tax Vault as a `Transfer`. |
| **Weekly** | 10 min | Import bank CSV statements on `/transactions` (deselecting duplicates). Check `/budget` **Burn Velocity Radar** and rebalance any over-pacing envelope. Check `/today` for upcoming 7-day bills. |
| **Monthly** | 20 min | Reconcile every active account on `/accounts` (**Enter current balance** → **Show reconciliation** until delta = `0.00`). Update investment unit prices and sync FX rates on `/investments`. Review `/reports` (`monthly` & `net-worth`) and download a JSON backup from `/settings`. |

---

## 9. Troubleshooting & FAQ Matrix

| Situation | Cause & Solution |
|---|---|
| **My account shows `UNKNOWN` balance.** | No opening or current balance snapshot has been entered yet. Go to `/accounts`, click **Enter opening balance** (or **Enter current balance**), and save the verified amount from your bank app. |
| **My foreign-currency account isn't included in Base Currency Net Worth.** | Finance OS never guesses exchange rates. Go to `/investments` → **FX Rates** and click **Sync Published Rates** (or enter a manual pair for that currency). |
| **A transfer between my own banks inflated my spending.** | The entry was saved as `Expense` instead of `Transfer`. Open `/transactions`, click **Edit** on that row, change Type to `Transfer`, and select the destination account. |
| **My Daily Spending Velocity shows `Pool exhausted` (`0.00`) right after signup.** | You haven't assigned cash to a `Spend`-class envelope yet (or haven't confirmed an opening balance). Confirm your checking balance on `/accounts`, then allocate funds to your spend envelopes on `/budget`. |
| **I want to switch from USD to EUR (or another currency) without losing my data.** | Go to `/settings`, change **Workspace Base Currency**, and click **Save Preferences**. Then click **Sync Published Rates** on `/investments` so existing accounts in your previous currency convert cleanly. |
| **I want to switch from 50/30/20 to Solopreneur (or Zero-Based).** | You can either add the extra accounts/envelopes/businesses manually (zero data loss), or click **Reset Workspace & Re-Run Setup** in `/settings` for a fresh template start. |
| **My bank CSV didn't auto-detect.** | Switch **Bank Format** on `/transactions` → **Statement Ingestion** to `Universal Bank CSV (Date, Description, Amount / Debit & Credit)` — it dynamically maps common column header synonyms worldwide. |
| **My reconciliation shows a non-zero discrepancy.** | Either a transaction (often a bank fee, pending card hold, or cash withdrawal) wasn't recorded, or the opening balance was slightly off. Check your bank app since the opening date and add the missing entry, then re-check reconciliation. |
