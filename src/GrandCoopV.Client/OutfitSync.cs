using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using GTA;
using GTA.Native;
using GTA.UI;
using RageCoop.Client;
using RageCoop.Client.Scripting;

namespace StoryCoopSync
{
    public partial class StoryCoopSyncClient
    {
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

        // Cached Host outfit for Buddy cutscene actor clothes + optional gameplay outfit sync
        private int _hostModelHash = 0;
        private int[] _hostDraw = new int[12];
        private int[] _hostTex = new int[12];
        private int[] _hostPal = new int[12];
        private int[] _hostPropIdx = new int[] { -1, -1, -1, -1, -1 };
        private int[] _hostPropTex = new int[5];
        private bool _hasHostOutfit = false;

        // Cached remote player props (applied to remote player's SyncedPed so hats/glasses/helmets show!)
        private readonly Dictionary<int, int[]> _remotePropIdx = new Dictionary<int, int[]>();
        private readonly Dictionary<int, int[]> _remotePropTex = new Dictionary<int, int[]>();

        private static bool IsFreemodePedModel(int modelHash)
        {
            return modelHash == unchecked((int)PedHash.FreemodeMale01) ||
                   modelHash == unchecked((int)PedHash.FreemodeFemale01);
        }

        private static bool IsLocalFreemodeCharacterActive(Ped localPed)
        {
            if (StoryCoopCharacterStudio.IsLocalFreemodeActive)
                return true;

            try
            {
                object flag = AppDomain.CurrentDomain.GetData("StoryCoopCharStudio_IsFreemodeActive");
                if (flag is bool && (bool)flag)
                    return true;
            }
            catch { }

            if (localPed != null && localPed.Exists() && IsFreemodePedModel(localPed.Model.Hash))
                return true;

            return false;
        }

        private static bool IsPlayerUsingFreemodeProfile(int playerId, Ped ped)
        {
            if (ped != null && ped.Exists() && IsFreemodePedModel(ped.Model.Hash))
                return true;

            if (StoryCoopCharacterStudio.HasFreemodeProfile(playerId))
                return true;

            try
            {
                Func<int, bool> fn = AppDomain.CurrentDomain.GetData("StoryCoopCharStudio_HasFreemodeProfileFn") as Func<int, bool>;
                if (fn != null && fn(playerId))
                    return true;
            }
            catch { }

            return false;
        }

        private void CheckAndSendLocalOutfit()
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
            StringBuilder compSb = new StringBuilder();
            for (int c = 0; c < 12; c++)
            {
                int d = Function.Call<int>(Hash.GET_PED_DRAWABLE_VARIATION, me.Handle, c);
                int t = Function.Call<int>(Hash.GET_PED_TEXTURE_VARIATION, me.Handle, c);
                int p = Function.Call<int>(Hash.GET_PED_PALETTE_VARIATION, me.Handle, c);
                if (c > 0) compSb.Append(';');
                compSb.Append(d).Append(',').Append(t).Append(',').Append(p);
            }

            StringBuilder propSb = new StringBuilder();
            for (int i = 0; i < SyncedPropSlots.Length; i++)
            {
                int slot = SyncedPropSlots[i];
                int idx = Function.Call<int>(Hash.GET_PED_PROP_INDEX, me.Handle, slot);
                int tex = idx >= 0 ? Function.Call<int>(Hash.GET_PED_PROP_TEXTURE_INDEX, me.Handle, slot) : 0;
                if (i > 0) propSb.Append(';');
                propSb.Append(idx).Append(',').Append(tex);
            }

            string compStr = compSb.ToString();
            string propStr = propSb.ToString();
            string sig = modelHash + "|" + compStr + "|" + propStr;

            if (sig != _lastLocalOutfitSig)
            {
                _lastLocalOutfitSig = sig;
                API.SendCustomEvent(EVT_OUTFIT_SYNC, API.LocalPlayerID, modelHash, compStr, propStr, _isHost);
            }
        }

        private void OnOutfitSyncReceived(CustomEventReceivedArgs e)
        {
            if (!_running || e.Args == null || e.Args.Length < 5) return;
            int senderId = Convert.ToInt32(e.Args[0]);
            int modelHash = Convert.ToInt32(e.Args[1]);
            string compStr = e.Args[2] as string ?? "";
            string propStr = e.Args[3] as string ?? "";
            bool fromHost = Convert.ToBoolean(e.Args[4]);

            API.QueueAction(() =>
            {
                if (!_running) return;

                int[] draw = new int[12];
                int[] tex = new int[12];
                int[] pal = new int[12];
                string[] cParts = compStr.Split(';');
                for (int i = 0; i < 12 && i < cParts.Length; i++)
                {
                    string[] vals = cParts[i].Split(',');
                    if (vals.Length >= 3)
                    {
                        int.TryParse(vals[0], out draw[i]);
                        int.TryParse(vals[1], out tex[i]);
                        int.TryParse(vals[2], out pal[i]);
                    }
                }

                int[] pIdx = new int[] { -1, -1, -1, -1, -1 };
                int[] pTex = new int[5];
                string[] pParts = propStr.Split(';');
                for (int i = 0; i < SyncedPropSlots.Length && i < pParts.Length; i++)
                {
                    string[] vals = pParts[i].Split(',');
                    if (vals.Length >= 2)
                    {
                        int.TryParse(vals[0], out pIdx[i]);
                        int.TryParse(vals[1], out pTex[i]);
                    }
                }

                // If sender uses a custom Freemode character, CharacterCreator owns their full look — yield cleanly!
                Ped remotePed = GetRemotePlayerPed(senderId);
                if (IsFreemodePedModel(modelHash) || IsPlayerUsingFreemodeProfile(senderId, remotePed))
                {
                    _remotePropIdx.Remove(senderId);
                    _remotePropTex.Remove(senderId);
                }
                else
                {
                    _remotePropIdx[senderId] = pIdx;
                    _remotePropTex[senderId] = pTex;

                    // Apply sender's hats/glasses/helmets onto their remote SyncedPed immediately!
                    if (remotePed != null && remotePed.Exists())
                    {
                        ApplyPropsToPed(remotePed, pIdx, pTex);
                    }
                }

                // Cache Host's full outfit for Buddy cutscenes & optional Buddy outfit mirroring
                // (never cache or mirror Freemode outfits through OutfitSync!)
                if (fromHost && !_isHost && !IsFreemodePedModel(modelHash) && !IsPlayerUsingFreemodeProfile(senderId, remotePed))
                {
                    _hostModelHash = modelHash;
                    _hostDraw = draw;
                    _hostTex = tex;
                    _hostPal = pal;
                    _hostPropIdx = pIdx;
                    _hostPropTex = pTex;
                    _hasHostOutfit = true;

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
                }
            });
        }

