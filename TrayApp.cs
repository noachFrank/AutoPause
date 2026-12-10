using System.Diagnostics;
using Microsoft.Win32;

namespace AutoPause;

/// <summary>
/// Tray icon + the loop: when another app makes sound while the music plays, fade the music out
/// right away and fade it back in once everything else is quiet. If the other sound goes on for a
/// while, also pause the music, and play it again (only if we paused it) when the sound stops.
/// </summary>
sealed class TrayApp : ApplicationContext
{
    const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    const string RunName = "AutoPause";
    static readonly TimeSpan Gap = TimeSpan.FromSeconds(0.4);         // a shorter dip still counts as one sound

    readonly NotifyIcon tray;
    readonly ToolStripMenuItem statusItem, enabledItem, startupItem;
    readonly System.Windows.Forms.Timer timer = new() { Interval = 100 };
    readonly System.Windows.Forms.Timer fadeTimer = new() { Interval = 15 };
    readonly Stopwatch fadeClock = new();
    readonly AudioWatch audio = new();
    readonly Music music = new();
    readonly Icon onIcon = MakeIcon(Color.FromArgb(30, 160, 90)), heldIcon = MakeIcon(Color.FromArgb(230, 140, 20)), offIcon = MakeIcon(Color.Gray);

    Settings settings = Settings.Load();
    DateTime settingsAt = File.Exists(Settings.FilePath) ? File.GetLastWriteTimeUtc(Settings.FilePath) : DateTime.MinValue;
    int ticks;
    bool busy, ready, enabled = true;

    bool pausedByUs;            // we paused the music and owe a resume
    bool pauseSeen;             // the music app has reported Paused since then (it can take a few seconds)
    bool userOverride;          // the user resumed the music while other sound played: leave it until that sound stops
    float gain = 1, gainTarget = 1; // music volume as a fraction of normal, and where the fade is heading
    DateTime loudStart, lastLoud = DateTime.MinValue;
    string lastSource = "";

    public TrayApp()
    {
        statusItem = new ToolStripMenuItem("Starting…") { Enabled = false };
        enabledItem = new ToolStripMenuItem("On", null, (_, _) => SetEnabled(!enabled)) { Checked = true };
        startupItem = new ToolStripMenuItem("Start with Windows", null, (_, _) => ToggleStartup()) { Checked = StartsWithWindows() };

        var menu = new ContextMenuStrip();
        menu.Items.AddRange([
            statusItem,
            new ToolStripSeparator(),
            enabledItem,
            startupItem,
            new ToolStripMenuItem("Edit settings…", null, (_, _) => OpenSettings()),
            new ToolStripSeparator(),
            new ToolStripMenuItem("Exit", null, (_, _) => ExitThread()),
        ]);

        tray = new NotifyIcon { Icon = onIcon, Text = "AutoPause", ContextMenuStrip = menu, Visible = true };
        tray.MouseClick += (_, e) => { if (e.Button == MouseButtons.Left) SetEnabled(!enabled); };

        timer.Tick += Tick;
        timer.Start();
        fadeTimer.Tick += FadeTick;
        _ = InitAsync();
    }

    async Task InitAsync()
    {
        try
        {
            await music.InitAsync();
            ready = true;
            SetStatus("Waiting for sound");
        }
        catch (Exception ex)
        {
            SetStatus("Can't reach Windows media controls: " + ex.Message);
        }
    }

    async void Tick(object? sender, EventArgs e)
    {
        if (busy || !ready) return;
        busy = true;
        try
        {
            if (++ticks % 15 == 0) ReloadSettingsIfChanged();
            if (!enabled) return;

            var now = DateTime.UtcNow;
            var source = audio.OtherPlaying(settings);
            if (source != null)
            {
                if (now - lastLoud > Gap) loudStart = now;
                lastLoud = now;
                lastSource = source;
            }
            bool otherPlaying = now - lastLoud <= Gap;
            double loudFor = (now - loudStart).TotalSeconds;
            double quietFor = (now - lastLoud).TotalSeconds;
            bool musicPlaying = music.IsPlaying(settings);
            bool faded = gainTarget < 1;

            if (pausedByUs && !musicPlaying) pauseSeen = true;
            if (pausedByUs && musicPlaying && pauseSeen)
            {
                pausedByUs = false; // the user started the music again by hand
                userOverride = true;
                FadeTo(1);
                SetStatus("Music resumed by hand");
            }
            if (userOverride && quietFor >= settings.ResumeAfterSeconds) userOverride = false;

            if (otherPlaying && musicPlaying && !pausedByUs && !userOverride)
            {
                if (!faded)
                {
                    FadeTo((float)Math.Clamp(settings.FadedVolume, 0, 1));
                    SetStatus($"Faded music for {lastSource}");
                }
                else if (settings.PauseAfterSeconds > 0 && loudFor >= settings.PauseAfterSeconds && gain <= gainTarget)
                {
                    if (await music.PauseAsync(settings))
                    {
                        pausedByUs = true;
                        pauseSeen = false;
                        SetStatus($"Paused music for {lastSource}");
                    }
                }
            }
            else if (pausedByUs && !otherPlaying && quietFor >= settings.ResumeAfterSeconds)
            {
                // Play even if the music still reports Playing: after a short sound the app may not
                // have reported the pause yet, and a manual resume would already have cleared pausedByUs.
                pausedByUs = false;
                await music.PlayAsync(settings);
                FadeTo(1);
                SetStatus("Resumed music");
            }
            else if (faded && !pausedByUs && !otherPlaying && quietFor >= settings.FadeBackAfterSeconds)
            {
                FadeTo(1);
                SetStatus("Waiting for sound");
            }

            // A music session that showed up mid-fade (new song, device switch) gets the faded volume too.
            if (gain < 1 && !fadeTimer.Enabled) audio.SetMusicGain(gain);
        }
        catch
        {
            // a device or session vanished mid-read; try again next tick
        }
        finally
        {
            busy = false;
        }
    }

