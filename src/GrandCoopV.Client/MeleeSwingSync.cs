using System;
using System.Collections.Generic;
using GTA;
using GTA.Native;
using GrandCoopV.Core;
using GrandCoopV.Protocol;
using RageCoop.Client.Scripting;

namespace GrandCoopV.Client
{
    // Local melee swing, scripted mission/activity animation, and scenario detection,
    // plus reliable remote playback while holding RAGECOOP's WalkTo() bypass.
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
            public bool IsScripted;
            public bool IsScenario;
            public bool AllowInVehicle;
            public int PlayFlags;
        }

        private readonly Dictionary<int, RemoteSwing> _active = new Dictionary<int, RemoteSwing>();
        private readonly HashSet<int> _pendingClear = new HashSet<int>();
        private DateTime _lastSend = DateTime.MinValue;
        private DateTime _lastScriptedScan = DateTime.MinValue;
        private DateTime _lastScriptedSend = DateTime.MinValue;
        private string _lastLocalScriptedAnim = "";
        private int _fallbackToggle = 0;

        public bool IsActive(int playerId) => _active.ContainsKey(playerId);

        public void Clear()
        {
            _active.Clear();
            _pendingClear.Clear();
            _lastSend = DateTime.MinValue;
            _lastScriptedScan = DateTime.MinValue;
            _lastScriptedSend = DateTime.MinValue;
            _lastLocalScriptedAnim = "";
            _fallbackToggle = 0;
        }

        // Exposes a nearby remote player's current joinable social/activity animation or scenario
        // (Yoga, drinking, smoking, dancing, push-ups, emotes) so Partner can optionally press E to join in.
        public bool TryGetRemoteJoinableActivity(
            int playerId,
            out bool isScenario,
            out string dict,
            out string clipOrScenario,
            out int playFlags)
        {
            isScenario = false;
            dict = null;
            clipOrScenario = null;
            playFlags = 0;
            if (playerId == 0 || !_active.TryGetValue(playerId, out RemoteSwing st) || st == null) return false;
            if (!st.IsScripted && !st.IsScenario) return false;
            if ((DateTime.UtcNow - st.Start).TotalMilliseconds >= st.DurationMs) return false;
            if (!ScriptedAnimCatalog.IsJoinableActivity(st.IsScenario ? ScriptedAnimCatalog.ScenarioSentinelDict : st.Dict, st.Clip))
                return false;

            isScenario = st.IsScenario;
            dict = st.Dict;
            clipOrScenario = st.Clip;
            playFlags = st.PlayFlags;
            return true;
        }

        // Detects Story Mode scripted mission/activity animations AND active scenarios (Yoga, hacking, drilling,
        // C4, bong, drinking, smoking, sitting, emotes, etc.) with near-zero idle cost.
        public bool TryDetectLocalScriptedAnim(Ped me, DateTime now, out string encodedAnim)
        {
            encodedAnim = null;
            if ((now - _lastScriptedScan).TotalMilliseconds < 220.0) return false;
            _lastScriptedScan = now;

            bool inVeh = me.IsInVehicle();
            string foundKey = null;

            // 1. Check active Scenario first (single native bool gate — zero probes when not in a scenario!)
            if (!inVeh && Function.Call<bool>(Hash.IS_PED_USING_ANY_SCENARIO, me.Handle))
            {
                string[] scenarios = ScriptedAnimCatalog.Scenarios;
                for (int i = 0; i < scenarios.Length; i++)
                {
                    if (Function.Call<bool>(Hash.IS_PED_USING_SCENARIO, me.Handle, scenarios[i]))
                    {
                        foundKey = MeleeSwingMessage.EncodeAnim(ScriptedAnimCatalog.ScenarioSentinelDict, scenarios[i]);
                        break;
                    }
                }
            }

            // 2. Check loaded scripted animation dicts (gated on HAS_ANIM_DICT_LOADED)
            if (foundKey == null)
            {
                ScriptedAnimGroup[] groups = ScriptedAnimCatalog.Groups;
                for (int i = 0; i < groups.Length; i++)
                {
                    ScriptedAnimGroup g = groups[i];
                    if (inVeh && !g.AllowInVehicle) continue;
                    if (!Function.Call<bool>(Hash.HAS_ANIM_DICT_LOADED, g.Dict)) continue;
                    string clip = FindPlayingClip(me, g.Dict, g.Clips);
                    if (clip != null)
                    {
                        foundKey = MeleeSwingMessage.EncodeAnim(g.Dict, clip);
                        break;
                    }
                }
            }

            if (foundKey != null)
            {
                if (foundKey.Length <= 96 && (foundKey != _lastLocalScriptedAnim || (now - _lastScriptedSend).TotalMilliseconds >= 1100.0))
                {
                    _lastLocalScriptedAnim = foundKey;
                    _lastScriptedSend = now;
                    encodedAnim = foundKey;
                    return true;
                }
                return false;
            }

            if (!string.IsNullOrEmpty(_lastLocalScriptedAnim))
            {
                _lastLocalScriptedAnim = "";
                _lastScriptedSend = now;
                encodedAnim = MeleeSwingMessage.EncodeAnim(ScriptedAnimCatalog.StopSentinelDict, ScriptedAnimCatalog.StopSentinelClip);
                return true;
            }
            return false;
        }

        // Returns the "dict|clip" payload for EVT_MELEE_SWING when the local player just swung.
        public bool TryDetectLocal(Ped me, DateTime now, out string encodedAnim, out bool heavy)
        {
            encodedAnim = null;
            heavy = false;
            if ((now - _lastSend).TotalMilliseconds < 280) return false;
            if (me.IsInVehicle() || me.IsJumping || me.IsVaulting || me.IsClimbing || me.IsRagdoll || me.IsInCover) return false;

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
            if (ScriptedAnimCatalog.IsStopSentinel(msg.Dict))
            {
                if (_active.Remove(senderId)) _pendingClear.Add(senderId);
                return;
            }

            if (ScriptedAnimCatalog.IsScenarioSentinel(msg.Dict))
            {
                if (!ScriptedAnimCatalog.IsKnownScenario(msg.Clip)) return;
                _pendingClear.Remove(senderId);
                if (_active.TryGetValue(senderId, out RemoteSwing existingScen) &&
                    existingScen.IsScenario &&
                    string.Equals(existingScen.Clip, msg.Clip, StringComparison.OrdinalIgnoreCase))
                {
                    existingScen.Start = DateTime.UtcNow;
                    return;
                }
                _active[senderId] = new RemoteSwing
                {
                    Dict = ScriptedAnimCatalog.ScenarioSentinelDict,
                    Clip = msg.Clip,
                    Start = DateTime.UtcNow,
                    DurationMs = 3200,
                    IsScenario = true
                };
                return;
            }

            if (ScriptedAnimCatalog.IsKnownScriptedDict(msg.Dict))
            {
                _pendingClear.Remove(senderId);
                if (_active.TryGetValue(senderId, out RemoteSwing existing) &&
                    existing.IsScripted &&
                    string.Equals(existing.Dict, msg.Dict, StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(existing.Clip, msg.Clip, StringComparison.OrdinalIgnoreCase))
                {
                    existing.Start = DateTime.UtcNow;
                    return;
                }
                _active[senderId] = new RemoteSwing
                {
                    Dict = msg.Dict,
                    Clip = msg.Clip,
                    Start = DateTime.UtcNow,
                    DurationMs = 3500,
                    IsScripted = true,
                    AllowInVehicle = ScriptedAnimCatalog.AllowsInVehicle(msg.Dict),
                    PlayFlags = ScriptedAnimCatalog.GetPlayFlags(msg.Dict)
                };
                return;
            }

            _pendingClear.Remove(senderId);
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

        // Plays each swing ONCE with a normal blend-in, and sustains scripted mission/activity poses & scenarios cleanly.
        // RAGECOOP's WalkTo() is bypassed while active (see RemotePedAnimStabilizer), so nothing wipes the animation.
        public void TickRemote(Func<int, Ped> getRemotePed)
        {
            if (_pendingClear.Count > 0)
            {
                foreach (int pid in _pendingClear)
                {
                    Ped ped = getRemotePed(pid);
                    if (ped != null && ped.Exists() && !ped.IsDead)
                    {
                        if (ped.IsInVehicle()) ped.Task.ClearSecondary();
                        else ped.Task.ClearAll();
                    }
                }
                _pendingClear.Clear();
            }

            if (_active.Count == 0) return;

            DateTime now = DateTime.UtcNow;
            List<int> expired = null;
            foreach (KeyValuePair<int, RemoteSwing> kv in _active)
            {
                RemoteSwing st = kv.Value;
                double elapsedMs = (now - st.Start).TotalMilliseconds;
                double unplayedLimitMs = (st.IsScripted || st.IsScenario) ? 4500.0 : 1200.0;
                if (elapsedMs >= st.DurationMs || (!st.Played && elapsedMs > unplayedLimitMs))
                {
                    if (expired == null) expired = new List<int>();
                    expired.Add(kv.Key);
                    continue;
                }

                Ped ped = getRemotePed(kv.Key);
                if (ped == null || !ped.Exists() || ped.IsDead) continue;
                if (ped.IsInVehicle() && !st.AllowInVehicle) continue;

                if (st.IsScenario)
                {
                    if (!st.Played ||
                        ((now - st.PlayedAt).TotalMilliseconds > 500 &&
                         !Function.Call<bool>(Hash.IS_PED_USING_SCENARIO, ped.Handle, st.Clip)))
                    {
                        ped.Task.ClearAll();
                        Function.Call(Hash.TASK_START_SCENARIO_IN_PLACE, ped.Handle, st.Clip, 0, true);
                        st.Played = true;
                        st.PlayedAt = now;
                    }
                    continue;
                }

                Function.Call(Hash.REQUEST_ANIM_DICT, st.Dict);
                if (!Function.Call<bool>(Hash.HAS_ANIM_DICT_LOADED, st.Dict)) continue;

                if (!st.Played)
                {
                    PlayAnim(ped, st, 0f);
                    st.Played = true;
                    st.PlayedAt = now;
                }
                else if (st.IsScripted)
                {
                    if ((now - st.PlayedAt).TotalMilliseconds > 350 &&
                        !Function.Call<bool>(Hash.IS_ENTITY_PLAYING_ANIM, ped.Handle, st.Dict, st.Clip, 3))
                    {
                        st.PlayedAt = now;
                        PlayAnim(ped, st, 0f);
                    }
                }
                else if (!st.Retried && (now - st.PlayedAt).TotalMilliseconds > 120 && elapsedMs < st.DurationMs * 0.6 &&
                         !Function.Call<bool>(Hash.IS_ENTITY_PLAYING_ANIM, ped.Handle, st.Dict, st.Clip, 3))
                {
                    // Something outside our control cleared it early: restart once at the current phase.
                    st.Retried = true;
                    PlayAnim(ped, st, (float)(elapsedMs / st.DurationMs));
                }
            }

            if (expired != null)
            {
                for (int i = 0; i < expired.Count; i++)
                {
                    int pid = expired[i];
                    if (_active.TryGetValue(pid, out RemoteSwing done) && (done.IsScripted || done.IsScenario))
                    {
                        Ped ped = getRemotePed(pid);
                        if (ped != null && ped.Exists() && !ped.IsDead)
                        {
                            if (ped.IsInVehicle()) ped.Task.ClearSecondary();
                            else ped.Task.ClearAll();
                        }
                    }
                    _active.Remove(pid);
                }
            }
        }

        private static void PlayAnim(Ped ped, RemoteSwing st, float phase)
        {
            if (st.IsScripted)
            {
                bool upperOnly = (st.PlayFlags & 16) != 0;
                if (!upperOnly && !ped.IsInVehicle())
                {
                    ped.Task.ClearAll();
                }
                Function.Call(Hash.TASK_PLAY_ANIM, ped.Handle, st.Dict, st.Clip, 4.0f, -4.0f, -1, st.PlayFlags, 0f, false, false, false);
                return;
            }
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
