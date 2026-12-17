use super::*;

fn date(year: i32, month: u32, day: u32) -> NaiveDate {
    NaiveDate::from_ymd_opt(year, month, day).unwrap()
}

fn legacy_store(schema: &str) -> Result<(tempfile::TempDir, Store, Connection)> {
    let dir = tempfile::tempdir()?;
    let path = dir.path().join("accounts.db");
    let con = Connection::open(&path)?;
    con.execute_batch(schema)?;
    Ok((dir, Store::new(path), con))
}

const V1: &str = "CREATE TABLE accounts (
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
PRAGMA user_version = 1;";

#[test]
fn v0_migrates_legacy_credentials_and_preserves_ids() -> Result<()> {
    let (_dir, store, con) = legacy_store(
        "CREATE TABLE accounts (id INTEGER PRIMARY KEY, kind INTEGER NOT NULL,
         name TEXT NOT NULL, payload BLOB NOT NULL);",
    )?;
    let payload = protect(
        br#"{"$type":"credentials","Username":"sample","Password":"p\u0022","TotpSecret":"DEMO"}"#,
    )?;
    con.execute(
        "INSERT INTO accounts VALUES (42, 1, 'sample', ?1)",
        [payload.as_bytes()],
    )?;
    store.initialize(date(2025, 6, 5))?;

    assert_eq!(store.retention_days()?, 15);
    let active = store.list(false)?;
    assert_eq!(active[0].id, 42);
    assert_eq!(active[0].name, "sample");
    let (details, purchase, note) = store.read(42)?.unwrap();
    assert!(
        matches!(details, Details::Credentials { ref username, ref password, ref totp_secret }
        if username == "sample" && password == "p\"" && totp_secret == "DEMO")
    );
    assert!(purchase.date.is_none() && purchase.cents.is_none());
    assert_eq!(note, "sample");

    assert!(store.archive(42, date(2025, 6, 5), "封禁")?);
    assert!(!store.archive(42, date(2025, 6, 6), "到期")?);
    assert_eq!(store.list(true)?[0].archive_reason.as_deref(), Some("封禁"));
    assert!(store.restore(42)?);
    assert!(store.list(false)?[0].archive_reason.is_none());
    assert!(!store.delete_archived(42)?);
    assert!(store.archive(42, date(2025, 6, 5), "401")?);
    assert_eq!(store.list(true)?[0].archive_reason.as_deref(), Some("401"));
    assert!(store.delete_archived(42)?);
    assert!(store.read(42)?.is_none());
    assert!(store.save(None, &details, Purchase::default(), "备注")? > 42);
    Ok(())
}

