using Postia.Core.Models;

namespace Postia.Core.Services;

public interface IApiTokenStore
{
	/// <summary>Creates a token and returns it with its secret, which is never retrievable again.</summary>
	Task<(ApiToken Token, string Secret)> CreateAsync(string ownerEmail, string name);

	Task<IReadOnlyList<ApiToken>> ListAsync(string ownerEmail);

	/// <summary>Deletes the owner's token; returns false when it does not exist or belongs to someone else.</summary>
	Task<bool> RevokeAsync(string ownerEmail, string tokenId);

	/// <summary>Returns the token whose secret this is, or null. Records when it was last used.</summary>
	Task<ApiToken?> ValidateAsync(string secret);
}
