using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Data.Sqlite;

namespace GPTAM;

public enum AccountKind { Credentials = 1, Extraction = 2 }

public sealed record AccountSummary(long Id, AccountKind Kind, string Name)
{
    public string KindName => Kind == AccountKind.Credentials ? "账号密码" : "反代";
    public string? ArchiveReason { get; init; }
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

internal readonly record struct PurchaseInfo(DateOnly? Date, decimal? Amount)
{
    public const string DateFormat = "yyyy-MM-dd";
    public const decimal MaxAmount = 9_999_999_999_999.99m;
}

public sealed record PurchaseEntry(AccountSummary Account, DateOnly? Date, decimal? Amount, bool IsArchived)
{
    public string DateText => Date?.ToString(PurchaseInfo.DateFormat, CultureInfo.InvariantCulture) ?? "—";
    public string AmountText => Amount?.ToString("0.00") ?? "—";
    public string StatusText => IsArchived ? "已归档" : "正常";
}

internal sealed class AccountStore(string databasePath)
{
    private readonly string connectionString = new SqliteConnectionStringBuilder
    {
        DataSource = databasePath,
        Mode = SqliteOpenMode.ReadWrite,
        Pooling = false
    }.ToString();

    public void Initialize(DateOnly today)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(databasePath)!);
        using var connection = Open(create: true);
        using var transaction = connection.BeginTransaction(deferred: false);
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "PRAGMA user_version";
        var version = (long)command.ExecuteScalar()!;
        if (version == 0)
            MigrateToVersion1(command);
        if (version < 2)
            MigrateToVersion2(command);
        if (version < 3)
            MigrateToVersion3(command);
        if (version < 4)
            MigrateToVersion4(command);
        if (version < 5)
            MigrateToVersion5(command);

        command.CommandText = "SELECT archive_retention_days FROM settings WHERE id = 1";
        int retentionDays = (int)(long)command.ExecuteScalar()!;
        if (retentionDays != 0)
            CleanArchive(command, today, retentionDays);

