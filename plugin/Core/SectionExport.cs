using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Rhino;
using Rhino.DocObjects;
using Rhino.FileIO;
using Rhino.Geometry;

namespace EnzymeClippingManager.Core
{
  public enum ExportContent { SectionAndBeyond = 0, SectionOnly = 1 }

  /// <summary>Where the depth limit of each drawing comes from.</summary>
  public enum DepthMode
  {
    /// <summary>Each clipping plane's own Depth (Properties › Clipping plane); no limit where it is off.</summary>
    PerPlane = 0,
    /// <summary>The same limit for every plane.</summary>
    Fixed = 1,
    /// <summary>Draw everything behind the cut.</summary>
    None = 2
  }

  public sealed class ExportOptions
  {
    public ExportContent Content = ExportContent.SectionAndBeyond;
    public DepthMode DepthMode = DepthMode.PerPlane;
    /// <summary>Limit used with DepthMode.Fixed, in model units. 0 = no limit.</summary>
    public double Depth = 0;

    /// <summary>The depth limit for one plane (0 = no limit).</summary>
    public double DepthFor(ClippingPlaneSurface plane)
    {
      switch (DepthMode)
      {
        case DepthMode.PerPlane: return plane != null && plane.PlaneDepthEnabled && plane.PlaneDepth > 0 ? plane.PlaneDepth : 0;
        case DepthMode.Fixed: return Math.Max(0, Depth);
        default: return 0;
      }
    }
    public bool FillCuts = true;
    public bool HiddenLines = false;
    public bool IncludeCurves = false;
    public bool Dwg = true;
    public bool Rhino3dm = true;
    public bool Overwrite = true;
    public string Folder = "";
  }

  public sealed class ExportResult
  {
    public string PlaneName;
    public List<string> Files = new List<string>();
    public string Error;
    public int Curves;
    /// <summary>Depth limit used (0 = none).</summary>
    public double Depth;
  }

  /// <summary>
  /// Turns clipping planes into 2D section drawings (Make2D with the plane as the cut), one file per
  /// plane named after it. A Rhino clipping plane's arrow is its view direction: the viewport keeps what
  /// the arrow points at and removes the other side. So the camera stands on the removed side and looks
  /// along the arrow, at the cut face. Which side Make2D keeps is tested once at runtime
  /// (see MakeTwoDKeepsNormalSide) and the planes handed to it are oriented to match.
  /// Results are mapped back to world space and laid out in our own drawing frame (right = view
  /// direction × up), so the output never depends on Make2D's internal coordinate convention.
  /// Drawings use a frame tied to the world origin, so parallel sections line up when overlaid.
  /// </summary>
  public static class SectionExport
  {
    sealed class Source
    {
      public GeometryBase Geometry;
      public Transform Xform;
      public Tag Tag;
    }

    sealed class Tag
    {
      public int Key;
      public string LayerPath;
      public System.Drawing.Color Color;
    }

    // ------------------------------------------------------------------ gather model geometry once
    static List<Source> Gather(RhinoDoc doc, bool includeCurves)
    {
      var list = new List<Source>();
      int key = 0;
      var s = new ObjectEnumeratorSettings
      {
        NormalObjects = true, LockedObjects = true, HiddenObjects = false, VisibleFilter = true,
        ReferenceObjects = true, IncludeLights = false, IncludeGrips = false, IncludePhantoms = false
      };
      foreach (var o in doc.Objects.GetObjectList(s))
        Add(doc, o, Transform.Identity, includeCurves, list, ref key, 0);
      return list;
    }

    static void Add(RhinoDoc doc, RhinoObject o, Transform xf, bool includeCurves, List<Source> list, ref int key, int depth)
    {
      if (o == null || depth > 16) return;
      var layer = doc.Layers.FindIndex(o.Attributes.LayerIndex);
      if (layer != null && !layer.IsVisible) return;

      if (o is InstanceObject inst)
      {
        var x = xf * inst.InstanceXform;
        foreach (var child in inst.InstanceDefinition?.GetObjects() ?? new RhinoObject[0])
          Add(doc, child, x, includeCurves, list, ref key, depth + 1);
        return;
      }

      GeometryBase g = null;
      switch (o.Geometry)
      {
        case ClippingPlaneSurface _: return;
        case Brep b: g = b; break;
        case Extrusion e: g = e.ToBrep(); break;
        case Mesh m: g = m; break;
        case SubD sd: g = sd.ToBrep(SubDToBrepOptions.Default); break;
        case Surface srf: g = srf.ToBrep(); break;
        case Curve c when includeCurves: g = c; break;
        default: return;
      }
      if (g == null) return;

      var color = o.Attributes.DrawColor(doc);
      list.Add(new Source
      {
        Geometry = g, Xform = xf,
        Tag = new Tag { Key = key++, LayerPath = layer?.FullPath ?? "Default", Color = color }
      });
    }

