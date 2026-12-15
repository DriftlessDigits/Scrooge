using ECommons;
using FFXIVClientStructs.FFXIV.Component.GUI;

namespace Scrooge;

/// <summary>
/// Live-only window lookup helpers (<see cref="IsOpen"/>, <see cref="IsVisible"/>,
/// <see cref="IsReady"/>, <see cref="TryGetReadyWindow"/>).
///
/// <para>Live-only because replay never runs executors (broad location checks use
/// <see cref="IGame.Windows"/>). Returned native <c>AtkUnitBase*</c> pointers are valid
/// only within the current task step.</para>
/// </summary>
internal sealed unsafe partial class LiveGame
{
  /// <summary>Whether the game holds the window <paramref name="name"/> at all (shown, loading or hidden).</summary>
  internal static bool IsOpen(string name)
    => GenericHelpers.TryGetAddonByName<AtkUnitBase>(name, out _);

  /// <summary>Whether the game holds the window <paramref name="name"/> and it is currently visible.</summary>
  internal static bool IsVisible(string name)
    => GenericHelpers.TryGetAddonByName<AtkUnitBase>(name, out var addon) && addon != null && addon->IsVisible;

  /// <summary>Whether the window <paramref name="name"/> is open AND ready - shown and loaded.</summary>
  internal static bool IsReady(string name) => Window(name).Ready;

  /// <summary>
  /// The window <paramref name="name"/> when it is open and ready, for the step that reads
  /// or clicks it next; false (and null) otherwise.
  /// </summary>
  internal static bool TryGetReadyWindow(string name, out AtkUnitBase* addon)
  {
    if (GenericHelpers.TryGetAddonByName<AtkUnitBase>(name, out addon) && GenericHelpers.IsAddonReady(addon))
      return true;

    addon = null;
    return false;
  }
}
