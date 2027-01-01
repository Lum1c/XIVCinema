using System;
using System.Collections.Generic;
using System.Numerics;
using ConditionFlag = Dalamud.Game.ClientState.Conditions.ConditionFlag;
using FFXIVClientStructs.FFXIV.Client.Game;
using UIState = FFXIVClientStructs.FFXIV.Client.Game.UI.UIState;
using FFXIVClientStructs.FFXIV.Client.Graphics.Environment;
using FFXIVClientStructs.FFXIV.Client.UI.Info;
using XIVCinema.Core;
using XIVCinema.Native;
using GameFramework = FFXIVClientStructs.FFXIV.Client.System.Framework.Framework;
using SceneCameras = FFXIVClientStructs.FFXIV.Client.Graphics.Scene.CameraManager;
using static XIVCinema.XIVCinemaPlugin;

namespace XIVCinema.Game;

internal readonly record struct WorldState(SceneKey Scene, nint Layout, Vector3 Player, float Heading,
    float EtSeconds, bool Indoor, bool GPose)
{
    public bool Ready => Layout != 0 && Scene.Valid;
    public Vector3 Listener => Player + new Vector3(0, 1.5f, 0);
    public ScreenPose Placement(Configuration c) => ScreenPose.Place(Scene, Player, Heading, c.ScreenWorldWidth, c.Distance, c.Bottom, c.Turn);
}

internal static unsafe class GameState
{
    public static bool Transit => XIVCinemaPlugin.Conditions[ConditionFlag.BetweenAreas] || XIVCinemaPlugin.Conditions[ConditionFlag.BetweenAreas51];
    public static bool Restricted => Transit || XIVCinemaPlugin.Conditions[ConditionFlag.WatchingCutscene] ||
        XIVCinemaPlugin.Conditions[ConditionFlag.WatchingCutscene78] || XIVCinemaPlugin.Conditions[ConditionFlag.OccupiedInCutSceneEvent] ||
        ClientState.IsPvPExcludingDen;
    public static long ServerSeconds() => GameFramework.GetServerTime();

    // Only the orientation is needed. FFXIV projects row vectors by View * Projection,
    // so the first *column* is the world-space right vector. Ignore pitch/zoom.
    public static Vector3 ListenRight(float heading)
    {
        var manager=SceneCameras.Instance();
        if (manager!=null && (uint)manager->CameraIndex < (uint)manager->Cameras.Length)
        {
            var camera=manager->CurrentCamera;
            if(camera!=null)
                return StereoMix.ViewRight(camera->ViewMatrix.M11,camera->ViewMatrix.M31,heading);
        }
        return StereoMix.ViewRight(0,0,heading);
    }

    public static WorldState ReadWorld()
    {
        if (!ClientState.IsLoggedIn || Restricted || ObjectTable.LocalPlayer is not { } player) return default;
        var (layout, _) = StageLayout.ReadReadyLayout();
        var world = PlayerState.CurrentWorld.RowId;
        var territory = ClientState.TerritoryType;
        if (layout == 0 || world is 0 or > ushort.MaxValue || territory is 0 or > ushort.MaxValue) return default;

        var ui = UIState.Instance();
        var instance = ui != null ? ui->PublicInstance.InstanceId : 0u;
        bool indoor = false;
        var h = HousingManager.Instance();
        if (h != null && h->CurrentTerritory != null)
        {
            if (h->IndoorTerritory != null && h->CurrentTerritory == (HousingTerritory*)h->IndoorTerritory)
            {
                // Do not send raw housing IDs. This tag just disambiguates rooms sharing a territory.
                var id = h->IndoorTerritory->HouseId.Id;
                instance = 0x80000000u | unchecked(((uint)id * 16777619u ^ (uint)(id >> 32)) & 0x3fffffffu);
                indoor = true;
            }
            else if (h->OutdoorTerritory != null && h->CurrentTerritory == (HousingTerritory*)h->OutdoorTerritory)
                instance = 0x40000000u | (byte)h->GetCurrentWard();
        }
        var env = EnvManager.Instance();
        float et = env != null ? env->DayTimeSeconds : float.NaN;
        if (!float.IsFinite(et) || et is < 0 or > 86400)
        {
            var f = GameFramework.Instance();
            et = f == null ? 43200 : f->ClientTime.EorzeaTime % 86400;
        }
        return new(new((ushort)territory,(ushort)world,instance), layout, player.Position, player.Rotation, et, indoor, ClientState.IsGPosing);
    }

    public static Party? ReadParty()
    {
        // During zoning the game may briefly return a partial, duplicate or self-less roster.
        // Never synthesize an authority or clear a local session because of a corrupt frame.
        try { return ReadRoster(); }
        catch (ArgumentException) { return null; }
    }

    private static Party? ReadRoster()
    {
        if (!ClientState.IsLoggedIn || Transit || PlayerState.ContentId == 0) return null;
        var me = PlayerState.ContentId;
        int n = PartyList.Length;
        if (n > 8) return null;
        if (n >= 2 && PartyList.PartyLeaderIndex < n)
        {
            var idx = PartyList.PartyLeaderIndex;
            if (idx >= n) return null;
            var members = new Member[n];
            bool complete=true;
            for (int i = 0; i < n; i++)
            {
                var p = PartyList[i];
                if (p == null) { complete=false; break; }
                members[i] = new(p.ContentId, p.Name.TextValue, p.World.RowId);
                if (!members[i].Valid) { complete=false; break; }
            }
            var id = PartyList.PartyId;
            if (complete) return new Party(id == 0 ? -1 : id, me, members[idx].Id, members);
        }

        // In a cross-world party outside an instance the normal local roster can be empty.
        var cr = InfoProxyCrossRealm.Instance();
        if (cr != null && cr->IsInCrossRealmParty && cr->GroupCount is >= 1 and <= 6 && cr->LocalPlayerGroupIndex < cr->GroupCount)
        {
            ref var group = ref cr->CrossRealmGroups[cr->LocalPlayerGroupIndex];
            if (group.GroupMemberCount is >= 2 and <= 8)
            {
                var list = new List<Member>(group.GroupMemberCount);
                ulong leader = 0;
                for (var i = 0; i < group.GroupMemberCount; i++)
                {
                    ref var member = ref group.GroupMembers[i];
                    if (member.HomeWorld <= 0 || member.ContentId == 0) return null;
                    list.Add(new(member.ContentId, member.NameString, (uint)member.HomeWorld));
                    if (member.IsPartyLeader) leader = member.ContentId;
                }
                if (leader == 0) return null;
                return new Party(-2, me, leader, list);
            }
        }
        if (n >= 2 || cr != null && cr->IsInCrossRealmParty) return null;
        var self = new Member(me, PlayerState.CharacterName, PlayerState.HomeWorld.RowId);
        return self.Valid ? new Party(0, me, me, [self]) : null;
    }
}
