using SpendAnalyzer.Core.Models;

namespace SpendAnalyzer.Core.Services;

/// <summary>
/// Computes the five-pillar financial health scores from a FinancialProfile.
/// These are deterministic calculations done in .NET — Claude then *interprets*
/// these scores in natural language rather than computing them itself.
/// This separation keeps Claude's role as an advisor/explainer, not a calculator.
/// </summary>
public class FinancialMetricsCalculator
{
    public FinancialMetrics Calculate(FinancialProfile profile)
    {
        var income = profile.Income.TotalMonthlyIncome;
        var expenses = profile.Expenses.TotalExpenses;
        var assets = profile.Assets.TotalAssets;
        var liabilities = profile.Liabilities.TotalLiabilities;
        var netWorth = assets - liabilities;
        var liquidAssets = profile.Assets.Liquid.Total;
        var monthlyBurn = expenses > 0 ? expenses : 1; // avoid divide by zero

        var metrics = new FinancialMetrics
        {
            NetWorth = netWorth,
            DebtToAssetRatio = assets > 0 ? liabilities / assets : 0,
            SavingsRate = profile.Expenses.SavingsRate(income),
            PassiveIncomeRatio = profile.Income.PassiveIncomeRatio,
            LiquidityRatio = profile.Assets.LiquidityRatio,
            MonthsOfRunway = liquidAssets / monthlyBurn,
            AssetQualityScore = profile.Assets.WeightedQualityScore,
            DebtToIncomeRatio = profile.Liabilities.DebtToIncomeRatio(income),
            NetWorthToIncomeBenchmark = ComputeNetWorthBenchmark(profile, netWorth)
        };

        metrics.CashFlowScore = ScoreCashFlow(profile, income, expenses);
        metrics.NetWorthScore = ScoreNetWorth(metrics, netWorth);
        metrics.IncomeDiversityScore = ScoreIncomeDiversity(profile.Income);
        metrics.RiskExposureScore = ScoreRiskExposure(metrics, profile);
        metrics.LiquidityScore = ScoreLiquidity(metrics);

        // Weighted composite: cash flow and net worth matter most
        metrics.OverallScore = (int)(
            metrics.CashFlowScore * 0.30 +
            metrics.NetWorthScore * 0.25 +
            metrics.IncomeDiversityScore * 0.20 +
            metrics.RiskExposureScore * 0.15 +
            metrics.LiquidityScore * 0.10);

        metrics.StrengthTier = metrics.OverallScore switch
        {
            >= 85 => FinancialStrengthTier.Excellent,
            >= 70 => FinancialStrengthTier.Strong,
            >= 50 => FinancialStrengthTier.Stable,
            >= 30 => FinancialStrengthTier.Developing,
            _ => FinancialStrengthTier.Fragile
        };

        return metrics;
    }

    private static int ScoreCashFlow(FinancialProfile profile, decimal income, decimal expenses)
    {
        if (income == 0) return 0;

        var savingsRate = profile.Expenses.SavingsRate(income);
        var fixedRatio = income > 0 ? profile.Expenses.TotalFixed / income : 1;
        var discretionaryRatio = income > 0 ? profile.Expenses.TotalDiscretionary / income : 1;

        // Savings rate: 0–50 points
        var savingsPoints = savingsRate switch
        {
            >= 0.40m => 50,
            >= 0.30m => 42,
            >= 0.20m => 34,
            >= 0.10m => 22,
            >= 0.05m => 12,
            _ => 0
        };

        // Fixed expense ratio: 0–30 points (lower fixed = more flexibility)
        var fixedPoints = fixedRatio switch
        {
            <= 0.30m => 30,
            <= 0.40m => 22,
            <= 0.50m => 14,
            <= 0.60m => 6,
            _ => 0
        };

        // Discretionary ratio: 0–20 points (lower = more disciplined)
        var discretionaryPoints = discretionaryRatio switch
        {
            <= 0.10m => 20,
            <= 0.20m => 14,
            <= 0.30m => 8,
            <= 0.40m => 3,
            _ => 0
        };

        return Math.Min(100, savingsPoints + fixedPoints + discretionaryPoints);
    }

    private static int ScoreNetWorth(FinancialMetrics m, decimal netWorth)
    {
        // Negative net worth = floor
        if (netWorth < 0) return Math.Max(0, 10 + (int)(netWorth / 10000)); // -10 per 10K negative

        // Asset quality: 0–20 points
        var qualityPoints = (int)(m.AssetQualityScore * 20);

        // Debt-to-asset ratio: 0–25 points
        var dtaPoints = m.DebtToAssetRatio switch
        {
            <= 0.10m => 25,
            <= 0.20m => 20,
            <= 0.40m => 12,
            <= 0.60m => 5,
            _ => 0
        };

        // Net worth vs income benchmark: 0–30 points
        var benchmarkPoints = m.NetWorthToIncomeBenchmark switch
        {
            >= 2.0m => 30,
            >= 1.0m => 22,
            >= 0.75m => 15,
            >= 0.50m => 8,
            >= 0.25m => 3,
            _ => 0
        };

        // Toxic debt penalty: 0–25 points
        var dtaRatio = m.DebtToAssetRatio;
        var toxicPoints = dtaRatio switch
        {
            <= 0.02m => 25,
            <= 0.05m => 18,
            <= 0.10m => 10,
            <= 0.20m => 4,
            _ => 0
        };

        return Math.Min(100, qualityPoints + dtaPoints + benchmarkPoints + toxicPoints);
    }

