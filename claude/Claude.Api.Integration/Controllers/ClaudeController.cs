using Claude.Api.Integration.Models;
using Claude.Api.Integration.Services;
using Microsoft.AspNetCore.Mvc;

[ApiController]
[Route("api/[controller]")]
public class ClaudeController : ControllerBase
{
	private readonly ClaudeService _claudeService;

	public ClaudeController(
		ClaudeService claudeService)
	{
		_claudeService = claudeService;
	}

	[HttpPost]
	public async Task<IActionResult> Ask(
		ClaudeRequest request)
	{
		var result =
			await _claudeService
				.GetResponseAsync(
					request.Prompt);

		return Ok(result);
	}
}