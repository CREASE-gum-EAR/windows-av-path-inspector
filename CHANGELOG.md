# Changelog

What changed in each version, newest first. Version numbers follow
[Semantic Versioning](https://semver.org): *breaking.feature.fix*.

## 2.1.0 - 2026-12-22

- Release notes on GitHub now come from this changelog instead of a list of commits.
- *Audio playback* is now a **path tree** instead of a chain of blocks: every playing app on its own branch (stream,
  effects or skipped effects, mixer or spatial renderer, device, driver, hardware), for every active playback device
  at once. Click any node for that stage's details; the channel check follows the device you click. Warnings on
  any device, not only the selected one, appear in *Needs attention*.
- *Audio recording*, *Camera capture* and *Video output* are trees too: each recording device fans out to every
  app recording from it, with its microphone permission; each camera fans out to the apps using it; each GPU fans out to the displays it drives, and a GPU with no display is shown as such.
- Scanners and multifunction printers (still-image drivers) are no longer listed as cameras.
- Camera use is now live: Media Foundation reports which app is streaming from which camera, and the camera tree
  links each app to its camera. Windows 11's privacy usage log, used before, no longer updates, so apps like Teams
  showed as not using the camera.
- Spatial sound now names the format selected in Settings (Windows Sonic, Dolby Atmos, DTS). It used to say Dolby
  whenever Dolby Access was installed, even with Windows Sonic selected.
- New **Audio effects** block in the playback and recording paths. It lists the effects registered on the
  device (driver effects, Windows enhancements, Equalizer APO), when they run, and their files.
- Equalizer APO: shows which devices it is installed on and its config.
- With spatial sound on, each playing app shows whether its stream goes through the device's effects (stereo) or
  straight to the spatial renderer (surround), and the channel check warns when a surround app skips Equalizer APO.
- Mono audio now leads the channel check when it's on.
- The channel check chooses which app to judge by what it sends, not by a list of known players, so any app
  works. With several apps playing it picks the one sending surround and lists all of them.
- Virtual devices (VB-CABLE, Voicemeeter, Sonar and similar) are marked, and the channel check explains them.
- Lists known audio software that is running and recording devices set to "Listen to this device".

## 2.0.0 - 2026-12-19

First public release. (Version 1 was a PowerShell report that was never published.)

- Live diagram of the audio and video path, with per-channel meters for every device and app.
- Channel check that names the stage where surround is folded to stereo, with steps to fix it.
- Support for Dolby Atmos for Headphones and Windows Sonic.
- Specific advice for VLC, browsers, and Audio enhancements being off.
- Standalone exes for x64 and ARM64.
