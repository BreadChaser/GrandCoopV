using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using GTA;
using GTA.Native;
using GTA.UI;
using GrandCoopV.Core;
using GrandCoopV.Protocol;
using RageCoop.Client;
using RageCoop.Client.Scripting;

namespace GrandCoopV.Client
{
    internal sealed class OutfitSyncController
    {
        private readonly Func<bool> _isRunning;
        private readonly Func<bool> _isHost;
        private readonly Func<bool> _isBuddyPlayingCutscene;
        private readonly Func<int, Ped> _getRemotePlayerPed;
        private readonly Func<int, bool> _isStoryProtagonistModel;
        private readonly Action<string, string, double> _sendDiag;

        public OutfitSyncController(
            Func<bool> isRunning,
            Func<bool> isHost,
            Func<bool> isBuddyPlayingCutscene,
            Func<int, Ped> getRemotePlayerPed,
            Func<int, bool> isStoryProtagonistModel,
            Action<string, string, double> sendDiag)
        {
            _isRunning = isRunning;
            _isHost = isHost;
            _isBuddyPlayingCutscene = isBuddyPlayingCutscene;
            _getRemotePlayerPed = getRemotePlayerPed;
            _isStoryProtagonistModel = isStoryProtagonistModel;
            _sendDiag = sendDiag;
        }

        public bool SyncHostOutfitToBuddy
        {
            get => _syncHostOutfitToBuddy;
            set => _syncHostOutfitToBuddy = value;
        }

        public void ResetBroadcastCache()
        {
            _lastLocalOutfitSig = "";
        }

        public void ClearHostCutsceneOutfitSigs()
        {
            _lastHostCutsceneOutfitSigs.Clear();
        }

        public void BroadcastCompanionOutfitIfChanged(Ped ped)
        {
            if (!_isHost() || !_isRunning() || ped == null || !ped.Exists()) return;
            try
            {
                int mh = ped.Model.Hash;
                if (mh == 0 || !_isStoryProtagonistModel(mh)) return;
                string slotKey = "COMP_" + mh.ToString("X", CultureInfo.InvariantCulture);
                CapturePedHandleOutfitStrings(ped.Handle, out string cStr, out string pStr);
                string sig = mh + "|" + cStr + "|" + pStr;
                if (!_lastHostCutsceneOutfitSigs.TryGetValue(slotKey, out string prev) || prev != sig)
                {
                    _lastHostCutsceneOutfitSigs[slotKey] = sig;
                    API.SendCustomEvent(CoopEvents.CoopCmd, "CS_OUTFIT", "", mh, cStr, pStr);
                }
            }
            catch (Exception ex) { CoopLog.WarnThrottled("OutfitSyncController.BroadcastCompanionOutfitIfChanged", ex); }
        }

        public bool TryApplyCachedHostOutfitToPed(Ped ped)
        {
            if (_isHost() || !_isRunning() || ped == null || !ped.Exists()) return false;
            try
            {
                if (!_hostOutfitsByModel.TryGetValue(ped.Model.Hash, out PedOutfit outfit) || outfit == null)
                    return false;
                ApplyComponentsToPed(ped, outfit.Draw, outfit.Tex, outfit.Pal);
                ApplyPropsToPed(ped, outfit.PropIdx, outfit.PropTex);
                return true;
            }
            catch (Exception ex)
            {
                CoopLog.WarnThrottled("OutfitSyncController.TryApplyCachedHostOutfitToPed", ex);
                return false;
            }
        }

        public void ResetHostOutfitCache()
        {
            _hasHostOutfit = false;
        }

        public void MaybeTickOutfitCheck(DateTime now)
        {
            if ((now - _lastOutfitCheck).TotalMilliseconds >= 1200)
            {
                _lastOutfitCheck = now;
                CheckAndSendLocalOutfit();
                ReapplyRemotePlayerProps();
            }
        }

        private static readonly int[] SyncedPropSlots = new int[] { 0, 1, 2, 6, 7 }; // Hat, Glasses, Ears, Watch, Bracelet

        private static readonly string[] CommonCutsceneVehicleSlots = new string[]
        {
            "Michaels_car", "Franklins_car", "Trevors_truck", "Jimmys_Car", "Amandas_car",
            "Franklin_stealcar", "Lamar_van", "Player_Vehicle", "Players_Car",
            "ninef^1", "tailgater", "buffalo2", "bodhi2", "sentinel2", "bjxl",
            "burrito", "speedo", "boxville", "benson", "dinghy", "marquis",
            "blazer", "bati", "bagger", "sanchez", "frogger", "cargobob", "buzzard", "titan", "velum"
        };

        private DateTime _lastOutfitCheck = DateTime.MinValue;
        private string _lastLocalOutfitSig = "";
        private bool _syncHostOutfitToBuddy = true;

        private static readonly string[] MichaelCutsceneSlots = new string[] { "Michael", "Player_Zero", "Michael_1", "Zero" };
        private static readonly string[] FranklinCutsceneSlots = new string[] { "Franklin", "Player_One", "Franklin_1", "One" };
        private static readonly string[] TrevorCutsceneSlots = new string[] { "Trevor", "Player_Two", "Trevor_1", "Two" };

