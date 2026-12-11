using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using Eto.Drawing;
using Eto.Forms;
using Rhino;
using Rhino.UI;
using EnzymeClippingManager.Core;

namespace EnzymeClippingManager.UI
{
  [Guid("fe8fde1f-2699-4068-b85b-b695620561f3")]
  public class ClippingPanel : Panel, IPanel
  {
    /// <summary>One grid row. Values are edited in place by the cells, then applied in CellEdited.</summary>
    sealed class Row
    {
      public Guid Id;
      public bool On;
      public string Name;
      public string ShownName;
      public string Layer;
      public HashSet<Guid> Vps = new HashSet<Guid>();
      public string ViewsText;
    }

    const string NoNamedView = "(no named view)";

    readonly GridView _grid = new GridView { ShowHeader = true, AllowMultipleSelection = true, GridLines = GridLines.Horizontal, Height = 260 };
    readonly RadioButtonList _mode = new RadioButtonList { Orientation = Orientation.Horizontal, Spacing = new Size(10, 0) };
    readonly TextBox _filter = new TextBox { PlaceholderText = "Filter by name or layer…" };
    readonly Control _viewButtons;
    readonly ListBox _states = new ListBox { Height = 90, ToolTip = "Clipping States saved in this file. Double-click to recall." };
    readonly DropDown _namedView = new DropDown { ToolTip = "Named view restored into the active viewport when this state is recalled" };
    readonly Label _status = new Label { Text = "", Wrap = WrapMode.Word };

    List<Row> _rows = new List<Row>();
    List<ViewportRef> _viewports = new List<ViewportRef>();
    string _rowSig, _colSig, _stateSig, _rhinoSelSig;
    uint _docSerial;
    bool _dirty = true, _subscribed, _updating;

    EnzymeClippingManagerPlugin Plug => EnzymeClippingManagerPlugin.Instance;
    bool ViewsMode => _mode.SelectedIndex == 1;
    RhinoDoc Doc => RhinoDoc.FromRuntimeSerialNumber(_docSerial) ?? RhinoDoc.ActiveDoc;

