using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using Postia.Core.Models;

namespace Postia.Core.Services;

public partial class FilePostSessionService : IPostSessionService
{
	private readonly string _postsFolder;
	private readonly ConcurrentDictionary<string, SemaphoreSlim> _locks = new();

	private static readonly JsonSerializerOptions JsonOptions = new()
	{
		PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
		WriteIndented = true
	};

	public FilePostSessionService(string postsFolder)
	{
		_postsFolder = postsFolder;
		Directory.CreateDirectory(_postsFolder);
	}

	public async Task<PostSession> CreateAsync(string title, string? shortId = null, WritingIntent intent = WritingIntent.BlogPost)
	{
		if (string.IsNullOrWhiteSpace(shortId))
		{
			shortId = GenerateShortId();
		}
		else
		{
			ValidateSlug(shortId);
			if (await SlugExistsAsync(shortId))
				throw new InvalidOperationException($"Slug '{shortId}' already exists.");
		}

		var session = new PostSession
		{
			ShortId = shortId,
			Title = title,
			CreatedUtc = DateTime.UtcNow,
			LastUpdatedUtc = DateTime.UtcNow,
			UserPreferences = new UserPreferences { WritingIntent = intent }
		};

		await SaveInternalAsync(session);
		return session;
	}

	public async Task<PostSession?> LoadAsync(string shortId)
	{
		var path = GetFilePath(shortId);
		if (!File.Exists(path))
			return null;

		var semaphore = GetLock(shortId);
		await semaphore.WaitAsync();
		try
		{
			var json = await File.ReadAllTextAsync(path);
			return JsonSerializer.Deserialize<PostSession>(json, JsonOptions);
		}
		finally
		{
			semaphore.Release();
		}
	}

	public async Task SaveAsync(PostSession session)
	{
		session.LastUpdatedUtc = DateTime.UtcNow;
		await SaveInternalAsync(session);
	}

	public Task<bool> SlugExistsAsync(string shortId)
	{
		return Task.FromResult(File.Exists(GetFilePath(shortId)));
	}

	public Task<List<PostSessionSummary>> ListAsync()
	{
		var summaries = new List<PostSessionSummary>();

		if (!Directory.Exists(_postsFolder))
			return Task.FromResult(summaries);

		foreach (var file in Directory.EnumerateFiles(_postsFolder, "*.json"))
		{
			try
			{
				var json = File.ReadAllText(file);
				var session = JsonSerializer.Deserialize<PostSession>(json, JsonOptions);
				if (session is not null)
				{
					summaries.Add(new PostSessionSummary
					{
						ShortId = session.ShortId,
						Title = session.Title,
						CreatedUtc = session.CreatedUtc,
						LastUpdatedUtc = session.LastUpdatedUtc
					});
				}
			}
			catch (JsonException)
			{
				// Skip corrupted files
			}
		}

		return Task.FromResult(summaries.OrderByDescending(s => s.LastUpdatedUtc).ToList());
	}

	private async Task SaveInternalAsync(PostSession session)
	{
		var semaphore = GetLock(session.ShortId);
		await semaphore.WaitAsync();
		try
		{
			var json = JsonSerializer.Serialize(session, JsonOptions);
			await File.WriteAllTextAsync(GetFilePath(session.ShortId), json);
		}
		finally
		{
			semaphore.Release();
		}
	}

	private string GetFilePath(string shortId) => Path.Combine(_postsFolder, $"{shortId}.json");

	private SemaphoreSlim GetLock(string shortId) => _locks.GetOrAdd(shortId, _ => new SemaphoreSlim(1, 1));

	private static string GenerateShortId()
	{
		const string chars = "abcdefghijklmnopqrstuvwxyz0123456789";
		Span<byte> bytes = stackalloc byte[8];
		RandomNumberGenerator.Fill(bytes);
		return string.Create(8, bytes.ToArray(), static (span, state) =>
		{
			const string c = "abcdefghijklmnopqrstuvwxyz0123456789";
			for (int i = 0; i < span.Length; i++)
				span[i] = c[state[i] % c.Length];
		});
	}

	private static void ValidateSlug(string slug)
	{
		if (slug.Length > 64)
			throw new ArgumentException("Slug must be at most 64 characters.");
		if (!SlugPattern().IsMatch(slug))
			throw new ArgumentException("Slug must contain only alphanumeric characters and hyphens.");
	}

	[GeneratedRegex(@"^[a-zA-Z0-9\-]+$")]
	private static partial Regex SlugPattern();
}
