# Hardware test results

What was measured on real devices, so nobody has to rediscover it. Add new results with the date and versions.

## 2026-12-22: which app is using the camera, Windows 11 build 26300

**Setup:** a Teams meeting with video on, using a USB webcam (USB Video Class driver).

- The privacy usage log (`HKCU\…\CapabilityAccessManager\ConsentStore\webcam` and `\microphone`,
  `LastUsedTimeStart`/`Stop`) isn't updated on this build: its newest entries were from October, and Teams'
  meeting didn't appear. The Settings page reads its recent activity from elsewhere (a database under
  `C:\ProgramData\Microsoft\Windows\CapabilityAccessManager`, which needs admin rights).
- Media Foundation's sensor activity monitor reported `ms-teams` streaming the webcam in `controller` mode,
  without admin. Its symbolic link (`\\?\USB#VID_xxxx&PID_xxxx&MI_00#…#{e5323777-…}\GLOBAL`) maps back to the
  camera's PnP instance ID by replacing `#` with `\` and dropping the interface GUID.
- The monitor reports through a callback interface, which the app implements with `ComWrappers` and CsWin32's
  generated v-tables. Recording apps don't need this: their audio sessions already show them.

## 2026-12-22: which spatial format is selected, Windows 11 build 26300

**Setup:** the Bluetooth headphones, switched in Settings from Windows Sonic for Headphones to Dolby Atmos for
Headphones.

- `ISpatialAudioClient` can't tell the formats apart: with both, the headphones reported the same 8.1.4.4 bed
  (static mask `0xFFFFE`) and 128 dynamic objects. Before this, the page assumed Dolby whenever Dolby Access was
  installed.
- Comparing the endpoint's property store before and after the switch, six values changed. The simplest is
  `{8a845654-d6c3-4cd7-b4eb-243d4bd99032},2`: a blob whose last 16 bytes are the selected format's
  `SpatialAudioFormatSubtype` GUID (Sonic `b53d940c-…`, Atmos for Headphones `1459ac38-…`). On the speakers and
  the TV, which had spatial sound off, it holds all zeros. The app reads this value. It isn't documented.
- `{a45429a4-aa63-4480-b7f8-3f2552daee93},2` and up list the formats the device offers, one per value (name, Store
  app, GUID). The headphones offered Sonic, Atmos for Headphones, Atmos for speakers, DTS Headphone:X and DTS:X Ultra.
- The documented API, `Windows.Media.Devices.SpatialAudioDeviceConfiguration.ActiveSpatialAudioFormat` (Windows 10
  2004+), needs the WinRT projection, which would make the exe much larger, so it isn't used.

## 2026-12-21: audio effects, Windows 11 build 26300

**Setup:** the same PC, with Equalizer APO 1.4.2 installed on the Bluetooth headphones.

### How effects are registered

- Each endpoint's effects are in `HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\MMDevices\Audio\{Render|Capture}\{guid}\FxProperties`,
  under property set `{d04e05a6-594b-4fb6-a80d-01af5eed7d1d}`: 1 LFX, 2 GFX, 5 SFX, 6 MFX, 7 EFX as single entries (`REG_SZ`),
  13 to 15 SFX/MFX/EFX and 19 to 20 offload as composite lists (`REG_MULTI_SZ`). These are readable without admin rights.
- On the headphones, Equalizer APO wrote only the single entries 5 (pre-mix) and 6 (post-mix). The driver's composite
  lists 13 and 14 stayed in place, holding Microsoft's enhancements (`WMALFXGFXDSP.dll`) and Realtek effects.
- Equalizer APO records each device it is installed on as a subkey of `HKLM\SOFTWARE\EqualizerAPO\Child APOs`.
- Microsoft's documentation doesn't say what Windows does when a slot has both a single entry and a composite list.
  Here the Equalizer APO single entries did run next to the composite lists (see the preamp test below), so the single entry
  isn't simply ignored. Whether the composite list's effects also ran wasn't measured.

### Equalizer APO and spatial sound

Test: Equalizer APO `Preamp: -20 dB`, the Photos app playing the same film, output level compared with the app's session level.

| Spatial sound | App stream | Loudest app channel | Device output | Output ÷ app |
|---|---|---|---|---|
| Dolby Atmos, preamp 0 dB | 6 ch | 0.73 | 0.57 | 0.78 |
| Dolby Atmos, preamp -20 dB | 6 ch | 0.73 | 0.55 | 0.76 |
| Off, preamp -20 dB | 2 ch | 0.23 | 0.017 | 0.075 (about -22 dB) |

- **With spatial sound on, Equalizer APO has no effect**, although it stays registered in the same slots. The registry
  was identical in both states. The user heard the same: the preamp only worked after turning spatial sound off.
