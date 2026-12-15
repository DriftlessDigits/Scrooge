using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Scrooge.Recording;

/// <summary>One of the game's own data files (a sheet's header or one of its pages), by the path the game names it.</summary>
/// <param name="GamePath">The path inside the game's data, <c>exd/item.exh</c>, <c>exd/item_0_en.exd</c>.</param>
/// <param name="Data">The file's bytes, exactly as the game holds them.</param>
internal sealed record SheetFile(string GamePath, byte[] Data);

/// <summary>
/// The installed game's data, as a Save is handed it: the game's version, and the sheet files
/// the Round's logic reads (<see cref="SavedCapsules.Sheets"/>), read only when the version is
/// the Round's (live, <c>GameDataFiles</c> over Dalamud's own reader).
/// </summary>
internal sealed record GameDataSource(string InstalledVersion, Func<IEnumerable<SheetFile>> Files);

/// <summary>What a Save came to.</summary>
internal enum SaveResult
{
  /// <summary>The capsule was saved.</summary>
  Saved,

  /// <summary>A Round is being recorded: its capsule is not finished.</summary>
  Recording,

  /// <summary>No Round has been recorded: there is no capsule to save.</summary>
  NothingRecorded,

  /// <summary>This Round is saved already; a saved capsule is never replaced.</summary>
  AlreadySaved,

  /// <summary>The copy failed; nothing was left half-written.</summary>
  Failed,
}

/// <summary>
/// A Save's outcome: what it came to, the saved folder's name and bytes, whether the game's
/// data rode with it, and why not (or why it failed).
/// </summary>
internal sealed record SaveOutcome(SaveResult Result, string? Name, long Bytes, bool GameData, string? Why);

/// <summary>
/// The automatic capsule as a Save would take it: its label (null when it cannot be read, with
/// why) and its bytes.
/// </summary>
internal sealed record LastCapsule(CapsuleLabel? Label, string? Unreadable, long Bytes);

/// <summary>
/// One saved capsule as the list shows it: its folder's name, its label (null when it cannot be
/// read, with why), the folder's bytes on disk, and whether it holds the game's data.
/// </summary>
internal sealed record SavedCapsule(string Name, CapsuleLabel? Label, string? Unreadable, long Bytes, bool GameData);

/// <summary>
/// SAVED CAPSULES: the automatic capsule holds only the last recorded Round and the next
/// recorded Round replaces it; a Round worth keeping is saved by copying its capsule whole into
/// <c>saved-capsules\round-&lt;run id&gt;\capsule\</c> beside the book, a folder no Round's begin
/// ever touches (<see cref="Capsule"/> writes only <c>capsule</c>, <c>capsule.new</c>, and
/// <c>capsule.old</c>). The Bench opens a saved capsule by that name (<c>--capsule round-N</c>).
///
/// <para><b>The game's data rides along</b>: a saved capsule outlives the patch that recorded
/// it, and a game patch can alter sheet layouts or values under an older Round. So a Save also
/// copies the game's own files for every sheet the logic reads (<see cref="Sheets"/>, whole) into
/// <c>capsule\sheets\</c>, under the paths the game names them - but only when the installed
/// game matches the version the Round was recorded on (its label's); after a patch the files
/// would belong to the new patch, so the capsule is saved without them and says why. A replay
/// reads the copy before the installed game (the Bench).</para>
///
/// <para><b>Write-once and whole</b>: a Save is written into <c>round-N.new</c> and renamed into
/// place only when complete, so a saved capsule is never half there; a Round already saved is
/// refused, never replaced; a Round still recording is refused (its capsule is not finished).
/// Turning recording off deletes nothing, saved or automatic: nothing here runs on a setting
/// change. Deleting is one saved capsule at a time, by name.</para>
///
/// <para>Dalamud-free and linked into the tests; the game's files are handed in.</para>
/// </summary>
internal static class SavedCapsules
{
  /// <summary>The folder beside the book that holds the saved capsules.</summary>
  internal const string FolderName = "saved-capsules";

  /// <summary>The folder inside a saved capsule that holds the game's sheet files.</summary>
  internal const string SheetsFolder = "sheets";