    // ------------------------------------------------------------------ camera
    static ViewportInfo Camera(Plane cut, BoundingBox bb, out Plane frame)
    {
      var n = cut.ZAxis; n.Unitize();
      var dir = n;                                          // look along the arrow, at the kept side
      var up = Math.Abs(n * Vector3d.ZAxis) < 0.9 ? Vector3d.ZAxis : Vector3d.YAxis;
      var zc = -dir;                                        // camera Z points back towards the viewer
      var yc = up - (up * zc) * zc; yc.Unitize();
      var xc = Vector3d.CrossProduct(yc, zc); xc.Unitize();

      // camera on the removed side (behind the arrow), on the line through the world origin's projection,
      // so the drawing frame is shared by every plane with the same direction
      var corners = bb.GetCorners();
      double far = corners.Max(p => (p - cut.Origin) * n);
      double behind = corners.Min(p => (p - cut.Origin) * n);
      var o = cut.ClosestPoint(Point3d.Origin);
      var dist = Math.Max(-behind, 0) + bb.Diagonal.Length * 0.05 + 1.0;
      var loc = o - n * dist;
      frame = new Plane(o, xc, yc);   // drawing x = right, y = up, origin on the world origin's projection

      double minX = double.MaxValue, maxX = double.MinValue, minY = double.MaxValue, maxY = double.MinValue;
      foreach (var p in corners)
      {
        var v = p - loc;
        double x = v * xc, y = v * yc;
        minX = Math.Min(minX, x); maxX = Math.Max(maxX, x);
        minY = Math.Min(minY, y); maxY = Math.Max(maxY, y);
      }
      double pad = Math.Max(maxX - minX, maxY - minY) * 0.02 + 0.01;

      var vi = new ViewportInfo();
      vi.ChangeToParallelProjection(true);
      vi.SetCameraLocation(loc);
      vi.SetCameraDirection(dir);
      vi.SetCameraUp(yc);
      double depthFar = dist + Math.Max(far, 0) + bb.Diagonal.Length * 0.05 + 1.0;
      vi.SetFrustum(minX - pad, maxX + pad, minY - pad, maxY + pad, 0.01, Math.Max(depthFar, 1.0));
      return vi;
    }

    // ------------------------------------------------------------------ Make2D clipping convention
    static bool? _keepsNormalSide;

    /// <summary>
    /// Tests once which side Make2D's AddClippingPlane keeps: a box sits on the normal side of a
    /// plane; if Make2D still draws it, it keeps the normal side.
    /// </summary>
    static bool MakeTwoDKeepsNormalSide()
    {
      if (_keepsNormalSide.HasValue) return _keepsNormalSide.Value;
      bool keeps = false;
      try
      {
        var box = new Box(Plane.WorldXY, new Interval(0, 1), new Interval(0, 1), new Interval(1, 2)).ToBrep();
        var vi = new ViewportInfo();
        vi.ChangeToParallelProjection(true);
        vi.SetCameraLocation(new Point3d(0.5, 0.5, 10));
        vi.SetCameraDirection(-Vector3d.ZAxis);
        vi.SetCameraUp(Vector3d.YAxis);
        vi.SetFrustum(-2, 2, -2, 2, 0.1, 20);
        var p = new HiddenLineDrawingParameters { AbsoluteTolerance = 0.001, Flatten = true };
        p.SetViewport(vi);
        p.AddGeometry(box, null);
        p.AddClippingPlane(Plane.WorldXY);        // normal +Z, the box is above it
        using (var hld = HiddenLineDrawing.Compute(p, false))
          keeps = hld != null && hld.Segments.Any(sg => sg != null && sg.SegmentVisibility == HiddenLineDrawingSegment.Visibility.Visible);
      }
      catch { keeps = false; }
      _keepsNormalSide = keeps;
      RhinoApp.WriteLine("Clipping Manager: Make2D keeps the " + (keeps ? "normal" : "opposite") + " side of clipping planes.");
      return keeps;
    }

    /// <summary>A plane that makes Make2D keep the side opposite <paramref name="arrow"/>.</summary>
    static Plane KeepOppositeOf(Point3d origin, Plane basis, Vector3d arrow, bool keepsNormal)
    {
      // basis normal = basis.ZAxis; flip it when it points the wrong way for this Make2D convention
      bool normalIsArrow = basis.ZAxis * arrow > 0;
      bool flip = keepsNormal ? normalIsArrow : !normalIsArrow;
      return flip ? new Plane(origin, -basis.XAxis, basis.YAxis) : new Plane(origin, basis.XAxis, basis.YAxis);
    }

