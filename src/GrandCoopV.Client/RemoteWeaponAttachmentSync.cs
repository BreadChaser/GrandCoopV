using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using GTA;
using GTA.Native;
using GrandCoopV.Core;
using GrandCoopV.Protocol;
using RageCoop.Client.Scripting;

namespace GrandCoopV.Client
{
    // Syncs weapon attachments & tints across peers so Host and Partners see every suppressor,
    // scope, grip, extended mag, flashlight & tint on each other's weapons, and lets Partners
    // inherit Host's mission-weapon attachments (e.g. silenced sniper) without overwriting their own.
    internal sealed class RemoteWeaponAttachmentSync
    {
        private sealed class RemoteWeaponState
        {
            public uint WeaponHash;
            public int TintIndex;
            public List<uint> Components = new List<uint>();
        }

        private readonly Dictionary<int, RemoteWeaponState> _remoteStates = new Dictionary<int, RemoteWeaponState>();
        private readonly Dictionary<uint, List<uint>> _hostWeaponComps = new Dictionary<uint, List<uint>>();
        private readonly HashSet<uint> _hostSharedAppliedWeapons = new HashSet<uint>();

        private DateTime _lastLocalCheck = DateTime.MinValue;
        private DateTime _lastLocalSend = DateTime.MinValue;
        private DateTime _lastRemoteEnforce = DateTime.MinValue;
        private string _lastLocalSig = "";

        public void Reset()
        {
            _remoteStates.Clear();
            _hostWeaponComps.Clear();
            _hostSharedAppliedWeapons.Clear();
            _lastLocalSig = "";
        }

        public void Tick(DateTime now, bool isHost, int currentHostId, Func<int, Ped> resolveRemotePed)
        {
            if ((now - _lastLocalCheck).TotalMilliseconds >= 500.0)
            {
                _lastLocalCheck = now;
                BroadcastLocalHeldWeaponAttachments(now);
            }

            if ((now - _lastRemoteEnforce).TotalMilliseconds >= 750.0)
            {
                _lastRemoteEnforce = now;
                EnforceRemoteWeaponAttachments(resolveRemotePed);
            }
        }

        public void HandleWeaponCompSync(int senderId, uint weaponHash, int tintIndex, string compCsv, bool localIsHost, int currentHostId)
        {
            if (senderId == 0 || senderId == API.LocalPlayerID) return;
            var comps = ParseComponentCsv(compCsv);

            _remoteStates[senderId] = new RemoteWeaponState
            {
                WeaponHash = weaponHash,
                TintIndex = Math.Max(0, Math.Min(31, tintIndex)),
                Components = comps
            };

            if (!localIsHost && senderId == currentHostId && weaponHash != 0 && weaponHash != 0xA2719263u && comps.Count > 0)
            {
                _hostWeaponComps[weaponHash] = comps;
                Ped me = Game.Player.Character;
                if (me != null && me.Exists())
                {
                    ApplyHostAttachmentsToPartnerWeapon(me, weaponHash);
                }
            }
        }

        public void ApplyHostAttachmentsToPartnerWeapon(Ped me, uint weaponHash)
        {
            if (me == null || !me.Exists() || weaponHash == 0 || weaponHash == 0xA2719263u) return;
            if (!_hostWeaponComps.TryGetValue(weaponHash, out List<uint> hostComps) || hostComps == null || hostComps.Count == 0)
                return;
            if (!_hostSharedAppliedWeapons.Add(weaponHash)) return;
            if (!Function.Call<bool>(Hash.HAS_PED_GOT_WEAPON, me.Handle, weaponHash, false)) return;

            // Only fill slots where Partner has not already customized their own non-stock attachment
            List<uint> current = PlayerModelService.GetEquippedComponents(me, weaponHash);
            var occupiedSlots = new HashSet<AttachmentSlot>();
            for (int i = 0; i < current.Count; i++)
            {
                WeaponAttachmentInfo curInfo = WeaponAttachmentCatalog.ClassifyComponent(null, current[i]);
                if (!curInfo.IsStockDefault)
                {
                    occupiedSlots.Add(curInfo.Slot);
                }
            }

            for (int i = 0; i < hostComps.Count; i++)
            {
                uint compHash = hostComps[i];
                if (compHash == 0) continue;
                WeaponAttachmentInfo info = WeaponAttachmentCatalog.ClassifyComponent(null, compHash);
                if (info.IsStockDefault || occupiedSlots.Contains(info.Slot)) continue;
                if (Function.Call<bool>(Hash.DOES_WEAPON_TAKE_WEAPON_COMPONENT, weaponHash, compHash))
                {
                    Function.Call(Hash.GIVE_WEAPON_COMPONENT_TO_PED, me.Handle, weaponHash, compHash);
                    occupiedSlots.Add(info.Slot);
                }
            }
        }

