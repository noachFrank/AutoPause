using System.Diagnostics;
using System.Globalization;
using NAudio.CoreAudioApi;

namespace AutoPause;

/// <summary>
/// Reads each app's current sound level from Windows' audio sessions, and sets the music app's
/// volume in the Windows volume mixer (its own volume slider is left alone).
/// </summary>
sealed class AudioWatch : IDisposable
{
    // Asking Windows for the device and session lists creates objects inside the Windows Audio service.
    // Doing that 10 times a second (once per tick) made the service and the kernel run out of memory,
    // so the lists are cached and only re-read now and then; each tick just reads the cached sessions' levels.
    static readonly TimeSpan DeviceRefresh = TimeSpan.FromSeconds(30);
    static readonly TimeSpan SessionRefresh = TimeSpan.FromSeconds(2);

    readonly MMDeviceEnumerator enumerator = new();
    readonly Dictionary<uint, string> names = new();
    readonly int selfPid = Environment.ProcessId;
    List<MMDevice> devices = [];
    DateTime devicesAt = DateTime.MinValue;

    sealed record Tracked(AudioSessionControl Session, string Name, bool IsMusic);
    List<Tracked> tracked = [];
    DateTime sessionsAt = DateTime.MinValue;
    Settings? sessionsFor;

    List<AudioSessionControl> musicSessions = [];
    readonly Dictionary<string, float> originals = new(); // music session id -> its mixer volume before we faded it

    // Windows remembers each app's mixer volume, so if we exit mid-fade the music would stay quiet
    // for good. While faded, the normal volume is kept in this file and put back on the next start.
    static string RestoreFile => Path.Combine(AppContext.BaseDirectory, "restore-volume.txt");
    float? pendingRestore = ReadRestoreFile();

    /// <summary>
    /// The name of an app (not the music app) making sound right now, or null.
    /// Also notes the music app's sessions for <see cref="SetMusicGain"/>.
    /// </summary>
    public string? OtherPlaying(Settings s)
    {
        var now = DateTime.UtcNow;
        // Headphones can be plugged in or switched, so look at every output device now and then.
        if (now - devicesAt > DeviceRefresh) RefreshDevices();
        if (now - sessionsAt > SessionRefresh || !ReferenceEquals(s, sessionsFor)) RefreshSessions(s);

        string? other = null;
        foreach (var t in tracked)
        {
            if (t.IsMusic || s.IsIgnored(t.Name)) continue;
            try
            {
                if (t.Session.State != NAudio.CoreAudioApi.Interfaces.AudioSessionState.AudioSessionStateActive) continue;
                if (t.Session.AudioMeterInformation.MasterPeakValue < s.Threshold) continue;
                other = t.Name;
                break;
            }
            catch
            {
                sessionsAt = DateTime.MinValue; // session closed; re-read the list next tick
            }
        }
        return other;
    }

    /// <summary>Re-reads every device's session list and keeps the ones that belong to an app.</summary>
    void RefreshSessions(Settings s)
    {
        var fresh = new List<Tracked>();
        foreach (var device in devices)
        {
            try
            {
                var manager = device.AudioSessionManager;
                manager.RefreshSessions();
                var sessions = manager.Sessions;
                for (int i = 0; i < sessions.Count; i++)
                {
                    var session = sessions[i];
                    try
                    {
                        if (session.IsSystemSoundsSession) { session.Dispose(); continue; }
                        uint pid = session.GetProcessID;
                        var name = pid == 0 || pid == selfPid ? "" : NameOf(pid);
                        if (name.Length == 0) { session.Dispose(); continue; }
                        fresh.Add(new Tracked(session, name, s.IsMusic(name)));
                    }
                    catch { session.Dispose(); }
                }
            }
            catch
            {
                devicesAt = DateTime.MinValue; // device went away; refresh next time
            }
        }

        foreach (var old in tracked) old.Session.Dispose();
        tracked = fresh;
        sessionsAt = DateTime.UtcNow;
        sessionsFor = s;
        musicSessions = fresh.Where(t => t.IsMusic).Select(t => t.Session).ToList();

        if (pendingRestore is { } v && musicSessions.Count > 0 && originals.Count == 0)
        {
            foreach (var m in musicSessions) TrySet(m, v);
            pendingRestore = null;
            DeleteRestoreFile();
        }
    }

    /// <summary>Sets the music app's mixer volume to this fraction of its normal volume (1 = put it back).</summary>
    public void SetMusicGain(float gain)
    {
        if (gain >= 1)
        {
            if (originals.Count == 0) return;
            foreach (var session in musicSessions)
                if (Id(session) is { } id && originals.TryGetValue(id, out var vol)) TrySet(session, vol);
            originals.Clear();
            DeleteRestoreFile();
            return;
        }

        bool added = false;
        foreach (var session in musicSessions)
        {
            try
            {
                var id = Id(session);
                if (id == null) continue;
                if (!originals.TryGetValue(id, out var vol))
                {
                    originals[id] = vol = session.SimpleAudioVolume.Volume;
                    added = true;
                }
                session.SimpleAudioVolume.Volume = Math.Clamp(vol * gain, 0f, 1f);
            }
            catch { /* session closed */ }
        }
        if (added && originals.Count > 0) WriteRestoreFile(originals.Values.Max());
    }

    static string? Id(AudioSessionControl session)
    {
        try { return session.GetSessionInstanceIdentifier; }
        catch { return null; }
    }

    static void TrySet(AudioSessionControl session, float volume)
    {
        try { session.SimpleAudioVolume.Volume = volume; }
        catch { /* session closed */ }
    }

    static float? ReadRestoreFile()
    {
        try
        {
            if (File.Exists(RestoreFile) &&
                float.TryParse(File.ReadAllText(RestoreFile), NumberStyles.Float, CultureInfo.InvariantCulture, out var v))
                return Math.Clamp(v, 0f, 1f);
        }
        catch { }
        return null;
    }

    static void WriteRestoreFile(float volume)
    {
        try { File.WriteAllText(RestoreFile, volume.ToString(CultureInfo.InvariantCulture)); } catch { }
    }

    static void DeleteRestoreFile()
    {
        try { File.Delete(RestoreFile); } catch { }
    }

    string NameOf(uint pid)
    {
        if (names.TryGetValue(pid, out var name)) return name;
        try { name = Process.GetProcessById((int)pid).ProcessName; }
        catch { name = ""; }
        if (names.Count > 500) names.Clear();
        return names[pid] = name;
    }

    void RefreshDevices()
    {
        foreach (var t in tracked) t.Session.Dispose();
        tracked = [];
        musicSessions = [];
        foreach (var d in devices) d.Dispose();
        devices = enumerator.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active).ToList();
        devicesAt = DateTime.UtcNow;
        sessionsAt = DateTime.MinValue;
    }

    public void Dispose()
    {
        foreach (var t in tracked) t.Session.Dispose();
        foreach (var d in devices) d.Dispose();
        enumerator.Dispose();
    }
}
