# How the Channel check decides

The logic is in `channelCheck(ep)` in `src/AVPathInspector/wwwroot/index.html`. The evidence for these
rules is in [hardware-testing.md](hardware-testing.md).

## Is spatial sound on?

`spatialInfo(ep).on` means Windows reports at least one dynamic object. The API's "available" result
isn't enough, because it also succeeds when spatial sound is off. `idle` means available with 0
objects: spatial sound is off, or a format is selected but not active on the device.

## Rules, in order

1. **Spatial sound is on.** Pick the main session with `focusSession()`. It goes by what each app sends, never by
   its name: first an app whose surround channels carry sound, then one with more than 2 channels, then any app
   making sound, then the loudest. With more than one app playing, the verdict also lists every one of them.

   | Session meter | Windows accepts from apps | Verdict |
   |---|---|---|
   | More than 2 channels, surround active | any | OK |
   | More than 2 channels, only FL/FR active | any | The app or source is stereo |
   | 2 channels | 5.1 or better | The app is sending stereo |
   | 2 channels | stereo only | Apps must downmix before the spatial renderer |

2. **Headphones at 2 channels or fewer, spatial sound not on.** Surround is folded to stereo. If
   `sysFxDisabled` is true, the verdict names Audio enhancements as the cause. The hardware probe is
   ignored here, because a Bluetooth device can claim to accept 7.1.
3. **Other devices at 2 channels or fewer.** If the hardware accepts 5.1 or better, the Windows speaker setup
   is the downmix point. If it only accepts stereo, the device is the limit. If the probe failed, the cause is unknown.
4. **Devices at 6 channels or more.** If the surround channels are silent while FL/FR play, the downmix
   happened earlier, in the app or media server. If they are active, it's OK.

`isPhonesEp()` treats form factors 3 (headphones) and 5 (headset) and `BTH` device paths as
headphones. `downByWin`, the diagram's "set lower than hardware" flag, skips them for the reason in rule 2.

`appTips(r, name, ep)` adds steps for the specific player: VLC, a browser, or a general hint.

## What is added on top

`channelCheck(ep)` runs the rules above (`channelCheckCore`) and then adds:

- **Mono audio** (`settings.MonoAudio = 1`): the title becomes "Mono audio is on", the original title moves
  into the text, and the status becomes at least *warn*. Mono mixes every channel into one on every output,
  so no other verdict matters until it's off.
- **Virtual device** (`virtualInfo()`): the device isn't on a hardware bus (`ROOT\` or `SWD\` instance), or
  its name matches known virtual audio software. The text says the audio goes to a program that
  Windows can't follow.
- **Equalizer APO** on the device, from `fxFor()`:
  - With Audio enhancements off, Windows skips it.
  - `eqSpatial` means spatial sound is on for the device. The text says Equalizer APO only affects stereo apps,
    names the apps playing on each route, and with a surround app playing suggests the player's own equalizer.
  - If its config has `Copy:` commands, the text says it changes what each channel carries.

## The Effects details

`effectsNode()` lists the effects registered for the selected device, grouped by slot: before the mix
(SFX, legacy LFX) and after it (MFX, EFX, legacy GFX). `apoInfo()` names each effect's vendor from its
name, DLL path and publisher. The block's status is:

| Status | When |
|---|---|
| Bypassed | Audio enhancements are off (*warn* if Equalizer APO is installed on the device, otherwise *idle*) |
| Skipped by surround (*warn*) | `eqSpatial` and a surround app is playing |
| Stereo apps only | `eqSpatial` and no surround app is playing |
| Vendor name, or "N sources" | Effects are registered |
| None | No effects registered |

## Which streams go through the effects

`streamRoute(ep, session)` applies only when spatial sound is on. A session whose meter has more than 2 channels
goes to the spatial renderer and skips the device's effects (`"spatial"`). A 2-channel session goes through them
(`"mix"`). In the playback tree, a `"spatial"` row's Effects node reads *Skips effects* and its connectors are
dashed orange. The Apps and Effects details list both groups.
This was measured with Equalizer APO only; whether driver effects are skipped the same way is unknown.

These are registered effects, not confirmed loaded ones. Confirming them needs the audio engine's
loaded modules, which can't be read without admin rights.

## Constants

- `SILENT = 0.0005` (about -66 dB) and `AUDIBLE = 0.005`.
- Channel names come from the channel mask through `chNames`. Default masks: 2 channels `0x3`,
  6 channels `0x60F`, 8 channels `0x63F`.
