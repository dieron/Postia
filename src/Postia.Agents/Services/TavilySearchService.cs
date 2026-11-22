using System.Net.Http.Json;
using System.Text.Json.Serialization;
using Postia.Core.Services;

namespace Postia.Agents.Services;

public class TavilySearchService : ISearchService
{
	private readonly HttpClient _httpClient;
	private readonly string _apiKey;

	public TavilySearchService(HttpClient httpClient, string apiKey)
	{
		_httpClient = httpClient;
		_apiKey = apiKey;
	}

	public bool IsConfigured => !string.IsNullOrWhiteSpace(_apiKey);

	public async Task<SearchResult> SearchAsync(string query, CancellationToken ct = default)
	{
		var request = new TavilyRequest
		{
			ApiKey = _apiKey,
			Query = query,
			MaxResults = 5
		};

		var response = await _httpClient.PostAsJsonAsync("https://api.tavily.com/search", request, ct);
		response.EnsureSuccessStatusCode();

		var tavilyResult = await response.Content.ReadFromJsonAsync<TavilyResponse>(ct);

		var result = new SearchResult();
		if (tavilyResult?.Results is not null)
		{
			foreach (var item in tavilyResult.Results)
			{
				result.Items.Add(new SearchResultItem
				{
					Title = item.Title ?? string.Empty,
					Url = item.Url ?? string.Empty,
					Snippet = item.Content ?? string.Empty,
					Relevance = item.Score
				});
			}
		}

		return result;
	}

	private class TavilyRequest
	{
		[JsonPropertyName("api_key")]
		public string ApiKey { get; set; } = string.Empty;

		[JsonPropertyName("query")]
		public string Query { get; set; } = string.Empty;

		[JsonPropertyName("max_results")]
		public int MaxResults { get; set; } = 5;
	}

	private class TavilyResponse
	{
		[JsonPropertyName("results")]
		public List<TavilyResultItem>? Results { get; set; }
	}

	private class TavilyResultItem
	{
		[JsonPropertyName("title")]
		public string? Title { get; set; }

		[JsonPropertyName("url")]
		public string? Url { get; set; }

		[JsonPropertyName("content")]
		public string? Content { get; set; }

		[JsonPropertyName("score")]
		public double Score { get; set; }
	}
}
