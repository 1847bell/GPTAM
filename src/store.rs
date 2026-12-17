use std::fs;
use std::io::{self, Write};
use std::path::PathBuf;
use std::ptr::{null, null_mut};
use std::slice;

use anyhow::{Context, Result, bail, ensure};
use chrono::{DateTime, Datelike, Local, NaiveDate};
use rusqlite::functions::FunctionFlags;
use rusqlite::{Connection, OpenFlags, Row, TransactionBehavior, params};
use serde::{Deserialize, Serialize};
use url::Url;
use windows_sys::Win32::Foundation::LocalFree;
use windows_sys::Win32::Security::Cryptography::{
    CRYPT_INTEGER_BLOB, CRYPTPROTECT_UI_FORBIDDEN, CryptProtectData, CryptUnprotectData,
};
use zeroize::{Zeroize, Zeroizing};

const LAST_DOTNET_DAY: i64 = 3_652_058;
const TICKS_PER_DAY: i64 = 864_000_000_000;
const TICKS_PER_SECOND: i64 = 10_000_000;
const UNIX_EPOCH_DOTNET_SECONDS: i64 = 62_135_596_800;

#[derive(Clone, Copy, PartialEq, Eq)]
pub(crate) enum Kind {
    Credentials = 1,
    Extraction = 2,
}

impl Kind {
    pub(crate) fn label(self) -> &'static str {
        match self {
            Self::Credentials => "账号密码",
            Self::Extraction => "反代",
        }
    }
}

pub(crate) struct Account {
    pub(crate) id: i64,
    pub(crate) kind: Kind,
    pub(crate) name: String,
    pub(crate) archive_reason: Option<String>,
}

#[derive(Deserialize, Serialize)]
#[serde(
    tag = "$type",
    rename_all = "lowercase",
    rename_all_fields = "PascalCase"
)]
pub(crate) enum Details {
    Credentials {
        username: String,
        password: String,
        totp_secret: String,
    },
    Extraction {
        code: String,
        url: String,
    },
}

#[derive(Clone, Copy, Default)]
pub(crate) struct Purchase {
    pub(crate) date: Option<NaiveDate>,
    pub(crate) cents: Option<i64>,
}

pub(crate) struct PurchaseEntry {
    pub(crate) account: Account,
    pub(crate) purchase: Purchase,
    pub(crate) archived: bool,
}

pub(crate) fn website(text: &str) -> Option<Url> {
    let text = text.trim();
    let (_, authority) = text.split_once("://")?;
    // WHATWG URL parsing otherwise repairs inputs such as https:///example.com.
    if authority.starts_with(['/', '\\', '?', '#']) {
        return None;
    }
    let url = Url::parse(text).ok()?;
    (matches!(url.scheme(), "http" | "https") && url.has_host()).then_some(url)
}

pub(crate) struct Store {
    path: PathBuf,
}

impl Store {
    pub(crate) fn new(path: PathBuf) -> Self {
        Self { path }
    }

