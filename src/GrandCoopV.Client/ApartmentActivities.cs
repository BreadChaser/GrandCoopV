using System;
using System.Collections.Generic;
using GTA;
using GTA.Native;
using GTA.UI;
using GrandCoopV.Core;

namespace GrandCoopV.Client
{
    // Interactive GTA Online-style apartment activities (bong hit + live TV channels) for Partner apartments.
    internal sealed class ApartmentActivities
    {
        private const string BongFxName = "DrugsMichaelAliensFight";
        private static readonly HashSet<int> BongModels = new HashSet<int>
        {
            0x2A996771, // prop_bong_01
            unchecked((int)0xF0A61994), // hei_heist_sh_bong_01
            unchecked((int)WeaponAttachmentCatalog.ComputeJoaat("prop_bong_01")),
            unchecked((int)WeaponAttachmentCatalog.ComputeJoaat("prop_sh_bong_01")),
            unchecked((int)WeaponAttachmentCatalog.ComputeJoaat("hei_heist_sh_bong_01"))
        };
        private static readonly HashSet<int> TvModels = new HashSet<int>
        {
            unchecked((int)0xD8D816A0), // High-end apartment living room TV
            unchecked((int)WeaponAttachmentCatalog.ComputeJoaat("prop_tv_flat_01")),
            unchecked((int)WeaponAttachmentCatalog.ComputeJoaat("prop_tv_flat_02")),
            unchecked((int)WeaponAttachmentCatalog.ComputeJoaat("prop_tv_flat_03")),
            unchecked((int)WeaponAttachmentCatalog.ComputeJoaat("ex_prop_ex_tv_flat_01")),
            unchecked((int)WeaponAttachmentCatalog.ComputeJoaat("apa_mp_h_str_avunitm_01")),
            unchecked((int)WeaponAttachmentCatalog.ComputeJoaat("apa_mp_h_str_avunitm_03")),
            unchecked((int)WeaponAttachmentCatalog.ComputeJoaat("apa_mp_h_str_avunitl_01_b")),
            unchecked((int)WeaponAttachmentCatalog.ComputeJoaat("apa_mp_h_str_avunitl_04"))
        };

        private bool _watchingTv;
        private int _tvChannel;
        private DateTime _bongFxEndAt = DateTime.MinValue;
        private DateTime _lastBongAt = DateTime.MinValue;

        public bool IsWatchingTv => _watchingTv;

        public void TickActiveEffects()
        {
            if (_bongFxEndAt != DateTime.MinValue && DateTime.UtcNow >= _bongFxEndAt)
            {
                _bongFxEndAt = DateTime.MinValue;
                try { Function.Call(Hash.ANIMPOSTFX_STOP, BongFxName); }
                catch (Exception ex) { CoopLog.WarnThrottled("ApartmentActivities.StopBongFx", ex); }
            }
        }

        public bool TickProximityOrTv(Ped me, bool menuOpen, Func<bool> wasInteractPressed, Action<string> showHelp)
        {
            TickActiveEffects();
            if (_watchingTv)
            {
                TickWatchingTv(wasInteractPressed, showHelp);
                return true;
            }
            if (menuOpen || me == null || !me.Exists()) return false;

            bool nearBong = IsNearAnyProp(me, BongModels, 2.2f);
            if (nearBong)
            {
                showHelp("Press ~INPUT_CONTEXT~ to smoke the bong");
                if (wasInteractPressed()) SmokeBong(me);
                return true;
            }

            bool nearTv = IsNearAnyProp(me, TvModels, 3.8f);
            if (nearTv)
            {
                showHelp("Press ~INPUT_CONTEXT~ to watch TV");
                if (wasInteractPressed()) StartWatchingTv();
                return true;
            }

            return false;
        }

        public void SmokeBong(Ped me)
        {
            if (me == null || !me.Exists()) return;
            DateTime now = DateTime.UtcNow;
            if ((now - _lastBongAt).TotalSeconds < 2.5) return;
            _lastBongAt = now;

            try
            {
                me.Health = Math.Min(me.MaxHealth, me.Health + 50);
                CoopWorldInteractions.PlayBriefActionScenario(me, "WORLD_HUMAN_SMOKING_POT", 6500);
                Function.Call(Hash.ANIMPOSTFX_PLAY, BongFxName, 10000, false);
                _bongFxEndAt = now.AddSeconds(10.0);
                Notification.PostTicker("~g~Apartment:~w~ Took a bong rip (+50 HP)!", false);
            }
            catch (Exception ex) { CoopLog.WarnThrottled("ApartmentActivities.SmokeBong", ex); }
        }

