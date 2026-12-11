using System;
using System.Linq;
using Rhino;
using Rhino.Commands;
using Rhino.Input;
using Rhino.Input.Custom;
using EnzymeClippingManager.Core;
using EnzymeClippingManager.UI;

namespace EnzymeClippingManager
{
  /// <summary>Opens the Clipping Manager panel.</summary>
  public class EnzymeClippingManagerCommand : Command
  {
    public override string EnglishName => "EnzymeClippingManager";
    protected override Result RunCommand(RhinoDoc doc, RunMode mode)
    {
      Rhino.UI.Panels.OpenPanel(typeof(ClippingPanel).GUID);
      return Result.Success;
    }
  }

  /// <summary>Recalls a Clipping State by name. Scriptable: -_EnzymeClippingState "Section A"</summary>
  public class EnzymeClippingStateCommand : Command
  {
    public override string EnglishName => "EnzymeClippingState";
    protected override Result RunCommand(RhinoDoc doc, RunMode mode)
    {
      var names = ClipStates.Names(doc);
      if (names.Count == 0) { RhinoApp.WriteLine("No Clipping States in this file."); return Result.Nothing; }
      RhinoApp.WriteLine("Clipping States: " + string.Join(", ", names));
      var gs = new GetString();
      gs.SetCommandPrompt("Clipping State to recall");
      gs.SetDefaultString(names[0]);
      if (gs.Get() != GetResult.String) return Result.Cancel;
      var name = gs.StringResult()?.Trim().Trim('"');
      var match = names.FirstOrDefault(n => string.Equals(n, name, StringComparison.OrdinalIgnoreCase));
      if (match == null) { RhinoApp.WriteLine($"No Clipping State named \"{name}\"."); return Result.Failure; }
      RhinoApp.WriteLine(ClipStates.Recall(doc, match));
      return Result.Success;
    }
  }

  /// <summary>Turns the selected clipping planes on, or all of them if none is selected.</summary>
  public class EnzymeClippingOnCommand : Command
  {
    public override string EnglishName => "EnzymeClippingOn";
    protected override Result RunCommand(RhinoDoc doc, RunMode mode)
    {
      var ids = ClipOps.SelectedPlanes(doc);
      if (ids.Count == 0) ids = ClipOps.Planes(doc).Select(o => o.Id).ToList();
      ClipOps.Run(doc, "on", () => ClipOps.SetOn(doc, ids, true));
      return Result.Success;
    }
  }

  /// <summary>Turns the selected clipping planes off, or all of them if none is selected.</summary>
  public class EnzymeClippingOffCommand : Command
  {
    public override string EnglishName => "EnzymeClippingOff";
    protected override Result RunCommand(RhinoDoc doc, RunMode mode)
    {
      var ids = ClipOps.SelectedPlanes(doc);
      if (ids.Count == 0) ids = ClipOps.Planes(doc).Select(o => o.Id).ToList();
      ClipOps.Run(doc, "off", () => ClipOps.SetOn(doc, ids, false));
      return Result.Success;
    }
  }
}

namespace EnzymeClippingManager
{
  /// <summary>Exports clipping planes to 2D section drawings (DWG / 3DM) named after the planes.</summary>
  public class EnzymeClippingExportCommand : Command
  {
    public override string EnglishName => "EnzymeClippingExport";
    protected override Result RunCommand(RhinoDoc doc, RunMode mode)
    {
      var msg = ExportDialog.Run(doc, ClipOps.SelectedPlanes(doc), null);
      if (!string.IsNullOrEmpty(msg)) RhinoApp.WriteLine(msg);
      return Result.Success;
    }
  }
}
