using System;
using System.Collections.Generic;
using System.Linq;
using Rhino;
using Rhino.Display;
using Rhino.DocObjects;
using Rhino.Geometry;

namespace EnzymeClippingManager.Core
{
  /// <summary>A viewport a clipping plane can clip: a model view or a layout detail.</summary>
  public sealed class ViewportRef
  {
    public Guid Id;
    public string Name;
    public RhinoViewport Viewport;
    public bool IsDetail;
  }

  /// <summary>Snapshot of one clipping plane as the panel shows it.</summary>
  public sealed class PlaneInfo
  {
    public Guid Id;
    public string Name;
    public string Layer;
    /// <summary>Clips at least one open viewport.</summary>
    public bool On;
    /// <summary>Viewports it is assigned to: the live list when on, the remembered list when off.</summary>
    public HashSet<Guid> Assigned;
  }

  /// <summary>
  /// Clipping plane operations. Rhino has no global on/off switch for a clipping plane, only the
  /// list of viewports it clips. "Off" therefore removes the plane from every viewport and remembers
  /// that list in the object's user text (keys EnzymeCM.*), so "On" can put it back exactly.
  /// The remembered list is stored in the .3dm, travels with copies and follows Undo.
  /// </summary>
  public static class ClipOps
  {
    const string KeyOff = "EnzymeCM.Off";
    const string KeyViewports = "EnzymeCM.Viewports";

    // ------------------------------------------------------------------ reading
    public static List<ClippingPlaneObject> Planes(RhinoDoc doc)
    {
      var s = new ObjectEnumeratorSettings
      {
        ObjectTypeFilter = ObjectType.ClipPlane,
        NormalObjects = true,
        LockedObjects = true,
        HiddenObjects = true,
        ReferenceObjects = true,
        IncludeLights = false,
        IncludeGrips = false
      };
      return doc.Objects.GetObjectList(s).OfType<ClippingPlaneObject>().ToList();
    }

    /// <summary>Open model viewports, then the details of every layout.</summary>
    public static List<ViewportRef> Viewports(RhinoDoc doc)
    {
      var list = new List<ViewportRef>();
      var seen = new HashSet<Guid>();
      foreach (var v in doc.Views.GetViewList(ViewTypeFilter.Model) ?? new RhinoView[0])
      {
        var vp = v.MainViewport;
        if (vp != null && seen.Add(vp.Id)) list.Add(new ViewportRef { Id = vp.Id, Name = vp.Name, Viewport = vp });
      }
      foreach (var page in doc.Views.GetPageViews() ?? new RhinoPageView[0])
        foreach (var d in page.GetDetailViews() ?? new DetailViewObject[0])
        {
          var vp = d.Viewport;
          if (vp == null || !seen.Add(vp.Id)) continue;
          var name = string.IsNullOrWhiteSpace(d.Attributes.Name) ? vp.Name : d.Attributes.Name;
          list.Add(new ViewportRef { Id = vp.Id, Name = page.PageName + " › " + name, Viewport = vp, IsDetail = true });
        }
      return list;
    }

    public static RhinoViewport ActiveViewport(RhinoDoc doc) => doc.Views.ActiveView?.ActiveViewport;

    static HashSet<Guid> Live(ClippingPlaneObject o) =>
      new HashSet<Guid>(o.ClippingPlaneGeometry?.ViewportIds() ?? new Guid[0]);

    public static PlaneInfo Info(RhinoDoc doc, ClippingPlaneObject o, ICollection<Guid> openViewports)
    {
      var live = Live(o);
      bool on = live.Any(openViewports.Contains);
      bool flaggedOff = o.Attributes.GetUserString(KeyOff) == "1";
      var layer = doc.Layers.FindIndex(o.Attributes.LayerIndex);
      return new PlaneInfo
      {
        Id = o.Id,
        Name = string.IsNullOrWhiteSpace(o.Attributes.Name) ? "(unnamed)" : o.Attributes.Name,
        Layer = layer?.FullPath ?? "",
        On = on,
        // a plane re-enabled from Rhino's own Properties panel counts as on with its live list
        Assigned = on || !flaggedOff ? live : Parse(o.Attributes.GetUserString(KeyViewports))
      };
    }

