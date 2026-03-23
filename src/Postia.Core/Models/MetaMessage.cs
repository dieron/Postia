namespace Postia.Core.Models;

public class MetaMessage
{
	public Guid Id { get; set; } = Guid.NewGuid();
	public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;
	public string Text { get; set; } = string.Empty;
	public bool IsActive { get; set; } = true;
}
