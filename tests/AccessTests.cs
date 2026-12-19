using AuraHud;
using System.Security.Cryptography;
using Newtonsoft.Json;

internal static class AccessTests
{
    public static void Run(Action<bool,string> check)
    {
        var path = Path.GetTempFileName();
        var secret = Convert.ToHexString(RandomNumberGenerator.GetBytes(20));
        var salt = RandomNumberGenerator.GetBytes(16);
        var hash = Rfc2898DeriveBytes.Pbkdf2(secret, salt, 600000, HashAlgorithmName.SHA256, 32);
        string demo = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "FRU-Rehearsal.json"));
        try
        {
            LocalAccess.Initialize(path);
            check(!LocalAccess.Active && !LocalAccess.Unlock(secret), "deny missing verifier");
            File.WriteAllText(path, $"ah-local-1${Convert.ToBase64String(salt)}${Convert.ToBase64String(hash)}");
            bool refused = false;
            try { RaidIO.Import(demo); } catch (InvalidDataException) { refused = true; }
            check(refused && !LocalAccess.Debug(new() { Debug=true }), "deny drill and debug");
            check(!new[]{"admin","debug","test","export","simulation"}.Any(LocalAccess.Help.Contains), "help text");
            for (int i=0;i<5;i++) check(!LocalAccess.Verify(secret+"x", 1000), "deny wrong secret");
            check(!LocalAccess.Verify(secret, 30000) && LocalAccess.Verify(secret, 31001), "cooldown");
            ReplayTests.Run(check);
            var t = RaidIO.Import(demo);
            t.Enabled = true;
            var config = new Configuration { Timelines=[t] };
            var backup = AuraIO.Export(config);
            var json = JsonConvert.SerializeObject(config);
            check(!json.Contains(secret) && !json.Contains("LocalAccess") && !LocalAccess.Live(t), "local only");
            var clock = new RaidClock();
            var replay = new RaidReplay(t, "ALL", t.Plans[0].skips![0], true);
            replay.Seek(clock,12,24,PartyRole.Healer);
            LocalAccess.OnLock = () => clock.Reset();
            check(LocalAccess.Command("admin off") && !LocalAccess.Active && !clock.Running, "lock ends rehearsal");
            replay.Seek(clock,12,24,PartyRole.Healer);
            check(!clock.Running && !LocalAccess.Visible(t), "cannot resume");
            check(AuraIO.TryImport(backup, out var value, out _) && value!.Timelines.Count==0, "mixed import filtered");
            check(LocalAccess.Command("admin "+secret) && LocalAccess.Active, "preserve case");
        }
        finally { LocalAccess.Lock(); LocalAccess.OnLock=null; File.Delete(path); }
    }
}
