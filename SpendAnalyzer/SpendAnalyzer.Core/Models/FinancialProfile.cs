namespace SpendAnalyzer.Core.Models;

// ─────────────────────────────────────────────────────────────────────────────
// INCOME
// ─────────────────────────────────────────────────────────────────────────────

public class ActiveIncome
{
    public decimal Salary { get; set; }
    public decimal FreelanceOrConsulting { get; set; }
    public decimal BusinessIncome { get; set; }
    public decimal Bonuses { get; set; }
    public decimal OtherActive { get; set; }

    public decimal Total => Salary + FreelanceOrConsulting + BusinessIncome + Bonuses + OtherActive;
}

public class PassiveIncome
{
    public decimal InterestReceived { get; set; }       // savings, FD, bonds
    public decimal DividendIncome { get; set; }         // stocks, mutual funds
    public decimal RentalIncome { get; set; }           // property rental
    public decimal Royalties { get; set; }              // IP, books, patents
    public decimal P2PLendingIncome { get; set; }       // peer-to-peer returns
    public decimal OtherPassive { get; set; }

    public decimal Total => InterestReceived + DividendIncome + RentalIncome
                          + Royalties + P2PLendingIncome + OtherPassive;
}

public class CapitalGains
{
    public decimal ShortTermRealized { get; set; }      // held < 1 year
    public decimal LongTermRealized { get; set; }       // held > 1 year
    public decimal UnrealizedGains { get; set; }        // paper gains - informational

    public decimal TotalRealized => ShortTermRealized + LongTermRealized;
}

public class IncomeProfile
{
    public ActiveIncome Active { get; set; } = new();
    public PassiveIncome Passive { get; set; } = new();
    public CapitalGains CapitalGains { get; set; } = new();

    public decimal TotalMonthlyIncome => Active.Total + Passive.Total + CapitalGains.TotalRealized;

    /// <summary>What fraction of income is NOT from active work.
    /// Higher = more financially resilient (job loss doesn't wipe income).</summary>
    public decimal PassiveIncomeRatio =>
        TotalMonthlyIncome == 0 ? 0 : (Passive.Total + CapitalGains.TotalRealized) / TotalMonthlyIncome;
}

// ─────────────────────────────────────────────────────────────────────────────
// EXPENSES (extracted from credit card PDF + user input)
// ─────────────────────────────────────────────────────────────────────────────

public class ExpenseCategory
{
    public string Name { get; set; } = string.Empty;
    public decimal Amount { get; set; }
    public bool IsNecessity { get; set; }
    public string? Notes { get; set; }
}

public class ExpenseProfile
{
    /// <summary>Rent, mortgage EMI, insurance premiums, loan EMIs, subscriptions.</summary>
    public List<ExpenseCategory> Fixed { get; set; } = [];

    /// <summary>Groceries, utilities, fuel, medicine — variable but necessary.</summary>
    public List<ExpenseCategory> VariableNecessary { get; set; } = [];

    /// <summary>Dining, entertainment, shopping, travel — discretionary.</summary>
    public List<ExpenseCategory> VariableDiscretionary { get; set; } = [];

    public decimal TotalFixed => Fixed.Sum(e => e.Amount);
    public decimal TotalNecessary => VariableNecessary.Sum(e => e.Amount);
    public decimal TotalDiscretionary => VariableDiscretionary.Sum(e => e.Amount);
    public decimal TotalExpenses => TotalFixed + TotalNecessary + TotalDiscretionary;

    public decimal SavingsRate(decimal totalIncome) =>
        totalIncome == 0 ? 0 : Math.Max(0, (totalIncome - TotalExpenses) / totalIncome);
}

// ─────────────────────────────────────────────────────────────────────────────
// ASSETS
// ─────────────────────────────────────────────────────────────────────────────

public class LiquidAssets
{
    public decimal CashAndSavings { get; set; }
    public decimal MoneyMarketFunds { get; set; }
    public decimal ShortTermFDs { get; set; }           // fixed deposits < 3 months

    public decimal Total => CashAndSavings + MoneyMarketFunds + ShortTermFDs;
}

public class InvestmentAssets
{
    public decimal Stocks { get; set; }
    public decimal MutualFunds { get; set; }
    public decimal ETFs { get; set; }
    public decimal Bonds { get; set; }
    public decimal Crypto { get; set; }
    public decimal RetirementAccounts { get; set; }     // 401k, IRA, EPF, PPF
    public decimal OtherInvestments { get; set; }

    public decimal Total => Stocks + MutualFunds + ETFs + Bonds
                          + Crypto + RetirementAccounts + OtherInvestments;

    /// <summary>Weighted quality score 0–1 based on liquidity and volatility.</summary>
    public decimal QualityScore
    {
        get
        {
            if (Total == 0) return 0;
            var weighted = (Stocks * 0.75m) + (MutualFunds * 0.75m) + (ETFs * 0.75m)
                         + (Bonds * 0.90m) + (Crypto * 0.40m)
                         + (RetirementAccounts * 0.70m) + (OtherInvestments * 0.50m);
            return weighted / Total;
        }
    }
}

