namespace Postia.Core.Services;

public class SearchResult
{
	public List<SearchResultItem> Items { get; set; } = [];
}

public class SearchResultItem
{
	public string Title { get; set; } = string.Empty;
	public string Url { get; set; } = string.Empty;
	public string Snippet { get; set; } = string.Empty;
	public double Relevance { get; set; }
}
