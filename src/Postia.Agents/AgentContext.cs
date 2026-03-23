using Postia.Core.Models;

namespace Postia.Agents;

public record AgentContext
{
	public required string MarkupContent { get; init; }
	public required List<MetaMessage> ActiveMetaMessages { get; init; }
	public required List<FeedbackItem> DismissedFeedback { get; init; }
	public required UserPreferences UserPreferences { get; init; }
	public Dictionary<string, string> ReferencedContent { get; init; } = [];
	public List<string> Questions { get; init; } = [];
}
