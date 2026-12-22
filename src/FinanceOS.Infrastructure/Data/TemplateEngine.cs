using FinanceOS.Application.Contracts;
using FinanceOS.Domain;
using FinanceOS.Domain.Entities;

namespace FinanceOS.Infrastructure.Data;

public static class TemplateEngine
{
    public static readonly IReadOnlyList<OnboardingTemplateDto> AvailableTemplates =
    [
        new(
            "zero_based",
            "Zero-Based Budgeting",
            "Give every unit of currency a job before the month begins.",
            "Envelope budgeting where all income is allocated down to zero across essential living expenses, discretionary spending, sinking funds, and emergency savings.",
            ["Primary Checking", "Emergency Vault", "Sinking Fund Vault"],
            ["Housing & Rent", "Groceries & Nutrition", "Utilities & Bills", "Transportation", "Discretionary & Dining", "Emergency Vault Reserve", "Sinking Buffer"]
        ),
        new(
            "fifty_thirty_twenty",
            "50 / 30 / 20 Rule",
            "Simple, balanced framework: 50% Needs, 30% Wants, 20% Savings.",
            "Classic balanced budget separating essential non-negotiables, lifestyle spending, and long-term savings goals.",
            ["Primary Checking", "Savings & Wealth Vault"],
            ["Needs (50%)", "Wants (30%)", "Savings & Goals (20%)"]
        ),
        new(
            "solopreneur",
            "Solopreneur & Freelance",
            "Built for creators, consultants, and independent founders.",
            "Separates business revenue from personal cash flow, reserves taxes automatically, and builds business runway.",
            ["Personal Checking", "Business Operating", "Tax Reserve Vault", "Profit & Runway Vault"],
            ["Personal Living & Essentials", "Business Ops & Software", "Tax Reserve", "Owner Profit Share"]
        ),
        new(
            "blank",
            "Blank Canvas",
            "Start completely clean and define your own structure.",
            "Initializes one primary account and lets you configure envelopes, categories, and rules from scratch.",
            ["Primary Account"],
            ["General Expenses"]
        )
    ];

    public static CurrencyCode ParseCurrency(string? code, CurrencyCode? fallback = null) =>
        CurrencyCode.Parse(code, fallback ?? CurrencyCode.Usd);

    public static async Task ApplyTemplateAsync(
        FinanceDbContext db,
        Owner owner,
        string templateKey,
        CurrencyCode currency,
        decimal initialBalance = 0,
        string? primaryAccountName = null,
        CancellationToken ct = default)
    {
        var key = templateKey?.ToLowerInvariant() switch
        {
            "fifty_thirty_twenty" or "50_30_20" or "503020" => "fifty_thirty_twenty",
            "solopreneur" or "freelance" or "business" => "solopreneur",
            "blank" => "blank",
            _ => "zero_based"
        };

        owner.BaseCurrency = currency;
        owner.Archetype = key;
        owner.OnboardingCompleted = true;

        var createdEnvelopes = new List<Envelope>();
        FinancialAccount primaryAccount;

        switch (key)
        {
            case "fifty_thirty_twenty":
                (primaryAccount, createdEnvelopes) = SeedFiftyThirtyTwenty(db, owner, currency, primaryAccountName);
                break;
            case "solopreneur":
                (primaryAccount, createdEnvelopes) = SeedSolopreneur(db, owner, currency, primaryAccountName);
                break;
            case "blank":
                (primaryAccount, createdEnvelopes) = SeedBlank(db, owner, currency, primaryAccountName);
                break;
            case "zero_based":
            default:
                (primaryAccount, createdEnvelopes) = SeedZeroBased(db, owner, currency, primaryAccountName);
                break;
        }

        // Seed initial balance as opening snapshot so both live effective balance and reconciliation work immediately
        if (initialBalance > 0)
        {
            var minor = Money.FromMajor(initialBalance, currency).MinorUnits;
            db.BalanceSnapshots.Add(new BalanceSnapshot
            {
                OwnerId = owner.Id,
                AccountId = primaryAccount.Id,
                AmountMinor = minor,
                Currency = currency,
                AsOf = DateOnly.FromDateTime(DateTime.UtcNow),
                Provenance = Provenance.Confirmed,
                Source = "opening",
                Notes = "Opening balance set during onboarding."
            });
        }

        // Always create a default active AllocationPlan so saving planned envelope budgets works on Day 1
        var plan = new AllocationPlan
        {
            OwnerId = owner.Id,
            Name = "Monthly Budget Plan",
            IsActive = true
        };
        var sort = 1;
        foreach (var env in createdEnvelopes)
        {
            plan.Lines.Add(new AllocationLine
            {
                AllocationPlanId = plan.Id,
                SortOrder = sort++,
                Name = env.Name,
                Kind = AllocationKind.Fixed,
                AmountMinor = 0,
                Currency = currency,
                EnvelopeId = env.Id,
                DestinationAccountId = env.DefaultFundingAccountId,
                Rule = env.UseRule
            });
        }
        db.AllocationPlans.Add(plan);

        // Universal financial discipline rules
        db.Rules.AddRange(
            new FinancialRule
            {
                OwnerId = owner.Id,
                Code = "ledger",
                Title = "Transfers are not expenses",
                Action = "Classify movements between your own accounts as Transfers.",
                Control = "Prevents double-counting expenses and distorting net worth.",
                IsActive = true
            },
            new FinancialRule
            {
                OwnerId = owner.Id,
                Code = "emergency",
                Title = "Protect the emergency reserve",
                Action = "Reserve emergency vaults strictly for genuine emergencies.",
                Control = "Flags lifestyle or discretionary outflows from emergency accounts.",
                IsActive = true
            }
        );

        await db.SaveChangesAsync(ct);
    }

