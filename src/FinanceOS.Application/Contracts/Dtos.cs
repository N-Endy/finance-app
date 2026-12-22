using FinanceOS.Domain;

namespace FinanceOS.Application.Contracts;

public sealed record MoneyDto(
    long? Minor,
    decimal? Major,
    string CurrencyCode,
    string Formatted,
    string ProvenanceLabel,
    DateOnly? AsOf,
    string? Needed,
    string? Note = null)
{
    public string Currency => CurrencyCode;
    public string Provenance => ProvenanceLabel;

    public static MoneyDto Of(long minor, Domain.CurrencyCode ccy, Domain.Provenance source, DateOnly? asOf = null, string? needed = null, string? note = null) =>
        new(minor, minor / 100m, ccy.Value,
            Domain.Money.FromMajor(minor / 100m, ccy).Format(),
            Snake(source), asOf, needed, note);

    public static MoneyDto Unknown(string needed, Domain.CurrencyCode? ccy = null)
    {
        var code = ccy ?? Domain.CurrencyCode.Usd;
        return new(null, null, code.Value, "UNKNOWN", "unknown", null, needed, null);
    }

    public static MoneyDto Estimate(long minor, Domain.CurrencyCode ccy, string note, DateOnly? asOf = null) =>
        new(minor, minor / 100m, ccy.Value,
            "ESTIMATE " + Domain.Money.FromMajor(minor / 100m, ccy).Format(),
            "estimate", asOf, note, null);

    private static string Snake(Domain.Provenance source) => source switch
    {
        Domain.Provenance.LastKnown => "last_known",
        _ => source.ToString().ToLowerInvariant()
    };
}

// Auth & Account Lifecycle
public sealed record AuthStatusDto(
    bool NeedsSetup,
    bool Authenticated,
    string? DisplayName,
    string? Email = null,
    string? BaseCurrency = "USD",
    bool OnboardingCompleted = false);

public sealed record SetupRequest(string DisplayName, string Email, string Password, string? BaseCurrency = "USD", string? Archetype = null);
public sealed record RegisterRequest(string DisplayName, string Email, string Password, string? BaseCurrency = "USD", string? Archetype = null);
public sealed record LoginRequest(string Email, string Password);
public sealed record ChangePasswordRequest(string CurrentPassword, string NewPassword);

// Onboarding
public sealed record OnboardingTemplateDto(
    string Key,
    string Name,
    string Tagline,
    string Description,
    IReadOnlyList<string> InitialAccounts,
    IReadOnlyList<string> InitialEnvelopes);

public sealed record ApplyOnboardingRequest(
    string TemplateKey,
    string BaseCurrency,
    decimal InitialBalance = 0,
    string? PrimaryAccountName = null);

// Zero-Based Payday Assignment & AI Co-Pilot
public sealed record BatchEnvelopeAssignItem(
    Guid EnvelopeId,
    decimal Amount,
    Guid AccountId,
    DateOnly AsOf,
    string? Notes = null);

public sealed record BatchEnvelopeAssignRequest(
    IReadOnlyList<BatchEnvelopeAssignItem> Assignments);

public sealed record UnassignedCashDto(
    MoneyDto TotalLiquidCash,
    MoneyDto TotalAssignedToEnvelopes,
    MoneyDto UnassignedCash,
    string Sentence,
    bool IsFullyAssigned);

public sealed record AiEnvelopeRecommendation(
    Guid EnvelopeId,
    string EnvelopeName,
    string EnvelopeClass,
    decimal RecommendedAmount,
    string Rationale);

public sealed record AiPaydayAllocationPlanDto(
    decimal UnassignedCashToAllocate,
    string Currency,
    IReadOnlyList<AiEnvelopeRecommendation> Recommendations,
    decimal TotalRecommended,
    string SummaryRationale);

public sealed record NaturalLanguageParseRequest(
    string Input,
    DateOnly? ReferenceDate = null);

public sealed record NaturalLanguageParseResultDto(
    bool Success,
    TransactionWriteRequest? ProposedTransaction,
    string AccountName,
    string? EnvelopeName,
    string? CategoryName,
    string Summary,
    IReadOnlyList<string> Clarifications);

