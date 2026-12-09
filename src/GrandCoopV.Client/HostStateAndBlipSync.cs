using System;
using System.Collections.Generic;
using System.Globalization;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;
using GTA;
using GTA.Math;
using GTA.Native;
using GTA.UI;
using GrandCoopV.Core;
using GrandCoopV.Protocol;
using RageCoop.Client;
using RageCoop.Client.Scripting;

namespace GrandCoopV.Client
{
    public partial class StoryCoopSyncClient
    {
        // ============================================================
        // STATE SYNC (POLICE, MONEY, ARMOR, WEAPONS, BLIPS, CUTSCENE)
        // ============================================================
        private void OnHostStateReceived(CustomEventReceivedArgs e)
        {
            if (!_running || !HostStateMessage.TryDecode(e?.Args, out HostStateMessage msg)) return;
            int hostWanted = msg.Wanted;
            int hostMoney = msg.Money;
            bool hasObj = msg.HasObjective;
            float ox = msg.ObjX;
            float oy = msg.ObjY;
            float oz = msg.ObjZ;
            bool hostMission = msg.InMission;
            int hostArmor = msg.Armor;
            bool hostCutscene = msg.InCutscene;
            string encodedBlips = msg.EncodedBlips;
            string encodedDoors = msg.EncodedDoors;
            bool hasHostPos = msg.HasHostPos;
            float hx = msg.HostX;
            float hy = msg.HostY;
            float hz = msg.HostZ;
            int hostMaxWanted = msg.MaxWanted;
            int hostHpPct = msg.HpPct;
            string hostObjHint = msg.ObjHint;

            API.QueueAction(() =>
            {
                if (_isHost || !_running) return;
                if (hasHostPos) _lastSeenHostPos = new Vector3(hx, hy, hz);
                _lastHostInMission = hostMission;
                _lastHostFullRideAt = msg.NeedsWingmanRide ? DateTime.UtcNow : DateTime.MinValue;
                _lastHostHpPct = hostHpPct;
                _lastHostArmorVal = Math.Max(0, hostArmor);
                _lastHostHasObj = hasObj;
                _lastHostObjPos = new Vector3(ox, oy, oz);
                _lastHostObjHint = hostObjHint;
                _doorSync.ApplySyncedHostDoors(encodedDoors);
                _towRopeSync.ApplyPartnerEnvAndTow(encodedDoors, GetVehicleBySyncId);
                _radioHud.ApplyHostStateRadioToken(encodedDoors);
                Ped me = Game.Player.Character;
                if (me == null || !me.Exists()) return;

                // 1. Sync Max Wanted Level & Police Stars (exact match to Rockstar's mission cop rules!)
                int clampedMax = Math.Max(0, Math.Min(5, hostMaxWanted));
                Function.Call(Hash.SET_MAX_WANTED_LEVEL, clampedMax);

                int myWanted = Game.Player.WantedLevel;
                DateTime utcNow = DateTime.UtcNow;
                bool inCutsceneOrRegroup = hostCutscene || _buddyPlayingCutscene || _protectedForHostCutscene || _smoothRegroupPhase != SmoothRegroupPhase.Idle;
                bool clearSuppress = utcNow < _wantedClearSuppressUntil;
                if (clampedMax == 0)
                {
                    if (myWanted > 0)
                    {
                        Game.Player.WantedLevel = 0;
                        Function.Call(Hash.SET_PLAYER_WANTED_LEVEL_NOW, Game.Player.Handle, false);
                    }
                    _lastAppliedHostWanted = 0;
                }
                else if (WantedSyncPolicy.ShouldPartnerReportWantedToHost(
                    myWanted, hostWanted, _lastAppliedHostWanted, clampedMax, inCutsceneOrRegroup, clearSuppress,
                    (utcNow - _lastBuddyWantedSent).TotalSeconds, out int reportWanted))
                {
                    _lastBuddyWantedSent = utcNow;
                    API.SendCustomEvent(EVT_BUDDY_WANTED, reportWanted);
                    _lastAppliedHostWanted = hostWanted;
                }
                else if (myWanted > hostWanted && hostWanted == _lastAppliedHostWanted && !inCutsceneOrRegroup && !clearSuppress)
                {
                    _lastAppliedHostWanted = hostWanted;
                }
                else if (myWanted != hostWanted)
                {
                    int targetW = Math.Min(hostWanted, clampedMax);
                    // Right after a clear, a stale Host snapshot must not hand the stars back.
                    if (!(targetW > myWanted && clearSuppress))
                    {
                        Game.Player.WantedLevel = targetW;
                        Function.Call(Hash.SET_PLAYER_WANTED_LEVEL_NOW, Game.Player.Handle, false);
                        _lastAppliedHostWanted = targetW;
                    }
                }
                else
                {
                    _lastAppliedHostWanted = hostWanted;
                }

                // 2. Co-op Wallet is driven authoritatively by server WALLET_SYNC; seed once before first server sync if unset
                if (hostMoney >= 0 && _partnerSession.CoopWalletCash < 0)
                {
                    _partnerSession.SyncInitialWalletFromHost(hostMoney);
                    _lastAppliedHostMoney = hostMoney;
                }

                // 3. Sync Armor upward
                if (hostArmor >= 0 && hostArmor != _lastAppliedHostArmor)
                {
                    if (hostArmor > me.Armor) me.Armor = hostArmor;
                    _lastAppliedHostArmor = hostArmor;
                }

                // 4. Keep mission interiors uncapped & pinned around Host so Partners never fall through floors
                _worldState.EnsurePartnerInteriorLoaded(_lastSeenHostPos, me, GetHostRemotePed());

                // 5. Cutscene protection fallback (when buddy isn't already playing the synced cutscene)
                if (hostCutscene)
                {
                    if (!_protectedForHostCutscene)
                    {
                        _protectedForHostCutscene = true;
                        me.IsInvincible = true;
                    }
                    if (!_buddyPlayingCutscene && string.IsNullOrEmpty(_pendingCutscene))
                    {
                        GTA.UI.Screen.ShowSubtitle("~y~Host is in a cutscene...~w~ (protected until it ends)", 1200);
                    }
                }
                else if (_protectedForHostCutscene)
                {
                    _protectedForHostCutscene = false;
                    if (!_smoothRegroupProtectApplied && !_buddyDowned && _buddySpawnProtectUntil == DateTime.MinValue && !_fxAndParticipant.IsSkyfallProtected)
                    {
                        me.IsInvincible = false;
                    }
                }

                // Sync all mission blips.
                if (!string.IsNullOrEmpty(encodedBlips))
                {
                    ApplyEncodedBlips(encodedBlips, hostMission);
                }
                else if (hasObj)
                {
                    string fallback = string.Format(
                        CultureInfo.InvariantCulture,
                        "{0:F0},{1:F0},{2:F0},{3},1",
                        ox, oy, oz, hostMission ? 5 : 27
                    );
                    ApplyEncodedBlips(fallback, hostMission);
                }
                else if (_syncedBlips.Count > 0)
                {
                    ClearSyncedBlips();
                }
            });
        }

