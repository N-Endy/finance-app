export type Money = {
  minor: number | null;
  major: number | null;
  currency?: string;
  currencyCode?: string;
  formatted: string;
  provenance?: string;
  provenanceLabel?: string;
  asOf?: string | null;
  needed?: string | null;
  note?: string | null;
};

export type Reconciliation = {
  accountId: string;
  accountName: string;
  currency?: string;
  openingMinor: number | null;
  inflowsMinor: number;
  outflowsMinor: number;
  feesMinor: number;
  adjustmentsMinor: number;
  expectedClosingMinor: number | null;
  actualMinor: number | null;
  differenceMinor: number | null;
  status: string;
  actualAsOf?: string | null;
  actualProvenance?: string | null;
  sentence: string;
};

export type AuthStatus = {
  needsSetup: boolean;
  authenticated: boolean;
  displayName?: string | null;
  email?: string | null;
  baseCurrency?: string;
  onboardingCompleted?: boolean;
};

export type OnboardingTemplate = {
  key: string;
  name: string;
  tagline: string;
  description: string;
  initialAccounts: string[];
  initialEnvelopes: string[];
};

export type UnassignedCash = {
  totalLiquidCash: Money;
  totalAssignedToEnvelopes: Money;
  unassignedCash: Money;
  sentence: string;
  isFullyAssigned: boolean;
};

export type Dashboard = {
  baseCurrency: string;
  netWorth: Money;
  liquidCash: Money;
  investments: Money;
  emergencyFund: Money;
  emergencySentence: string;
  housingFund: Money;
  housingSentence: string;
  monthlyIncome: Money;
  monthlySpending: Money;
  monthlySavings: Money;
  monthlyInvestment: Money;
  savingsRateSentence?: string | null;
  spendable: Money;
  spendableSentence: string;
  thisMonth: {
    income: Money;
    expenses: Money;
    savings: Money;
    investments: Money;
    familySupport: Money;
    careerBusiness: Money;
    betting: Money;
    transfers: Money;
  };
  actionRequired: string[];
  unknowns: { text: string; href: string }[];
};

export type Explain = {
  metric: string;
  sentence: string;
  formula: string;
  lines: { label: string; amount: Money; note?: string | null }[];
  result: Money;
};

export type Account = {
  id: string;
  slug: string;
  name: string;
  institution: string;
  role: string;
  currency: string;
  job: string;
  doNotPutHere: string;
  health: string;
  healthSentence: string;
  latestBalance?: Money | null;
  reconciliationStatus: string;
};

export type Category = {
  id: string;
  slug: string;
  name: string;
  envelopeId?: string | null;
  isBusiness: boolean;
  isFamily: boolean;
  isBetting: boolean;
  isTransfer: boolean;
};

export type Transaction = {
  id: string;
  date: string;
  type: string;
  accountId: string;
  accountName: string;
  counterpartyAccountId?: string | null;
  amount: Money;
  fee: Money;
  currency: string;
  categoryId?: string | null;
  category: string;
  envelopeId?: string | null;
  description: string;
  merchant?: string | null;
  notes?: string | null;
  tags?: string | null;
  isBusiness: boolean;
  isRecurring: boolean;
  isTransfer: boolean;
  isVoided: boolean;
  isBetting: boolean;
};

export type Preview = {
  proposed?: Record<string, unknown> | null;
  summary: string;
  questions: string[];
  balanceImpacts: string[];
  budgetImpacts: string[];
  canCommit: boolean;
};

export type Goal = {
  id: string;
  slug: string;
  name: string;
  kind: string;
  target: Money;
  current: Money;
  progressSentence: string;
  monthly: Money;
  isAspiration: boolean;
  deadline?: string | null;
  requiredMonthly?: Money | null;
  projectedCompletion?: string | null;
  fundingAccountId?: string | null;
};

export type Envelope = {
  id: string;
  slug: string;
  name: string;
  class: string;
  purpose: string;
  useRule: string;
};

export type BudgetItem = {
  category: string;
  budget: Money;
  actual: Money;
  remaining: Money;
  percentUsed: string;
  status: string;
  sentence: string;
  envelopeId?: string | null;
};

export type IncomeSource = {
  id: string;
  slug: string;
  name: string;
  expectedAmount: Money;
  expectedDayOfMonth: number;
  reliability: string;
  destinationAccountId?: string | null;
  rule: string;
  isActive: boolean;
};

export type AllocationLine = {
  id: string;
  sortOrder: number;
  name: string;
  kind: string;
  amount?: Money | null;
  percent?: number | null;
  envelopeId?: string | null;
  destinationAccountId?: string | null;
  goalId?: string | null;
  actualChargeKey?: string | null;
  rule: string;
};

export type AllocationPlan = {
  id: string;
  incomeSourceId?: string | null;
  name: string;
  isActive: boolean;
  lines: AllocationLine[];
};