public sealed record EnvelopeBurnRadarItem(
    Guid EnvelopeId,
    string EnvelopeName,
    string EnvelopeClass,
    MoneyDto BudgetedAmount,
    MoneyDto SpentSoFar,
    MoneyDto RemainingAmount,
    decimal DailyBurnRate,
    int DaysRemainingInCycle,
    int? ProjectedDaysToDepletion,
    string Status,
    string Message);

public sealed record BurnVelocityRadarDto(
    int DaysElapsedInMonth,
    int TotalDaysInMonth,
    IReadOnlyList<EnvelopeBurnRadarItem> Items,
    string OverallAssessment);

// Household Collaboration
public sealed record HouseholdMemberDto(
    Guid UserId,
    string DisplayName,
    string Email,
    string Role,
    DateTime JoinedAtUtc);

public sealed record HouseholdWorkspaceDto(
    Guid Id,
    string Name,
    string BaseCurrency,
    string MyRole,
    IReadOnlyList<HouseholdMemberDto> Members,
    string? ActiveInviteToken);

public sealed record HouseholdInviteRequest(string? Role = "Partner");

public sealed record HouseholdInviteResultDto(
    string Token,
    string InviteLink,
    DateTime ExpiresAtUtc);

public sealed record HouseholdJoinRequest(string Token);

public sealed record HouseholdJoinResultDto(
    bool Success,
    string Message);

// 30/60/90-Day Cash Flow Forecasting & Runway Radar
public sealed record DayForecastPoint(
    int DayOffset,
    DateOnly Date,
    MoneyDto ProjectedCash,
    MoneyDto InflowsSoFar,
    MoneyDto OutflowsSoFar);

public sealed record ForecastCommitmentItem(
    DateOnly Date,
    string Description,
    string Type,
    MoneyDto Amount,
    string? Category);

public sealed record CashFlowForecastDto(
    MoneyDto CurrentLiquidCash,
    MoneyDto MonthlyBurnRate,
    int? RunwayDays,
    decimal? RunwayMonths,
    string RunwayStatus,
    DayForecastPoint Forecast30Days,
    DayForecastPoint Forecast60Days,
    DayForecastPoint Forecast90Days,
    MoneyDto LowestProjectedDip,
    DateOnly LowestProjectedDipDate,
    IReadOnlyList<DayForecastPoint> DailyTimeline,
    IReadOnlyList<ForecastCommitmentItem> UpcomingCommitments,
    IReadOnlyList<string> StrategicInsights);

// Debt Payoff Engine & Tax Reserve Vault
public sealed record DebtPayoffStepDto(
    Guid LiabilityId,
    string LiabilityName,
    string Lender,
    MoneyDto StartingBalance,
    decimal InterestRatePercent,
    int MonthEliminated,
    DateOnly PayoffDate,
    MoneyDto TotalInterestPaid);

public sealed record DebtStrategyResultDto(
    string StrategyName,
    int TotalMonthsToDebtFree,
    DateOnly DebtFreeDate,
    MoneyDto TotalInterestPaid,
    MoneyDto MonthlyCommitment,
    IReadOnlyList<DebtPayoffStepDto> PayoffSteps);

public sealed record DebtPayoffSimulationDto(
    MoneyDto TotalDebtBalance,
    MoneyDto BaselineMonthlyPayment,
    MoneyDto ExtraMonthlyPayment,
    MoneyDto TotalMonthlyPayment,
    DebtStrategyResultDto Snowball,
    DebtStrategyResultDto Avalanche,
    MoneyDto InterestSavedWithAvalanche,
    int MonthsDifference,
    string StrategicRecommendation);

public sealed record TaxReserveStatusDto(
    MoneyDto GrossBusinessRevenueYtd,
    decimal TargetReservePercent,
    string TaxSchedule,
    MoneyDto TargetTaxReserveRequired,
    MoneyDto CurrentTaxVaultBalance,
    MoneyDto ReserveShortfallOrSurplus,
    bool IsAdequatelyFunded,
    DateOnly NextEstimatedTaxDeadline,
    int DaysUntilDeadline,
    string ActionableGuidance);

public sealed record UpdateTaxSettingsRequest(
    decimal TargetReservePercent,
    string TaxSchedule,
    DateOnly? NextTaxDeadline = null);