  /// <summary>
  /// The sheets the logic reaches only by following a row's link into another sheet (an item's
  /// UI category, a warp's condition, a place's name), which no <c>GetExcelSheet</c> names;
  /// identified via Bench replay findings whenever a run reads a sheet from the install rather
  /// than a capsule's copy.
  /// </summary>
  internal static readonly IReadOnlyList<string> Followed = ["ItemUICategory", "PlaceName", "WarpCondition"];

  // Declared before Sheets, which spreads it: static fields initialize in the order written.
  /// <summary>
  /// Every sheet the logic reads, copied whole in the client's language: those it opens by name
  /// (each <c>GetExcelSheet&lt;T&gt;</c> in the plugin names one; <c>SavedCapsulesTests</c> reads
  /// the source and fails on one missing here) and <see cref="Followed"/>.
  /// </summary>
  internal static readonly IReadOnlyList<string> Sheets =
  [
    "Aetheryte", "ContentsNote", "EObjName", "GCSupplyDutyReward", "Item", "RetainerTask",
    "RetainerTaskRandom", "TerritoryType", "Warp", "World", "WorldDCGroupType",
    .. Followed,
  ];


  private const string StagingSuffix = ".new";

  /// <summary>The game version a capsule's label and the installed game read when the game's version file cannot be read.</summary>
  internal const string UnknownVersion = "unknown";

  /// <summary>The folder of saved capsules beside the book in <paramref name="home"/>.</summary>
  internal static string FolderIn(string home) => Path.Combine(home, FolderName);

  /// <summary>The saved capsule's name for Round <paramref name="runId"/>.</summary>
  internal static string NameFor(long runId) => $"round-{runId}";

  /// <summary>
  /// The automatic capsule in <paramref name="home"/> as a Save would take it: its label and its
  /// bytes; null when none stands. A label that cannot be read is answered with why, never hidden.
  /// </summary>
  internal static LastCapsule? Last(string home)
  {
    var folder = Capsule.FolderIn(home);
    if (!File.Exists(Path.Combine(folder, Capsule.LabelFile))) return null;
    try
    {
      return new LastCapsule(CapsuleReader.ReadLabel(folder), null, FolderBytes(folder));
    }
    catch (Exception ex)
    {
      return new LastCapsule(null, ex.Message, FolderBytes(folder));
    }
  }

  /// <summary>
  /// SAVES the automatic capsule in <paramref name="home"/> as <c>round-&lt;run id&gt;</c>: every
  /// file of it copied, plus the game's sheet files when <paramref name="game"/> is the Round's
  /// game version. Refused while <paramref name="recording"/> (a Round's capsule is held), with
  /// no capsule standing, or when the Round is saved already. Never throws: a failed copy removes
  /// what it wrote and answers <see cref="SaveResult.Failed"/> with why.
  /// </summary>
  internal static SaveOutcome Save(string home, bool recording, GameDataSource game)
  {
    if (recording) return new(SaveResult.Recording, null, 0, false, "a Round is being recorded");
    var automatic = Capsule.FolderIn(home);
    if (!File.Exists(Path.Combine(automatic, Capsule.LabelFile)))
      return new(SaveResult.NothingRecorded, null, 0, false, "no Round has been recorded");

    string? name = null;
    string? staging = null;
    try
    {
      var label = CapsuleReader.ReadLabel(automatic);
      name = NameFor(label.RunId);
      var target = Path.Combine(FolderIn(home), name);
      if (Directory.Exists(target)) return new(SaveResult.AlreadySaved, name, FolderBytes(target), HasGameData(target), null);

      staging = target + StagingSuffix;
      DeleteFolder(staging); // a Save that died part-way
      var copy = Path.Combine(staging, Capsule.FolderName);
      Directory.CreateDirectory(copy);
      foreach (var file in Directory.GetFiles(automatic, "*", SearchOption.AllDirectories))
      {
        var to = Path.Combine(copy, Path.GetRelativePath(automatic, file));
        Directory.CreateDirectory(Path.GetDirectoryName(to)!);
        File.Copy(file, to);
      }

      string? why = null;
      var gameData = SameGame(game.InstalledVersion, label.GameVersion);
      if (gameData)
        foreach (var sheet in game.Files())
        {
          var path = SheetPath(copy, sheet.GamePath);
          Directory.CreateDirectory(Path.GetDirectoryName(path)!);
          File.WriteAllBytes(path, sheet.Data);
        }
      else
        why = game.InstalledVersion == UnknownVersion || label.GameVersion == UnknownVersion
          ? "the game's version could not be read, so the game data could not be matched to the Round"
          : $"the game is {ShortVersion(game.InstalledVersion)} now, and the Round was recorded on {ShortVersion(label.GameVersion)}";

      Directory.Move(staging, target);
      return new(SaveResult.Saved, name, FolderBytes(target), gameData, why);
    }
    catch (Exception ex)
    {
      try { if (staging is not null) DeleteFolder(staging); } catch { /* the failure that matters is the one reported */ }
      return new(SaveResult.Failed, name, 0, false, ex.Message);
    }
  }

