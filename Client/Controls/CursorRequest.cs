using System;
using EFT.GlobalEvents;
using EFT.InputSystem;
using UnityEngine;

namespace SatelliteOverlay.Client.Controls;

/// <summary>
/// Asks the game for its mouse cursor while the flyout is in use, the way its own screens do.
/// </summary>
/// <remarks>
/// From ModProfiler's CursorRequestNode (maschine, MIT). A node in EFT's input tree whose ShouldLockCursor answers
/// ShowCursor: the game then frees and shows the cursor itself, once, with its own bitmap, and locks it again when the
/// node stops asking. Setting Cursor.visible directly would disagree with the game every frame and flicker (WebOverlay's
/// TROUBLESHOOTING). The tree lives for the whole session (ClientApplication keeps it with DontDestroyOnLoad), so the
/// node is added once. Without a tree (a game update), the game's global "show the cursor" event stands in.
/// </remarks>
internal sealed class CursorRequest : InputNode
{
    private static CursorRequest node;
    private static bool unavailable;

    // The global flag was raised for want of a tree: it must be lowered the same way, or the cursor stays free.
    private static bool globalRaised;
    private bool wanted;

    internal static void Want(bool on)
    {
        if (unavailable)
        {
            ThroughGlobalEvent(on);
            return;
        }

        try
        {
            if (node == null)
            {
                InputTree tree = GameObject.Find("___Input")?.GetComponent<InputTree>();
                if (tree == null)
                {
                    if (on || globalRaised)
                        ThroughGlobalEvent(on);
                    return;
                }

                var host = new GameObject("SatelliteOverlay_CursorRequest");
                DontDestroyOnLoad(host);
                node = host.AddComponent<CursorRequest>();
                tree.Add(node);
            }

            node.wanted = on;
            if (!on && globalRaised)
                ThroughGlobalEvent(false);
        }
        catch (Exception error)
        {
            unavailable = true;
            Plugin.Log.LogWarning(
                $"the game's input tree could not be used for the cursor ({error.GetType().Name}); using the global cursor flag."
            );
            ThroughGlobalEvent(on);
        }
    }

    private static void ThroughGlobalEvent(bool on)
    {
        try
        {
            GlobalEventsController.Instance.CreateCommonEvent<ToggleShowInGameCursorEvent>().Invoke(on);
            globalRaised = on;
        }
        catch (Exception error)
        {
            Plugin.Log.LogWarning($"the game's cursor could not be freed: {error.Message}");
        }
    }

    public override ECursorResult ShouldLockCursor() =>
        wanted ? ECursorResult.ShowCursor : ECursorResult.Ignore;

    public override ETranslateResult TranslateCommand(ECommand command) => ETranslateResult.Ignore;

    public override void TranslateAxes(ref float[] axes) { }
}