    private static (FinancialAccount Primary, List<Envelope> Envelopes) SeedZeroBased(
        FinanceDbContext db, Owner owner, CurrencyCode currency, string? primaryAccountName)
    {
        var checking = new FinancialAccount
        {
            OwnerId = owner.Id,
            Slug = "primary-checking",
            Name = string.IsNullOrWhiteSpace(primaryAccountName) ? "Primary Checking" : primaryAccountName.Trim(),
            Institution = "Primary Bank",
            Role = AccountRole.DailySpending,
            Currency = currency,
            AllowsDailySpending = true,
            Job = "Income deposit, bills payment, and day-to-day card spending.",
            DoNotPutHere = "Emergency fund or long-term investments.",
            WhenToUse = "Daily debits and monthly bill payments.",
            OperatingRule = "Keep at least 1 month of living expenses buffered."
        };

        var emergencyVault = new FinancialAccount
        {
            OwnerId = owner.Id,
            Slug = "emergency-vault",
            Name = "Emergency Vault",
            Institution = "High-Yield Vault",
            Role = AccountRole.SavingsVault,
            Currency = currency,
            AllowsDailySpending = false,
            Job = "Uncompromised emergency fund for 3-6 months of expenses.",
            DoNotPutHere = "Daily groceries or impulse spending.",
            WhenToUse = "True medical, job loss, or catastrophic emergencies only."
        };

        var sinkingVault = new FinancialAccount
        {
            OwnerId = owner.Id,
            Slug = "sinking-fund-vault",
            Name = "Sinking Fund Vault",
            Institution = "Savings Bank",
            Role = AccountRole.StrategicBuffer,
            Currency = currency,
            AllowsDailySpending = false,
            Job = "Irregular expenses, insurance, annual subscriptions, and travel.",
            DoNotPutHere = "Everyday discretionary dining."
        };

        db.Accounts.AddRange(checking, emergencyVault, sinkingVault);

        var envHousing = new Envelope
        {
            OwnerId = owner.Id, Slug = "housing", Name = "Housing & Rent", Class = EnvelopeClass.Committed,
            IsEssential = true, DefaultFundingAccountId = checking.Id,
            Purpose = "Monthly rent, mortgage, or maintenance.", UseRule = "Fully fund before the 1st of each month."
        };
        var envGroceries = new Envelope
        {
            OwnerId = owner.Id, Slug = "groceries", Name = "Groceries & Nutrition", Class = EnvelopeClass.Spend,
            IsEssential = true, DefaultFundingAccountId = checking.Id,
            Purpose = "Weekly food, supermarkets, and essential household items.", UseRule = "Fund weekly or per payday."
        };
        var envUtilities = new Envelope
        {
            OwnerId = owner.Id, Slug = "utilities", Name = "Utilities & Bills", Class = EnvelopeClass.Committed,
            IsEssential = true, DefaultFundingAccountId = checking.Id,
            Purpose = "Electricity, water, gas, home internet, phone bill.", UseRule = "Cover monthly recurring utilities."
        };
        var envTransit = new Envelope
        {
            OwnerId = owner.Id, Slug = "transportation", Name = "Transportation & Transit", Class = EnvelopeClass.Spend,
            IsEssential = true, DefaultFundingAccountId = checking.Id,
            Purpose = "Fuel, public transit, rideshare, vehicle maintenance.", UseRule = "Track commuting and fuel."
        };
        var envDiscretionary = new Envelope
        {
            OwnerId = owner.Id, Slug = "discretionary", Name = "Discretionary & Dining", Class = EnvelopeClass.Spend,
            IsEssential = false, DefaultFundingAccountId = checking.Id,
            Purpose = "Restaurants, entertainment, coffee, hobbies.", UseRule = "Spend only what is assigned."
        };
        var envEmergency = new Envelope
        {
            OwnerId = owner.Id, Slug = "emergency-reserve", Name = "Emergency Vault Reserve", Class = EnvelopeClass.Emergency,
            IsEssential = true, DefaultFundingAccountId = emergencyVault.Id,
            Purpose = "Untouchable emergency buffer.", UseRule = "Genuine emergencies only."
        };
        var envBuffer = new Envelope
        {
            OwnerId = owner.Id, Slug = "sinking-buffer", Name = "Sinking Fund & Buffer", Class = EnvelopeClass.Sinking,
            IsEssential = false, DefaultFundingAccountId = sinkingVault.Id,
            Purpose = "Annual bills and planned irregular maintenance.", UseRule = "Accumulate month over month."
        };

        List<Envelope> envelopes = [envHousing, envGroceries, envUtilities, envTransit, envDiscretionary, envEmergency, envBuffer];
        db.Envelopes.AddRange(envelopes);

        db.Categories.AddRange(
            new Category { OwnerId = owner.Id, Slug = "housing", Name = "Housing & Rent", EnvelopeId = envHousing.Id },
            new Category { OwnerId = owner.Id, Slug = "groceries", Name = "Groceries", EnvelopeId = envGroceries.Id },
            new Category { OwnerId = owner.Id, Slug = "utilities", Name = "Utilities", EnvelopeId = envUtilities.Id },
            new Category { OwnerId = owner.Id, Slug = "transportation", Name = "Transportation", EnvelopeId = envTransit.Id },
            new Category { OwnerId = owner.Id, Slug = "dining", Name = "Dining Out & Leisure", EnvelopeId = envDiscretionary.Id },
            new Category { OwnerId = owner.Id, Slug = "family", Name = "Family Support", IsFamily = true },
            new Category { OwnerId = owner.Id, Slug = "income", Name = "Salary & Income" },
            new Category { OwnerId = owner.Id, Slug = "transfer", Name = "Transfer", IsTransfer = true }
        );

        return (checking, envelopes);
    }

