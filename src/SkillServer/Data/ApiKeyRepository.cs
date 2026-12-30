// -----------------------------------------------------------------------
// <copyright file="ApiKeyRepository.cs" company="Petabridge, LLC">
//      Copyright (C) 2026 - 2026 Petabridge, LLC <https://petabridge.com>
// </copyright>
// -----------------------------------------------------------------------

using Dapper;
using Microsoft.Data.Sqlite;
using SkillServer.Models;

namespace SkillServer.Data;

public sealed class ApiKeyRepository
{
    private readonly string _connectionString;

    public ApiKeyRepository(DatabaseInitializer initializer)
    {
        _connectionString = initializer.ConnectionString;
    }

    public async Task<ApiKey> CreateKeyAsync(string label, string keyHash, DateTimeOffset? expiresAt,
        CancellationToken ct = default)
    {
        await using var connection = new SqliteConnection(_connectionString);
        var now = DateTimeOffset.UtcNow.ToString("O");
        var expiresAtStr = expiresAt?.ToString("O");
        // Dapper.AOT forwards a token from the parameter object when the SQL binds parameters.
        return await connection.QuerySingleAsync<ApiKey>(
            """
            INSERT INTO api_keys (label, key_hash, created_at, expires_at)
            VALUES (@label, @keyHash, @now, @expiresAtStr)
            RETURNING id AS Id, label AS Label, key_hash AS KeyHash,
                      created_at AS CreatedAt, expires_at AS ExpiresAt
            """,
            new { label, keyHash, now, expiresAtStr, ct });
    }

    public async Task<ApiKey?> GetKeyByHashAsync(string keyHash, CancellationToken ct = default)
    {
        await using var connection = new SqliteConnection(_connectionString);
        return await connection.QuerySingleOrDefaultAsync<ApiKey>(
            """
            SELECT id AS Id, label AS Label, key_hash AS KeyHash,
                   created_at AS CreatedAt, expires_at AS ExpiresAt
            FROM api_keys WHERE key_hash = @keyHash
            """,
            new { keyHash, ct });
    }

    public async Task<IReadOnlyList<ApiKey>> GetAllKeysAsync(CancellationToken ct = default)
    {
        // With no bound parameters Dapper.AOT drops the token. Use SQLite directly for both parameterless queries.
        await using var connection = new SqliteConnection(_connectionString);
        await connection.OpenAsync(ct);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT id, label, key_hash, created_at, expires_at
            FROM api_keys ORDER BY created_at DESC
            """;
        await using var reader = await command.ExecuteReaderAsync(ct);
        var keys = new List<ApiKey>();
        while (await reader.ReadAsync(ct))
        {
            keys.Add(new ApiKey
            {
                Id = reader.GetInt64(0),
                Label = reader.GetString(1),
                KeyHash = reader.GetString(2),
                CreatedAt = reader.GetDateTimeOffset(3),
                ExpiresAt = reader.IsDBNull(4) ? null : reader.GetDateTimeOffset(4)
            });
        }
        return keys;
    }

    public async Task<bool> DeleteKeyIfNotLastAsync(long id, CancellationToken ct = default)
    {
        await using var connection = new SqliteConnection(_connectionString);
        var deleted = await connection.ExecuteAsync(
            """
            DELETE FROM api_keys
            WHERE id = @id AND (SELECT COUNT(*) FROM api_keys) > 1
            """,
            new { id, ct });
        return deleted > 0;
    }

    public async Task<bool> AnyKeysExistAsync(CancellationToken ct = default)
    {
        await using var connection = new SqliteConnection(_connectionString);
        await connection.OpenAsync(ct);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT EXISTS(SELECT 1 FROM api_keys LIMIT 1)";
        return await command.ExecuteScalarAsync(ct) is 1L;
    }
}
