# Windows A/V Path Inspector

See where your 5.1/7.1 audio gets folded to stereo on Windows.

This desktop app draws the audio and video paths through Windows as trees, from each app to the hardware
(playback, recording, camera and displays), and keeps them live. Per-channel meters show which channels really carry sound at each stage,
and a **Channel check** names the stage where surround is lost and what to change. It understands
Dolby Atmos for Headphones and Windows Sonic.

![The app showing built-in sample data](docs/images/screenshot.png)

## Download

Get the exe from the [Releases page](../../releases):

- `win-x64` for most PCs (Intel and AMD)
- `win-arm64` for ARM PCs (Snapdragon)

There is no installer. Double-click the exe to run it; admin rights aren't needed. The exe isn't
signed, so Windows SmartScreen may warn the first time: choose **More info → Run anyway**.

**Requirements:** Windows 10 version 1903 or later, or Windows 11, and the Microsoft Edge WebView2 Runtime
(included in Windows 11 and present on most Windows 10 PCs). .NET is built into the exe.

**Files it writes:** a browser cache in `%LOCALAPPDATA%\AVPathInspector` and an unpacked DLL in
`%TEMP%\.net\AVPathInspector`. Delete the exe and those two folders to remove it completely.

## Find where surround is lost

1. Play something with 5.1 or 7.1 audio. *Audio playback* shows a tree with every app that is playing on its own
   branch: its stream, the effects it goes through (or skips), and the mixer, device, driver and hardware it ends
   up on. Click a device's node to run the channel check for it.
2. Read the **Channel check** under *Audio playback*. It shows what the app sends, what the device
   outputs, and a verdict with steps to fix it.
3. Click any node or block in the diagram for its details. The **Effects** details list the processing
   registered on the device: driver effects (Realtek, Dolby, DTS, Nahimic, Waves), Windows
   enhancements, and add-ons such as Equalizer APO. It also lists audio software and settings that
   change the sound.

With spatial sound on, headphone output is always 2 channels. That is expected: what matters is how
many channels the app sends *before* Windows virtualizes them.

**Pause** freezes the display. **Refresh all** re-reads drivers, displays, settings and hardware
capabilities; devices and apps already update every 2 seconds.

### Common causes

| Cause | Fix |
|---|---|
| Audio enhancements are off, which also turns off spatial sound | Sound settings → your device → Audio enhancements → *Device Default Effects* |
| VLC 3 virtualizes to stereo itself when it detects headphones | Use *DirectX audio output* with Speaker configuration 5.1 or 7.1 |
| Chrome sends stereo to devices that Windows runs at 2 channels, such as headphones | Use a desktop player |
| Windows is set up for stereo speakers | `mmsys.cpl` → your device → *Configure* |
| *Mono audio* is on, which mixes everything into one channel | Settings → Accessibility → Audio → *Mono audio* off |
| A virtual device (VB-CABLE, Voicemeeter, Sonar) is the default | Check that program's output, or pick the real device |

The measurements behind the first three are in [docs/hardware-testing.md](docs/hardware-testing.md).

## Limits

Windows doesn't reveal the format of another app's stream directly. The app reads each audio
session's meter, which reports the channel count and level of every channel, but not the codec or
what the original file contains. Use the player's own information for that, for example VLC's
*Tools → Codec Information*.

## Build from source

You need the [.NET SDK](https://dotnet.microsoft.com/download), version 8 or later.

```powershell
dotnet run --project src/AVPathInspector
```

See [docs/development.md](docs/development.md) for builds and releases, and
[docs/architecture.md](docs/architecture.md) for how the app works.

## License

[MIT](LICENSE). The release exes include third-party software; see
[THIRD-PARTY-NOTICES.txt](THIRD-PARTY-NOTICES.txt).