    public ClippingPanel(uint documentSerialNumber)
    {
      _docSerial = documentSerialNumber;

      _mode.Items.Add(new ListItem { Text = "Quick (global)" });
      _mode.Items.Add(new ListItem { Text = "Views (per viewport)" });
      _mode.SelectedIndex = Plug.ViewsMode ? 1 : 0;
      _mode.SelectedIndexChanged += (o, e) =>
      {
        Plug.ViewsMode = ViewsMode;
        _viewButtons.Visible = ViewsMode;
        _colSig = null; Refresh();
      };

      _grid.CellEdited += OnCellEdited;
      _grid.CellDoubleClick += (o, e) => { if (e.Item is Row r && e.GridColumn?.ID != "name") Act(d => ClipOps.Zoom(d, new[] { r.Id }), redraw: false); };
      _grid.ContextMenu = BuildContextMenu();
      _filter.TextChanged += (o, e) => { _rowSig = null; Refresh(); };

      // ---------------------------------------------------------------- bulk actions
      Button B(string text, string tip, Action click) { var b = new Button { Text = text, ToolTip = tip }; b.Click += (o, e) => click(); return b; }
      TableRow R(params Control[] cs) => new TableRow(cs.Select(c => new TableCell(c, true)));
      const string selTip = "\nActs on the planes picked in the list.";

      var actions = new TableLayout
      {
        Spacing = new Size(3, 3),
        Rows =
        {
          R(B("On", "Turn the picked planes on (their viewports are kept)" + selTip, () => OnSelected("on", (d, ids) => ClipOps.SetOn(d, ids, true))),
            B("Off", "Turn the picked planes off (their viewports are remembered)" + selTip, () => OnSelected("off", (d, ids) => ClipOps.SetOn(d, ids, false))),
            B("Toggle", "Switch each picked plane" + selTip, () => OnSelected("toggle", ClipOps.Toggle)),
            B("Solo", "Turn the picked planes on and every other plane off" + selTip, () => OnSelected("solo", ClipOps.Solo))),
          R(B("All on", "Turn every clipping plane on", () => OnAll("all on", (d, ids) => ClipOps.SetOn(d, ids, true))),
            B("All off", "Turn every clipping plane off", () => OnAll("all off", (d, ids) => ClipOps.SetOn(d, ids, false))),
            B("Flip", "Reverse the clipping direction" + selTip, () => OnSelected("flip", ClipOps.Flip)),
            B("Zoom", "Zoom the active viewport to the picked planes" + selTip, () => Act(d => ClipOps.Zoom(d, SelectedIds()), redraw: false))),
          R(B("Export drawings…", "Export the planes as 2D section drawings (DWG / 3DM), one file per plane named after it", ExportDrawings))
        }
      };

      _viewButtons = new TableLayout
      {
        Spacing = new Size(3, 3),
        Rows =
        {
          R(B("+ Active view", "Also clip the active viewport" + selTip, () => OnSelected("add viewport", (d, ids) => ClipOps.SetViewport(d, ids, ActiveId(d), true))),
            B("− Active view", "Stop clipping the active viewport" + selTip, () => OnSelected("remove viewport", (d, ids) => ClipOps.SetViewport(d, ids, ActiveId(d), false)))),
          R(B("Active view only", "Clip only the active viewport" + selTip, () => OnSelected("active view only", (d, ids) => ClipOps.SetViewportsExactly(d, ids, new[] { ActiveId(d) }))),
            B("All views", "Clip every open viewport and layout detail" + selTip, () => OnSelected("all views", (d, ids) => ClipOps.SetViewportsExactly(d, ids, ClipOps.Viewports(d).Select(v => v.Id).ToList()))))
        }
      };
      _viewButtons.Visible = ViewsMode;

      // ---------------------------------------------------------------- clipping states
      _states.MouseDoubleClick += (o, e) => RecallState();
      _states.SelectedIndexChanged += (o, e) => ShowStateLink();
      _namedView.SelectedIndexChanged += (o, e) => SetStateLink();
      var states = new StackLayout
      {
        Spacing = 4,
        HorizontalContentAlignment = HorizontalAlignment.Stretch,
        Items =
        {
          new StackLayoutItem(_states),
          new TableLayout
          {
            Spacing = new Size(3, 3),
            Rows =
            {
              R(B("Recall", "Restore the picked state (and its named view)", RecallState),
                B("Save…", "Save the current planes and viewports as a new state", SaveState),
                B("Update", "Overwrite the picked state with the current planes and viewports", UpdateState)),
              R(B("Rename…", "", RenameState), B("Duplicate", "", DuplicateState), B("Delete", "", DeleteState))
            }
          },
          new TableLayout { Spacing = new Size(6, 0), Rows = { new TableRow(new Label { Text = "Named view:", VerticalAlignment = VerticalAlignment.Center }, new TableCell(_namedView, true)) } }
        }
      };

      Content = new StackLayout
      {
        Padding = new Padding(6),
        Spacing = 6,
        HorizontalContentAlignment = HorizontalAlignment.Stretch,
        Items =
        {
          _mode,
          actions,
          _viewButtons,
          _filter,
          new StackLayoutItem(_grid, true),
          new GroupBox { Text = "Clipping States", Content = states, Padding = new Padding(4) },
          _status
        }
      };

      Subscribe();
      Refresh();
    }

    static Guid ActiveId(RhinoDoc d) => ClipOps.ActiveViewport(d)?.Id ?? Guid.Empty;

