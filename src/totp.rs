use data_encoding::BASE32_NOPAD;
use hmac::{Hmac, Mac};
use sha1::Sha1;
use zeroize::Zeroizing;

pub(crate) fn key(secret: &str) -> Option<Zeroizing<Vec<u8>>> {
    let normalized = Zeroizing::new(
        secret
            .chars()
            .filter(|c| !c.is_whitespace())
            .map(|c| c.to_ascii_uppercase())
            .collect::<String>(),
    );
    let unpadded = normalized.trim_end_matches('=');
    let padding = (8 - unpadded.len() % 8) % 8;
    if unpadded.is_empty()
        || (unpadded.len() != normalized.len() && unpadded.len() + padding != normalized.len())
    {
        return None;
    }
    BASE32_NOPAD
        .decode(unpadded.as_bytes())
        .ok()
        .map(Zeroizing::new)
}

pub(crate) fn code(key: &[u8], unix_second: i64) -> u32 {
    let mut mac = Hmac::<Sha1>::new_from_slice(key).expect("HMAC accepts any key length");
    mac.update(&unix_second.div_euclid(30).to_be_bytes());
    let hash = mac.finalize().into_bytes();
    let start = usize::from(hash[19] & 0x0f);
    let number = u32::from_be_bytes([
        hash[start] & 0x7f,
        hash[start + 1],
        hash[start + 2],
        hash[start + 3],
    ]);
    number % 1_000_000
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn rfc6238_sha1_vector_and_period_boundary() {
        let secret = key("gezd gnbv gy3t qojq gezd gnbv gy3t qojq").unwrap();
        assert_eq!(code(&secret, 59), 287_082);
        assert_ne!(code(&secret, 59), code(&secret, 60));
        assert_eq!(code(&secret, 60), code(&secret, 89));
        assert_eq!(code(&secret, 1_111_111_109), 81_804);
    }

    #[test]
    fn base32_requires_valid_padding_and_unused_bits() {
        assert!(key("MY").is_some());
        assert!(key("my======").is_some());
        for invalid in ["", "A", "MZ", "MY=", "MY=======", "MY?", "AA=AA"] {
            assert!(key(invalid).is_none(), "{invalid}");
        }
    }
}
