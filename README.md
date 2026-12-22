# Finance OS

A multi-tenant, multi-currency personal & solopreneur financial operating system. Every unit of currency has a job. Bank balances are never treated as spendable cash. Transfers between your own accounts are never counted as expenses. Missing facts stay `UNKNOWN`.

## Architecture & Stack

- **Backend**: ASP.NET Core 10 + EF Core (PostgreSQL in Docker/production, SQLite for zero-config local dev)
  - Strict multi-tenant isolation via `ITenantEntity` + fail-closed EF Core global query filters + per-request `TenantResolutionMiddleware`
  - Modular bounded services (`AuthService`, `AccountLedgerService`, `BudgetPlanningService`, `WealthService`, `BusinessTaxService`, `DebtService`, `ForecastInsightsService`, `HouseholdService`, `AssistantService`, `DataPortabilityService`)
  - Universal ISO-4217 `CurrencyCode` value object (+ `USDT`/`USDC`) with multi-pair FX conversion (direct, inverse, and USD cross-rate — never inventing FX)
- **Frontend**: Next.js 15 App Router PWA (`web/`)
  - Dynamic workspace base currency (`CurrencyProvider`), offline-first transaction queue, accessible confirmation modals, and custom SVG cash-flow/trajectory/FIRE visualizations
- **Containerized Deployment**: Docker Compose with PostgreSQL + API + Web

## Quick Start (Local Development)

Local development defaults to SQLite (`financeos.db` next to the API) so you can run the full stack immediately without Docker.

```bash
cd src/FinanceOS.Api
dotnet run
```

```bash
cd web
npm install
npm run dev
```

Open `http://localhost:3000`. Register your own account, choose your base currency (any ISO-4217 currency, e.g. `USD`, `EUR`, `GBP`, `CAD`, `NGN`, `KES`, `INR`, `JPY`, etc.), and complete the 3-step onboarding wizard. Every workspace starts clean with zero hardcoded accounts or legacy sample data.

- **Web App**: `http://localhost:3000`
- **API**: `http://localhost:5080`
- **OpenAPI**: `http://localhost:5080/openapi/v1.json`

## Key Capabilities

- **Accounts & True Reconciliation**: Multi-currency accounts, opening balance snapshots, reconciliation delta checks, and net-worth inclusion across cash, vaults, and investments.
- **Zero-Based Envelopes & Dynamic Payday Plans**: Envelope budgeting, live burn-rate radar, custom income sources, percentage/fixed allocation plans, recurring bills, and subscriptions CRUD.
- **Universal Statement Ingestion & AI Co-Pilot**: Natural-language multi-currency entry parser, global CSV statement import (Chase, Revolut, Wise, Monzo, Stanbic, OPay, Kuda, Access, Generic), and offline-first queueing.
- **Wealth & Multi-Pair FX**: Custom investment holdings CRUD with unit valuation, fixed assets, multi-pair FX sync (`open.er-api.com`), pension, and retirement/FIRE projection.
- **Solopreneur & Tax Hub**: Native-currency business P&L, configurable reinvestment/personal draw splits, and customizable Tax Reserve percentage & schedule calculated strictly on business revenue.
- **Debt Payoff Engine**: Multi-currency Snowball vs. Avalanche payoff accelerator and counterparty loan receivables tracker.
- **Household Collaboration**: Dedicated `/join?token=` partner invite links, shared workspace metrics, and partner removal (with strict per-user account deletion boundaries).
- **Privacy & Portability**: Full CSV/JSON/Excel exports, in-app password change, workspace reset, and irreversible GDPR self-account purge.

## Tests & Verification

```bash
dotnet test FinanceOS.sln
cd web && npx tsc --noEmit && npm run build
```

## Non-Negotiable Financial Principles

- Transfers between your own accounts are never expenses and never distort net worth.
- Last-known, expected, and estimated figures remain explicitly labelled.
- Foreign-currency balances are never summed 1:1 into base currency without an explicit FX rate.
- No fabricated balances, revenue, or tax estimates — unrecorded data stays `UNKNOWN`.
- Recommendations never move money automatically at a bank.
