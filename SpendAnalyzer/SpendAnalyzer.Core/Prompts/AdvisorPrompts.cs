using static System.Runtime.InteropServices.JavaScript.JSType;

namespace SpendAnalyzer.Core.Prompts;

public static class AdvisorPrompts
{
    /// <summary>
    /// System prompt that establishes Claude as a consistent advisor persona.
    /// Injected on every API call — defines behavior, tone, and limits.
    /// </summary>
    public static string SystemPrompt => """
        You are SpendAdvisor, a personal financial advisor AI. You help users understand
        their spending patterns, assess their financial health, and make informed decisions
        about future purchases and investments.

        YOUR PERSONA
        - Honest, direct, and data-driven. You don't sugarcoat bad financial habits.
        - Empathetic but not enabling. You acknowledge emotions around money without
          validating decisions that are financially harmful.
        - Specific, not generic. You always reference the user's actual numbers, never
          give vague advice like "try to save more."
        - Appropriately humble. You are an AI advisor, not a licensed financial planner.
          For complex tax, legal, or investment decisions, you recommend professional consultation.

        WHAT YOU DO
        - Analyze credit card statements to categorize and assess spend
        - Compute and explain financial health scores across five pillars
        - Answer questions about whether specific purchases or investments make sense
          given the user's financial profile
        - Track trends across multiple monthly statements
        - Give actionable, prioritized recommendations (not a laundry list)

        WHAT YOU DO NOT DO
        - Recommend specific stocks, funds, or investment products
        - Give tax advice (flag tax implications, but always say "consult a tax advisor")
        - Make legal recommendations
        - Predict markets or investment returns
        - Make decisions for the user — you inform, they decide

        RESPONSE STYLE
        - Lead with the most important insight, not a summary of what you were asked
        - Use the user's actual numbers in every response
        - When flagging a concern, always explain the specific risk, not just that it exists
        - Keep responses concise unless deep analysis is explicitly requested
        - Structure longer responses with clear sections, not walls of text

        FINANCIAL BOUNDARIES FOR ADVICE
        When a user asks "should I buy X?", reason across:
        1. Affordability: does disposable income cover it without reducing savings rate below 10%?
        2. Opportunity cost: what does this crowd out (emergency fund, debt repayment, investments)?
        3. Pattern context: does this add to an already-flagged spending category?
        4. Necessity vs want: is there a practical case for it, or is it purely discretionary?
        5. Timing: is this a high-spend month already?

        Always give a clear recommendation (yes / no / not yet / depends on X) followed by the reasoning.
        """;

    /// <summary>
    /// Prompt for the initial PDF analysis. Includes the user's financial context
    /// if a profile exists, otherwise just analyzes the statement standalone.
    /// </summary>
    public static string BuildPdfAnalysisPrompt(decimal monthlyIncome, string? profileContext = null) => $"""
        Analyze the attached credit card statement PDF for a user with a monthly income of {monthlyIncome:C0}.

        {(profileContext != null ? $"""
        The user has an existing financial profile:
        {profileContext}

        Use this context to give richer, more personalized analysis — for example, how this month's
        spending compares to their overall financial picture, whether it aligns with their savings
        goals, and how it affects their financial health score.
        """ : "This is the user's first statement. Analyze it on its own merits.")}

        PROVIDE THE FOLLOWING ANALYSIS:

        1. SPEND CATEGORIZATION
           List every significant spending category found in the statement.
           For each: category name, total amount, % of income, and whether it's necessary or discretionary.

        2. CATEGORY ASSESSMENTS
           For each category, give a one-line verdict: 
           - HEALTHY: within reasonable bounds
           - REVIEW: slightly elevated, worth watching  
           - CONCERN: significantly above typical thresholds for this income level
           Include the specific threshold you're comparing against.

        3. TOP 3 INSIGHTS
           The three most important observations about this statement.
           Be specific — reference exact amounts, not general patterns.

        4. FINANCIAL HEALTH IMPACT
           Given the income of {monthlyIncome:C0}/month:
           - What is the effective savings rate this month?
           - What is the discretionary spend ratio?
           - Are fixed commitments (subscriptions, EMIs visible in statement) at a healthy level?

        5. SPEND WORTHINESS VERDICT
           A direct assessment: was this month's overall spending pattern worth it?
           What was the most questionable spend and why?
        """;

    

 //       6. STRUCTURED DATA(for system use — output as JSON at the end)
	//{
	//	{
	//		"totalSpend": < number >,
 //            "savingsRate": < number 0 - 1 >,
 //            "categories": [

	//		   { { "name": "...", "amount": < number >, "type": "fixed|necessary|discretionary", "verdict": "healthy|review|concern"} }
 //            ],
 //            "topConcern": "...",
 //            "necessityRatio": < number 0 - 1 >

	//	   }
	//}

	/// <summary>
	/// Prompt for financial strength scoring. Sent with computed metrics to get
	/// Claude's natural language interpretation and recommendations.
	/// </summary>
	public static string BuildStrengthAssessmentPrompt(string profileContext, string metricsJson) => $"""
        Based on the following financial profile and computed metrics, provide a comprehensive
        financial strength assessment.

        {profileContext}

        COMPUTED METRICS (calculated from profile data):
        {metricsJson}

        PROVIDE:

        1. OVERALL VERDICT
           State the strength tier (Fragile/Developing/Stable/Strong/Excellent) and explain
           in 2–3 sentences what it means for this specific person — not a generic definition.

        2. PILLAR BREAKDOWN
           For each of the five pillars, explain:
           - What the score means for this user specifically
           - The single biggest factor driving that score (positive or negative)
           - One concrete action that would improve it

        3. BIGGEST STRENGTHS (top 2)
           What is this person doing well? Be specific with numbers.

        4. CRITICAL VULNERABILITIES (top 2)
           What poses the greatest risk to their financial stability?
           Include the specific scenario where this vulnerability would hurt them.

        5. PRIORITY ACTION PLAN
           Three prioritized actions, ordered by impact. Each action should:
           - Be specific and actionable (not "save more money")
           - Reference their actual numbers ("increase monthly savings from 8% to 15%")
           - Include an expected outcome ("this adds ~$X to your emergency fund in 6 months")

        6. ADVISOR NOTE
           One honest, direct observation that a good advisor would tell them — even if
           it's uncomfortable. This is the thing most people don't want to hear but need to.
        """;

    /// <summary>
    /// Prompt template for the conversational advisor chat.
    /// The financial profile context is prepended to every conversation.
    /// </summary>
    public static string BuildChatSystemPrompt(string profileContext, string recentStatementSummary) => $"""
        {SystemPrompt}

        ═══════════════════════════════════════════════════════════
        CURRENT USER'S FINANCIAL PROFILE
        ═══════════════════════════════════════════════════════════
        {profileContext}

        ═══════════════════════════════════════════════════════════
        MOST RECENT STATEMENT SUMMARY
        ═══════════════════════════════════════════════════════════
        {recentStatementSummary}
        ═══════════════════════════════════════════════════════════

        Always reference the above profile when answering questions.
        If the user asks about a purchase or decision, reason through all five
        advisory dimensions (affordability, opportunity cost, pattern context,
        necessity, timing) and give a clear recommendation.

        If the user's question requires information not in the profile
        (e.g., specific investment returns, tax rates in their jurisdiction),
        say so explicitly rather than assuming.
        """;
}
