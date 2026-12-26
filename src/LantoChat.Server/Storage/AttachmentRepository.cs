using Dapper;

namespace LantoChat.Server.Storage;

/// <summary>Строка таблицы attachments.</summary>
public sealed class AttachmentRow
{
    public long Id { get; set; }
    public long? GroupId { get; set; }
    public long? UploadedBy { get; set; }
    public string FileName { get; set; } = "";
    public long Size { get; set; }
    public string Sha256 { get; set; } = "";
    /// <summary>Путь относительно data/files (например, "ab/abcdef...").</summary>
    public string StoredPath { get; set; } = "";
    public bool IsDirectory { get; set; }
    public string CreatedAt { get; set; } = "";
}

/// <summary>Репозиторий вложений (таблица attachments).</summary>
public sealed class AttachmentRepository
{
    private readonly Database _db;

    public AttachmentRepository(Database db) => _db = db;

    /// <summary>Добавить вложение, вернуть его идентификатор.</summary>
    public async Task<long> InsertAsync(AttachmentRow row, CancellationToken ct = default)
    {
        await using var conn = await _db.OpenAsync(ct);
        return await conn.ExecuteScalarAsync<long>(new CommandDefinition(
            @"INSERT INTO attachments (group_id, uploaded_by, file_name, size, sha256, stored_path, is_directory, created_at)
              VALUES (@GroupId, @UploadedBy, @FileName, @Size, @Sha256, @StoredPath, @IsDirectory, @CreatedAt);
              SELECT last_insert_rowid();",
            new
            {
                row.GroupId, row.UploadedBy, row.FileName, row.Size, row.Sha256, row.StoredPath,
                IsDirectory = row.IsDirectory ? 1 : 0, row.CreatedAt
            },
            cancellationToken: ct));
    }

    /// <summary>Найти вложение по идентификатору.</summary>
    public async Task<AttachmentRow?> GetByIdAsync(long id, CancellationToken ct = default)
    {
        await using var conn = await _db.OpenAsync(ct);
        return await conn.QueryFirstOrDefaultAsync<AttachmentRow>(new CommandDefinition(
            "SELECT * FROM attachments WHERE id = @Id", new { Id = id }, cancellationToken: ct));
    }
}