// Accounts, Envelopes, Categories & Transactions
public sealed record AccountDto(
    Guid Id,
    string Slug,
    string Name,
    string Institution,
    string Role,
    string Currency,
    string Job,
    string DoNotPutHere,
    string Health,
    string HealthSentence,
    MoneyDto? LatestBalance,
    string ReconciliationStatus);

public sealed record SnapshotRequest(decimal Amount, string Currency, DateOnly AsOf, string Provenance, string? Notes, string? Source = null);
public sealed record AssignmentRequest(Guid EnvelopeId, decimal Amount, DateOnly AsOf, string? Notes);

public sealed record CreateAccountRequest(
    string Name,
    string? Institution,
    string Role,
    string? Currency = null,
    decimal? InitialBalance = null,
    string? Job = null,
    string? DoNotPutHere = null);

public sealed record UpdateAccountRequest(
    string Name,
    string? Institution,
    string Role,
    string? Job = null,
    string? DoNotPutHere = null,
    bool IsActive = true);

public sealed record CategoryDto(
    Guid Id,
    string Slug,
    string Name,
    Guid? EnvelopeId,
    bool IsBusiness,
    bool IsFamily,
    bool IsBetting,
    bool IsTransfer);

public sealed record CreateEnvelopeRequest(
    string Name,
    string Class,
    decimal? PlannedAmount = null,
    string? Purpose = null,
    string? UseRule = null,
    bool IsEssential = false);

public sealed record UpdateEnvelopeRequest(
    string Name,
    string Class,
    decimal? PlannedAmount = null,
    string? Purpose = null,
    string? UseRule = null,
    bool IsEssential = false,
    bool IsActive = true);

public sealed record TransactionDto(
    Guid Id,
    DateOnly Date,
    string Type,
    Guid AccountId,
    string AccountName,
    Guid? CounterpartyAccountId,
    MoneyDto Amount,
    MoneyDto Fee,
    string Currency,
    Guid? CategoryId,
    string Category,
    Guid? EnvelopeId,
    string Description,
    string? Merchant,
    string? Notes,
    string? Tags,
    bool IsBusiness,
    bool IsRecurring,
    bool IsTransfer,
    bool IsVoided,
    bool IsBetting);

public sealed record TransactionWriteRequest(
    DateOnly Date,
    string Type,
    Guid AccountId,
    Guid? CounterpartyAccountId,
    decimal Amount,
    decimal Fee,
    string? Currency,
    Guid? CategoryId,
    Guid? EnvelopeId,
    Guid? GoalId,
    Guid? BusinessId,
    Guid? FamilyRecipientId,
    string Description,
    string? Merchant,
    string? Notes,
    string? Tags,
    bool IsBusiness,
    bool IsRecurring);

public sealed record PreviewDto(
    TransactionWriteRequest? Proposed,
    string Summary,
    IReadOnlyList<string> Questions,
    IReadOnlyList<string> BalanceImpacts,
    IReadOnlyList<string> BudgetImpacts,
    bool CanCommit);

// Dashboard & Explainability
public sealed record DashboardDto(
    string BaseCurrency,
    MoneyDto NetWorth,
    MoneyDto LiquidCash,
    MoneyDto Investments,
    MoneyDto EmergencyFund,
    string EmergencySentence,
    MoneyDto HousingFund,
    string HousingSentence,
    MoneyDto MonthlyIncome,
    MoneyDto MonthlySpending,
    MoneyDto MonthlySavings,
    MoneyDto MonthlyInvestment,
    string? SavingsRateSentence,
    MoneyDto Spendable,
    string SpendableSentence,
    ThisMonthDto ThisMonth,
    IReadOnlyList<string> ActionRequired,
    IReadOnlyList<UnknownFactDto> Unknowns);

public sealed record UnknownFactDto(string Text, string Href);

public sealed record ThisMonthDto(
    MoneyDto Income,
    MoneyDto Expenses,
    MoneyDto Savings,
    MoneyDto Investments,
    MoneyDto FamilySupport,
    MoneyDto CareerBusiness,
    MoneyDto Betting,
    MoneyDto Transfers);

public sealed record ExplainDto(
    string Metric,
    string Sentence,
    string Formula,
    IReadOnlyList<ExplainLineDto> Lines,
    MoneyDto Result);

public sealed record ExplainLineDto(string Label, MoneyDto Amount, string? Note);

public sealed record EnvelopeDto(Guid Id, string Slug, string Name, string Class, string Purpose, string UseRule);