    // ------------------------------------------------------------------ one drawing
    sealed class DrawingCurve { public Curve Curve; public Tag Tag; public string Kind; }

    static List<DrawingCurve> Draw(Plane cut, double depth, List<Source> sources, BoundingBox bb, ExportOptions opt, double tol)
    {
      var p = new HiddenLineDrawingParameters
      {
        AbsoluteTolerance = tol,
        Flatten = true,
        IncludeHiddenCurves = opt.HiddenLines,
        IncludeTangentEdges = false,
        IncludeTangentSeams = false
      };
      p.SetViewport(Camera(cut, bb, out var frame));
      foreach (var s in sources) p.AddGeometry(s.Geometry, s.Xform, s.Tag);
      // Rhino's viewport keeps the arrow side: make Make2D keep it too, whatever its convention
      bool keepsNormal = MakeTwoDKeepsNormalSide();
      var n = cut.ZAxis;
      p.AddClippingPlane(KeepOppositeOf(cut.Origin, cut, -n, keepsNormal));
      if (depth > 0)
      {
        // a second plane Depth beyond the cut (along the arrow) that keeps the side towards the cut
        p.AddClippingPlane(KeepOppositeOf(cut.Origin + n * depth, cut, n, keepsNormal));
      }

      var result = new List<DrawingCurve>();
      using (var hld = HiddenLineDrawing.Compute(p, true))
      {
        if (hld == null) return result;
        // HLD space -> world -> drawing frame -> flat on world XY
        if (!hld.WorldToHiddenLine.TryGetInverse(out var hldToWorld)) hldToWorld = Transform.Identity;
        var toSheet = Transform.PlanarProjection(Plane.WorldXY) * Transform.PlaneToPlane(frame, Plane.WorldXY) * hldToWorld;
        foreach (var seg in hld.Segments)
        {
          var parent = seg?.ParentCurve;
          if (parent == null || parent.SilhouetteType == SilhouetteType.None) continue;
          bool isCut = parent.SilhouetteType == SilhouetteType.SectionCut;
          if (opt.Content == ExportContent.SectionOnly && !isCut) continue;

          string kind;
          if (seg.SegmentVisibility == HiddenLineDrawingSegment.Visibility.Visible) kind = isCut ? "Cut" : "Visible";
          else if (seg.SegmentVisibility == HiddenLineDrawingSegment.Visibility.Hidden && opt.HiddenLines && !isCut) kind = "Hidden";
          else continue;

          var crv = seg.CurveGeometry?.DuplicateCurve();
          if (crv == null) continue;
          crv.Transform(toSheet);
          result.Add(new DrawingCurve { Curve = crv, Tag = parent.SourceObject?.Tag as Tag, Kind = kind });
        }
      }
      return result;
    }

    // ------------------------------------------------------------------ writing
    static int EnsureLayer(RhinoDoc d, string fullPath, System.Drawing.Color color, double plotWeight)
    {
      int idx = d.Layers.FindByFullPath(fullPath, -1);
      if (idx >= 0) return idx;
      var parts = fullPath.Split(new[] { "::" }, StringSplitOptions.RemoveEmptyEntries);
      Guid parent = Guid.Empty;
      string path = "";
      for (int i = 0; i < parts.Length; i++)
      {
        path = i == 0 ? parts[0] : path + "::" + parts[i];
        idx = d.Layers.FindByFullPath(path, -1);
        if (idx < 0)
        {
          var l = new Layer { Name = parts[i], ParentLayerId = parent, Color = color, PlotWeight = plotWeight };
          idx = d.Layers.Add(l);
        }
        parent = d.Layers[idx].Id;
      }
      return idx;
    }

    static readonly Dictionary<string, double> Weights = new Dictionary<string, double>
    {
      ["Cut"] = 0.5, ["Visible"] = 0.18, ["Hidden"] = 0.13, ["Fill"] = 0.0
    };

