import type {
  Account, ActionItem, AlertItem, AllocationLine, AllocationPlan, Assistant, AuthStatus, BudgetItem,
  Business, CalendarItem, Category, CounterpartyLoan, Dashboard, Envelope, Explain, ExchangeRate,
  FamilyRow, FixedAsset, Goal, Holding, IncomePreview, IncomeSource, Liability, MoneyMapNode,
  OnboardingTemplate, Pension, Preview, Reconciliation, RecurringItem, Report, Retirement, Rule,
  Settings, SpendingVelocity, StatementParseResult, Subscription, Transaction, UnassignedCash,
  Violation, AiPaydayAllocationPlan, NaturalLanguageParseResult, BurnVelocityRadar, HouseholdWorkspace,
  HouseholdInviteResult, CashFlowForecast, DebtPayoffSimulation, TaxReserveStatus
} from "@/lib/types";

const API = process.env.NEXT_PUBLIC_API_URL ?? "";

async function request<T = never>(path: string, init?: RequestInit): Promise<T> {
  const hasBody = init?.body != null && init.body !== "";
  let response: Response;
  try {
    response = await fetch(`${API}${path}`, {
      ...init,
      credentials: "include",
      headers: {
        ...(hasBody ? { "Content-Type": "application/json" } : {}),
        ...(init?.headers ?? {})
      }
    });
  } catch {
    throw new Error("The ledger is unreachable. Figures stay UNKNOWN until the API is back.");
  }
  if (response.status === 401) {
    if (typeof window !== "undefined" && !window.location.pathname.startsWith("/login") && !window.location.pathname.startsWith("/join")) {
      window.location.href = "/login";
    }
    throw new Error("Sign in required.");
  }
  if (!response.ok) {
    const body = await response.json().catch(() => ({ error: response.statusText }));
    throw new Error(body.error ?? "Request failed.");
  }
  if (response.status === 204) return undefined as T;
  const text = await response.text();
  if (!text.trim()) return undefined as T;
  return JSON.parse(text) as T;
}

