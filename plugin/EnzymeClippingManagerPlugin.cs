using System;
using System.Drawing;
using Rhino.PlugIns;
using EnzymeClippingManager.UI;

namespace EnzymeClippingManager
{
  public class EnzymeClippingManagerPlugin : PlugIn
  {
    public EnzymeClippingManagerPlugin() { Instance = this; }
    public static EnzymeClippingManagerPlugin Instance { get; private set; }

    public override PlugInLoadTime LoadTime => PlugInLoadTime.AtStartup;

    /// <summary>Panel mode: false = Quick (global on/off), true = Views (per-viewport assignment).</summary>
    public bool ViewsMode { get => Settings.GetBool("ViewsMode", false); set => Settings.SetBool("ViewsMode", value); }

    /// <summary>Raised after the plugin changed clipping planes or states, so panels refresh.</summary>
    public event EventHandler Changed;
    internal void RaiseChanged() => Changed?.Invoke(this, EventArgs.Empty);

    protected override LoadReturnCode OnLoad(ref string errorMessage)
    {
      Icon icon = null;
      try
      {
        using (var s = GetType().Assembly.GetManifestResourceStream("EnzymeClippingManager.EmbeddedResources.icon.ico"))
          if (s != null) icon = new Icon(s);
      }
      catch { /* icon is optional */ }
      Rhino.UI.Panels.RegisterPanel(this, typeof(ClippingPanel), "Clipping Manager", icon ?? SystemIcons.Application);
      return LoadReturnCode.Success;
    }
  }
}
