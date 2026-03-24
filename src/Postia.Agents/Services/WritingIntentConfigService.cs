using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Logging;
using Postia.Agents.Models;
using Postia.Core.Models;

namespace Postia.Agents.Services;

public sealed class WritingIntentConfigService
{
	private readonly Dictionary<WritingIntent, WritingIntentConfig> _configs = [];
	private readonly ILogger<WritingIntentConfigService> _logger;
	private readonly string _configDir;

	private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
	{
		Converters = { new JsonStringEnumConverter() },
		ReadCommentHandling = JsonCommentHandling.Skip,
		AllowTrailingCommas = true
	};

	public WritingIntentConfigService(string configDir, ILogger<WritingIntentConfigService> logger)
	{
		_configDir = configDir;
		_logger = logger;
		LoadAll();
	}

	public WritingIntentConfig? GetConfig(WritingIntent intent)
	{
		return _configs.GetValueOrDefault(intent);
	}

	public IReadOnlyList<WritingIntentConfig> GetAllConfigs()
	{
		return _configs.Values.OrderBy(c => c.Intent).ToList();
	}

	public void Reload()
	{
		_configs.Clear();
		LoadAll();
	}

	private void LoadAll()
	{
		if (!Directory.Exists(_configDir))
		{
			_logger.LogWarning("Intent config directory not found: {Dir}", _configDir);
			return;
		}

		foreach (var file in Directory.EnumerateFiles(_configDir, "*.json"))
		{
			try
			{
				var json = File.ReadAllText(file);
				var config = JsonSerializer.Deserialize<WritingIntentConfig>(json, JsonOptions);
				if (config is not null)
				{
					_configs[config.Intent] = config;
					_logger.LogDebug("Loaded intent config: {Intent} from {File}", config.Intent, Path.GetFileName(file));
				}
			}
			catch (Exception ex)
			{
				_logger.LogWarning(ex, "Failed to load intent config: {File}", file);
			}
		}

		_logger.LogInformation("Loaded {Count} writing intent configs", _configs.Count);
	}
}