    // ================================================================== events
    void Subscribe()
    {
      if (_subscribed) return;
      _subscribed = true;
      RhinoDoc.AddRhinoObject += OnObject;
      RhinoDoc.DeleteRhinoObject += OnObject;
      RhinoDoc.UndeleteRhinoObject += OnObject;
      RhinoDoc.ReplaceRhinoObject += OnReplace;
      RhinoDoc.ModifyObjectAttributes += OnAttributes;
      RhinoDoc.SelectObjects += OnSelection;
      RhinoDoc.DeselectObjects += OnSelection;
      RhinoDoc.DeselectAllObjects += OnDeselectAll;
      RhinoDoc.EndOpenDocument += OnDocSwitch;
      RhinoDoc.NewDocument += OnDocSwitch;
      RhinoDoc.ActiveDocumentChanged += OnDocSwitch;
      Rhino.Display.RhinoView.Create += OnView;
      Rhino.Display.RhinoView.Destroy += OnView;
      Rhino.Display.RhinoView.Rename += OnView;
      Rhino.Display.RhinoView.SetActive += OnView;
      RhinoApp.Idle += OnIdle;
      Plug.Changed += OnPluginChanged;
    }

    void Unsubscribe()
    {
      if (!_subscribed) return;
      _subscribed = false;
      RhinoDoc.AddRhinoObject -= OnObject;
      RhinoDoc.DeleteRhinoObject -= OnObject;
      RhinoDoc.UndeleteRhinoObject -= OnObject;
      RhinoDoc.ReplaceRhinoObject -= OnReplace;
      RhinoDoc.ModifyObjectAttributes -= OnAttributes;
      RhinoDoc.SelectObjects -= OnSelection;
      RhinoDoc.DeselectObjects -= OnSelection;
      RhinoDoc.DeselectAllObjects -= OnDeselectAll;
      RhinoDoc.EndOpenDocument -= OnDocSwitch;
      RhinoDoc.NewDocument -= OnDocSwitch;
      RhinoDoc.ActiveDocumentChanged -= OnDocSwitch;
      Rhino.Display.RhinoView.Create -= OnView;
      Rhino.Display.RhinoView.Destroy -= OnView;
      Rhino.Display.RhinoView.Rename -= OnView;
      Rhino.Display.RhinoView.SetActive -= OnView;
      RhinoApp.Idle -= OnIdle;
      Plug.Changed -= OnPluginChanged;
    }

    void OnObject(object s, Rhino.DocObjects.RhinoObjectEventArgs e) => _dirty = true;
    void OnReplace(object s, Rhino.DocObjects.RhinoReplaceObjectEventArgs e) => _dirty = true;
    void OnAttributes(object s, Rhino.DocObjects.RhinoModifyObjectAttributesEventArgs e) => _dirty = true;
    void OnSelection(object s, Rhino.DocObjects.RhinoObjectSelectionEventArgs e) => _dirty = true;
    void OnDeselectAll(object s, Rhino.DocObjects.RhinoDeselectAllObjectsEventArgs e) => _dirty = true;
    void OnDocSwitch(object s, DocumentEventArgs e) { _rowSig = _colSig = _stateSig = null; _dirty = true; }
    void OnView(object s, Rhino.Display.ViewEventArgs e) => _dirty = true;
    void OnPluginChanged(object s, EventArgs e) => _dirty = true;

    void OnIdle(object s, EventArgs e)
    {
      if (!_dirty || !Visible || _grid.IsEditing) return;
      _dirty = false;
      try { Refresh(); } catch (Exception ex) { _status.Text = "Refresh failed: " + ex.Message; }
    }

