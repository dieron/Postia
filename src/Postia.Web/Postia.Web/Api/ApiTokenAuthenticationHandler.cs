using System.Security.Claims;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Options;
using Postia.Core.Services;

namespace Postia.Web.Api;

/// <summary>
/// Authenticates API calls that carry "Authorization: Bearer postia_…". A token stops working
/// when it is revoked or when its owner is removed from Auth:AllowedEmails.
/// </summary>
public sealed class ApiTokenAuthenticationHandler(
	IOptionsMonitor<AuthenticationSchemeOptions> options,
	ILoggerFactory logger,
	UrlEncoder encoder,
	IApiTokenStore tokenStore,
	AccessSettings access)
	: AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
	private const string BearerPrefix = "Bearer ";

	protected override async Task<AuthenticateResult> HandleAuthenticateAsync()
	{
		string? header = Request.Headers.Authorization;
		if (string.IsNullOrEmpty(header) || !header.StartsWith(BearerPrefix, StringComparison.OrdinalIgnoreCase))
			return AuthenticateResult.NoResult();

		var token = await tokenStore.ValidateAsync(header[BearerPrefix.Length..].Trim());
		if (token is null)
			return AuthenticateResult.Fail("The API token is not valid. It may have been revoked.");

		if (!access.IsAllowed(token.OwnerEmail))
			return AuthenticateResult.Fail("The owner of this API token is no longer allowed to use Postia.");

		var identity = new ClaimsIdentity(
		[
			new Claim(ClaimTypes.NameIdentifier, token.OwnerEmail),
			new Claim(ClaimTypes.Name, token.OwnerEmail),
			new Claim(ClaimTypes.Email, token.OwnerEmail),
			new Claim(ApiAccess.TokenIdClaim, token.Id),
			new Claim(ApiAccess.TokenNameClaim, token.Name)
		], Scheme.Name);

		return AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), Scheme.Name));
	}

	protected override async Task HandleChallengeAsync(AuthenticationProperties properties)
	{
		var result = await HandleAuthenticateOnceSafeAsync();
		Response.Headers.WWWAuthenticate = result.Failure is null ? "Bearer" : "Bearer error=\"invalid_token\"";

		await Results.Problem(
			statusCode: StatusCodes.Status401Unauthorized,
			title: "Unauthorized",
			detail: result.Failure?.Message
				?? "Send an API token in the Authorization header: \"Bearer postia_…\". Create one under API tokens in Postia.")
			.ExecuteAsync(Context);
	}
}