public class RealEstateAssets
{
    public decimal PrimaryResidenceValue { get; set; }
    public decimal RentalPropertyValue { get; set; }
    public decimal CommercialPropertyValue { get; set; }
    public decimal LandValue { get; set; }

    public decimal Total => PrimaryResidenceValue + RentalPropertyValue
                          + CommercialPropertyValue + LandValue;
}

public class OtherAssets
{
    public decimal VehiclesValue { get; set; }          // depreciating
    public decimal BusinessEquity { get; set; }         // illiquid
    public decimal GoldAndPreciousMetals { get; set; }
    public decimal CollectiblesAndArt { get; set; }     // illiquid, speculative
    public decimal OtherPhysicalAssets { get; set; }

    public decimal Total => VehiclesValue + BusinessEquity + GoldAndPreciousMetals
                          + CollectiblesAndArt + OtherPhysicalAssets;
}

public class AssetProfile
{
    public LiquidAssets Liquid { get; set; } = new();
    public InvestmentAssets Investments { get; set; } = new();
    public RealEstateAssets RealEstate { get; set; } = new();
    public OtherAssets Other { get; set; } = new();

    public decimal TotalAssets => Liquid.Total + Investments.Total + RealEstate.Total + Other.Total;

    /// <summary>Liquidity ratio — what fraction of assets can be quickly converted to cash.</summary>
    public decimal LiquidityRatio =>
        TotalAssets == 0 ? 0 : Liquid.Total / TotalAssets;

    /// <summary>Weighted asset quality (0–1) accounting for liquidity and volatility of each class.</summary>
    public decimal WeightedQualityScore
    {
        get
        {
            if (TotalAssets == 0) return 0;
            var weighted = (Liquid.Total * 1.00m)
                         + (Investments.Total * Investments.QualityScore)
                         + (RealEstate.Total * 0.50m)    // illiquid
                         + (Other.VehiclesValue * 0.20m) // depreciating
                         + (Other.BusinessEquity * 0.30m)
                         + (Other.GoldAndPreciousMetals * 0.70m)
                         + (Other.CollectiblesAndArt * 0.25m)
                         + (Other.OtherPhysicalAssets * 0.40m);
            return weighted / TotalAssets;
        }
    }
}

// ─────────────────────────────────────────────────────────────────────────────
// LIABILITIES
// ─────────────────────────────────────────────────────────────────────────────

public class Liability
{
    public string Name { get; set; } = string.Empty;
    public decimal OutstandingBalance { get; set; }
    public decimal MonthlyPayment { get; set; }
    public decimal InterestRatePercent { get; set; }
    public LiabilityType Type { get; set; }
}

public enum LiabilityType
{
    Mortgage,           // productive - builds asset
    StudentLoan,        // productive - (hopefully) boosted income
    CarLoan,            // depreciating asset
    PersonalLoan,       // neutral to negative
    CreditCardBalance,  // toxic - high interest, no asset
    BusinessLoan,       // depends on ROI
    Other
}

public class LiabilityProfile
{
    public List<Liability> Liabilities { get; set; } = [];

    public decimal TotalLiabilities => Liabilities.Sum(l => l.OutstandingBalance);
    public decimal TotalMonthlyDebtPayments => Liabilities.Sum(l => l.MonthlyPayment);

    /// <summary>Toxic debt (credit cards + high-interest personal loans) outstanding.</summary>
    public decimal ToxicDebt => Liabilities
        .Where(l => l.Type == LiabilityType.CreditCardBalance ||
                    (l.Type == LiabilityType.PersonalLoan && l.InterestRatePercent > 15))
        .Sum(l => l.OutstandingBalance);

    /// <summary>Debt-to-income ratio using monthly payments vs monthly income.</summary>
    public decimal DebtToIncomeRatio(decimal monthlyIncome) =>
        monthlyIncome == 0 ? 0 : TotalMonthlyDebtPayments / monthlyIncome;
}

// ─────────────────────────────────────────────────────────────────────────────
// LOSSES
// ─────────────────────────────────────────────────────────────────────────────

public class LossProfile
{
    public decimal RealizedInvestmentLosses { get; set; }   // sold at a loss this period
    public decimal UnrealizedInvestmentLosses { get; set; } // paper losses - still held
    public decimal BusinessLosses { get; set; }
    public decimal PropertyLosses { get; set; }             // depreciation, damage
    public decimal OtherLosses { get; set; }

    public decimal TotalRealizedLosses => RealizedInvestmentLosses + BusinessLosses
                                        + PropertyLosses + OtherLosses;
    public decimal TotalUnrealizedRisk => UnrealizedInvestmentLosses;
}

// ─────────────────────────────────────────────────────────────────────────────
// COMPUTED METRICS (derived, not stored — recomputed from profile)
// ─────────────────────────────────────────────────────────────────────────────

