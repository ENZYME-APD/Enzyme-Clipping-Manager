using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Rhino;

namespace EnzymeClippingManager.Core
{
  /// <summary>A saved combination of clipping planes, their on/off state and viewports.</summary>
  public sealed class ClipState
  {
    public string Name;
    /// <summary>Optional named view restored into the active viewport on recall.</summary>
    public string NamedView = "";
    public Dictionary<Guid, (bool On, HashSet<Guid> Viewports)> Planes = new Dictionary<Guid, (bool, HashSet<Guid>)>();
  }

  /// <summary>
  /// Clipping States are stored as document data inside the .3dm (section
  /// "EnzymeClippingManager.States"), so they travel with the file.
  /// </summary>
  public static class ClipStates
  {
    const string Section = "EnzymeClippingManager.States";

    public static List<string> Names(RhinoDoc doc) =>
      (doc.Strings.GetEntryNames(Section) ?? new string[0])
        .OrderBy(n => n, StringComparer.OrdinalIgnoreCase).ToList();

    public static bool Exists(RhinoDoc doc, string name) =>
      Names(doc).Any(n => string.Equals(n, name, StringComparison.Ordinal));

    public static ClipState Load(RhinoDoc doc, string name)
    {
      var text = doc.Strings.GetValue(Section, name);
      if (string.IsNullOrEmpty(text)) return null;
      var s = new ClipState { Name = name };
      foreach (var raw in text.Split('\n'))
      {
        var line = raw.TrimEnd('\r');
        if (line.StartsWith("view=")) { s.NamedView = line.Substring(5); continue; }
        var parts = line.Split('|');
        if (parts.Length < 3 || !Guid.TryParse(parts[0], out var id)) continue;
        var vps = new HashSet<Guid>();
        foreach (var p in parts[2].Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries))
          if (Guid.TryParse(p, out var g)) vps.Add(g);
        s.Planes[id] = (parts[1] == "1", vps);
      }
      return s;
    }

    public static void Save(RhinoDoc doc, ClipState s)
    {
      var sb = new StringBuilder();
      sb.Append("view=").Append((s.NamedView ?? "").Replace("\n", " ")).Append('\n');
      foreach (var kv in s.Planes)
        sb.Append(kv.Key).Append('|').Append(kv.Value.On ? "1" : "0").Append('|')
          .Append(string.Join(",", kv.Value.Viewports.Select(g => g.ToString()))).Append('\n');
      doc.Strings.SetString(Section, s.Name, sb.ToString());
      EnzymeClippingManagerPlugin.Instance?.RaiseChanged();
    }

    /// <summary>Records every clipping plane as it is now.</summary>
    public static ClipState Capture(RhinoDoc doc, string name, string namedView)
    {
      var s = new ClipState { Name = name, NamedView = namedView ?? "" };
      foreach (var p in ClipOps.Infos(doc)) s.Planes[p.Id] = (p.On, new HashSet<Guid>(p.Assigned));
      return s;
    }

    public static void Delete(RhinoDoc doc, string name)
    {
      doc.Strings.Delete(Section, name);
      EnzymeClippingManagerPlugin.Instance?.RaiseChanged();
    }

    public static bool Rename(RhinoDoc doc, string from, string to)
    {
      var s = Load(doc, from);
      if (s == null || string.IsNullOrWhiteSpace(to) || Exists(doc, to)) return false;
      s.Name = to;
      Save(doc, s);
      Delete(doc, from);
      return true;
    }

    /// <summary>
    /// Restores a state: the linked named view (into the active viewport) and every plane recorded
    /// in it. Planes created after the state was saved are left as they are.
    /// Returns a short message for the status line.
    /// </summary>
    public static string Recall(RhinoDoc doc, string name)
    {
      var s = Load(doc, name);
      if (s == null) return $"Clipping State \"{name}\" not found.";
      string note = "";
      ClipOps.Run(doc, "recall " + name, () =>
      {
        if (!string.IsNullOrEmpty(s.NamedView))
        {
          int idx = doc.NamedViews.FindByName(s.NamedView);
          var vp = ClipOps.ActiveViewport(doc);
          if (idx >= 0 && vp != null) doc.NamedViews.Restore(idx, vp);
          else note = $" (named view \"{s.NamedView}\" not found)";
        }
        var vps = ClipOps.Viewports(doc);
        int missing = 0;
        foreach (var kv in s.Planes)
        {
          if (doc.Objects.FindId(kv.Key) == null) { missing++; continue; }
          ClipOps.Apply(doc, kv.Key, kv.Value.On, kv.Value.Viewports, vps);
        }
        if (missing > 0) note += $" ({missing} plane(s) no longer in the file)";
      });
      return $"Recalled \"{name}\"" + note;
    }
  }
}
