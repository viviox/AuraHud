using System.Runtime.InteropServices;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.UI;

namespace AuraHud;

/// <summary>
/// Plays aura alert sounds. Both paths are non-blocking and fail soft (a failure is logged once, never thrown):
///  - Game UI sound effects through ClientStructs (UIGlobals.PlaySoundEffect).
///    Must be called on the main thread; the trigger engine (IFramework.Update) and the UI (UiBuilder.Draw) both are.
///  - A local .wav through WinMM PlaySound with SND_ASYNC, so the game thread never waits for audio.
/// WinMM plays one asynchronous sound at a time (a new one replaces the previous) and has no volume control;
/// it plays at the system / app mixer volume.
/// </summary>
public sealed unsafe class SoundService
{
    private const uint SndAsync = 0x0001, SndNoDefault = 0x0002, SndFilename = 0x00020000;

    [DllImport("winmm.dll", EntryPoint = "PlaySoundW", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern bool PlaySoundW(string? pszSound, IntPtr hmod, uint fdwSound);

    private readonly IPluginLog log;
    private bool gameFailed, fileFailed;

    public SoundService(IPluginLog log) => this.log = log;

    // Automatic cues share a short gate per output. Manual tests bypass it.
    private float nextGame, nextFile;
    public bool TryAlert(SoundConfig c, float now, bool preempt = false)
    {
        if (c.Source == SoundSource.File)
        {
            if ((!preempt && now < nextFile) || !PlayFile(c.FilePath)) return false;
            nextFile = now + 0.25f;
            return true;
        }
        if (c.Source != SoundSource.Game || c.GameSoundId == 0 || gameFailed || (!preempt && now < nextGame)) return false;
        PlayGame(c.GameSoundId);
        nextGame = now + 0.10f;
        return !gameFailed;
    }

    public void Play(SoundConfig c)
    {
        switch (c.Source)
        {
            case SoundSource.Game: PlayGame(c.GameSoundId); break;
            case SoundSource.File: PlayFile(c.FilePath); break;
        }
    }

    public void PlayGame(uint id)
    {
        if (id == 0 || gameFailed) return;
        try { UIGlobals.PlaySoundEffect(id); }
        catch (Exception ex)
        {
            gameFailed = true;   // don't retry (and spam) every time
            log.Warning(ex, "Game sound effect playback failed; disabling game sounds for this session.");
        }
    }

    /// <summary>Plays a rooted, existing .wav asynchronously. Returns false if the path is unusable.</summary>
    public bool PlayFile(string path)
    {
        if (!IsValidWav(path) || fileFailed) return false;
        try { return PlaySoundW(path, IntPtr.Zero, SndFilename | SndAsync | SndNoDefault); }
        catch (Exception ex)
        {
            fileFailed = true;
            log.Warning(ex, "WAV playback failed; disabling file sounds for this session.");
            return false;
        }
    }

    public static bool IsValidWav(string? path) =>
        !string.IsNullOrWhiteSpace(path)
        && Path.IsPathRooted(path)
        && path.EndsWith(".wav", StringComparison.OrdinalIgnoreCase)
        && File.Exists(path);
}
