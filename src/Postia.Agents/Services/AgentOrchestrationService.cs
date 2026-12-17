using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Postia.Agents.Agents;
using Postia.Agents.Models;
using Postia.Agents.Tools;
using Postia.Core.Models;
using Postia.Core.Services;

namespace Postia.Agents.Services;

public sealed partial class AgentOrchestrationService : IAgentOrchestrationService
{
	private readonly IChatClient _chatClient;
	private readonly IChatClient _judgeClient;
	private readonly IList<AITool>? _searchTools;
	private readonly IHttpClientFactory _httpClientFactory;
	private readonly WritingIntentConfigService _intentConfigService;
	private readonly ILoggerFactory _loggerFactory;
	private readonly ILogger<AgentOrchestrationService> _logger;

	private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

	// Ask the model for output that matches these schemas instead of relying on prompt wording alone.
	private static readonly ChatResponseFormat FeedbackResponseFormat =
		ChatResponseFormat.ForJsonSchema<AgentFeedbackOutput>(JsonOptions, "agent_feedback");
	private static readonly ChatResponseFormat JudgeResponseFormat =
		ChatResponseFormat.ForJsonSchema<JudgeOutput>(JsonOptions, "judge_result");

	public AgentOrchestrationService(
		IChatClient chatClient,
		[FromKeyedServices(ChatClientKeys.Judge)] IChatClient judgeClient,
		ISearchService searchService,
		IHttpClientFactory httpClientFactory,
		WritingIntentConfigService intentConfigService,
		ILoggerFactory loggerFactory)
	{
		_chatClient = chatClient;
		_judgeClient = judgeClient;
		_searchTools = searchService.IsConfigured ? [TavilySearchTool.Create(searchService)] : null;
		_httpClientFactory = httpClientFactory;
		_intentConfigService = intentConfigService;
		_loggerFactory = loggerFactory;
		_logger = loggerFactory.CreateLogger<AgentOrchestrationService>();
	}

