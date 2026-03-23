namespace Postia.Core.Models;

public class PostSessionSummary
{
	public string ShortId { get; set; } = string.Empty;
	public string Title { get; set; } = string.Empty;
	public DateTime CreatedUtc { get; set; }
	public DateTime LastUpdatedUtc { get; set; }
}