export const api = {
  // Auth & Lifecycle
  me: () => request<AuthStatus>("/api/v1/auth/me"),
  setup: (body: object) => request<AuthStatus>("/api/v1/auth/setup", { method: "POST", body: JSON.stringify(body) }),
  register: (body: object) => request<AuthStatus>("/api/v1/auth/register", { method: "POST", body: JSON.stringify(body) }),
  login: (body: object) => request<AuthStatus>("/api/v1/auth/login", { method: "POST", body: JSON.stringify(body) }),
  changePassword: (body: { currentPassword: string; newPassword: string }) =>
    request<{ ok: boolean; message: string }>("/api/v1/auth/change-password", { method: "POST", body: JSON.stringify(body) }),
  logout: () => request("/api/v1/auth/logout", { method: "POST" }),
  onboardingTemplates: () => request<OnboardingTemplate[]>("/api/v1/onboarding/templates"),
  applyOnboarding: (body: object) => request<AuthStatus>("/api/v1/onboarding/apply", { method: "POST", body: JSON.stringify(body) }),

  // Dashboard & Insights
  dashboard: () => request<Dashboard>("/api/v1/dashboard"),
  explain: (metric: string) => request<Explain>(`/api/v1/explain/${metric}`),
  moneyMap: () => request<MoneyMapNode[]>("/api/v1/money-map"),
  spendingVelocity: () => request<SpendingVelocity>("/api/v1/spending-velocity"),
  velocityRadar: () => request<BurnVelocityRadar>("/api/v1/budget/velocity-radar"),
  cashFlowForecast: () => request<CashFlowForecast>("/api/v1/forecast/cash-flow"),
  actions: () => request<ActionItem[]>("/api/v1/actions"),
  resolveAction: (id: string, verb: "complete" | "skip" | "snooze") => request(`/api/v1/actions/${id}/${verb}`, { method: "POST" }),
  alerts: () => request<AlertItem[]>("/api/v1/alerts"),
  report: (name: string, from: string, to: string) => request<Report>(`/api/v1/reports/${name}?from=${from}&to=${to}`),

  // Accounts, Categories & Transactions
  accounts: () => request<Account[]>("/api/v1/accounts"),
  createAccount: (body: object) => request<Account>("/api/v1/accounts", { method: "POST", body: JSON.stringify(body) }),
  updateAccount: (id: string, body: object) => request<Account>(`/api/v1/accounts/${id}`, { method: "PUT", body: JSON.stringify(body) }),
  deleteAccountById: (id: string) => request(`/api/v1/accounts/${id}`, { method: "DELETE" }),
  reconciliation: (id: string) => request<Reconciliation>(`/api/v1/accounts/${id}/reconciliation`),
  snapshot: (id: string, body: object) => request(`/api/v1/accounts/${id}/snapshots`, { method: "POST", body: JSON.stringify(body) }),
  assign: (id: string, body: object) => request(`/api/v1/accounts/${id}/assignments`, { method: "POST", body: JSON.stringify(body) }),
  categories: () => request<Category[]>("/api/v1/categories"),
  transactions: (query = "") => request<Transaction[]>(`/api/v1/transactions${query}`),
  preview: (body: object) => request<Preview>("/api/v1/transactions/preview", { method: "POST", body: JSON.stringify(body) }),
  createTx: (body: object) => request<Transaction>("/api/v1/transactions", { method: "POST", body: JSON.stringify(body) }),
  updateTx: (id: string, body: object) => request<Transaction>(`/api/v1/transactions/${id}`, { method: "PUT", body: JSON.stringify(body) }),
  voidTx: (id: string) => request(`/api/v1/transactions/${id}/void`, { method: "POST" }),
  parseStatement: (body: { content: string; bankFormat?: string; defaultAccountId?: string }) =>
    request<StatementParseResult>("/api/v1/statements/parse", { method: "POST", body: JSON.stringify(body) }),
  commitStatement: (transactions: object[]) =>
    request<{ committed: number }>("/api/v1/statements/commit", { method: "POST", body: JSON.stringify({ transactions }) }),
  importCsv: (csv: string) => request<{ imported: number }>("/api/v1/imports/csv", { method: "POST", body: JSON.stringify({ csv }) }),

  // Envelopes, Budgeting, Dynamic Income & Plans
  envelopes: () => request<Envelope[]>("/api/v1/envelopes"),
  createEnvelope: (body: object) => request<Envelope>("/api/v1/envelopes", { method: "POST", body: JSON.stringify(body) }),
  updateEnvelope: (id: string, body: object) => request<Envelope>(`/api/v1/envelopes/${id}`, { method: "PUT", body: JSON.stringify(body) }),
  deleteEnvelope: (id: string) => request(`/api/v1/envelopes/${id}`, { method: "DELETE" }),
  budget: () => request<BudgetItem[]>("/api/v1/budget"),
  updateBudget: (category: string, body: object) => request(`/api/v1/budget/${encodeURIComponent(category)}`, { method: "PUT", body: JSON.stringify(body) }),
  unassignedCash: () => request<UnassignedCash>("/api/v1/budget/unassigned"),
  batchAssign: (assignments: object[]) => request("/api/v1/budget/assign-batch", { method: "POST", body: JSON.stringify({ assignments }) }),
  rebalanceBudget: (body: object) => request("/api/v1/budget/rebalance", { method: "POST", body: JSON.stringify(body) }),
  incomeSources: () => request<IncomeSource[]>("/api/v1/income-sources"),
  createIncomeSource: (body: object) => request<IncomeSource>("/api/v1/income-sources", { method: "POST", body: JSON.stringify(body) }),
  updateIncomeSource: (id: string, body: object) => request<IncomeSource>(`/api/v1/income-sources/${id}`, { method: "PUT", body: JSON.stringify(body) }),
  deleteIncomeSource: (id: string) => request(`/api/v1/income-sources/${id}`, { method: "DELETE" }),
  allocationPlans: () => request<AllocationPlan[]>("/api/v1/allocation-plans"),
  createAllocationPlan: (body: object) => request<AllocationPlan>("/api/v1/allocation-plans", { method: "POST", body: JSON.stringify(body) }),
  updateAllocationPlan: (id: string, body: object) => request<AllocationPlan>(`/api/v1/allocation-plans/${id}`, { method: "PUT", body: JSON.stringify(body) }),
  plan: (source: string) => request<AllocationLine[]>(`/api/v1/allocation-plans/${source}`),
  incomePreview: (source: string, date: string) => request<IncomePreview>(`/api/v1/income-receipts/${source}/preview`, { method: "POST", body: JSON.stringify({ date }) }),
  incomeConfirm: (source: string, date: string) => request(`/api/v1/income-receipts/${source}/confirm`, { method: "POST", body: JSON.stringify({ date }) }),
  actualCharge: (body: object) => request("/api/v1/actual-charges", { method: "POST", body: JSON.stringify(body) }),

  // Subscriptions, Recurring, Family, Calendar, Rules
  subscriptions: () => request<Subscription[]>("/api/v1/subscriptions"),
  createSubscription: (body: object) => request<Subscription>("/api/v1/subscriptions", { method: "POST", body: JSON.stringify(body) }),
  updateSubscription: (id: string, body: object) => request<Subscription>(`/api/v1/subscriptions/${id}`, { method: "PUT", body: JSON.stringify(body) }),
  deleteSubscription: (id: string) => request(`/api/v1/subscriptions/${id}`, { method: "DELETE" }),
  recurring: () => request<RecurringItem[]>("/api/v1/recurring"),
  createRecurring: (body: object) => request<RecurringItem>("/api/v1/recurring", { method: "POST", body: JSON.stringify(body) }),
  deleteRecurring: (id: string) => request(`/api/v1/recurring/${id}`, { method: "DELETE" }),
  family: () => request<FamilyRow[]>("/api/v1/family-support"),
  createFamilyRecipient: (body: object) => request("/api/v1/family-recipients", { method: "POST", body: JSON.stringify(body) }),
  updateFamily: (id: string, body: object) => request(`/api/v1/family-support/${id}`, { method: "PUT", body: JSON.stringify(body) }),
  deleteFamilyRecipient: (id: string) => request(`/api/v1/family-recipients/${id}`, { method: "DELETE" }),
  calendar: (year: number, month: number) => request<CalendarItem[]>(`/api/v1/calendar?year=${year}&month=${month}`),
  rules: () => request<Rule[]>("/api/v1/rules"),
  violations: () => request<Violation[]>("/api/v1/violations"),

  // Wealth: Goals, Holdings, Fixed Assets, FX, Pension & Retirement
  goals: () => request<Goal[]>("/api/v1/goals"),
  createGoal: (body: object) => request<Goal>("/api/v1/goals", { method: "POST", body: JSON.stringify(body) }),
  updateGoal: (id: string, body: object) => request(`/api/v1/goals/${id}`, { method: "PUT", body: JSON.stringify(body) }),
  deleteGoal: (id: string) => request(`/api/v1/goals/${id}`, { method: "DELETE" }),
  holdings: () => request<Holding[]>("/api/v1/holdings"),
  createHolding: (body: object) => request<Holding>("/api/v1/holdings", { method: "POST", body: JSON.stringify(body) }),
  updateHolding: (id: string, body: object) => request(`/api/v1/holdings/${id}`, { method: "POST", body: JSON.stringify(body) }),
  updateHoldingValuation: (slugOrId: string, body: object) => request<Holding>(`/api/v1/holdings/${encodeURIComponent(slugOrId)}/valuation`, { method: "PUT", body: JSON.stringify(body) }),
  deleteHolding: (id: string) => request(`/api/v1/holdings/${id}`, { method: "DELETE" }),
  fixedAssets: () => request<FixedAsset[]>("/api/v1/fixed-assets"),
  createFixedAsset: (body: object) => request<FixedAsset>("/api/v1/fixed-assets", { method: "POST", body: JSON.stringify(body) }),
  updateFixedAsset: (id: string, body: object) => request(`/api/v1/fixed-assets/${id}`, { method: "PUT", body: JSON.stringify(body) }),
  deleteFixedAsset: (id: string) => request(`/api/v1/fixed-assets/${id}`, { method: "DELETE" }),
  rates: () => request<ExchangeRate[]>("/api/v1/exchange-rates"),
  addRate: (body: object) => request("/api/v1/exchange-rates", { method: "POST", body: JSON.stringify(body) }),
  syncRates: (body?: { baseCurrency?: string; targetCurrencies?: string[] }) =>
    request<ExchangeRate[]>("/api/v1/exchange-rates/sync", { method: "POST", body: JSON.stringify(body ?? {}) }),
  pension: () => request<Pension>("/api/v1/pension"),
  updatePension: (body: object) => request("/api/v1/pension", { method: "PUT", body: JSON.stringify(body) }),
  retirement: () => request<Retirement>("/api/v1/retirement"),
  updateRetirement: (body: object) => request("/api/v1/retirement", { method: "PUT", body: JSON.stringify(body) }),

  // Business & Tax
  businesses: () => request<Business[]>("/api/v1/businesses"),
  business: (slug: string) => request<Business>(`/api/v1/businesses/${encodeURIComponent(slug)}`),
  createBusiness: (body: object) => request<Business>("/api/v1/businesses", { method: "POST", body: JSON.stringify(body) }),
  deleteBusiness: (slug: string) => request(`/api/v1/businesses/${encodeURIComponent(slug)}`, { method: "DELETE" }),
  splitBusiness: (slug: string, body: object) => request(`/api/v1/businesses/${encodeURIComponent(slug)}/split`, { method: "PUT", body: JSON.stringify(body) }),
  logBusinessTx: (slug: string, body: object) => request<Business>(`/api/v1/businesses/${encodeURIComponent(slug)}/transactions`, { method: "POST", body: JSON.stringify(body) }),
  updateBusinessBaselineLine: (slug: string, body: object) => request<Business>(`/api/v1/businesses/${encodeURIComponent(slug)}/baseline-line`, { method: "PUT", body: JSON.stringify(body) }),
  updateBusinessBaseline: (slug: string, body: object) => request<Business>(`/api/v1/businesses/${encodeURIComponent(slug)}/baseline`, { method: "PUT", body: JSON.stringify(body) }),
  taxReserveStatus: () => request<TaxReserveStatus>("/api/v1/business/tax-reserve"),
  updateTaxSettings: (body: { targetReservePercent: number; taxSchedule: string; nextTaxDeadline?: string | null }) =>
    request<TaxReserveStatus>("/api/v1/business/tax-reserve", { method: "PUT", body: JSON.stringify(body) }),

  // Debt & Receivables
  liabilities: () => request<Liability[]>("/api/v1/liabilities"),
  createLiability: (body: object) => request<Liability>("/api/v1/liabilities", { method: "POST", body: JSON.stringify(body) }),
  updateLiability: (id: string, body: object) => request(`/api/v1/liabilities/${id}`, { method: "PUT", body: JSON.stringify(body) }),
  deleteLiability: (id: string) => request(`/api/v1/liabilities/${id}`, { method: "DELETE" }),
  counterpartyLoans: () => request<CounterpartyLoan[]>("/api/v1/counterparty-loans"),
  createCounterpartyLoan: (body: object) => request<CounterpartyLoan>("/api/v1/counterparty-loans", { method: "POST", body: JSON.stringify(body) }),
  updateCounterpartyLoan: (id: string, body: object) => request(`/api/v1/counterparty-loans/${id}`, { method: "PUT", body: JSON.stringify(body) }),
  simulateDebtPayoff: (extraMonthly = 0) =>
    request<DebtPayoffSimulation>(`/api/v1/debt/payoff-simulation?extraMonthly=${extraMonthly}`),

  // AI Co-Pilot
  ask: (message: string) => request<Assistant>("/api/v1/assistant", { method: "POST", body: JSON.stringify({ message }) }),
  aiRecommendAllocations: () => request<AiPaydayAllocationPlan>("/api/v1/budget/ai-recommendation"),
  aiParseTx: (input: string, referenceDate?: string) =>
    request<NaturalLanguageParseResult>("/api/v1/transactions/ai-parse", { method: "POST", body: JSON.stringify({ input, referenceDate }) }),

  // Household Collaboration
  householdWorkspace: () => request<HouseholdWorkspace>("/api/v1/household"),
  inviteHouseholdMember: (role = "Partner") =>
    request<HouseholdInviteResult>("/api/v1/household/invite", { method: "POST", body: JSON.stringify({ role }) }),
  joinHousehold: (token: string) =>
    request<{ success: boolean; message: string }>("/api/v1/household/join", { method: "POST", body: JSON.stringify({ token }) }),
  removeHouseholdMember: (userId: string) =>
    request<{ success: boolean }>(`/api/v1/household/members/${userId}`, { method: "DELETE" }),

  // Settings & Data Portability
  settings: () => request<Settings>("/api/v1/settings"),
  updateSettings: (body: object) => request("/api/v1/settings", { method: "PUT", body: JSON.stringify(body) }),
  deleteAccount: () => request("/api/v1/data/account", { method: "DELETE" }),
  resetWorkspace: () => request<{ ok: boolean; message: string }>("/api/v1/data/reset-workspace", { method: "POST" }),
  deleteAll: () => request("/api/v1/data", { method: "DELETE" }),
  exportDataUrl: () => `${API}/api/v1/data/export`,
  exportUrl: (format: string) => `${API}/api/v1/exports/${format}`
};
