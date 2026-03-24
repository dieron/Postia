using Postia.Core.Models;

namespace Postia.Agents.Models;

public sealed class WritingIntentConfig
{
	public WritingIntent Intent { get; set; }
	public string Label { get; set; } = string.Empty;
	public string Description { get; set; } = string.Empty;
	public string ContentSectionLabel { get; set; } = "Content (Markdown)";
	public HashSet<FeedbackType> EnabledAgents { get; set; } = [];
	public Dictionary<string, string> AgentPrompts { get; set; } = [];
}