// Dynamic Income Sources & Allocation Plans
public sealed record IncomeSourceDto(
    Guid Id,
    string Slug,
    string Name,
    MoneyDto ExpectedAmount,
    int ExpectedDayOfMonth,
    string Reliability,
    Guid? DestinationAccountId,
    string Rule,
    bool IsActive);

public sealed record IncomeSourceWriteRequest(
    string Name,
    decimal ExpectedAmount,
    string? Currency,
    int ExpectedDayOfMonth,
    string Reliability,
    Guid? DestinationAccountId,
    string? Rule);

public sealed record AllocationLineDto(
    Guid Id,
    int SortOrder,
    string Name,
    string Kind,
    MoneyDto? Amount,
    decimal? Percent,
    Guid? EnvelopeId,
    Guid? DestinationAccountId,
    Guid? GoalId,
    string? ActualChargeKey,
    string Rule);

public sealed record AllocationLineWriteRequest(
    string Name,
    string Kind,
    decimal? Amount,
    decimal? Percent,
    Guid? EnvelopeId,
    Guid? DestinationAccountId,
    Guid? GoalId,
    string? ActualChargeKey,
    string? Rule);

public sealed record AllocationPlanDto(
    Guid Id,
    Guid? IncomeSourceId,
    string Name,
    bool IsActive,
    IReadOnlyList<AllocationLineDto> Lines);

public sealed record AllocationPlanWriteRequest(
    string Name,
    Guid? IncomeSourceId,
    IReadOnlyList<AllocationLineWriteRequest> Lines);

// Goals & Holdings
public sealed record CreateGoalRequest(
    string Name,
    string? Kind = null,
    decimal Target = 0,
    decimal Monthly = 0,
    DateOnly? Deadline = null,
    Guid? FundingAccountId = null,
    bool IsAspiration = false);

public sealed record UpdateGoalRequest(
    string? Name = null,
    string? Kind = null,
    decimal? Target = null,
    decimal? Monthly = null,
    DateOnly? Deadline = null,
    Guid? FundingAccountId = null,
    bool? IsAspiration = null,
    bool? IsActive = null);

public sealed record GoalDto(
    Guid Id,
    string Slug,
    string Name,
    string Kind,
    MoneyDto Target,
    MoneyDto Current,
    string ProgressSentence,
    MoneyDto Monthly,
    DateOnly? Deadline,
    MoneyDto? RequiredMonthly,
    DateOnly? ProjectedCompletion,
    bool IsAspiration,
    Guid? FundingAccountId = null);

public sealed record HoldingDto(
    Guid Id,
    string Slug,
    string Name,
    string Currency,
    MoneyDto Amount,
    string Liquidity,
    string Purpose,
    string StatusNote,
    bool IsExpectedReceivable,
    Guid? AccountId = null,
    decimal? UnitsHeld = null,
    decimal? CostBasisMajor = null,
    decimal? CurrentUnitPrice = null,
    string? Symbol = null,
    string? AssetClass = null,
    decimal? UnrealizedPnLMajor = null);

public sealed record CreateHoldingRequest(
    string Name,
    string? Currency = null,
    decimal Amount = 0,
    string? Provenance = "Confirmed",
    Guid? AccountId = null,
    string? Liquidity = "Liquid",
    string? Purpose = null,
    string? StatusNote = null,
    bool IncludeInNetWorth = true,
    bool IsExpectedReceivable = false,
    decimal? UnitsHeld = null,
    decimal? CostBasisMajor = null,
    decimal? CurrentUnitPrice = null,
    string? Symbol = null,
    string? AssetClass = null);

public sealed record BudgetItemDto(
    string Category,
    MoneyDto Budget,
    MoneyDto Actual,
    MoneyDto Remaining,
    string PercentUsed,
    string Status,
    string Sentence,
    Guid? EnvelopeId = null);

public sealed record MoneyMapNodeDto(
    string Id,
    string Label,
    string Kind,
    MoneyDto? Amount,
    string Purpose,
    string WhenToUse,
    string IfSpent,
    IReadOnlyList<string> Children);

public sealed record ActionDto(Guid Id, DateOnly ForDate, string Title, string Detail, string State);
public sealed record CalendarItemDto(DateOnly Date, string Title, string Kind, MoneyDto? Amount);
public sealed record AlertDto(string Priority, string Message);

