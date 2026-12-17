namespace Postia.Web.Api;

/// <summary>Names shared by the API's authentication, authorization and rate limiting.</summary>
public static class ApiAccess
{
	public const string Scheme = "ApiToken";
	public const string Policy = "Api";
	public const string FeedbackRateLimit = "api-feedback";

	public const string TokenIdClaim = "postia:token_id";
	public const string TokenNameClaim = "postia:token_name";

	public static bool IsApiRequest(HttpContext context) =>
		context.Request.Path.StartsWithSegments("/api");
}

/// <summary>Who may use Postia: the Auth:Enabled switch and the Auth:AllowedEmails list.</summary>
public sealed class AccessSettings(bool authEnabled, IEnumerable<string> allowedEmails)
{
	private readonly HashSet<string> _allowedEmails = new(
		allowedEmails.Select(e => e.Trim()).Where(e => e.Length > 0),
		StringComparer.OrdinalIgnoreCase);

	public bool AuthEnabled { get; } = authEnabled;

	public bool IsAllowed(string? email) =>
		!string.IsNullOrWhiteSpace(email) && _allowedEmails.Contains(email.Trim());
}