        public void StartWatchingTv()
        {
            try
            {
                _watchingTv = true;
                _tvChannel = 0;
                Function.Call(Hash.SET_TV_CHANNEL, _tvChannel);
                Function.Call(Hash.SET_TV_VOLUME, 0.0f);
                Function.Call(Hash.SET_TV_AUDIO_FRONTEND, true);
            }
            catch (Exception ex)
            {
                _watchingTv = false;
                CoopLog.WarnThrottled("ApartmentActivities.StartWatchingTv", ex);
            }
        }

        public void StopAll()
        {
            if (_watchingTv)
            {
                _watchingTv = false;
                try
                {
                    Function.Call(Hash.SET_TV_CHANNEL, -1);
                    Function.Call(Hash.SET_TV_AUDIO_FRONTEND, false);
                }
                catch (Exception ex) { CoopLog.WarnThrottled("ApartmentActivities.StopTv", ex); }
            }
            if (_bongFxEndAt != DateTime.MinValue)
            {
                _bongFxEndAt = DateTime.MinValue;
                try { Function.Call(Hash.ANIMPOSTFX_STOP, BongFxName); }
                catch (Exception ex) { CoopLog.WarnThrottled("ApartmentActivities.StopBongFxAll", ex); }
            }
        }

        private void TickWatchingTv(Func<bool> wasInteractPressed, Action<string> showHelp)
        {
            try
            {
                Function.Call(Hash.SET_TEXT_RENDER_ID, Function.Call<int>(Hash.GET_DEFAULT_SCRIPT_RENDERTARGET_RENDER_ID));
                Function.Call(Hash.SET_SCRIPT_GFX_DRAW_ORDER, 4);
                Function.Call(Hash.SET_SCRIPT_GFX_DRAW_BEHIND_PAUSEMENU, true);
                Function.Call(Hash.DRAW_RECT, 0.5f, 0.5f, 0.88f, 0.88f, 10, 10, 12, 235);
                Function.Call(Hash.DRAW_TV_CHANNEL, 0.5f, 0.5f, 0.84f, 0.84f, 0.0f, 255, 255, 255, 255);
                showHelp("~INPUT_CELLPHONE_LEFT~ / ~INPUT_CELLPHONE_RIGHT~ Change Channel  |  ~INPUT_FRONTEND_CANCEL~ or ~INPUT_CONTEXT~ Stop Watching TV");

                bool left = Function.Call<bool>(Hash.IS_CONTROL_JUST_PRESSED, 0, 174) || Function.Call<bool>(Hash.IS_DISABLED_CONTROL_JUST_PRESSED, 0, 174);
                bool right = Function.Call<bool>(Hash.IS_CONTROL_JUST_PRESSED, 0, 175) || Function.Call<bool>(Hash.IS_DISABLED_CONTROL_JUST_PRESSED, 0, 175);
                if (left || right)
                {
                    _tvChannel = _tvChannel == 0 ? 1 : 0;
                    Function.Call(Hash.SET_TV_CHANNEL, _tvChannel);
                }

                bool cancel = Function.Call<bool>(Hash.IS_CONTROL_JUST_PRESSED, 0, 177) || Function.Call<bool>(Hash.IS_DISABLED_CONTROL_JUST_PRESSED, 0, 177);
                if (cancel || wasInteractPressed()) StopAll();
            }
            catch (Exception ex)
            {
                StopAll();
                CoopLog.WarnThrottled("ApartmentActivities.TickWatchingTv", ex);
            }
        }

        private static bool IsNearAnyProp(Ped me, HashSet<int> models, float radius)
        {
            try
            {
                Prop[] props = World.GetNearbyProps(me.Position, radius);
                for (int i = 0; i < props.Length; i++)
                {
                    Prop pr = props[i];
                    if (pr != null && pr.Exists() && models.Contains(pr.Model.Hash))
                        return true;
                }
            }
            catch (Exception ex) { CoopLog.WarnThrottled("ApartmentActivities.IsNearAnyProp", ex); }
            return false;
        }
    }
}
