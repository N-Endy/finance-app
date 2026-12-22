# Finance OS — Global Multi-Tenant SaaS Transformation Plan

## 1. Overview
Transform **Finance OS** from a hybrid single-owner Nigerian workbook app into a production-ready, **public multi-tenant, multi-currency SaaS personal & solopreneur financial operating system** for global users—retiring all legacy `nnamdi@local` / `PlanSeeder` hardcoding, closing all security/accuracy bugs, completing every missing CRUD surface, modularizing the backend, and polishing the PWA experience.

### Locked Architectural Decisions
- **Product Scope:** Public multi-tenant, multi-currency SaaS for global users.
- **Legacy Retirement:** Fully retire `PlanSeeder`, hardcoded `nnamdi@local`, MatchPredictor defaults, and fixed `₦543k`/`₦400k` waterfalls in favor of dynamic user-configured income sources, allocation plans, holdings, subscriptions, and businesses.
- **Currency Model:** Refactor `Currency` from a fixed enum to validated **ISO-4217 currency codes + `USDT`** (e.g., `CurrencyCode` value object stored as `varchar(8)` uppercase string) with dynamic multi-pair FX conversion (preserving "no invented FX" until fetched or entered).
- **Database Strategy:** Clean-slate schema reset with proper provider-aware **EF Core Migrations** (SQLite for local dev, PostgreSQL for Docker/Railway) and EF Core global tenant query filters (`OwnerId`).
- **Authentication Scope:** Harden Cookie Auth (strict tenant isolation, CSRF/SameSite/Secure hygiene, rate limits, in-app password change in Settings). Email verification & SMTP password reset are deferred to a post-launch phase.

---

## 2. Project Type
**WEB** — Full-stack Web Application & Progressive Web App
- **Backend:** ASP.NET Core 10 + EF Core 10 (SQLite / PostgreSQL)
- **Frontend:** Next.js 15 (App Router) + React 19 + TypeScript + Custom CSS Design System (Dark Emerald `#07110d` / `#1ee087`, no purple)

---

## 3. Success Criteria
- [x] **Zero cross-tenant data leaks:** Every tenant-scoped entity is enforced at both `FinanceDbContext` global query filter level and explicit ownership checks on writes/foreign keys.
- [x] **Zero hardcoded NGN / legacy personal artifacts:** Searching `src/` and `web/` returns no `nnamdi@local`, `PlanSeeder`, `matchpredictor` fallback, `54_300_000`, `40_000_000`, or hardcoded `₦` formatting for non-NGN users.
- [x] **Universal ISO-4217 multi-currency:** Any user in `USD`, `EUR`, `GBP`, `CAD`, `AUD`, `NGN`, `JPY`, `ZAR`, `KES`, `INR`, `USDT`, etc. gets accurate formatting, native currency accounts, and strict multi-pair FX conversion in Net Worth & reports without silent 1:1 mixing.
- [x] **Day-1 flows work accurately for new signups:** Creating an account with an initial balance immediately displays confirmed balance; saving planned budgets persists cleanly; `SavingsVault` and `GoalVault` appear in Net Worth; Tax Reserve counts only business revenue.
- [x] **Complete dynamic CRUD:** Users can create/edit/delete Accounts, Envelopes, Income Sources & Allocation Plans, Goals, Holdings (with unit P&L), Fixed Assets, Subscriptions, Recurring Items, Family Recipients, Businesses, Liabilities, and Counterparty Loans.
- [x] **Modular backend & clean migrations:** `FinanceOsService` (4,576 lines) decomposed into 12 focused domain services; `DatabaseMigrator` retired in favor of clean `FinanceDbContext` + `DesignTimeDbContextFactory`.
- [x] **Verified quality:** All .NET domain & API integration tests pass (27/27), `npx tsc --noEmit` & `npm run build` pass (20/20 routes), live 10-step Playwright E2E test passes with zero 5xx and zero React/page errors, and security/audit scans are verified.

---

## 4. Tech Stack & Target File Structure

