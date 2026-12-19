# How the Channel check decides

The logic is in `channelCheck(ep)` in `src/AVPathInspector/wwwroot/index.html`. The evidence for these
rules is in [hardware-testing.md](hardware-testing.md).

## Is spatial sound on?

`spatialInfo(ep).on` means Windows reports at least one dynamic object. The API's "available" result
isn't enough, because it also succeeds when spatial sound is off. `idle` means available with 0
objects: spatial sound is off, or a format is selected but not active on the device.

## Rules, in order

1. **Spatial sound is on.** Pick the main session with `focusSession()`, which prefers players and browsers.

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

## Constants

- `SILENT = 0.0005` (about -66 dB) and `AUDIBLE = 0.005`.
- Channel names come from the channel mask through `chNames`. Default masks: 2 channels `0x3`,
  6 channels `0x60F`, 8 channels `0x63F`.