	public async Task<List<FeedbackItem>> RequestFeedbackAsync(
		PostSession session,
		IReadOnlyDictionary<string, string>? providedContent = null,
		CancellationToken ct = default)
	{
		var intentConfig = _intentConfigService.GetConfig(session.UserPreferences.WritingIntent);

		// Only items explicitly dismissed or applied by the user form the "do not repeat" list.
		// Items that were merely replaced by a new batch are removed, not dismissed.
		var allDismissed = session.FeedbackItems
			.Where(f => f.Status is FeedbackStatus.Dismissed or FeedbackStatus.Applied)
			.OrderByDescending(f => f.CreatedUtc)
			.ToList();

		var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
		var deduped = new List<FeedbackItem>();
		foreach (var item in allDismissed)
		{
			var key = NormalizeSummary(item.Summary);
			if (seen.Add(key))
				deduped.Add(item);
		}

		var activeMetaMessages = session.MetaMessages.Where(m => m.IsActive).ToList();

		// Start from what the caller provided, then fetch any other URLs the meta messages mention.
		var referencedContent = providedContent is null
			? new Dictionary<string, string>()
			: new Dictionary<string, string>(providedContent);
		var urls = ExtractUrls(activeMetaMessages)
			.Where(u => !referencedContent.ContainsKey(u))
			.ToList();
		if (urls.Count > 0)
		{
			foreach (var (url, content) in await FetchUrlsAsync(urls, ct))
				referencedContent[url] = content;
		}

		// Detect questions in meta messages for the answering agent.
		var questions = activeMetaMessages
			.Where(m => m.Text.TrimEnd().EndsWith('?'))
			.Select(m => m.Text.Trim())
			.ToList();

		var context = new AgentContext
		{
			MarkupContent = session.MarkupContent,
			ActiveMetaMessages = activeMetaMessages,
			DismissedFeedback = deduped.Take(20).ToList(),
			UserPreferences = session.UserPreferences,
			ReferencedContent = referencedContent,
			Questions = questions
		};

		var contextSection = AgentPromptBuilder.BuildContextSection(context, intentConfig: intentConfig);
		var baseUserPrompt = $"{contextSection}\n\n{AgentPromptBuilder.OutputFormatInstructions}";

		var agentDefinitions = BuildActiveAgents(context.UserPreferences, intentConfig);

		// Add answering agent when there are any active meta messages.
		// The agent itself decides which messages need a response (questions, tasks, etc.)
		// and returns an empty array if none do.
		if (activeMetaMessages.Count > 0)
		{
			agentDefinitions.Add(new AgentDefinition(
				"AnsweringAgent",
				AgentInstructions.Answer,
				FeedbackType.Answer,
					_searchTools));
		}

		// Inject meta instructions and blockquote protection into each agent's system prompt.
		// (Skip meta instruction injection for AnsweringAgent — it has its own "evaluate and respond" section.)
		{
			var metaSuffix = "";
			var commonSuffix = "";

			if (context.ActiveMetaMessages.Count > 0)
			{
				metaSuffix = "\n\n## Author Instructions — YOU MUST FOLLOW THESE\n"
					+ "The author has explicitly provided the following instructions. "
					+ "Any suggestion that conflicts with these must NOT be included in your response:\n"
					+ string.Join("\n", context.ActiveMetaMessages.Select(m => $"- {m.Text}"));
			}

			// Detect blockquotes in the post and add explicit protection.
			if (context.MarkupContent.Contains("\n>") || context.MarkupContent.StartsWith('>'))
			{
				commonSuffix += "\n\nIMPORTANT: The post contains blockquoted text (lines starting with `>`). "
					+ "This is text from an external source the author intentionally quoted. "
					+ "You MUST NOT suggest any changes to blockquoted text. "
					+ "Only analyze and suggest improvements to the author's OWN text outside the blockquotes.";
			}

			if (metaSuffix.Length > 0 || commonSuffix.Length > 0)
			{
				agentDefinitions = agentDefinitions
					.Select(d => d with
					{
						Instructions = d.Instructions
							+ (d.FeedbackType == FeedbackType.Answer ? "" : metaSuffix)
							+ commonSuffix
					})
					.ToList();
			}
		}

		_logger.LogInformation("Running {Count} agents concurrently", agentDefinitions.Count);

		var tasks = agentDefinitions.Select(def =>
		{
			// Build a per-agent user prompt with dismissed items filtered to the agent's type.
			var agentContext = AgentPromptBuilder.BuildContextSection(context, def.FeedbackType, intentConfig);
			var formatInstructions = def.FeedbackType == FeedbackType.Answer
				? AgentPromptBuilder.AnswerOutputFormatInstructions
				: AgentPromptBuilder.OutputFormatInstructions;
			var agentPrompt = $"{agentContext}\n\n{formatInstructions}";
			return RunAgentAsync(def, agentPrompt, ct);
		});
		var results = await Task.WhenAll(tasks);

		var feedbackItems = new List<FeedbackItem>();
		foreach (var (feedbackType, sourceAgent, output) in results)
		{
			if (output?.Suggestions is null) continue;

			foreach (var entry in output.Suggestions)
			{
				feedbackItems.Add(new FeedbackItem
				{
					Type = feedbackType,
					Summary = entry.Summary,
					Details = entry.Details,
					Importance = Math.Clamp(entry.Importance, 0.0, 1.0),
					SourceAgent = sourceAgent,
					RelatedSpan = entry.SpanStartIndex.HasValue && entry.SpanLength.HasValue
						? new TextSpan(entry.SpanStartIndex.Value, entry.SpanLength.Value)
						: null,
					OriginalText = string.IsNullOrWhiteSpace(entry.OriginalText) ? null : entry.OriginalText,
					ReplacementText = string.IsNullOrWhiteSpace(entry.ReplacementText) ? null : entry.ReplacementText
				});
			}
		}

		// Run a judge pass to filter out suggestions that duplicate dismissed items
		// or that violate any explicit author instruction.
		// Answers bypass this filter — they respond to explicit author questions.
		var answers = feedbackItems.Where(f => f.Type == FeedbackType.Answer).ToList();
		var candidates = feedbackItems.Where(f => f.Type != FeedbackType.Answer).ToList();

		bool needsFilter = (context.DismissedFeedback.Count > 0 || context.ActiveMetaMessages.Count > 0)
			&& candidates.Count > 0;
		if (needsFilter)
		{
			candidates = await FilterDismissedAsync(candidates, context.DismissedFeedback, context.ActiveMetaMessages, ct);
		}

		return answers
			.Concat(candidates.OrderByDescending(f => f.Importance))
			.Take(session.UserPreferences.MaxFeedbackItems)
			.ToList();
	}

