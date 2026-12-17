using System.Security.Claims;
using Microsoft.AspNetCore.Mvc;
using Postia.Agents.Services;
using Postia.Core.Models;

namespace Postia.Web.Api;

/// <summary>
/// The JSON API the browser extension calls. Requests are stateless: nothing is saved as a post,
/// and the caller sends back whatever the author dismissed or applied so it isn't suggested again.
/// </summary>
public static class ApiEndpoints
{
	public const int MaxBodyBytes = 1_000_000;
	public const int MaxTextLength = 50_000;
	public const int MaxInstructions = 20;
	public const int MaxInstructionLength = 2_000;
	public const int MaxDismissed = 50;
	public const int MaxPageTitleLength = 300;
	public const int MaxPageUrlLength = 2_048;
	public const int MaxItemsLimit = 20;

	// Rendered page text can be long (a whole inbox, a comment thread); the agents only need the gist.
	public const int PageTextBudget = 8_000;

	public static IEndpointRouteBuilder MapPostiaApi(this IEndpointRouteBuilder app)
	{
		var api = app.MapGroup("/api/v1").RequireAuthorization(ApiAccess.Policy);

		// Lets the extension's settings page check the server address and token.
		api.MapGet("/me", (ClaimsPrincipal user, AccessSettings access) => new MeResponse(
			access.AuthEnabled,
			user.FindFirstValue(ClaimTypes.Email),
			user.FindFirstValue(ApiAccess.TokenNameClaim)));

		api.MapGet("/intents", (WritingIntentConfigService intents) => intents.GetAllConfigs()
			.Select(c => new IntentResponse(c.Intent.ToString(), c.Label, c.Description)));

		api.MapPost("/feedback", RequestFeedbackAsync)
			.RequireRateLimiting(ApiAccess.FeedbackRateLimit)
			.WithMetadata(new RequestSizeLimitAttribute(MaxBodyBytes));

		return app;
	}

	private static async Task<IResult> RequestFeedbackAsync(
		FeedbackRequest request,
		HttpContext httpContext,
		ClaimsPrincipal user,
		ILoggerFactory loggerFactory,
		CancellationToken ct)
	{
		// The orchestrator is resolved only after validation: building it creates the LLM clients,
		// and a bad request should get its 400 even on a server without an LLM key.
		var errors = new Dictionary<string, string[]>();
		void Error(string field, string message) => errors[field] = [message];

		var text = request.Text ?? "";
		if (string.IsNullOrWhiteSpace(text))
			Error("text", "Send the text to review.");
		else if (text.Length > MaxTextLength)
			Error("text", $"The text can be at most {MaxTextLength} characters.");

		var intent = WritingIntent.BlogPost;
		if (!string.IsNullOrWhiteSpace(request.Intent) && !TryParseName(request.Intent, out intent))
			Error("intent", $"Unknown writing mode '{request.Intent}'. GET /api/v1/intents lists them.");

		var instructions = (request.Instructions ?? [])
			.Where(i => !string.IsNullOrWhiteSpace(i))
			.Select(i => i.Trim())
			.ToList();
		if (instructions.Count > MaxInstructions)
			Error("instructions", $"Send at most {MaxInstructions} instructions.");
		else if (instructions.Any(i => i.Length > MaxInstructionLength))
			Error("instructions", $"Each instruction can be at most {MaxInstructionLength} characters.");

		var dismissed = request.Dismissed ?? [];
		if (dismissed.Count > MaxDismissed)
			Error("dismissed", $"Send at most {MaxDismissed} dismissed suggestions.");
		for (var i = 0; i < dismissed.Count && i < MaxDismissed; i++)
		{
			if (string.IsNullOrWhiteSpace(dismissed[i].Summary))
				Error($"dismissed[{i}].summary", "Each dismissed suggestion needs its summary.");
			else if (!string.IsNullOrWhiteSpace(dismissed[i].Type) && !TryParseName<FeedbackType>(dismissed[i].Type!, out _))
				Error($"dismissed[{i}].type", $"Unknown feedback type '{dismissed[i].Type}'.");
		}

		var maxItems = request.MaxItems ?? new UserPreferences().MaxFeedbackItems;
		if (maxItems is < 1 or > MaxItemsLimit)
			Error("maxItems", $"maxItems must be between 1 and {MaxItemsLimit}.");

		var page = request.Page;
		Uri? pageUri = null;
		if (!string.IsNullOrWhiteSpace(page?.Url)
			&& (page.Url.Length > MaxPageUrlLength
				|| !Uri.TryCreate(page.Url, UriKind.Absolute, out pageUri)
				|| pageUri.Scheme is not ("http" or "https")))
			Error("page.url", "page.url must be an absolute http or https address.");
		if (page?.Title?.Length > MaxPageTitleLength)
			Error("page.title", $"page.title can be at most {MaxPageTitleLength} characters.");

		if (errors.Count > 0)
			return Results.ValidationProblem(errors);

		var session = new PostSession
		{
			Title = page?.Title?.Trim() ?? "",
			MarkupContent = text,
			MetaMessages = instructions.Select(i => new MetaMessage { Text = i }).ToList(),
			FeedbackItems = dismissed.Select(d => new FeedbackItem
			{
				Type = TryParseName<FeedbackType>(d.Type ?? "", out var type) ? type : FeedbackType.General,
				Summary = d.Summary!.Trim(),
				Details = d.Details?.Trim() ?? "",
				Status = d.Applied ? FeedbackStatus.Applied : FeedbackStatus.Dismissed
			}).ToList(),
			UserPreferences = new UserPreferences { WritingIntent = intent, MaxFeedbackItems = maxItems }
		};

		var providedContent = BuildPageContent(page, pageUri);

		loggerFactory.CreateLogger(typeof(ApiEndpoints)).LogInformation(
			"API feedback request from token {TokenId}: {Chars} chars, mode {Intent}, {Instructions} instructions, page context {HasPage}",
			user.FindFirstValue(ApiAccess.TokenIdClaim) ?? "(auth off)", text.Length, intent, instructions.Count, providedContent is not null);

		var orchestrator = httpContext.RequestServices.GetRequiredService<IAgentOrchestrationService>();
		var items = await orchestrator.RequestFeedbackAsync(session, providedContent, ct);
		return Results.Ok(new FeedbackResponse(items.Select(ToDto).ToList()));
	}

