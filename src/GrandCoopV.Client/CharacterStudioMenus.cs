using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Windows.Forms;
using GTA;
using GTA.Native;
using GTA.UI;
using GrandCoopV.Core;
using GrandCoopV.Protocol;
using LemonUI;
using LemonUI.Menus;
using RageCoop.Client;
using RageCoop.Client.Scripting;

namespace GrandCoopV.Client
{
    public partial class StoryCoopCharacterStudio
    {
        // ============================================================
        // MENU BUILDING & HELPERS
        // ============================================================
        private int GetCompMaxDraw(int comp)
        {
            Ped me = Game.Player.Character;
            if (me != null && me.Exists() && IsFreemodeModel(me.Model.Hash))
            {
                int n = Function.Call<int>(Hash.GET_NUMBER_OF_PED_DRAWABLE_VARIATIONS, me.Handle, comp);
                if (n > 0) return n - 1;
            }
            return 100;
        }

        private int GetCompMaxTex(int comp, int draw)
        {
            Ped me = Game.Player.Character;
            if (me != null && me.Exists() && IsFreemodeModel(me.Model.Hash))
            {
                int n = Function.Call<int>(Hash.GET_NUMBER_OF_PED_TEXTURE_VARIATIONS, me.Handle, comp, draw);
                if (n > 0) return n - 1;
            }
            return 15;
        }

        private int GetPropMaxDraw(int slot)
        {
            Ped me = Game.Player.Character;
            if (me != null && me.Exists() && IsFreemodeModel(me.Model.Hash))
            {
                int n = Function.Call<int>(Hash.GET_NUMBER_OF_PED_PROP_DRAWABLE_VARIATIONS, me.Handle, slot);
                if (n > 0) return n - 1;
            }
            return 60;
        }

        private int GetPropMaxTex(int slot, int draw)
        {
            if (draw < 0) return 0;
            Ped me = Game.Player.Character;
            if (me != null && me.Exists() && IsFreemodeModel(me.Model.Hash))
            {
                int n = Function.Call<int>(Hash.GET_NUMBER_OF_PED_PROP_TEXTURE_VARIATIONS, me.Handle, slot, draw);
                if (n > 0) return n - 1;
            }
            return 15;
        }

        private void StepComponent(int comp, int delta, bool isTexture)
        {
            if (!_profile.Enabled)
            {
                RememberCurrentStoryPed();
                _profile.Enabled = true;
            }

            if (!isTexture)
            {
                int maxD = GetCompMaxDraw(comp);
                _profile.CompDraw[comp] = Wrap(_profile.CompDraw[comp] + delta, 0, maxD);
                _profile.CompTex[comp] = 0;
            }
            else
            {
                int maxT = GetCompMaxTex(comp, _profile.CompDraw[comp]);
                _profile.CompTex[comp] = Wrap(_profile.CompTex[comp] + delta, 0, maxT);
            }
            MarkModifiedAndApply(false);
        }

        private void StepProp(int slot, int delta, bool isTexture)
        {
            if (!_profile.Enabled)
            {
                RememberCurrentStoryPed();
                _profile.Enabled = true;
            }

            if (!isTexture)
            {
                int maxD = GetPropMaxDraw(slot);
                _profile.PropDraw[slot] = Wrap(_profile.PropDraw[slot] + delta, -1, maxD);
                _profile.PropTex[slot] = 0;
            }
            else
            {
                if (_profile.PropDraw[slot] < 0) return;
                int maxT = GetPropMaxTex(slot, _profile.PropDraw[slot]);
                _profile.PropTex[slot] = Wrap(_profile.PropTex[slot] + delta, 0, maxT);
            }
            MarkModifiedAndApply(false);
        }