        private void ApplyEncodedBlips(string encoded, bool hostMission)
        {
            if (encoded == _lastBlipSignature) return;

            ClearSyncedBlips();
            _lastBlipSignature = encoded;

            string[] entries = encoded.Split(';');
            bool routeSet = false;

            for (int i = 0; i < entries.Length && i < 12; i++)
            {
                string entry = entries[i];
                if (string.IsNullOrEmpty(entry)) continue;
                string[] parts = entry.Split(',');
                if (parts.Length < 5) continue;

                float x, y, z;
                int color, sprite;
                if (!float.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out x)) continue;
                if (!float.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out y)) continue;
                if (!float.TryParse(parts[2], NumberStyles.Float, CultureInfo.InvariantCulture, out z)) continue;
                if (!int.TryParse(parts[3], out color)) continue;
                if (!int.TryParse(parts[4], out sprite)) continue;

                Blip b = World.CreateBlip(new Vector3(x, y, z));
                if (b == null || !b.Exists()) continue;

                b.Sprite = (BlipSprite)sprite;
                b.Color = (BlipColor)color;

                if (color == 5 || color == 66)
                {
                    b.Name = "Mission Objective (Host)";
                    if (!routeSet) { b.ShowRoute = true; routeSet = true; }
                }
                else if (color == 1)
                {
                    b.Name = "Mission Target";
                }
                else if (color == 3)
                {
                    b.Name = "Mission Ally / Vehicle";
                }
                else
                {
                    b.Name = hostMission ? "Mission Marker" : "Host Waypoint";
                    if (!routeSet && !hostMission) { b.ShowRoute = true; routeSet = true; }
                }