        private int _hostModelHash = 0;
        private int[] _hostDraw = new int[12];
        private int[] _hostTex = new int[12];
        private int[] _hostPal = new int[12];
        private int[] _hostPropIdx = new int[] { -1, -1, -1, -1, -1 };
        private int[] _hostPropTex = new int[5];
        private bool _hasHostOutfit = false;

        // Per-protagonist outfit cache (so Michael, Franklin, AND Trevor all wear their exact Host clothes in cutscenes!)
        private readonly Dictionary<int, PedOutfit> _hostOutfitsByModel = new Dictionary<int, PedOutfit>();
        private readonly Dictionary<int, PedOutfit> _hostUniformsByModel = new Dictionary<int, PedOutfit>();
        private readonly Dictionary<string, PedOutfit> _cutsceneSlotOutfits = new Dictionary<string, PedOutfit>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, string> _lastHostCutsceneOutfitSigs = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<int, string> _lastHostNearbyProtagSigs = new Dictionary<int, string>();
        private DateTime _lastHostCutsceneOutfitScan = DateTime.MinValue;
        private DateTime _lastBuddyLiveCutsceneOutfitApply = DateTime.MinValue;
        private readonly List<int> _cutsceneStandInPedHandles = new List<int>();

        private readonly Dictionary<int, PedOutfit> _remoteOutfits = new Dictionary<int, PedOutfit>();

        private static bool IsFreemodePedModel(int modelHash)
        {
            return modelHash == unchecked((int)PedHash.FreemodeMale01) ||
                   modelHash == unchecked((int)PedHash.FreemodeFemale01);
        }

        private static bool IsLocalFreemodeCharacterActive(Ped localPed)
        {
            if (CoopSessionBus.IsLocalFreemodeActive)
                return true;

            if (localPed != null && localPed.Exists() && IsFreemodePedModel(localPed.Model.Hash))
                return true;

            return false;
        }

        private static bool IsPlayerUsingFreemodeProfile(int playerId, Ped ped)
        {
            if (ped != null && ped.Exists() && IsFreemodePedModel(ped.Model.Hash))
                return true;

            Func<int, bool> fn = CoopSessionBus.HasFreemodeProfile;
            if (fn != null && fn(playerId))
                return true;

            return false;
        }

        private static void CapturePedHandleOutfitStrings(int pedHandle, out string compStr, out string propStr)
        {
            StringBuilder compSb = new StringBuilder();
            for (int c = 0; c < PedOutfit.ComponentCount; c++)
            {
                int d = Function.Call<int>(Hash.GET_PED_DRAWABLE_VARIATION, pedHandle, c);
                int t = Function.Call<int>(Hash.GET_PED_TEXTURE_VARIATION, pedHandle, c);
                int p = Function.Call<int>(Hash.GET_PED_PALETTE_VARIATION, pedHandle, c);
                if (c > 0) compSb.Append(';');
                compSb.Append(d).Append(',').Append(t).Append(',').Append(p);
            }

            StringBuilder propSb = new StringBuilder();
            for (int i = 0; i < SyncedPropSlots.Length; i++)
            {
                int slot = SyncedPropSlots[i];
                int idx = Function.Call<int>(Hash.GET_PED_PROP_INDEX, pedHandle, slot);
                int tex = idx >= 0 ? Function.Call<int>(Hash.GET_PED_PROP_TEXTURE_INDEX, pedHandle, slot) : 0;
                if (i > 0) propSb.Append(';');
                propSb.Append(idx).Append(',').Append(tex);
            }

            compStr = compSb.ToString();
            propStr = propSb.ToString();
        }

        private static string[] GetCutsceneSlotAliasesForModel(int modelHash)
        {
            if (modelHash == unchecked((int)PedHash.Michael)) return MichaelCutsceneSlots;
            if (modelHash == unchecked((int)PedHash.Franklin)) return FranklinCutsceneSlots;
            if (modelHash == unchecked((int)PedHash.Trevor)) return TrevorCutsceneSlots;
            return null;
        }

        public void CheckAndSendLocalOutfit()
        {
            Ped me = Game.Player.Character;
            if (me == null || !me.Exists()) return;

            // Yield immediately whenever local player uses a custom Online Freemode character (CharacterCreator owns it!)
            if (IsLocalFreemodeCharacterActive(me))
            {
                _lastLocalOutfitSig = "";
                return;
            }

            int modelHash = me.Model.Hash;
            string compStr, propStr;
            CapturePedHandleOutfitStrings(me.Handle, out compStr, out propStr);
            string sig = modelHash + "|" + compStr + "|" + propStr;

            if (sig != _lastLocalOutfitSig)
            {
                _lastLocalOutfitSig = sig;
                API.SendCustomEvent(CoopEvents.OutfitSync, new OutfitSyncMessage(API.LocalPlayerID, modelHash, compStr, propStr, _isHost()).Encode());
            }

            // On Host: also track any other nearby Story Protagonist NPCs (Michael/Franklin/Trevor)
            // so multi-protagonist cutscenes ALWAYS dress ALL protagonists in Host's exact outfits!
            if (_isHost())
            {
                try
                {
                    Ped[] near = World.GetNearbyPeds(me, 80f);
                    for (int i = 0; i < near.Length; i++)
                    {
                        Ped p = near[i];
                        if (p == null || !p.Exists() || p == me) continue;
                        int mh = p.Model.Hash;
                        if (mh == modelHash || !_isStoryProtagonistModel(mh)) continue;

                        string cStr, pStr;
                        CapturePedHandleOutfitStrings(p.Handle, out cStr, out pStr);
                        string pSig = mh + "|" + cStr + "|" + pStr;
                        string prev;
                        if (!_lastHostNearbyProtagSigs.TryGetValue(mh, out prev) || prev != pSig)
                        {
                            _lastHostNearbyProtagSigs[mh] = pSig;
                            string[] aliases = GetCutsceneSlotAliasesForModel(mh);
                            string primarySlot = aliases != null && aliases.Length > 0 ? aliases[0] : "";
                            API.SendCustomEvent(CoopEvents.CoopCmd, "CS_OUTFIT", primarySlot, mh, cStr, pStr);
                        }
                    }
                }
                catch (Exception coopEx) { CoopLog.WarnThrottled("OutfitSyncController.CheckAndSendLocalOutfit", coopEx); }
            }
        }

