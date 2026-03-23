namespace Postia.Core.Models;

public class PostSession
{
	public Guid Id { get; set; } = Guid.NewGuid();
	public string ShortId { get; set; } = string.Empty;
	public string Title { get; set; } = string.Empty;
	public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;
	public DateTime LastUpdatedUtc { get; set; } = DateTime.UtcNow;
	public string MarkupContent { get; set; } = string.Empty;
	public List<MetaMessage> MetaMessages { get; set; } = [];
	public List<FeedbackItem> FeedbackItems { get; set; } = [];
	public UserPreferences UserPreferences { get; set; } = new();
}