    pub(crate) fn initialize(&self, today: NaiveDate) -> Result<()> {
        let today = day_number(today)?;
        if let Some(parent) = self
            .path
            .parent()
            .filter(|path| !path.as_os_str().is_empty())
        {
            fs::create_dir_all(parent)
                .context("Could not create the account database directory")?;
        }
        let mut connection = self.open(OpenFlags::SQLITE_OPEN_CREATE)?;
        let tx = connection.transaction_with_behavior(TransactionBehavior::Immediate)?;
        let version: i64 = tx.query_row("PRAGMA user_version", [], |row| row.get(0))?;
        ensure!(
            (0..=5).contains(&version),
            "Unsupported account database version {version}"
        );
        if version == 0 {
            migrate_to_v1(&tx)?;
        }
        if version < 2 {
            migrate_to_v2(&tx)?;
        }
        if version < 3 {
            migrate_to_v3(&tx)?;
        }
        if version < 4 {
            tx.execute_batch(
                "ALTER TABLE accounts ADD COLUMN note TEXT NOT NULL DEFAULT '';
                 UPDATE accounts SET note = name;
                 PRAGMA user_version = 4;",
            )?;
        }

        if version < 5 {
            tx.execute_batch(
                "ALTER TABLE accounts ADD COLUMN archive_reason TEXT
                     CHECK (archive_reason IN ('到期', '封禁', '401', '其他'));
                 PRAGMA user_version = 5;",
            )?;
        }

        let retention = i64::from(retention_days(&tx)?);
        if retention != 0
            && tx.execute(
                "INSERT INTO archive_maintenance (id, last_cleanup_day) VALUES (1, ?1)
                 ON CONFLICT(id) DO UPDATE SET last_cleanup_day = excluded.last_cleanup_day
                 WHERE archive_maintenance.last_cleanup_day < excluded.last_cleanup_day",
                [today],
            )? != 0
        {
            tx.execute(
                "DELETE FROM accounts WHERE archived_day < ?1",
                [today - retention],
            )?;
        }
        tx.commit()?;
        Ok(())
    }

    pub(crate) fn list(&self, archived: bool) -> Result<Vec<Account>> {
        let connection = self.open(OpenFlags::empty())?;
        let mut statement = connection.prepare(if archived {
            "SELECT id, kind, CASE WHEN kind = 2 THEN note ELSE name END, archive_reason FROM accounts
             WHERE archived_day IS NOT NULL ORDER BY archived_day DESC, id DESC"
        } else {
            "SELECT id, kind, CASE WHEN kind = 2 THEN note ELSE name END, archive_reason FROM accounts
             WHERE archived_day IS NULL ORDER BY id DESC"
        })?;
        Ok(statement
            .query_map([], |row| read_account(row, row.get(3)?))?
            .collect::<rusqlite::Result<_>>()?)
    }

    pub(crate) fn read(&self, id: i64) -> Result<Option<(Details, Purchase, String)>> {
        let connection = self.open(OpenFlags::empty())?;
        let mut statement = connection.prepare(
            "SELECT payload, purchase_day, purchase_amount_cents, note FROM accounts WHERE id = ?1",
        )?;
        let mut rows = statement.query([id])?;
        let Some(row) = rows.next()? else {
            return Ok(None);
        };
        let purchase = read_purchase(row, 1)?;
        let clear = unprotect(row.get_ref(0)?.as_blob()?)?;
        // A deserializer error can quote arbitrary strings from a corrupted payload.
        let details = serde_json::from_slice(clear.as_bytes())
            .map_err(|_| anyhow::anyhow!("Invalid account details"))?;
        Ok(Some((details, purchase, row.get(3)?)))
    }

    pub(crate) fn save(
        &self,
        id: Option<i64>,
        details: &Details,
        purchase: Purchase,
        note: &str,
    ) -> Result<i64> {
        let note = note.trim();
        ensure!(!note.is_empty(), "Account note is required");
        let host;
        let (kind, name) = match details {
            Details::Credentials { username, .. } => (Kind::Credentials, username.as_str()),
            Details::Extraction { url, .. } => {
                host = website(url).context("Invalid account website")?;
                let name = host.host_str().context("Account website has no host")?;
                (
                    Kind::Extraction,
                    name.trim_start_matches('[').trim_end_matches(']'),
                )
            }
        };
        let day = purchase.date.map(day_number).transpose()?;
        let connection = self.open(OpenFlags::empty())?;
        let payload = {
            let mut clear = JsonBuffer::default();
            serde_json::to_writer(&mut clear, details)?;
            protect(&clear.0)?
        };
        if let Some(id) = id {
            let changed = connection.execute(
                "UPDATE accounts SET name = ?1, payload = ?2, purchase_day = ?3,
                 purchase_amount_cents = ?4, note = ?5 WHERE kind = ?6 AND id = ?7",
                params![
                    name,
                    payload.as_bytes(),
                    day,
                    purchase.cents,
                    note,
                    kind as i64,
                    id
                ],
            )?;
            ensure!(
                changed != 0,
                "Account no longer exists or has a different type"
            );
            Ok(id)
        } else {
            connection.execute(
                "INSERT INTO accounts (name, payload, purchase_day, purchase_amount_cents, note, kind)
                 VALUES (?1, ?2, ?3, ?4, ?5, ?6)",
                params![name, payload.as_bytes(), day, purchase.cents, note, kind as i64],
            )?;
            Ok(connection.last_insert_rowid())
        }
    }