    void FadeTo(float target)
    {
        gainTarget = target;
        if (gain == target) return;
        fadeClock.Restart();
        fadeTimer.Start();
        UpdateIcon();
    }

    void FadeTick(object? sender, EventArgs e)
    {
        double elapsed = fadeClock.Elapsed.TotalSeconds;
        fadeClock.Restart();
        double seconds = gainTarget < gain ? settings.FadeOutSeconds : settings.FadeInSeconds;
        float step = seconds <= 0 ? 1 : (float)(elapsed / seconds);
        gain = gainTarget < gain ? Math.Max(gainTarget, gain - step) : Math.Min(gainTarget, gain + step);
        try { audio.SetMusicGain(gain); } catch { }
        if (gain == gainTarget)
        {
            fadeTimer.Stop();
            UpdateIcon();
        }
    }

    /// <summary>Puts the music volume straight back to normal.</summary>
    void Unfade()
    {
        fadeTimer.Stop();
        gain = gainTarget = 1;
        try { audio.SetMusicGain(1); } catch { }
    }

    void ReloadSettingsIfChanged()
    {
        if (!File.Exists(Settings.FilePath)) return;
        var at = File.GetLastWriteTimeUtc(Settings.FilePath);
        if (at == settingsAt) return;
        settingsAt = at;
        settings = Settings.Load();
        SetStatus("Settings reloaded");
    }

    void SetEnabled(bool on)
    {
        enabled = on;
        enabledItem.Checked = on;
        if (!on && pausedByUs) _ = music.PlayAsync(settings); // don't leave the music stuck on pause
        if (!on) Unfade();
        pausedByUs = userOverride = false;
        SetStatus(on ? "Waiting for sound" : "Off (click the icon to turn on)");
    }

    void SetStatus(string text)
    {
        statusItem.Text = text;
        UpdateIcon();
        var tip = "AutoPause: " + text;
        tray.Text = tip.Length > 127 ? tip[..127] : tip;
    }

    void UpdateIcon() => tray.Icon = !enabled ? offIcon : pausedByUs || gainTarget < 1 ? heldIcon : onIcon;

    void OpenSettings()
    {
        Settings.Load(); // writes the default file if missing
        Process.Start(new ProcessStartInfo("notepad.exe", $"\"{Settings.FilePath}\""));
    }

    static bool StartsWithWindows()
    {
        using var key = Registry.CurrentUser.OpenSubKey(RunKey);
        return key?.GetValue(RunName) != null;
    }

    void ToggleStartup()
    {
        using var key = Registry.CurrentUser.CreateSubKey(RunKey);
        if (StartsWithWindows()) key.DeleteValue(RunName, false);
        else key.SetValue(RunName, $"\"{Environment.ProcessPath}\"");
        startupItem.Checked = StartsWithWindows();
    }

    /// <summary>A colored circle with a white pause sign.</summary>
    static Icon MakeIcon(Color color)
    {
        using var bmp = new Bitmap(32, 32);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            using var fill = new SolidBrush(color);
            g.FillEllipse(fill, 1, 1, 30, 30);
            g.FillRectangle(Brushes.White, 10, 8, 4, 16);
            g.FillRectangle(Brushes.White, 18, 8, 4, 16);
        }
        return Icon.FromHandle(bmp.GetHicon());
    }

    protected override void ExitThreadCore()
    {
        timer.Stop();
        Unfade();
        if (pausedByUs) music.PlayAsync(settings).Wait(1000);
        tray.Visible = false;
        tray.Dispose();
        audio.Dispose();
        base.ExitThreadCore();
    }
}
