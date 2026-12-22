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
 ├─ CameraCollector     (Media Foundation callback thread; keeps the latest camera activity report)
 ├─ SystemCollector     (Task.Run worker; WMI + registry)
 │    └─ EffectsCollector  (same worker; registry + process list)
 └─ DisplayCollector    (UI thread; user32 P/Invoke)
```

## Files in `src/AVPathInspector`

| Path | Purpose |
|---|---|
| `Program.cs` | `[STAThread]` entry point. |
| `MainForm.cs` | WebView2 host, timers, JSON messages. Sends `ms-settings:` and http links to the shell. |
| `Collectors/AudioCollector.cs` | Endpoints, formats, volume, periods, shared- and exclusive-mode format probes, sessions, spatial client, live meters. Exclusive results are cached per endpoint until *Refresh all*. 64-bit only. |
| `Collectors/SystemCollector.cs` | Services, audio processes, PnP devices and drivers, GPUs, monitor EDID, multimedia/graphics registry settings, camera/mic consent, codec and Dolby/DTS packages, per-app GPU preferences. |
| `Collectors/EffectsCollector.cs` | Audio effects (APOs) registered in each endpoint's `FxProperties` registry key, with each effect's DLL and publisher; Equalizer APO's install and config (including files it `Include:`s); "Listen to this device"; known audio software found as processes or services. Only refreshed by *Refresh all*. |
| `Collectors/CameraCollector.cs` | Which process is streaming from which camera, from Media Foundation's sensor activity monitor (`MFCreateSensorActivityMonitor`, Windows 10 1809+). Windows calls back on every change; the latest report goes out with each `audio` message. |
| `Collectors/ComHelpers.cs` | Fills in the IUnknown part of CsWin32's generated v-tables from `ComWrappers`, so a generated COM interface can be implemented in C# (the camera activity callback). |
| `Collectors/DisplayCollector.cs` | Current display mode, max refresh at that resolution, highest mode, monitor ID. |
| `Native/NamespaceAnchors.cs` | Empty namespaces, so `using Windows.Win32.*` compiles whichever namespace a CsWin32 release uses. |
| `NativeMethods.txt` | The Win32 functions and COM interfaces CsWin32 should generate. |
| `NativeMethods.json` | `allowMarshaling: false` generates COM interfaces as plain structs; `preserveSigMethods: ["*"]` makes every call return its `HRESULT`, like the C headers. |
| `wwwroot/index.html` | The whole UI and the diagnosis logic. Plain JavaScript, no build step, embedded in the exe. |

`AudioCollector` reads `PROPERTYKEY` and `PROPVARIANT` through its own struct layouts, cast to the
generated pointer types, so it doesn't depend on the union member names CsWin32 happens to generate.

## The path trees

Every lane is drawn as a tree. A builder returns `makeTree(lane, cols, nodes, edges)`. Each node has a grid
position (`col`, `row`, `span`), the stage drawer it opens (`open`), and optionally `sel`: the id that
`state.sel[lane]` takes when the node is clicked, so the lane's stage nodes and drawers follow that device. A node's
`why` text puts its warning in *Needs attention* when it's on a device other than the selected one (the selected
device's warnings already come from the stage nodes).

| Lane | Builder | Shape |
|---|---|---|
| Audio playback | `pathTree()` | apps fan in to each device's mixer, then device, driver, hardware |
| Audio recording | `captureTree()` | each device's hardware, driver, endpoint, effects, engine, fanning out through the privacy gate to each recording app |
| Camera capture | in `cameraLane()` | each camera's driver, Frame Server, privacy and Media Foundation, fanning out to the apps streaming from it |
| Video output | in `displayLane()` | apps, decode and DWM fan out to each GPU's driver and adapter, then to the displays it drives |

Recording apps come from the capture endpoints' sessions. Apps the microphone privacy log shows in use with no
session are added under the default recording device, since their device isn't known. Camera apps come from
`cameraActivity`, matched to a camera by turning the sensor's symbolic link (`\\?\USB#VID_…#…#{guid}\GLOBAL`) back
into its PnP instance ID. A sensor that isn't a listed camera (a virtual camera, say) gets a branch of its own. Without
`cameraActivity` the page falls back to the privacy log's in-use flag, which doesn't say which camera.

### Audio playback

*Audio playback* is built by `pathTree()`: one row per playing app (and per recording device set
to "Listen to this device"), in seven columns: app, stream, effects, mixer, device, driver, hardware. Rows join at
each playback device's mixer node, which spans that device's rows. Every active device gets a trunk, and "show
inactive endpoints" adds the rest. `streamRoute()` decides whether a row goes through the effects or skips them.
Nodes carry the per-stage badges (what Windows accepts, speaker setup, channels to hardware, hardware maximum) and
a `why` text for warnings, which also go into *Needs attention*. `treeHTML()` lays the nodes out on a CSS grid,
and `drawTrees()` draws the connectors as SVG paths from the nodes' measured positions, after every render and on
resize.

The lane functions (`audioLane()`, `cameraLane()`, `displayLane()`) still build the stage nodes (`render-apps`,
`capture-privacy`, `cam-frameserver`, `disp-gpu` and so on) for the selected device, but they're no longer drawn:
they provide the drawer contents and the status checks. Clicking a tree node selects its device, which moves the
channel check (playback) and the drawers to that device, and opens the matching stage's drawer.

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
  privacy, codecs, gpuPrefs, audioFx, cameraActivity, warnings`. The `audio` message every 2 s carries
  `endpoints`, `processes` and `cameraActivity`.
- **`cameraActivity[]`:** `{name, symbolicLink, processes[{pid, process, streaming, mode}]}`, one per camera
  with an activity report. `mode` is `controller` (can change camera settings) or `shared`.
- **Endpoint:** `id, flow, state, isDefault, isDefaultComm, name, deviceDesc, adapter, formFactor,
  physicalSpeakers, fullRangeSpeakers, jackSubType, sysFxDisabled, ksPath, exclusiveAllowed,
  exclusivePriority, deviceFormat, mixFormat, volume, volumeDb, muted, channelCount,
  periodDefaultMs, periodMinMs, sharedProbe{"2.0","5.1","7.1"}, hwProbe{...}, sessions[]`
- **Playback endpoints also have:** `spatial{available, availableHr, dynamicObjects, staticMask}` and
  `spatialFormat`: the format picked in Settings as a lowercase `SpatialAudioFormatSubtype` GUID, `""` when spatial
  sound is off, `null` when the property is missing (all endpoints, including inactive ones)
- **Session:** `key, pid, process, displayName, state, system, volume, muted, meterChannels, channelPeaks`
- **`audioFx`:**
  - `endpoints`: keyed by the endpoint's registry GUID in lowercase, the last `{…}` of the endpoint `id`.
    Each has `slots[]` of `{slot, set, clsids[]}`, optional `modes{slot: clsids[]}`, and on recording
    devices `listen` and `listenTarget`. `slot` is LFX, GFX, SFX, MFX or EFX. `set` is legacy, composite,
    offload, compositeOffload, keyword or compositeKeyword.
  - `apos`: keyed by uppercase CLSID, `{name, className, dll, company, product, version}`.
  - `equalizerApo`: `{installPath, configPath, version, devices[], config[{file, cmd, args}], configError}`,
    or `null` if it isn't installed. `devices` uses the same lowercase GUIDs.
  - `software[]`: `{product, kind, running, items[]}`. `kind` is apo, router, virtual or eq.