    // ================================================================== refresh
    void Refresh()
    {
      var doc = Doc;
      if (doc == null) { _grid.DataStore = null; _rows.Clear(); _status.Text = "No document"; return; }

      _viewports = ClipOps.Viewports(doc);
      var activeId = ActiveId(doc);
      var names = _viewports.ToDictionary(v => v.Id, v => v.Name);
      var infos = ClipOps.Infos(doc);

      var text = (_filter.Text ?? "").Trim();
      var shown = text.Length == 0 ? infos : infos.Where(p =>
        p.Name.IndexOf(text, StringComparison.OrdinalIgnoreCase) >= 0 ||
        p.Layer.IndexOf(text, StringComparison.OrdinalIgnoreCase) >= 0).ToList();

      _updating = true;
      try
      {
        // columns: rebuilt only when the mode or the set of viewports changes
        var colSig = (ViewsMode ? "V|" : "Q|") + activeId + "|" + string.Join(";", _viewports.Select(v => v.Id + "=" + v.Name));
        if (colSig != _colSig) { BuildColumns(activeId); _colSig = colSig; _rowSig = null; }

        Row MakeRow(PlaneInfo p) => new Row
        {
          Id = p.Id, On = p.On, Name = p.Name, ShownName = p.Name, Layer = p.Layer, Vps = new HashSet<Guid>(p.Assigned),
          ViewsText = ViewsText(p, names)
        };

        var rowSig = string.Join(";", shown.Select(p => p.Id));
        if (rowSig == _rowSig && _rows.Count == shown.Count)
        {
          // same planes: update values in place, keeping scroll and selection
          for (int i = 0; i < shown.Count; i++)
          {
            var n = MakeRow(shown[i]); var r = _rows[i];
            if (r.On == n.On && r.Name == n.Name && r.Layer == n.Layer && r.ViewsText == n.ViewsText && r.Vps.SetEquals(n.Vps)) continue;
            r.On = n.On; r.Name = n.Name; r.ShownName = n.ShownName; r.Layer = n.Layer; r.Vps = n.Vps; r.ViewsText = n.ViewsText;
            _grid.ReloadData(i);
          }
        }
        else
        {
          var keep = new HashSet<Guid>(SelectedIds());
          _rows = shown.Select(MakeRow).ToList();
          _grid.DataStore = _rows;
          _grid.SelectedRows = _rows.Select((r, i) => (r, i)).Where(t => keep.Contains(t.r.Id)).Select(t => t.i).ToList();
          _rowSig = rowSig;
        }

        // planes picked in the model are picked in the list too
        var picked = ClipOps.SelectedPlanes(doc);
        var pickedSig = string.Join(";", picked.OrderBy(g => g));
        if (pickedSig != _rhinoSelSig)
        {
          _rhinoSelSig = pickedSig;
          if (picked.Count > 0)
          {
            var set = new HashSet<Guid>(picked);
            _grid.SelectedRows = _rows.Select((r, i) => (r, i)).Where(t => set.Contains(t.r.Id)).Select(t => t.i).ToList();
          }
        }

        RefreshStates(doc);
      }
      finally { _updating = false; }

      int on = infos.Count(p => p.On);
      _status.Text = infos.Count == 0
        ? "No clipping planes in this file."
        : $"{infos.Count} clipping plane(s) · {on} on · {infos.Count - on} off" +
          (ViewsMode && activeId != Guid.Empty && names.TryGetValue(activeId, out var an) ? $" · active view: {an}" : "");
    }

    static string ViewsText(PlaneInfo p, Dictionary<Guid, string> names)
    {
      var list = p.Assigned.Where(names.ContainsKey).Select(g => names[g]).ToList();
      if (list.Count == 0) return "–";
      if (list.Count == names.Count && names.Count > 1) return "All views";
      return string.Join(", ", list);
    }