#[test]
fn v1_migrates_archive_and_preserves_daily_marker() -> Result<()> {
    let (_dir, store, con) = legacy_store(V1)?;
    let payload =
        protect(br#"{"$type":"extraction","Code":"dummy","Url":"https://example.test/"}"#)?;
    let today = date(2025, 6, 5);
    con.execute(
        "INSERT INTO archive_maintenance VALUES (1, ?1)",
        [day_number(today)?],
    )?;
    con.execute(
        "INSERT INTO accounts VALUES (9, 2, 'example.test', ?1, 0)",
        [payload.as_bytes()],
    )?;
    store.initialize(today)?;

    // The .NET minimum UTC tick clamps to day 0 even in zones behind UTC.
    let archived_day: i64 = con.query_row(
        "SELECT archived_day FROM accounts WHERE id = 9",
        [],
        |row| row.get(0),
    )?;
    assert_eq!(archived_day, 0);
    let archived = store.list(true)?;
    assert_eq!(archived[0].id, 9);
    assert!(archived[0].archive_reason.is_none());
    let (details, _, note) = store.read(9)?.unwrap();
    assert!(matches!(details, Details::Extraction { code, url }
        if code == "dummy" && url == "https://example.test/"));
    assert_eq!(note, "example.test");
    store.initialize(date(2025, 6, 6))?;
    assert!(store.list(true)?.is_empty());
    Ok(())
}

#[test]
fn v2_converts_utc_archive_ticks_and_local_purchase_ticks() -> Result<()> {
    let (_dir, store, con) = legacy_store(V1)?;
    con.execute_batch(
        "ALTER TABLE accounts ADD COLUMN purchase_local_ticks INTEGER;
         ALTER TABLE accounts ADD COLUMN purchase_amount_cents INTEGER;
         CREATE TABLE settings (id INTEGER PRIMARY KEY, archive_retention_days INTEGER NOT NULL);
         INSERT INTO settings VALUES (1, 0);
         PRAGMA user_version = 2;",
    )?;
    let utc = date(2025, 6, 1).and_hms_opt(0, 15, 0).unwrap().and_utc();
    let expected_local_day = day_number(utc.with_timezone(&Local).date_naive())?;
    let archive_ticks = 739_402 * 864_000_000_000_i64 + 9_000_000_000;
    let purchase_ticks = 738_944 * 864_000_000_000_i64 + 468_000_000_000;
    let cents = 999_999_999_999_999_i64;
    con.execute(
        "INSERT INTO accounts VALUES (7, 2, 'example.test', X'01', ?1, ?2, ?3)",
        params![archive_ticks, purchase_ticks, cents],
    )?;
    store.initialize(date(2025, 6, 5))?;

    let archived_day: i64 = con.query_row(
        "SELECT archived_day FROM accounts WHERE id = 7",
        [],
        |row| row.get(0),
    )?;
    assert_eq!(archived_day, expected_local_day);
    let day = date(2024, 2, 29);
    let rows = store.purchases(Some(day), Some(day))?;
    assert_eq!(rows.len(), 1);
    assert!(rows[0].archived);
    assert_eq!(rows[0].purchase.date, Some(day));
    assert_eq!(rows[0].purchase.cents, Some(cents));
    assert_eq!(store.retention_days()?, 0);
    assert!(store.purchases(Some(date(2024, 3, 1)), None)?.is_empty());
    Ok(())
}

#[test]
fn archive_cleanup_is_strict_daily_and_rolls_back_on_failure() -> Result<()> {
    let (_dir, store, con) = legacy_store("")?;
    let today = date(2025, 6, 20);
    store.initialize(date(2025, 6, 19))?;
    store.set_retention_days(0)?;
    con.execute(
        "INSERT INTO accounts (id, kind, name, payload, archived_day) VALUES
         (1, 1, 'old', X'01', ?1), (2, 1, 'edge', X'02', ?2),
         (3, 1, 'active', X'03', NULL)",
        params![day_number(date(2025, 6, 4))?, day_number(date(2025, 6, 5))?],
    )?;
    store.initialize(today)?;
    assert_eq!(store.list(true)?.len(), 2);
    store.set_retention_days(15)?;
    con.execute_batch(
        "CREATE TRIGGER reject_cleanup BEFORE DELETE ON accounts
         BEGIN SELECT RAISE(ABORT, 'test deletion failure'); END;",
    )?;
    assert!(store.initialize(today).is_err());
    con.execute_batch("DROP TRIGGER reject_cleanup;")?;
    store.initialize(today)?;
    assert_eq!(store.list(true)?[0].id, 2);
    assert_eq!(store.list(true)?.len(), 1);

    assert!(store.archive(3, date(2025, 6, 4), "到期")?);
    store.initialize(today)?;
    store.initialize(date(2025, 6, 19))?;
    assert_eq!(store.list(true)?.len(), 2);
    store.initialize(date(2025, 6, 21))?;
    assert!(store.list(true)?.is_empty());
    Ok(())
}

#[test]
fn saved_payload_matches_legacy_json_and_finance_keeps_amount_only_rows() -> Result<()> {
    let dir = tempfile::tempdir()?;
    let path = dir.path().join("nested").join("accounts.db");
    let store = Store::new(path.clone());
    let details = Details::Extraction {
        code: "sample\n码".into(),
        url: "https://例子.test/private?value=demo".into(),
    };
    let purchase = Purchase {
        date: None,
        cents: Some(1_234),
    };
    assert!(store.save(None, &details, purchase, "备注").is_err());
    assert!(!path.exists());
    store.initialize(date(2025, 6, 5))?;
    assert!(store.save(None, &details, purchase, " \u{3000} ").is_err());
    assert!(store.list(false)?.is_empty());
    let id = store.save(None, &details, purchase, "  示例备注  ")?;
    assert_eq!(store.read(id)?.unwrap().2, "示例备注");
    assert_eq!(store.list(false)?[0].name, "示例备注");
    let con = Connection::open(&path)?;
    let encrypted: Vec<u8> =
        con.query_row("SELECT payload FROM accounts WHERE id = ?1", [id], |r| {
            r.get(0)
        })?;
    let clear = unprotect(&encrypted)?;
    let json: serde_json::Value = serde_json::from_slice(clear.as_bytes())?;
    assert!(
        json == serde_json::json!({
            "$type": "extraction", "Code": "sample\n码", "Url": "https://例子.test/private?value=demo"
        })
    );
    let rows = store.purchases(None, None)?;
    assert_eq!(rows[0].account.name, "示例备注");
    assert_eq!(rows[0].purchase.cents, Some(1_234));
    assert!(store.purchases(None, Some(date(2025, 6, 5)))?.is_empty());
    let wrong_kind = Details::Credentials {
        username: "example".into(),
        password: "dummy".into(),
        totp_secret: "DEMO".into(),
    };
    assert!(
        store
            .save(Some(id), &wrong_kind, Purchase::default(), "备注")
            .is_err()
    );
    let day = date(2025, 6, 5);
    let updated = Purchase {
        date: Some(day),
        cents: None,
    };
    assert_eq!(store.save(Some(id), &details, updated, "新备注")?, id);
    assert!(store.archive(id, day, "其他")?);
    assert_eq!(store.list(true)?[0].name, "新备注");
    assert_eq!(store.read(id)?.unwrap().2, "新备注");
    let rows = store.purchases(Some(day), Some(day))?;
    assert_eq!(rows.len(), 1);
    assert!(rows[0].archived);
    assert_eq!(rows[0].account.name, "新备注");
    assert_eq!(rows[0].purchase.date, Some(day));
    assert!(rows[0].purchase.cents.is_none());
    drop(con);
    store.delete_database()?;
    assert!(store.list(false).is_err());
    assert!(!path.exists());
    Ok(())
}
