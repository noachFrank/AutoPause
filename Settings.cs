using System.Text.Json;

namespace AutoPause;

/// <summary>settings.json next to the exe. Edited by hand, reloaded when it changes.</summary>
sealed class Settings
{
    /// <summary>The music app(s) to fade and pause. Matched against the process name and the media session id.</summary>
    public string[] MusicApps { get; set; } = ["Spotify"];

    /// <summary>Process names whose sound never affects the music (e.g. "Discord", "Teams").</summary>
    public string[] IgnoreApps { get; set; } = [];

    /// <summary>How long the music takes to fade out once other sound starts.</summary>
    public double FadeOutSeconds { get; set; } = 2;

    /// <summary>How long the music takes to fade back in.</summary>
    public double FadeInSeconds { get; set; } = 1.0;

    /// <summary>How quiet the faded music gets, as a fraction of its normal volume (0 = silent).</summary>
    public double FadedVolume { get; set; } = 0;

    /// <summary>The music fades back in after this much silence from everything else.</summary>
    public double FadeBackAfterSeconds { get; set; } = 0.5;

    /// <summary>If the other sound lasts this long, pause the music too, so you don't miss part of the song. 0 = never pause.</summary>
    public double PauseAfterSeconds { get; set; } = 4;

    /// <summary>Paused music plays again after this much silence from everything else.</summary>
    public double ResumeAfterSeconds { get; set; } = 1.5;

    /// <summary>Sound level (0-1) that counts as playing.</summary>
    public float Threshold { get; set; } = 0.01f;

    static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    public static string FilePath => Path.Combine(AppContext.BaseDirectory, "settings.json");

    public static Settings Load()
    {
        try
        {
            var text = File.Exists(FilePath) ? File.ReadAllText(FilePath) : "";
            var s = text.Length > 0 ? JsonSerializer.Deserialize<Settings>(text) ?? new Settings() : new Settings();
            // Write back so the file lists every setting (new ones get their defaults, old ones are dropped).
            var full = JsonSerializer.Serialize(s, Json);
            if (full != text) File.WriteAllText(FilePath, full);
            return s;
        }
        catch
        {
            return new Settings(); // a typo in the file shouldn't stop the app
        }
    }

    public bool IsMusic(string name) => MusicApps.Any(m => name.Contains(m, StringComparison.OrdinalIgnoreCase));

    public bool IsIgnored(string name) => IgnoreApps.Any(m => name.Equals(m, StringComparison.OrdinalIgnoreCase));
}
