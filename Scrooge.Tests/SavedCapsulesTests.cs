using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using Scrooge.Recording;
using Xunit;

namespace Scrooge.Tests;

/// <summary>
/// A SAVED CAPSULE (round capsule 10, spec ruling 12): Save copies the automatic capsule - the
/// last recorded Round's - whole into its own folder under <c>saved-capsules\</c>, which no
/// later Round replaces, with a copy of the game's sheet files when the installed game is the
/// one the Round was recorded on. Saved capsules list with their label and size and delete one
/// at a time. Tested at <see cref="SavedCapsules"/>'s seam over the recording tests' one
/// fixture (<see cref="TestCapsule"/>): real capsules begun and ended through the slot, as the
/// recorder does.
/// </summary>
public sealed class SavedCapsulesTests : IDisposable
{
  private const string GameVersion = "2026.10.21.0000.0000"; // the fixture's label game version

  private readonly TestCapsule _capsule = new(utcMs: 1_800_000_000_123, nowMs: 5_000);

  public void Dispose() => _capsule.Dispose();

  private string Home => _capsule.Home;

  /// <summary>Two sheet files, as the live source reads them off the installed game.</summary>
  private static readonly SheetFile[] TwoSheetFiles =
  [
    new("exd/world.exh", [1, 2, 3]),
    new("exd/world_0.exd", [4, 5, 6, 7]),
  ];

  /// <summary>The installed game's sheets, at <paramref name="version"/>, counting each time they are read.</summary>
  private sealed class Sheets(string version, IReadOnlyList<SheetFile>? files = null)
  {
    internal int Reads { get; private set; }

    internal GameDataSource Source => new(version, () =>
    {
      Reads++;
      return files ?? TwoSheetFiles;
    });
  }

  /// <summary>Records Round <paramref name="runId"/> from its begin to its end, as the recorder does.</summary>
  private void RecordRound(long runId)
  {
    _capsule.RunLog = $"the run log of Round {runId}";
    _capsule.Begin(runId);
    _capsule.Slot.End();
  }

