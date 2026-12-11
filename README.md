# Enzyme Clipping Manager for Rhino

A panel that lists **every clipping plane** in the file with tick boxes, so you can switch sections on and off, in bulk, without hunting for planes in the model or opening their Properties. Works in Rhino 8 and 9, on Windows and Mac.

<p align="center"><img src="assets/icon.png" width="96"></p>

## Features
- **Clipping plane list** with an On tick, the plane's name (edit it in place), its viewports and layer. Filter by name or layer.
- **Bulk actions** on the planes picked in the list: **On**, **Off**, **Toggle**, **Solo** (picked planes on, all others off), **Flip**, **Zoom**, plus **All on / All off**. Ticking a box on one of several picked rows changes all of them.
- **Two modes**
  - **Quick (global):** the tick switches a plane on or off everywhere. Handy for a fast look while modelling.
  - **Views (per viewport):** one column per open viewport and layout detail. Each tick means "this plane cuts this viewport". The active viewport is marked ●. Extra buttons: **+ Active view**, **− Active view**, **Active view only**, **All views**.
- **Off keeps the setup.** Turning a plane off remembers which viewports it cut, and turning it on puts them back. The list is saved with the object in the .3dm.
- **Clipping States:** save the current combination of planes and viewports under a name, then **Recall**, **Update**, **Rename**, **Duplicate** or **Delete** it. A state can be linked to a **named view**, so recalling it sets the camera and the sections together. States are stored inside the .3dm, so everyone who opens the file gets them.
- **Selection sync:** planes you select in the model are highlighted in the list. Right-click the list to select planes in the model, zoom to them, solo, flip or number their names ("Section 01", "Section 02"…).
- **Export drawings:** turn clipping planes (picked, all, or only those that are on) into 2D section drawings, one **DWG** and/or **3DM** per plane, **named after the plane**. Choose *Section + elevation beyond* or *Section cut only*; the depth limit comes from each plane's own Depth (Properties › Clipping plane) or one value for all, solid fills for cut areas and hidden lines. Curves land on `Cut::`, `Visible::`, `Hidden::` and `Fill::` layers that mirror your model layers (cut lines heavier). Sections share a frame tied to the world origin, so parallel sections line up when overlaid in CAD.
- Every change is a single **Undo** step.

## Commands
| Command | |
|---|---|
| `EnzymeClippingManager` | Opens the panel. |
| `EnzymeClippingState` | Recalls a Clipping State by name. Scriptable for aliases and buttons: `-_EnzymeClippingState "Section A"` |
| `EnzymeClippingExport` | Exports section drawings (DWG / 3DM) named after the planes. Planes selected in the model are offered as "picked". |
| `EnzymeClippingOn` / `EnzymeClippingOff` | Turns the selected clipping planes on or off (all planes if none is selected). |

## How on/off works
Rhino has no global on/off switch for a clipping plane, only the list of viewports it cuts. **Off** removes the plane from all of them and stores that list in the object's user text (keys `EnzymeCM.Off` and `EnzymeCM.Viewports`); **On** restores it. A plane that has never had a viewport is turned on in the active viewport. If you re-enable a plane from Rhino's own Properties panel, the Clipping Manager simply shows it as on.

Recalling a state changes only the planes recorded in it; planes created after the state was saved are left as they are.

## Install
**Package Manager (recommended):** in Rhino, run `_PackageManager`, search for **EnzymeClippingManager** and click Install. Restart Rhino and run `EnzymeClippingManager`.

**Manual:** download the `.rhp` from [Releases](../../releases) and drag it onto Rhino.
- `EnzymeClippingManager-net7.0.rhp`: Rhino 8/9 on Mac, and on Windows (default runtime)
- `EnzymeClippingManager-net48.rhp`: Windows with Rhino set to the .NET Framework runtime

## Build from source
Requires the [.NET 8 SDK](https://dotnet.microsoft.com/download).
```bash
dotnet build plugin/EnzymeClippingManager.csproj -c Release
```
Releasing: bump `version:` in `yak/manifest.yml` and `<Version>` in the `.csproj`, then push to `main`. The GitHub Action builds, creates the release and publishes to the Rhino package server with the `YAK_TOKEN` organisation secret.

## License
[MIT](LICENSE) © Enzyme APD. Developed by [Enzyme Digital Solutions](https://github.com/ENZYME-APD).
