using CopilotOllamaBridge.Models;
using Microsoft.Data.Sqlite;
using System.Globalization;

namespace CopilotOllamaBridge.Services;

public sealed class DatabaseService
{
    private readonly string _connectionString;

    public DatabaseService()
    {
        var directory = AppContext.BaseDirectory;
        Directory.CreateDirectory(directory);
        _connectionString = $"Data Source={Path.Combine(directory, "bridge.db")};Cache=Shared";
    }

    public async Task InitializeAsync()
    {
        await using var connection = new SqliteConnection(_connectionString);
        await connection.OpenAsync();
        var command = connection.CreateCommand();
        command.CommandText = """
            PRAGMA foreign_keys = ON;
            CREATE TABLE IF NOT EXISTS providers (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                name TEXT NOT NULL,
                protocol TEXT NOT NULL,
                base_url TEXT NOT NULL,
                api_key TEXT NOT NULL,
                anthropic_version TEXT NOT NULL,
                is_enabled INTEGER NOT NULL
            );
            CREATE TABLE IF NOT EXISTS models (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                provider_id INTEGER NOT NULL,
                public_name TEXT NOT NULL UNIQUE,
                upstream_name TEXT NOT NULL,
                is_enabled INTEGER NOT NULL,
                supports_tools INTEGER NOT NULL DEFAULT 0,
                supports_vision INTEGER NOT NULL DEFAULT 0,
                context_length INTEGER NOT NULL DEFAULT 1000000,
                max_output_tokens INTEGER NOT NULL DEFAULT 8192,
                FOREIGN KEY(provider_id) REFERENCES providers(id) ON DELETE CASCADE
            );
            CREATE TABLE IF NOT EXISTS settings (key TEXT PRIMARY KEY, value TEXT NOT NULL);
            """;
        await command.ExecuteNonQueryAsync();
        await AddColumnIfMissingAsync(connection, "models", "supports_tools", "INTEGER NOT NULL DEFAULT 0");
        await AddColumnIfMissingAsync(connection, "models", "supports_vision", "INTEGER NOT NULL DEFAULT 0");
        await AddColumnIfMissingAsync(connection, "models", "context_length", "INTEGER NOT NULL DEFAULT 1000000");
        await AddColumnIfMissingAsync(connection, "models", "max_output_tokens", "INTEGER NOT NULL DEFAULT 8192");
    }

