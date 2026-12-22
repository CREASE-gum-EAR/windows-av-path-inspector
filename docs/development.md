# Development

## Where things go

| Folder | Contents | In Git? |
|---|---|---|
| `src/` | Code that goes into the app | Yes |
| `docs/` | Documentation and its images | Yes |
| `scripts/` | Tools for working on the project | Yes |
| `.github/workflows/` | What GitHub runs automatically | Yes |
| `artifacts/` | Everything a build creates; safe to delete | No |

## Build and run

```powershell
dotnet run --project src/AVPathInspector
```

Close the app before rebuilding, because Windows locks a running exe.

For UI work, open `src/AVPathInspector/wwwroot/index.html` in any browser. It shows sample data, so
no build is needed. The page is embedded in the exe, so rebuild to see changes in the app.

To build the standalone exes into `artifacts/release`:

```powershell
.\scripts\publish.ps1
```

## Make a release

A release is a **tag** (a permanent name for one commit) plus the exes built from it.

1. Set the new `<Version>` in `src/AVPathInspector/AVPathInspector.csproj`, for example `2.1.0`.
2. In `CHANGELOG.md`, rename *Unreleased* to the version and date, for example `## 2.1.0 - 2026-12-22`. That
   section becomes the release notes, and the workflow stops if it can't find it.
3. Commit both and push.
4. In GitHub Desktop, open **History**, right-click that commit, choose **Create Tag**, enter `v2.1.0`, and push.
5. On GitHub, the **Actions** tab shows the *Release* workflow building. It stops if the tag and the version don't match.
6. Open **Releases**, download and try the exe from the draft, then edit the draft and choose **Publish release**.

To test the build without releasing, use **Actions → Release → Run workflow**.

Choosing the number: raise the last part for fixes (2.0.**1**), the middle for new features (2.**1**.0),
and the first for changes that break how people use it (**3**.0.0). Never move or reuse a published tag.

## Debug the page inside the app

Press F12 in the app for the browser tools. To connect from outside, start the app with a debugging port:

```powershell
$env:WEBVIEW2_ADDITIONAL_BROWSER_ARGUMENTS = '--remote-debugging-port=9333'
dotnet run --project src/AVPathInspector
```

Then read `http://127.0.0.1:9333/json` and use the DevTools Protocol (`Runtime.evaluate`).

## Update a package

Versions are pinned exactly in the csproj, so updates happen on purpose. Change one at a time, build, and run the app.

If a new CsWin32 breaks the build, it has probably moved a type to another namespace (add it to
`Native/NamespaceAnchors.cs`) or changed a signature. To see the generated code:

```powershell
dotnet build -p:EmitCompilerGeneratedFiles=true -p:CompilerGeneratedFilesOutputPath=../../artifacts/generated
```

After updating WebView2 or .NET, check that `THIRD-PARTY-NOTICES.txt` still matches their licenses.

## Ideas

- React to device changes instantly with `IMMNotificationClient` instead of polling every 2 s.
- Show HDR state through `DisplayConfigGetDeviceInfo`, and per-monitor DPI scaling.
- Show which spatial format is active by name.
- Capture exact per-stream formats with ETW. It needs admin, and whether the events carry the format is unconfirmed.
- When running as admin, list the DLLs loaded in `audiodg.exe` to confirm which registered effects really run.
- Show per-app output device choices (Settings → Volume mixer). Windows stores them in an undocumented format.
