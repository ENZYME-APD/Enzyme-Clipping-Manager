# Handover: Enzyme Clipping Manager

Context for anyone (person or AI assistant) picking up work on this plugin. Last updated 28 Dec 2026.

## Status
- **Live version:** 0.1.0-beta.8 on the Rhino Package Manager (`EnzymeClippingManager`) and on GitHub Releases. Still a beta: no final 0.1.0 yet.
- **Nothing in progress.** No open issues.
- **Not yet verified:** Rhino 9 and Windows.

| Date | Version | Change |
|---|---|---|
| 11 Dec 2026 | 0.1.0-beta.3 – beta.8 | Section export fixes: flipped/mirrored drawings, Make2D's clipping side, per-plane depth, view direction follows the plane's arrow |
| 11 Dec 2026 | 0.1.0-beta.2 | Export clipping planes to section drawings (DWG/3DM) |
| 10 Dec 2026 | 0.1.0-beta.1 | First release: panel, quick and per-viewport modes, Clipping States |

## What it is
A panel listing every clipping plane with tick boxes and bulk actions (On, Off, Toggle, Solo, Flip, Zoom, All on/off). It has two modes: **Quick** (global on/off) and **Views** (one column per viewport or layout detail). **Clipping States** are saved in the .3dm and can be linked to a named view. **Export** writes one DWG and/or 3DM section drawing per plane, named after the plane. Commands: `EnzymeClippingManager`, `EnzymeClippingState`, `EnzymeClippingExport`, `EnzymeClippingOn`, `EnzymeClippingOff` (details in the README).

It was deliberately kept as a separate plugin rather than part of Quick Layers.

## Code map
| Path | Role |
|---|---|
| `plugin/EnzymeClippingManager.csproj` | net7.0 + net48, RhinoCommon 8.0.23304.9001, `<Version>` |
| `plugin/EnzymeClippingManagerPlugin.cs` | Plugin and panel registration |
| `plugin/Core/ClipOps.cs` | On/off, solo, flip, per-viewport operations |
| `plugin/Core/ClipStates.cs` | Clipping States stored in the document |
| `plugin/Core/SectionExport.cs` | Make2D-based section export to DWG/3DM |
| `plugin/Commands.cs` | Commands |
| `plugin/UI/ClippingPanel.cs`, `plugin/UI/ExportDialog.cs` | Panel and export dialog (Eto) |
| `plugin/Properties/AssemblyInfo.cs` | Plug-in GUID `0cb469f5-c68d-4655-a6e0-bbc9aee8b675`: never change it |

## Design decisions to keep
- Rhino has no global on/off for a clipping plane, only the list of viewports it cuts. **Off** empties that list and stores it in the object's user text (`EnzymeCM.Off`, `EnzymeCM.Viewports`); **On** restores it. A plane that never had a viewport is turned on in the active viewport.
- Recalling a state changes only the planes recorded in it.
- Section export: the camera looks the way the plane's arrow points; depth comes from each plane's own Depth or one value for all. Curves go to `Cut::`, `Visible::`, `Hidden::` and `Fill::` layers that mirror the model layers. All sections share a frame tied to the world origin, so parallel sections line up in CAD. The orientation logic took six beta fixes: test with real files after touching `SectionExport.cs`.
- Every change is a single Undo step.

## Open items
- [ ] Confirm section export with real project files, then release a final 0.1.0.
- [ ] Test on Rhino 9 and on Windows.

## Shared workflow for Enzyme Rhino plugins
- **Repos:** public, MIT, under ENZYME-APD. Each was created empty on GitHub and then filled from the Enzyme ID Passes template. Published as "Enzyme Digital Solutions".
- **Build:** .NET 8 SDK, `dotnet build plugin/<Name>.csproj -c Release` → `plugin/bin/Release/{net48,net7.0}/<Name>.rhp`. net7.0 is for Rhino 8/9 on Mac and Windows' default runtime; net48 for Windows Rhino set to .NET Framework.
- **Release:** bump `version:` in `yak/manifest.yml` **and** `<Version>` in the `.csproj`, push to `main`. `.github/workflows/release.yml` (windows-latest) builds both targets, packs the `.yak` (yak 0.15.1), creates a GitHub Release if that version has none, and publishes to the Rhino package server. A version already on the server is skipped.
- **Yak token:** organisation secret `YAK_TOKEN` on ENZYME-APD, shared by all plugin repos. To renew: `"/Applications/Rhino 8.app/Contents/Resources/bin/yak" login --ci` (quotes needed: the path has a space), then paste the token into the organisation secret. Never paste it into a chat or a file.
- **Check what's live:** `https://yak.rhino3d.com/packages/<PackageName>` returns the current version as JSON.
- **AI sessions in the cloud:** can build, commit, push and read workflow results through the GitHub REST API (GraphQL and Actions secrets are blocked). They can't run Rhino, so every change must be tested in Rhino by a person before a release is announced.
- **Conventions:** title "Enzyme <Name>", Yak package and assembly `Enzyme<Name>`, commands prefixed `Enzyme…`, README with Features, Install, Usage, Build, Releasing.

| Plugin | Repo | Live (28 Dec 2026) |
|---|---|---|
| Enzyme Quick Layers | [Enzyme-Quick-Layers](https://github.com/ENZYME-APD/Enzyme-Quick-Layers) | 0.2.0 |
| Enzyme Clipping Manager | [Enzyme-Clipping-Manager](https://github.com/ENZYME-APD/Enzyme-Clipping-Manager) | 0.1.0-beta.8 |
| Enzyme Align View | [Enzyme-Align-View](https://github.com/ENZYME-APD/Enzyme-Align-View) | 0.1.1 |
| Enzyme ID Passes | [Enzyme_ID_passes](https://github.com/ENZYME-APD/Enzyme_ID_passes) | 0.2.2 |
| UserText DB | [UserTextDB](https://github.com/ENZYME-APD/UserTextDB) | 1.2.0-beta (package `RhinoUserTextDatabase`; older setup with manual releases, see its HANDOVER.md) |
