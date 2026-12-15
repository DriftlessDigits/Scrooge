using ECommons.DalamudServices;

namespace Scrooge.Capture;

/// <summary>
/// THE SEAM'S DALAMUD SIDE: the one place the pure <see cref="CaptureSeam"/> is built over the
/// gil book (<see cref="LedgerSink"/>), the plugin log, and the item sheet's categories. Not
/// linked into the tests, which build the same seam over a list and a log recorder.
/// </summary>
internal static class LiveSeam
{
  /// <summary>The door's voice on the plugin log: the loud lines as warnings, the visible ones as information, the trail as debug.</summary>
  private sealed class PluginLog : ICaptureLog
  {
    public void Warning(string msg) => Svc.Log.Warning(msg);

    public void Info(string msg) => Svc.Log.Information(msg);

    public void Debug(string msg) => Svc.Log.Debug(msg);
  }

  /// <summary>The live seam: the door over the gil book, speaking on the plugin log.</summary>
  internal static CaptureSeam Create() => new(new LedgerSink(), new PluginLog(), GilTracker.GetItemCategory);
}
