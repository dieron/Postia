namespace Postia.Core.Services;

public interface ISearchService
{
	/// <summary>False when the backing service has no credentials, so callers can skip offering search.</summary>
	bool IsConfigured => true;

	Task<SearchResult> SearchAsync(string query, CancellationToken ct = default);
}