### Target Backend Structure (`src/`)
```text
src/
├── FinanceOS.Domain/
│   ├── CurrencyCode.cs                # Validated ISO-4217 + USDT value object & formatting registry
│   ├── Money.cs                       # Minor-unit Money(long MinorUnits, CurrencyCode Currency)
│   ├── Enums.cs                       # Domain enums (Currency enum retired)
│   ├── Entities/
│   │   ├── ITenantEntity.cs           # Common OwnerId contract for global query filters
│   │   ├── IdentityAndLedger.cs
│   │   └── PlanningAndGoals.cs
│   └── Services/
│       ├── FinancialEngine.cs         # Base-currency-aware calculators + multi-pair FX NetWorthCalculator
│       ├── QuickEntryParser.cs        # Multi-currency parser ($, €, £, ₦, CA$, A$, ISO codes)
│       ├── RuleEngine.cs
│       ├── AssistantEngine.cs
│       └── LedgerFacts.cs
├── FinanceOS.Application/
│   ├── Abstractions/
│   │   ├── ICurrentUser.cs
│   │   ├── ITenantContext.cs          # Resolves active OwnerId (own or joined Household PrimaryOwnerId)
│   │   └── IAccountFeed.cs
│   └── Contracts/                     # Split DTO files by bounded context
├── FinanceOS.Infrastructure/
│   ├── Data/
│   │   ├── FinanceDbContext.cs        # Global OwnerId query filters + ISO CurrencyCode conversions
│   │   ├── Migrations/                # EF Core Migrations (Sqlite & Postgres design-time factories)
│   │   └── TemplateEngine.cs          # Creates Accounts, Envelopes, Categories, Default AllocationPlan & Rules
│   └── Services/
│       ├── TenantContext.cs
│       ├── AuthService.cs             # Setup, Register, Login, Logout, ChangePassword, DeleteAccount
│       ├── AccountLedgerService.cs    # Accounts, Snapshots, EffectiveBalance, Reconciliation, Transactions
│       ├── BudgetPlanningService.cs   # Envelopes, Assignments, Unassigned, Rebalance, IncomeSources, Plans
│       ├── WealthService.cs           # Goals, Holdings, FixedAssets, FX Rates, Pension, Retirement
│       ├── BusinessTaxService.cs      # Multi-Business CRUD, P&L, Baselines, Tax Reserve (configurable rate/schedule)
│       ├── DebtService.cs             # Liabilities, CounterpartyLoans, Snowball/Avalanche Simulator
│       ├── ForecastInsightsService.cs # Dashboard, Explain, CashFlowForecast, Velocity, Alerts, Actions, Reports
│       ├── HouseholdService.cs        # Workspaces, Invites, Join, Members
│       ├── AssistantService.cs        # Grounded AI Q&A, NL Transaction Parse, AI Payday Recommendation
│       ├── DataPortabilityService.cs  # Export (CSV/JSON/XLSX/Full), Import, Workspace Reset
│       ├── BankStatementParserService.cs # Multi-currency CSV ingestion
│       ├── FxRateClient.cs            # Dynamic base-currency FX pull from open.er-api.com
│       └── OpenAiLedgerClient.cs
└── FinanceOS.Api/
    ├── Program.cs                     # Clean DI registration + EF MigrateAsync + Auth/CORS/RateLimiting
    └── Controllers/                   # Split controllers by bounded context (same /api/v1/* routes)
```

### Target Frontend Additions (`web/`)
```text
web/
├── app/
│   ├── join/page.tsx                  # Dedicated household invite landing/join redirect route
│   ├── income/page.tsx                # (Or tab in /budget) Dynamic Income Sources & Allocation Plan builder
│   └── [all 15 existing routes]       # Base-currency aware, full CRUD, fixed status badges & forms
├── components/
│   ├── currency-context.tsx           # Global user baseCurrency + currency symbol/formatter context
│   ├── charts.tsx                     # Dynamic currency-formatted SVG charts & FIRE simulator
│   └── ui.tsx                         # Remove require("react"), clean ESM hooks
└── e2e/                               # Playwright E2E verification suite
```

---

## 5. Phased Task Breakdown

> **Execution Rule:** Complete and verify each Milestone before starting the next. Parallelize independent frontend/backend tasks only when API contracts are settled.