export type Holding = {
  id: string;
  slug: string;
  name: string;
  currency: string;
  amount: Money;
  liquidity: string;
  purpose: string;
  statusNote: string;
  isExpectedReceivable: boolean;
  accountId?: string | null;
  unitsHeld?: number | null;
  costBasisMajor?: number | null;
  currentUnitPrice?: number | null;
  symbol?: string | null;
  assetClass?: string | null;
  unrealizedPnLMajor?: number | null;
};

export type ExchangeRate = {
  from: string;
  to: string;
  rate: number;
  asOf: string;
  source: string;
};

export type MoneyMapNode = {
  id: string;
  label: string;
  kind: string;
  amount?: Money | null;
  purpose: string;
  whenToUse: string;
  ifSpent: string;
  children: string[];
};

export type ActionItem = { id: string; forDate: string; title: string; detail: string; state: string };
export type AlertItem = { priority: string; message: string };
export type CalendarItem = { date: string; title: string; kind: string; amount?: Money | null };

export type Subscription = {
  id: string;
  name: string;
  amount: Money;
  frequency: string;
  paymentAccountId: string;
  nextBillingDate: string;
  category: string;
  isBusiness: boolean;
  isActive: boolean;
};

export type RecurringItem = {
  id: string;
  name: string;
  dayOfMonth: number;
  amount?: Money | null;
  kind: string;
  accountId?: string | null;
  envelopeId?: string | null;
  isActive: boolean;
};

export type Report = {
  name: string;
  period: string;
  summary: string;
  lines: { label: string; amount: Money; note?: string | null }[];
};

export type Business = {
  id?: string;
  slug?: string;
  name: string;
  description?: string | null;
  currency: string;
  revenue: Money;
  expenses: Money;
  net: Money;
  reinvestPercent: number;
  personalPercent: number;
  isActive?: boolean;
  lines: { category: string; amount: Money }[];
};

export type Liability = {
  id: string;
  slug: string;
  name: string;
  lender: string;
  currency: string;
  principal: Money;
  balance: Money;
  interestRatePercent: number;
  monthlyPayment: Money;
  dueDate?: string | null;
  provenance: string;
  notes?: string | null;
  isActive: boolean;
};

export type CounterpartyLoan = {
  id: string;
  borrowerName: string;
  currency: string;
  amount: Money;
  balanceRemaining: Money;
  lentDate: string;
  expectedRepaymentDate?: string | null;
  status: string;
  notes?: string | null;
  isActive: boolean;
};

export type Assistant = {
  question: string;
  answer: string;
  evidence: { label: string; amount: Money; note?: string | null }[];
  usedEstimate: boolean;
  missingFacts: string[];
};

export type Settings = {
  displayName: string;
  baseCurrency: string;
  monthlyAllowance?: Money | null;
  watchPercent: number;
  warningPercent: number;
  overBudgetPercent: number;
  businessReinvestPercent: number;
  businessPersonalPercent: number;
  taxReservePercent: number;
  taxSchedule: string;
  nextTaxDeadline?: string | null;
  familyLines: { id: string; name: string; recurringAmount?: Money | null; purpose: string; isRecurring: boolean }[];
};

export type Rule = { id: string; code: string; title: string; action: string; control: string; isActive: boolean };
export type Violation = { id: string; rule: string; message: string; date: string; isOpen: boolean };
export type Pension = { balance: Money; employee?: Money | null; employer?: Money | null; sentence: string };
export type Retirement = { sentence: string; scenarios: { name: string; sentence: string; futureValue?: Money | null }[] };
export type FamilyRow = { id: string; recipient: string; date: string; amount: Money; kind: string; purpose: string };
export type IncomePreview = {
  planName: string;
  lines: { label: string; amount: Money; note?: string | null }[];
  remainder?: Money | null;
  sentence: string;
  canConfirm: boolean;
};

export type SpendingVelocity = {
  allowedBurnPerDayRemaining: Money;
  actualDailySpendVelocity: Money;
  pacingRatio: number;
  pacingStatus: "Exhausted" | "UnderBudget" | "OnTrack" | "BurningFast";
  daysRemainingInMonth: number;
  daysElapsedInMonth: number;
  projectedMonthEndSpend: Money;
  monthToDateSpend: Money;
  spendablePool: Money;
  pacingSentence: string;
};

export type ParsedTransactionDraft = {
  tempIndex: number;
  date: string;
  description: string;
  amount: number;
  currency: string;
  type: "Expense" | "Income" | "Transfer";
  accountId: string | null;
  accountName: string | null;
  counterpartyAccountId: string | null;
  counterpartyAccountName: string | null;
  categoryId: string | null;
  categoryName: string | null;
  isTransfer: boolean;
  isDuplicate: boolean;
  duplicateReason: string | null;
  needsReview: boolean;
  rawNarration: string;
};

export type StatementParseResult = {
  detectedBank: string;
  totalParsed: number;
  duplicatesCount: number;
  transfersCount: number;
  items: ParsedTransactionDraft[];
};

