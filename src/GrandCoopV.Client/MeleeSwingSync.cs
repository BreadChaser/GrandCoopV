using System;
using System.Collections.Generic;
using GTA;
using GTA.Native;
using GrandCoopV.Core;
using GrandCoopV.Protocol;
using RageCoop.Client.Scripting;

namespace GrandCoopV.Client
{
    // Local melee swing detection (real melee animations first, key fallback only when unarmed / melee weapon)
    // and one-shot smooth playback of remote players' swings.
    internal sealed class MeleeSwingSync
    {
        private sealed class RemoteSwing
        {
            public string Dict;
            public string Clip;
            public DateTime Start;
            public DateTime PlayedAt;
            public int DurationMs;
            public bool Played;
            public bool Retried;
        }

        private readonly Dictionary<int, RemoteSwing> _active = new Dictionary<int, RemoteSwing>();
        private DateTime _lastSend = DateTime.MinValue;
        private int _fallbackToggle = 0;

        public bool IsActive(int playerId) => _active.ContainsKey(playerId);

        public void Clear()
        {
            _active.Clear();
            _lastSend = DateTime.MinValue;
            _fallbackToggle = 0;
        }

        // Returns the "dict|clip" payload for EVT_MELEE_SWING when the local player just swung.
        public bool TryDetectLocal(Ped me, DateTime now, out string encodedAnim, out bool heavy)
        {
            encodedAnim = null;
            heavy = false;
            if ((now - _lastSend).TotalMilliseconds < 280) return false;
            if (me.IsJumping || me.IsVaulting || me.IsClimbing || me.IsRagdoll || me.IsInCover) return false;

            MeleeStyle style = ClassifyHeldWeapon(me);
            if (style == MeleeStyle.None) return false;

            string dict = MeleeSwingPolicy.DictFor(style);
            string clip = FindPlayingClip(me, dict, MeleeSwingPolicy.ClipsFor(style));
            if (clip == null && style == MeleeStyle.Unarmed)
            {
                string varClip = FindPlayingClip(me, MeleeSwingPolicy.UnarmedVariationsDict, MeleeSwingPolicy.UnarmedVariationsClips());
                if (varClip != null)
                {
                    dict = MeleeSwingPolicy.UnarmedVariationsDict;
                    clip = varClip;
                }
            }

            if (clip == null && MeleeSwingPolicy.AllowsKeyFallback(style))
            {
                // Only non-shared primary attack buttons (Left-Click / R) — never Space (Jump/Sprint) or Q (Cover).
                bool punchPressed = Game.IsControlJustPressed(Control.Attack) ||
                                    Game.IsControlJustPressed(Control.MeleeAttackLight);
                MeleeKeyPick? pick = MeleeSwingPolicy.PickKeyFallback(style, kickKey: false, punchKey: punchPressed, toggle: _fallbackToggle);
                if (pick.HasValue)
                {
                    _fallbackToggle++;
                    clip = pick.Value.Clip;
                    heavy = pick.Value.Heavy;
                }
            }

            if (clip == null) return false;

            heavy = heavy || MeleeSwingPolicy.IsHeavyClip(clip);
            encodedAnim = MeleeSwingMessage.EncodeAnim(dict, clip);
            _lastSend = now;
            return true;
        }

        public void BeginRemote(int senderId, MeleeSwingMessage msg)
        {
            string dict = MeleeSwingPolicy.IsKnownDict(msg.Dict) ? msg.Dict : MeleeSwingPolicy.UnarmedDict;
            string clip = msg.Clip;
            _active[senderId] = new RemoteSwing
            {
                Dict = dict,
                Clip = clip,
                Start = DateTime.UtcNow,
                DurationMs = MeleeSwingPolicy.DurationMs(dict, clip)
            };
        }