    void BuildColumns(Guid activeId)
    {
      _grid.Columns.Clear();
      _grid.Columns.Add(new GridColumn
      {
        ID = "on", HeaderText = "On", Editable = true, Width = 36, Resizable = false,
        DataCell = new CheckBoxCell { Binding = Binding.Delegate<Row, bool?>(r => r.On, (r, v) => r.On = v == true) }
      });
      _grid.Columns.Add(new GridColumn
      {
        ID = "name", HeaderText = "Clipping plane", Editable = true, Width = 140,
        DataCell = new TextBoxCell { Binding = Binding.Delegate<Row, string>(r => r.Name, (r, v) => r.Name = v) }
      });

      if (!ViewsMode)
      {
        _grid.Columns.Add(new GridColumn
        {
          ID = "views", HeaderText = "Viewports", Width = 140,
          DataCell = new TextBoxCell { Binding = Binding.Delegate<Row, string>(r => r.ViewsText) }
        });
        _grid.Columns.Add(new GridColumn
        {
          ID = "layer", HeaderText = "Layer", Expand = true,
          DataCell = new TextBoxCell { Binding = Binding.Delegate<Row, string>(r => r.Layer) }
        });
        return;
      }

      foreach (var vp in _viewports)
      {
        var id = vp.Id;
        _grid.Columns.Add(new GridColumn
        {
          ID = "vp:" + id,
          HeaderText = (id == activeId ? "● " : "") + vp.Name,
          HeaderToolTip = (vp.IsDetail ? "Layout detail: " : "Viewport: ") + vp.Name + (id == activeId ? " (active)" : ""),
          Editable = true,
          Width = Math.Max(60, Math.Min(130, 14 + vp.Name.Length * 7)),
          DataCell = new CheckBoxCell
          {
            Binding = Binding.Delegate<Row, bool?>(r => r.Vps.Contains(id), (r, v) => { if (v == true) r.Vps.Add(id); else r.Vps.Remove(id); })
          }
        });
      }
    }

    List<Row> SelectedRows() => (_grid.SelectedItems ?? Enumerable.Empty<object>()).OfType<Row>().ToList();
    List<Guid> SelectedIds() => SelectedRows().Select(r => r.Id).ToList();

    // ================================================================== editing
    void OnCellEdited(object sender, GridViewCellEventArgs e)
    {
      if (_updating || !(e.Item is Row r)) return;
      var doc = Doc; if (doc == null) return;
      var col = e.GridColumn?.ID ?? "";

      if (col == "name")
      {
        var name = (r.Name ?? "").Trim();
        if (name == r.ShownName || name == "(unnamed)") { r.Name = r.ShownName; return; }
        ClipOps.Run(doc, "rename", () => ClipOps.Rename(doc, r.Id, name));
        return;
      }

      // ticking a box on one of several picked rows applies it to all of them
      var ids = SelectedIds();
      if (!ids.Contains(r.Id)) ids = new List<Guid> { r.Id };

      if (col == "on")
      {
        bool on = r.On;
        ClipOps.Run(doc, on ? "on" : "off", () => ClipOps.SetOn(doc, ids, on));
      }
      else if (col.StartsWith("vp:") && Guid.TryParse(col.Substring(3), out var vpId))
      {
        bool add = r.Vps.Contains(vpId);
        ClipOps.Run(doc, add ? "add viewport" : "remove viewport", () => ClipOps.SetViewport(doc, ids, vpId, add));
      }
      _dirty = true;
    }

    void OnSelected(string label, Action<RhinoDoc, List<Guid>> op)
    {
      var doc = Doc; var ids = SelectedIds();
      if (doc == null) return;
      if (ids.Count == 0) { _status.Text = "Pick one or more planes in the list first."; return; }
      if (label.Contains("viewport") || label.Contains("active view"))
        if (ActiveId(doc) == Guid.Empty) { _status.Text = "No active viewport."; return; }
      ClipOps.Run(doc, label, () => op(doc, ids));
      _dirty = true;
    }

    void OnAll(string label, Action<RhinoDoc, List<Guid>> op)
    {
      var doc = Doc; if (doc == null) return;
      var ids = ClipOps.Planes(doc).Select(o => o.Id).ToList();
      ClipOps.Run(doc, label, () => op(doc, ids));
      _dirty = true;
    }

    void Act(Action<RhinoDoc> op, bool redraw = true)
    {
      var doc = Doc; if (doc == null) return;
      op(doc);
      if (redraw) doc.Views.Redraw();
      _dirty = true;
    }