### Milestone 1 — Security, Clean-Slate Schema & Day-1 Data Integrity (P0)
*Goal: Close all multi-tenant security holes, retire `PlanSeeder`/legacy hardcoding, rebuild DB cleanly with EF Core Migrations, and fix every P0 accuracy bug.*

- **M1.1 — Introduce `ITenantEntity` & `CurrencyCode` Value Object**
  - **Agent:** `database-architect` | **Skills:** `database-design`, `clean-code` | **Priority:** P0 | **Deps:** None
  - **INPUT:** `Money.cs`, `Enums.cs`, `IdentityAndLedger.cs`, `PlanningAndGoals.cs`
  - **OUTPUT:** `CurrencyCode` (validated uppercase ISO-4217 + `USDT`, formatting map + fallback, zero-decimal awareness if needed), `ITenantEntity` implemented on all tenant-owned entities, `TaxReservePercent` & `TaxSchedule` fields on `Owner` or `Business`.
  - **VERIFY:** `FinanceOS.Domain` builds cleanly; unit tests cover `CurrencyCode` parsing/formatting (`USD`, `EUR`, `GBP`, `NGN`, `CAD`, `AUD`, `JPY`, `USDT`, invalid code rejection).

- **M1.2 — Global Tenant Query Filters & EF Core Migrations (Clean Slate)**
  - **Agent:** `database-architect` + `security-auditor` | **Skills:** `database-design`, `vulnerability-scanner` | **Priority:** P0 | **Deps:** M1.1
  - **INPUT:** `FinanceDbContext.cs`, `DatabaseMigrator.cs`, `CurrentUser.cs`, `Program.cs`
  - **OUTPUT:** `ITenantContext` resolving effective `OwnerId` (supporting joined `HouseholdWorkspace`), global EF Core `HasQueryFilter` on all `ITenantEntity` sets, clean-slate EF Core Migrations for SQLite & PostgreSQL, remove old `financeos.db*` and brittle `DatabaseMigrator` DDL hacks.
  - **VERIFY:** Fresh SQLite startup applies migrations with zero warnings; cross-tenant query returns empty; `BaseCurrency` stores valid ISO `"USD"`/`"NGN"` string (no invalid `0` enum).

- **M1.3 — Close All IDOR Gaps & Harden Auth (+ In-App Password Change)**
  - **Agent:** `security-auditor` + `backend-specialist` | **Skills:** `vulnerability-scanner`, `api-patterns` | **Priority:** P0 | **Deps:** M1.2
  - **INPUT:** `FinanceOsService.cs`, `FinanceControllers.cs`, `Program.cs`
  - **OUTPUT:** Explicit ownership validation on `CreateTransaction`, `UpdateTransaction` (account, counterparty, category, envelope, goal, business, family recipient), and `UpsertSubscription`; add `POST /api/v1/auth/change-password`; add rate limiting to register/change-password; remove `PlanSeeder` & `nnamdi@local` special cases permanently.
  - **VERIFY:** Integration tests confirm Tenant A gets 400/404 when attempting to create/update a transaction or subscription referencing Tenant B's IDs, and password change invalidates old password.

- **M1.4 — Fix P0 Day-1 Financial Accuracy Bugs**
  - **Agent:** `backend-specialist` | **Skills:** `clean-code`, `testing-patterns` | **Priority:** P0 | **Deps:** M1.2
  - **INPUT:** `FinanceOsService.cs`, `TemplateEngine.cs`
  - **OUTPUT:**
    1. `CreateAccountAsync` records BOTH `"opening"` and `"manual"` (or makes `ComputeEffectiveBalance` fall back to `"opening"` snapshot when no later `"manual"` snapshot exists) so new accounts with `InitialBalance` immediately display confirmed balance and reconcile cleanly.
    2. `TemplateEngine` auto-creates an active default `AllocationPlan` + starter `IncomeSource` + universal default `FinancialRule`s (`transfer-not-expense`, `emergency-protection`) so saving planned budgets works immediately for all new users.
    3. `BuildNetWorthAsync` includes `SavingsVault` and `GoalVault` accounts (de-duplicating any holding linked via `Holding.AccountId` so nothing double-counts).
    4. `GetTaxReserveStatusAsync` filters strictly `t.Type == TransactionType.BusinessRevenue` (never summing `BusinessExpense`).
    5. `GetBurnVelocityRadarAsync` scopes `Assignments` by `owner.Id` at the database query level.
  - **VERIFY:** New API tests verify: register new user → create account with `\$2,500` → balance is `\$2,500` (not `UNKNOWN`) → add savings vault `\$1,000` → Net Worth is `\$3,500` → save envelope budget `\$600` → persists on reload → log business expense → YTD tax revenue remains `\$0`.

