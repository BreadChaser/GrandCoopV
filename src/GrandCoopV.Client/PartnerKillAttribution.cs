using System;
using System.Collections.Generic;
using GTA;
using GTA.Math;
using GTA.Native;
using GrandCoopV.Core;
using RageCoop.Client.Scripting;

namespace GrandCoopV.Client
{
    /// <summary>
    /// Host-side Partner mission-kill attribution. When a Partner shoots or kills a Story
    /// mission enemy that Host hasn't damaged yet, registers a silent invisible 1-damage credit
    /// shot owned by Host so mission scripts checking HAS_ENTITY_BEEN_DAMAGED_BY_ENTITY(enemy, PLAYER_PED_ID())
    /// progress normally instead of soft-locking (e.g. Meltdown hostage rescue).
    /// </summary>
    internal sealed class PartnerKillAttribution
    {
        private readonly HashSet<int> _attributedHandles = new HashSet<int>();
        private DateTime _lastScanAt = DateTime.MinValue;
        private bool _wasInMission = false;

        public void Reset()
        {
            _attributedHandles.Clear();
            _lastScanAt = DateTime.MinValue;
            _wasInMission = false;
        }

        public void TickHost(Ped me, DateTime now, bool inCutscene, Func<int, Ped> getRemotePlayerPed)
        {
            bool missionActive = Game.IsMissionActive;
            if (!missionActive)
            {
                if (_wasInMission || _attributedHandles.Count > 0)
                {
                    _attributedHandles.Clear();
                    _wasInMission = false;
                }
                return;
            }
            _wasInMission = true;

            if (me == null || !me.Exists() || me.IsDead) return;
            if (inCutscene || Function.Call<bool>(Hash.IS_CUTSCENE_ACTIVE) || Function.Call<bool>(Hash.IS_CUTSCENE_PLAYING))
                return;
            if ((now - _lastScanAt).TotalMilliseconds < PartnerKillAttributionPolicy.ScanIntervalMs) return;
            _lastScanAt = now;

            Dictionary<int, RageCoop.Client.Player> players = API.Players;
            if (players == null || players.Count < 2 || getRemotePlayerPed == null) return;

            var remotePeds = new List<Ped>();
            var remoteHandles = new HashSet<int>();
            int localId = API.LocalPlayerID;
            foreach (KeyValuePair<int, RageCoop.Client.Player> kv in players)
            {
                if (kv.Key == localId) continue;
                Ped rp = getRemotePlayerPed(kv.Key);
                if (rp != null && rp.Exists())
                {
                    remotePeds.Add(rp);
                    remoteHandles.Add(rp.Handle);
                }
            }
            if (remotePeds.Count == 0) return;

            try
            {
                Ped[] nearby = World.GetNearbyPeds(me.Position, PartnerKillAttributionPolicy.ScanRadiusMeters);
                if (nearby == null || nearby.Length == 0) return;

                for (int i = 0; i < nearby.Length; i++)
                {
                    Ped p = nearby[i];
                    if (p == null || !p.Exists()) continue;
                    int h = p.Handle;
                    if (h == me.Handle || remoteHandles.Contains(h) || _attributedHandles.Contains(h)) continue;
                    if (!Function.Call<bool>(Hash.IS_ENTITY_A_MISSION_ENTITY, h)) continue;

                    bool isProtectedAlly = RemotePedAnimStabilizer.ProtectedStoryAllyModels.Contains(p.Model.Hash);
                    int rel = Function.Call<int>(Hash.GET_RELATIONSHIP_BETWEEN_PEDS, h, me.Handle);
                    bool friendly = rel == 0 || rel == 1;
                    bool damagedByHost = Function.Call<bool>(Hash.HAS_ENTITY_BEEN_DAMAGED_BY_ENTITY, h, me.Handle, true);
                    if (damagedByHost)
                    {
                        _attributedHandles.Add(h);
                        continue;
                    }

                    bool damagedByPartner = false;
                    bool killedByPartnerOrSync = false;
                    int sod = p.IsDead ? Function.Call<int>(Hash.GET_PED_SOURCE_OF_DEATH, h) : 0;
                    uint cod = p.IsDead ? unchecked((uint)Function.Call<int>(Hash.GET_PED_CAUSE_OF_DEATH, h)) : 0u;
                    if (p.IsDead && (remoteHandles.Contains(sod) || cod == PartnerKillAttributionPolicy.RageCoopSyncedKillHash))
                    {
                        killedByPartnerOrSync = true;
                    }
                    for (int r = 0; r < remotePeds.Count && !damagedByPartner; r++)
                    {
                        if (Function.Call<bool>(Hash.HAS_ENTITY_BEEN_DAMAGED_BY_ENTITY, h, remotePeds[r].Handle, true))
                        {
                            damagedByPartner = true;
                        }
                    }

                    var check = new PartnerKillAttributionCheck
                    {
                        IsHost = true,
                        MissionActive = true,
                        InCutscene = false,
                        IsMissionEntity = true,
                        IsLocalPlayer = false,
                        IsRemotePlayer = false,
                        IsProtectedStoryAlly = isProtectedAlly,
                        AlreadyAttributed = false,
                        AlreadyDamagedByHost = false,
                        IsDead = p.IsDead,
                        IsFriendlyToHost = friendly,
                        DamagedByPartner = damagedByPartner,
                        KilledByPartnerOrSyncedDeath = killedByPartnerOrSync,
                        HealthBelowMax = p.Health < p.MaxHealth
                    };

                    if (!PartnerKillAttributionPolicy.ShouldCreditPartnerDamageToHost(check)) continue;

                    CreditSilentHostHit(me, p);
                    _attributedHandles.Add(h);
                }
            }
            catch (Exception ex)
            {
                CoopLog.WarnThrottled("PartnerKillAttribution.TickHost", ex);
            }
        }

        private static void CreditSilentHostHit(Ped host, Ped target)
        {
            uint weapon = PartnerKillAttributionPolicy.CreditWeaponHash;
            if (!Function.Call<bool>(Hash.HAS_WEAPON_ASSET_LOADED, weapon))
            {
                Function.Call(Hash.REQUEST_WEAPON_ASSET, weapon, 31, 0);
            }
            Vector3 dst = Function.Call<Vector3>(Hash.GET_PED_BONE_COORDS, target.Handle, 24818, 0f, 0f, 0f);
            if (dst.LengthSquared() < 0.01f) dst = target.Position;
            Vector3 src = dst + new Vector3(0f, 0f, 0.22f);
            Function.Call(Hash.SHOOT_SINGLE_BULLET_BETWEEN_COORDS_IGNORE_ENTITY,
                src.X, src.Y, src.Z,
                dst.X, dst.Y, dst.Z,
                1, true, weapon, host.Handle, false, true, 1000f, host.Handle);
        }
    }
}
