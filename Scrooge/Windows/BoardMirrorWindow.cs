using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Windowing;
using System.Numerics;

namespace Scrooge.Windows;

/// <summary>
/// Displays the banked market board listings and recent sale tape side by side for one item,
/// badged with <see cref="BoardMirror"/> call verdicts.
///
/// <para>Uses the same <see cref="Scrooge.Board.BoardCache.EvaluateBanked"/> seam as Review so verdicts
/// match the engine; composes once on <see cref="Open"/> rather than per frame.</para>
/// </summary>
internal sealed class BoardMirrorWindow : Window
{
  private uint _itemId;
  private bool _isHq;
  private string _title = "";
  // Standing ask captured on Open so Compose preserves AskVouchesFor evaluation context.
  private long? _currentAsk;
  private BoardMirror.MirrorModel? _model;
  private string _evidence = "";

  public BoardMirrorWindow()
    : base("Board Mirror###BoardMirror", ImGuiWindowFlags.None)
  {
    SizeConstraints = new WindowSizeConstraints
    {
      MinimumSize = new Vector2(560, 380),
      MaximumSize = new Vector2(1000, 1000),
    };
  }

  /// <summary>
  /// Composes the mirror for one item and opens the window (also invoked via reflection by Bench;
  /// keep signature stable). Idempotent - calling while open retargets it.
  /// </summary>
  public void Open(uint itemId, bool isHq, string itemName, long? currentAsk = null)
  {
    _itemId = itemId;
    _isHq = isHq;
    _title = Format.Hq(itemName, isHq);
    _currentAsk = currentAsk;
    Compose();
    IsOpen = true;
  }

  private void Compose()
  {
    var now = Plugin.Clock.UnixSeconds();
    if (Scrooge.Board.BoardCache.EvaluateBanked(_itemId, _isHq, _currentAsk) is { } banked)
    {
      _model = BoardMirror.Compose(
        banked.Snapshot, banked.ScanAt, banked.SalesRaw, _isHq, banked.Answer.Decision, now,
        hqOnly: banked.HqPricing);
      _evidence = BoardMirror.SummaryLine(banked.Answer.Decision);
    }
    else
    {
      // Storage down or the walk failed: the mirror shows nothing rather than a
      // guess, and says which silence this is.
      _model = null;
      _evidence = "";
    }
  }

  public override void Draw()
  {
    ImGui.TextColored(ScroogeColors.Header, _title);

    if (_model is not { } m)
    {
      ImGui.TextColored(ScroogeColors.Warning,
        "Storage is unavailable - the mirror has nothing honest to show.");
      return;
    }

    ImGui.Spacing();
    ImGui.TextColored(ScroogeColors.Info, m.BoardHeader);
    CountingHouseUi.DrawBoardSnapshotTable("MirrorBoard", m.Rows);

    ImGui.Spacing();
    ImGui.TextColored(ScroogeColors.Info, m.TapeHeader);
    CountingHouseUi.DrawSaleTapeTable("MirrorTape", m.Sales);

    // The walk's own sentence over this exact board - the prose the badges above
    // are the arithmetic of. One source (LaneDecision.Evidence), zero rewording.
    if (_evidence.Length > 0)
    {
      ImGui.Spacing();
      ImGui.PushStyleColor(ImGuiCol.Text, ScroogeColors.Muted);
      ImGui.TextWrapped(_evidence);
      ImGui.PopStyleColor();
    }
  }

  /// <summary>Semantic text color for a <see cref="BoardMirror.MirrorCall"/> classification.</summary>
  internal static Vector4 CallColor(BoardMirror.MirrorCall call) => CountingHouseUi.MirrorCallColor(call);
}
