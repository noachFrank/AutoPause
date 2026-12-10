# AutoPause

A small Windows tray app that ducks your music when something else makes sound.

When another app plays audio while your music app (Spotify by default) is playing, AutoPause fades the music
out. If the other sound keeps going for a few seconds, it pauses the music too, and plays it again once
everything else is quiet. It sets the music app's volume in the Windows volume mixer, so the app's own volume
slider is left alone.

## Use

- **Left-click** the tray icon to turn it on or off.
- **Right-click** for the menu: on/off, *Start with Windows*, *Edit settings…* and *Exit*.
- Icon colors: green = watching, orange = music faded or paused, gray = off.

## Settings

`settings.json` sits next to the exe and is reloaded as soon as you save it. Every setting is listed in the
file, with its default:

| Setting | Default | What it does |
| --- | --- | --- |
| `MusicApps` | `["Spotify"]` | The music app(s) to fade and pause |
| `IgnoreApps` | `[]` | Apps whose sound never affects the music (e.g. `"Discord"`) |
| `FadeOutSeconds` | `2` | How long the fade out takes |
| `FadeInSeconds` | `1` | How long the fade back in takes |
| `FadedVolume` | `0` | How quiet the faded music gets (0 = silent, 1 = normal) |
| `FadeBackAfterSeconds` | `0.5` | Silence needed before the music fades back in |
| `PauseAfterSeconds` | `4` | Pause the music if the other sound lasts this long (0 = never) |
| `ResumeAfterSeconds` | `1.5` | Silence needed before paused music plays again |
| `Threshold` | `0.01` | Sound level (0–1) that counts as playing |

## Build

Requires the .NET 9 SDK on Windows 10 or later.

```powershell
dotnet publish -c Release -o publish
```

Then run `publish\AutoPause.exe`.

## How it watches sound

Every 100 ms it reads the current sound level of each app's audio session. The lists of audio devices,
audio sessions and media players are cached and only re-read now and then (sessions every 2 s, devices
every 30 s, media players when Windows reports a change). Re-reading them on every tick creates objects
inside the Windows Audio service faster than Windows frees them, which eventually crashes the audio
service and can exhaust kernel memory.