    ContextMenu BuildContextMenu()
    {
      ButtonMenuItem Item(string text, Action a) { var i = new ButtonMenuItem { Text = text }; i.Click += (o, e) => a(); return i; }
      return new ContextMenu(
        Item("Select in model", () => Act(d => _status.Text = $"Selected {ClipOps.Select(d, SelectedIds())} plane(s)", redraw: false)),
        Item("Zoom to", () => Act(d => ClipOps.Zoom(d, SelectedIds()), redraw: false)),
        new SeparatorMenuItem(),
        Item("On", () => OnSelected("on", (d, ids) => ClipOps.SetOn(d, ids, true))),
        Item("Off", () => OnSelected("off", (d, ids) => ClipOps.SetOn(d, ids, false))),
        Item("Solo", () => OnSelected("solo", ClipOps.Solo)),
        Item("Flip", () => OnSelected("flip", ClipOps.Flip)),
        new SeparatorMenuItem(),
        Item("Clip active view only", () => OnSelected("active view only", (d, ids) => ClipOps.SetViewportsExactly(d, ids, new[] { ActiveId(d) }))),
        Item("Clip all views", () => OnSelected("all views", (d, ids) => ClipOps.SetViewportsExactly(d, ids, ClipOps.Viewports(d).Select(v => v.Id).ToList()))),
        new SeparatorMenuItem(),
        Item("Number names…", NumberNames),
        Item("Export drawings…", ExportDrawings));
    }

    void ExportDrawings()
    {
      var doc = Doc; if (doc == null) return;
      var msg = ExportDialog.Run(doc, SelectedIds(), this);
      if (!string.IsNullOrEmpty(msg)) _status.Text = msg;
    }

    void NumberNames()
    {
      var doc = Doc; var ids = SelectedIds();
      if (doc == null || ids.Count == 0) return;
      if (!Dialogs.ShowEditBox("Name clipping planes", "Prefix (planes are numbered in list order):", "Section ", false, out var prefix)) return;
      int n = 1;
      ClipOps.Run(doc, "rename", () => { foreach (var id in ids) ClipOps.Rename(doc, id, (prefix ?? "") + (n++).ToString("00")); });
      _dirty = true;
    }

    // ================================================================== clipping states
    string SelectedState => _states.SelectedKey;

    void RefreshStates(RhinoDoc doc)
    {
      var names = ClipStates.Names(doc);
      var views = new List<string> { NoNamedView };
      foreach (var v in doc.NamedViews) if (!string.IsNullOrEmpty(v?.Name)) views.Add(v.Name);
      var sig = string.Join("\n", names) + "||" + string.Join("\n", views);
      if (sig == _stateSig) return;
      _stateSig = sig;

      var keep = SelectedState;
      _states.Items.Clear();
      foreach (var n in names) _states.Items.Add(new ListItem { Text = n, Key = n });
      if (keep != null && names.Contains(keep)) _states.SelectedKey = keep;

      _namedView.Items.Clear();
      foreach (var v in views) _namedView.Items.Add(new ListItem { Text = v, Key = v });
      ShowStateLink();
    }

    void ShowStateLink()
    {
      var doc = Doc; if (doc == null) return;
      bool was = _updating; _updating = true;
      try
      {
        var s = SelectedState == null ? null : ClipStates.Load(doc, SelectedState);
        var key = string.IsNullOrEmpty(s?.NamedView) ? NoNamedView : s.NamedView;
        if (!_namedView.Items.Any(i => i.Key == key)) _namedView.Items.Add(new ListItem { Text = key + " (missing)", Key = key });
        _namedView.SelectedKey = key;
      }
      finally { _updating = was; }
    }