	private List<AgentDefinition> BuildActiveAgents(UserPreferences prefs, WritingIntentConfig? intentConfig)
	{
		var agents = new List<AgentDefinition>();

		// An agent runs if enabled in BOTH the user preferences AND the intent config (if present).
		bool IsEnabled(FeedbackType type) =>
			prefs.EnabledFeedbackTypes.Contains(type)
			&& (intentConfig?.EnabledAgents.Contains(type) ?? true);

		string GetPrompt(FeedbackType type, string fallback)
		{
			if (intentConfig?.AgentPrompts.TryGetValue(type.ToString(), out var prompt) == true
				&& !string.IsNullOrWhiteSpace(prompt))
				return prompt;
			return fallback;
		}

		if (prefs.EnableFactCheck && IsEnabled(FeedbackType.FactCheck))
		{
			agents.Add(new AgentDefinition(
				"FactCheckAgent",
				GetPrompt(FeedbackType.FactCheck, AgentInstructions.FactCheck),
				FeedbackType.FactCheck,
					_searchTools));
		}

		if (prefs.EnableStyleSuggestions && IsEnabled(FeedbackType.Style))
		{
			agents.Add(new AgentDefinition(
				"StyleAgent",
				GetPrompt(FeedbackType.Style, AgentInstructions.Style),
				FeedbackType.Style));
		}

		if (IsEnabled(FeedbackType.Structure))
		{
			agents.Add(new AgentDefinition(
				"StructureAgent",
				GetPrompt(FeedbackType.Structure, AgentInstructions.Structure),
				FeedbackType.Structure));
		}

		if (IsEnabled(FeedbackType.Terminology))
		{
			agents.Add(new AgentDefinition(
				"TerminologyAgent",
				GetPrompt(FeedbackType.Terminology, AgentInstructions.Terminology),
				FeedbackType.Terminology));
		}

		if (IsEnabled(FeedbackType.General))
		{
			agents.Add(new AgentDefinition(
				"GeneralSuggestionAgent",
				GetPrompt(FeedbackType.General, AgentInstructions.GeneralSuggestion),
				FeedbackType.General));
		}

		return agents;
	}

	private async Task<(FeedbackType Type, string SourceAgent, AgentFeedbackOutput? Output)> RunAgentAsync(
		AgentDefinition def, string userPrompt, CancellationToken ct)
	{
		try
		{
			var messages = new List<ChatMessage>
			{
				new(ChatRole.System, def.Instructions),
				new(ChatRole.User, userPrompt)
			};

			var options = new ChatOptions
			{
				ResponseFormat = FeedbackResponseFormat,
				Tools = def.Tools
			};

			var completion = await _chatClient.GetResponseAsync(messages, options, ct);
			var text = completion.Text ?? string.Empty;
			var json = ExtractJson(text);
			var output = JsonSerializer.Deserialize<AgentFeedbackOutput>(json, JsonOptions);

			_logger.LogInformation("Agent {Agent} returned {Count} suggestions",
				def.Name, output?.Suggestions?.Count ?? 0);

			return (def.FeedbackType, def.Name, output);
		}
		catch (Exception ex)
		{
			_logger.LogWarning(ex, "Agent {Agent} failed", def.Name);
			return (def.FeedbackType, def.Name, null);
		}
	}

	[GeneratedRegex(@"```(?:json)?\s*([\s\S]*?)\s*```")]
	private static partial Regex JsonFenceRegex();

	[GeneratedRegex(@"\[.*?\]", RegexOptions.Singleline)]
	private static partial Regex JsonArrayRegex();

	private static string ExtractJson(string text)
	{
		var match = JsonFenceRegex().Match(text);
		return match.Success ? match.Groups[1].Value.Trim() : text.Trim();
	}

	private static string ExtractJsonArray(string text)
	{
		var fenced = JsonFenceRegex().Match(text);
		if (fenced.Success) return fenced.Groups[1].Value.Trim();
		var arr = JsonArrayRegex().Match(text);
		return arr.Success ? arr.Value.Trim() : text.Trim();
	}

