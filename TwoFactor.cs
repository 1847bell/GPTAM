using OtpNet;

namespace GPTAccountManager;

internal static class TwoFactor
{
    public static Totp? ParseSecret(string secret)
    {
        var normalized = string.Concat(secret.Where(c => !char.IsWhiteSpace(c))).ToUpperInvariant();
        var unpadded = normalized.TrimEnd('=');
        if (unpadded.Length % 8 is 1 or 3 or 6 || unpadded.Length == 0 ||
            unpadded.Any(c => c is not (>= 'A' and <= 'Z' or >= '2' and <= '7')))
            return null;

        var key = Base32Encoding.ToBytes(unpadded);
        var canonical = Base32Encoding.ToString(key).TrimEnd('=');
        int padding = (8 - unpadded.Length % 8) % 8;
        if (unpadded != canonical ||
            (normalized.Length != unpadded.Length && normalized.Length != unpadded.Length + padding))
            return null;

        return new Totp(key, step: 30, mode: OtpHashMode.Sha1, totpSize: 6);
    }
}
