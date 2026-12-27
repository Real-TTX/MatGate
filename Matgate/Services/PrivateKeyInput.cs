namespace Matgate.Services;

// A private key as somebody pastes it into a form or an app sends it.
public static class PrivateKeyInput
{
    // Only what looks like a key, and no more than any key is long; else empty.
    public static string Clean(string? value)
    {
        var key = (value ?? "").Replace("\r\n", "\n").Trim();
        return key.Length is > 0 and <= 32 * 1024 && SshLogin.LooksLikeKey(key) ? key : "";
    }
}