    private static (FinancialAccount Primary, List<Envelope> Envelopes) SeedFiftyThirtyTwenty(
        FinanceDbContext db, Owner owner, CurrencyCode currency, string? primaryAccountName)
    {
        var checking = new FinancialAccount
        {
            OwnerId = owner.Id,
            Slug = "primary-checking",
            Name = string.IsNullOrWhiteSpace(primaryAccountName) ? "Primary Checking" : primaryAccountName.Trim(),
            Institution = "Primary Bank",
            Role = AccountRole.DailySpending,
            Currency = currency,
            AllowsDailySpending = true,
            Job = "Covers monthly 50% Needs and 30% Wants."
        };

        var savings = new FinancialAccount
        {
            OwnerId = owner.Id,
            Slug = "savings-vault",
            Name = "Savings & Wealth Vault",
            Institution = "Savings Bank",
            Role = AccountRole.SavingsVault,
            Currency = currency,
            AllowsDailySpending = false,
            Job = "Holds 20% savings, emergency fund, and investment capital."
        };

        db.Accounts.AddRange(checking, savings);

        var envNeeds = new Envelope
        {
            OwnerId = owner.Id, Slug = "needs-50", Name = "Needs (50%)", Class = EnvelopeClass.Committed,
            IsEssential = true, DefaultFundingAccountId = checking.Id,
            Purpose = "Rent, groceries, utilities, transit, insurance.", UseRule = "Keep essentials within 50% of net income."
        };
        var envWants = new Envelope
        {
            OwnerId = owner.Id, Slug = "wants-30", Name = "Wants (30%)", Class = EnvelopeClass.Spend,
            IsEssential = false, DefaultFundingAccountId = checking.Id,
            Purpose = "Dining out, shopping, hobbies, streaming, travel.", UseRule = "Keep lifestyle within 30% of net income."
        };
        var envSavings = new Envelope
        {
            OwnerId = owner.Id, Slug = "savings-20", Name = "Savings & Goals (20%)", Class = EnvelopeClass.Savings,
            IsEssential = true, DefaultFundingAccountId = savings.Id,
            Purpose = "Emergency fund, debt payoff, retirement, index funds.", UseRule = "Direct at least 20% to future wealth."
        };

        List<Envelope> envelopes = [envNeeds, envWants, envSavings];
        db.Envelopes.AddRange(envelopes);

        db.Categories.AddRange(
            new Category { OwnerId = owner.Id, Slug = "needs", Name = "50% Needs", EnvelopeId = envNeeds.Id },
            new Category { OwnerId = owner.Id, Slug = "wants", Name = "30% Wants", EnvelopeId = envWants.Id },
            new Category { OwnerId = owner.Id, Slug = "savings", Name = "20% Savings", EnvelopeId = envSavings.Id },
            new Category { OwnerId = owner.Id, Slug = "income", Name = "Primary Income" },
            new Category { OwnerId = owner.Id, Slug = "transfer", Name = "Transfer", IsTransfer = true }
        );

        return (checking, envelopes);
    }