---

### Milestone 2 — True Global Multi-Currency Engine (P0)
*Goal: Make every backend calculation, FX feed, statement parser, and frontend view 100% base-currency-aware with safe multi-pair FX conversion.*

- **M2.1 — Multi-Pair FX Engine & Dynamic FX Feed**
  - **Agent:** `backend-specialist` | **Skills:** `clean-code`, `api-patterns` | **Priority:** P0 | **Deps:** M1.1, M1.4
  - **INPUT:** `FinancialEngine.cs`, `FxRateClient.cs`, `FinanceOsService.cs`, `FinanceControllers.cs`
  - **OUTPUT:**
    - `NetWorthCalculator.Calculate` accepts a dictionary/list of `ExchangeRate`s; converts any foreign `CurrencyCode` → `baseCurrency` (supporting direct or inverse rate), and **explicitly excludes & labels** any foreign currency without an entered/fetched FX rate (never adds 1:1!).
    - `FxRateClient` fetches `v6/latest/{baseCurrency}` and stores rates for any requested pair (`POST /api/v1/exchange-rates/sync`), replacing hardcoded `USD/NGN`-only `EnsureTodaysUsdNgnAsync`.
    - All calculators in `FinancialEngine.cs` (`AllocationMath`, `ReconciliationCalculator`, `BudgetStatusCalculator`, `SinkingFundMath`, `EmergencyTarget`, `RetirementCalculator`, `AssistantEngine`) accept `CurrencyCode` instead of hardcoding `Currency.Ngn`.
  - **VERIFY:** Domain unit tests verify USD-base user with EUR + NGN accounts: without FX rate, EUR/NGN stay excluded & labelled; with FX rates, Net Worth converts accurately to USD.

- **M2.2 — Eliminate Hardcoded `NGN` Across Backend Services & Parsers**
  - **Agent:** `backend-specialist` | **Skills:** `clean-code` | **Priority:** P0 | **Deps:** M2.1
  - **INPUT:** `FinanceOsService.cs`, `BankStatementParserService.cs`, `QuickEntryParser.cs`
  - **OUTPUT:**
    - `MonthTotalsAsync`, `MoneyMapAsync`, `CalculateBusinessDtoAsync`, `ReportAsync`, `FamilyAsync`, `Evidence()`, `GetCashFlowForecastAsync` all respect `owner.BaseCurrency` and native account currencies (no cross-currency summing without FX).
    - `BankStatementParserService` infers currency from target account or owner `BaseCurrency` (supports Chase/Revolut/Wise/Monzo/Universal CSV headers in addition to Nigerian banks).
    - `QuickEntryParser` detects currency symbols (`$`, `€`, `£`, `₦`, `CA$`, `A$`, `₮`) and ISO codes, defaulting to `owner.BaseCurrency`.
  - **VERIFY:** Integration tests for EUR, GBP, CAD, and NGN tenants verify zero `₦` characters appear in API responses for non-NGN tenants.

