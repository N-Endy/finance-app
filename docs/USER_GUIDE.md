# Finance OS: User Guide & Operating Manual

Welcome to **Finance OS**, a multi-tenant, multi-currency personal & solopreneur financial operating system built around a foundational rule: **Bank balances are never treated as spendable cash. Every unit of currency has a job, transfers between your own accounts never count as expenses, foreign currencies are never summed 1:1 without a recorded FX rate, and missing facts always stay UNKNOWN.**

---

## Table of Contents

1. [Choose Your Operating Style](#1-choose-your-operating-style)
2. [Quick Start & Account Setup](#2-quick-start--account-setup)
3. [Core Modules & Workflows](#3-core-modules--workflows)
   - [Zero-Based Envelopes & Dynamic Payday Plans](#zero-based-envelopes--dynamic-payday-plans)
   - [Multi-Currency Accounts, Reconciliation & FX](#multi-currency-accounts-reconciliation--fx)
   - [Single Entry, AI Co-Pilot & Bank Statement Ingestion](#single-entry-ai-co-pilot--bank-statement-ingestion)
   - [Investments, Holdings & Fixed Assets](#investments-holdings--fixed-assets)
   - [Solopreneur Business Hub & Tax Reserve](#solopreneur-business-hub--tax-reserve)
   - [Debt Payoff Engine (Snowball vs. Avalanche)](#debt-payoff-engine-snowball-vs-avalanche)
   - [Household Collaboration & Partner Invites](#household-collaboration--partner-invites)
4. [Settings, Security & Data Portability](#4-settings-security--data-portability)
5. [Troubleshooting & Best Practices](#5-troubleshooting--best-practices)

---

## 1. Choose Your Operating Style

| If Your Goal Is... | Recommended Template | Core Focus |
|:---|:---|:---|
| **"Give every unit of income a clear job."** | **Zero-Based Budgeting** | Envelope allocations, Ready-to-Assign, live burn-rate radar |
| **"Live below my means with simple guardrails."** | **50/30/20 Proportional** | 50% Needs, 30% Wants, 20% Savings & Investments |
| **"Separate freelance/agency money from personal spend."** | **Solopreneur Hub** | Native-currency Business P&L, Reinvest/Draw split, Tax Reserve |
| **"Eliminate high-interest debt fastest."** | **Debt Payoff Engine** | Snowball vs. Avalanche simulator with extra monthly principal |
| **"Track global accounts across multiple currencies."** | **Multi-Currency Wealth** | Any ISO-4217 currency + `USDT`/`USDC`, multi-pair FX, holdings |

---

## 2. Quick Start & Account Setup

### Step 1: Register & Pick Your Base Currency
1. Navigate to `/login` and select **Create Account**.
2. Enter your **Full Name**, **Email**, and a strong **Password** (8+ characters).
3. Choose your **Base Currency** from popular ISO-4217 currencies (`USD`, `EUR`, `GBP`, `CAD`, `AUD`, `CHF`, `JPY`, `NGN`, `KES`, `ZAR`, `GHS`, `INR`, `BRL`, `MXN`, `SGD`, `AED`, `USDT`, `USDC`) or enter any valid ISO-4217 code during onboarding.
4. Complete the 3-step setup wizard (`/onboarding`) by adding your initial accounts and choosing a budget framework (or **Blank Canvas**).

> Every workspace runs with strict tenant isolation. New accounts start completely clean with zero pre-seeded third-party institutions or demo balances.

### Step 2: Add Your Real Accounts (`/accounts`)
Click **`+ Add Account`** and specify:
- **Account Name** & **Institution** (e.g., *Chase Checking*, *Revolut EUR*, *Vanguard Brokerage*, *Cash Wallet*).
- **Role**: `Daily Spending`, `Savings Vault`, `Goal Vault`, `Buffer Reserve`, `Business`, `Investment`, or `Tax Reserve`.
- **Native Currency**: Each account maintains balances and transactions in its own ISO-4217 currency.
- **Opening Balance**: Automatically recorded as your initial balance snapshot so your net worth and liquid cash are accurate from Day 1.

---

## 3. Core Modules & Workflows

### Zero-Based Envelopes & Dynamic Payday Plans (`/budget`)
- **Envelopes**: Create envelopes with planned monthly allocations and watch the live **Burn Radar** (`On Track`, `Caution`, `Critical`) track pace against the calendar month.
- **Dynamic Income Sources**: Add your own salary, retainer, or payout schedules (`+ Add Income Source`) and preview/confirm payday allocation splits into your accounts and envelopes.
- **Subscriptions & Family Support**: Track recurring subscriptions and monthly family support recipients directly in `/budget`, with full add/edit/delete support.

### Multi-Currency Accounts, Reconciliation & FX (`/accounts` & `/investments`)
- **Reconciliation**: Click **Reconcile / Snapshot** on any account to enter the real balance shown in your banking app. Finance OS computes the exact variance against your ledger.
- **Strict FX Discipline**: Foreign-currency accounts are never summed 1:1 into your base currency. Record explicit FX pairs or click **Sync Published Rates** on `/investments` to pull live rates for your workspace base currency. Cross-rates via USD are computed automatically when direct pairs exist.

### Single Entry, AI Co-Pilot & Bank Statement Ingestion (`/transactions`)
- **Quick Entry & AI Co-Pilot**: Type natural-language entries in any currency (e.g., *"Spent €42.50 on groceries at Lidl"*, *"Received £2,800 client invoice"*, *"Moved $500 from Checking to Vault"*) and confirm the parsed transaction.
- **Detailed Entry & Full Metadata Editing**: Log or edit any transaction while preserving category, business tag, family recipient, and linked accounts.
- **Offline-First PWA Queue**: If you lose network connectivity, both Quick Entry and Detailed Entry queue transactions locally in your browser and automatically sync once you are back online.
- **Universal Bank Statement Ingestion**: Upload or paste CSV statements (auto-detecting Chase, Revolut, Wise, Monzo, Stanbic IBTC, OPay, Kuda, Access, or any generic bank CSV). Transfers and duplicates are flagged before committing.

### Investments, Holdings & Fixed Assets (`/investments`)
- **Custom Holdings CRUD**: Click **`+ Add Holding`** to track stocks, ETFs, mutual funds, crypto, or fixed-income positions in any currency, linked optionally to an investment account.
- **Unit Valuations**: Update current price/unit count on any holding at any time to recalculate unrealized gain/loss.
- **Fixed Assets & Retirement**: Track real estate, vehicles, or equipment and project long-term retirement targets.

### Solopreneur Business Hub & Tax Reserve (`/business`)
- **Multi-Currency Business P&L**: Track each business in its native currency with revenue, operating costs, net profit, and reinvestment vs. personal draw splits.
- **Configurable Tax Reserve**: Customize your **Target Tax Reserve %**, **Tax Schedule** (Quarterly / Annual / Monthly), and **Next Tax Deadline** directly on `/business`. Tax reserve requirements are calculated strictly on confirmed **Business Revenue** (never inflating tax obligations from personal salary or internal transfers).

### Debt Payoff Engine (Snowball vs. Avalanche) (`/debt`)
- Record liabilities (APR, minimum payment, native currency) and money lent out to counterparties.
- Enter any **Extra Monthly Payment** toward principal to compare **Avalanche** (lowest interest paid) vs. **Snowball** (fastest psychological win) elimination timelines side by side.

### Household Collaboration & Partner Invites (`/household` & `/join`)
- Generate a secure partner invite link from `/household` and copy the direct `/join?token=...` URL.
- When your partner visits the invite link, they can sign in or register and accept the invite directly to view shared household aggregates while maintaining their own login and private account lifecycle.

---

## 4. Settings, Security & Data Portability (`/settings`)

- **Base Currency & Alert Bands**: Change your workspace base currency, set your **Monthly Discretionary Allowance**, and customize `Watch`, `Warning`, and `Over-Budget` percentage thresholds plus your default Business Reinvest/Personal split.
- **In-App Password Change**: Update your login password directly from the **Security & Password** card (requires your current password and a new 8+ character password).
- **Exports**: Download CSV, JSON, Excel summaries, or a full JSON ledger backup at any time.
- **Workspace Reset**: Use **Reset Workspace & Re-Run Setup** to clear accounts/transactions and re-open `/onboarding` without deleting your login.
- **GDPR Account Purge**: Click **Permanently Delete My Account & All Data** and type **`DELETE`** to irreversibly erase your own user account, credentials, and tenant data (leaving any household partner accounts untouched).

---

## 5. Troubleshooting & Best Practices

| Situation | Recommended Action |
|:---|:---|
| **"My foreign account isn't included in Base Currency Net Worth."** | Go to `/investments` → FX Rates and click **Sync Published Rates** (or enter a manual pair). Finance OS never guesses exchange rates. |
| **"A transfer between my own banks looks like an expense."** | Edit the transaction in `/transactions` and set Type to `Transfer` with both source and destination accounts selected. |
| **"I want to switch my workspace Base Currency."** | Go to `/settings`, choose your new **Workspace Base Currency**, and click **Save Preferences** — no workspace reset required. |
| **"I logged an expense while offline."** | Check the Offline Mode banner on `/today` or `/transactions`. Queued entries sync automatically when connectivity returns. |

---

*Finance OS — Institutional discipline for personal & solopreneur wealth.*