- The endpoint meter does measure after Equalizer APO, since it dropped by the preamp amount with spatial sound off.
- Windows Sonic wasn't tested.
- Microsoft doesn't document where the spatial renderer sits relative to SFX/MFX/EFX. Equalizer APO ticket
  [#323](https://sourceforge.net/p/equalizerapo/tickets/323/) (open, no developer reply) reports the same with
  Windows Sonic and Dolby Atmos, and says stereo content still works with spatial sound on.
- **Confirmed by listening, two apps at once with Dolby Atmos on:** a YouTube video in the browser (a 2-channel
  session) got quieter and louder as the Equalizer APO preamp was switched on and off, while a 5.1 film in Photos
  (a 6-channel session) stayed at full volume. So with spatial sound on, Windows splits streams by type: 2-channel
  streams go through the device's effects, and surround streams go to the spatial renderer without them. Whether
  the driver's own effects (Realtek, Windows enhancements) are skipped the same way wasn't measured.
- Equalizer APO's source (`DeviceAPOInfo.cpp`) installs in SFX/MFX on Bluetooth devices that Windows 11 combines,
  because "EFX will not work then". It logs errors, and with `HKLM\SOFTWARE\EqualizerAPO\EnableTrace` set to `true`
  also each start and stream format, to `EqualizerAPO.log` in the audio service's temp folder
  (`C:\Windows\ServiceProfiles\LocalService\AppData\Local\Temp`, admin only).
- Spatial sound on the headphones reported 0 dynamic objects with enhancements on, and Windows accepted only
  stereo from apps. Switching Spatial audio Off and back on in Sound settings restored 128 objects and shared 7.1,
  with Equalizer APO still installed. So Equalizer APO didn't cause it; the renderer can stop engaging and needs
  that toggle to come back.
- After the toggle, the Windows **Photos** app playing the 5.1 film sent a 6-channel stream into Dolby Atmos.
  Peaks over 30 s: FL .20 FR .21 FC .73 LFE 0 SL .06 SR .06. The verdict was OK. LFE stayed silent in that scene.

### Other settings

- *Mono audio* is `AccessibilityMonoMixState` in `HKCU\Software\Microsoft\Multimedia\Audio` (1 = on).
- "Listen to this device" is property `{24dbb0fc-9311-4b3d-9cf0-18ff155639d4},1` in a recording endpoint's
  `Properties` key, stored as a serialized `VT_BOOL` (type 11 in the first bytes, value at byte 8). It read false here.
  **Not yet confirmed** with Listen turned on.
- Running audio software found: Realtek Audio Universal Service and Dolby DAX API service.

## 2026-12-06: Windows 11 build 26300

**Setup:** Bluetooth A2DP headphones (Intel Bluetooth offload driver), Realtek speakers, and a TV on
NVIDIA HDMI. The source was a film with an AAC 5.1 track (`3F2R/LFE` in VLC's Codec Information).

### Spatial sound

| Device | Spatial sound | Audio enhancements | Dynamic objects | 5.1/7.1 accepted from apps |
|---|---|---|---|---|
| Headphones | Dolby Atmos | Off | 0 | No |
| Headphones | Dolby Atmos | On | 128 | Yes |
| Headphones | Windows Sonic | On | 128 | Yes |
| Speakers | Windows Sonic | On | 128 | Yes |
| TV (HDMI) | Off | On | 0 | No |

- **Turning Audio enhancements off also turns off spatial sound**, even though Settings still shows Dolby Atmos selected.
- `IsSpatialAudioStreamAvailable` returned `S_OK` in every row, so it doesn't tell you whether spatial sound is on.
- The device's own mix format stayed at 2 channels in every row.
- Off is stored as `FxProperties\{1da5d803-d492-4edd-8c23-e0c0ffee7f0e},5 = 1` in the endpoint's registry key. On
  removes the value. **Not yet confirmed:** the app reading `sysFxDisabled` as true on a live device.
- The Bluetooth endpoint accepted 7.1 in the exclusive-mode probe, which A2DP headphones can't play.

### Session meters

- **A session meter reports the app's own stream, not the Windows mix.** When the headphones began
  accepting 5.1, VLC's meter went from 2 to 6 channels while the device stayed at 2.
- **Each channel is accurate.** A 6-channel test tone at FC 0.02, SL 0.01 and SR 0.015, with the
  other channels silent, read back exactly those values.
- To play a multichannel test tone, use winmm `waveOut`. `System.Media.SoundPlayer` rejects
  `WAVE_FORMAT_EXTENSIBLE` files.

### VLC 3.0.24

- With its default output, VLC switched **Audio → Stereo Mode** to *Headphones*, and choosing
  *Original* reverted. It opened a 6-channel stream, but only FL and FR carried sound.
- Likely reason, inferred from strings in VLC's files rather than its source: VLC detects headphones
  and virtualizes the audio itself.
- **Fix:** *DirectX audio output* with Speaker configuration 5.1 (`aout=directsound` and
  `directx-audio-speaker=5.1` in `vlcrc`). The speaker option is only in the *All* preferences view.
- VLC 3 has no output module called "WASAPI". It is the back-end of *Windows Multimedia Device output*.

| Peak over 30 s | FL | FR | FC | LFE | SL | SR |
|---|---|---|---|---|---|---|
| Default output | 0.29 | 0.30 | 0 | 0 | 0 | 0 |
| DirectX, 5.1 | 0.32 | 0.28 | 0.69 | 0.47 | 0.11 | 0.13 |

### Chrome 158 with Jellyfin 12.0

- Jellyfin reported *Direct playing*, so the 5.1 track reached Chrome unchanged.
- Chrome's session meter showed 2 channels and `AudioContext.destination.maxChannelCount` was 2,
  although Windows accepted 7.1 from apps on that device.
- Chrome was therefore the downmix point. It appears to follow the device's 2-channel mix format. No
  Chrome or Jellyfin setting that changes this is known.

### Not tested

Edge, Jellyfin Media Player, Windows Media Player, and real 5.1/7.1 speakers.