- **M2.3 — Global Currency Context & Frontend Multi-Currency Sweep**
  - **Agent:** `frontend-specialist` | **Skills:** `frontend-design`, `react-best-practices` | **Priority:** P0 | **Deps:** M2.2
  - **INPUT:** `web/lib/currency.ts`, `web/components/charts.tsx`, `web/app/{onboarding,accounts,transactions,investments,business,debt,reports,settings}/page.tsx`
  - **OUTPUT:**
    - Shared `CurrencyProvider` / hook reading `auth.me().baseCurrency` + unified ISO-4217 currency selector list (20+ popular currencies + `USDT`) synced across Login, Onboarding, Accounts, Debt, Investments, Business, Transactions.
    - Refactor `NetWorthTrajectoryChart`, `CashFlowSankeyChart`, and `FireSimulatorWidget` in `charts.tsx` to format using `baseCurrency` with sensible default ranges scaled to the user's actual numbers (no hardcoded `₦` or "Nigerian inflation").
    - Remove all hardcoded `"NGN"` and `₦` prefixes from `transactions`, `business`, `debt`, `investments`, and `layout.tsx` metadata.
  - **VERIFY:** `npx tsc --noEmit` passes; manual/Playwright test with a `USD` and `EUR` user confirms zero `₦` symbols appear across all 15 pages.

---

### Milestone 3 — Complete Dynamic CRUD & Broken Flow Fixes (P1)
*Goal: Replace all legacy hardcoded plans with dynamic user-managed entities and fix every broken frontend/backend wiring bug.*

- **M3.1 — Dynamic Income Sources & Allocation Plan Engine**
  - **Agent:** `backend-specialist` + `frontend-specialist` | **Skills:** `api-patterns`, `frontend-design` | **Priority:** P1 | **Deps:** M2.1
  - **INPUT:** `IncomeSource`, `AllocationPlan`, `AllocationLine`, `FinanceOsService.cs`, `web/app/budget/page.tsx`
  - **OUTPUT:**
    - Full CRUD endpoints `/api/v1/income-sources` and `/api/v1/allocation-plans` (replacing hardcoded `543k` salary and `400k` secondary waterfall).
    - Dynamic `PreviewIncomeAsync` / `ConfirmIncomeAsync` driven strictly by the user's configured `IncomeSource` and `AllocationPlan` lines (supporting `Fixed`, `Percent`, and `Remainder` allocation kinds).
    - `GetCashFlowForecastAsync` reads actual `IncomeSources` (`ExpectedDayOfMonth`, `ExpectedAmountMinor`) instead of hardcoded day 27.
    - Frontend UI in `/budget` (or dedicated Income & Plans panel) to add/edit/delete income sources and build payday split plans.
  - **VERIFY:** New user creates "Biweekly Paycheck" (`\$2,500`, day 15) + allocation plan → previews payday split → confirms → cash-flow forecast reflects day 15 inflows.

- **M3.2 — Missing Wealth, Subscription, Recurring & Family CRUD**
  - **Agent:** `backend-specialist` + `frontend-specialist` | **Skills:** `api-patterns`, `frontend-design` | **Priority:** P1 | **Deps:** M2.3
  - **INPUT:** `FinanceControllers.cs`, `web/app/{investments,business,budget,today}/page.tsx`
  - **OUTPUT:**
    - **Holdings CRUD:** `POST /api/v1/holdings`, `DELETE /api/v1/holdings/{id}`, include `Slug` in `HoldingDto` so `investments/page.tsx` updates unit valuations by actual `id` or `slug` without failing; add `+ Add Holding` modal on `/investments`.
    - **Subscriptions & Recurring CRUD:** Complete `POST/PUT/DELETE /api/v1/subscriptions` and `/api/v1/recurring` + clean UI on `/budget` and `/business` (feeding `/today` calendar & 30/60/90 forecast).
    - **Family Recipients CRUD:** `POST/PUT/DELETE /api/v1/family-recipients` + UI on `/budget` or `/household`.
    - **Configurable Tax Reserve:** Allow configuring tax reserve % and quarterly/annual tax schedule in `/business`.
  - **VERIFY:** New user creates a stock holding (`AAPL`, 10 units), a Netflix subscription, and a custom tax rate (25%), and sees them live in Net Worth, Cash Flow Forecast, and Tax Vault.

