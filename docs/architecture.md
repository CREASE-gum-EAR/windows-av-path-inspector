# Architecture

The C# side collects data and the web page draws it and decides the verdicts.

```
MainForm (WinForms, STA UI thread)
 ├─ WebView2 ── NavigateToString(embedded index.html)
 │     host → page  PostWebMessageAsJson:
 │        {type:"snapshot", data}                on load and on "refresh" (everything)
 │        {type:"audio", endpoints, processes}   every 2 s   (_audioTimer)
 │        {type:"meters", m:{key: number[]}}     every 50 ms (_meterTimer)
 │     page → host  chrome.webview.postMessage:
 │        {type:"refresh"}  {type:"pause", value:bool}
 ├─ AudioCollector      (UI thread; CsWin32 COM structs)
 ├─ SystemCollector     (Task.Run worker; WMI + registry)
 └─ DisplayCollector    (UI thread; user32 P/Invoke)
```

## Files in `src/AVPathInspector`

| Path | Purpose |
|---|---|
| `Program.cs` | `[STAThread]` entry point. |
| `MainForm.cs` | WebView2 host, timers, JSON messages. Sends `ms-settings:` and http links to the shell. |
| `Collectors/AudioCollector.cs` | Endpoints, formats, volume, periods, shared- and exclusive-mode format probes, sessions, spatial client, live meters. Exclusive results are cached per endpoint until *Refresh all*. 64-bit only. |
| `Collectors/SystemCollector.cs` | Services, audio processes, PnP devices and drivers, GPUs, monitor EDID, multimedia/graphics registry settings, camera/mic consent, codec and Dolby/DTS packages, per-app GPU preferences. |
| `Collectors/DisplayCollector.cs` | Current display mode, max refresh at that resolution, highest mode, monitor ID. |
| `Native/NamespaceAnchors.cs` | Empty namespaces, so `using Windows.Win32.*` compiles whichever namespace a CsWin32 release uses. |
| `NativeMethods.txt` | The Win32 functions and COM interfaces CsWin32 should generate. |
| `NativeMethods.json` | `allowMarshaling: false` generates COM interfaces as plain structs; `preserveSigMethods: ["*"]` makes every call return its `HRESULT`, like the C headers. |
| `wwwroot/index.html` | The whole UI and the diagnosis logic. Plain JavaScript, no build step, embedded in the exe. |

`AudioCollector` reads `PROPERTYKEY` and `PROPVARIANT` through its own struct layouts, cast to the
generated pointer types, so it doesn't depend on the union member names CsWin32 happens to generate.

## How the page stays live

- `LIVE.now` is a `Map` of the latest peaks per meter key. `LIVE.win` is a `Map` with a rolling 2 s window.
- Meter keys are `"ep:" + endpointId` for a device and `"s:" + sessionInstanceIdentifier` for an app
  session. Session objects carry `key` so the page can match them.
- `foldWindows()` writes the 2 s per-channel maxima into `channelPeaks`, the field the diagnosis reads.
- `paintMeters()` updates bars in place through `[data-mk][data-mi]` attributes, without re-rendering.
- Every 500 ms the page rebuilds the lane model, compares `laneSig()`, and calls `render()` only if it changed.
- An idle session reports 0 meter channels, so it gets no meter until it becomes active.
- `HOST` means running inside the app, `WAITING` means no snapshot yet, and `IS_SAMPLE` means sample data.

## Data contract

The page depends on these exact keys. WMI-derived objects use PascalCase and audio uses camelCase.

- **Top level:** `meta, services, processes, endpoints, pnp, gpus, displays, monitors, settings,
  privacy, codecs, gpuPrefs, warnings`
- **Endpoint:** `id, flow, state, isDefault, isDefaultComm, name, deviceDesc, adapter, formFactor,
  physicalSpeakers, fullRangeSpeakers, jackSubType, sysFxDisabled, ksPath, exclusiveAllowed,
  exclusivePriority, deviceFormat, mixFormat, volume, volumeDb, muted, channelCount,
  periodDefaultMs, periodMinMs, sharedProbe{"2.0","5.1","7.1"}, hwProbe{...}, sessions[]`
- **Playback endpoints also have:** `spatial{available, availableHr, dynamicObjects, staticMask}`
- **Session:** `key, pid, process, displayName, state, system, volume, muted, meterChannels, channelPeaks`
