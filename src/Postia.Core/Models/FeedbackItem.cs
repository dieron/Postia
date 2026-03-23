namespace Postia.Core.Models;

public class FeedbackItem
{
	public Guid Id { get; set; } = Guid.NewGuid();
	public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;
	public FeedbackType Type { get; set; }
	public string Summary { get; set; } = string.Empty;
	public string Details { get; set; } = string.Empty;
	public double Importance { get; set; }
	public FeedbackStatus Status { get; set; } = FeedbackStatus.Active;
	public string SourceAgent { get; set; } = string.Empty;
	public TextSpan? RelatedSpan { get; set; }
	public string? OriginalText { get; set; }
	public string? ReplacementText { get; set; }

	[System.Text.Json.Serialization.JsonIgnore]
	public bool HasReplacement =>
		!string.IsNullOrEmpty(OriginalText) && !string.IsNullOrEmpty(ReplacementText);
}
