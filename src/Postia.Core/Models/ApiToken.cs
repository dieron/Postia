namespace Postia.Core.Models;

/// <summary>
/// A personal access token for the HTTP API (used by the browser extension).
/// Only a SHA-256 hash of the secret is stored; the secret is shown once at creation.
/// </summary>
public class ApiToken
{
	public string Id { get; set; } = string.Empty;
	public string Name { get; set; } = string.Empty;
	public string OwnerEmail { get; set; } = string.Empty;
	public string TokenHash { get; set; } = string.Empty;

	/// <summary>The first characters of the secret, so the owner can tell tokens apart.</summary>
	public string Prefix { get; set; } = string.Empty;

	public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;
	public DateTime? LastUsedUtc { get; set; }
}
