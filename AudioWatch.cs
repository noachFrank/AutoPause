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
    readonly MMDeviceEnumerator enumerator = new();
    readonly Dictionary<uint, string> names = new();
    readonly int selfPid = Environment.ProcessId;
    List<MMDevice> devices = [];
    DateTime devicesAt = DateTime.MinValue;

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
        // Headphones can be plugged in or switched, so look at every output device now and then.
        if ((DateTime.UtcNow - devicesAt).TotalSeconds > 5) RefreshDevices();

        string? other = null;
        var music = new List<AudioSessionControl>();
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
                    bool keep = false;
                    try
                    {
                        if (session.IsSystemSoundsSession) continue;
                        uint pid = session.GetProcessID;
                        if (pid == 0 || pid == selfPid) continue;
                        var name = NameOf(pid);
                        if (name.Length == 0) continue;
                        if (s.IsMusic(name))
                        {
                            music.Add(session);
                            keep = true;
                            continue;
                        }
                        if (other != null || s.IsIgnored(name)) continue;
                        if (session.State != NAudio.CoreAudioApi.Interfaces.AudioSessionState.AudioSessionStateActive) continue;
                        if (session.AudioMeterInformation.MasterPeakValue < s.Threshold) continue;
                        other = name;
                    }
                    finally
                    {
                        if (!keep) session.Dispose();
                    }
                }
            }
            catch
            {
                devicesAt = DateTime.MinValue; // device went away; refresh next time
            }
        }

        foreach (var old in musicSessions) old.Dispose();
        musicSessions = music;

        if (pendingRestore is { } v && music.Count > 0 && originals.Count == 0)
        {
            foreach (var m in music) TrySet(m, v);
            pendingRestore = null;
            DeleteRestoreFile();
        }
        return other;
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
        foreach (var d in devices) d.Dispose();
        devices = enumerator.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active).ToList();
        devicesAt = DateTime.UtcNow;
    }

    public void Dispose()
    {
        foreach (var m in musicSessions) m.Dispose();
        foreach (var d in devices) d.Dispose();
        enumerator.Dispose();
    }
}