        // On Host: capture the EXACT live outfits of every protagonist actor inside the active cutscene
        // (including mission-scripted outfits applied the frame the cutscene starts!) and stream to Partners.
        public void SyncHostLiveCutsceneOutfits(bool force)
        {
            if (!_isHost() || !_isRunning()) return;
            DateTime now = DateTime.UtcNow;
            if (!force && (now - _lastHostCutsceneOutfitScan).TotalMilliseconds < 350.0) return;
            _lastHostCutsceneOutfitScan = now;

            if (force)
            {
                _lastHostCutsceneOutfitSigs.Clear();
                _lastLocalOutfitSig = "";
                CheckAndSendLocalOutfit();
            }

            int[] protagModels = new int[]
            {
                unchecked((int)PedHash.Michael),
                unchecked((int)PedHash.Franklin),
                unchecked((int)PedHash.Trevor)
            };

            for (int m = 0; m < protagModels.Length; m++)
            {
                int mh = protagModels[m];
                string[] aliases = GetCutsceneSlotAliasesForModel(mh);
                if (aliases == null) continue;

                for (int a = 0; a < aliases.Length; a++)
                {
                    string slot = aliases[a];
                    int ent = 0;
                    try
                    {
                        ent = Function.Call<int>(Hash.GET_ENTITY_INDEX_OF_CUTSCENE_ENTITY, slot, mh);
                        if (ent == 0)
                        {
                            ent = Function.Call<int>(Hash.GET_ENTITY_INDEX_OF_CUTSCENE_ENTITY, slot, 0);
                        }
                    }
                    catch (Exception ex) { CoopLog.WarnThrottled("OutfitSyncController.GetCutsceneEntity", ex); ent = 0; }

                    if (ent == 0 || !Function.Call<bool>(Hash.DOES_ENTITY_EXIST, ent) || !Function.Call<bool>(Hash.IS_ENTITY_A_PED, ent))
                        continue;

                    int actualModel = Function.Call<int>(Hash.GET_ENTITY_MODEL, ent);
                    if (actualModel == 0) actualModel = mh;

                    string cStr, pStr;
                    CapturePedHandleOutfitStrings(ent, out cStr, out pStr);
                    string sig = actualModel + "|" + cStr + "|" + pStr;
                    string prev;
                    if (force || !_lastHostCutsceneOutfitSigs.TryGetValue(slot, out prev) || prev != sig)
                    {
                        _lastHostCutsceneOutfitSigs[slot] = sig;
                        API.SendCustomEvent(CoopEvents.CoopCmd, "CS_OUTFIT", slot, actualModel, cStr, pStr);
                    }
                    break;
                }
            }

            // Universal cutscene actor outfit scan: stream outfits of nearby visible cutscene peds whose model is
            // unique in the scene, plus shared body uniforms (components 3..11) when 2+ visible crew peds of the
            // same model wear the exact same uniform (e.g. hc_gunman in Gruppe Sechs outfits).
            try
            {
                Ped me = Game.Player.Character;
                if (me != null && me.Exists())
                {
                    Ped[] near = World.GetNearbyPeds(me.Position, 35f);
                    if (near != null && near.Length > 0)
                    {
                        var candidatePeds = new List<Ped>(near.Length);
                        var candidateModels = new List<int>(near.Length);
                        var groupedByModel = new Dictionary<int, List<Ped>>();
                        for (int i = 0; i < near.Length; i++)
                        {
                            Ped np = near[i];
                            if (np == null || !np.Exists() || !np.IsVisible || np.Handle == me.Handle || np.IsPlayer) continue;
                            int mh = np.Model.Hash;
                            if (mh == 0) continue;
                            candidatePeds.Add(np);
                            candidateModels.Add(mh);
                            if (!groupedByModel.TryGetValue(mh, out List<Ped> grp))
                            {
                                grp = new List<Ped>(2);
                                groupedByModel[mh] = grp;
                            }
                            grp.Add(np);
                        }

                        HashSet<int> uniqueModels = PedOutfit.FindUniqueModelHashes(candidateModels);
                        int sentCount = 0;
                        for (int i = 0; i < candidatePeds.Count && sentCount < 12; i++)
                        {
                            int mh = candidateModels[i];
                            if (!uniqueModels.Contains(mh)) continue;
                            Ped np = candidatePeds[i];
                            string slotKey = "MODEL_" + mh.ToString("X", CultureInfo.InvariantCulture);
                            CapturePedHandleOutfitStrings(np.Handle, out string cStr, out string pStr);
                            string sig = mh + "|" + cStr + "|" + pStr;
                            if (force || !_lastHostCutsceneOutfitSigs.TryGetValue(slotKey, out string prev) || prev != sig)
                            {
                                _lastHostCutsceneOutfitSigs[slotKey] = sig;
                                API.SendCustomEvent(CoopEvents.CoopCmd, "CS_OUTFIT", "", mh, cStr, pStr);
                            }
                            sentCount++;
                        }

                        foreach (KeyValuePair<int, List<Ped>> kv in groupedByModel)
                        {
                            if (sentCount >= 12) break;
                            if (uniqueModels.Contains(kv.Key) || kv.Value.Count < 2) continue;
                            CapturePedHandleOutfitStrings(kv.Value[0].Handle, out string firstCStr, out string firstPStr);
                            if (!PedOutfit.TryParse(kv.Key, firstCStr, firstPStr, out PedOutfit firstOutfit)) continue;
                            bool allSameUniform = true;
                            for (int j = 1; j < kv.Value.Count; j++)
                            {
                                CapturePedHandleOutfitStrings(kv.Value[j].Handle, out string otherCStr, out string otherPStr);
                                if (!PedOutfit.TryParse(kv.Key, otherCStr, otherPStr, out PedOutfit otherOutfit) ||
                                    !PedOutfit.HasSameBodyUniform(firstOutfit, otherOutfit))
                                {
                                    allSameUniform = false;
                                    break;
                                }
                            }
                            if (!allSameUniform) continue;

                            string uniformSlot = "UNIFORM_" + kv.Key.ToString("X", CultureInfo.InvariantCulture);
                            string sig = kv.Key + "|" + firstCStr + "|" + firstPStr;
                            if (force || !_lastHostCutsceneOutfitSigs.TryGetValue(uniformSlot, out string prev) || prev != sig)
                            {
                                _lastHostCutsceneOutfitSigs[uniformSlot] = sig;
                                API.SendCustomEvent(CoopEvents.CoopCmd, "CS_OUTFIT", uniformSlot, kv.Key, firstCStr, firstPStr);
                            }
                            sentCount++;
                        }
                    }
                }
            }
            catch (Exception ex) { CoopLog.WarnThrottled("OutfitSyncController.SyncHostLiveCutsceneOutfits.Nearby", ex); }
        }

