using System.ComponentModel;
using Microsoft.Extensions.AI;
using Postia.Core.Services;

namespace Postia.Agents.Tools;

/// <summary>
/// Exposes Tavily search as an AIFunction tool that can be given to agents.
/// </summary>
public static class TavilySearchTool
{
	public static AIFunction Create(ISearchService searchService)
	{
		return AIFunctionFactory.Create(
			[Description("Search the web to verify a factual claim. Returns relevant snippets and sources.")]
		async ([Description("The search query to verify a fact")] string query, CancellationToken ct) =>
			{
				var result = await searchService.SearchAsync(query, ct);
				if (result.Items.Count == 0)
					return "No search results found for this query.";

				return string.Join("\n\n", result.Items.Select(item =>
					$"**{item.Title}** ({item.Url})\n{item.Snippet}"));
			},
			name: "search_web",
			description: "Search the web to verify a factual claim. Returns relevant snippets and sources.");
	}
}