    public async Task<List<ProviderConfig>> GetProvidersAsync()
    {
        var result = new List<ProviderConfig>();
        await using var connection = new SqliteConnection(_connectionString);
        await connection.OpenAsync();
        var command = connection.CreateCommand();
        command.CommandText = "SELECT id,name,protocol,base_url,api_key,is_enabled FROM providers ORDER BY id";
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            result.Add(new ProviderConfig
            {
                Id = reader.GetInt64(0), Name = reader.GetString(1), Protocol = ProviderConfig.NormalizeProtocol(reader.GetString(2)),
                BaseUrl = reader.GetString(3), ApiKey = reader.GetString(4), IsEnabled = reader.GetBoolean(5)
            });
        }
        return result;
    }

    public async Task SaveProviderAsync(ProviderConfig provider)
    {
        await using var connection = new SqliteConnection(_connectionString);
        await connection.OpenAsync();
        var command = connection.CreateCommand();
        command.CommandText = provider.Id == 0
            ? "INSERT INTO providers(name,protocol,base_url,api_key,anthropic_version,is_enabled) VALUES($name,$protocol,$url,$key,$version,$enabled); SELECT last_insert_rowid();"
            : "UPDATE providers SET name=$name,protocol=$protocol,base_url=$url,api_key=$key,anthropic_version=$version,is_enabled=$enabled WHERE id=$id; SELECT $id;";
        command.Parameters.AddWithValue("$id", provider.Id);
        command.Parameters.AddWithValue("$name", provider.Name.Trim());
        command.Parameters.AddWithValue("$protocol", provider.Protocol);
        command.Parameters.AddWithValue("$url", provider.BaseUrl.Trim().TrimEnd('/'));
        command.Parameters.AddWithValue("$key", provider.ApiKey.Trim());
        command.Parameters.AddWithValue("$version", "2023-06-01");
        command.Parameters.AddWithValue("$enabled", provider.IsEnabled);
        provider.Id = Convert.ToInt64(await command.ExecuteScalarAsync());
    }

    public async Task DeleteProviderAsync(long id)
    {
        await using var connection = new SqliteConnection(_connectionString);
        await connection.OpenAsync();
        var command = connection.CreateCommand();
        command.CommandText = "DELETE FROM providers WHERE id=$id";
        command.Parameters.AddWithValue("$id", id);
        await command.ExecuteNonQueryAsync();
    }

    public async Task<List<ModelConfig>> GetModelsAsync(long? providerId = null)
    {
        var result = new List<ModelConfig>();
        await using var connection = new SqliteConnection(_connectionString);
        await connection.OpenAsync();
        var command = connection.CreateCommand();
        command.CommandText = providerId.HasValue
            ? "SELECT id,provider_id,public_name,upstream_name,is_enabled,supports_tools,supports_vision,context_length,max_output_tokens FROM models WHERE provider_id=$provider ORDER BY id"
            : "SELECT id,provider_id,public_name,upstream_name,is_enabled,supports_tools,supports_vision,context_length,max_output_tokens FROM models ORDER BY id";
        if (providerId.HasValue) command.Parameters.AddWithValue("$provider", providerId.Value);
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            result.Add(new ModelConfig
            {
                Id = reader.GetInt64(0), ProviderId = reader.GetInt64(1), PublicName = reader.GetString(2),
                UpstreamName = reader.GetString(3), IsEnabled = reader.GetBoolean(4),
                SupportsTools = reader.GetBoolean(5), SupportsVision = reader.GetBoolean(6),
                ContextLength = reader.GetInt32(7), MaxOutputTokens = reader.GetInt32(8)
            });
        }
        return result;
    }

    public async Task SaveModelAsync(ModelConfig model)
    {
        await using var connection = new SqliteConnection(_connectionString);
        await connection.OpenAsync();
        var command = connection.CreateCommand();
        command.CommandText = model.Id == 0
            ? "INSERT INTO models(provider_id,public_name,upstream_name,is_enabled,supports_tools,supports_vision,context_length,max_output_tokens) VALUES($provider,$public,$upstream,$enabled,$tools,$vision,$context,$output); SELECT last_insert_rowid();"
            : "UPDATE models SET provider_id=$provider,public_name=$public,upstream_name=$upstream,is_enabled=$enabled,supports_tools=$tools,supports_vision=$vision,context_length=$context,max_output_tokens=$output WHERE id=$id; SELECT $id;";
        command.Parameters.AddWithValue("$id", model.Id);
        command.Parameters.AddWithValue("$provider", model.ProviderId);
        command.Parameters.AddWithValue("$public", model.PublicName.Trim());
        command.Parameters.AddWithValue("$upstream", model.UpstreamName.Trim());
        command.Parameters.AddWithValue("$enabled", model.IsEnabled);
        command.Parameters.AddWithValue("$tools", model.SupportsTools);
        command.Parameters.AddWithValue("$vision", model.SupportsVision);
        command.Parameters.AddWithValue("$context", model.ContextLength);
        command.Parameters.AddWithValue("$output", model.MaxOutputTokens);
        model.Id = Convert.ToInt64(await command.ExecuteScalarAsync());
    }

    private static async Task AddColumnIfMissingAsync(SqliteConnection connection, string table, string column, string definition)
    {
        var check = connection.CreateCommand();
        check.CommandText = $"PRAGMA table_info({table})";
        await using var reader = await check.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            if (reader.GetString(1).Equals(column, StringComparison.OrdinalIgnoreCase)) return;
        }
        var alter = connection.CreateCommand();
        alter.CommandText = $"ALTER TABLE {table} ADD COLUMN {column} {definition}";
        await alter.ExecuteNonQueryAsync();
    }

    public async Task DeleteModelAsync(long id)
    {
        await using var connection = new SqliteConnection(_connectionString);
        await connection.OpenAsync();
        var command = connection.CreateCommand();
        command.CommandText = "DELETE FROM models WHERE id=$id";
        command.Parameters.AddWithValue("$id", id);
        await command.ExecuteNonQueryAsync();
    }

    public async Task<AppSettings> GetSettingsAsync()
    {
        var values = new Dictionary<string, string>();
        await using var connection = new SqliteConnection(_connectionString);
        await connection.OpenAsync();
        var command = connection.CreateCommand();
        command.CommandText = "SELECT key,value FROM settings";
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync()) values[reader.GetString(0)] = reader.GetString(1);
        return new AppSettings
        {
            ListenAddress = values.GetValueOrDefault("ListenAddress", "127.0.0.1"),
            ListenPort = int.TryParse(values.GetValueOrDefault("ListenPort"), out var port) ? port : 11434,
            OutboundProxy = values.GetValueOrDefault("OutboundProxy", string.Empty),
            AutoStart = bool.TryParse(values.GetValueOrDefault("AutoStart"), out var autoStart) && autoStart,
            StartMinimized = bool.TryParse(values.GetValueOrDefault("StartMinimized"), out var minimized) && minimized,
            WindowX = int.TryParse(values.GetValueOrDefault("WindowX"), out var windowX) ? windowX : null,
            WindowY = int.TryParse(values.GetValueOrDefault("WindowY"), out var windowY) ? windowY : null,
            WindowWidth = double.TryParse(values.GetValueOrDefault("WindowWidth"), NumberStyles.Float, CultureInfo.InvariantCulture, out var windowWidth) ? windowWidth : null,
            WindowHeight = double.TryParse(values.GetValueOrDefault("WindowHeight"), NumberStyles.Float, CultureInfo.InvariantCulture, out var windowHeight) ? windowHeight : null,
            WindowMaximized = bool.TryParse(values.GetValueOrDefault("WindowMaximized"), out var windowMaximized) && windowMaximized
        };
    }

    public async Task SaveSettingsAsync(AppSettings settings)
    {
        var values = new Dictionary<string, string>
        {
            ["ListenAddress"] = settings.ListenAddress, ["ListenPort"] = settings.ListenPort.ToString(),
            ["OutboundProxy"] = settings.OutboundProxy, ["AutoStart"] = settings.AutoStart.ToString(),
            ["StartMinimized"] = settings.StartMinimized.ToString(),
            ["WindowX"] = settings.WindowX?.ToString() ?? string.Empty,
            ["WindowY"] = settings.WindowY?.ToString() ?? string.Empty,
            ["WindowWidth"] = settings.WindowWidth?.ToString(CultureInfo.InvariantCulture) ?? string.Empty,
            ["WindowHeight"] = settings.WindowHeight?.ToString(CultureInfo.InvariantCulture) ?? string.Empty,
            ["WindowMaximized"] = settings.WindowMaximized.ToString()
        };
        await using var connection = new SqliteConnection(_connectionString);
        await connection.OpenAsync();
        await using var transaction = await connection.BeginTransactionAsync();
        foreach (var pair in values)
        {
            var command = connection.CreateCommand();
            command.Transaction = (SqliteTransaction)transaction;
            command.CommandText = "INSERT INTO settings(key,value) VALUES($key,$value) ON CONFLICT(key) DO UPDATE SET value=excluded.value";
            command.Parameters.AddWithValue("$key", pair.Key);
            command.Parameters.AddWithValue("$value", pair.Value);
            await command.ExecuteNonQueryAsync();
        }
        await transaction.CommitAsync();
    }
}