        public void HandleCutsceneOutfitReceived(string slotName, int modelHash, string compStr, string propStr)
        {
            if (_isHost() || !_isRunning()) return;
            if (IsFreemodePedModel(modelHash)) return;

            if (!PedOutfit.TryParse(modelHash, compStr, propStr, out PedOutfit outfit)) return;
            if (!string.IsNullOrEmpty(slotName) && slotName.StartsWith("UNIFORM_", StringComparison.Ordinal))
            {
                if (modelHash != 0) _hostUniformsByModel[modelHash] = outfit;
            }
            else
            {
                if (modelHash != 0)
                {
                    _hostOutfitsByModel[modelHash] = outfit;
                }
                if (!string.IsNullOrEmpty(slotName))
                {
                    _cutsceneSlotOutfits[slotName] = outfit;
                }
            }

            // If a cutscene is currently playing on Partner, apply directly onto the live cutscene actor right away!
            if (_isBuddyPlayingCutscene() || Function.Call<bool>(Hash.IS_CUTSCENE_PLAYING))
            {
                _lastBuddyLiveCutsceneOutfitApply = DateTime.MinValue;
                ApplyLiveCutsceneActorOutfits();
            }
        }

        public void OnOutfitSyncReceived(CustomEventReceivedArgs e)
        {
            if (!_isRunning() || !OutfitSyncMessage.TryDecode(e?.Args, out OutfitSyncMessage msg)) return;
            int senderId = msg.SenderId;
            int modelHash = msg.ModelHash;
            bool fromHost = msg.FromHost;
            if (!PedOutfit.TryParse(modelHash, msg.CompStr, msg.PropStr, out PedOutfit outfit)) return;

            API.QueueAction(() =>
            {
                if (!_isRunning()) return;

                // Character Studio owns Freemode appearance.
                Ped remotePed = _getRemotePlayerPed(senderId);
                if (IsFreemodePedModel(modelHash) || IsPlayerUsingFreemodeProfile(senderId, remotePed))
                {
                    _remoteOutfits.Remove(senderId);
                }
                else
                {
                    _remoteOutfits[senderId] = outfit;
                    ApplyMatchingRemoteOutfit(remotePed, outfit);
                }

                // Cache Host's full outfit for Buddy cutscenes & optional Buddy outfit mirroring
                // (never cache or mirror Freemode outfits through OutfitSync!)
                if (fromHost && !_isHost() && !IsFreemodePedModel(modelHash) && !IsPlayerUsingFreemodeProfile(senderId, remotePed))
                {
                    _hostModelHash = modelHash;
                    _hostDraw = outfit.Draw;
                    _hostTex = outfit.Tex;
                    _hostPal = outfit.Pal;
                    _hostPropIdx = outfit.PropIdx;
                    _hostPropTex = outfit.PropTex;
                    _hasHostOutfit = true;
                    _hostOutfitsByModel[modelHash] = outfit;

                    // If Buddy currently shares the same Story protagonist as Host (never override Online Freemode!), mirror Host's outfit automatically!
                    if (_syncHostOutfitToBuddy)
                    {
                        Ped me = Game.Player.Character;
                        if (me != null && me.Exists() && !IsLocalFreemodeCharacterActive(me) && me.Model.Hash == _hostModelHash)
                        {
                            ApplyComponentsToPed(me, _hostDraw, _hostTex, _hostPal);
                            ApplyPropsToPed(me, _hostPropIdx, _hostPropTex);
                        }
                    }

                    if (_isBuddyPlayingCutscene() || Function.Call<bool>(Hash.IS_CUTSCENE_PLAYING))
                    {
                        _lastBuddyLiveCutsceneOutfitApply = DateTime.MinValue;
                        ApplyLiveCutsceneActorOutfits();
                    }
                }
            });
        }