        private void BroadcastLocalHeldWeaponAttachments(DateTime now)
        {
            Ped me = Game.Player.Character;
            if (me == null || !me.Exists() || me.IsDead) return;

            uint curWep = Function.Call<uint>(Hash.GET_SELECTED_PED_WEAPON, me.Handle);
            if (curWep == 0 || curWep == 0xA2719263u)
            {
                if (_lastLocalSig != "0")
                {
                    _lastLocalSig = "0";
                    _lastLocalSend = now;
                }
                return;
            }

            int tint = Math.Max(0, Function.Call<int>(Hash.GET_PED_WEAPON_TINT_INDEX, me.Handle, curWep));
            List<uint> comps = PlayerModelService.GetEquippedComponents(me, curWep);
            string compCsv = EncodeComponentCsv(comps);
            string sig = curWep.ToString("X8", CultureInfo.InvariantCulture) + "|" + tint + "|" + compCsv;

            bool changed = sig != _lastLocalSig;
            bool heartbeat = comps.Count > 0 && (now - _lastLocalSend).TotalSeconds >= 4.0;
            if (!changed && !heartbeat) return;

            _lastLocalSig = sig;
            _lastLocalSend = now;
            API.SendCustomEvent(CoopEvents.CoopCmd, "WEP_COMP_SYNC", API.LocalPlayerID, unchecked((int)curWep), tint, compCsv);
        }

        private void EnforceRemoteWeaponAttachments(Func<int, Ped> resolveRemotePed)
        {
            if (_remoteStates.Count == 0 || resolveRemotePed == null) return;

            foreach (KeyValuePair<int, RemoteWeaponState> kv in _remoteStates)
            {
                RemoteWeaponState st = kv.Value;
                if (st == null || st.WeaponHash == 0 || st.WeaponHash == 0xA2719263u) continue;
                Ped rp = resolveRemotePed(kv.Key);
                if (rp == null || !rp.Exists() || rp.IsDead) continue;

                uint held = Function.Call<uint>(Hash.GET_SELECTED_PED_WEAPON, rp.Handle);
                if (held != st.WeaponHash) continue;

                int curTint = Function.Call<int>(Hash.GET_PED_WEAPON_TINT_INDEX, rp.Handle, st.WeaponHash);
                if (curTint != st.TintIndex)
                {
                    Function.Call(Hash.SET_PED_WEAPON_TINT_INDEX, rp.Handle, st.WeaponHash, st.TintIndex);
                }

                for (int i = 0; i < st.Components.Count; i++)
                {
                    uint ch = st.Components[i];
                    if (ch == 0) continue;
                    if (!Function.Call<bool>(Hash.HAS_PED_GOT_WEAPON_COMPONENT, rp.Handle, st.WeaponHash, ch) &&
                        Function.Call<bool>(Hash.DOES_WEAPON_TAKE_WEAPON_COMPONENT, st.WeaponHash, ch))
                    {
                        Function.Call(Hash.GIVE_WEAPON_COMPONENT_TO_PED, rp.Handle, st.WeaponHash, ch);
                    }
                }
            }
        }

        private static string EncodeComponentCsv(List<uint> comps)
        {
            if (comps == null || comps.Count == 0) return "";
            var sb = new StringBuilder(comps.Count * 11);
            int limit = Math.Min(comps.Count, 12);
            for (int i = 0; i < limit; i++)
            {
                if (i > 0) sb.Append(',');
                sb.Append(comps[i].ToString("X8", CultureInfo.InvariantCulture));
            }
            return sb.ToString();
        }

        private static List<uint> ParseComponentCsv(string csv)
        {
            var list = new List<uint>();
            if (string.IsNullOrWhiteSpace(csv)) return list;
            string[] parts = csv.Split(',');
            int limit = Math.Min(parts.Length, 16);
            for (int i = 0; i < limit; i++)
            {
                if (uint.TryParse(parts[i].Trim(), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out uint h) && h != 0)
                {
                    list.Add(h);
                }
            }
            return list;
        }
    }
}
