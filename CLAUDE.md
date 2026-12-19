# Windows A/V Path Inspector

Windows desktop app (C# WinForms + WebView2) that diagrams the live audio/video path and diagnoses
where 5.1/7.1 audio gets folded to stereo.

## Commands

```powershell
dotnet run --project src/AVPathInspector   # run from source
dotnet build                               # output: artifacts/bin
.\scripts\publish.ps1                      # standalone exes: artifacts/release
```

A running copy locks its exe, so close it before rebuilding. UI-only work: open
`src/AVPathInspector/wwwroot/index.html` in a browser; it renders built-in sample data.

## Where to look

- `docs/architecture.md`: components, host/page messages, and the JSON data contract.
- `docs/diagnosis.md`: the `channelCheck()` rules. Read it before changing a verdict.
- `docs/hardware-testing.md`: what was measured on real devices. Check here before assuming how
  Windows, VLC or Chrome behaves, and add new findings here.
- `docs/development.md`: debugging, dependency updates, releases, open ideas.

## Rules

- Collectors never throw to the caller. On failure they add a string to `warnings`, which the page
  shows in its footer.
- Release every COM pointer (`Release()` helper). Meter pointers live in `_meters` until the next
  `Snapshot()`.
- Don't hand-declare COM interfaces; CsWin32 generates them from `NativeMethods.txt`.
- The C# JSON keys and `index.html` are one contract. Change both sides together.
- Keep `index.html` free of external resources and working standalone with sample data. It is
  embedded in the exe, so rebuild to see changes in the app.
- Package versions are pinned exactly. The app version is set only in `AVPathInspector.csproj`.
- Keep personal details (device names, IP addresses, file names) out of docs and sample data.
- Update the docs and `CHANGELOG.md` in the same commit as the change.