        public void ReapplyRemotePlayerProps()
        {
            foreach (KeyValuePair<int, PedOutfit> entry in _remoteOutfits)
            {
                Ped ped = _getRemotePlayerPed(entry.Key);
                if (!IsPlayerUsingFreemodeProfile(entry.Key, ped))
                    ApplyMatchingRemoteOutfit(ped, entry.Value);
            }
        }

        private static void ApplyMatchingRemoteOutfit(Ped ped, PedOutfit outfit)
        {
            if (ped == null || !ped.Exists() || ped.Model.Hash != outfit.ModelHash) return;
            ApplyComponentsToPed(ped, outfit.Draw, outfit.Tex, outfit.Pal);
            ApplyPropsToPed(ped, outfit.PropIdx, outfit.PropTex);
        }

        private static void ApplyComponentsToPedHandle(int pedHandle, int[] draw, int[] tex, int[] pal, int startComponent = 0)
        {
            if (pedHandle == 0 || !Function.Call<bool>(Hash.DOES_ENTITY_EXIST, pedHandle)) return;
            for (int c = startComponent; c < PedOutfit.ComponentCount; c++)
            {
                int curD = Function.Call<int>(Hash.GET_PED_DRAWABLE_VARIATION, pedHandle, c);
                int curT = Function.Call<int>(Hash.GET_PED_TEXTURE_VARIATION, pedHandle, c);
                int curP = Function.Call<int>(Hash.GET_PED_PALETTE_VARIATION, pedHandle, c);
                if (PedOutfit.ComponentChanged(curD, curT, curP, draw[c], tex[c], pal[c]))
                {
                    if (Function.Call<bool>(Hash.IS_PED_COMPONENT_VARIATION_VALID, pedHandle, c, draw[c], tex[c]))
                    {
                        Function.Call(Hash.SET_PED_COMPONENT_VARIATION, pedHandle, c, draw[c], tex[c], pal[c]);
                    }
                }
            }
        }

        private static void ApplyPropsToPedHandle(int pedHandle, int[] pIdx, int[] pTex)
        {
            if (pedHandle == 0 || !Function.Call<bool>(Hash.DOES_ENTITY_EXIST, pedHandle)) return;
            for (int i = 0; i < SyncedPropSlots.Length && i < pIdx.Length; i++)
            {
                int slot = SyncedPropSlots[i];
                int cur = Function.Call<int>(Hash.GET_PED_PROP_INDEX, pedHandle, slot);
                int curTex = cur >= 0 ? Function.Call<int>(Hash.GET_PED_PROP_TEXTURE_INDEX, pedHandle, slot) : -1;
                bool wearingHelmet = slot == 0 && Function.Call<bool>(Hash.IS_PED_WEARING_HELMET, pedHandle);
                if (pIdx[i] < 0)
                {
                    if (SavedOutfitSlotStore.ShouldClearHelmetBeforePropChange(slot, -1, 0, cur, curTex, wearingHelmet))
                    {
                        Function.Call(Hash.REMOVE_PED_HELMET, pedHandle, true);
                        Function.Call(Hash.CLEAR_PED_PROP, pedHandle, slot);
                    }
                    else if (cur >= 0)
                    {
                        Function.Call(Hash.CLEAR_PED_PROP, pedHandle, slot);
                    }
                }
                else if (cur != pIdx[i] || curTex != pTex[i])
                {
                    if (SavedOutfitSlotStore.ShouldClearHelmetBeforePropChange(slot, pIdx[i], pTex[i], cur, curTex, wearingHelmet))
                    {
                        Function.Call(Hash.REMOVE_PED_HELMET, pedHandle, true);
                        Function.Call(Hash.CLEAR_PED_PROP, pedHandle, slot);
                    }
                    Function.Call(Hash.SET_PED_PROP_INDEX, pedHandle, slot, pIdx[i], pTex[i], true);
                }
            }
        }

        private static void ApplyComponentsToPed(Ped ped, int[] draw, int[] tex, int[] pal)
        {
            if (ped == null || !ped.Exists()) return;
            ApplyComponentsToPedHandle(ped.Handle, draw, tex, pal);
        }