    private static (FinancialAccount Primary, List<Envelope> Envelopes) SeedSolopreneur(
        FinanceDbContext db, Owner owner, CurrencyCode currency, string? primaryAccountName)
    {
        var personalChecking = new FinancialAccount
        {
            OwnerId = owner.Id,
            Slug = "personal-checking",
            Name = "Personal Checking",
            Institution = "Personal Bank",
            Role = AccountRole.DailySpending,
            Currency = currency,
            AllowsDailySpending = true,
            Job = "Personal household expenses and owner draws."
        };

        var bizChecking = new FinancialAccount
        {
            OwnerId = owner.Id,
            Slug = "business-operating",
            Name = string.IsNullOrWhiteSpace(primaryAccountName) ? "Business Operating" : primaryAccountName.Trim(),
            Institution = "Business Bank",
            Role = AccountRole.BusinessCard,
            Currency = currency,
            AllowsDailySpending = true,
            Job = "Client receipts, SaaS invoices, contractor payments."
        };

        var taxVault = new FinancialAccount
        {
            OwnerId = owner.Id,
            Slug = "tax-reserve-vault",
            Name = "Tax Reserve Vault",
            Institution = "Reserve Vault",
            Role = AccountRole.SavingsVault,
            Currency = currency,
            AllowsDailySpending = false,
            Job = "Quarantined tax withholding on gross business revenue."
        };

        var profitVault = new FinancialAccount
        {
            OwnerId = owner.Id,
            Slug = "profit-vault",
            Name = "Profit & Runway Vault",
            Institution = "Reserve Vault",
            Role = AccountRole.SavingsVault,
            Currency = currency,
            AllowsDailySpending = false,
            Job = "Business runway and quarterly profit distributions."
        };

        db.Accounts.AddRange(personalChecking, bizChecking, taxVault, profitVault);

        var envPersonal = new Envelope
        {
            OwnerId = owner.Id, Slug = "personal-living", Name = "Personal Living & Essentials", Class = EnvelopeClass.Spend,
            IsEssential = true, DefaultFundingAccountId = personalChecking.Id,
            Purpose = "Personal rent, groceries, and living.", UseRule = "Fund from owner draws."
        };
        var envBizSoftware = new Envelope
        {
            OwnerId = owner.Id, Slug = "business-operations", Name = "Business Ops & Software", Class = EnvelopeClass.Business,
            IsEssential = true, DefaultFundingAccountId = bizChecking.Id,
            Purpose = "Cloud hosting, APIs, domains, accounting tools.", UseRule = "Pay strictly from Business Operating."
        };
        var envTax = new Envelope
        {
            OwnerId = owner.Id, Slug = "tax-reserve", Name = "Tax Reserve", Class = EnvelopeClass.Committed,
            IsEssential = true, DefaultFundingAccountId = taxVault.Id,
            Purpose = "Quarterly and annual tax obligations.", UseRule = "Set aside tax % immediately upon revenue receipt."
        };
        var envProfit = new Envelope
        {
            OwnerId = owner.Id, Slug = "owner-profit", Name = "Owner Profit Share", Class = EnvelopeClass.Savings,
            IsEssential = false, DefaultFundingAccountId = profitVault.Id,
            Purpose = "Retained earnings and owner dividend distributions.", UseRule = "Distribute quarterly."
        };

        List<Envelope> envelopes = [envPersonal, envBizSoftware, envTax, envProfit];
        db.Envelopes.AddRange(envelopes);

        db.Categories.AddRange(
            new Category { OwnerId = owner.Id, Slug = "business-revenue", Name = "Business Client Revenue", IsBusiness = true },
            new Category { OwnerId = owner.Id, Slug = "business-expense", Name = "Business Operating Expense", EnvelopeId = envBizSoftware.Id, IsBusiness = true },
            new Category { OwnerId = owner.Id, Slug = "personal-expense", Name = "Personal Expenses", EnvelopeId = envPersonal.Id },
            new Category { OwnerId = owner.Id, Slug = "tax-payment", Name = "Tax Remittance", EnvelopeId = envTax.Id, IsBusiness = true },
            new Category { OwnerId = owner.Id, Slug = "transfer", Name = "Transfer", IsTransfer = true }
        );

        db.Businesses.Add(new Business
        {
            OwnerId = owner.Id,
            Slug = "primary-venture",
            Name = "Primary Venture",
            Description = "Primary solopreneur business",
            Currency = currency,
            ReinvestPercent = 70,
            PersonalPercent = 30,
            BaselineCostsJson = "[]"
        });

        return (bizChecking, envelopes);
    }