public sealed record SubscriptionDto(
    Guid Id,
    string Name,
    MoneyDto Amount,
    string Frequency,
    Guid PaymentAccountId,
    DateOnly NextBillingDate,
    string Category,
    bool IsBusiness,
    bool IsActive);

public sealed record SubscriptionWriteRequest(
    string Name,
    decimal Amount,
    string? Currency,
    string Frequency,
    Guid PaymentAccountId,
    DateOnly NextBillingDate,
    string Category,
    bool IsBusiness,
    bool IsActive = true);

public sealed record FamilySupportDto(
    Guid Id,
    string Recipient,
    DateOnly Date,
    MoneyDto Amount,
    string Kind,
    string Purpose);

public sealed record FamilyRecipientWriteRequest(
    string Name,
    decimal? RecurringAmount,
    string? Currency,
    string Purpose,
    bool IsRecurring = true);

public sealed record BusinessDto(
    Guid Id,
    string Slug,
    string Name,
    string? Description,
    string Currency,
    MoneyDto Revenue,
    MoneyDto Expenses,
    MoneyDto Net,
    int ReinvestPercent,
    int PersonalPercent,
    bool IsActive,
    IReadOnlyList<BusinessLineDto> Lines);

public sealed record BusinessWriteRequest(
    string Name,
    string? Slug,
    string? Description,
    int ReinvestPercent,
    int PersonalPercent,
    string? Currency = null);

public sealed record LiabilityDto(
    Guid Id,
    string Slug,
    string Name,
    string Lender,
    string Currency,
    MoneyDto Principal,
    MoneyDto Balance,
    decimal InterestRatePercent,
    MoneyDto MonthlyPayment,
    DateOnly? DueDate,
    string Provenance,
    string? Notes,
    bool IsActive);

public sealed record LiabilityWriteRequest(
    string Name,
    string? Slug,
    string Lender,
    decimal Principal,
    decimal Balance,
    string? Currency,
    decimal InterestRatePercent,
    decimal MonthlyPayment,
    DateOnly? DueDate,
    string? Notes);

public sealed record CounterpartyLoanDto(
    Guid Id,
    string BorrowerName,
    string Currency,
    MoneyDto Amount,
    MoneyDto BalanceRemaining,
    DateOnly LentDate,
    DateOnly? ExpectedRepaymentDate,
    string Status,
    string? Notes,
    bool IsActive);

public sealed record CounterpartyLoanWriteRequest(
    string BorrowerName,
    decimal Amount,
    decimal BalanceRemaining,
    string? Currency,
    DateOnly LentDate,
    DateOnly? ExpectedRepaymentDate,
    string? Notes);

public sealed record BusinessLineDto(string Category, MoneyDto Amount);

public sealed record BusinessTransactionRequest(
    string Type,
    string Category,
    decimal Amount,
    string? Currency,
    Guid AccountId,
    DateOnly Date,
    string? Description,
    string? Notes);

public sealed record BusinessBaselineLineRequest(
    string Category,
    decimal AmountMajor,
    string? Currency,
    string? Provenance,
    string? Notes);

public sealed record RuleDto(Guid Id, string Code, string Title, string Action, string Control, bool IsActive);
public sealed record ViolationDto(Guid Id, string Rule, string Message, DateOnly Date, bool IsOpen);
public sealed record ReportDto(string Name, string Period, string Summary, IReadOnlyList<ExplainLineDto> Lines);
public sealed record AssistantRequest(string Message);
public sealed record AssistantResponseDto(
    string Question,
    string Answer,
    IReadOnlyList<ExplainLineDto> Evidence,
    bool UsedEstimate,
    IReadOnlyList<string> MissingFacts);

public sealed record IncomePreviewDto(
    string PlanName,
    IReadOnlyList<ExplainLineDto> Lines,
    MoneyDto? Remainder,
    string Sentence,
    bool CanConfirm);

public sealed record ExchangeRateDto(string From, string To, decimal Rate, DateOnly AsOf, string Source);
public sealed record SyncRatesRequest(string? BaseCurrency = null, IReadOnlyList<string>? TargetCurrencies = null);