  /// <summary>
  /// Every saved capsule in <paramref name="home"/>, the newest Round first (by when its label
  /// says it began; one whose label cannot be read last, by name). A Save still being written
  /// (<c>.new</c>) is not one.
  /// </summary>
  internal static IReadOnlyList<SavedCapsule> List(string home)
  {
    var folder = FolderIn(home);
    if (!Directory.Exists(folder)) return [];
    var saved = new List<SavedCapsule>();
    foreach (var dir in Directory.GetDirectories(folder))
    {
      var name = Path.GetFileName(dir);
      if (name.EndsWith(StagingSuffix, StringComparison.Ordinal)) continue;
      CapsuleLabel? label = null;
      string? unreadable = null;
      try
      {
        label = CapsuleReader.ReadLabel(Path.Combine(dir, Capsule.FolderName));
      }
      catch (Exception ex)
      {
        unreadable = ex.Message;
      }
      saved.Add(new SavedCapsule(name, label, unreadable, FolderBytes(dir), HasGameData(dir)));
    }
    return saved
      .OrderBy(s => s.Label is null)
      .ThenByDescending(s => s.Label?.BeganUtcMs ?? 0)
      .ThenBy(s => s.Name, StringComparer.Ordinal)
      .ToList();
  }

  /// <summary>
  /// Deletes the one saved capsule named <paramref name="name"/> in <paramref name="home"/>.
  /// Answers whether it was there to delete. A name that is not a plain folder name is refused.
  /// </summary>
  internal static bool Delete(string home, string name)
  {
    if (name.Length == 0 || name.IndexOfAny(['\\', '/', ':']) >= 0 || name is "." or "..")
      throw new ArgumentException($"a saved capsule's name is a plain folder name, not '{name}'", nameof(name));
    var target = Path.Combine(FolderIn(home), name);
    if (!Directory.Exists(target)) return false;
    Directory.Delete(target, recursive: true);
    return true;
  }

  // Strings drawn by the Recording settings section, kept here so tests can assert exact text.

  /// <summary>
  /// Formats the last recorded Round summary beside the Save button (for example,
  /// "Round 1, recorded Jan 1 12:00 - 92 MB, plus 16 MB of game data"). After a patch the game
  /// data is not copied (<see cref="Save"/>), so it is not counted either, and the line says why.
  /// </summary>
  internal static string LastWords(CapsuleLabel label, long bytes, long? gameDataBytes, string installedVersion, TimeZoneInfo zone)
    => $"Round {label.RunId}, recorded {When(label, zone)} - {Megabytes(bytes)}"
      + (!SameGame(installedVersion, label.GameVersion) ? ", without game data (the game was patched since)"
        : gameDataBytes is { } extra ? $", plus {Megabytes(extra)} of game data" : "");

  /// <summary>Beside a disabled Save button when the last Round's label cannot be read.</summary>
  internal static string UnreadableLastWords(string why) => $"The last Round's capsule cannot be read: {why}";

  /// <summary>Why the Save button waits, while the Round named is recording.</summary>
  internal static string RecordingWords(long runId) => $"Round {runId} is recording - save it once the Round ends.";