        private static void ApplyPropsToPed(Ped ped, int[] pIdx, int[] pTex)
        {
            if (ped == null || !ped.Exists()) return;
            ApplyPropsToPedHandle(ped.Handle, pIdx, pTex);
        }

        private static void ApplyPreStartCutsceneOutfitToSlot(string slotName, PedOutfit outfit)
        {
            if (string.IsNullOrEmpty(slotName) || outfit == null) return;
            Function.Call(Hash.SET_CUTSCENE_ENTITY_STREAMING_FLAGS, slotName, 0, 1);
            for (int c = 0; c < PedOutfit.ComponentCount; c++)
            {
                Function.Call(Hash.SET_CUTSCENE_PED_COMPONENT_VARIATION, slotName, c, outfit.Draw[c], outfit.Tex[c], outfit.ModelHash);
            }
            for (int i = 0; i < SyncedPropSlots.Length; i++)
            {
                if (outfit.PropIdx[i] >= 0)
                {
                    Function.Call(Hash.SET_CUTSCENE_PED_PROP_VARIATION, slotName, SyncedPropSlots[i], outfit.PropIdx[i], outfit.PropTex[i], outfit.ModelHash);
                }
            }
        }

        public void ApplyHostOutfitToCutsceneProtagonist()
        {
            // Apply cached outfits for ALL 3 protagonists across all common Rockstar cutscene slot names
            foreach (KeyValuePair<int, PedOutfit> kv in _hostOutfitsByModel)
            {
                string[] aliases = GetCutsceneSlotAliasesForModel(kv.Key);
                if (aliases == null) continue;
                for (int a = 0; a < aliases.Length; a++)
                {
                    ApplyPreStartCutsceneOutfitToSlot(aliases[a], kv.Value);
                }
            }

            foreach (KeyValuePair<string, PedOutfit> kv in _cutsceneSlotOutfits)
            {
                ApplyPreStartCutsceneOutfitToSlot(kv.Key, kv.Value);
            }
        }

        // While cutscene is actively playing on Partner, directly enforce Host's exact clothes & props
        // onto every live protagonist actor (including clearing unwanted default hats/glasses!).
        public void ApplyLiveCutsceneActorOutfits()
        {
            if (_isHost() || !_isRunning()) return;
            DateTime now = DateTime.UtcNow;
            if ((now - _lastBuddyLiveCutsceneOutfitApply).TotalMilliseconds < 150.0) return;
            _lastBuddyLiveCutsceneOutfitApply = now;

            HashSet<int> appliedHandles = new HashSet<int>();

            foreach (KeyValuePair<string, PedOutfit> kv in _cutsceneSlotOutfits)
            {
                PedOutfit o = kv.Value;
                if (o == null) continue;
                int ent = Function.Call<int>(Hash.GET_ENTITY_INDEX_OF_CUTSCENE_ENTITY, kv.Key, o.ModelHash);
                if (ent == 0) ent = Function.Call<int>(Hash.GET_ENTITY_INDEX_OF_CUTSCENE_ENTITY, kv.Key, 0);
                if (ent != 0 && !appliedHandles.Contains(ent) &&
                    Function.Call<bool>(Hash.DOES_ENTITY_EXIST, ent) &&
                    Function.Call<bool>(Hash.IS_ENTITY_A_PED, ent) &&
                    Function.Call<int>(Hash.GET_ENTITY_MODEL, ent) == o.ModelHash)
                {
                    appliedHandles.Add(ent);
                    ApplyComponentsToPedHandle(ent, o.Draw, o.Tex, o.Pal);
                    ApplyPropsToPedHandle(ent, o.PropIdx, o.PropTex);
                    _sendDiag("CS_CLOTHES", "slot=" + kv.Key + " m=0x" + o.ModelHash.ToString("X"), 5.0);
                }
            }

            foreach (KeyValuePair<int, PedOutfit> kv in _hostOutfitsByModel)
            {
                PedOutfit o = kv.Value;
                string[] aliases = GetCutsceneSlotAliasesForModel(kv.Key);
                if (o == null || aliases == null) continue;
                for (int a = 0; a < aliases.Length; a++)
                {
                    int ent = Function.Call<int>(Hash.GET_ENTITY_INDEX_OF_CUTSCENE_ENTITY, aliases[a], kv.Key);
                    if (ent == 0) ent = Function.Call<int>(Hash.GET_ENTITY_INDEX_OF_CUTSCENE_ENTITY, aliases[a], 0);
                    if (ent != 0 && !appliedHandles.Contains(ent) &&
                        Function.Call<bool>(Hash.DOES_ENTITY_EXIST, ent) &&
                        Function.Call<bool>(Hash.IS_ENTITY_A_PED, ent) &&
                        Function.Call<int>(Hash.GET_ENTITY_MODEL, ent) == o.ModelHash)
                    {
                        appliedHandles.Add(ent);
                        ApplyComponentsToPedHandle(ent, o.Draw, o.Tex, o.Pal);
                        ApplyPropsToPedHandle(ent, o.PropIdx, o.PropTex);
                        break;
                    }
                }
            }

            // Apply synced outfits by exact model hash onto nearby visible cutscene actors whose model is unique,
            // and apply shared body uniforms (components 3..11, preserving individual faces/hair 0..2) onto
            // multi-instance crew models whose Host uniforms all matched.
            try
            {
                Ped me = Game.Player.Character;
                bool inCutscene = _isBuddyPlayingCutscene() || Function.Call<bool>(Hash.IS_CUTSCENE_PLAYING);
                if (inCutscene && me != null && me.Exists() && (_hostOutfitsByModel.Count > 0 || _hostUniformsByModel.Count > 0))
                {
                    Ped[] near = World.GetNearbyPeds(me.Position, 35f);
                    if (near != null && near.Length > 0)
                    {
                        var candidatePeds = new List<Ped>(near.Length);
                        var candidateModels = new List<int>(near.Length);
                        for (int i = 0; i < near.Length; i++)
                        {
                            Ped np = near[i];
                            if (np == null || !np.Exists() || !np.IsVisible || np.Handle == me.Handle || np.IsPlayer) continue;
                            int mh = np.Model.Hash;
                            if (mh == 0) continue;
                            candidatePeds.Add(np);
                            candidateModels.Add(mh);
                        }

                        HashSet<int> uniqueModels = PedOutfit.FindUniqueModelHashes(candidateModels);
                        for (int i = 0; i < candidatePeds.Count; i++)
                        {
                            Ped np = candidatePeds[i];
                            int mh = candidateModels[i];
                            if (appliedHandles.Contains(np.Handle)) continue;
                            if (uniqueModels.Contains(mh))
                            {
                                if (_hostOutfitsByModel.TryGetValue(mh, out PedOutfit o) && o != null && o.ModelHash == mh)
                                {
                                    appliedHandles.Add(np.Handle);
                                    ApplyComponentsToPedHandle(np.Handle, o.Draw, o.Tex, o.Pal);
                                    ApplyPropsToPedHandle(np.Handle, o.PropIdx, o.PropTex);
                                }
                            }
                            else if (_hostUniformsByModel.TryGetValue(mh, out PedOutfit u) && u != null && u.ModelHash == mh)
                            {
                                appliedHandles.Add(np.Handle);
                                ApplyComponentsToPedHandle(np.Handle, u.Draw, u.Tex, u.Pal, 3);
                                ApplyPropsToPedHandle(np.Handle, u.PropIdx, u.PropTex);
                            }
                        }
                    }
                }
            }
            catch (Exception ex) { CoopLog.WarnThrottled("OutfitSyncController.ApplyLiveCutsceneActorOutfits.Nearby", ex); }
        }