	// Sends a single LLM call that acts as a semantic deduplication judge.
	// It receives all new candidates and all dismissed items, then returns only
	// the candidates that address a genuinely different issue.
	private async Task<List<FeedbackItem>> FilterDismissedAsync(
		List<FeedbackItem> candidates,
		List<FeedbackItem> dismissed,
		List<MetaMessage> metaInstructions,
		CancellationToken ct)
	{
		var dismissedBlock = dismissed.Count > 0
			? string.Join("\n", dismissed.Select((d, i) =>
				$"{i + 1}. [{d.Type}] {d.Summary} — {d.Details}"))
			: "(none)";

		var candidatesBlock = string.Join("\n", candidates.Select((c, i) =>
			$"{i}. [{c.Type}] {c.Summary} — {c.Details}"));

		var metaBlock = metaInstructions.Count > 0
			? "\n\n## Author Instructions — suggestions that violate these must also be excluded:\n"
				+ string.Join("\n", metaInstructions.Select(m => $"- {m.Text}"))
			: string.Empty;

		var prompt = $"""
			You are a deduplication judge for a writing feedback tool.
			The author has dismissed the following suggestions and must NOT see them or anything addressing the same underlying issue, even if worded differently:

			## Dismissed suggestions
			{dismissedBlock}{metaBlock}

			## New candidate suggestions (0-indexed)
			{candidatesBlock}

			Return the 0-based indices of candidates that are ALL of the following:
			1. Genuinely novel — the core issue is NOT already covered by any dismissed suggestion
			2. Compliant — the suggestion does not conflict with any author instruction listed above

			Respond with only a JSON object, e.g.: {"keep": [0, 2, 4]}
			If all candidates should be excluded, respond with: {"keep": []}
			""";

		try
		{
			var messages = new List<ChatMessage> { new(ChatRole.User, prompt) };
			var options = new ChatOptions { ResponseFormat = JudgeResponseFormat };
			var response = await _judgeClient.GetResponseAsync(messages, options, ct);
			// Pulls the first [...] out of the reply, so it handles both {"keep": [...]} and a bare array.
			var raw = ExtractJsonArray(response.Text ?? string.Empty);
			var indices = JsonSerializer.Deserialize<List<int>>(raw, JsonOptions) ?? [];

			_logger.LogInformation("Judge kept {Kept}/{Total} candidates after dismissed filter",
				indices.Count, candidates.Count);

			return indices
				.Where(i => i >= 0 && i < candidates.Count)
				.Select(i => candidates[i])
				.ToList();
		}
		catch (Exception ex)
		{
			_logger.LogWarning(ex, "Judge filter failed, returning all candidates unfiltered");
			return candidates;
		}
	}

	private sealed record AgentDefinition(
		string Name,
		string Instructions,
		FeedbackType FeedbackType,
		IList<AITool>? Tools = null);

	private sealed class JudgeOutput
	{
		public List<int> Keep { get; set; } = [];
	}

	/// <summary>
	/// Strips punctuation and extra whitespace to group near-duplicate summaries.
	/// </summary>
	private static string NormalizeSummary(string summary)
	{
		var cleaned = NormalizeSummaryRegex().Replace(summary, " ").Trim().ToLowerInvariant();
		return cleaned;
	}

	[GeneratedRegex(@"[^\w\s]")]
	private static partial Regex NormalizeSummaryRegex();

	[GeneratedRegex(@"https?://[^\s""<>]+", RegexOptions.IgnoreCase)]
	private static partial Regex UrlRegex();

	/// <summary>
	/// Extracts all HTTP/HTTPS URLs from meta message text.
	/// </summary>
	private static List<string> ExtractUrls(List<MetaMessage> messages)
	{
		var urls = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
		foreach (var msg in messages)
		{
			foreach (Match match in UrlRegex().Matches(msg.Text))
			{
				if (Uri.TryCreate(match.Value, UriKind.Absolute, out var uri) && IsUrlSafe(uri))
					urls.Add(match.Value);
			}
		}
		return [.. urls];
	}

	private static bool IsUrlSafe(Uri uri)
	{
		if (uri.Scheme is not ("http" or "https"))
			return false;
		var host = uri.Host;
		return host is not ("localhost" or "127.0.0.1" or "::1" or "0.0.0.0")
			&& !host.StartsWith("10.")
			&& !host.StartsWith("192.168.")
			&& !host.StartsWith("172.16.")
			&& !host.EndsWith(".local");
	}

