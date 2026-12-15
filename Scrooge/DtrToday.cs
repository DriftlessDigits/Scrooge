using Dalamud.Game.Gui.Dtr;
using Dalamud.Game.Text;
using Dalamud.Game.Text.SeStringHandling;
using ECommons.DalamudServices;
using System;

namespace Scrooge;

/// <summary>
/// Server info bar entry displaying today's net gil delta since local midnight
/// (<see cref="TodayNet.ComputeTodayNet"/>) formatted via <see cref="Windows.Format.SignedGil"/>
/// with full separators. Clicking opens the dashboard; refreshes on a 30s gate.
/// </summary>
internal sealed class DtrToday : IDisposable
{
  private readonly IDtrBarEntry _entry;
  private DateTime _lastRefresh = DateTime.MinValue;

  public DtrToday()
  {
    _entry = Svc.DtrBar.Get("Scrooge");
    _entry.OnClick = _ => Plugin.GilDashboard.Toggle();
    _entry.Tooltip = "Today's gil movement - click for the Scrooge dashboard";
    Svc.Framework.Update += OnUpdate;
  }

  public void Dispose()
  {
    Svc.Framework.Update -= OnUpdate;
    _entry.Remove();
  }

  private void OnUpdate(Dalamud.Plugin.Services.IFramework _)
  {
    if (Plugin.Clock.UtcDateTime() - _lastRefresh < TimeSpan.FromSeconds(30))
      return;
    _lastRefresh = Plugin.Clock.UtcDateTime();

    if (!Plugin.Configuration.EnableDtrToday)
    {
      _entry.Shown = false;
      return;
    }

    long net;
    try { net = TodayNet.ComputeTodayNet(GilStorage.Connection, Plugin.Clock); }
    catch
    {
      // Storage unavailable - hide rather than lie.
      _entry.Shown = false;
      return;
    }

    _entry.Shown = true;
    _entry.Text = new SeStringBuilder()
      .AddText($"$ Today: {Windows.Format.SignedGil(net)}")
      .Build();
  }
}
