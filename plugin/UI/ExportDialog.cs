using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Eto.Drawing;
using Eto.Forms;
using Rhino;
using Rhino.UI;
using EnzymeClippingManager.Core;

namespace EnzymeClippingManager.UI
{
  /// <summary>Options for exporting clipping planes to section drawings.</summary>
  public class ExportDialog : Dialog<bool>
  {
    readonly RadioButtonList _scope = new RadioButtonList { Orientation = Orientation.Vertical };
    readonly DropDown _content = new DropDown();
    readonly RadioButtonList _depthMode = new RadioButtonList { Orientation = Orientation.Vertical };
    readonly NumericStepper _depth = new NumericStepper { MinValue = 0, DecimalPlaces = 2, Width = 100, ToolTip = "0 = draw everything behind the cut" };
    readonly CheckBox _fill = new CheckBox { Text = "Fill cut areas (solid hatch)" };
    readonly CheckBox _hidden = new CheckBox { Text = "Hidden lines" };
    readonly CheckBox _curves = new CheckBox { Text = "Include curves from the model" };
    readonly CheckBox _dwg = new CheckBox { Text = "DWG" };
    readonly CheckBox _3dm = new CheckBox { Text = "3DM" };
    readonly CheckBox _overwrite = new CheckBox { Text = "Overwrite existing files" };
    readonly CheckBox _open = new CheckBox { Text = "Open the folder when done" };
    readonly TextBox _folder = new TextBox { Width = 300 };

    readonly List<Guid> _picked, _all, _on;
    public List<Guid> PlaneIds { get; private set; } = new List<Guid>();
    public ExportOptions Options { get; private set; }
    public bool OpenFolder => _open.Checked == true;

    public ExportDialog(RhinoDoc doc, IList<Guid> picked)
    {
      Title = "Export clipping planes to drawings";
      Padding = new Padding(10);
      Resizable = false;

      var infos = ClipOps.Infos(doc);
      _all = infos.Select(p => p.Id).ToList();
      _on = infos.Where(p => p.On).Select(p => p.Id).ToList();
      _picked = (picked ?? new List<Guid>()).Where(_all.Contains).ToList();

      _scope.Items.Add($"Picked planes ({_picked.Count})");
      _scope.Items.Add($"All planes ({_all.Count})");
      _scope.Items.Add($"Planes that are on ({_on.Count})");

      _content.Items.Add("Section + elevation beyond");
      _content.Items.Add("Section cut only");

      var s = EnzymeClippingManagerPlugin.Instance.Settings;
      _scope.SelectedIndex = _picked.Count > 0 ? 0 : s.GetInteger("Export.Scope", 1) == 2 ? 2 : 1;
      _content.SelectedIndex = s.GetInteger("Export.Content", 0);
      int withDepth = ClipOps.Planes(doc).Count(o => o.ClippingPlaneGeometry?.PlaneDepthEnabled == true);
      _depthMode.Items.Add($"Each plane's own depth ({withDepth} of {_all.Count} have one; the rest: no limit)");
      _depthMode.Items.Add("Same limit for all planes:");
      _depthMode.Items.Add("No limit");
      _depthMode.SelectedIndex = Math.Min(2, Math.Max(0, s.GetInteger("Export.DepthMode", 0)));
      _depth.Value = s.GetDouble("Export.Depth", 0);
      _depthMode.SelectedIndexChanged += (o, e) => _depth.Enabled = _depthMode.SelectedIndex == 1;
      _depth.Enabled = _depthMode.SelectedIndex == 1;
      _fill.Checked = s.GetBool("Export.Fill", true);
      _hidden.Checked = s.GetBool("Export.Hidden", false);
      _curves.Checked = s.GetBool("Export.Curves", false);
      _dwg.Checked = s.GetBool("Export.Dwg", true);
      _3dm.Checked = s.GetBool("Export.3dm", true);
      _overwrite.Checked = s.GetBool("Export.Overwrite", true);
      _open.Checked = s.GetBool("Export.Open", true);
      _folder.Text = DefaultFolder(doc, s.GetString("Export.Folder", ""));
      _content.SelectedIndexChanged += (o, e) => _hidden.Enabled = _content.SelectedIndex == 0;
      _hidden.Enabled = _content.SelectedIndex == 0;

      var browse = new Button { Text = "Browse…" };
      browse.Click += (o, e) =>
      {
        var dlg = new SelectFolderDialog { Title = "Folder for the drawings", Directory = Directory.Exists(_folder.Text) ? _folder.Text : null };
        if (dlg.ShowDialog(this) == DialogResult.Ok) _folder.Text = dlg.Directory;
      };

      var ok = new Button { Text = "Export" };
      var cancel = new Button { Text = "Cancel" };
      ok.Click += (o, e) => Accept(s);
      cancel.Click += (o, e) => Close(false);
      DefaultButton = ok; AbortButton = cancel;

      var units = doc.GetUnitSystemName(true, true, false, false);
      Content = new TableLayout
      {
        Spacing = new Size(8, 8),
        Rows =
        {
          new TableRow(new Label { Text = "Planes" }, _scope),
          new TableRow(new Label { Text = "Drawing" }, _content),
          new TableRow(new Label { Text = "Depth limit" }, new StackLayout { Spacing = 4, Items = { _depthMode, new StackLayout { Orientation = Orientation.Horizontal, Spacing = 6, Padding = new Padding(22, 0, 0, 0), Items = { _depth, new Label { Text = units, VerticalAlignment = VerticalAlignment.Center } } } } }),
          new TableRow(new Label { Text = "Options" }, new StackLayout { Spacing = 4, Items = { _fill, _hidden, _curves } }),
          new TableRow(new Label { Text = "Formats" }, new StackLayout { Orientation = Orientation.Horizontal, Spacing = 12, Items = { _dwg, _3dm } }),
          new TableRow(new Label { Text = "Folder" }, new StackLayout { Orientation = Orientation.Horizontal, Spacing = 6, Items = { _folder, browse } }),
          new TableRow(null, new StackLayout { Spacing = 4, Items = { _overwrite, _open } }),
          new TableRow(new Label { Text = "Files are named after the clipping planes." , TextColor = Colors.Gray }),
          new TableRow(null, new StackLayout { Orientation = Orientation.Horizontal, Spacing = 6, Items = { null, cancel, ok } })
        }
      };
    }