public sealed record PensionDto(MoneyDto Balance, MoneyDto? Employee, MoneyDto? Employer, string Sentence);
public sealed record RetirementDto(string Sentence, IReadOnlyList<RetirementScenarioDto> Scenarios);
public sealed record RetirementScenarioDto(string Name, string Sentence, MoneyDto? FutureValue);

public sealed record SettingsDto(
    string DisplayName,
    string BaseCurrency,
    MoneyDto? MonthlyAllowance,
    int WatchPercent,
    int WarningPercent,
    int OverBudgetPercent,
    int BusinessReinvestPercent,
    int BusinessPersonalPercent,
    decimal TaxReservePercent,
    string TaxSchedule,
    DateOnly? NextTaxDeadline,
    IReadOnlyList<FamilyLineDto> FamilyLines);

public sealed record FamilyLineDto(Guid Id, string Name, MoneyDto? RecurringAmount, string Purpose, bool IsRecurring);

public sealed record UpdateSettingsRequest(
    string? BaseCurrency = null,
    decimal? MonthlyAllowance = null,
    int? WatchPercent = null,
    int? WarningPercent = null,
    int? OverBudgetPercent = null,
    int? BusinessReinvestPercent = null,
    int? BusinessPersonalPercent = null,
    decimal? TaxReservePercent = null,
    string? TaxSchedule = null,
    DateOnly? NextTaxDeadline = null);

public sealed record RecurringItemDto(
    Guid Id,
    string Name,
    int DayOfMonth,
    MoneyDto? Amount,
    string Kind,
    Guid? AccountId,
    Guid? EnvelopeId,
    bool IsActive);

public sealed record RecurringItemWriteRequest(
    string Name,
    int DayOfMonth,
    decimal? Amount,
    string? Currency,
    Guid? AccountId,
    Guid? EnvelopeId,
    string Kind,
    bool IsActive = true);

public sealed record StatementParseRequest(
    string Content,
    string? BankFormat = null,
    Guid? DefaultAccountId = null);

public sealed record ParsedTransactionDraftDto(
    int TempIndex,
    DateOnly Date,
    string Description,
    decimal Amount,
    string Currency,
    string Type,
    Guid? AccountId,
    string? AccountName,
    Guid? CounterpartyAccountId,
    string? CounterpartyAccountName,
    Guid? CategoryId,
    string? CategoryName,
    bool IsTransfer,
    bool IsDuplicate,
    string? DuplicateReason,
    bool NeedsReview,
    string RawNarration);

public sealed record StatementParseResultDto(
    string DetectedBank,
    int TotalParsed,
    int DuplicatesCount,
    int TransfersCount,
    IReadOnlyList<ParsedTransactionDraftDto> Items);

public sealed record StatementCommitRequest(
    IReadOnlyList<TransactionWriteRequest> Transactions);

public sealed record SpendingVelocityDto(
    MoneyDto AllowedBurnPerDayRemaining,
    MoneyDto ActualDailySpendVelocity,
    decimal PacingRatio,
    string PacingStatus,
    int DaysRemainingInMonth,
    int DaysElapsedInMonth,
    MoneyDto ProjectedMonthEndSpend,
    MoneyDto MonthToDateSpend,
    MoneyDto SpendablePool,
    string PacingSentence);

public sealed record FixedAssetDto(
    Guid Id,
    string Name,
    string Category,
    string Currency,
    MoneyDto PurchasePrice,
    MoneyDto CurrentValuation,
    DateOnly PurchaseDate,
    int UsefulLifeMonths,
    MoneyDto SalvageValue,
    string? Notes,
    bool IncludeInNetWorth,
    bool IsActive);

public sealed record FixedAssetWriteRequest(
    string Name,
    string Category,
    decimal PurchasePrice,
    decimal CurrentValuation,
    string? Currency,
    DateOnly PurchaseDate,
    int UsefulLifeMonths,
    decimal SalvageValue,
    string? Notes,
    bool IncludeInNetWorth);

public sealed record HoldingValuationUpdateRequest(
    decimal? UnitsHeld,
    decimal? CostBasisMajor,
    decimal? CurrentUnitPrice,
    string? Symbol,
    string? AssetClass,
    DateOnly AsOf);

public sealed record EnvelopeRebalanceRequest(
    Guid FromEnvelopeId,
    Guid ToEnvelopeId,
    decimal Amount,
    string? Notes);
