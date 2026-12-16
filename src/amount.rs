const MAX_CENTS: i64 = 999_999_999_999_999;

pub(crate) fn parse_cents(text: &str) -> Result<Option<i64>, &'static str> {
    const INVALID: &str = "购买金额请输入非负数字，最多 13 位整数和 2 位小数，或留空。";
    let text = text.trim();
    if text.is_empty() {
        return Ok(None);
    }
    let (integer, fraction) = text.split_once('.').unwrap_or((text, ""));
    if integer.is_empty() && fraction.is_empty() || fraction.len() > 2 {
        return Err(INVALID);
    }
    let digits = |text: &str| {
        if text.is_empty() {
            Ok(0_i64)
        } else if text.bytes().all(|byte| byte.is_ascii_digit()) {
            text.parse::<i64>().map_err(|_| INVALID)
        } else {
            Err(INVALID)
        }
    };
    let whole = digits(integer)?;
    let fractional = digits(fraction)? * if fraction.len() == 1 { 10 } else { 1 };
    whole
        .checked_mul(100)
        .and_then(|value| value.checked_add(fractional))
        .filter(|value| *value <= MAX_CENTS)
        .map(Some)
        .ok_or(INVALID)
}

pub(crate) fn format_cents(cents: i128) -> String {
    let sign = if cents < 0 { "-" } else { "" };
    let magnitude = cents.unsigned_abs();
    format!("{sign}{}.{:02}", magnitude / 100, magnitude % 100)
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn purchase_amount_keeps_cents_and_rejects_excess_precision() {
        for (text, expected) in [
            ("", None),
            ("0", Some(0)),
            (".5", Some(50)),
            ("9999999999999.99", Some(MAX_CENTS)),
        ] {
            assert_eq!(parse_cents(text), Ok(expected));
        }
        for text in [
            ".",
            "-0.01",
            "1.001",
            "10000000000000",
            "1,000",
            "99999999999999999999999999",
        ] {
            assert!(parse_cents(text).is_err(), "{text}");
        }
        assert_eq!(
            format_cents(i128::from(MAX_CENTS) + 26),
            "10000000000000.25"
        );
    }
}