        // ============================================================
        // LEMONUI CHARACTER & SWAG STUDIO (F6)
        // ============================================================
        private void EnsureStudioMenusInitialized()
        {
            if (_studioPool != null) return;

            _studioPool = new ObjectPool();
            _studioMain = CreateStudioMenu("GTA ONLINE FREEMODE & SWAG", "Customize your persistent GTA Online character — saved per username on the server!");
            _studioMain.Closed += (s, e) =>
            {
                if (_dirty) SaveAndSyncProfile(true);
            };
            _outfitSlotsMenu = CreateStudioMenu("SAVED OUTFIT SLOTS", "Save & equip up to 8 custom outfits (preserves your face & hair)");
            _presetsMenu = CreateStudioMenu("SWAG PRESETS", "One-click complete GTA Online outfits & styles");
            _faceMenu = CreateStudioMenu("FACE, HERITAGE & HAIR", "Customize parents, blend, hair, eyes & grooming");
            _clothingMenu = CreateStudioMenu("CLOTHING & OUTFITS", "Jackets, shirts, torso, pants & shoes");
            _gearMenu = CreateStudioMenu("GEAR & ACCESSORIES", "Masks, chains/ties, body armor & bags");
            _propsMenu = CreateStudioMenu("PROPS & JEWELRY", "Hats, glasses, earrings, watches & bracelets");

            LoadSavedOutfitSlotsFromDisk();
            PopulateStudioMainMenu();
            PopulateSavedOutfitSlotsMenu();
            PopulateStudioPresetsAndFaceMenus();
            PopulateStudioWardrobeMenus();

            _studioPool.Add(_studioMain);
            _studioPool.Add(_outfitSlotsMenu);
            _studioPool.Add(_presetsMenu);
            _studioPool.Add(_faceMenu);
            _studioPool.Add(_clothingMenu);
            _studioPool.Add(_gearMenu);
            _studioPool.Add(_propsMenu);

            SyncStudioUiFromProfile();
        }

        private static NativeMenu CreateStudioMenu(string subtitle, string description)
        {
            return new NativeMenu("CHARACTER STUDIO", subtitle, description)
            {
                MouseBehavior = MenuMouseBehavior.Movement,
                RotateCamera = true,
                CloseOnInvalidClick = false
            };
        }

        private void PopulateStudioMainMenu()
        {
            _uiEnabledChk = new NativeCheckboxItem(
                "Use Custom Online Character",
                "Toggle between your custom GTA Online Freemode character and a Story Protagonist.",
                _profile.Enabled
            );
            _uiEnabledChk.CheckboxChanged += (s, e) =>
            {
                if (_syncingStudioUi) return;
                if (!_profile.Enabled && _uiEnabledChk.Checked) RememberCurrentStoryPed();
                _profile.Enabled = _uiEnabledChk.Checked;
                MarkModifiedAndApply(true);
            };
            _studioMain.Add(_uiEnabledChk);

            _uiGenderList = new NativeListItem<string>("Gender", "Choose Male (mp_m_freemode_01) or Female (mp_f_freemode_01).", "Male", "Female");
            _uiGenderList.ItemChanged += (s, e) =>
            {
                if (_syncingStudioUi) return;
                int newG = _uiGenderList.SelectedIndex;
                if (newG != _profile.Gender)
                {
                    if (!_profile.Enabled) RememberCurrentStoryPed();
                    _profile.Enabled = true;
                    _profile.Gender = newG;
                    ApplyPreset(0, "Street Boss");
                    SyncStudioUiFromProfile();
                }
            };
            _studioMain.Add(_uiGenderList);

            _uiVoiceList = new NativeListItem<string>(
                "Character Voice",
                "Voice for co-op banter & reactions. Scroll to preview; press Enter to hear another sample line.",
                GrandCoopV.Core.PartnerBanterCatalog.GetVoiceDisplayNames());
            _uiVoiceList.ItemChanged += (s, e) =>
            {
                if (_syncingStudioUi) return;
                _profile.Voice = Clamp(_uiVoiceList.SelectedIndex, 0, GrandCoopV.Core.PartnerBanterCatalog.MaxVoiceIndex);
                PersistLocalVoicePreference(_profile.Voice);
                UpdateSharedFreemodeFlags();
                PreviewSelectedVoice();
                MarkModifiedAndApply(false);
            };
            _uiVoiceList.Activated += (s, e) => PreviewSelectedVoice();
            _studioMain.Add(_uiVoiceList);

            _uiStoryPedList = new NativeListItem<string>("Story Protagonist Fallback", "Character used whenever Custom Online Character is turned OFF.", StoryPedNames);
            _uiStoryPedList.ItemChanged += (s, e) =>
            {
                if (_syncingStudioUi) return;
                _profile.StoryPed = _uiStoryPedList.SelectedIndex;
                if (!_profile.Enabled) MarkModifiedAndApply(true);
            };
            _studioMain.Add(_uiStoryPedList);

            _studioMain.AddSubMenu(_outfitSlotsMenu, ">>>");
            _studioMain.AddSubMenu(_presetsMenu, ">>>");
            _studioMain.AddSubMenu(_faceMenu, ">>>");
            _studioMain.AddSubMenu(_clothingMenu, ">>>");
            _studioMain.AddSubMenu(_gearMenu, ">>>");
            _studioMain.AddSubMenu(_propsMenu, ">>>");

            NativeItem itemSave = new NativeItem("Save & Sync Profile Now", "Saves your look permanently to your server profile and broadcasts it to all players.");
            itemSave.Activated += (s, e) => SaveAndSyncProfile(true);
            _studioMain.Add(itemSave);
        }

