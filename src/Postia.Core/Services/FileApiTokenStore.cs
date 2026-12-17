using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Postia.Core.Models;

namespace Postia.Core.Services;

/// <summary>
/// Keeps API tokens in one JSON file. Tokens are few and read often, so the file is loaded
/// once and held in memory; every change rewrites it.
/// </summary>
public sealed class FileApiTokenStore : IApiTokenStore
{
	public const string SecretPrefix = "postia_";
	public const int MaxNameLength = 60;
	public const int MaxTokensPerOwner = 20;

	// Recording every use would rewrite the file on every request; this is precise enough to spot stale tokens.
	private static readonly TimeSpan LastUsedResolution = TimeSpan.FromMinutes(5);

	private static readonly JsonSerializerOptions JsonOptions = new()
	{
		PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
		WriteIndented = true
	};

	private readonly string _filePath;
	private readonly SemaphoreSlim _lock = new(1, 1);
	private List<ApiToken>? _tokens;

	public FileApiTokenStore(string filePath)
	{
		_filePath = filePath;
		var dir = Path.GetDirectoryName(Path.GetFullPath(filePath));
		if (!string.IsNullOrEmpty(dir))
			Directory.CreateDirectory(dir);
	}

	public async Task<(ApiToken Token, string Secret)> CreateAsync(string ownerEmail, string name)
	{
		ownerEmail = ownerEmail.Trim();
		name = name.Trim();
		if (ownerEmail.Length == 0)
			throw new ArgumentException("A token needs an owner.", nameof(ownerEmail));
		if (name.Length == 0)
			throw new ArgumentException("Give the token a name.", nameof(name));
		if (name.Length > MaxNameLength)
			throw new ArgumentException($"The name can be at most {MaxNameLength} characters.", nameof(name));

		var secret = SecretPrefix + Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32));
		var token = new ApiToken
		{
			Id = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(4)),
			Name = name,
			OwnerEmail = ownerEmail,
			TokenHash = Hash(secret),
			Prefix = secret[..(SecretPrefix.Length + 4)],
			CreatedUtc = DateTime.UtcNow
		};

		await _lock.WaitAsync();
		try
		{
			var tokens = await LoadAsync();
			if (tokens.Count(t => IsOwner(t, ownerEmail)) >= MaxTokensPerOwner)
				throw new InvalidOperationException($"You can have at most {MaxTokensPerOwner} tokens. Revoke one first.");

			tokens.Add(token);
			await SaveAsync(tokens);
		}
		finally
		{
			_lock.Release();
		}

		return (Clone(token), secret);
	}

	public async Task<IReadOnlyList<ApiToken>> ListAsync(string ownerEmail)
	{
		await _lock.WaitAsync();
		try
		{
			var tokens = await LoadAsync();
			return tokens
				.Where(t => IsOwner(t, ownerEmail.Trim()))
				.OrderByDescending(t => t.CreatedUtc)
				.Select(Clone)
				.ToList();
		}
		finally
		{
			_lock.Release();
		}
	}

	public async Task<bool> RevokeAsync(string ownerEmail, string tokenId)
	{
		await _lock.WaitAsync();
		try
		{
			var tokens = await LoadAsync();
			var removed = tokens.RemoveAll(t => t.Id == tokenId && IsOwner(t, ownerEmail.Trim()));
			if (removed == 0)
				return false;

			await SaveAsync(tokens);
			return true;
		}
		finally
		{
			_lock.Release();
		}
	}

	public async Task<ApiToken?> ValidateAsync(string secret)
	{
		if (!secret.StartsWith(SecretPrefix, StringComparison.Ordinal))
			return null;

		var hash = Convert.FromHexString(Hash(secret));

		await _lock.WaitAsync();
		try
		{
			var tokens = await LoadAsync();
			ApiToken? match = null;
			foreach (var token in tokens)
			{
				if (CryptographicOperations.FixedTimeEquals(hash, Convert.FromHexString(token.TokenHash)))
					match = token;
			}

			if (match is null)
				return null;

			var now = DateTime.UtcNow;
			if (match.LastUsedUtc is null || now - match.LastUsedUtc > LastUsedResolution)
			{
				match.LastUsedUtc = now;
				await SaveAsync(tokens);
			}

			return Clone(match);
		}
		finally
		{
			_lock.Release();
		}
	}

	// Callers hold _lock.
	private async Task<List<ApiToken>> LoadAsync()
	{
		if (_tokens is not null)
			return _tokens;

		if (!File.Exists(_filePath))
			return _tokens = [];

		var json = await File.ReadAllTextAsync(_filePath);
		try
		{
			_tokens = JsonSerializer.Deserialize<List<ApiToken>>(json, JsonOptions) ?? [];
		}
		catch (JsonException ex)
		{
			// Don't start over with an empty list: the next save would silently delete every token.
			throw new InvalidDataException($"The API token file '{_filePath}' is not valid JSON.", ex);
		}
		return _tokens;
	}

	// Callers hold _lock. Writes a temp file and swaps it in, so a crash never leaves half a file.
	private async Task SaveAsync(List<ApiToken> tokens)
	{
		var tempPath = _filePath + ".tmp";
		await File.WriteAllTextAsync(tempPath, JsonSerializer.Serialize(tokens, JsonOptions));
		File.Move(tempPath, _filePath, overwrite: true);
	}

	private static bool IsOwner(ApiToken token, string email) =>
		string.Equals(token.OwnerEmail, email, StringComparison.OrdinalIgnoreCase);

	private static string Hash(string secret) =>
		Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(secret)));

	// Hand out copies so callers can't change the cached list behind the lock.
	private static ApiToken Clone(ApiToken t) => new()
	{
		Id = t.Id,
		Name = t.Name,
		OwnerEmail = t.OwnerEmail,
		TokenHash = t.TokenHash,
		Prefix = t.Prefix,
		CreatedUtc = t.CreatedUtc,
		LastUsedUtc = t.LastUsedUtc
	};
}