    pub(crate) fn archive(&self, id: i64, date: NaiveDate, reason: &str) -> Result<bool> {
        Ok(self.open(OpenFlags::empty())?.execute(
            "UPDATE accounts SET archived_day = ?1, archive_reason = ?2
             WHERE id = ?3 AND archived_day IS NULL",
            params![day_number(date)?, reason, id],
        )? != 0)
    }

    pub(crate) fn restore(&self, id: i64) -> Result<bool> {
        Ok(self.open(OpenFlags::empty())?.execute(
            "UPDATE accounts SET archived_day = NULL, archive_reason = NULL
             WHERE id = ?1 AND archived_day IS NOT NULL",
            [id],
        )? != 0)
    }

    pub(crate) fn delete_archived(&self, id: i64) -> Result<bool> {
        Ok(self.open(OpenFlags::empty())?.execute(
            "DELETE FROM accounts WHERE id = ?1 AND archived_day IS NOT NULL",
            [id],
        )? != 0)
    }

    pub(crate) fn retention_days(&self) -> Result<u32> {
        retention_days(&self.open(OpenFlags::empty())?)
    }

    pub(crate) fn set_retention_days(&self, days: u32) -> Result<()> {
        let days = i32::try_from(days).context("Archive retention exceeds the supported range")?;
        self.open(OpenFlags::empty())?.execute(
            "UPDATE settings SET archive_retention_days = ?1 WHERE id = 1",
            [days],
        )?;
        Ok(())
    }

    pub(crate) fn delete_database(&self) -> Result<()> {
        match fs::remove_file(&self.path) {
            Ok(()) => Ok(()),
            Err(error) if error.kind() == io::ErrorKind::NotFound => Ok(()),
            Err(error) => Err(error).context("Could not delete the account database"),
        }
    }

    pub(crate) fn purchases(
        &self,
        from: Option<NaiveDate>,
        through: Option<NaiveDate>,
    ) -> Result<Vec<PurchaseEntry>> {
        let connection = self.open(OpenFlags::empty())?;
        let mut statement = connection.prepare(
            "SELECT id, kind, CASE WHEN kind = 2 THEN note ELSE name END,
                    purchase_day, purchase_amount_cents, archived_day IS NOT NULL
             FROM accounts
             WHERE (purchase_day IS NOT NULL OR purchase_amount_cents IS NOT NULL)
               AND (?1 IS NULL OR purchase_day >= ?1)
               AND (?2 IS NULL OR purchase_day <= ?2)
             ORDER BY purchase_day DESC, id DESC",
        )?;
        let mut rows = statement.query(params![
            from.map(day_number).transpose()?,
            through.map(day_number).transpose()?,
        ])?;
        let mut result = Vec::new();
        while let Some(row) = rows.next()? {
            result.push(PurchaseEntry {
                account: read_account(row, None)?,
                purchase: read_purchase(row, 3)?,
                archived: row.get(5)?,
            });
        }
        Ok(result)
    }

    fn open(&self, flags: OpenFlags) -> Result<Connection> {
        Connection::open_with_flags(&self.path, OpenFlags::SQLITE_OPEN_READ_WRITE | flags)
            .context("Could not open the account database")
    }
}

