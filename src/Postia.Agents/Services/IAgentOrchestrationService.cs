using Postia.Core.Models;

namespace Postia.Agents.Services;

public interface IAgentOrchestrationService
{
	Task<List<FeedbackItem>> RequestFeedbackAsync(PostSession session, CancellationToken ct = default);
}