- **M3.3 — Fix Wiring Bugs & True Offline-First Quick Entry**
  - **Agent:** `frontend-specialist` + `backend-specialist` | **Skills:** `frontend-design`, `systematic-debugging` | **Priority:** P1 | **Deps:** M2.3
  - **INPUT:** `web/app/budget/page.tsx`, `web/app/transactions/page.tsx`, `web/app/settings/page.tsx`, `web/app/join/page.tsx` (new), `web/lib/offline-queue.ts`
  - **OUTPUT:**
    1. Fix Burn Velocity Radar badge status matching (`CriticalDepleted` / `Warning` / `OnTrack`) in `budget/page.tsx`.
    2. Fix inline transaction edit in `transactions/page.tsx` to preserve `currency`, `fee`, `categoryId`, `envelopeId`, `counterpartyAccountId`, `isBusiness`, `isRecurring` (and allow editing category/envelope/currency).
    3. Create `/join` route (`web/app/join/page.tsx`) redirecting authenticated users to `/household?token=...` (and preserving token across `/login` for unauthenticated invitees!).
    4. Expose alert threshold sliders (`watchPercent`, `warningPercent`, `overBudgetPercent`), `change-password` form, and workspace currency switch in `settings/page.tsx`.
    5. Enable **true offline transaction entry** in `transactions/page.tsx`: cache accounts/categories in `localStorage`/IndexedDB so the Detailed Entry form can queue directly to IndexedDB when `navigator.onLine === false` without calling `/transactions/preview`.
  - **VERIFY:** Offline DevTools test queues a detailed expense and syncs on reconnect; Burn Radar displays red/amber badges when pacing exceeds budget; editing a transaction preserves its category/currency.

---

### Milestone 4 — Backend Modularization & SaaS Architecture Hygiene (P2)
*Goal: Break up the 4,576-line God Service into maintainable bounded services and clean up React/API anti-patterns.*

- **M4.1 — Decompose `FinanceOsService` into Bounded Context Services**
  - **Agent:** `backend-specialist` | **Skills:** `architecture`, `clean-code` | **Priority:** P2 | **Deps:** M3.1, M3.2
  - **INPUT:** `FinanceOsService.cs`, `FinanceControllers.cs`, `Program.cs`
  - **OUTPUT:** Split into focused services (`AuthService`, `AccountLedgerService`, `BudgetPlanningService`, `WealthService`, `BusinessTaxService`, `DebtService`, `ForecastInsightsService`, `HouseholdService`, `AssistantService`, `DataPortabilityService`) and clean domain-grouped controllers preserving every `/api/v1/*` route contract.
  - **VERIFY:** `dotnet build` and all backend tests pass with zero route regressions; no service file exceeds ~600 lines.

- **M4.2 — Frontend Code Hygiene & Error/Loading Resilience**
  - **Agent:** `frontend-specialist` | **Skills:** `react-best-practices`, `clean-code` | **Priority:** P2 | **Deps:** M3.3
  - **INPUT:** `web/components/ui.tsx`, `web/lib/api.ts`, `web/app/layout.tsx`
  - **OUTPUT:** Remove `require("react")` anti-pattern in `ui.tsx`; replace native `confirm()` dialogs with accessible dark-emerald modal dialogs; add consistent loading skeletons and empty states across all 15 pages; fix `layout.tsx` description ("Every unit of currency has a job").
  - **VERIFY:** `npm run build` and `npx tsc --noEmit` succeed with zero warnings.

---

### Milestone 5 — UX Polish, Comprehensive Testing & Documentation Sync (P2)
*Goal: Ensure global SaaS visual quality, full automated regression coverage, and 100% accurate docs.*

- **M5.1 — Backend Test Suite Expansion**
  - **Agent:** `test-engineer` | **Skills:** `testing-patterns` | **Priority:** P2 | **Deps:** M4.1
  - **INPUT:** `tests/FinanceOS.Domain.Tests`, `tests/FinanceOS.Api.Tests`
  - **OUTPUT:** Retire legacy Nnamdi-specific tests and add comprehensive tests covering: ISO-4217 multi-currency Net Worth & FX, IDOR security rejection, new-account opening balance, auto-created AllocationPlans, dynamic Income Sources, Holdings CRUD, Tax Reserve accuracy, Household join flow, and Password Change.
  - **VERIFY:** `dotnet test FinanceOS.sln` passes 100%.