  /// <summary>Beside a disabled Save button when nothing has been recorded.</summary>
  internal const string NothingRecordedWords = "No Round recorded yet.";

  /// <summary>Beside a disabled Save button when the last Round is saved already.</summary>
  internal static string SavedAlreadyWords(long runId) => $"Round {runId} is saved.";

  /// <summary>What a press of Save came to, in one line.</summary>
  internal static string OutcomeWords(SaveOutcome outcome) => outcome.Result switch
  {
    SaveResult.Saved => $"Saved {RoundOf(outcome.Name)} to {FolderName}\\{outcome.Name}, {Megabytes(outcome.Bytes)}"
      + (outcome.GameData ? "." : $", without game data: {outcome.Why}."),
    SaveResult.AlreadySaved => $"{RoundOf(outcome.Name)} is saved already, in {FolderName}\\{outcome.Name}.",
    SaveResult.Recording => "A Round is recording - save it once the Round ends.",
    SaveResult.NothingRecorded => NothingRecordedWords,
    _ => $"{(outcome.Name is null ? "The last Round" : RoundOf(outcome.Name))} could not be saved: {outcome.Why}",
  };

  /// <summary>Formats one saved capsule row (for example, "Round 1 - recorded Jan 1 12:00 - build abc1234 - game 2026.01.01 - 90 MB - no game data").</summary>
  internal static string RowWords(SavedCapsule saved, TimeZoneInfo zone)
  {
    if (saved.Label is not { } label) return $"{saved.Name} - its label cannot be read - {Megabytes(saved.Bytes)}";
    var build = label.Build.Split(' ', 2)[0];
    return $"Round {label.RunId} - recorded {When(label, zone)} - build {build} - game {ShortVersion(label.GameVersion)} - {Megabytes(saved.Bytes)}"
      + (saved.GameData ? "" : " - no game data");
  }

  /// <summary>
  /// A game version formatted for display: strips the trailing <c>.0000.0000</c> patch suffix
  /// when present ("2026.01.01.0000.0000" reads "2026.01.01"). Versions with a nonzero tail, or
  /// in another shape, are shown whole.
  /// </summary>
  internal static string ShortVersion(string version)
    => version.EndsWith(".0000.0000", StringComparison.Ordinal) ? version[..^".0000.0000".Length] : version;

  private static string RoundOf(string? name)
    => name is not null && name.StartsWith("round-", StringComparison.Ordinal) ? $"Round {name["round-".Length..]}" : name ?? "The last Round";

  private static string When(CapsuleLabel label, TimeZoneInfo zone)
    => TimeZoneInfo.ConvertTime(DateTimeOffset.FromUnixTimeMilliseconds(label.BeganUtcMs), zone)
      .ToString("MMM d HH:mm", System.Globalization.CultureInfo.InvariantCulture);

  /// <summary>Bytes in whole megabytes (1,048,576 bytes, as Windows counts them), never under 1.</summary>
  internal static string Megabytes(long bytes) => $"{Math.Max(1, (long)Math.Round(bytes / 1_048_576.0))} MB";

  /// <summary>Where a sheet file named <paramref name="gamePath"/> lands under the capsule folder <paramref name="capsule"/>; a path that would leave it is refused.</summary>
  private static string SheetPath(string capsule, string gamePath)
  {
    var root = Path.GetFullPath(Path.Combine(capsule, SheetsFolder));
    var path = Path.GetFullPath(Path.Combine(root, gamePath.Replace('/', Path.DirectorySeparatorChar)));
    if (!path.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
      throw new InvalidOperationException($"the game file '{gamePath}' would land outside the capsule's sheets");
    return path;
  }

  /// <summary>Whether the installed game is the one the Round was recorded on: the same version, and a known one.</summary>
  internal static bool SameGame(string installed, string recorded) => installed != UnknownVersion && installed == recorded;

  private static bool HasGameData(string saved) => Directory.Exists(Path.Combine(saved, Capsule.FolderName, SheetsFolder));

  private static long FolderBytes(string folder)
    => Directory.GetFiles(folder, "*", SearchOption.AllDirectories).Sum(f => new FileInfo(f).Length);

  private static void DeleteFolder(string folder)
  {
    if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true);
  }
}