    public static List<PlaneInfo> Infos(RhinoDoc doc)
    {
      var open = new HashSet<Guid>(Viewports(doc).Select(v => v.Id));
      return Planes(doc).Select(o => Info(doc, o, open))
                        .OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase).ThenBy(p => p.Layer).ToList();
    }

    static HashSet<Guid> Parse(string s)
    {
      var set = new HashSet<Guid>();
      foreach (var part in (s ?? "").Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries))
        if (Guid.TryParse(part.Trim(), out var g)) set.Add(g);
      return set;
    }

    // ------------------------------------------------------------------ the one primitive
    /// <summary>
    /// Sets a plane to on/off with the given viewport assignment. When on, it clips exactly the
    /// open viewports in <paramref name="assigned"/>; when off, it clips none and remembers the list.
    /// </summary>
    public static void Apply(RhinoDoc doc, Guid id, bool on, ICollection<Guid> assigned, IList<ViewportRef> viewports)
    {
      if (!(doc.Objects.FindId(id) is ClippingPlaneObject o)) return;
      var live = Live(o);
      foreach (var v in viewports)
      {
        bool want = on && assigned.Contains(v.Id);
        if (want == live.Contains(v.Id)) continue;
        if (!(doc.Objects.FindId(id) is ClippingPlaneObject cur)) return;
        if (want) cur.AddClipViewport(v.Viewport, true);
        else cur.RemoveClipViewport(v.Viewport, true);
      }

      if (!(doc.Objects.FindId(id) is ClippingPlaneObject obj)) return;
      string off = on ? null : "1";
      string vps = on ? null : string.Join(",", assigned.Select(g => g.ToString()));
      var a = obj.Attributes;
      if (a.GetUserString(KeyOff) == off && a.GetUserString(KeyViewports) == vps) return;
      var attr = a.Duplicate();
      if (on) { attr.DeleteUserString(KeyOff); attr.DeleteUserString(KeyViewports); }
      else { attr.SetUserString(KeyOff, off); attr.SetUserString(KeyViewports, vps); }
      doc.Objects.ModifyAttributes(obj, attr, true);
    }

    // ------------------------------------------------------------------ batch helpers
    /// <summary>Runs a change as one Undo step, then redraws and tells panels to refresh.</summary>
    public static void Run(RhinoDoc doc, string label, Action body)
    {
      uint undo = doc.BeginUndoRecord("Clipping Manager: " + label);
      try { body(); }
      finally
      {
        doc.EndUndoRecord(undo);
        doc.Views.Redraw();
        EnzymeClippingManagerPlugin.Instance?.RaiseChanged();
      }
    }

    static Dictionary<Guid, PlaneInfo> Map(RhinoDoc doc, IList<ViewportRef> vps)
    {
      var open = new HashSet<Guid>(vps.Select(v => v.Id));
      return Planes(doc).ToDictionary(o => o.Id, o => Info(doc, o, open));
    }

    /// <summary>On/off keeping each plane's viewport list. A plane with no list goes to the active viewport.</summary>
    public static void SetOn(RhinoDoc doc, IEnumerable<Guid> ids, bool on)
    {
      var vps = Viewports(doc);
      var map = Map(doc, vps);
      var active = ActiveViewport(doc)?.Id ?? Guid.Empty;
      foreach (var id in ids)
      {
        if (!map.TryGetValue(id, out var p) || p.On == on) continue;
        var set = p.Assigned;
        if (on && !set.Any(g => vps.Any(v => v.Id == g)) && active != Guid.Empty) set = new HashSet<Guid>(set) { active };
        Apply(doc, id, on, set, vps);
      }
    }

    public static void Toggle(RhinoDoc doc, IEnumerable<Guid> ids)
    {
      var map = Map(doc, Viewports(doc));
      var list = ids.Where(map.ContainsKey).ToList();
      SetOn(doc, list.Where(id => !map[id].On).ToList(), true);
      SetOn(doc, list.Where(id => map[id].On).ToList(), false);
    }

    /// <summary>Turns the given planes on and every other plane off.</summary>
    public static void Solo(RhinoDoc doc, IEnumerable<Guid> ids)
    {
      var keep = new HashSet<Guid>(ids);
      SetOn(doc, Planes(doc).Select(o => o.Id).Where(id => !keep.Contains(id)).ToList(), false);
      SetOn(doc, keep, true);
    }

    /// <summary>
    /// Adds or removes one viewport. Adding turns an off plane back on (with its remembered list
    /// plus this viewport); removing from an off plane only edits the remembered list.
    /// </summary>
    public static void SetViewport(RhinoDoc doc, IEnumerable<Guid> ids, Guid viewportId, bool add)
    {
      var vps = Viewports(doc);
      var map = Map(doc, vps);
      foreach (var id in ids)
      {
        if (!map.TryGetValue(id, out var p)) continue;
        var set = new HashSet<Guid>(p.Assigned);
        if (add) set.Add(viewportId); else set.Remove(viewportId);
        Apply(doc, id, add || p.On, set, vps);
      }
    }

    /// <summary>Clips exactly the given viewports (and turns the planes on).</summary>
    public static void SetViewportsExactly(RhinoDoc doc, IEnumerable<Guid> ids, ICollection<Guid> viewportIds)
    {
      var vps = Viewports(doc);
      foreach (var id in ids) Apply(doc, id, true, viewportIds, vps);
    }

    // ------------------------------------------------------------------ object edits
    public static void Rename(RhinoDoc doc, Guid id, string name)
    {
      var o = doc.Objects.FindId(id);
      if (o == null) return;
      var attr = o.Attributes.Duplicate();
      attr.Name = (name ?? "").Trim();
      doc.Objects.ModifyAttributes(o, attr, true);
    }

    /// <summary>Flips the clipping direction (rotates the plane 180° about its own X axis).</summary>
    public static void Flip(RhinoDoc doc, IEnumerable<Guid> ids)
    {
      foreach (var id in ids)
      {
        if (!(doc.Objects.FindId(id) is ClippingPlaneObject o)) continue;
        var pl = o.ClippingPlaneGeometry.Plane;
        doc.Objects.Transform(id, Transform.Rotation(Math.PI, pl.XAxis, pl.Origin), true);
      }
    }

    public static int Select(RhinoDoc doc, IEnumerable<Guid> ids)
    {
      doc.Objects.UnselectAll();
      int n = 0;
      foreach (var id in ids)
      {
        var o = doc.Objects.FindId(id);
        if (o != null && o.IsSelectable()) n += o.Select(true) > 0 ? 1 : 0;
      }
      doc.Views.Redraw();
      return n;
    }

    public static void Zoom(RhinoDoc doc, IEnumerable<Guid> ids)
    {
      var bb = BoundingBox.Empty;
      foreach (var id in ids)
      {
        var o = doc.Objects.FindId(id);
        if (o != null) bb.Union(o.Geometry.GetBoundingBox(true));
      }
      var vp = ActiveViewport(doc);
      if (!bb.IsValid || vp == null) return;
      bb.Inflate(bb.Diagonal.Length * 0.1 + 1e-3);
      vp.ZoomBoundingBox(bb);
      doc.Views.Redraw();
    }

    /// <summary>Clipping planes in the current Rhino selection.</summary>
    public static List<Guid> SelectedPlanes(RhinoDoc doc) =>
      doc.Objects.GetSelectedObjects(false, false).OfType<ClippingPlaneObject>().Select(o => o.Id).ToList();
  }
}