export type FixedAsset = {
  id: string;
  name: string;
  category: string;
  currency: string;
  purchasePrice: Money;
  currentValuation: Money;
  purchaseDate: string;
  usefulLifeMonths: number;
  salvageValue: Money;
  notes?: string | null;
  includeInNetWorth: boolean;
  isActive: boolean;
};

export type EnvelopeRebalance = {
  fromEnvelopeId: string;
  toEnvelopeId: string;
  amount: number;
  notes?: string | null;
};

export type AiEnvelopeRecommendation = {
  envelopeId: string;
  envelopeName: string;
  envelopeClass: string;
  recommendedAmount: number;
  rationale: string;
};

export type AiPaydayAllocationPlan = {
  unassignedCashToAllocate: number;
  currency: string;
  recommendations: AiEnvelopeRecommendation[];
  totalRecommended: number;
  summaryRationale: string;
};

export type NaturalLanguageParseResult = {
  success: boolean;
  proposedTransaction?: {
    date: string;
    type: "Expense" | "Income" | "Transfer";
    amount: number;
    currency: string;
    accountId: string;
    counterpartyAccountId?: string | null;
    envelopeId?: string | null;
    categoryId?: string | null;
    merchant?: string | null;
    description: string;
    isBusiness: boolean;
    notes?: string | null;
  } | null;
  accountName: string;
  envelopeName?: string | null;
  categoryName?: string | null;
  summary: string;
  clarifications: string[];
};

export type EnvelopeBurnRadarItem = {
  envelopeId: string;
  envelopeName: string;
  envelopeClass: string;
  budgetedAmount: Money;
  spentSoFar: Money;
  remainingAmount: Money;
  dailyBurnRate: number;
  daysRemainingInCycle: number;
  projectedDaysToDepletion: number | null;
  status: "OnTrack" | "Caution" | "Critical";
  message: string;
};

export type BurnVelocityRadar = {
  daysElapsedInMonth: number;
  totalDaysInMonth: number;
  items: EnvelopeBurnRadarItem[];
  overallAssessment: string;
};

export type HouseholdMember = {
  userId: string;
  displayName: string;
  email: string;
  role: "Owner" | "Partner" | "Member";
  joinedAtUtc: string;
};

export type HouseholdWorkspace = {
  id: string;
  name: string;
  baseCurrency: string;
  myRole: "Owner" | "Partner" | "Member";
  members: HouseholdMember[];
  activeInviteToken?: string | null;
};

export type HouseholdInviteResult = {
  token: string;
  inviteLink: string;
  expiresAtUtc: string;
};

export type DayForecastPoint = {
  dayOffset: number;
  date: string;
  projectedCash: Money;
  inflowsSoFar: Money;
  outflowsSoFar: Money;
};

export type ForecastCommitmentItem = {
  date: string;
  description: string;
  type: "Income" | "Bill" | "Debt" | "Subscription";
  amount: Money;
  category?: string | null;
};

export type CashFlowForecast = {
  currentLiquidCash: Money;
  monthlyBurnRate: Money;
  runwayDays: number | null;
  runwayMonths: number | null;
  runwayStatus: "Infinite" | "Healthy" | "Caution" | "Critical";
  forecast30Days: DayForecastPoint;
  forecast60Days: DayForecastPoint;
  forecast90Days: DayForecastPoint;
  lowestProjectedDip: Money;
  lowestProjectedDipDate: string;
  dailyTimeline: DayForecastPoint[];
  upcomingCommitments: ForecastCommitmentItem[];
  strategicInsights: string[];
};

export type DebtPayoffStep = {
  liabilityId: string;
  liabilityName: string;
  lender: string;
  startingBalance: Money;
  interestRatePercent: number;
  monthEliminated: number;
  payoffDate: string;
  totalInterestPaid: Money;
};

export type DebtStrategyResult = {
  strategyName: "Snowball" | "Avalanche" | "None";
  totalMonthsToDebtFree: number;
  debtFreeDate: string;
  totalInterestPaid: Money;
  monthlyCommitment: Money;
  payoffSteps: DebtPayoffStep[];
};

export type DebtPayoffSimulation = {
  totalDebtBalance: Money;
  baselineMonthlyPayment: Money;
  extraMonthlyPayment: Money;
  totalMonthlyPayment: Money;
  snowball: DebtStrategyResult;
  avalanche: DebtStrategyResult;
  interestSavedWithAvalanche: Money;
  monthsDifference: number;
  strategicRecommendation: string;
};

export type TaxReserveStatus = {
  grossBusinessRevenueYtd: Money;
  targetReservePercent: number;
  taxSchedule: string;
  targetTaxReserveRequired: Money;
  currentTaxVaultBalance: Money;
  reserveShortfallOrSurplus: Money;
  isAdequatelyFunded: boolean;
  nextEstimatedTaxDeadline: string;
  daysUntilDeadline: number;
  actionableGuidance: string;
};