    static string DefaultFolder(RhinoDoc doc, string saved)
    {
      if (!string.IsNullOrEmpty(saved) && Directory.Exists(saved)) return saved;
      var path = doc.Path;
      if (!string.IsNullOrEmpty(path))
        return Path.Combine(Path.GetDirectoryName(path) ?? "", Path.GetFileNameWithoutExtension(path) + " sections");
      return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "Clipping sections");
    }

    void Accept(PersistentSettings s)
    {
      PlaneIds = _scope.SelectedIndex == 0 ? _picked : _scope.SelectedIndex == 2 ? _on : _all;
      if (PlaneIds.Count == 0) { MessageBox.Show(this, "There are no planes in that selection.", "Clipping Manager"); return; }
      if (_dwg.Checked != true && _3dm.Checked != true) { MessageBox.Show(this, "Pick DWG, 3DM or both.", "Clipping Manager"); return; }
      var folder = (_folder.Text ?? "").Trim();
      if (folder.Length == 0 || !Path.IsPathRooted(folder)) { MessageBox.Show(this, "Choose a folder for the drawings.", "Clipping Manager"); return; }

      Options = new ExportOptions
      {
        Content = (ExportContent)Math.Max(0, _content.SelectedIndex),
        DepthMode = (DepthMode)Math.Max(0, _depthMode.SelectedIndex),
        Depth = _depth.Value,
        FillCuts = _fill.Checked == true,
        HiddenLines = _hidden.Checked == true && _content.SelectedIndex == 0,
        IncludeCurves = _curves.Checked == true,
        Dwg = _dwg.Checked == true,
        Rhino3dm = _3dm.Checked == true,
        Overwrite = _overwrite.Checked == true,
        Folder = folder
      };

      s.SetInteger("Export.Scope", _scope.SelectedIndex);
      s.SetInteger("Export.Content", _content.SelectedIndex);
      s.SetDouble("Export.Depth", _depth.Value);
      s.SetInteger("Export.DepthMode", _depthMode.SelectedIndex);
      s.SetBool("Export.Fill", Options.FillCuts);
      s.SetBool("Export.Hidden", _hidden.Checked == true);
      s.SetBool("Export.Curves", Options.IncludeCurves);
      s.SetBool("Export.Dwg", Options.Dwg);
      s.SetBool("Export.3dm", Options.Rhino3dm);
      s.SetBool("Export.Overwrite", Options.Overwrite);
      s.SetBool("Export.Open", OpenFolder);
      s.SetString("Export.Folder", folder);
      Close(true);
    }

    /// <summary>Shows the dialog, runs the export and reports. Returns a one-line summary.</summary>
    public static string Run(RhinoDoc doc, IList<Guid> picked, Control owner)
    {
      if (ClipOps.Planes(doc).Count == 0) return "No clipping planes in this file.";
      var dlg = new ExportDialog(doc, picked);
      bool go = owner != null ? dlg.ShowModal(owner) : dlg.ShowModal(RhinoEtoApp.MainWindow);
      if (!go) return "";

      var ids = dlg.PlaneIds;
      StatusBar.ShowProgressMeter(0, ids.Count, "Exporting sections", true, true);
      List<ExportResult> results;
      try
      {
        results = SectionExport.Export(doc, ids, dlg.Options, (i, name) =>
        {
          StatusBar.UpdateProgressMeter(i, true);
          RhinoApp.SetCommandPrompt($"Drawing section {i}/{ids.Count}: {name}");
          RhinoApp.Wait();
        });
      }
      finally { StatusBar.HideProgressMeter(); }

      int ok = results.Count(r => r.Files.Count > 0);
      foreach (var r in results)
        RhinoApp.WriteLine(r.Error == null
          ? $"  {r.PlaneName}: {string.Join(", ", r.Files.Select(Path.GetFileName))} ({r.Curves} curves, depth {(r.Depth > 0 ? r.Depth.ToString("0.##") : "no limit")})"
          : $"  {r.PlaneName}: {r.Error}");
      var summary = $"Exported {ok} of {results.Count} section(s) to {dlg.Options.Folder}";
      RhinoApp.WriteLine(summary);

      var failed = results.Where(r => r.Error != null).ToList();
      if (failed.Count > 0)
        MessageBox.Show(owner, summary + "\n\nNot exported:\n" + string.Join("\n", failed.Select(r => $"• {r.PlaneName}: {r.Error}")), "Clipping Manager");

      if (dlg.OpenFolder && ok > 0)
      {
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(dlg.Options.Folder) { UseShellExecute = true }); }
        catch { /* opening the folder is a convenience */ }
      }
      return summary;
    }
  }
}