    void SetStateLink()
    {
      var doc = Doc;
      if (_updating || doc == null || SelectedState == null) return;
      var s = ClipStates.Load(doc, SelectedState);
      if (s == null) return;
      var key = _namedView.SelectedKey;
      s.NamedView = key == null || key == NoNamedView ? "" : key;
      ClipStates.Save(doc, s);
      _status.Text = s.NamedView.Length == 0 ? $"\"{s.Name}\" has no named view" : $"\"{s.Name}\" restores named view \"{s.NamedView}\"";
    }

    void RecallState()
    {
      var doc = Doc; var name = SelectedState;
      if (doc == null || name == null) return;
      _status.Text = ClipStates.Recall(doc, name);
      _dirty = true;
    }

    string LinkedViewForNew() => _namedView.SelectedKey == null || _namedView.SelectedKey == NoNamedView ? "" : _namedView.SelectedKey;

    void SaveState()
    {
      var doc = Doc; if (doc == null) return;
      if (!Dialogs.ShowEditBox("Save Clipping State", "Name:", "Section " + (ClipStates.Names(doc).Count + 1), false, out var name)) return;
      name = name?.Trim();
      if (string.IsNullOrEmpty(name)) return;
      if (ClipStates.Exists(doc, name) &&
          MessageBox.Show(this, $"Replace the Clipping State \"{name}\"?", "Clipping Manager", MessageBoxButtons.YesNo, MessageBoxType.Question) != DialogResult.Yes) return;
      ClipStates.Save(doc, ClipStates.Capture(doc, name, SelectedState == null ? LinkedViewForNew() : ""));
      _stateSig = null; RefreshStates(doc);
      _states.SelectedKey = name;
      _status.Text = $"Saved \"{name}\"";
    }

    void UpdateState()
    {
      var doc = Doc; var name = SelectedState;
      if (doc == null || name == null) return;
      var old = ClipStates.Load(doc, name);
      ClipStates.Save(doc, ClipStates.Capture(doc, name, old?.NamedView));
      _status.Text = $"Updated \"{name}\"";
    }

    void RenameState()
    {
      var doc = Doc; var name = SelectedState;
      if (doc == null || name == null) return;
      if (!Dialogs.ShowEditBox("Rename Clipping State", "New name:", name, false, out var to)) return;
      to = to?.Trim();
      if (string.IsNullOrEmpty(to) || to == name) return;
      if (!ClipStates.Rename(doc, name, to)) { _status.Text = $"Couldn't rename: \"{to}\" already exists."; return; }
      _stateSig = null; RefreshStates(doc);
      _states.SelectedKey = to;
    }

    void DuplicateState()
    {
      var doc = Doc; var name = SelectedState;
      if (doc == null || name == null) return;
      var s = ClipStates.Load(doc, name); if (s == null) return;
      var to = name + " copy"; int i = 2;
      while (ClipStates.Exists(doc, to)) to = $"{name} copy {i++}";
      s.Name = to;
      ClipStates.Save(doc, s);
      _stateSig = null; RefreshStates(doc);
      _states.SelectedKey = to;
    }

    void DeleteState()
    {
      var doc = Doc; var name = SelectedState;
      if (doc == null || name == null) return;
      if (MessageBox.Show(this, $"Delete the Clipping State \"{name}\"?", "Clipping Manager", MessageBoxButtons.YesNo, MessageBoxType.Question) != DialogResult.Yes) return;
      ClipStates.Delete(doc, name);
      _stateSig = null; RefreshStates(doc);
      _status.Text = $"Deleted \"{name}\"";
    }

    // ================================================================== IPanel
    public void PanelShown(uint documentSerialNumber, ShowPanelReason reason)
    {
      if (documentSerialNumber != 0) _docSerial = documentSerialNumber;
      Subscribe();
      _rowSig = _colSig = _stateSig = null; _dirty = true;
    }

    public void PanelHidden(uint documentSerialNumber, ShowPanelReason reason) { }

    public void PanelClosing(uint documentSerialNumber, bool onCloseDocument) => Unsubscribe();
  }
}
