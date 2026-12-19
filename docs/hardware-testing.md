# Hardware test results

What was measured on real devices, so nobody has to rediscover it. Add new results with the date and versions.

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