        private void PreviewSelectedVoice()
        {
            Ped me = Game.Player.Character;
            if (me == null || !me.Exists() || me.IsDead) return;
            int resolved = GrandCoopV.Core.PartnerBanterCatalog.ResolveVoiceIndex(unchecked((uint)me.Model.Hash), _profile.Voice);
            Function.Call(Hash.STOP_CURRENT_PLAYING_AMBIENT_SPEECH, me.Handle);
            if (GrandCoopV.Core.PartnerBanterCatalog.IsMutedVoice(resolved)) return;

            string[] samples = { "GENERIC_HOWS_IT_GOING", "CHAT_STATE", "GENERIC_HI", "GENERIC_INSULT_MED" };
            string speech = samples[_voicePreviewCycle % samples.Length];
            _voicePreviewCycle++;
            string voiceName = GrandCoopV.Core.PartnerBanterCatalog.ResolveVoiceName(resolved);
            if (!string.IsNullOrEmpty(voiceName))
            {
                Function.Call(Hash.PLAY_PED_AMBIENT_SPEECH_WITH_VOICE_NATIVE, me.Handle, speech, voiceName, "SPEECH_PARAMS_FORCE_NORMAL_CLEAR", 0);
            }
            else
            {
                Function.Call(Hash.PLAY_PED_AMBIENT_SPEECH_NATIVE, me.Handle, speech, "SPEECH_PARAMS_FORCE_NORMAL_CLEAR", 0);
            }
        }

        private static string GetOutfitSlotsFilePath()
        {
            string dir = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "GrandCoopV");
            return System.IO.Path.Combine(dir, "outfit_slots.txt");
        }

