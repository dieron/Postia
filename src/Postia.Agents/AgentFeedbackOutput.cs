namespace Postia.Agents;

/// <summary>
/// Structured output expected from each specialized agent.
/// The agent returns a list of these, which are then mapped to FeedbackItem objects.
/// </summary>
public class AgentFeedbackOutput
{
	public List<AgentFeedbackEntry> Suggestions { get; set; } = [];
}

public class AgentFeedbackEntry
{
	public string Summary { get; set; } = string.Empty;
	public string Details { get; set; } = string.Empty;
	public double Importance { get; set; }
	public int? SpanStartIndex { get; set; }
	public int? SpanLength { get; set; }
	public string? OriginalText { get; set; }
	public string? ReplacementText { get; set; }
}