    private static (FinancialAccount Primary, List<Envelope> Envelopes) SeedBlank(
        FinanceDbContext db, Owner owner, CurrencyCode currency, string? primaryAccountName)
    {
        var checking = new FinancialAccount
        {
            OwnerId = owner.Id,
            Slug = "primary-account",
            Name = string.IsNullOrWhiteSpace(primaryAccountName) ? "Primary Account" : primaryAccountName.Trim(),
            Institution = "Bank",
            Role = AccountRole.DailySpending,
            Currency = currency,
            AllowsDailySpending = true,
            Job = "General day-to-day finances."
        };

        var env = new Envelope
        {
            OwnerId = owner.Id,
            Slug = "general-expenses",
            Name = "General Expenses",
            Class = EnvelopeClass.Spend,
            IsEssential = true,
            DefaultFundingAccountId = checking.Id,
            Purpose = "General living expenses.",
            UseRule = "Assign funds before spending."
        };

        db.Accounts.Add(checking);
        db.Envelopes.Add(env);

        db.Categories.AddRange(
            new Category { OwnerId = owner.Id, Slug = "general", Name = "General Expense", EnvelopeId = env.Id },
            new Category { OwnerId = owner.Id, Slug = "income", Name = "Income" },
            new Category { OwnerId = owner.Id, Slug = "transfer", Name = "Transfer", IsTransfer = true }
        );

        return (checking, [env]);
    }
}