                _syncedBlips.Add(b);
            }
        }

        private void OnBuddyWantedReceived(CustomEventReceivedArgs e)
        {
            if (!_running || !BuddyWantedMessage.TryDecode(e?.Args, out BuddyWantedMessage msg)) return;
            int buddyWanted = msg.WantedLevel;
            API.QueueAction(() =>
            {
                if (!_isHost || !_running) return;
                bool hostInCutscene = _hostCutsceneActive || Function.Call<bool>(Hash.IS_CUTSCENE_ACTIVE) || Function.Call<bool>(Hash.IS_CUTSCENE_PLAYING);
                int curMax = Function.Call<int>(Hash.GET_MAX_WANTED_LEVEL);
                if (WantedSyncPolicy.ShouldHostAcceptBuddyWanted(
                    buddyWanted, Game.Player.WantedLevel, curMax, hostInCutscene, DateTime.UtcNow < _wantedClearSuppressUntil, out int targetWanted))
                {
                    Game.Player.WantedLevel = targetWanted;
                    Function.Call(Hash.SET_PLAYER_WANTED_LEVEL_NOW, Game.Player.Handle, false);
                }
            });
        }


        private void RunPeriodicSync()
        {
            Ped me = Game.Player.Character;
            if (me == null || !me.Exists()) return;

            int myGroup = me.RelationshipGroup.Hash;
            int buddyGroupHash = _buddyGroup.Hash;

            // Safety guarantee: whenever no cutscene is playing, ensure nothing stays stuck invisible!
            if (_hiddenForCutscene.Count > 0 && !Function.Call<bool>(Hash.IS_CUTSCENE_PLAYING))
            {
                RestoreHiddenCutsceneEntities();
            }

            // CRITICAL: Keep SYNCPED (all synced NPCs & enemies) NEUTRAL so Buddy can shoot EVERY enemy!
            SetMutualRel(3, myGroup, _syncPedGroupHash);
            Function.Call(Hash.SET_CAN_ATTACK_FRIENDLY, me.Handle, true, false);

            // Put ONLY actual remote player peds into COOP_BUDDY (separate from SYNCPED NPCs!)
            HashSet<int> remotePlayerHandles = new HashSet<int>();
            try
            {
                Dictionary<int, RageCoop.Client.Player> players = API.Players;
                if (players != null)
                {
                    foreach (KeyValuePair<int, RageCoop.Client.Player> kv in players)
                    {
                        if (kv.Key == API.LocalPlayerID) continue;
                        RageCoop.Client.Player pl = kv.Value;
                        Ped pPed = GetRemotePlayerPed(kv.Key);
                        if (pPed != null && pPed.Exists())
                        {
                            remotePlayerHandles.Add(pPed.Handle);
                            if (pPed.RelationshipGroup.Hash != buddyGroupHash)
                            {
                                pPed.RelationshipGroup = _buddyGroup;
                                Function.Call(Hash.SET_PED_RELATIONSHIP_GROUP_HASH, pPed.Handle, buddyGroupHash);
                                Function.Call(Hash.SET_PED_RELATIONSHIP_GROUP_DEFAULT_HASH, pPed.Handle, buddyGroupHash);
                            }
                        }
                    }
                }
            }
            catch (Exception coopEx) { CoopLog.WarnThrottled("StoryCoopSyncClient.RunPeriodicSync", coopEx); }

            // Directional PLAYER <-> COOP_BUDDY relationship:
            // 1) PLAYER -> COOP_BUDDY = 0 (Companion) so mission squadmates (Prologue Michael/Brad, Lamar) NEVER shoot Partners!
            // 2) COOP_BUDDY -> PLAYER = 3 (Neutral) + SET_CAN_ATTACK_FRIENDLY on both peds so PvP bullets/punches between friends register!
            Function.Call(Hash.CLEAR_RELATIONSHIP_BETWEEN_GROUPS, 5, myGroup, buddyGroupHash);
            Function.Call(Hash.SET_RELATIONSHIP_BETWEEN_GROUPS, 0, myGroup, buddyGroupHash);
            Function.Call(Hash.SET_RELATIONSHIP_BETWEEN_GROUPS, 3, buddyGroupHash, myGroup);
            Function.Call(Hash.NETWORK_SET_FRIENDLY_FIRE_OPTION, true);

            if (_isHost)
            {
                RunHostPeriodicRelationships(me, myGroup, buddyGroupHash, remotePlayerHandles);
            }
            else if (_roleKnown)
            {
                RunPartnerPeriodicCleanWorld(me, remotePlayerHandles);
            }
        }

        private void RunHostPeriodicRelationships(Ped me, int myGroup, int buddyGroupHash, HashSet<int> remotePlayerHandles)
        {
            // Make Host's real cops chase & shoot BOTH Host and Buddy when wanted > 0!
            int copGroup = Function.Call<int>(Hash.GET_HASH_KEY, "COP");
            int armyGroup = Function.Call<int>(Hash.GET_HASH_KEY, "ARMY");
            int hostWantedNow = Game.Player.WantedLevel;
            int mySquadGroup = Function.Call<int>(Hash.GET_PLAYER_GROUP, Game.Player.Handle);
            SetMutualRel(hostWantedNow > 0 ? 5 : 3, copGroup, buddyGroupHash);
            SetMutualRel(hostWantedNow >= 4 ? 5 : 3, armyGroup, buddyGroupHash);

            NativeAudioState audio = NativeAudioState.Read();
            Ped[] peds = World.GetNearbyPeds(me, 220f);
            HashSet<int> activeHostileGroups = CollectActiveHostileGroups(
                peds, me, myGroup, buddyGroupHash, copGroup, armyGroup, mySquadGroup, remotePlayerHandles);

            for (int i = 0; i < peds.Length; i++)
            {
                Ped p = peds[i];
                if (p == null || !p.Exists() || p.IsDead || p == me) continue;
                if (remotePlayerHandles.Contains(p.Handle)) continue;
                if (_companions.IsManagedHandle(p.Handle)) continue;

                int pGroup = p.RelationshipGroup.Hash;
                if (pGroup == buddyGroupHash || pGroup == _syncPedGroupHash || pGroup == copGroup || pGroup == armyGroup) continue;

                int relToMe = Function.Call<int>(Hash.GET_RELATIONSHIP_BETWEEN_PEDS, p.Handle, me.Handle);
                int relGroup = Function.Call<int>(Hash.GET_RELATIONSHIP_BETWEEN_GROUPS, pGroup, myGroup);
                bool inMySquad = Function.Call<bool>(Hash.IS_PED_IN_GROUP, p.Handle) &&
                                 Function.Call<int>(Hash.GET_PED_GROUP_INDEX, p.Handle) == mySquadGroup;
                bool isKnownAlly = (pGroup == myGroup) || inMySquad || ProtectedStoryAllyModels.Contains(p.Model.Hash) ||
                                   (relToMe >= 0 && relToMe <= 2) || (relGroup >= 0 && relGroup <= 2);

                if (isKnownAlly)
                {
                    Function.Call(Hash.CLEAR_RELATIONSHIP_BETWEEN_GROUPS, 5, pGroup, buddyGroupHash);
                    Function.Call(Hash.SET_RELATIONSHIP_BETWEEN_GROUPS, 0, pGroup, buddyGroupHash);
                    Function.Call(Hash.SET_CAN_ATTACK_FRIENDLY, p.Handle, false, false);
                    Function.Call(Hash.SET_PED_CONFIG_FLAG, p.Handle, 128, false); // Disable agitation from nearby Buddy gunfire
                    bool targetingBuddy = false;
                    if (p.IsInCombat && p.CombatTarget != null && p.CombatTarget.Exists() && remotePlayerHandles.Contains(p.CombatTarget.Handle))
                    {
                        targetingBuddy = true;
                    }
                    else
                    {
                        foreach (int rh in remotePlayerHandles)
                        {
                            if (Function.Call<bool>(Hash.IS_PED_IN_COMBAT, p.Handle, rh))
                            {
                                targetingBuddy = true;
                                break;
                            }
                        }
                    }
                    if (targetingBuddy && audio.CanClearAllyTasks(p.Handle))
                    {
                        p.Task.ClearAll();
                        Function.Call(Hash.CLEAR_PED_SECONDARY_TASK, p.Handle);
                        Function.Call(Hash.REGISTER_HATED_TARGETS_AROUND_PED, p.Handle, 60f);
                        SendDiag("ALLY_FF_STOP", string.Format(CultureInfo.InvariantCulture,
                            "m=0x{0:X} grp=0x{1:X} relMe={2} relGrp={3} squad={4}",
                            p.Model.Hash, pGroup, relToMe, relGroup, inMySquad ? 1 : 0), 1.5);
                    }
                }
                else if (activeHostileGroups.Contains(pGroup))
                {
                    SetMutualRel(5, pGroup, buddyGroupHash);
                }
                else if (relToMe >= 4 || relGroup >= 4)
                {
                    SetMutualRel(1, pGroup, buddyGroupHash);
                    if (p.IsInCombat)
                    {
                        Ped target = p.CombatTarget;
                        if (target != null && target.Exists() && remotePlayerHandles.Contains(target.Handle) &&
                            audio.CanClearAllyTasks(p.Handle))
                        {
                            p.Task.ClearAll();
                        }
                    }
                }
            }

            if (Game.IsMissionActive)
            {
                CheckMissionVehicles(me, remotePlayerHandles);
            }
        }

        private HashSet<int> CollectActiveHostileGroups(
            Ped[] peds, Ped me, int myGroup, int buddyGroupHash,
            int copGroup, int armyGroup, int mySquadGroup, HashSet<int> remotePlayerHandles)
        {
            HashSet<int> activeHostileGroups = new HashSet<int>();
            for (int i = 0; i < peds.Length; i++)
            {
                Ped p = peds[i];
                if (p == null || !p.Exists() || p.IsDead || p == me) continue;
                if (remotePlayerHandles.Contains(p.Handle)) continue;
                if (_companions.IsManagedHandle(p.Handle)) continue;

                int pGroup = p.RelationshipGroup.Hash;
                if (pGroup == buddyGroupHash || pGroup == _syncPedGroupHash || pGroup == copGroup || pGroup == armyGroup || pGroup == myGroup) continue;
                if (ProtectedStoryAllyModels.Contains(p.Model.Hash)) continue;
                if (Function.Call<bool>(Hash.IS_PED_IN_GROUP, p.Handle) &&
                    Function.Call<int>(Hash.GET_PED_GROUP_INDEX, p.Handle) == mySquadGroup) continue;

                int relToMe = Function.Call<int>(Hash.GET_RELATIONSHIP_BETWEEN_PEDS, p.Handle, me.Handle);
                int relGroup = Function.Call<int>(Hash.GET_RELATIONSHIP_BETWEEN_GROUPS, pGroup, myGroup);
                if ((relToMe >= 0 && relToMe <= 2) || (relGroup >= 0 && relGroup <= 2)) continue;
                if (relToMe != 5 && relGroup != 5) continue;

                bool fightingHostOrAllies = p.IsInCombat && p.CombatTarget != null && p.CombatTarget.Exists() &&
                                            !remotePlayerHandles.Contains(p.CombatTarget.Handle);
                bool damagedInFight = p.Health > 0 && p.Health < p.MaxHealth;
                if (fightingHostOrAllies || p.IsShooting || damagedInFight)
                {
                    activeHostileGroups.Add(pGroup);
                }
            }
            return activeHostileGroups;
        }

        private void RunPartnerPeriodicCleanWorld(Ped me, HashSet<int> remotePlayerHandles)
        {
            _worldState.EnsurePartnerInteriorLoaded(_lastSeenHostPos, me, GetHostRemotePed());
            bool buddyInCutscene = Function.Call<bool>(Hash.IS_CUTSCENE_PLAYING) || _buddyPlayingCutscene;
            TrackHostOriginatedVehicles();

            Ped[] peds = World.GetNearbyPeds(me, 220f);
            for (int i = 0; i < peds.Length; i++)
            {
                Ped p = peds[i];
                if (p == null || !p.Exists() || p == me) continue;
                if (remotePlayerHandles.Contains(p.Handle)) continue;
                if (_companions.IsManagedHandle(p.Handle)) continue;

                bool isSyncedFromHost = IsRemoteSyncedPed(p.Handle) || p.RelationshipGroup.Hash == _syncPedGroupHash;
                if (isSyncedFromHost)
                {
                    if (!buddyInCutscene && (!p.IsVisible || Function.Call<int>(Hash.GET_ENTITY_ALPHA, p.Handle) < 250))
                    {
                        Function.Call(Hash.RESET_ENTITY_ALPHA, p.Handle);
                        Function.Call(Hash.SET_ENTITY_VISIBLE, p.Handle, true, false);
                        p.IsVisible = true;
                    }
                    if (!p.IsDead)
                    {
                        if (ProtectedStoryAllyModels.Contains(p.Model.Hash))
                        {
                            p.RelationshipGroup = _buddyGroup;
                            Function.Call(Hash.SET_CAN_ATTACK_FRIENDLY, p.Handle, false, false);
                            Function.Call(Hash.SET_PED_CAN_BE_TARGETTED, p.Handle, false);
                            Function.Call(Hash.SET_PED_CAN_BE_TARGETTED_BY_PLAYER, p.Handle, Game.Player.Handle, false);
                        }
                        else
                        {
                            Function.Call(Hash.SET_PED_CAN_BE_TARGETTED, p.Handle, true);
                            Function.Call(Hash.SET_PED_CAN_BE_TARGETTED_BY_PLAYER, p.Handle, Game.Player.Handle, true);
                        }
                    }
                    continue;
                }

                if (!_suppressingLocalWorld || buddyInCutscene) continue;
                if (p.IsInVehicle() && p.CurrentVehicle == me.CurrentVehicle) continue;
                if (ProtectedShopClerkModels.Contains(p.Model.Hash)) continue;

                if (Function.Call<bool>(Hash.IS_ENTITY_A_MISSION_ENTITY, p.Handle))
                {
                    Function.Call(Hash.SET_ENTITY_AS_MISSION_ENTITY, p.Handle, true, true);
                }
                p.Delete();
                _delPedsCount++;
            }

            if (_suppressingLocalWorld && !buddyInCutscene)
            {
                SweepPartnerLocalVehicles(me, remotePlayerHandles);
            }
        }

        private void TrackHostOriginatedVehicles()
        {
            if (_vehsByIdField == null) return;
            try
            {
                Dictionary<int, SyncedVehicle> dv = _vehsByIdField.GetValue(null) as Dictionary<int, SyncedVehicle>;
                if (dv == null) return;

                if (_hostOriginatedVehIds.Count > 500)
                {
                    List<int> dropIds = new List<int>();
                    foreach (int id in _hostOriginatedVehIds)
                    {
                        if (!dv.ContainsKey(id)) dropIds.Add(id);
                    }
                    for (int k = 0; k < dropIds.Count; k++) _hostOriginatedVehIds.Remove(dropIds[k]);
                }
                if (_hostOriginatedVehHandles.Count > 500)
                {
                    HashSet<int> liveHandles = new HashSet<int>();
                    foreach (SyncedVehicle svCheck in RageCoopBridge.SnapshotVehicles(dv))
                    {
                        if (svCheck != null && svCheck.MainVehicle != null && svCheck.MainVehicle.Exists())
                            liveHandles.Add(svCheck.MainVehicle.Handle);
                    }
                    _hostOriginatedVehHandles.IntersectWith(liveHandles);
                    _buddyProtectedVehHandles.IntersectWith(liveHandles);
                }
                foreach (SyncedVehicle sv in RageCoopBridge.SnapshotVehicles(dv))
                {
                    if (sv != null && !sv.IsLocal)
                    {
                        _hostOriginatedVehIds.Add(sv.ID);
                        if (sv.MainVehicle != null && sv.MainVehicle.Exists())
                            _hostOriginatedVehHandles.Add(sv.MainVehicle.Handle);
                    }
                }
            }
            catch (Exception coopEx) { CoopLog.WarnThrottled("StoryCoopSyncClient.TrackHostOriginatedVehicles", coopEx); }
        }

        private void SweepPartnerLocalVehicles(Ped me, HashSet<int> remotePlayerHandles)
        {
            Function.Call(Hash.SET_DISPATCH_COPS_FOR_PLAYER, Game.Player.Handle, false);

            int myLastVehHandle = (me.LastVehicle != null && me.LastVehicle.Exists()) ? me.LastVehicle.Handle : 0;
            Vehicle[] vehs = World.GetNearbyVehicles(me, 220f);
            for (int i = 0; i < vehs.Length; i++)
            {
                Vehicle v = vehs[i];
                if (v == null || !v.Exists()) continue;
                if (v == me.CurrentVehicle || _playTogether.ProtectVehicle(v)) continue;
                if (myLastVehHandle != 0 && v.Handle == myLastVehHandle) continue;
                if (IsRemoteSyncedVehicle(v.Handle)) continue;
                if (_hostOriginatedVehHandles.Contains(v.Handle)) continue;
                if (_buddyProtectedVehHandles.Contains(v.Handle)) continue;

                if (_getVehicleByHandle != null)
                {
                    try
                    {
                        SyncedVehicle sv = _getVehicleByHandle.Invoke(null, new object[] { v.Handle }) as SyncedVehicle;
                        if (sv != null && (_hostOriginatedVehIds.Contains(sv.ID) || sv.ID == _buddyMyWingmanSyncId)) continue;
                    }
                    catch (Exception coopEx) { CoopLog.WarnThrottled("StoryCoopSyncClient.SweepPartnerLocalVehicles.LookupSyncVeh", coopEx); }
                }

                Ped drv = v.Driver;
                if (drv != null && drv.Exists() && (remotePlayerHandles.Contains(drv.Handle) || IsRemoteSyncedPed(drv.Handle)))
                    continue;

                Function.Call(Hash.SET_ENTITY_COLLISION, v.Handle, false, false);
                if (Function.Call<bool>(Hash.IS_ENTITY_A_MISSION_ENTITY, v.Handle))
                {
                    Function.Call(Hash.SET_ENTITY_AS_MISSION_ENTITY, v.Handle, true, true);
                }
                v.Delete();
                _delVehsCount++;
            }

            if (_vehsByIdField == null) return;
            try
            {
                Dictionary<int, SyncedVehicle> dv = _vehsByIdField.GetValue(null) as Dictionary<int, SyncedVehicle>;
                if (dv == null) return;
                foreach (SyncedVehicle sv in RageCoopBridge.SnapshotVehicles(dv))
                {
                    if (sv == null || !sv.IsLocal) continue;
                    if (_hostOriginatedVehIds.Contains(sv.ID) || sv.ID == _buddyMyWingmanSyncId) continue;
                    Vehicle v = sv.MainVehicle;
                    if (v == null || !v.Exists()) continue;
                    if (v == me.CurrentVehicle || _playTogether.ProtectVehicle(v, sv.ID)) continue;
                    if (myLastVehHandle != 0 && v.Handle == myLastVehHandle) continue;
                    if (_hostOriginatedVehHandles.Contains(v.Handle)) continue;
                    if (_buddyProtectedVehHandles.Contains(v.Handle)) continue;

                    Ped drv = v.Driver;
                    if (drv != null && drv.Exists() && (remotePlayerHandles.Contains(drv.Handle) || IsRemoteSyncedPed(drv.Handle)))
                        continue;

                    Function.Call(Hash.SET_ENTITY_COLLISION, v.Handle, false, false);
                    Function.Call(Hash.SET_ENTITY_AS_MISSION_ENTITY, v.Handle, true, true);
                    v.Delete();
                    _delVehsCount++;
                }
            }
            catch (Exception coopEx) { CoopLog.WarnThrottled("StoryCoopSyncClient.SweepPartnerLocalVehicles.DeleteLoop", coopEx); }
        }


        private static string GetSafeLocationLabel(Vector3 pos)
        {
            if (pos.LengthSquared() <= 1f) return "";
            try
            {
                string zone = World.GetZoneLocalizedName(pos);
                if (!string.IsNullOrWhiteSpace(zone) && !zone.Equals("San Andreas", StringComparison.OrdinalIgnoreCase))
                {
                    return zone.Trim();
                }
            }
            catch (Exception coopEx) { CoopLog.WarnThrottled("StoryCoopSyncClient.GetSafeLocationLabel.Zone", coopEx); }
            try
            {
                string street = World.GetStreetName(pos);
                if (!string.IsNullOrWhiteSpace(street))
                {
                    return street.Trim();
                }
            }
            catch (Exception coopEx) { CoopLog.WarnThrottled("StoryCoopSyncClient.GetSafeLocationLabel.Street", coopEx); }
            return "";
        }

        // RAGECOOP sync-id bridges for the tow/rope env sync (TowRopeSyncController)
        private int GetVehSyncIdByHandle(int handle)
        {
            if (handle == 0 || _getVehicleByHandle == null) return 0;
            try
            {
                SyncedVehicle sv = _getVehicleByHandle.Invoke(null, new object[] { handle }) as SyncedVehicle;
                return sv != null ? sv.ID : 0;
            }
            catch (Exception coopEx) { CoopLog.WarnThrottled("StoryCoopSyncClient.GetVehSyncIdByHandle", coopEx); return 0; }
        }

        private Vehicle GetVehicleBySyncId(int syncId)
        {
            if (syncId == 0) return null;
            SyncedVehicle sv = RageCoopBridge.LookupSyncedVehicle(syncId);
            Vehicle v = sv != null ? sv.MainVehicle : null;
            return v != null && v.Exists() ? v : null;
        }

        private void BroadcastHostState()
        {
            Ped me = Game.Player.Character;
            if (me == null || !me.Exists()) return;

            // Keep Story Mode emergency dispatch (Fire, Ambulance, Police 911 calls) enabled on Host
            // even if RAGECOOP's WorldThread disables dispatch services on connect.
            EnableAllDispatchServices(true);

            int wanted = Game.Player.WantedLevel;
            TickHostDynamicVehicleSoftLimit(wanted, DateTime.UtcNow);
            int money = Game.Player.Money;
            int armor = me.Armor;
            int weaponHash = (int)me.Weapons.Current.Hash;
            int ammo = me.Weapons.Current.Ammo;
            bool isMission = Game.IsMissionActive;
            // Use IS_CUTSCENE_PLAYING (NOT IS_CUTSCENE_ACTIVE!) so GTA V background cutscene preloading
            // near mission zones does NOT falsely tell Buddy "Host is in a cutscene..." while Host is still driving/flying!
            bool inCutscene = Function.Call<bool>(Hash.IS_CUTSCENE_PLAYING);

            bool hasObj;
            Vector3 objPos;
            int primaryBlipColor;
            int primaryBlipSprite;
            string blipsPayload = CollectHostBlips(me, isMission, out hasObj, out objPos, out primaryBlipColor, out primaryBlipSprite);
            _explosions.SetHostObjective(hasObj, objPos);
            string objHint = BuildHostObjectiveHint(isMission, hasObj, objPos, primaryBlipColor, primaryBlipSprite);

            string encodedDoors = _doorSync.BuildHostDoorsPayload(me);
            encodedDoors = EnvAndTowSyncCodec.AppendTokens(
                encodedDoors,
                _towRopeSync.BuildHostEnvAndTowTokens(me, GetVehSyncIdByHandle));
            encodedDoors = EnvAndTowSyncCodec.AppendTokens(
                encodedDoors,
                _radioHud.BuildHostRadioToken(me));
            Vector3 hostPos = me.Position;
            int maxWanted = Function.Call<int>(Hash.GET_MAX_WANTED_LEVEL);
            int hpPct = Math.Max(0, Math.Min(100, (int)(((me.Health - 100f) / Math.Max(1f, me.MaxHealth - 100f)) * 100f)));

            Vehicle ride = me.IsInVehicle() ? me.CurrentVehicle : null;
            bool needsWingmanRide = ride != null && ride.Exists() && !WingmanVehicleRuntime.Blocked(me, false) &&
                !TryFindFreePassengerSeat(ride, out _);
            var hostMsg = new HostStateMessage(
                wanted,
                money,
                weaponHash,
                ammo,
                hasObj,
                objPos.X,
                objPos.Y,
                objPos.Z,
                isMission,
                armor,
                inCutscene,
                blipsPayload,
                encodedDoors,
                true,
                hostPos.X,
                hostPos.Y,
                hostPos.Z,
                maxWanted,
                hpPct,
                objHint,
                needsWingmanRide
            );
            API.SendCustomEvent(EVT_HOST_STATE, hostMsg.Encode());
        }

        private string CollectHostBlips(
            Ped me, bool isMission,
            out bool hasObj, out Vector3 objPos, out int primaryBlipColor, out int primaryBlipSprite)
        {
            hasObj = false;
            objPos = Vector3.Zero;
            primaryBlipColor = 0;
            primaryBlipSprite = 0;
            StringBuilder blipsSb = new StringBuilder();
            int blipCount = 0;

            if (isMission)
            {
                int myHandle = me.Handle;
                int myVehHandle = (me.IsInVehicle() && me.CurrentVehicle != null && me.CurrentVehicle.Exists()) ? me.CurrentVehicle.Handle : 0;
                bool addedYellow = false;
                int extraCount = 0;

                int bh = Function.Call<int>(Hash.GET_FIRST_BLIP_INFO_ID, 1);
                while (Function.Call<bool>(Hash.DOES_BLIP_EXIST, bh) && !addedYellow)
                {
                    int alpha = Function.Call<int>(Hash.GET_BLIP_ALPHA, bh);
                    int disp = Function.Call<int>(Hash.GET_BLIP_INFO_ID_DISPLAY, bh);
                    int col = Function.Call<int>(Hash.GET_BLIP_COLOUR, bh);
                    if (alpha > 0 && disp != 0 && (col == 5 || col == 66))
                    {
                        Vector3 coords = Function.Call<Vector3>(Hash.GET_BLIP_COORDS, bh);
                        if (coords.Length() > 1f)
                        {
                            float rx = (float)Math.Round(coords.X / 2f) * 2f;
                            float ry = (float)Math.Round(coords.Y / 2f) * 2f;
                            float rz = (float)Math.Round(coords.Z / 2f) * 2f;
                            blipsSb.AppendFormat(CultureInfo.InvariantCulture, "{0:F0},{1:F0},{2:F0},{3},1", rx, ry, rz, col);
                            blipCount++;
                            addedYellow = true;
                            hasObj = true;
                            objPos = coords;
                            primaryBlipColor = col;
                            primaryBlipSprite = 1;
                        }
                    }
                    bh = Function.Call<int>(Hash.GET_NEXT_BLIP_INFO_ID, 1);
                }

                for (int s = 0; s < MissionBlipSprites.Length && extraCount < 4; s++)
                {
                    int spriteId = MissionBlipSprites[s];
                    int blipHandle = Function.Call<int>(Hash.GET_FIRST_BLIP_INFO_ID, spriteId);
                    while (Function.Call<bool>(Hash.DOES_BLIP_EXIST, blipHandle) && extraCount < 4)
                    {
                        int alpha = Function.Call<int>(Hash.GET_BLIP_ALPHA, blipHandle);
                        int disp = Function.Call<int>(Hash.GET_BLIP_INFO_ID_DISPLAY, blipHandle);
                        int color = Function.Call<int>(Hash.GET_BLIP_COLOUR, blipHandle);
                        bool shortRange = Function.Call<bool>(Hash.IS_BLIP_SHORT_RANGE, blipHandle);

                        if (alpha > 0 && disp != 0 && !shortRange && (color == 1 || color == 3))
                        {
                            int ent = Function.Call<int>(Hash.GET_BLIP_INFO_ID_ENTITY_INDEX, blipHandle);
                            if (ent != 0 && ent != myHandle && ent != myVehHandle &&
                                Function.Call<bool>(Hash.IS_ENTITY_A_MISSION_ENTITY, ent))
                            {
                                int effectiveColor = color;
                                if (effectiveColor == 1 && Function.Call<bool>(Hash.IS_ENTITY_A_PED, ent) &&
                                    ProtectedStoryAllyModels.Contains(Function.Call<int>(Hash.GET_ENTITY_MODEL, ent)))
                                {
                                    effectiveColor = 3;
                                }
                                Vector3 coords = Function.Call<Vector3>(Hash.GET_BLIP_COORDS, blipHandle);
                                if (coords.Length() > 1f && coords.DistanceTo(me.Position) < 600f)
                                {
                                    float rx = (float)Math.Round(coords.X / 2f) * 2f;
                                    float ry = (float)Math.Round(coords.Y / 2f) * 2f;
                                    float rz = (float)Math.Round(coords.Z / 2f) * 2f;

                                    if (blipCount > 0) blipsSb.Append(';');
                                    blipsSb.AppendFormat(CultureInfo.InvariantCulture, "{0:F0},{1:F0},{2:F0},{3},{4}", rx, ry, rz, effectiveColor, spriteId);
                                    blipCount++;
                                    extraCount++;

                                    if (!hasObj)
                                    {
                                        hasObj = true;
                                        objPos = coords;
                                        primaryBlipColor = effectiveColor;
                                        primaryBlipSprite = spriteId;
                                    }
                                }
                            }
                        }
                        blipHandle = Function.Call<int>(Hash.GET_NEXT_BLIP_INFO_ID, spriteId);
                    }
                }
            }

            if (blipCount == 0 && Game.IsWaypointActive)
            {
                Vector3 wp = World.WaypointPosition;
                if (wp.Length() > 1f)
                {
                    hasObj = true;
                    objPos = wp;
                    primaryBlipColor = 27;
                    primaryBlipSprite = 1;
                    blipsSb.AppendFormat(CultureInfo.InvariantCulture, "{0:F0},{1:F0},{2:F0},27,1", wp.X, wp.Y, wp.Z);
                }
            }

            return blipsSb.ToString();
        }

        private static string BuildHostObjectiveHint(
            bool isMission, bool hasObj, Vector3 objPos, int primaryBlipColor, int primaryBlipSprite)
        {
            if (isMission)
            {
                string loc = hasObj ? GetSafeLocationLabel(objPos) : "";
                if (primaryBlipColor == 5 || primaryBlipColor == 66)
                    return !string.IsNullOrEmpty(loc) ? ("Go to " + loc) : "Mission Objective";
                if (primaryBlipColor == 1)
                    return !string.IsNullOrEmpty(loc) ? ("Target: " + loc) : "Mission Target";
                if (primaryBlipColor == 3)
                {
                    bool isVehSprite = (primaryBlipSprite == 225 || primaryBlipSprite == 226 ||
                                        primaryBlipSprite == 422 || primaryBlipSprite == 423 || primaryBlipSprite == 427);
                    string kind = isVehSprite ? "Mission Vehicle" : "Mission Ally";
                    return !string.IsNullOrEmpty(loc) ? (kind + ": " + loc) : kind;
                }
                return "Mission Active";
            }
            if (hasObj && primaryBlipColor == 27)
            {
                string loc = GetSafeLocationLabel(objPos);
                return !string.IsNullOrEmpty(loc) ? ("Waypoint: " + loc) : "Host Waypoint";
            }
            return "";
        }

        private void CheckMissionVehicles(Ped me, HashSet<int> remotePlayerHandles)
        {
            if (me.IsInVehicle())
            {
                Vehicle v = me.CurrentVehicle;
                if (v != null && v.Exists() && v.Handle != _lastVehHandle)
                {
                    _lastVehHandle = v.Handle;
                    if (Function.Call<bool>(Hash.IS_ENTITY_A_MISSION_ENTITY, v.Handle))
                    {
                        v.LockStatus = VehicleLockStatus.Unlocked;
                    }
                }
            }
            else
            {
                _lastVehHandle = 0;
            }

            if (Game.IsMissionActive && (DateTime.UtcNow - _lastMissionVehWarn).TotalSeconds >= 8)
            {
                Vehicle[] nearbyVehs = World.GetNearbyVehicles(me, 80f);
                for (int i = 0; i < nearbyVehs.Length; i++)
                {
                    Vehicle v = nearbyVehs[i];
                    if (v == null || !v.Exists()) continue;
                    // Only genuine local mission vehicles count: never remote-synced cars, spawned Wingman cars or personal cars.
                    if (IsRemoteSyncedVehicle(v.Handle) || _buddyProtectedVehHandles.Contains(v.Handle) || IsSpawnedWingmanVehicle(v.Handle)) continue;
                    if (!Function.Call<bool>(Hash.IS_ENTITY_A_MISSION_ENTITY, v.Handle)) continue;

                    Ped driver = v.Driver;
                    if (driver != null && driver.Exists() && driver != me && remotePlayerHandles.Contains(driver.Handle))
                    {
                        _lastMissionVehWarn = DateTime.UtcNow;
                        Notification.PostTicker(
                            "~y~Co-op Warning:~w~ Buddy is driving a ~b~Mission Vehicle~w~! Host should drive mission vehicles so triggers don't freeze.",
                            false
                        );
                        break;
                    }
                }
            }
        }

        private static void SetMutualRel(int rel, int groupA, int groupB)
        {
            if (groupA == 0 || groupB == 0 || groupA == groupB) return;
            Function.Call(Hash.SET_RELATIONSHIP_BETWEEN_GROUPS, rel, groupA, groupB);
            Function.Call(Hash.SET_RELATIONSHIP_BETWEEN_GROUPS, rel, groupB, groupA);
        }

        private void CheckLocalMeleeSwing()
        {
            if (_menuOpen || API.IsChatFocused) return;
            Ped me = Game.Player.Character;
            if (me == null || !me.Exists() || me.IsDead) return;

            DateTime now = DateTime.UtcNow;
            if (_meleeSync.TryDetectLocalScriptedAnim(me, now, out string scriptedAnim))
            {
                API.SendCustomEvent(EVT_MELEE_SWING, API.LocalPlayerID, scriptedAnim, 0);
                return;
            }
            if (me.IsInVehicle()) return;
            if (_meleeSync.TryDetectLocal(me, now, out string anim, out bool heavy))
            {
                API.SendCustomEvent(EVT_MELEE_SWING, API.LocalPlayerID, anim, heavy ? 1 : 0);
            }
        }

        private void OnMeleeSwingReceived(CustomEventReceivedArgs e)
        {
            if (!_running || !MeleeSwingMessage.TryDecode(e?.Args, out MeleeSwingMessage msg)) return;
            int senderId = msg.SenderId;
            bool heavy = msg.Heavy;
            bool isCompanion = CompanionProtagonistCore.IsPacket(msg.Dict);
            bool isVehCosmetics = VehicleCosmeticCodec.IsPacket(msg.Dict);
            bool isNpcAnim = NpcAnimCatalog.IsPacket(msg.Dict);
            bool isBanter = PartnerBanterCatalog.IsPacket(msg.Dict);
            bool isAimSync = RemoteAimCodec.IsPacket(msg.Dict);
            bool isMetaFxOrAct = ScreenEffectCatalog.IsEffectPacket(msg.Dict) || CoopParticipantPolicy.IsActivityPacket(msg.Dict);
            bool isNonMelee = isCompanion || isVehCosmetics || isNpcAnim || isBanter || isAimSync || isMetaFxOrAct || ScriptedAnimCatalog.IsNonMeleePacket(msg.Dict);
            bool kick = !isNonMelee && msg.Clip.Contains("kick");

            API.QueueAction(() =>
            {
                if (!_running) return;
                if (isBanter)
                {
                    bool blocked = _buddyPlayingCutscene || _protectedForHostCutscene || Function.Call<bool>(Hash.IS_CUTSCENE_PLAYING);
                    _partnerBanter.HandleRelayPacket(
                        msg.Clip, _isHost, senderId, _currentHostPlayerId, blocked, GetRemotePlayerPed,
                        payload => API.SendCustomEvent(EVT_MELEE_SWING, API.LocalPlayerID, payload, 0));
                    return;
                }
                if (isCompanion)
                {
                    bool fromHost = !_isHost && (_currentHostPlayerId == 0 || senderId == _currentHostPlayerId);
                    _companions.HandleRelayPacket(msg.Dict, msg.Clip, fromHost);
                    return;
                }
                if (isVehCosmetics) { _vehCosmetics.HandleRelayPacket(msg.Dict, msg.Clip); return; }
                if (isAimSync) { _aimSync.HandleRelayPacket(senderId, msg.Dict, msg.Clip); return; }
                if (isNpcAnim) { if (!_isHost && (_currentHostPlayerId == 0 || senderId == _currentHostPlayerId)) _npcAnims.HandleRelayPacket(msg.Dict, msg.Clip); return; }
                if (PartnerMissionCatalog.IsPacket(msg.Dict))
                {
                    bool fromHost = !_isHost && (_currentHostPlayerId == 0 || senderId == _currentHostPlayerId);
                    if (_playTogether.ClassicEnabled) _missionDirector.HandleRelayPacket(msg.Dict, msg.Clip, fromHost);
                    return;
                }
                if (isMetaFxOrAct)
                {
                    bool fromHost = !_isHost && (_currentHostPlayerId == 0 || senderId == _currentHostPlayerId);
                    _fxAndParticipant.HandleRelayPacket(msg.Dict, msg.Clip, fromHost);
                    return;
                }
                _meleeSync.BeginRemote(senderId, msg);
                if (isNonMelee) return;

                Ped remotePed = GetRemotePlayerPed(senderId);
                if (remotePed == null || !remotePed.Exists() || remotePed.IsInVehicle()) return;

                Ped me = Game.Player.Character;
                if (me != null && me.Exists() && remotePed != me)
                {
                    bool protectedNow = _protectedForHostCutscene || _buddyPlayingCutscene || _smoothRegroupProtectApplied ||
                                        Function.Call<bool>(Hash.IS_CUTSCENE_PLAYING);
                    Vector3 toMe = me.Position - remotePed.Position;
                    float dist = toMe.Length();
                    float dot = dist > 0.001f ? Vector3.Dot(remotePed.ForwardVector, toMe / dist) : 1.0f;
                    if (DoorSyncPolicy.ShouldApplyRemoteMeleeHitToLocalPlayer(!me.IsDead, me.IsInVehicle(), protectedNow, dist, dot))
                    {
                        me.ApplyDamage(heavy ? 18 : 10);
                        if (heavy && kick)
                        {
                            Function.Call(Hash.SET_PED_TO_RAGDOLL, me.Handle, 600, 600, 0, false, false, false);
                        }
                    }
                }

                // On Host: apply realistic melee impact to nearby non-ally NPC right in front of Buddy's punch/kick!
                if (_isHost && me != null && me.Exists())
                {
                    Vector3 hitCenter = remotePed.Position + remotePed.ForwardVector * 1.2f;
                    Ped[] nearby = World.GetNearbyPeds(hitCenter, 1.55f);
                    for (int i = 0; i < nearby.Length; i++)
                    {
                        Ped target = nearby[i];
                        if (target == null || !target.Exists() || target.IsDead || target == remotePed || target == me) continue;
                        if (target.RelationshipGroup.Hash == _buddyGroup.Hash) continue;

                        // Don't hurt mission allies (Lamar, etc.)
                        int rel = Function.Call<int>(Hash.GET_RELATIONSHIP_BETWEEN_PEDS, target.Handle, me.Handle);
                        if (rel >= 0 && rel <= 2) continue;

                        target.ApplyDamage(heavy ? 35 : 22);
                        if (heavy)
                        {
                            Function.Call(Hash.SET_PED_TO_RAGDOLL, target.Handle, 900, 900, 0, false, false, false);
                        }
                        break;
                    }
                }
            });
        }
    }
}