fn migrate_to_v1(connection: &Connection) -> Result<()> {
    let has_legacy: bool = connection.query_row(
        "SELECT EXISTS(SELECT 1 FROM sqlite_schema WHERE type = 'table' AND name = 'accounts')",
        [],
        |row| row.get(0),
    )?;
    if has_legacy {
        connection.execute_batch("ALTER TABLE accounts RENAME TO legacy_accounts")?;
    }
    connection.execute_batch(
        "CREATE TABLE accounts (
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
         PRAGMA user_version = 1;",
    )?;
    if has_legacy {
        connection.execute_batch(
            "INSERT INTO accounts (id, kind, name, payload)
             SELECT id, kind, name, payload FROM legacy_accounts;
             DROP TABLE legacy_accounts;",
        )?;
    }
    Ok(())
}

fn migrate_to_v2(connection: &Connection) -> Result<()> {
    connection.execute_batch(
        "ALTER TABLE accounts ADD COLUMN purchase_local_ticks INTEGER;
         ALTER TABLE accounts ADD COLUMN purchase_amount_cents INTEGER;
         CREATE TABLE settings (
             id INTEGER PRIMARY KEY CHECK (id = 1),
             archive_retention_days INTEGER NOT NULL CHECK (archive_retention_days BETWEEN 0 AND 2147483647)
         );
         INSERT INTO settings VALUES (1, 15);
         PRAGMA user_version = 2;",
    )?;
    Ok(())
}

fn migrate_to_v3(connection: &Connection) -> Result<()> {
    connection.create_scalar_function(
        "local_archive_day",
        1,
        FunctionFlags::SQLITE_UTF8,
        |ctx| {
            let ticks: i64 = ctx.get(0)?;
            if !(0..(LAST_DOTNET_DAY + 1) * TICKS_PER_DAY).contains(&ticks) {
                return Err(rusqlite::Error::UserFunctionError(
                    io::Error::new(io::ErrorKind::InvalidData, "Invalid .NET archive timestamp")
                        .into(),
                ));
            }
            let seconds = ticks / TICKS_PER_SECOND - UNIX_EPOCH_DOTNET_SECONDS;
            let nanos = (ticks % TICKS_PER_SECOND) as u32 * 100;
            let utc =
                DateTime::from_timestamp(seconds, nanos).expect(".NET ticks fit chrono dates");
            // DateTime.ToLocalTime saturates at the ends of the .NET date range.
            let local_day =
                i64::from(utc.with_timezone(&Local).date_naive().num_days_from_ce()) - 1;
            Ok(local_day.clamp(0, LAST_DOTNET_DAY))
        },
    )?;
    connection.execute_batch(&format!(
        "ALTER TABLE accounts RENAME COLUMN archived_utc_ticks TO archived_day;
         ALTER TABLE accounts RENAME COLUMN purchase_local_ticks TO purchase_day;
         UPDATE accounts SET archived_day = local_archive_day(archived_day) WHERE archived_day IS NOT NULL;
         UPDATE accounts SET purchase_day = purchase_day / {TICKS_PER_DAY} WHERE purchase_day IS NOT NULL;
         PRAGMA user_version = 3;",
    ))?;
    Ok(())
}

fn retention_days(connection: &Connection) -> Result<u32> {
    let days: i32 = connection.query_row(
        "SELECT archive_retention_days FROM settings WHERE id = 1",
        [],
        |row| row.get(0),
    )?;
    Ok(u32::try_from(days)?)
}

fn day_number(date: NaiveDate) -> Result<i64> {
    let day = i64::from(date.num_days_from_ce()) - 1;
    ensure!(
        (0..=LAST_DOTNET_DAY).contains(&day),
        "Date is outside the .NET date range"
    );
    Ok(day)
}

fn read_account(row: &Row<'_>, archive_reason: Option<String>) -> rusqlite::Result<Account> {
    let kind = match row.get::<_, i64>(1)? {
        1 => Kind::Credentials,
        2 => Kind::Extraction,
        other => return Err(rusqlite::Error::IntegralValueOutOfRange(1, other)),
    };
    Ok(Account {
        id: row.get(0)?,
        kind,
        name: row.get(2)?,
        archive_reason,
    })
}

