namespace Postia.Core.Services;

public interface ISearchService
{
	Task<SearchResult> SearchAsync(string query, CancellationToken ct = default);
}
