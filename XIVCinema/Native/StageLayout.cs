// SPDX-License-Identifier: GPL-3.0-only
// Adapted 2026-12-30 for XIVCinema (single textured, depth-tested screen).
// Source: https://github.com/SAD777A/PrismStage/blob/ef8797ad3e8127931c44056158826d95076924ec/src/PrismStage.Plugin/Native/StageLayout.cs
using FFXIVClientStructs.FFXIV.Client.LayoutEngine;

namespace XIVCinema.Native;

internal static unsafe class StageLayout
{
    internal static (nint LayoutPtr, uint TerritoryId) ReadReadyLayout()
    {
        var world = LayoutWorld.Instance();
        if (world == null)
            return default;

        var active = world->ActiveLayout;
        if (active == null || active->InitState != 7)
            return default;

        return ((nint)active, active->TerritoryTypeId);
    }
}
