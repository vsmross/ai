
using System.Text;
using Newtonsoft.Json;

namespace Claude.Api.Integration.Services
{
	public class ClaudeService
	{
		private readonly HttpClient _httpClient;
		private readonly IConfiguration _configuration;

		public ClaudeService(
			HttpClient httpClient,
			IConfiguration configuration)
		{
			_httpClient = httpClient;
			_configuration = configuration;
		}

		public async Task<string> GetResponseAsync(string prompt)
		{
			var apiKey = _configuration["ClaudeAI:ApiKey"];
			var model = _configuration["ClaudeAI:Model"];
			var endpoint = _configuration["ClaudeAI:BaseUrl"];

			_httpClient.DefaultRequestHeaders.Clear();

			_httpClient.DefaultRequestHeaders.Add(
				"x-api-key",
				apiKey);

			_httpClient.DefaultRequestHeaders.Add(
				"anthropic-version",
				"2023-06-01");

			var requestBody = new
			{
				model = model,
				max_tokens = 1024,
				messages = new[]
				{
				new
				{
					role = "user",
					content = prompt
				}
			}
			};

			var json =
				JsonConvert.SerializeObject(requestBody);

			var content =
				new StringContent(
					json,
					Encoding.UTF8,
					"application/json");

			var response =
				await _httpClient.PostAsync(
					endpoint,
					content);

			response.EnsureSuccessStatusCode();

			return await response.Content.ReadAsStringAsync();
		}
	}
}