        public void PreloadCutsceneStandInModels()
        {
            foreach (KeyValuePair<int, PedOutfit> kv in _hostOutfitsByModel)
            {
                if (_isStoryProtagonistModel(kv.Key))
                {
                    Function.Call(Hash.REQUEST_MODEL, kv.Key);
                }
            }
        }

        public void CleanupCutsceneStandInPeds()
        {
            for (int i = 0; i < _cutsceneStandInPedHandles.Count; i++)
            {
                try
                {
                    int h = _cutsceneStandInPedHandles[i];
                    if (h != 0 && Function.Call<bool>(Hash.DOES_ENTITY_EXIST, h))
                    {
                        Entity ent = Entity.FromHandle(h);
                        Function.Call(Hash.SET_ENTITY_AS_MISSION_ENTITY, h, true, true);
                        if (ent != null && ent.Exists()) ent.Delete();
                    }
                }
                catch (Exception coopEx) { CoopLog.WarnThrottled("OutfitSyncController.CleanupCutsceneStandInPeds", coopEx); }
            }
            _cutsceneStandInPedHandles.Clear();
        }

        // Rockstar-native protagonist registration for Buddy cutscenes:
        // Spawns a real temporary Michael/Franklin/Trevor Ped dressed in Host's EXACT clothes & props,
        // and registers THAT real ped with usage=0 (CU_ANIMATE_EXISTING_SCRIPT_ENTITY) — identical to
        // how Rockstar's own SP mission scripts pass PLAYER_PED_ID() into cutscenes!
        public void RegisterProtagonistsWithHostOutfitsForCutscene()
        {
            CleanupCutsceneStandInPeds();

            int[] models = new int[]
            {
                unchecked((int)PedHash.Michael),
                unchecked((int)PedHash.Franklin),
                unchecked((int)PedHash.Trevor)
            };
            string[] names = new string[] { "Michael", "Franklin", "Trevor" };

            Ped me = Game.Player.Character;
            GTA.Math.Vector3 spawnBase = (me != null && me.Exists()) ? me.Position : GTA.Math.Vector3.Zero;

            for (int i = 0; i < models.Length; i++)
            {
                int mh = models[i];
                string primaryName = names[i];
                PedOutfit outfit = null;
                _cutsceneSlotOutfits.TryGetValue(primaryName, out outfit);
                if (outfit == null) _hostOutfitsByModel.TryGetValue(mh, out outfit);

                bool registeredReal = false;
                if (outfit != null)
                {
                    try
                    {
                        if (!Function.Call<bool>(Hash.HAS_MODEL_LOADED, mh))
                        {
                            Function.Call(Hash.REQUEST_MODEL, mh);
                        }
                        if (Function.Call<bool>(Hash.HAS_MODEL_LOADED, mh))
                        {
                            GTA.Math.Vector3 sp = spawnBase + new GTA.Math.Vector3(i * 1.5f, 0f, -45f);
                            int handle = Function.Call<int>(Hash.CREATE_PED, 26, mh, sp.X, sp.Y, sp.Z, 0f, false, true);
                            if (handle != 0 && Function.Call<bool>(Hash.DOES_ENTITY_EXIST, handle))
                            {
                                Function.Call(Hash.SET_ENTITY_AS_MISSION_ENTITY, handle, true, true);
                                Function.Call(Hash.SET_ENTITY_COLLISION, handle, false, false);
                                Function.Call(Hash.FREEZE_ENTITY_POSITION, handle, true);
                                Function.Call(Hash.SET_ENTITY_COORDS_NO_OFFSET, handle, sp.X, sp.Y, sp.Z, false, false, false);
                                Function.Call(Hash.SET_BLOCKING_OF_NON_TEMPORARY_EVENTS, handle, true);
                                Function.Call(Hash.SET_ENTITY_INVINCIBLE, handle, true);
                                ApplyComponentsToPedHandle(handle, outfit.Draw, outfit.Tex, outfit.Pal);
                                ApplyPropsToPedHandle(handle, outfit.PropIdx, outfit.PropTex);

                                // Register real dressed ped across primary + alias cutscene slot names!
                                Function.Call(Hash.REGISTER_ENTITY_FOR_CUTSCENE, handle, primaryName, 0, 0, 0);
                                Function.Call(Hash.SET_CUTSCENE_PED_COMPONENT_VARIATION_FROM_PED, primaryName, handle, 0);
                                string[] aliases = GetCutsceneSlotAliasesForModel(mh);
                                if (aliases != null)
                                {
                                    for (int a = 1; a < aliases.Length; a++)
                                    {
                                        Function.Call(Hash.REGISTER_ENTITY_FOR_CUTSCENE, handle, aliases[a], 0, 0, 0);
                                        Function.Call(Hash.SET_CUTSCENE_PED_COMPONENT_VARIATION_FROM_PED, aliases[a], handle, 0);
                                    }
                                }

                                _cutsceneStandInPedHandles.Add(handle);
                                registeredReal = true;
                                _sendDiag("CS_STANDIN", string.Format(CultureInfo.InvariantCulture,
                                    "name={0} c3={1}/{2} c4={3}/{4} c11={5}/{6}",
                                    primaryName, outfit.Draw[3], outfit.Tex[3], outfit.Draw[4], outfit.Tex[4], outfit.Draw[11], outfit.Tex[11]), 2.0);
                            }
                        }
                    }
                    catch (Exception coopEx) { CoopLog.WarnThrottled("OutfitSyncController.RegisterProtagonistsWithHostOutfitsForCutscene", coopEx); }
                }

                if (!registeredReal)
                {
                    Function.Call(Hash.REGISTER_ENTITY_FOR_CUTSCENE, 0, primaryName, 2, mh, 0);
                }
            }
        }

