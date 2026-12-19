using System.Security.Cryptography;

namespace AuraHud;

// Deliberately separate from Configuration, exports and all server credentials.
internal static class LocalAccess
{
    internal const string Help = "/aurahud - settings | unlock - toggle edit layout | lock - leave edit layout | toggle - enable/disable overlay | tlreset - reset timeline";
    private static readonly Guid PracticeId = new("85c1a804-8287-4516-93d7-104b9eb1c77b");
    internal static bool Practice(RaidTimeline t) => t.Identity == PracticeId || t.Id == PracticeId ||
        t.Name?.StartsWith("主城演练 ·", StringComparison.Ordinal) == true ||
        t.Source?.Contains("仅用于测试，非实战攻略", StringComparison.Ordinal) == true;
    internal static bool Visible(RaidTimeline t) => Active || !Practice(t);
    internal static bool Live(RaidTimeline t) => t.Enabled && !Practice(t);
    internal static bool Debug(RaidTimeline t) => Active && t.Debug;
#if AURAHUD_ADMIN
    private static volatile bool active;
    internal static bool Active => active;
    internal static Action? OnLock;
    private static string hashFile = "";
    private static int failures;
    private static long retryAt;
    internal static void Initialize(string path)
    {
        Lock();
        hashFile = path;
        failures = 0;
        retryAt = 0;
    }
    internal static void Lock()
    {
        active = false;
        OnLock?.Invoke();
    }
    internal static bool Unlock(string value) => Verify(value, Environment.TickCount64);
    internal static bool Verify(string value, long now)
    {
        if (now < retryAt || string.IsNullOrWhiteSpace(value) || value.Length > 256) return false;
        try
        {
            if (new FileInfo(hashFile).Length > 256) return false;
            var parts = File.ReadAllText(hashFile).Trim().Split('$');
            if (parts.Length != 3 || parts[0] != "ah-local-1") return false;
            var salt = Convert.FromBase64String(parts[1]);
            var digest = Convert.FromBase64String(parts[2]);
            if (salt.Length != 16 || digest.Length != 32) return false;
            var attempt = Rfc2898DeriveBytes.Pbkdf2(value, salt, 600000, HashAlgorithmName.SHA256, 32);
            bool ok = CryptographicOperations.FixedTimeEquals(digest, attempt);
            CryptographicOperations.ZeroMemory(attempt);
            if (ok) { failures = 0; active = true; return true; }
            if (++failures >= 5) { retryAt = now + 30000; failures = 0; }
        }
        catch (Exception ex) when (ex is IOException or FormatException or UnauthorizedAccessException or ArgumentException) { }
        return false;
    }
    internal static bool Command(string args)
    {
        var parts = args.Trim().Split(' ', 2, StringSplitOptions.TrimEntries);
        if (!parts[0].Equals("admin", StringComparison.OrdinalIgnoreCase)) return false;
        if (parts.Length == 2)
        {
            if (parts[1].Equals("off", StringComparison.OrdinalIgnoreCase)) Lock();
            else Unlock(parts[1]);
        }
        return true;
    }
#else
    internal static bool Active => false;
#endif
}
