using Postia.Core.Models;

namespace Postia.Core.Services;

public interface IPostSessionService
{
	Task<PostSession> CreateAsync(string title, string? shortId = null, WritingIntent intent = WritingIntent.BlogPost);
	Task<PostSession?> LoadAsync(string shortId);
	Task SaveAsync(PostSession session);
	Task<bool> SlugExistsAsync(string shortId);
	Task<List<PostSessionSummary>> ListAsync();
}