    static void Write(RhinoDoc src, List<DrawingCurve> curves, ExportOptions opt, string basePath, ExportResult res)
    {
      using (var d = RhinoDoc.CreateHeadless(null))
      {
        d.ModelUnitSystem = src.ModelUnitSystem;
        d.ModelAbsoluteTolerance = src.ModelAbsoluteTolerance;
        d.ModelAngleToleranceRadians = src.ModelAngleToleranceRadians;
        double tol = src.ModelAbsoluteTolerance;

        foreach (var c in curves)
        {
          var srcPath = c.Tag?.LayerPath ?? "Default";
          var color = c.Kind == "Hidden" ? System.Drawing.Color.Gray : (c.Tag?.Color ?? System.Drawing.Color.Black);
          var layer = EnsureLayer(d, c.Kind + "::" + srcPath, color, Weights[c.Kind]);
          d.Objects.AddCurve(c.Curve, new ObjectAttributes { LayerIndex = layer });
          res.Curves++;
        }

        if (opt.FillCuts)
        {
          int solid = d.HatchPatterns.FindName(HatchPattern.Defaults.Solid.Name)?.Index ?? -1;
          if (solid < 0) solid = d.HatchPatterns.Add(HatchPattern.Defaults.Solid);
          foreach (var grp in curves.Where(c => c.Kind == "Cut").GroupBy(c => c.Tag?.Key ?? -1))
          {
            var joined = Curve.JoinCurves(grp.Select(c => c.Curve), tol * 2);
            var closed = joined.Where(c => c.IsClosed && c.IsPlanar(tol)).ToList();
            if (closed.Count == 0) continue;
            var tag = grp.First().Tag;
            var layer = EnsureLayer(d, "Fill::" + (tag?.LayerPath ?? "Default"), System.Drawing.Color.FromArgb(200, 200, 200), 0);
            foreach (var h in Hatch.Create(closed, solid, 0, 1, tol) ?? new Hatch[0])
              d.Objects.AddHatch(h, new ObjectAttributes { LayerIndex = layer });
          }
        }

        if (opt.Rhino3dm)
        {
          var path = basePath + ".3dm";
          if (d.Write3dmFile(path, new FileWriteOptions { SuppressDialogBoxes = true })) res.Files.Add(path);
          else res.Error = AppendErr(res.Error, "3DM write failed");
        }
        if (opt.Dwg)
        {
          var path = basePath + ".dwg";
          if (FileDwg.Write(path, d, new FileDwgWriteOptions())) res.Files.Add(path);
          else res.Error = AppendErr(res.Error, "DWG write failed");
        }
      }
    }

    static string AppendErr(string a, string b) => string.IsNullOrEmpty(a) ? b : a + "; " + b;

    // ------------------------------------------------------------------ public entry
    public static string SafeFileName(string name)
    {
      var bad = new HashSet<char>(Path.GetInvalidFileNameChars().Concat(new[] { '/', '\\', ':', '*', '?', '"', '<', '>', '|' }));
      var s = new string((name ?? "").Select(ch => bad.Contains(ch) ? '_' : ch).ToArray()).Trim().Trim('.');
      return string.IsNullOrEmpty(s) || s == "(unnamed)" ? "Clipping plane" : s;
    }

    public static List<ExportResult> Export(RhinoDoc doc, IList<Guid> planeIds, ExportOptions opt, Action<int, string> progress = null)
    {
      var results = new List<ExportResult>();
      Directory.CreateDirectory(opt.Folder);

      var sources = Gather(doc, opt.IncludeCurves);
      var bb = BoundingBox.Empty;
      foreach (var s in sources)
      {
        var b = s.Geometry.GetBoundingBox(true);
        if (!s.Xform.IsIdentity) b.Transform(s.Xform);
        bb.Union(b);
      }

      var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
      int i = 0;
      foreach (var id in planeIds)
      {
        i++;
        if (!(doc.Objects.FindId(id) is ClippingPlaneObject cp)) continue;
        var name = string.IsNullOrWhiteSpace(cp.Attributes.Name) ? "Clipping plane" : cp.Attributes.Name.Trim();
        var res = new ExportResult { PlaneName = name };
        results.Add(res);
        progress?.Invoke(i, name);

        try
        {
          if (sources.Count == 0 || !bb.IsValid) { res.Error = "nothing visible to draw"; continue; }

          // unique file name per export run; skip existing files unless overwriting
          var stem = SafeFileName(name);
          var unique = stem; int n = 2;
          while (!used.Add(unique)) unique = $"{stem}_{n++}";
          var basePath = Path.Combine(opt.Folder, unique);
          if (!opt.Overwrite && ((opt.Dwg && File.Exists(basePath + ".dwg")) || (opt.Rhino3dm && File.Exists(basePath + ".3dm"))))
          { res.Error = "file exists (skipped)"; continue; }

          res.Depth = opt.DepthFor(cp.ClippingPlaneGeometry);
          var curves = Draw(cp.ClippingPlaneGeometry.Plane, res.Depth, sources, bb, opt, doc.ModelAbsoluteTolerance);
          if (curves.Count == 0) { res.Error = "nothing visible behind this plane"; continue; }
          Write(doc, curves, opt, basePath, res);
        }
        catch (Exception ex) { res.Error = ex.Message; }
      }
      return results;
    }
  }
}