	private static Dictionary<string, string>? BuildPageContent(PageContext? page, Uri? pageUri)
	{
		var title = page?.Title?.Trim();
		var pageText = page?.Text?.Trim();
		if (string.IsNullOrEmpty(title) && string.IsNullOrEmpty(pageText))
			return null;

		if (pageText?.Length > PageTextBudget)
			pageText = pageText[..PageTextBudget] + "…";

		var content = "The page the author is writing on, as their browser shows it."
			+ (string.IsNullOrEmpty(title) ? "" : $"\nTitle: {title}")
			+ (string.IsNullOrEmpty(pageText) ? "" : $"\nPage text: {pageText}");

		// Keyed by the URL as sent, so a meta message mentioning the same URL doesn't fetch it again.
		return new Dictionary<string, string> { [pageUri is null ? "Current page" : page!.Url!] = content };
	}

	private static FeedbackItemDto ToDto(FeedbackItem item) => new(
		item.Id,
		item.Type.ToString(),
		item.Summary,
		item.Details,
		item.Importance,
		item.SourceAgent,
		item.OriginalText,
		item.ReplacementText,
		item.RelatedSpan is { } span ? new SpanDto(span.StartIndex, span.Length) : null);

	/// <summary>Matches enum names case-insensitively and ignores dashes, so "social-media-post" works too.</summary>
	private static bool TryParseName<T>(string value, out T result) where T : struct, Enum
	{
		var normalized = value.Replace("-", "").Replace("_", "").Replace(" ", "");
		foreach (var name in Enum.GetNames<T>())
		{
			if (string.Equals(name, normalized, StringComparison.OrdinalIgnoreCase))
			{
				result = Enum.Parse<T>(name);
				return true;
			}
		}
		result = default;
		return false;
	}
}

public sealed record FeedbackRequest(
	string? Text,
	string? Intent,
	List<string>? Instructions,
	PageContext? Page,
	List<DismissedSuggestion>? Dismissed,
	int? MaxItems);

/// <summary>The page the author is on, as the extension captured it.</summary>
public sealed record PageContext(string? Url, string? Title, string? Text);

public sealed record DismissedSuggestion(string? Type, string? Summary, string? Details, bool Applied);

public sealed record FeedbackResponse(IReadOnlyList<FeedbackItemDto> Items);

/// <summary>
/// One suggestion. Apply it by replacing OriginalText with ReplacementText; Span, when present,
/// is a character range in the text as sent.
/// </summary>
public sealed record FeedbackItemDto(
	Guid Id,
	string Type,
	string Summary,
	string Details,
	double Importance,
	string SourceAgent,
	string? OriginalText,
	string? ReplacementText,
	SpanDto? Span);

public sealed record SpanDto(int Start, int Length);

public sealed record IntentResponse(string Intent, string Label, string Description);

public sealed record MeResponse(bool AuthEnabled, string? Email, string? TokenName);
