using Postia.Core.Models;

namespace Postia.Agents.Services;

public interface IAgentOrchestrationService
{
	/// <param name="providedContent">
	/// Reference material the caller already has, keyed by source (usually a URL), such as the text
	/// of the page the browser extension runs on. URLs listed here are not fetched again.
	/// </param>
	Task<List<FeedbackItem>> RequestFeedbackAsync(
		PostSession session,
		IReadOnlyDictionary<string, string>? providedContent = null,
		CancellationToken ct = default);
}