        transaction.Commit();
    }

    private static void CleanArchive(SqliteCommand command, DateOnly today, int retentionDays)
    {
        command.CommandText = """
            INSERT INTO archive_maintenance (id, last_cleanup_day) VALUES (1, $day)
            ON CONFLICT(id) DO UPDATE SET last_cleanup_day = excluded.last_cleanup_day
            WHERE archive_maintenance.last_cleanup_day < excluded.last_cleanup_day
            """;
        command.Parameters.AddWithValue("$day", today.DayNumber);
        if (command.ExecuteNonQuery() > 0)
        {
            command.Parameters.Clear();
            command.CommandText = "DELETE FROM accounts WHERE archived_day < $cutoff";
            command.Parameters.AddWithValue("$cutoff", today.DayNumber - retentionDays);
            command.ExecuteNonQuery();
        }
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

    private static void MigrateToVersion2(SqliteCommand command)
    {
        command.CommandText = """
            ALTER TABLE accounts ADD COLUMN purchase_local_ticks INTEGER;
            ALTER TABLE accounts ADD COLUMN purchase_amount_cents INTEGER;
            CREATE TABLE settings (
                id INTEGER PRIMARY KEY CHECK (id = 1),
                archive_retention_days INTEGER NOT NULL CHECK (archive_retention_days BETWEEN 0 AND 2147483647)
            );
            INSERT INTO settings VALUES (1, 15);
            PRAGMA user_version = 2;
            """;
        command.ExecuteNonQuery();
    }

    private static void MigrateToVersion3(SqliteCommand command)
    {
        command.Connection!.CreateFunction<long, int>("local_archive_day", ticks =>
            DateOnly.FromDateTime(new DateTime(ticks, DateTimeKind.Utc).ToLocalTime()).DayNumber);
        command.CommandText = $"""
            ALTER TABLE accounts RENAME COLUMN archived_utc_ticks TO archived_day;
            ALTER TABLE accounts RENAME COLUMN purchase_local_ticks TO purchase_day;
            UPDATE accounts SET archived_day = local_archive_day(archived_day) WHERE archived_day IS NOT NULL;
            UPDATE accounts SET purchase_day = purchase_day / {TimeSpan.TicksPerDay} WHERE purchase_day IS NOT NULL;
            PRAGMA user_version = 3;
            """;
        command.ExecuteNonQuery();
    }

    private static void MigrateToVersion4(SqliteCommand command)
    {
        command.CommandText = """
            ALTER TABLE accounts ADD COLUMN note TEXT NOT NULL DEFAULT '';
            UPDATE accounts SET note = name;
            PRAGMA user_version = 4;
            """;
        command.ExecuteNonQuery();
    }

    private static void MigrateToVersion5(SqliteCommand command)
    {
        command.CommandText = """
            ALTER TABLE accounts ADD COLUMN archive_reason TEXT
                CHECK (archive_reason IN ('到期', '封禁', '401', '其他'));
            PRAGMA user_version = 5;
            """;
        command.ExecuteNonQuery();
    }

    public int ArchiveRetentionDays()
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT archive_retention_days FROM settings WHERE id = 1";
        return (int)(long)command.ExecuteScalar()!;
    }

    public void SetArchiveRetentionDays(int days)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = "UPDATE settings SET archive_retention_days = $days WHERE id = 1";
        command.Parameters.AddWithValue("$days", days);
        command.ExecuteNonQuery();
    }

    public void DeleteDatabase() => File.Delete(databasePath);

    public List<AccountSummary> List(bool archived)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        const string select = "SELECT id, kind, CASE WHEN kind = 2 THEN note ELSE name END, archive_reason FROM accounts ";
        command.CommandText = select + (archived
            ? "WHERE archived_day IS NOT NULL ORDER BY archived_day DESC, id DESC"
            : "WHERE archived_day IS NULL ORDER BY id DESC");
        using var rows = command.ExecuteReader();
        var result = new List<AccountSummary>();
        while (rows.Read())
            result.Add(new AccountSummary(rows.GetInt64(0), (AccountKind)rows.GetInt32(1), rows.GetString(2))
            {
                ArchiveReason = rows.IsDBNull(3) ? null : rows.GetString(3)
            });
        return result;
    }

    public bool Archive(long id, DateOnly archivedOn, string reason)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            UPDATE accounts SET archived_day = $day, archive_reason = $reason
            WHERE id = $id AND archived_day IS NULL
            """;
        command.Parameters.AddWithValue("$id", id);
        command.Parameters.AddWithValue("$day", archivedOn.DayNumber);
        command.Parameters.AddWithValue("$reason", reason);
        return command.ExecuteNonQuery() > 0;
    }

    public bool Restore(long id) => UpdateArchived(id,
        "UPDATE accounts SET archived_day = NULL, archive_reason = NULL WHERE id = $id AND archived_day IS NOT NULL");

    public bool DeleteArchived(long id) => UpdateArchived(id,
        "DELETE FROM accounts WHERE id = $id AND archived_day IS NOT NULL");

    private bool UpdateArchived(long id, string sql)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.Parameters.AddWithValue("$id", id);
        return command.ExecuteNonQuery() > 0;
    }

    public List<PurchaseEntry> ListPurchases(DateOnly? from, DateOnly? through)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT id, kind, CASE WHEN kind = 2 THEN note ELSE name END,
                purchase_day, purchase_amount_cents, archived_day IS NOT NULL
            FROM accounts
            WHERE (purchase_day IS NOT NULL OR purchase_amount_cents IS NOT NULL)
              AND ($from IS NULL OR purchase_day >= $from)
              AND ($through IS NULL OR purchase_day <= $through)
            ORDER BY purchase_day DESC, id DESC
            """;
        command.Parameters.Add("$from", SqliteType.Integer).Value = (object?)from?.DayNumber ?? DBNull.Value;
        command.Parameters.Add("$through", SqliteType.Integer).Value = (object?)through?.DayNumber ?? DBNull.Value;
        using var rows = command.ExecuteReader();
        var result = new List<PurchaseEntry>();
        while (rows.Read())
        {
            var purchase = ReadPurchase(rows, 3);
            var account = new AccountSummary(rows.GetInt64(0), (AccountKind)rows.GetInt32(1), rows.GetString(2));
            result.Add(new PurchaseEntry(account, purchase.Date, purchase.Amount, rows.GetBoolean(5)));
        }
        return result;
    }

    public (AccountDetails Details, PurchaseInfo Purchase, string Note)? Read(long id)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT payload, purchase_day, purchase_amount_cents, note FROM accounts WHERE id = $id";
        command.Parameters.AddWithValue("$id", id);
        using var row = command.ExecuteReader();
        if (!row.Read())
            return null;

        var clear = ProtectedData.Unprotect((byte[])row.GetValue(0), null, DataProtectionScope.CurrentUser);
        try
        {
            var details = JsonSerializer.Deserialize<AccountDetails>(clear)
                ?? throw new JsonException("Missing account details.");
            return (details, ReadPurchase(row, 1), row.GetString(3));
        }
        finally
        {
            CryptographicOperations.ZeroMemory(clear);
        }
    }

    private static PurchaseInfo ReadPurchase(SqliteDataReader row, int column) => new(
        row.IsDBNull(column) ? null : DateOnly.FromDayNumber(row.GetInt32(column)),
        row.IsDBNull(column + 1) ? null : row.GetInt64(column + 1) / 100m);

    public long Save(long? id, AccountDetails details, PurchaseInfo purchase, string note)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(note);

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
                UPDATE accounts SET name = $name, payload = $payload, note = $note,
                    purchase_day = $purchaseDay, purchase_amount_cents = $amount
                WHERE id = $id AND kind = $kind RETURNING id
                """;
            command.Parameters.AddWithValue("$id", existingId);
        }
        else
        {
            command.CommandText = """
                INSERT INTO accounts (kind, name, payload, purchase_day, purchase_amount_cents, note)
                VALUES ($kind, $name, $payload, $purchaseDay, $amount, $note) RETURNING id
                """;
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
        command.Parameters.AddWithValue("$note", note.Trim());
        command.Parameters.Add("$purchaseDay", SqliteType.Integer).Value = (object?)purchase.Date?.DayNumber ?? DBNull.Value;
        command.Parameters.Add("$amount", SqliteType.Integer).Value =
            purchase.Amount is decimal amount ? (long)(amount * 100) : DBNull.Value;
        return (long?)command.ExecuteScalar() ?? throw new InvalidOperationException("Account no longer exists.");
    }

    private SqliteConnection Open(bool create = false)
    {
        var connection = new SqliteConnection(create
            ? new SqliteConnectionStringBuilder(connectionString) { Mode = SqliteOpenMode.ReadWriteCreate }.ToString()
            : connectionString);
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
