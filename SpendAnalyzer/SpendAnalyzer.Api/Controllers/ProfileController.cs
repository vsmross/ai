using Microsoft.AspNetCore.Mvc;
using SpendAnalyzer.Core.Models;
using SpendAnalyzer.Core.Services;

namespace SpendAnalyzer.Api.Controllers;

[ApiController]
[Route("api/[controller]")]
public class ProfileController(
    DynamoDbService dynamo,
    FinancialMetricsCalculator calculator,
    ILogger<ProfileController> logger) : ControllerBase
{
    /// <summary>Get the financial profile for a user.</summary>
    [HttpGet("{userId}")]
    [ProducesResponseType(typeof(FinancialProfile), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetProfile(string userId, CancellationToken ct)
    {
        var profile = await dynamo.GetProfileAsync(userId, ct);
        if (profile is null)
            return NotFound(new { error = $"No profile found for user '{userId}'." });

        return Ok(profile);
    }

    /// <summary>
    /// Create or update the financial profile for a user.
    /// Automatically recomputes all financial health metrics after saving.
    /// </summary>
    [HttpPut("{userId}")]
    [ProducesResponseType(typeof(FinancialProfile), StatusCodes.Status200OK)]
    public async Task<IActionResult> UpsertProfile(
        string userId, [FromBody] FinancialProfile profile, CancellationToken ct)
    {
        profile.UserId = userId;
        profile.LastUpdated = DateTimeOffset.UtcNow;

        // Recompute metrics every time the profile is saved
        profile.Metrics = calculator.Calculate(profile);

        await dynamo.SaveProfileAsync(profile, ct);

        logger.LogInformation(
            "Profile updated: userId={UserId}, score={Score}, tier={Tier}",
            userId, profile.Metrics.OverallScore, profile.Metrics.StrengthTier);

        return Ok(profile);
    }

    /// <summary>
    /// Patch specific sections of the profile without replacing the whole thing.
    /// Useful for the Angular UI updating one section at a time (e.g. just investments).
    /// </summary>
    [HttpPatch("{userId}/income")]
    public async Task<IActionResult> UpdateIncome(
        string userId, [FromBody] IncomeProfile income, CancellationToken ct)
        => await PatchProfile(userId, p => p.Income = income, ct);

    [HttpPatch("{userId}/assets")]
    public async Task<IActionResult> UpdateAssets(
        string userId, [FromBody] AssetProfile assets, CancellationToken ct)
        => await PatchProfile(userId, p => p.Assets = assets, ct);

    [HttpPatch("{userId}/liabilities")]
    public async Task<IActionResult> UpdateLiabilities(
        string userId, [FromBody] LiabilityProfile liabilities, CancellationToken ct)
        => await PatchProfile(userId, p => p.Liabilities = liabilities, ct);

    [HttpPatch("{userId}/losses")]
    public async Task<IActionResult> UpdateLosses(
        string userId, [FromBody] LossProfile losses, CancellationToken ct)
        => await PatchProfile(userId, p => p.Losses = losses, ct);

    private async Task<IActionResult> PatchProfile(
        string userId, Action<FinancialProfile> patch, CancellationToken ct)
    {
        var profile = await dynamo.GetProfileAsync(userId, ct)
            ?? new FinancialProfile { UserId = userId };

        patch(profile);
        profile.LastUpdated = DateTimeOffset.UtcNow;
        profile.Metrics = calculator.Calculate(profile);

        await dynamo.SaveProfileAsync(profile, ct);
        return Ok(profile);
    }
}