  /// <summary>Every file under <paramref name="folder"/>, by its path inside it, with its bytes' hash.</summary>
  private static Dictionary<string, string> Hashes(string folder)
    => Directory.GetFiles(folder, "*", SearchOption.AllDirectories)
      .ToDictionary(
        f => Path.GetRelativePath(folder, f).Replace('\\', '/'),
        f => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(f))));

  [Fact]
  public void Save_CopiesTheAutomaticCapsuleWhole_AndALaterRecordedRoundLeavesItUntouched()
  {
    RecordRound(42);
    var automatic = Hashes(_capsule.Folder);

    var saved = SavedCapsules.Save(Home, recording: false, new Sheets(GameVersion).Source);

    Assert.Equal(SaveResult.Saved, saved.Result);
    Assert.Equal("round-42", saved.Name);
    Assert.True(saved.GameData);
    Assert.Null(saved.Why);
    var automaticBytes = Directory.GetFiles(_capsule.Folder).Sum(f => new FileInfo(f).Length);
    Assert.Equal(automaticBytes + 7, saved.Bytes); // the capsule, plus the two sheet files' 3 + 4 bytes
    var savedFolder = Path.Combine(Home, "saved-capsules", "round-42", "capsule");
    var copy = Hashes(savedFolder);
    // Every file of the automatic capsule, byte for byte (the book, the settings, the label, the
    // stream, the run log and the book after it), plus the game's sheet files.
    Assert.Equal(
      ["book-after.db", "book.db", "label.json", "run-log.txt", "settings.json", "stream.jsonl"],
      automatic.Keys.Order(StringComparer.Ordinal));
    foreach (var (file, hash) in automatic) Assert.Equal(hash, copy[file]);
    Assert.Equal(["sheets/exd/world.exh", "sheets/exd/world_0.exd"], copy.Keys.Except(automatic.Keys).Order(StringComparer.Ordinal));
    Assert.Equal([4, 5, 6, 7], File.ReadAllBytes(Path.Combine(savedFolder, "sheets", "exd", "world_0.exd")));

    // The next recorded Round replaces the automatic capsule; the saved one is not touched.
    RecordRound(43);
    Assert.Equal(43, CapsuleReader.ReadLabel(_capsule.Folder).RunId);
    Assert.Equal(copy, Hashes(savedFolder));
    Assert.Equal(["round-42"], Directory.GetDirectories(Path.Combine(Home, "saved-capsules")).Select(Path.GetFileName));
  }

  [Fact]
  public void Save_IsRefusedWhileARoundRecords_WithNothingRecorded_AndForARoundSavedAlready()
  {
    var sheets = new Sheets(GameVersion);
    Assert.Equal(SaveResult.NothingRecorded, SavedCapsules.Save(Home, recording: false, sheets.Source).Result);

    _capsule.Begin(42);
    var underway = SavedCapsules.Save(Home, recording: _capsule.Slot.Holds, sheets.Source); // the recorder hands the slot's hold
    Assert.Equal(SaveResult.Recording, underway.Result);
    _capsule.Slot.End();
    Assert.False(_capsule.Slot.Holds);
    Assert.False(Directory.Exists(SavedCapsules.FolderIn(Home)));

    Assert.Equal(SaveResult.Saved, SavedCapsules.Save(Home, recording: false, sheets.Source).Result);
    var first = Hashes(Path.Combine(SavedCapsules.FolderIn(Home), "round-42"));
    File.AppendAllText(Path.Combine(_capsule.Folder, Capsule.RunLogFile), "a line the saved copy never had");

    var again = SavedCapsules.Save(Home, recording: false, sheets.Source);

    Assert.Equal(SaveResult.AlreadySaved, again.Result);
    Assert.Equal("round-42", again.Name);
    Assert.Equal(first, Hashes(Path.Combine(SavedCapsules.FolderIn(Home), "round-42"))); // never replaced
    Assert.Equal(1, sheets.Reads); // the refusals read no game data
  }

  [Fact]
  public void ACapsuleSavedAfterAPatch_HasNoGameData_AndSaysWhy()
  {
    RecordRound(42);
    var sheets = new Sheets("2026.11.03.0000.0000");

    var saved = SavedCapsules.Save(Home, recording: false, sheets.Source);

    Assert.Equal(SaveResult.Saved, saved.Result);
    Assert.False(saved.GameData);
    Assert.Equal("the game is 2026.11.03 now, and the Round was recorded on 2026.10.21", saved.Why);
    Assert.Equal(0, sheets.Reads);
    Assert.False(Directory.Exists(Path.Combine(SavedCapsules.FolderIn(Home), "round-42", "capsule", "sheets")));
    Assert.False(Assert.Single(SavedCapsules.List(Home)).GameData);
  }

  [Fact]
  public void AnUnknownGameVersion_IsNeverTakenForTheRoundsOwn()
  {
    // A label and an install that both read "unknown" (no version file) are not the same game.
    _capsule.Begin(_capsule.Request(runId: 42) with { GameVersion = () => SavedCapsules.UnknownVersion });
    _capsule.Slot.End();
    var sheets = new Sheets(SavedCapsules.UnknownVersion);

    var saved = SavedCapsules.Save(Home, recording: false, sheets.Source);

    Assert.Equal(SaveResult.Saved, saved.Result);
    Assert.False(saved.GameData);
    Assert.Equal("the game's version could not be read, so the game data could not be matched to the Round", saved.Why);
    Assert.Equal(0, sheets.Reads);
  }

  [Fact]
  public void TheLastCapsule_ReadsItsLabelAndSize_AndSaysWhenItsLabelCannotBeRead()
  {
    Assert.Null(SavedCapsules.Last(Home));
    RecordRound(42);
    var last = SavedCapsules.Last(Home)!;
    Assert.Equal(42, last.Label!.RunId);
    Assert.Equal(Directory.GetFiles(_capsule.Folder).Sum(f => new FileInfo(f).Length), last.Bytes);

    File.WriteAllText(Path.Combine(_capsule.Folder, Capsule.LabelFile), "not a label");

    var unreadable = SavedCapsules.Last(Home)!;
    Assert.Null(unreadable.Label);
    Assert.NotNull(unreadable.Unreadable);
  }

  [Fact]
  public void AFailedSave_LeavesNothingHalfWritten()
  {
    RecordRound(42);
    var broken = new GameDataSource(GameVersion, () => throw new IOException("the game's data could not be read"));

    var saved = SavedCapsules.Save(Home, recording: false, broken);

    Assert.Equal(SaveResult.Failed, saved.Result);
    Assert.Equal("the game's data could not be read", saved.Why);
    Assert.Empty(Directory.GetFileSystemEntries(SavedCapsules.FolderIn(Home)));
    // And the next Save, with the game readable, saves whole.
    Assert.Equal(SaveResult.Saved, SavedCapsules.Save(Home, recording: false, new Sheets(GameVersion).Source).Result);
  }

  [Fact]
  public void SavedCapsules_ListNewestFirst_WithTheirLabelSizeAndGameData_AndDeleteOneAtATime()
  {
    RecordRound(41);
    var saved41 = SavedCapsules.Save(Home, recording: false, new Sheets(GameVersion).Source);
    _capsule.Clock.Advance(TimeSpan.FromHours(2));
    RecordRound(42);
    var saved42 = SavedCapsules.Save(Home, recording: false, new Sheets("another version").Source);
    // A saved folder whose label cannot be read still lists (last), so it can be deleted.
    Directory.CreateDirectory(Path.Combine(SavedCapsules.FolderIn(Home), "round-7", "capsule"));

    var list = SavedCapsules.List(Home);

    Assert.Equal(["round-42", "round-41", "round-7"], list.Select(s => s.Name));
    Assert.Equal(42, list[0].Label!.RunId);
    Assert.Equal("test build", list[0].Label!.Build);
    Assert.Equal(GameVersion, list[0].Label!.GameVersion);
    Assert.Equal(1_800_000_000_123 + 2 * 3_600_000, list[0].Label!.BeganUtcMs);
    Assert.Equal(saved42.Bytes, list[0].Bytes);
    Assert.False(list[0].GameData);
    Assert.True(list[1].GameData);
    Assert.Equal(saved41.Bytes, list[1].Bytes);
    Assert.Null(list[2].Label);
    Assert.NotNull(list[2].Unreadable);

    Assert.True(SavedCapsules.Delete(Home, "round-41"));

    Assert.Equal(["round-42", "round-7"], SavedCapsules.List(Home).Select(s => s.Name));
    Assert.False(SavedCapsules.Delete(Home, "round-41"));
    Assert.Throws<ArgumentException>(() => SavedCapsules.Delete(Home, ".."));
    Assert.Throws<ArgumentException>(() => SavedCapsules.Delete(Home, "round-42\\capsule"));
    Assert.True(File.Exists(Path.Combine(_capsule.Folder, Capsule.LabelFile))); // the automatic capsule stands
  }

  [Fact]
  public void TurningRecordingOff_DeletesNothing_SavedOrAutomatic()
  {
    RecordRound(42);
    Assert.Equal(SaveResult.Saved, SavedCapsules.Save(Home, recording: false, new Sheets(GameVersion).Source).Result);
    var everything = Hashes(Home);

    // The next Round begins with recording off, as the recorder's begin does (round capsule 7: the
    // setting is read once, at the begin).
    _capsule.Begin(_capsule.Request(recording: false, runId: 43));
    _capsule.Slot.End();

    Assert.False(_capsule.Slot.IsOpen);
    Assert.Equal(everything, Hashes(Home));
  }

  [Fact]
  public void TheRecordingSectionsWords()
  {
    var zone = TimeZoneInfo.CreateCustomTimeZone("test", TimeSpan.FromHours(-6), "test", "test");
    // Round 129 began 2026-11-11 00:58:56 UTC, 18:58 at UTC-6.
    var label = new CapsuleLabel(1, 62, "2026.11.03.0000.0000", "a207c15 on books, built 2026-11-10 18:48", 129, 1_794_358_736_000, 0);

    Assert.Equal("Round 129, recorded Nov 10 18:58 - 92 MB, plus 16 MB of game data",
      SavedCapsules.LastWords(label, 96_000_000, 17_124_050, "2026.11.03.0000.0000", zone));
    Assert.Equal("Round 129, recorded Nov 10 18:58 - 92 MB", SavedCapsules.LastWords(label, 96_000_000, null, "2026.11.03.0000.0000", zone));
    Assert.Equal("Round 129, recorded Nov 10 18:58 - 92 MB, without game data (the game was patched since)",
      SavedCapsules.LastWords(label, 96_000_000, 17_124_050, "2026.11.17.0000.0000", zone));
    Assert.Equal("Round 129 is recording - save it once the Round ends.", SavedCapsules.RecordingWords(129));
    Assert.Equal("Round 129 is saved.", SavedCapsules.SavedAlreadyWords(129));
    Assert.Equal("No Round recorded yet.", SavedCapsules.NothingRecordedWords);
    Assert.Equal("The last Round's capsule cannot be read: no label", SavedCapsules.UnreadableLastWords("no label"));

    Assert.Equal("Saved Round 129 to saved-capsules\\round-129, 109 MB.",
      SavedCapsules.OutcomeWords(new(SaveResult.Saved, "round-129", 114_000_000, true, null)));
    Assert.Equal("Saved Round 129 to saved-capsules\\round-129, 92 MB, without game data: the game is 2026.11.17 now, and the Round was recorded on 2026.11.03.",
      SavedCapsules.OutcomeWords(new(SaveResult.Saved, "round-129", 96_000_000, false, "the game is 2026.11.17 now, and the Round was recorded on 2026.11.03")));
    Assert.Equal("Round 129 is saved already, in saved-capsules\\round-129.",
      SavedCapsules.OutcomeWords(new(SaveResult.AlreadySaved, "round-129", 114_000_000, true, null)));
    Assert.Equal("Round 129 could not be saved: the disk is full",
      SavedCapsules.OutcomeWords(new(SaveResult.Failed, "round-129", 0, false, "the disk is full")));

    Assert.Equal("Round 129 - recorded Nov 10 18:58 - build a207c15 - game 2026.11.03 - 109 MB",
      SavedCapsules.RowWords(new("round-129", label, null, 114_000_000, true), zone));
    Assert.Equal("Round 129 - recorded Nov 10 18:58 - build a207c15 - game 2026.11.03 - 92 MB - no game data",
      SavedCapsules.RowWords(new("round-129", label, null, 96_000_000, false), zone));
    Assert.Equal("round-7 - its label cannot be read - 1 MB", SavedCapsules.RowWords(new("round-7", null, "no label", 10, false), zone));
    Assert.Equal("2026.10.16", SavedCapsules.ShortVersion("2026.10.16.0000.0000"));
    Assert.Equal("2026.10.16.0000.0001", SavedCapsules.ShortVersion("2026.10.16.0000.0001")); // a real tail stays
    Assert.Equal("unknown", SavedCapsules.ShortVersion("unknown"));
  }

  [Fact]
  public void EverySheetTheLogicReads_IsOneASaveCopies()
  {
    // Each GetExcelSheet<T> / GetSubrowExcelSheet<T> in the plugin names its sheet by type; a
    // sheet missing from the list would replay off the installed game, whatever patch it is on.
    var read = new SortedSet<string>(StringComparer.Ordinal);
    var pattern = new System.Text.RegularExpressions.Regex(@"Get(?:Subrow)?ExcelSheet<(?:[A-Za-z]+\.)*([A-Za-z]+)>");
    foreach (var file in Directory.GetFiles(OrderRuleTests.PluginSourceDir(), "*.cs", SearchOption.AllDirectories))
    {
      if (file.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}")) continue;
      foreach (System.Text.RegularExpressions.Match m in pattern.Matches(File.ReadAllText(file))) read.Add(m.Groups[1].Value);
    }

    Assert.Equal(11, read.Count); // the eleven found on 2026-11-10; a new one fails below, naming it
    Assert.Empty(read.Except(SavedCapsules.Sheets));
    // And none copied that nothing reads: the rest are the sheets reached only through a link,
    // which the Bench's replay findings named on Round 129.
    Assert.Equal(SavedCapsules.Followed.Order(StringComparer.Ordinal), SavedCapsules.Sheets.Except(read).Order(StringComparer.Ordinal));
  }
}