	/// <summary>
	/// Fetches content from URLs, extracting useful text from HTML responses.
	/// </summary>
	private async Task<Dictionary<string, string>> FetchUrlsAsync(List<string> urls, CancellationToken ct)
	{
		var results = new Dictionary<string, string>();
		using var client = _httpClientFactory.CreateClient("UrlFetch");
		client.Timeout = TimeSpan.FromSeconds(10);
		client.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (compatible; Postia/1.0)");

		foreach (var url in urls.Take(3)) // Cap at 3 URLs to limit latency
		{
			try
			{
				using var response = await client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct);
				if (!response.IsSuccessStatusCode) continue;

				var contentType = response.Content.Headers.ContentType?.MediaType ?? "";
				if (!contentType.Contains("html") && !contentType.Contains("text"))
					continue;

				var html = await response.Content.ReadAsStringAsync(ct);
				if (html.Length > 100_000)
					html = html[..100_000];

				var extracted = ExtractHtmlContent(html);
				if (!string.IsNullOrWhiteSpace(extracted))
				{
					results[url] = extracted;
					_logger.LogInformation("Fetched content from {Url}: {Length} chars", url, extracted.Length);
				}
			}
			catch (Exception ex)
			{
				_logger.LogWarning(ex, "Failed to fetch URL {Url}", url);
			}
		}

		return results;
	}

	private static string ExtractHtmlContent(string html)
	{
		var parts = new List<string>();

		// Extract <title>
		var titleMatch = Regex.Match(html, @"<title[^>]*>(.*?)</title>", RegexOptions.IgnoreCase | RegexOptions.Singleline);
		if (titleMatch.Success)
			parts.Add($"Title: {WebUtility.HtmlDecode(titleMatch.Groups[1].Value.Trim())}");

		// Extract og:description or twitter:description (both possible attribute orderings)
		var descMatch = Regex.Match(html,
			@"<meta\s+(?:[^>]*?)(?:property|name)\s*=\s*""(?:og:description|twitter:description)""(?:[^>]*?)content\s*=\s*""([^""]*)""",
			RegexOptions.IgnoreCase);
		if (!descMatch.Success)
			descMatch = Regex.Match(html,
				@"<meta\s+(?:[^>]*?)content\s*=\s*""([^""]*)""(?:[^>]*?)(?:property|name)\s*=\s*""(?:og:description|twitter:description)""",
				RegexOptions.IgnoreCase);

		if (descMatch.Success)
			parts.Add($"Content: {WebUtility.HtmlDecode(descMatch.Groups[1].Value.Trim())}");
		else
		{
			// Fallback: meta description
			var metaDesc = Regex.Match(html,
				@"<meta\s+(?:[^>]*?)name\s*=\s*""description""(?:[^>]*?)content\s*=\s*""([^""]*)""",
				RegexOptions.IgnoreCase);
			if (metaDesc.Success)
				parts.Add($"Content: {WebUtility.HtmlDecode(metaDesc.Groups[1].Value.Trim())}");
		}

		// Fallback: extract visible body text when meta tags yield little content
		var metaContentLength = parts.Sum(p => p.Length);
		if (metaContentLength < 100)
		{
			var bodyText = ExtractVisibleText(html);
			if (bodyText.Length > 0)
				parts.Add($"Page text: {bodyText}");
		}

		return string.Join("\n", parts);
	}

	/// <summary>
	/// Strips HTML tags, scripts, and styles to extract visible text from the page body.
	/// </summary>
	private static string ExtractVisibleText(string html)
	{
		// Remove script, style, noscript, svg, and head blocks entirely
		var cleaned = Regex.Replace(html, @"<(script|style|noscript|svg|head)[^>]*>[\s\S]*?</\1>", "",
			RegexOptions.IgnoreCase);

		// Remove all HTML tags
		cleaned = Regex.Replace(cleaned, @"<[^>]+>", " ");

		// Decode HTML entities
		cleaned = WebUtility.HtmlDecode(cleaned);

		// Collapse whitespace
		cleaned = Regex.Replace(cleaned, @"\s+", " ").Trim();

		// Truncate to a reasonable size for the LLM prompt
		const int maxLength = 3000;
		if (cleaned.Length > maxLength)
			cleaned = cleaned[..maxLength] + "...";

		return cleaned;
	}
}
