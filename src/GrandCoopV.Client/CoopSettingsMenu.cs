using System;
using System.Collections.Generic;
using GTA.UI;
using GrandCoopV.Core;
using GrandCoopV.Protocol;
using LemonUI.Menus;

namespace GrandCoopV.Client
{
    internal sealed class CoopSettingsMenu
    {
        private readonly NativeMenu _menu;
        private readonly Action<Action> _run;
        private readonly PartnerMissionDirector _director;
        private readonly Func<bool> _isHost;
        private readonly Func<PlayTogetherController> _participation;
        private readonly Action _copyOutfit;
        private readonly List<Action> _refresh = new List<Action>();
        private bool _refreshing;

        public CoopSettingsMenu(NativeMenu menu, Action<Action> run, PartnerMissionDirector director,
            Func<bool> isHost, Func<PlayTogetherController> participation, Action copyOutfit)
        {
            _menu = menu;
            _run = run;
            _director = director;
            _isHost = isHost;
            _participation = participation;
            _copyOutfit = copyOutfit;
        }

        public void AddToggle(string title, string description, Func<bool> read, Action<bool> write,
            bool hostOnly = false, bool announce = false)
        {
            var item = new NativeCheckboxItem(title, description, read());
            item.CheckboxChanged += (s, e) =>
            {
                if (_refreshing || (hostOnly && !_isHost())) return;
                write(item.Checked);
                if (announce) Notification.PostTicker(title + " = " + (read() ? "~g~ON" : "~r~OFF"), false);
            };
            _menu.Add(item);
            _refresh.Add(() =>
            {
                item.Checked = read();
                item.Enabled = !hostOnly || _isHost();
            });
        }

        public void AddAppearance(Func<bool> readOutfit, Action<bool> writeOutfit, Func<bool> readHud, Action<bool> writeHud)
        {
            AddToggle("Auto-Match Host Outfit", "Mirror outfits when playing the same Story protagonist.",
                readOutfit, writeOutfit, announce: true);
            var copy = new NativeItem("Copy Host Character & Outfit Now", "Switch to Host's character and outfit.");
            copy.Activated += (s, e) => _run(_copyOutfit);
            _menu.Add(copy);
            AddToggle("Buddy Mission HUD", "Show co-op mission information during gameplay.", readHud, writeHud);
        }

        public void AddParticipation()
        {
            var mode = new NativeItem("Mission Participation", "Choose how Partners participate in Story missions.");
            var intensity = new NativeItem("Classic Director Intensity", "Adjust extra enemies and Classic objectives.");
            mode.Activated += (s, e) => _run(() =>
            {
                if (_isHost()) _participation().CycleMode();
                Refresh();
            });
            intensity.Activated += (s, e) => _run(() =>
            {
                if (_isHost() && _participation().ClassicEnabled) _director.CycleIntensity();
                Refresh();
            });
            _menu.Add(mode);
            _menu.Add(intensity);
            _refresh.Add(() =>
            {
                PlayTogetherController participation = _participation();
                mode.AltTitle = participation.ModeLabel;
                mode.Enabled = _isHost();
                intensity.AltTitle = PartnerMissionDirectorPolicy.FormatIntensityLabel(_director.Intensity);
                intensity.Enabled = _isHost() && participation.ClassicEnabled;
            });
        }

        public void Refresh()
        {
            _refreshing = true;
            try
            {
                foreach (Action refresh in _refresh) refresh();
            }
            finally
            {
                _refreshing = false;
            }
        }
    }
}