fn read_purchase(row: &Row<'_>, first_column: usize) -> Result<Purchase> {
    let date = match row.get::<_, Option<i64>>(first_column)? {
        Some(day @ 0..=LAST_DOTNET_DAY) => NaiveDate::from_num_days_from_ce_opt(day as i32 + 1),
        Some(_) => bail!("Invalid purchase date in the account database"),
        None => None,
    };
    Ok(Purchase {
        date,
        cents: row.get(first_column + 1)?,
    })
}

// Drop wipes the JSON, including any buffer replaced while growing it.
#[derive(Default)]
struct JsonBuffer(Zeroizing<Vec<u8>>);

impl Write for JsonBuffer {
    fn write(&mut self, bytes: &[u8]) -> io::Result<usize> {
        let required = self.0.len() + bytes.len();
        if required > self.0.capacity() {
            let mut grown = Zeroizing::new(Vec::with_capacity(required.max(self.0.capacity() * 2)));
            grown.extend_from_slice(&self.0);
            self.0 = grown;
        }
        self.0.extend_from_slice(bytes);
        Ok(bytes.len())
    }

    fn flush(&mut self) -> io::Result<()> {
        Ok(())
    }
}

struct DpapiOutput {
    blob: CRYPT_INTEGER_BLOB,
    plaintext: bool,
}

impl DpapiOutput {
    fn new(plaintext: bool) -> Self {
        Self {
            blob: CRYPT_INTEGER_BLOB {
                cbData: 0,
                pbData: null_mut(),
            },
            plaintext,
        }
    }

    fn as_bytes(&self) -> &[u8] {
        if self.blob.cbData == 0 {
            return &[];
        }
        // Successful DPAPI calls return an allocation of cbData bytes owned by this guard.
        unsafe { slice::from_raw_parts(self.blob.pbData, self.blob.cbData as usize) }
    }
}

impl Drop for DpapiOutput {
    fn drop(&mut self) {
        if !self.blob.pbData.is_null() {
            // The guard exclusively owns the allocation, which Windows releases via LocalFree.
            unsafe {
                if self.plaintext {
                    slice::from_raw_parts_mut(self.blob.pbData, self.blob.cbData as usize)
                        .zeroize();
                }
                LocalFree(self.blob.pbData.cast());
            }
        }
    }
}

fn input_blob(input: &[u8]) -> Result<CRYPT_INTEGER_BLOB> {
    Ok(CRYPT_INTEGER_BLOB {
        cbData: u32::try_from(input.len()).context("Account payload is too large")?,
        // DPAPI takes a const input blob even though the struct's buffer pointer is mutable.
        pbData: input.as_ptr().cast_mut(),
    })
}

fn protect(clear: &[u8]) -> Result<DpapiOutput> {
    let input = input_blob(clear)?;
    let mut output = DpapiOutput::new(false);
    // Keep the input alive and pass no entropy, prompt, or machine-scope flag.
    let ok = unsafe {
        CryptProtectData(
            &input,
            null(),
            null(),
            null(),
            null(),
            CRYPTPROTECT_UI_FORBIDDEN,
            &mut output.blob,
        )
    };
    if ok == 0 {
        return Err(io::Error::last_os_error()).context("Could not protect account details");
    }
    Ok(output)
}

fn unprotect(encrypted: &[u8]) -> Result<DpapiOutput> {
    let input = input_blob(encrypted)?;
    let mut output = DpapiOutput::new(true);
    // Keep the input alive and decline both the optional description and any prompts.
    let ok = unsafe {
        CryptUnprotectData(
            &input,
            null_mut(),
            null(),
            null(),
            null(),
            CRYPTPROTECT_UI_FORBIDDEN,
            &mut output.blob,
        )
    };
    if ok == 0 {
        return Err(io::Error::last_os_error()).context("Could not unprotect account details");
    }
    Ok(output)
}

#[cfg(test)]
mod tests;