        private void ReapplyRemotePlayerProps()
        {
            foreach (KeyValuePair<int, int[]> kv in _remotePropIdx)
            {
                Ped rp = GetRemotePlayerPed(kv.Key);
                if (rp != null && rp.Exists() && !IsPlayerUsingFreemodeProfile(kv.Key, rp) && _remotePropTex.ContainsKey(kv.Key))
                {
                    ApplyPropsToPed(rp, kv.Value, _remotePropTex[kv.Key]);
                }
            }
        }

        private static void ApplyComponentsToPed(Ped ped, int[] draw, int[] tex, int[] pal)
        {
            if (ped == null || !ped.Exists()) return;
            for (int c = 0; c < 12; c++)
            {
                Function.Call(Hash.SET_PED_COMPONENT_VARIATION, ped.Handle, c, draw[c], tex[c], pal[c]);
            }
        }

        private static void ApplyPropsToPed(Ped ped, int[] pIdx, int[] pTex)
        {
            if (ped == null || !ped.Exists()) return;
            for (int i = 0; i < SyncedPropSlots.Length && i < pIdx.Length; i++)
            {
                int slot = SyncedPropSlots[i];
                int cur = Function.Call<int>(Hash.GET_PED_PROP_INDEX, ped.Handle, slot);
                if (pIdx[i] < 0)
                {
                    if (cur >= 0) Function.Call(Hash.CLEAR_PED_PROP, ped.Handle, slot);
                }
                else if (cur != pIdx[i] || Function.Call<int>(Hash.GET_PED_PROP_TEXTURE_INDEX, ped.Handle, slot) != pTex[i])
                {
                    Function.Call(Hash.SET_PED_PROP_INDEX, ped.Handle, slot, pIdx[i], pTex[i], true);
                }
            }
        }

        private void ApplyHostOutfitToCutsceneProtagonist()
        {
            if (!_hasHostOutfit) return;

            string actorName = null;
            if (_hostModelHash == unchecked((int)PedHash.Michael)) actorName = "Michael";
            else if (_hostModelHash == unchecked((int)PedHash.Franklin)) actorName = "Franklin";
            else if (_hostModelHash == unchecked((int)PedHash.Trevor)) actorName = "Trevor";
            if (actorName == null) return;

            for (int c = 0; c < 12; c++)
            {
                Function.Call(Hash.SET_CUTSCENE_PED_COMPONENT_VARIATION, actorName, c, _hostDraw[c], _hostTex[c], 0);
            }
            for (int i = 0; i < SyncedPropSlots.Length; i++)
            {
                if (_hostPropIdx[i] >= 0)
                {
                    Function.Call(Hash.SET_CUTSCENE_PED_PROP_VARIATION, actorName, SyncedPropSlots[i], _hostPropIdx[i], _hostPropTex[i], 0);
                }
            }
        }

        private void RegisterCutsceneVehiclesAndKeepVisible()
        {
            // Register common story cutscene vehicle slots with usage=2 (create & animate default cutscene vehicle!)
            for (int i = 0; i < CommonCutsceneVehicleSlots.Length; i++)
            {
                Function.Call(Hash.REGISTER_ENTITY_FOR_CUTSCENE, 0, CommonCutsceneVehicleSlots[i], 2, 0, 0);
            }

            // Also keep Host's synced world vehicles visible inside Buddy's cutscene!
            try
            {
                if (_vehsByIdField != null)
                {
                    Dictionary<int, SyncedVehicle> d = _vehsByIdField.GetValue(null) as Dictionary<int, SyncedVehicle>;
                    if (d != null)
                    {
                        foreach (SyncedVehicle sv in new List<SyncedVehicle>(d.Values))
                        {
                            if (sv != null && !sv.IsLocal && sv.MainVehicle != null && sv.MainVehicle.Exists())
                            {
                                sv.MainVehicle.IsVisible = true;
                                Function.Call(Hash.SET_ENTITY_VISIBLE_IN_CUTSCENE, sv.MainVehicle.Handle, true, true);
                            }
                        }
                    }
                }
            }
            catch { }
        }

        private void CopyHostCharacterAndOutfitNow()
        {
            if (_isHost)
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
