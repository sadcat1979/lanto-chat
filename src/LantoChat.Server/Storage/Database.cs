using System.Reflection;
using Microsoft.Data.Sqlite;

namespace LantoChat.Server.Storage;

/// <summary>
/// Доступ к SQLite. Соединение открывается на операцию (пул соединений Microsoft.Data.Sqlite).
/// Схема БД хранится во встроенном ресурсе Data/schema.sql и применяется при старте.
/// </summary>
public sealed class Database
{
    private readonly string _connectionString;

    public Database(string dbFilePath)
    {
        var fullPath = Path.GetFullPath(dbFilePath);
        Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = fullPath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Cache = SqliteCacheMode.Shared,
            ForeignKeys = true
        }.ToString();
        DbFilePath = fullPath;
    }

    /// <summary>Полный путь к файлу базы данных.</summary>
    public string DbFilePath { get; }

    /// <summary>Открыть новое соединение с БД.</summary>
    public async Task<SqliteConnection> OpenAsync(CancellationToken ct = default)
    {
        var conn = new SqliteConnection(_connectionString);
        await conn.OpenAsync(ct).ConfigureAwait(false);
        // Внешние ключи включаются в строке подключения, но дублируем PRAGMA для надёжности.
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "PRAGMA foreign_keys = ON;";
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        return conn;
    }

    /// <summary>Применить схему БД (идемпотентно) и включить WAL.</summary>
    public async Task InitializeAsync(CancellationToken ct = default)
    {
        await using var conn = await OpenAsync(ct).ConfigureAwait(false);

        await using (var wal = conn.CreateCommand())
        {
            wal.CommandText = "PRAGMA journal_mode = WAL; PRAGMA busy_timeout = 5000;";
            await wal.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }

        var schema = ReadEmbeddedSchema();
        await using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = schema;
            await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }

        // Мягкая миграция существующих баз: колонки, добавленные после первых версий.
        await EnsureColumnAsync(conn, "users", "mobile_phone", "TEXT", ct).ConfigureAwait(false);
        await EnsureColumnAsync(conn, "users", "work_phone", "TEXT", ct).ConfigureAwait(false);
        await EnsureColumnAsync(conn, "users", "avatar_emoji", "TEXT", ct).ConfigureAwait(false);
        await EnsureColumnAsync(conn, "users", "avatar_updated_at", "TEXT", ct).ConfigureAwait(false);
        await EnsureColumnAsync(conn, "groups", "is_private", "INTEGER NOT NULL DEFAULT 0", ct).ConfigureAwait(false);
    }

    /// <summary>Добавить колонку в существующую таблицу, если её ещё нет (identifiers — только константы кода).</summary>
    private static async Task EnsureColumnAsync(SqliteConnection conn, string table, string column, string definition, CancellationToken ct)
    {
        await using (var check = conn.CreateCommand())
        {
            check.CommandText = $"PRAGMA table_info({table});";
            await using var reader = await check.ExecuteReaderAsync(ct).ConfigureAwait(false);
            while (await reader.ReadAsync(ct).ConfigureAwait(false))
            {
                if (string.Equals(reader.GetString(1), column, StringComparison.OrdinalIgnoreCase)) return;
            }
        }

        await using var alter = conn.CreateCommand();
        alter.CommandText = $"ALTER TABLE {table} ADD COLUMN {column} {definition};";
        await alter.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    /// <summary>Прочитать текст schema.sql из ресурсов сборки.</summary>
    private static string ReadEmbeddedSchema()
    {
        var asm = Assembly.GetExecutingAssembly();
        var name = asm.GetManifestResourceNames()
            .FirstOrDefault(n => n.EndsWith("schema.sql", StringComparison.OrdinalIgnoreCase))
            ?? throw new InvalidOperationException("Встроенный ресурс schema.sql не найден.");
        using var stream = asm.GetManifestResourceStream(name)!;
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }
}