        private static string GetVoicePreferenceFilePath()
        {
            string dir = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "GrandCoopV");
            return System.IO.Path.Combine(dir, "voice_pref.txt");
        }

        private bool TryLoadLocalVoicePreference(out int voiceIndex)
        {
            voiceIndex = 0;
            try
            {
                string path = GetVoicePreferenceFilePath();
                if (!System.IO.File.Exists(path)) return false;
                return ProfileStorage.TryParseVoicePreference(
                    System.IO.File.ReadAllText(path),
                    GrandCoopV.Core.PartnerBanterCatalog.MaxVoiceIndex,
                    out voiceIndex);
            }
            catch (Exception ex)
            {
                CoopLog.WarnThrottled("StoryCoopCharacterStudio.LoadVoicePref", ex);
                return false;
            }
        }

        private void PersistLocalVoicePreference(int voiceIndex)
        {
            try
            {
                string path = GetVoicePreferenceFilePath();
                string dir = System.IO.Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(dir)) System.IO.Directory.CreateDirectory(dir);
                System.IO.File.WriteAllText(
                    path,
                    ProfileStorage.SerializeVoicePreference(voiceIndex, GrandCoopV.Core.PartnerBanterCatalog.MaxVoiceIndex));
            }
            catch (Exception ex) { CoopLog.WarnThrottled("StoryCoopCharacterStudio.SaveVoicePref", ex); }
        }

        private void ApplyPersistedVoicePreference()
        {
            if (_profile == null) return;
            if (TryLoadLocalVoicePreference(out int localVoice))
            {
                if (_profile.Voice != localVoice)
                {
                    _profile.Voice = localVoice;
                    _dirty = true;
                }
            }
            else if (_profile.Voice > 0)
            {
                PersistLocalVoicePreference(_profile.Voice);
            }
        }

        private void LoadSavedOutfitSlotsFromDisk()
        {
            _savedOutfitSlots.Clear();
            _autoSwitchProtagOutfits = false;
            try
            {
                string path = GetOutfitSlotsFilePath();
                if (!System.IO.File.Exists(path)) return;
                Dictionary<int, SavedOutfitSlot> loaded = SavedOutfitSlotStore.Deserialize(System.IO.File.ReadAllText(path), out bool autoSwitch);
                _autoSwitchProtagOutfits = autoSwitch;
                foreach (KeyValuePair<int, SavedOutfitSlot> kv in loaded) _savedOutfitSlots[kv.Key] = kv.Value;
            }
            catch (Exception ex) { CoopLog.WarnThrottled("StoryCoopCharacterStudio.LoadOutfitSlots", ex); }
        }

        private void PersistSavedOutfitSlotsToDisk()
        {
            try
            {
                string path = GetOutfitSlotsFilePath();
                string dir = System.IO.Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(dir)) System.IO.Directory.CreateDirectory(dir);
                System.IO.File.WriteAllText(path, SavedOutfitSlotStore.Serialize(_savedOutfitSlots, _autoSwitchProtagOutfits));
            }
            catch (Exception ex) { CoopLog.WarnThrottled("StoryCoopCharacterStudio.SaveOutfitSlots", ex); }
        }

        private void PopulateSavedOutfitSlotsMenu()
        {
            _uiOutfitSlotItems.Clear();
            _uiAutoProtagOutfitsChk = new NativeCheckboxItem(
                "Auto-Switch Slots 1-3 With Host",
                "Automatically equip Slot 1 (Michael), Slot 2 (Franklin), or Slot 3 (Trevor) when Host switches protagonist.",
                _autoSwitchProtagOutfits
            );
            _uiAutoProtagOutfitsChk.CheckboxChanged += (s, e) =>
            {
                if (_syncingStudioUi) return;
                _autoSwitchProtagOutfits = _uiAutoProtagOutfitsChk.Checked;
                _lastAutoProtagSlot = 0;
                PersistSavedOutfitSlotsToDisk();
                RefreshOutfitSlotTitles();
                Notification.PostTicker(_autoSwitchProtagOutfits
                    ? "~g~Outfit Auto-Switch:~w~ ON (1=Michael, 2=Franklin, 3=Trevor)."
                    : "~y~Outfit Auto-Switch:~w~ OFF.", false);
            };
            _outfitSlotsMenu.Add(_uiAutoProtagOutfitsChk);

            for (int slot = 1; slot <= SavedOutfitSlot.MaxSlots; slot++)
            {
                int slotNum = slot;
                var item = new NativeListItem<string>(FormatOutfitSlotTitle(slotNum), "Left/Right picks action (Equip / Save Current / Clear), Enter runs it.", "Equip", "Save Current", "Clear");
                item.Activated += (s, e) => HandleOutfitSlotAction(slotNum, item.SelectedIndex);
                _uiOutfitSlotItems[slotNum] = item;
                _outfitSlotsMenu.Add(item);
            }
        }

        private void RefreshOutfitSlotTitles()
        {
            foreach (KeyValuePair<int, NativeListItem<string>> kv in _uiOutfitSlotItems)
            {
                if (kv.Value != null) kv.Value.Title = FormatOutfitSlotTitle(kv.Key);
            }
        }

        private string FormatOutfitSlotTitle(int slot)
        {
            string protag = _autoSwitchProtagOutfits ? SavedOutfitSlotStore.GetProtagonistLabelForSlot(slot) : null;
            string prefix = protag != null ? ("Slot " + slot + " (" + protag + ")") : ("Outfit Slot " + slot);
            return _savedOutfitSlots.ContainsKey(slot) ? (prefix + " [Saved]") : (prefix + " (Empty)");
        }

        private void HandleOutfitSlotAction(int slot, int actionIdx)
        {
            if (actionIdx == 0)
            {
                if (!_savedOutfitSlots.TryGetValue(slot, out SavedOutfitSlot saved) || saved == null)
                {
                    Notification.PostTicker("~y~Outfit Slot " + slot + ":~w~ Empty — pick 'Save Current' first.", false);
                    return;
                }
                EnsureOnlineEnabled();
                saved.ApplyTo(_profile.CompDraw, _profile.CompTex, _profile.PropDraw, _profile.PropTex);
                MarkModifiedAndApply(true);
                SyncStudioUiFromProfile();
                Notification.PostTicker("~g~Outfit Slot " + slot + ":~w~ Equipped & synced!", false);
            }
            else if (actionIdx == 1)
            {
                _savedOutfitSlots[slot] = SavedOutfitSlot.Capture(slot, _profile.Gender, _profile.CompDraw, _profile.CompTex, _profile.PropDraw, _profile.PropTex);
                PersistSavedOutfitSlotsToDisk();
                if (_uiOutfitSlotItems.TryGetValue(slot, out NativeListItem<string> it)) it.Title = FormatOutfitSlotTitle(slot);
                Notification.PostTicker("~g~Outfit Slot " + slot + ":~w~ Saved current outfit!", false);
            }
            else if (actionIdx == 2)
            {
                _savedOutfitSlots.Remove(slot);
                PersistSavedOutfitSlotsToDisk();
                if (_uiOutfitSlotItems.TryGetValue(slot, out NativeListItem<string> it)) it.Title = FormatOutfitSlotTitle(slot);
                Notification.PostTicker("~y~Outfit Slot " + slot + ":~w~ Cleared.", false);
            }
        }

        private void PopulateStudioPresetsAndFaceMenus()
        {
            AddPresetButton("Street Boss", "Hoodie/bomber, chains, shades, cap & sneakers.", 0);
            AddPresetButton("High Roller Suit", "Sharp tailored suit jacket, dress shirt/tie, slacks, watch & shades.", 1);
            AddPresetButton("Tactical Heist", "Armored vest, combat pants, gloves, heist mask & tactical boots.", 2);
            AddPresetButton("Biker Outlaw", "Leather jacket, denim jeans, boots, shades & outlaw style.", 3);
            AddPresetButton("Beach Casual", "Open shirt/tee, shorts, shades & laid-back kicks.", 4);

            NativeItem itemRand = new NativeItem("~y~Randomize Look!", "Generates a fresh random GTA Online heritage, hair, colors & outfit.");
            itemRand.Activated += (s, e) =>
            {
                RandomizeLook();
                SyncStudioUiFromProfile();
            };
            _presetsMenu.Add(itemRand);

            _uiFatherList = new NativeListItem<string>("Father Heritage", "Paternal facial structure & skin genetics.", ParentNames);
            _uiFatherList.ItemChanged += (s, e) => { if (_syncingStudioUi) return; EnsureOnlineEnabled(); _profile.Father = _uiFatherList.SelectedIndex; MarkModifiedAndApply(false); };
            _faceMenu.Add(_uiFatherList);

            _uiMotherList = new NativeListItem<string>("Mother Heritage", "Maternal facial structure & skin genetics.", ParentNames);
            _uiMotherList.ItemChanged += (s, e) => { if (_syncingStudioUi) return; EnsureOnlineEnabled(); _profile.Mother = _uiMotherList.SelectedIndex; MarkModifiedAndApply(false); };
            _faceMenu.Add(_uiMotherList);

            _uiShapeMix = AddStudioSlider(_faceMenu, "Face Shape Blend", "0% = Father, 100% = Mother.", 100, _profile.ShapeMix, 5, v => { _profile.ShapeMix = v; MarkModifiedAndApply(false); });
            _uiSkinMix = AddStudioSlider(_faceMenu, "Skin Tone Blend", "0% = Father, 100% = Mother.", 100, _profile.SkinMix, 5, v => { _profile.SkinMix = v; MarkModifiedAndApply(false); });
            _uiHairDraw = AddStudioSlider(_faceMenu, "Hair Style", "Cycle through GTA Online hairstyles.", 80, _profile.HairDrawable, 1, v => { _profile.HairDrawable = v; MarkModifiedAndApply(false); });
            _uiHairCol = AddStudioSlider(_faceMenu, "Hair Color", "Primary hair color (0-63).", 63, _profile.HairColor, 1, v => { _profile.HairColor = v; MarkModifiedAndApply(false); });
            _uiHairHi = AddStudioSlider(_faceMenu, "Hair Highlight", "Secondary highlight color (0-63).", 63, _profile.HairHighlight, 1, v => { _profile.HairHighlight = v; MarkModifiedAndApply(false); });

            _uiEyeCol = new NativeListItem<string>("Eye Color", "Choose eye lens color.", EyeColorNames);
            _uiEyeCol.ItemChanged += (s, e) => { if (_syncingStudioUi) return; EnsureOnlineEnabled(); _profile.EyeColor = _uiEyeCol.SelectedIndex; MarkModifiedAndApply(false); };
            _faceMenu.Add(_uiEyeCol);

            _uiBeard = AddStudioSlider(_faceMenu, "Beard / Facial Hair", "0 = None, 1-29 = Beard styles.", 29, _profile.Beard + 1, 1, v => { _profile.Beard = v - 1; MarkModifiedAndApply(false); });
            _uiBeardCol = AddStudioSlider(_faceMenu, "Beard Color", "Facial hair tint (0-63).", 63, _profile.BeardColor, 1, v => { _profile.BeardColor = v; MarkModifiedAndApply(false); });
            _uiEyebrows = AddStudioSlider(_faceMenu, "Eyebrows", "Eyebrow shape (0-33).", 33, _profile.Eyebrows, 1, v => { _profile.Eyebrows = v; MarkModifiedAndApply(false); });
            _uiEyebrowCol = AddStudioSlider(_faceMenu, "Eyebrow Color", "Eyebrow tint (0-63).", 63, _profile.EyebrowColor, 1, v => { _profile.EyebrowColor = v; MarkModifiedAndApply(false); });
            _uiMakeup = AddStudioSlider(_faceMenu, "Makeup", "0 = None, 1-75 = Face makeup.", 75, _profile.Makeup + 1, 1, v => { _profile.Makeup = v - 1; MarkModifiedAndApply(false); });
            _uiLipstick = AddStudioSlider(_faceMenu, "Lipstick", "0 = None, 1-10 = Lipstick styles.", 10, _profile.Lipstick + 1, 1, v => { _profile.Lipstick = v - 1; MarkModifiedAndApply(false); });
            _uiLipstickCol = AddStudioSlider(_faceMenu, "Lipstick Color", "Lipstick color (0-63).", 63, _profile.LipstickColor, 1, v => { _profile.LipstickColor = v; MarkModifiedAndApply(false); });
        }

        private void PopulateStudioWardrobeMenus()
        {
            AddComponentSliders(_clothingMenu, 11, "Jacket / Top", "Outerwear, hoodies, suits, jackets & shirts.");
            AddComponentSliders(_clothingMenu, 8, "Undershirt", "Inner shirt, tee, or dress shirt (use 15 for clean fit).");
            AddComponentSliders(_clothingMenu, 3, "Arms / Torso", "Adjust sleeves & gloves so arms never clip.");
            AddComponentSliders(_clothingMenu, 4, "Pants / Legs", "Jeans, slacks, cargos, tactical pants or shorts.");
            AddComponentSliders(_clothingMenu, 6, "Shoes", "Sneakers, boots, dress shoes & sandals.");

            AddComponentSliders(_gearMenu, 1, "Mask", "0 = None, or ski/heist/tactical masks.");
            AddComponentSliders(_gearMenu, 7, "Chains / Ties", "Necklaces, gold chains, scarves & ties.");
            AddComponentSliders(_gearMenu, 9, "Body Armor / Vest", "Tactical vests & ballistic armor.");
            AddComponentSliders(_gearMenu, 5, "Bag / Parachute", "Heist duffle bags & backpacks.");

            AddPropSliders(_propsMenu, 0, "Hat / Helmet", "0 = None; caps, beanies, helmets & fedoras.");
            AddPropSliders(_propsMenu, 1, "Glasses", "0 = None; aviators, shades & frames.");
            AddPropSliders(_propsMenu, 2, "Earrings", "0 = None; studs & ear accessories.");
            AddPropSliders(_propsMenu, 6, "Watch", "0 = None; gold, silver & sport watches.");
            AddPropSliders(_propsMenu, 7, "Bracelet", "0 = None; wrist cuffs & chains.");
        }

        private void EnsureOnlineEnabled()
        {
            if (!_profile.Enabled)
            {
                RememberCurrentStoryPed();
                _profile.Enabled = true;
                if (_uiEnabledChk != null)
                {
                    _syncingStudioUi = true;
                    _uiEnabledChk.Checked = true;
                    _syncingStudioUi = false;
                }
            }
        }

        private void AddPresetButton(string name, string desc, int idx)
        {
            NativeItem item = new NativeItem(name, desc);
            item.Activated += (s, e) =>
            {
                ApplyPreset(idx, name);
                SyncStudioUiFromProfile();
            };
            _presetsMenu.Add(item);
        }

        private NativeSliderItem AddStudioSlider(NativeMenu menu, string title, string desc, int max, int val, int step, Action<int> onChanged)
        {
            int safeMax = Math.Max(1, max);
            int safeVal = Clamp(val, 0, safeMax);
            NativeSliderItem sl = new NativeSliderItem(title, desc, safeMax, safeVal) { Multiplier = step };
            sl.AltTitle = safeVal.ToString(CultureInfo.InvariantCulture);
            sl.ValueChanged += (s, e) =>
            {
                sl.AltTitle = sl.Value.ToString(CultureInfo.InvariantCulture);
                if (_syncingStudioUi) return;
                EnsureOnlineEnabled();
                onChanged(sl.Value);
            };
            menu.Add(sl);
            return sl;
        }

        private void AddComponentSliders(NativeMenu menu, int comp, string name, string desc)
        {
            NativeSliderItem drawSl = new NativeSliderItem(name + " (Style)", desc, Math.Max(1, GetCompMaxDraw(comp)), Clamp(_profile.CompDraw[comp], 0, 100));
            NativeSliderItem texSl = new NativeSliderItem(name + " (Color)", "Color/texture variant for " + name + ".", 15, Clamp(_profile.CompTex[comp], 0, 15));

            drawSl.ValueChanged += (s, e) =>
            {
                drawSl.AltTitle = drawSl.Value.ToString(CultureInfo.InvariantCulture);
                if (_syncingStudioUi) return;
                EnsureOnlineEnabled();
                _profile.CompDraw[comp] = drawSl.Value;
                _profile.CompTex[comp] = 0;
                int maxT = Math.Max(1, GetCompMaxTex(comp, drawSl.Value));
                _syncingStudioUi = true;
                texSl.Maximum = maxT;
                texSl.Value = 0;
                texSl.AltTitle = "0";
                _syncingStudioUi = false;
                MarkModifiedAndApply(false);
            };
            texSl.ValueChanged += (s, e) =>
            {
                texSl.AltTitle = texSl.Value.ToString(CultureInfo.InvariantCulture);
                if (_syncingStudioUi) return;
                EnsureOnlineEnabled();
                _profile.CompTex[comp] = texSl.Value;
                MarkModifiedAndApply(false);
            };

            menu.Add(drawSl);
            menu.Add(texSl);
            _uiCompDraw[comp] = drawSl;
            _uiCompTex[comp] = texSl;
        }

        private void AddPropSliders(NativeMenu menu, int slot, string name, string desc)
        {
            NativeSliderItem drawSl = new NativeSliderItem(name + " (Style)", desc, Math.Max(1, GetPropMaxDraw(slot) + 1), Clamp(_profile.PropDraw[slot] + 1, 0, 60));
            NativeSliderItem texSl = new NativeSliderItem(name + " (Color)", "Color/texture variant for " + name + ".", 15, Clamp(_profile.PropTex[slot], 0, 15));

            drawSl.ValueChanged += (s, e) =>
            {
                int realVal = drawSl.Value - 1;
                drawSl.AltTitle = realVal < 0 ? "None" : realVal.ToString(CultureInfo.InvariantCulture);
                if (_syncingStudioUi) return;
                EnsureOnlineEnabled();
                _profile.PropDraw[slot] = realVal;
                _profile.PropTex[slot] = 0;
                int maxT = Math.Max(1, GetPropMaxTex(slot, realVal));
                _syncingStudioUi = true;
                texSl.Maximum = maxT;
                texSl.Value = 0;
                texSl.AltTitle = "0";
                _syncingStudioUi = false;
                MarkModifiedAndApply(false);
            };
            texSl.ValueChanged += (s, e) =>
            {
                texSl.AltTitle = texSl.Value.ToString(CultureInfo.InvariantCulture);
                if (_syncingStudioUi) return;
                EnsureOnlineEnabled();
                if (_profile.PropDraw[slot] < 0) return;
                _profile.PropTex[slot] = texSl.Value;
                MarkModifiedAndApply(false);
            };

            menu.Add(drawSl);
            menu.Add(texSl);
            _uiPropDraw[slot] = drawSl;
            _uiPropTex[slot] = texSl;
        }

        private void SyncStudioUiFromProfile()
        {
            if (_studioPool == null) return;
            _syncingStudioUi = true;
            try
            {
                if (_uiEnabledChk != null) _uiEnabledChk.Checked = _profile.Enabled;
                if (_uiAutoProtagOutfitsChk != null) _uiAutoProtagOutfitsChk.Checked = _autoSwitchProtagOutfits;
                if (_uiGenderList != null) _uiGenderList.SelectedIndex = Clamp(_profile.Gender, 0, 1);
                if (_uiVoiceList != null) _uiVoiceList.SelectedIndex = Clamp(_profile.Voice, 0, GrandCoopV.Core.PartnerBanterCatalog.MaxVoiceIndex);
                if (_uiStoryPedList != null) _uiStoryPedList.SelectedIndex = Clamp(_profile.StoryPed, 0, StoryPedNames.Length - 1);
                if (_uiFatherList != null) _uiFatherList.SelectedIndex = Clamp(_profile.Father, 0, ParentNames.Length - 1);
                if (_uiMotherList != null) _uiMotherList.SelectedIndex = Clamp(_profile.Mother, 0, ParentNames.Length - 1);

                SetSliderSafe(_uiShapeMix, 100, _profile.ShapeMix, _profile.ShapeMix + "%");
                SetSliderSafe(_uiSkinMix, 100, _profile.SkinMix, _profile.SkinMix + "%");
                int maxHair = Math.Max(1, GetCompMaxDraw(2));
                SetSliderSafe(_uiHairDraw, maxHair, _profile.HairDrawable, _profile.HairDrawable.ToString(CultureInfo.InvariantCulture));
                SetSliderSafe(_uiHairCol, 63, _profile.HairColor, _profile.HairColor.ToString(CultureInfo.InvariantCulture));
                SetSliderSafe(_uiHairHi, 63, _profile.HairHighlight, _profile.HairHighlight.ToString(CultureInfo.InvariantCulture));
                if (_uiEyeCol != null) _uiEyeCol.SelectedIndex = Clamp(_profile.EyeColor, 0, EyeColorNames.Length - 1);
                SetSliderSafe(_uiBeard, 29, _profile.Beard + 1, _profile.Beard < 0 ? "None" : _profile.Beard.ToString(CultureInfo.InvariantCulture));
                SetSliderSafe(_uiBeardCol, 63, _profile.BeardColor, _profile.BeardColor.ToString(CultureInfo.InvariantCulture));
                SetSliderSafe(_uiEyebrows, 33, _profile.Eyebrows, _profile.Eyebrows.ToString(CultureInfo.InvariantCulture));
                SetSliderSafe(_uiEyebrowCol, 63, _profile.EyebrowColor, _profile.EyebrowColor.ToString(CultureInfo.InvariantCulture));
                SetSliderSafe(_uiMakeup, 75, _profile.Makeup + 1, _profile.Makeup < 0 ? "None" : _profile.Makeup.ToString(CultureInfo.InvariantCulture));
                SetSliderSafe(_uiLipstick, 10, _profile.Lipstick + 1, _profile.Lipstick < 0 ? "None" : _profile.Lipstick.ToString(CultureInfo.InvariantCulture));
                SetSliderSafe(_uiLipstickCol, 63, _profile.LipstickColor, _profile.LipstickColor.ToString(CultureInfo.InvariantCulture));

                foreach (KeyValuePair<int, NativeSliderItem> kv in _uiCompDraw)
                {
                    int c = kv.Key;
                    int maxD = Math.Max(1, GetCompMaxDraw(c));
                    SetSliderSafe(kv.Value, maxD, _profile.CompDraw[c], _profile.CompDraw[c].ToString(CultureInfo.InvariantCulture));
                    NativeSliderItem tSl;
                    if (_uiCompTex.TryGetValue(c, out tSl))
                    {
                        int maxT = Math.Max(1, GetCompMaxTex(c, _profile.CompDraw[c]));
                        SetSliderSafe(tSl, maxT, _profile.CompTex[c], _profile.CompTex[c].ToString(CultureInfo.InvariantCulture));
                    }
                }

                foreach (KeyValuePair<int, NativeSliderItem> kv in _uiPropDraw)
                {
                    int slot = kv.Key;
                    int maxD = Math.Max(1, GetPropMaxDraw(slot) + 1);
                    int v = _profile.PropDraw[slot];
                    SetSliderSafe(kv.Value, maxD, v + 1, v < 0 ? "None" : v.ToString(CultureInfo.InvariantCulture));
                    NativeSliderItem tSl;
                    if (_uiPropTex.TryGetValue(slot, out tSl))
                    {
                        int maxT = Math.Max(1, GetPropMaxTex(slot, v));
                        SetSliderSafe(tSl, maxT, _profile.PropTex[slot], _profile.PropTex[slot].ToString(CultureInfo.InvariantCulture));
                    }
                }
            }
            catch (Exception coopEx) { CoopLog.WarnThrottled("StoryCoopCharacterStudio.SyncStudioUiFromProfile", coopEx); }
            finally
            {
                _syncingStudioUi = false;
            }
        }

        private static void SetSliderSafe(NativeSliderItem sl, int max, int val, string alt)
        {
            if (sl == null) return;
            sl.Maximum = Math.Max(1, max);
            sl.Value = Clamp(val, 0, sl.Maximum);
            sl.AltTitle = alt;
        }

        private void OnKeyDown(object sender, KeyEventArgs e)
        {
            if (!_running || IsSupersededByNewerVersion())
            {
                OnStop();
                return;
            }
            if (API.IsChatFocused) return;

            if (e.KeyCode == Keys.F6)
            {
                if (_isHostRole)
                {
                    if (_studioPool != null) _studioPool.HideAll();
                    Notification.PostTicker("~y~Character Studio:~w~ Mission Host must play as Michael, Franklin, or Trevor so story missions work. Custom Online characters are for Co-op Partners.", false);
                    return;
                }
                EnsureStudioMenusInitialized();
                if (_studioPool.AreAnyVisible)
                {
                    _studioPool.HideAll();
                    if (_dirty) SaveAndSyncProfile(true);
                }
                else
                {
                    RememberCurrentStoryPed();
                    SyncStudioUiFromProfile();
                    _studioMain.Visible = true;
                }
            }
        }

        private static int Clamp(int val, int min, int max)
        {
            if (val < min) return min;
            if (val > max) return max;
            return val;
        }

        private static int Wrap(int val, int min, int max)
        {
            if (max < min) return min;
            int range = max - min + 1;
            int offset = (val - min) % range;
            if (offset < 0) offset += range;
            return min + offset;
        }
    }
}
