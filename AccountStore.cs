using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Data.Sqlite;

namespace GPTAccountManager;

public enum AccountKind { Credentials = 1, Extraction = 2 }

public sealed record AccountSummary(long Id, AccountKind Kind, string Name)
{
    public string KindName => Kind == AccountKind.Credentials ? "账号密码" : "反代";
}

[JsonDerivedType(typeof(Credentials), "credentials")]
[JsonDerivedType(typeof(Extraction), "extraction")]
internal abstract record AccountDetails;

internal sealed record Credentials(string Username, string Password, string TotpSecret) : AccountDetails;
internal sealed record Extraction(string Code, string Url) : AccountDetails
{
    public static Uri? ParseWebsite(string text) =>
        Uri.TryCreate(text, UriKind.Absolute, out var uri) &&
        uri.Scheme is "http" or "https" && uri.Host.Length > 0 ? uri : null;
}

internal sealed class AccountStore(string databasePath)
{
    private static readonly TimeSpan ArchiveRetention = TimeSpan.FromDays(15);

    private readonly string connectionString = new SqliteConnectionStringBuilder
    {
        DataSource = databasePath,
        Pooling = false
    }.ToString();

    public void Initialize(DateTimeOffset now)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(databasePath)!);
        using var connection = Open();
        using var transaction = connection.BeginTransaction(deferred: false);
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "PRAGMA user_version";
        if ((long)command.ExecuteScalar()! == 0)
            MigrateToVersion1(command);

        command.CommandText = """
            INSERT INTO archive_maintenance (id, last_cleanup_day) VALUES (1, $day)
            ON CONFLICT(id) DO UPDATE SET last_cleanup_day = excluded.last_cleanup_day
            WHERE archive_maintenance.last_cleanup_day < excluded.last_cleanup_day
            """;
        command.Parameters.AddWithValue("$day", DateOnly.FromDateTime(now.DateTime).DayNumber);
        if (command.ExecuteNonQuery() > 0)
        {
            command.Parameters.Clear();
            command.CommandText = "DELETE FROM accounts WHERE archived_utc_ticks < $cutoff";
            command.Parameters.AddWithValue("$cutoff", now.UtcTicks - ArchiveRetention.Ticks);
            command.ExecuteNonQuery();
        }

        transaction.Commit();
    }

    private static void MigrateToVersion1(SqliteCommand command)
    {
        command.CommandText = "SELECT 1 FROM sqlite_schema WHERE type = 'table' AND name = 'accounts'";
        bool hasLegacyAccounts = command.ExecuteScalar() is not null;
        if (hasLegacyAccounts)
        {
            command.CommandText = "ALTER TABLE accounts RENAME TO legacy_accounts";
            command.ExecuteNonQuery();
        }

        // Existing windows can still hold IDs after another instance cleans the archive.
        command.CommandText = """
            CREATE TABLE accounts (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                kind INTEGER NOT NULL CHECK (kind IN (1, 2)),
                name TEXT NOT NULL,
                payload BLOB NOT NULL,
                archived_utc_ticks INTEGER
            );
            CREATE TABLE archive_maintenance (
                id INTEGER PRIMARY KEY CHECK (id = 1),
                last_cleanup_day INTEGER NOT NULL
            );
            PRAGMA user_version = 1;
            """;
        command.ExecuteNonQuery();

        if (hasLegacyAccounts)
        {
            command.CommandText = """
                INSERT INTO accounts (id, kind, name, payload)
                SELECT id, kind, name, payload FROM legacy_accounts;
                DROP TABLE legacy_accounts;
                """;
            command.ExecuteNonQuery();
        }
    }

    public List<AccountSummary> List(bool archived)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = archived
            ? "SELECT id, kind, name FROM accounts WHERE archived_utc_ticks IS NOT NULL ORDER BY archived_utc_ticks DESC, id DESC"
            : "SELECT id, kind, name FROM accounts WHERE archived_utc_ticks IS NULL ORDER BY id DESC";
        using var rows = command.ExecuteReader();
        var result = new List<AccountSummary>();
        while (rows.Read())
            result.Add(new AccountSummary(rows.GetInt64(0), (AccountKind)rows.GetInt32(1), rows.GetString(2)));
        return result;
    }

    public bool Archive(long id, DateTimeOffset archivedAt)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            UPDATE accounts SET archived_utc_ticks = $time
            WHERE id = $id AND archived_utc_ticks IS NULL
            """;
        command.Parameters.AddWithValue("$id", id);
        command.Parameters.AddWithValue("$time", archivedAt.UtcTicks);
        return command.ExecuteNonQuery() > 0;
    }

    public AccountDetails? Read(long id)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT payload FROM accounts WHERE id = $id";
        command.Parameters.AddWithValue("$id", id);
        if (command.ExecuteScalar() is not byte[] encrypted)
            return null;

        var clear = ProtectedData.Unprotect(encrypted, null, DataProtectionScope.CurrentUser);
        try
        {
            return JsonSerializer.Deserialize<AccountDetails>(clear)
                ?? throw new JsonException("Missing account details.");
        }
        finally
        {
            CryptographicOperations.ZeroMemory(clear);
        }
    }

    public long Save(long? id, AccountDetails details)
    {
        var (kind, name) = details switch
        {
            Credentials credentials => (AccountKind.Credentials, credentials.Username),
            Extraction extraction => (AccountKind.Extraction, new Uri(extraction.Url).IdnHost),
            _ => throw new ArgumentOutOfRangeException(nameof(details))
        };

        using var connection = Open();
        using var command = connection.CreateCommand();
        if (id is long existingId)
        {
            command.CommandText = """
                UPDATE accounts SET name = $name, payload = $payload
                WHERE id = $id AND kind = $kind RETURNING id
                """;
            command.Parameters.AddWithValue("$id", existingId);
        }
        else
        {
            command.CommandText = "INSERT INTO accounts (kind, name, payload) VALUES ($kind, $name, $payload) RETURNING id";
        }

        var clear = JsonSerializer.SerializeToUtf8Bytes(details);
        try
        {
            command.Parameters.Add("$payload", SqliteType.Blob).Value =
                ProtectedData.Protect(clear, null, DataProtectionScope.CurrentUser);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(clear);
        }

        command.Parameters.AddWithValue("$kind", (int)kind);
        command.Parameters.AddWithValue("$name", name);
        return (long?)command.ExecuteScalar() ?? throw new InvalidOperationException("Account no longer exists.");
    }

    private SqliteConnection Open()
    {
        var connection = new SqliteConnection(connectionString);
        try
        {
            connection.Open();
            return connection;
        }
        catch
        {
            connection.Dispose();
            throw;
        }
    }
}
