using System.Collections.Generic;
using System.Linq;
using Dalamud.Utility;
using ECommons.DalamudServices;
using Lumina.Data;
using Lumina.Data.Files.Excel;

namespace Scrooge.Recording;

/// <summary>
/// THE GAME'S OWN SHEET FILES, for a capsule Save: for each sheet the logic reads
/// (<see cref="SavedCapsules.Sheets"/>), reads its header (<c>exd/&lt;sheet&gt;.exh</c>) and every
/// page in the client's language (or language-free pages when unlocalized) through Dalamud's own
/// reader of the installed game - the raw bytes under the paths the game uses, which a replay's
/// reader requests. Reads installed data sheets rather than live game state.
/// </summary>
internal static class GameDataFiles
{
  /// <summary>The installed game's data as a Save is handed it: its version, and the sheet files read when asked.</summary>
  internal static GameDataSource Installed() => new(InstalledVersion(), Read);

  /// <summary>The installed game's version (Lumina's <c>ffxiv</c> repository), as the capsule's label holds it.</summary>
  internal static string InstalledVersion() =>
    Svc.Data.GameData.Repositories.TryGetValue("ffxiv", out var repository) ? repository.Version : SavedCapsules.UnknownVersion;

  /// <summary>
  /// What the sheet files come to, in bytes, so the settings can show what a Save adds before it
  /// is made: the headers' bytes and each page's size from the game's index (its unpacked size),
  /// never the pages themselves, so it is quick enough to run once on the framework thread. Null
  /// when they cannot be read (said once at Warning).
  /// </summary>
  internal static long? Bytes()
  {
    try
    {
      var game = Svc.Data.GameData;
      return Files().Sum(sheet => (long)sheet.Header.Data.Length
        + sheet.Pages.Sum(page => (long)(game.GetFileMetadata(page)?.RawFileSize
          ?? throw new KeyNotFoundException($"the game has no page {page}"))));
    }
    catch (System.Exception ex)
    {
      Svc.Log.Warning($"[Capsule] The game data a Save copies could not be measured: {ex.Message}");
      return null;
    }
  }

  private static IEnumerable<SheetFile> Read()
  {
    var game = Svc.Data.GameData;
    foreach (var (headerPath, header, pages) in Files())
    {
      yield return new SheetFile(headerPath, header.Data);
      foreach (var page in pages)
        yield return new SheetFile(page, (game.GetFile(page) ?? throw new KeyNotFoundException($"the game has no page {page}")).Data);
    }
  }

  /// <summary>Each sheet's header path, its header, and the paths of the pages the game reads it from.</summary>
  private static IEnumerable<(string HeaderPath, ExcelHeaderFile Header, IReadOnlyList<string> Pages)> Files()
  {
    var game = Svc.Data.GameData;
    var client = Svc.Data.Language.ToLumina();
    foreach (var sheet in SavedCapsules.Sheets)
    {
      var name = sheet.ToLowerInvariant();
      var headerPath = $"exd/{name}.exh";
      var header = game.GetFile<ExcelHeaderFile>(headerPath)
        ?? throw new KeyNotFoundException($"the game has no sheet {sheet} ({headerPath})");

      // The language the game reads the sheet in: the client's, else the sheet's language-free pages.
      var languages = header.Languages.ToArray();
      var language = languages.Contains(client) ? client
        : languages.Contains(Language.None) ? Language.None
        : throw new KeyNotFoundException($"the sheet {sheet} has no pages in {client}");
      var suffix = language == Language.None ? "" : $"_{LanguageUtil.GetLanguageStr(language)}";
      yield return (headerPath, header, header.DataPages.Select(page => $"exd/{name}_{page.StartId}{suffix}.exd").ToList());
    }
  }
}