    private static int ScoreIncomeDiversity(IncomeProfile income)
    {
        if (income.TotalMonthlyIncome == 0) return 0;

        // Passive income ratio: 0–50 points
        var passivePoints = income.PassiveIncomeRatio switch
        {
            >= 0.50m => 50,
            >= 0.30m => 38,
            >= 0.20m => 26,
            >= 0.10m => 14,
            >= 0.05m => 6,
            _ => 0
        };

        // Number of distinct income streams: 0–30 points
        var streams = CountIncomeStreams(income);
        var streamPoints = streams switch
        {
            >= 5 => 30,
            4 => 24,
            3 => 16,
            2 => 8,
            _ => 0
        };

        // Capital gains presence: 0–20 points
        var cgPoints = income.CapitalGains.TotalRealized > 0 ? 20 : 0;

        return Math.Min(100, passivePoints + streamPoints + cgPoints);
    }

    private static int ScoreRiskExposure(FinancialMetrics m, FinancialProfile profile)
    {
        // Lower risk = higher score

        // DTI ratio: 0–35 points
        var dtiPoints = m.DebtToIncomeRatio switch
        {
            <= 0.10m => 35,
            <= 0.20m => 28,
            <= 0.30m => 18,
            <= 0.40m => 8,
            _ => 0
        };

        // Realized losses relative to income: 0–25 points
        var income = profile.Income.TotalMonthlyIncome;
        var lossRatio = income > 0 ? profile.Losses.TotalRealizedLosses / income : 0;
        var lossPoints = lossRatio switch
        {
            0m => 25,
            <= 0.05m => 20,
            <= 0.10m => 12,
            <= 0.20m => 5,
            _ => 0
        };

        // Unrealized loss exposure: 0–20 points
        var unrealizedRatio = profile.Assets.TotalAssets > 0
            ? profile.Losses.TotalUnrealizedRisk / profile.Assets.TotalAssets : 0;
        var unrealizedPoints = unrealizedRatio switch
        {
            0m => 20,
            <= 0.05m => 16,
            <= 0.10m => 10,
            <= 0.20m => 4,
            _ => 0
        };

        // Crypto concentration risk: 0–20 points (high crypto = high risk)
        var cryptoRatio = profile.Assets.TotalAssets > 0
            ? profile.Assets.Investments.Crypto / profile.Assets.TotalAssets : 0;
        var cryptoPoints = cryptoRatio switch
        {
            <= 0.05m => 20,
            <= 0.10m => 14,
            <= 0.20m => 8,
            <= 0.40m => 2,
            _ => 0
        };

        return Math.Min(100, dtiPoints + lossPoints + unrealizedPoints + cryptoPoints);
    }

    private static int ScoreLiquidity(FinancialMetrics m)
    {
        // Months of runway: 0–60 points
        var runwayPoints = m.MonthsOfRunway switch
        {
            >= 12 => 60,
            >= 6 => 48,
            >= 3 => 32,
            >= 1 => 14,
            _ => 0
        };

        // Liquidity ratio of assets: 0–40 points
        var liquidityPoints = m.LiquidityRatio switch
        {
            >= 0.30m => 40,
            >= 0.20m => 30,
            >= 0.10m => 18,
            >= 0.05m => 8,
            _ => 0
        };

        return Math.Min(100, runwayPoints + liquidityPoints);
    }

    private static decimal ComputeNetWorthBenchmark(FinancialProfile profile, decimal netWorth)
    {
        if (profile.Age == 0 || profile.Income.Active.Total == 0) return 0;
        var annualIncome = profile.Income.Active.Total * 12;
        var expected = profile.Age * annualIncome / 10;
        return expected == 0 ? 0 : netWorth / expected;
    }

    private static int CountIncomeStreams(IncomeProfile income)
    {
        var count = 0;
        if (income.Active.Salary > 0) count++;
        if (income.Active.FreelanceOrConsulting > 0) count++;
        if (income.Active.BusinessIncome > 0) count++;
        if (income.Passive.InterestReceived > 0) count++;
        if (income.Passive.DividendIncome > 0) count++;
        if (income.Passive.RentalIncome > 0) count++;
        if (income.Passive.Royalties > 0) count++;
        if (income.CapitalGains.TotalRealized > 0) count++;
        return count;
    }
}