        // Plays each swing ONCE with a normal blend-in. RAGECOOP's WalkTo() is bypassed while a swing is active
        // (see RemotePedAnimStabilizer), so nothing wipes the animation every frame any more.
        public void TickRemote(Func<int, Ped> getRemotePed)
        {
            if (_active.Count == 0) return;

            DateTime now = DateTime.UtcNow;
            List<int> expired = null;
            foreach (KeyValuePair<int, RemoteSwing> kv in _active)
            {
                RemoteSwing st = kv.Value;
                double elapsedMs = (now - st.Start).TotalMilliseconds;
                if (elapsedMs >= st.DurationMs || (!st.Played && elapsedMs > 800))
                {
                    if (expired == null) expired = new List<int>();
                    expired.Add(kv.Key);
                    continue;
                }

                Ped ped = getRemotePed(kv.Key);
                if (ped == null || !ped.Exists() || ped.IsInVehicle() || ped.IsDead) continue;

                Function.Call(Hash.REQUEST_ANIM_DICT, st.Dict);
                if (!Function.Call<bool>(Hash.HAS_ANIM_DICT_LOADED, st.Dict)) continue;

                if (!st.Played)
                {
                    PlaySwing(ped, st, 0f);
                    st.Played = true;
                    st.PlayedAt = now;
                }
                else if (!st.Retried && (now - st.PlayedAt).TotalMilliseconds > 120 && elapsedMs < st.DurationMs * 0.6 &&
                         !Function.Call<bool>(Hash.IS_ENTITY_PLAYING_ANIM, ped.Handle, st.Dict, st.Clip, 3))
                {
                    // Something outside our control cleared it early: restart once at the current phase.
                    st.Retried = true;
                    PlaySwing(ped, st, (float)(elapsedMs / st.DurationMs));
                }
            }

            if (expired != null)
            {
                for (int i = 0; i < expired.Count; i++) _active.Remove(expired[i]);
            }
        }

        private static void PlaySwing(Ped ped, RemoteSwing st, float phase)
        {
            bool moving = ped.Velocity.Length() >= 1.8f;
            if (!moving && phase <= 0.001f)
            {
                ped.Task.ClearAll();
            }
            int flag = MeleeSwingPolicy.PlayFlag(st.Clip, moving);
            Function.Call(Hash.TASK_PLAY_ANIM, ped.Handle, st.Dict, st.Clip, 8.0f, -8.0f, st.DurationMs, flag, Math.Min(phase, 0.92f), false, false, false);
        }

        private static string FindPlayingClip(Ped me, string dict, string[] clips)
        {
            for (int i = 0; i < clips.Length; i++)
            {
                if (Function.Call<bool>(Hash.IS_ENTITY_PLAYING_ANIM, me.Handle, dict, clips[i], 3)) return clips[i];
            }
            return null;
        }

        private static MeleeStyle ClassifyHeldWeapon(Ped me)
        {
            Weapon w = me.Weapons.Current;
            if (w == null || w.Hash == WeaponHash.Unarmed) return MeleeStyle.Unarmed;
            switch (w.Group)
            {
                case WeaponGroup.Unarmed: return MeleeStyle.Unarmed;
                case WeaponGroup.Melee: return IsLargeMeleeWeapon(w.Hash) ? MeleeStyle.LargeWeapon : MeleeStyle.SmallWeapon;
                case WeaponGroup.Pistol:
                case WeaponGroup.Stungun: return MeleeStyle.PistolBash;
                case WeaponGroup.SMG:
                case WeaponGroup.AssaultRifle:
                case WeaponGroup.Shotgun:
                case WeaponGroup.MG:
                case WeaponGroup.Sniper:
                case WeaponGroup.Heavy: return MeleeStyle.RifleBash;
                default: return MeleeStyle.None;
            }
        }

        private static bool IsLargeMeleeWeapon(WeaponHash h)
        {
            return h == WeaponHash.Bat || h == WeaponHash.Crowbar || h == WeaponHash.GolfClub ||
                   h == WeaponHash.PoolCue || h == WeaponHash.BattleAxe || h == WeaponHash.Hatchet ||
                   h == WeaponHash.Machete || h == WeaponHash.Nightstick || h == WeaponHash.Wrench ||
                   h == WeaponHash.Hammer;
        }
    }
}