public class FinancialMetrics
{
    public decimal NetWorth { get; set; }
    public decimal DebtToAssetRatio { get; set; }
    public decimal SavingsRate { get; set; }
    public decimal PassiveIncomeRatio { get; set; }
    public decimal LiquidityRatio { get; set; }
    public decimal MonthsOfRunway { get; set; }         // liquid assets / monthly burn
    public decimal NetWorthToIncomeBenchmark { get; set; } // actual / (age × income / 10)
    public decimal AssetQualityScore { get; set; }      // 0–1
    public decimal DebtToIncomeRatio { get; set; }

    // Per-pillar scores (0–100)
    public int CashFlowScore { get; set; }
    public int NetWorthScore { get; set; }
    public int IncomeDiversityScore { get; set; }
    public int RiskExposureScore { get; set; }
    public int LiquidityScore { get; set; }

    // Overall
    public int OverallScore { get; set; }
    public FinancialStrengthTier StrengthTier { get; set; }
}

public enum FinancialStrengthTier
{
    Fragile,        // 0–30
    Developing,     // 30–50
    Stable,         // 50–70
    Strong,         // 70–85
    Excellent       // 85–100
}

// ─────────────────────────────────────────────────────────────────────────────
// ROOT PROFILE — stored in DynamoDB
// ─────────────────────────────────────────────────────────────────────────────

public class FinancialProfile
{
    public string UserId { get; set; } = string.Empty;
    public string ProfileId { get; set; } = Guid.NewGuid().ToString("N");
    public int Age { get; set; }
    public string Currency { get; set; } = "USD";

    public IncomeProfile Income { get; set; } = new();
    public ExpenseProfile Expenses { get; set; } = new();
    public AssetProfile Assets { get; set; } = new();
    public LiabilityProfile Liabilities { get; set; } = new();
    public LossProfile Losses { get; set; } = new();

    public FinancialMetrics? Metrics { get; set; }      // null until computed

    public DateTimeOffset LastUpdated { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;

    /// <summary>Human-readable summary of the profile for injection into Claude's context.</summary>
    public string ToAdvisorContext() => $"""
        === FINANCIAL PROFILE (as of {LastUpdated:MMMM yyyy}) ===

        USER: Age {Age}, Currency: {Currency}

        INCOME (monthly)
          Active income:   {Currency} {Income.Active.Total:N0}
            - Salary:      {Currency} {Income.Active.Salary:N0}
            - Freelance:   {Currency} {Income.Active.FreelanceOrConsulting:N0}
            - Business:    {Currency} {Income.Active.BusinessIncome:N0}
            - Bonuses:     {Currency} {Income.Active.Bonuses:N0}
          Passive income:  {Currency} {Income.Passive.Total:N0}
            - Interest:    {Currency} {Income.Passive.InterestReceived:N0}
            - Dividends:   {Currency} {Income.Passive.DividendIncome:N0}
            - Rental:      {Currency} {Income.Passive.RentalIncome:N0}
          Capital gains:   {Currency} {Income.CapitalGains.TotalRealized:N0}
          TOTAL INCOME:    {Currency} {Income.TotalMonthlyIncome:N0}
          Passive ratio:   {Income.PassiveIncomeRatio:P0} of income is passive

        EXPENSES (monthly)
          Fixed:           {Currency} {Expenses.TotalFixed:N0}
          Necessary:       {Currency} {Expenses.TotalNecessary:N0}
          Discretionary:   {Currency} {Expenses.TotalDiscretionary:N0}
          TOTAL EXPENSES:  {Currency} {Expenses.TotalExpenses:N0}
          Savings rate:    {Expenses.SavingsRate(Income.TotalMonthlyIncome):P0}

        ASSETS
          Liquid:          {Currency} {Assets.Liquid.Total:N0}
          Investments:     {Currency} {Assets.Investments.Total:N0}
          Real estate:     {Currency} {Assets.RealEstate.Total:N0}
          Other:           {Currency} {Assets.Other.Total:N0}
          TOTAL ASSETS:    {Currency} {Assets.TotalAssets:N0}
          Asset quality:   {Assets.WeightedQualityScore:P0} weighted quality score

        LIABILITIES
          Total debt:      {Currency} {Liabilities.TotalLiabilities:N0}
          Toxic debt:      {Currency} {Liabilities.ToxicDebt:N0}
          Monthly payments:{Currency} {Liabilities.TotalMonthlyDebtPayments:N0}

        LOSSES (this period)
          Realized losses: {Currency} {Losses.TotalRealizedLosses:N0}
          Unrealized risk: {Currency} {Losses.TotalUnrealizedRisk:N0}

        NET WORTH:         {Currency} {Assets.TotalAssets - Liabilities.TotalLiabilities:N0}

        {(Metrics != null ? $"""
        FINANCIAL STRENGTH ASSESSMENT
          Overall score:   {Metrics.OverallScore}/100 — {Metrics.StrengthTier}
          Cash flow:       {Metrics.CashFlowScore}/100
          Net worth:       {Metrics.NetWorthScore}/100
          Income diversity:{Metrics.IncomeDiversityScore}/100
          Risk exposure:   {Metrics.RiskExposureScore}/100
          Liquidity:       {Metrics.LiquidityScore}/100
          Months of runway:{Metrics.MonthsOfRunway:F1}
        """ : "Financial strength score: not yet computed.")}
        """;
}