- **M5.2 — Playwright E2E Test Suite & UX Polish Pass**
  - **Agent:** `frontend-specialist` + `qa-automation-engineer` | **Skills:** `frontend-design`, `webapp-testing` | **Priority:** P2 | **Deps:** M4.2, M5.1
  - **INPUT:** Running API (`5080`) + Web (`3000`)
  - **OUTPUT:** End-to-end Playwright flows covering Sign-Up (EUR/USD) → Onboarding → Add Account → Payday Assign → Log & Edit Expense → Import CSV → Goals/Holdings/Business/Debt → Household Invite → Export → Permanent Account Delete; fix any mobile layout, contrast, or touch-target issues discovered.
  - **VERIFY:** Playwright suite passes across desktop & mobile viewports with zero console/network errors.

- **M5.3 — Sync Documentation (`README.md` & `USER_GUIDE.md`)**
  - **Agent:** `documentation-writer` | **Skills:** `documentation-templates` | **Priority:** P2 | **Deps:** M5.2
  - **INPUT:** `README.md`, `docs/USER_GUIDE.md`
  - **OUTPUT:** Update `README.md` (multi-tenant global SaaS architecture, EF migrations, env vars) and `docs/USER_GUIDE.md` (exact delete confirmation text, real ISO currency support, dynamic income/holdings/subscriptions guides).
  - **VERIFY:** Every workflow described in `USER_GUIDE.md` matches the live UI verbatim.

---

## 6. Phase X — Final Verification Checklist

- [x] **Backend Build & Tests:** `dotnet build FinanceOS.sln` (0 warnings, 0 errors) & `dotnet test FinanceOS.sln` (15/15 Domain tests + 12/12 API tests = 27/27 passed)
- [x] **Frontend Typecheck & Production Build:** `cd web && npx tsc --noEmit && npm run build` (0 TypeScript errors, 20/20 Next.js routes compiled cleanly)
- [x] **Security Scan:** `python3 .agent/skills/vulnerability-scanner/scripts/security_scan.py src` & `web` (0 secrets, 0 dangerous code patterns, 0 npm vulnerabilities; security headers configured in both ASP.NET Core `Program.cs` and `web/next.config.ts`)
- [x] **UX & Accessibility Audit:** `ux_audit.py web` and `accessibility_checker.py web` executed; native `confirm()` dialogs replaced with accessible `ConfirmModal` dialogs across accounts, budget, debt, goals, household, and settings
- [x] **Playwright E2E Verification:** Full 10-step live EUR SaaS journey verified on `http://127.0.0.1:3000` + `http://127.0.0.1:5080` (Register EUR user → Dashboard → Add Account Day-1 `€2,500.00` confirmed balance → Budget → Record `€45.50` Expense → Add `€1,150.00` ETF Holding → Business/Tax → Debt Snowball/Avalanche → Secondary Routes → Password Change → GDPR `DELETE` Account Purge) with **0 HTTP 5xx** and **0 uncaught page/hydration errors**
- [x] **Rule Compliance:** Zero purple/violet hex codes, zero `nnamdi@local` or `PlanSeeder` or `MatchPredictor` leaks, zero hardcoded `₦` symbols outside the ISO currency symbol registry
- [x] **Completion Marker:** Appended below.

---

## ✅ PHASE X COMPLETE

- **Date:** 2026-12-22
- **Backend Build:** `dotnet build FinanceOS.sln` — **0 Warnings, 0 Errors**
- **Backend Tests:** `dotnet test FinanceOS.sln` — **27/27 Passed** (`FinanceOS.Domain.Tests`: 15/15, `FinanceOS.Api.Tests`: 12/12)
- **Frontend Build:** `cd web && npx tsc --noEmit && npm run build` — **0 Errors, 20/20 Routes Built**
- **Playwright Live E2E:** **10/10 Steps Passed** (zero HTTP 5xx, zero React hydration/page errors, zero currency leakage)
- **Security & Legacy Audit:** Zero secrets, zero dangerous code patterns, zero npm vulnerabilities, zero legacy single-owner artifacts, zero purple/violet hex colors.