        public void RegisterCutsceneVehiclesAndKeepVisible()
        {
            // Register common story cutscene vehicle slots with usage=2 (create & animate default cutscene vehicle).
            // Synced world vehicles stay hidden during cutscenes (via HideSyncedEntitiesDuringCutscene) so
            // Partners NEVER see doubled cars inside cutscenes!
            for (int i = 0; i < CommonCutsceneVehicleSlots.Length; i++)
            {
                Function.Call(Hash.REGISTER_ENTITY_FOR_CUTSCENE, 0, CommonCutsceneVehicleSlots[i], 2, 0, 0);
            }
        }

        public void CopyHostCharacterAndOutfitNow()
        {
            if (_isHost())
            {
                _lastLocalOutfitSig = "";
                CheckAndSendLocalOutfit();
                Notification.PostTicker("~g~Co-op:~w~ Broadcasted your current outfit to buddy!", false);
                return;
            }
            if (!_hasHostOutfit || _hostModelHash == 0)
            {
                Notification.PostTicker("~y~Co-op:~w~ Waiting for Host outfit data...", false);
                return;
            }

            Ped me = Game.Player.Character;
            if (me == null || !me.Exists()) return;

            if (me.Model.Hash != _hostModelHash)
            {
                Model m = new Model(_hostModelHash);
                if (m.Request(2000))
                {
                    Game.Player.ChangeModel(m);
                    m.MarkAsNoLongerNeeded();
                    me = Game.Player.Character;
                }
            }
            if (me != null && me.Exists())
            {
                ApplyComponentsToPed(me, _hostDraw, _hostTex, _hostPal);
                ApplyPropsToPed(me, _hostPropIdx, _hostPropTex);
                Notification.PostTicker("~g~Co-op:~w~ Matched Host's character & outfit!", false);
            }
        }

        private void ToggleOutfitSync()
        {
            _syncHostOutfitToBuddy = !_syncHostOutfitToBuddy;
            Notification.PostTicker("~y~Co-op:~w~ Auto-Match Host Outfit = " + (_syncHostOutfitToBuddy ? "~g~ON" : "~r~OFF"), false);
        }
    }
}
