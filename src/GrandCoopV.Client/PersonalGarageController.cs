using System;
using System.Collections.Generic;
using GTA;
using GTA.Math;
using GTA.Native;
using GTA.UI;
using GrandCoopV.Core;
using GrandCoopV.Protocol;
using LemonUI;
using LemonUI.Menus;
using RageCoop.Client.Scripting;

namespace GrandCoopV.Client
{
    // Owns Partner's GTA Online-style Personal Apartments, 2/6/10-Car Garages, Saved Modded Cars,
    // and Mechanic delivery — persisted per player on the server without touching Story Mode saves.
    internal sealed class PersonalGarageController
    {
        private enum PropertyLocationMode { Outside = 0, InsideApartment = 1, InsideGarage = 2 }

        private readonly Func<bool> _isRunning;
        private readonly Func<bool> _isHost;
        private readonly Func<bool> _isRoleKnown;
        private readonly Action<int, Action> _requestPurchase;
        private readonly Action _openStudio;

        private PlayerGarageState _state = new PlayerGarageState();
        private bool _requestedFromServer = false;
        private bool _loadedFromServer = false;
        private DateTime _lastReqAt = DateTime.MinValue;
        private int _reqAttempts = 0;

        private PropertyLocationMode _location = PropertyLocationMode.Outside;
        private int _enteredPropertyId = 0;
        private Blip _homeBlip = null;
        private int _homeBlipPropertyId = -1;
        private int _activePersonalVehHandle = 0;
        private Blip _personalVehBlip = null;
        private readonly Dictionary<int, int> _showroomHandleToSlot = new Dictionary<int, int>();
        private bool _pendingInteriorSettle = false;
        private Vector3 _pendingInteriorPos = Vector3.Zero;
        private float _pendingInteriorHeading = 0f;
        private int _pendingInteriorId = 0;
        private bool _pendingInteriorSpawnShowroom = false;
        private DateTime _pendingInteriorStartedAt = DateTime.MinValue;
        private DateTime _interiorShieldUntil = DateTime.MinValue;

        private ObjectPool _pool;
        private NativeMenu _mainMenu;
        private NativeMenu _mechanicMenu;
        private NativeMenu _saveSlotMenu;
        private NativeMenu _deleteCarMenu;
        private NativeMenu _propertiesMenu;
        private NativeMenu _doorMenu;
        private NativeMenu _apartmentMenu;
        private NativeMenu _garageIntMenu;
        private int _doorMenuPropertyId = 0;
        private readonly ApartmentActivities _activities = new ApartmentActivities();

        public PersonalGarageController(
            Func<bool> isRunning,
            Func<bool> isHost,
            Func<bool> isRoleKnown,
            Action<int, Action> requestPurchase,
            Action openStudio)
        {
            _isRunning = isRunning;
            _isHost = isHost;
            _isRoleKnown = isRoleKnown;
            _requestPurchase = requestPurchase;
            _openStudio = openStudio;
        }

        public bool AreAnyMenusVisible => _pool != null && _pool.AreAnyVisible;

        public void HideAllMenus()
        {
            if (_pool != null) _pool.HideAll();
        }

        public void OnGarageLoadReceived(CustomEventReceivedArgs e)
        {
            if (!_isRunning() || e == null || e.Args == null || e.Args.Length < 1) return;
            string raw = e.Args[0] as string ?? string.Empty;

            API.QueueAction(() =>
            {
                if (!_isRunning()) return;
                _loadedFromServer = true;
                _state = PlayerGarageState.Deserialize(raw);
                RefreshHomeBlip();
            });
        }

        public void OpenMainMenu()
        {
            if (!_isRunning()) return;
            EnsureMenusInitialized();
            HideAllMenus();
            RebuildMainMenu();
            _mainMenu.Visible = true;
        }

        public void ResetAndCleanup()
        {
            _activities.StopAll();
            HideAllMenus();
            ClearShowroomVehicles();
            RemoveBlipSafe(ref _homeBlip);
            _homeBlipPropertyId = -1;
            RemoveBlipSafe(ref _personalVehBlip);
            _activePersonalVehHandle = 0;
            _pendingInteriorSettle = false;
            Ped meReset = Game.Player.Character;
            if (meReset != null && meReset.Exists()) meReset.IsPositionFrozen = false;
            _location = PropertyLocationMode.Outside;
            CoopSessionBus.IsInsidePersonalProperty = false;
            _requestedFromServer = false;
            _loadedFromServer = false;
            _reqAttempts = 0;
        }

        public void Tick(DateTime now, bool otherMenuOpen)
        {
            if (!_isRunning() || !API.IsOnServer)
            {
                if (_requestedFromServer || _homeBlip != null) ResetAndCleanup();
                return;
            }

            if (_isRoleKnown() && !_loadedFromServer && _reqAttempts < 8 &&
                (!_requestedFromServer || (now - _lastReqAt).TotalSeconds >= 2.5))
            {
                _requestedFromServer = true;
                _reqAttempts++;
                _lastReqAt = now;
                API.SendCustomEvent(CoopEvents.GarageReq);
            }

            if (_pool != null)
            {
                try { _pool.Process(); }
                catch (Exception ex) { CoopLog.WarnThrottled("PersonalGarageController.ProcessPool", ex); }
            }

            RefreshHomeBlip();
            MaintainPersonalVehicleBlip();

            Ped me = Game.Player.Character;
            bool inCutscene = Function.Call<bool>(Hash.IS_CUTSCENE_ACTIVE) || Function.Call<bool>(Hash.IS_CUTSCENE_PLAYING);
            if (me == null || !me.Exists() || me.IsDead || !Game.Player.IsAlive || inCutscene)
            {
                _activities.StopAll();
                if (_location != PropertyLocationMode.Outside && (me == null || !me.Exists() || me.IsDead))
                {
                    ClearShowroomVehicles();
                    _location = PropertyLocationMode.Outside;
                    CoopSessionBus.IsInsidePersonalProperty = false;
                }
                return;
            }
            _activities.TickActiveEffects();

            if (_interiorShieldUntil != DateTime.MinValue && now >= _interiorShieldUntil)
            {
                _interiorShieldUntil = DateTime.MinValue;
                if (me != null && me.Exists()) me.IsInvincible = false;
            }

            if (_location == PropertyLocationMode.InsideGarage)
            {
                TickPendingInteriorSettle(me, now);
                TickInsideGarage(me, otherMenuOpen);
                return;
            }
            if (_location == PropertyLocationMode.InsideApartment)
            {
                TickPendingInteriorSettle(me, now);
                TickInsideApartment(me, otherMenuOpen);
                return;
            }

            bool isFreeAiming = Function.Call<bool>(Hash.IS_PLAYER_FREE_AIMING, Game.Player.Handle);
            if (!WorldInteractionPolicy.CanShowInteractionPrompt(
                    me.IsDead, inCutscene, otherMenuOpen || AreAnyMenusVisible, API.IsChatFocused, me.IsShooting, isFreeAiming))
            {
                return;
            }

            TickExteriorPropertyPrompts(me);
        }

        private void TickExteriorPropertyPrompts(Ped me)
        {
            Vector3 pos = me.Position;
            bool inVeh = me.IsInVehicle();

            for (int i = 0; i < ApartmentCatalog.Properties.Length; i++)
            {
                ApartmentPropertyDef prop = ApartmentCatalog.Properties[i];
                if (inVeh && !_isHost() && _state.OwnsProperty(prop.Id))
                {
                    float dx = pos.X - prop.DriveX;
                    float dy = pos.Y - prop.DriveY;
                    float dz = pos.Z - prop.DriveZ;
                    if (dx * dx + dy * dy + dz * dz <= 6.5f * 6.5f)
                    {
                        ShowHelp("Press ~INPUT_CONTEXT~ to store vehicle in " + prop.Name + " Garage");
                        if (WasInteractPressed())
                        {
                            StoreCurrentVehicleAtProperty(prop);
                        }
                        return;
                    }
                }
                else if (!inVeh)
                {
                    float dx = pos.X - prop.DoorX;
                    float dy = pos.Y - prop.DoorY;
                    float dz = pos.Z - prop.DoorZ;
                    if (dx * dx + dy * dy + dz * dz <= 3.6f * 3.6f)
                    {
                        bool owned = _state.OwnsProperty(prop.Id);
                        string prompt = _isHost()
                            ? ("Press ~INPUT_CONTEXT~ to visit " + prop.Name)
                            : owned
                                ? ("Press ~INPUT_CONTEXT~ to enter " + prop.Name + " / Garage")
                                : ("Press ~INPUT_CONTEXT~ to view or buy " + prop.Name + " ($" + prop.Price.ToString("N0") + ")");
                        ShowHelp(prompt);
                        if (WasInteractPressed())
                        {
                            OpenPropertyDoorMenu(prop);
                        }
                        return;
                    }
                }
            }
        }

        private void TickInsideApartment(Ped me, bool otherMenuOpen)
        {
            if (API.IsChatFocused) return;
            if (_activities.TickProximityOrTv(me, otherMenuOpen || AreAnyMenusVisible, WasInteractPressed, ShowHelp)) return;
            if (otherMenuOpen || AreAnyMenusVisible) return;
            ShowHelp("Press ~INPUT_CONTEXT~ for Apartment options (Wardrobe, Rest, Bong, TV, Garage, Exit)");
            if (WasInteractPressed())
            {
                EnsureMenusInitialized();
                _apartmentMenu.Visible = true;
            }
        }

        private void TickInsideGarage(Ped me, bool otherMenuOpen)
        {
            // Drive any parked saved car straight out of the garage onto your street driveway!
            if (me.IsInVehicle() && me.CurrentVehicle != null && me.CurrentVehicle.Exists())
            {
                int vh = me.CurrentVehicle.Handle;
                if (_showroomHandleToSlot.TryGetValue(vh, out int slot))
                {
                    ShowHelp("Press ~INPUT_VEH_ACCELERATE~ or ~INPUT_CONTEXT~ to drive out of Garage");
                    bool gas = Function.Call<bool>(Hash.IS_CONTROL_JUST_PRESSED, 0, 71) ||
                               Function.Call<bool>(Hash.IS_DISABLED_CONTROL_JUST_PRESSED, 0, 71);
                    if (gas || WasInteractPressed())
                    {
                        DriveOutSavedCar(slot);
                    }
                    return;
                }
            }

            if (otherMenuOpen || AreAnyMenusVisible || API.IsChatFocused) return;
            ShowHelp("Get in a parked car to drive out, or press ~INPUT_CONTEXT~ for Garage options");
            if (WasInteractPressed())
            {
                EnsureMenusInitialized();
                _garageIntMenu.Visible = true;
            }
        }

        private void EnsureMenusInitialized()
        {
            if (_pool != null) return;
            _pool = new ObjectPool();

            _mainMenu = new NativeMenu("PERSONAL GARAGE", "Co-op Apartments & Saved Cars");
            _mechanicMenu = new NativeMenu("MECHANIC", "Deliver a Saved Personal Vehicle");
            _saveSlotMenu = new NativeMenu("SAVE VEHICLE", "Choose Garage Slot");
            _deleteCarMenu = new NativeMenu("REMOVE VEHICLE", "Free Up a Garage Slot");
            _propertiesMenu = new NativeMenu("DYNASTY 8 CO-OP", "Apartments & Houses");
            _doorMenu = new NativeMenu("PROPERTY", "Apartment & Garage Access");
            _apartmentMenu = new NativeMenu("MY APARTMENT", "Home Activities & Exit");
            _garageIntMenu = new NativeMenu("MY GARAGE", "Garage Options & Exit");

            BuildApartmentInteriorMenu();
            BuildGarageInteriorMenu();

            _pool.Add(_mainMenu);
            _pool.Add(_mechanicMenu);
            _pool.Add(_saveSlotMenu);
            _pool.Add(_deleteCarMenu);
            _pool.Add(_propertiesMenu);
            _pool.Add(_doorMenu);
            _pool.Add(_apartmentMenu);
            _pool.Add(_garageIntMenu);
        }

        private void RebuildMainMenu()
        {
            _mainMenu.Clear();
            ApartmentPropertyDef activeProp = ApartmentCatalog.GetById(_state.ActivePropertyId);
            int cap = _state.GetEffectiveCapacity();

            NativeSubmenuItem mechSub = _mainMenu.AddSubMenu(_mechanicMenu);
            mechSub.Title = "Call Mechanic (Deliver Car)";
            mechSub.Description = "Deliver any saved modded vehicle right to the nearest road.";
            mechSub.AltTitle = _state.Vehicles.Count + "/" + cap;
            mechSub.Activated += (s, a) => RebuildMechanicMenu();

            NativeSubmenuItem saveSub = _mainMenu.AddSubMenu(_saveSlotMenu);
            saveSub.Title = "Save Current Vehicle";
            saveSub.Description = "Save the car you're driving (with all LS Customs mods & paint) to your garage.";
            saveSub.Activated += (s, a) => RebuildSaveSlotMenu();

            NativeSubmenuItem propSub = _mainMenu.AddSubMenu(_propertiesMenu);
            propSub.Title = "Apartments & Houses";
            propSub.Description = "Buy properties, switch active home (" + activeProp.Name + "), or set GPS.";
            propSub.Activated += (s, a) => RebuildPropertiesMenu();

            NativeItem goHome = new NativeItem("Go to My Apartment", "Enter your active home (" + activeProp.Name + ") directly.");
            goHome.Activated += (s, a) =>
            {
                HideAllMenus();
                EnterApartmentInterior(ApartmentCatalog.GetById(_state.ActivePropertyId));
            };
            _mainMenu.Add(goHome);

            NativeItem goGarage = new NativeItem("Go to My Garage", "Walk into your personal garage to inspect or drive your saved cars.");
            goGarage.Activated += (s, a) =>
            {
                HideAllMenus();
                EnterGarageInterior(ApartmentCatalog.GetById(_state.ActivePropertyId));
            };
            _mainMenu.Add(goGarage);

            NativeSubmenuItem delSub = _mainMenu.AddSubMenu(_deleteCarMenu);
            delSub.Title = "Remove Saved Vehicle";
            delSub.Description = "Delete a car from your garage to free up a slot.";
            delSub.Activated += (s, a) => RebuildDeleteCarMenu();
        }

        private void RebuildMechanicMenu()
        {
            _mechanicMenu.Clear();
            if (_state.Vehicles.Count == 0)
            {
                _mechanicMenu.Add(new NativeItem("Garage is empty", "Drive any car and use 'Save Current Vehicle' or drive to your garage!"));
                return;
            }

            for (int i = 0; i < _state.Vehicles.Count; i++)
            {
                SavedGarageVehicle car = _state.Vehicles[i];
                NativeItem item = new NativeItem(
                    "Slot " + (car.Slot + 1) + ": " + car.DisplayName,
                    "Plate: " + car.PlateText + " | Press Enter to deliver nearby.",
                    "Deliver");
                item.Activated += (s, a) =>
                {
                    HideAllMenus();
                    DeliverSavedCarNearPlayer(car);
                };
                _mechanicMenu.Add(item);
            }
        }

        private void RebuildSaveSlotMenu()
        {
            _saveSlotMenu.Clear();
            Ped me = Game.Player.Character;
            Vehicle curVeh = (me != null && me.Exists() && me.IsInVehicle()) ? me.CurrentVehicle : null;
            if (curVeh == null || !curVeh.Exists())
            {
                _saveSlotMenu.Add(new NativeItem("Sit inside a vehicle first", "Get in any car, bike, or truck to save it to your garage."));
                return;
            }

            int cap = _state.GetEffectiveCapacity();
            for (int slot = 0; slot < cap; slot++)
            {
                int capturedSlot = slot;
                SavedGarageVehicle existing = _state.FindBySlot(slot);
                string title = existing == null
                    ? ("Slot " + (slot + 1) + ": [Empty]")
                    : ("Slot " + (slot + 1) + ": Replace " + existing.DisplayName);
                NativeItem item = new NativeItem(title, "Saves exact model, colors, pearlescent, neon, tint, plate & all LS Customs mods.");
                item.Activated += (s, a) =>
                {
                    Ped p = Game.Player.Character;
                    Vehicle v = (p != null && p.Exists() && p.IsInVehicle()) ? p.CurrentVehicle : null;
                    if (v == null || !v.Exists()) return;
                    SavedGarageVehicle saved = PersonalVehicleFactory.CaptureVehicle(v, capturedSlot);
                    if (saved == null) return;
                    _state.UpsertVehicle(saved);
                    CoopSessionBus.RegisterPersonalVehicleHandle?.Invoke(v.Handle);
                    SaveStateToServer();
                    HideAllMenus();
                    Notification.PostTicker("~g~Personal Garage:~w~ Saved ~y~" + saved.DisplayName + "~w~ in Slot " + (capturedSlot + 1) + "!", false);
                };
                _saveSlotMenu.Add(item);
            }
        }

        private void RebuildDeleteCarMenu()
        {
            _deleteCarMenu.Clear();
            if (_state.Vehicles.Count == 0)
            {
                _deleteCarMenu.Add(new NativeItem("No saved vehicles", "Your garage is already empty."));
                return;
            }
            for (int i = 0; i < _state.Vehicles.Count; i++)
            {
                SavedGarageVehicle car = _state.Vehicles[i];
                int capturedSlot = car.Slot;
                NativeItem item = new NativeItem("Remove Slot " + (car.Slot + 1) + ": " + car.DisplayName, "Permanently remove this vehicle from your garage.", "~r~Delete");
                item.Activated += (s, a) =>
                {
                    if (_state.RemoveSlot(capturedSlot))
                    {
                        SaveStateToServer();
                        RebuildDeleteCarMenu();
                        Notification.PostTicker("~y~Personal Garage:~w~ Removed " + car.DisplayName + ".", false);
                    }
                };
                _deleteCarMenu.Add(item);
            }
        }

        private void RebuildPropertiesMenu()
        {
            _propertiesMenu.Clear();
            for (int i = 0; i < ApartmentCatalog.Properties.Length; i++)
            {
                ApartmentPropertyDef prop = ApartmentCatalog.Properties[i];
                bool owned = _state.OwnsProperty(prop.Id);
                bool active = _state.ActivePropertyId == prop.Id;
                string badge = active ? "~g~Active" : (owned ? "~b~Owned" : ("$" + prop.Price.ToString("N0")));
                string desc = prop.Description + (owned ? " Press Enter to set as Active Home & GPS." : " Press Enter to purchase.");

                NativeItem item = new NativeItem(prop.Name, desc, badge);
                item.Activated += (s, a) =>
                {
                    if (_state.OwnsProperty(prop.Id))
                    {
                        _state.ActivePropertyId = prop.Id;
                        SaveStateToServer();
                        RefreshHomeBlip();
                        Function.Call(Hash.SET_NEW_WAYPOINT, prop.DoorX, prop.DoorY);
                        RebuildPropertiesMenu();
                        Notification.PostTicker("~g~Property:~w~ Active home set to ~y~" + prop.Name + "~w~ (GPS marked)!", false);
                    }
                    else
                    {
                        _requestPurchase(prop.Price, () =>
                        {
                            _state.GrantProperty(prop.Id);
                            _state.ActivePropertyId = prop.Id;
                            SaveStateToServer();
                            RefreshHomeBlip();
                            Function.Call(Hash.SET_NEW_WAYPOINT, prop.DoorX, prop.DoorY);
                            RebuildPropertiesMenu();
                            Notification.PostTicker("~g~Dynasty 8:~w~ Purchased ~y~" + prop.Name + "~w~ (" + prop.GarageCapacity + "-Car Garage)!", false);
                        });
                    }
                };
                _propertiesMenu.Add(item);
            }
        }

        private void OpenPropertyDoorMenu(ApartmentPropertyDef prop)
        {
            EnsureMenusInitialized();
            _doorMenuPropertyId = prop.Id;
            _doorMenu.Clear();
            _doorMenu.Name = prop.Name;

            bool owned = _state.OwnsProperty(prop.Id);
            if (owned || _isHost())
            {
                NativeItem enterApt = new NativeItem("Enter Apartment", "Step inside " + prop.Name + ".");
                enterApt.Activated += (s, a) => { HideAllMenus(); EnterApartmentInterior(prop); };
                _doorMenu.Add(enterApt);

                NativeItem enterGar = new NativeItem("Enter Garage (" + prop.GarageCapacity + "-Car)", "Walk into the garage interior.");
                enterGar.Activated += (s, a) => { HideAllMenus(); EnterGarageInterior(prop); };
                _doorMenu.Add(enterGar);

                if (!_isHost())
                {
                    NativeItem manage = new NativeItem("Garage & Mechanic Menu", "Deliver, save, or manage personal vehicles.");
                    manage.Activated += (s, a) => OpenMainMenu();
                    _doorMenu.Add(manage);
                }
            }
            else
            {
                NativeItem buy = new NativeItem("Purchase " + prop.Name, prop.Description, "$" + prop.Price.ToString("N0"));
                buy.Activated += (s, a) => _requestPurchase(prop.Price, () =>
                {
                    _state.GrantProperty(prop.Id);
                    _state.ActivePropertyId = prop.Id;
                    SaveStateToServer();
                    RefreshHomeBlip();
                    HideAllMenus();
                    Notification.PostTicker("~g~Dynasty 8:~w~ Purchased ~y~" + prop.Name + "~w~! Press E again to enter.", false);
                });
                _doorMenu.Add(buy);
            }

            _doorMenu.Visible = true;
        }

        private void BuildApartmentInteriorMenu()
        {
            NativeItem wardrobe = new NativeItem("Wardrobe / Change Outfit", "Open Character Studio to change clothes & look.");
            wardrobe.Activated += (s, a) => { HideAllMenus(); _openStudio?.Invoke(); };
            _apartmentMenu.Add(wardrobe);

            NativeItem rest = new NativeItem("Rest & Recover", "Restore 100% health & clean up.");
            rest.Activated += (s, a) =>
            {
                Ped me = Game.Player.Character;
                if (me != null && me.Exists()) { me.Health = me.MaxHealth; me.ClearBloodDamage(); }
                HideAllMenus();
                Notification.PostTicker("~g~Apartment:~w~ Rested up — health 100% restored!", false);
            };
            _apartmentMenu.Add(rest);

            NativeItem bong = new NativeItem("Hit the Bong", "Smoke from your apartment bong (+50 HP & high FX).");
            bong.Activated += (s, a) =>
            {
                HideAllMenus();
                _activities.SmokeBong(Game.Player.Character);
            };
            _apartmentMenu.Add(bong);

            NativeItem tv = new NativeItem("Watch TV", "Tune into CNT or Weazel News on your apartment TV.");
            tv.Activated += (s, a) =>
            {
                HideAllMenus();
                _activities.StartWatchingTv();
            };
            _apartmentMenu.Add(tv);

            NativeItem drink = new NativeItem("Grab a Drink", "Kick back with a drink in your apartment (+50 HP).");
            drink.Activated += (s, a) =>
            {
                Ped me = Game.Player.Character;
                if (me != null && me.Exists())
                {
                    me.Health = Math.Min(me.MaxHealth, me.Health + 50);
                    CoopWorldInteractions.PlayBriefActionScenario(me, "WORLD_HUMAN_DRINKING", 3000);
                }
                HideAllMenus();
            };
            _apartmentMenu.Add(drink);

            NativeItem toGar = new NativeItem("Go to Garage", "Take the elevator down to your Personal Garage.");
            toGar.Activated += (s, a) =>
            {
                HideAllMenus();
                EnterGarageInterior(ApartmentCatalog.GetById(_enteredPropertyId));
            };
            _apartmentMenu.Add(toGar);

            NativeItem exit = new NativeItem("Exit to Street", "Leave your apartment back to the street door.");
            exit.Activated += (s, a) => { HideAllMenus(); ExitPropertyToStreet(); };
            _apartmentMenu.Add(exit);
        }

        private void BuildGarageInteriorMenu()
        {
            NativeItem toApt = new NativeItem("Go to Apartment", "Take the elevator up to your Apartment.");
            toApt.Activated += (s, a) =>
            {
                HideAllMenus();
                EnterApartmentInterior(ApartmentCatalog.GetById(_enteredPropertyId));
            };
            _garageIntMenu.Add(toApt);

            NativeItem manage = new NativeItem("Manage Saved Cars", "Inspect or remove vehicles from your garage.");
            manage.Activated += (s, a) => OpenMainMenu();
            _garageIntMenu.Add(manage);

            NativeItem exit = new NativeItem("Exit Garage on Foot", "Walk out to the street.");
            exit.Activated += (s, a) => { HideAllMenus(); ExitPropertyToStreet(); };
            _garageIntMenu.Add(exit);
        }

        private void StoreCurrentVehicleAtProperty(ApartmentPropertyDef prop)
        {
            Ped me = Game.Player.Character;
            Vehicle v = (me != null && me.Exists() && me.IsInVehicle()) ? me.CurrentVehicle : null;
            if (v == null || !v.Exists()) return;

            int freeSlot = _state.FindFirstFreeSlot();
            if (freeSlot < 0)
            {
                EnsureMenusInitialized();
                RebuildSaveSlotMenu();
                _saveSlotMenu.Visible = true;
                Notification.PostTicker("~y~Personal Garage:~w~ Garage full — pick a slot to replace.", false);
                return;
            }

            SavedGarageVehicle saved = PersonalVehicleFactory.CaptureVehicle(v, freeSlot);
            if (saved == null) return;
            _state.UpsertVehicle(saved);
            SaveStateToServer();

            // Cleanly delete the street copy before entering garage interior
            int oldHandle = v.Handle;
            me.Task.WarpOutOfVehicle(v);
            if (oldHandle == _activePersonalVehHandle)
            {
                _activePersonalVehHandle = 0;
                RemoveBlipSafe(ref _personalVehBlip);
            }
            if (v.Exists()) v.Delete();

            Notification.PostTicker("~g~Personal Garage:~w~ Stored ~y~" + saved.DisplayName + "~w~ in Slot " + (freeSlot + 1) + "!", false);
            EnterGarageInterior(prop);
        }

        private void EnterApartmentInterior(ApartmentPropertyDef prop)
        {
            Ped me = Game.Player.Character;
            if (me == null || !me.Exists()) return;
            ClearShowroomVehicles();
            _enteredPropertyId = prop.Id;
            _location = PropertyLocationMode.InsideApartment;
            CoopSessionBus.IsInsidePersonalProperty = true;

            BeginInteriorWarp(me, new Vector3(prop.AptIntX, prop.AptIntY, prop.AptIntZ), prop.AptIntHeading, spawnShowroom: false);
            Notification.PostTicker("~g~Property:~w~ Welcome to ~y~" + prop.Name + "~w~!", false);
        }

        private void EnterGarageInterior(ApartmentPropertyDef prop)
        {
            _activities.StopAll();
            Ped me = Game.Player.Character;
            if (me == null || !me.Exists()) return;
            ClearShowroomVehicles();
            _enteredPropertyId = prop.Id;
            _location = PropertyLocationMode.InsideGarage;
            CoopSessionBus.IsInsidePersonalProperty = true;

            BeginInteriorWarp(me, new Vector3(prop.GarIntX, prop.GarIntY, prop.GarIntZ), prop.GarIntHeading, spawnShowroom: true);
            Notification.PostTicker("~g~Personal Garage:~w~ " + _state.Vehicles.Count + "/" + prop.GarageCapacity + " cars parked inside.", false);
        }

        private void ExitPropertyToStreet()
        {
            _activities.StopAll();
            Ped me = Game.Player.Character;
            if (me == null || !me.Exists()) return;
            ApartmentPropertyDef prop = ApartmentCatalog.GetById(_enteredPropertyId);
            ClearShowroomVehicles();
            StopInteriorLoadSceneAndUnpin();
            _pendingInteriorSettle = false;
            me.IsPositionFrozen = false;
            _location = PropertyLocationMode.Outside;
            CoopSessionBus.IsInsidePersonalProperty = false;

            Vector3 dst = new Vector3(prop.DoorX, prop.DoorY, prop.DoorZ);
            Function.Call(Hash.REQUEST_COLLISION_AT_COORD, dst.X, dst.Y, dst.Z);
            me.PositionNoOffset = dst;
            me.Heading = prop.DoorHeading;
            me.Velocity = Vector3.Zero;
        }

        private void DriveOutSavedCar(int slot)
        {
            SavedGarageVehicle car = _state.FindBySlot(slot);
            if (car == null) { ExitPropertyToStreet(); return; }

            Ped me = Game.Player.Character;
            if (me == null || !me.Exists()) return;

            ApartmentPropertyDef prop = ApartmentCatalog.GetById(_enteredPropertyId);
            ClearShowroomVehicles();
            StopInteriorLoadSceneAndUnpin();
            _location = PropertyLocationMode.Outside;
            CoopSessionBus.IsInsidePersonalProperty = false;

            Vector3 dst = new Vector3(prop.DriveX, prop.DriveY, prop.DriveZ + 0.3f);
            Function.Call(Hash.REQUEST_COLLISION_AT_COORD, dst.X, dst.Y, dst.Z);
            me.PositionNoOffset = dst + new Vector3(0f, 0f, 1.0f);

            Vehicle spawned = SpawnTrackedPersonalVehicle(car, dst, prop.DriveHeading);
            if (spawned != null && spawned.Exists())
            {
                Function.Call(Hash.SET_PED_INTO_VEHICLE, me.Handle, spawned.Handle, -1);
                Function.Call(Hash.SET_VEHICLE_ENGINE_ON, spawned.Handle, true, true, false);
                Notification.PostTicker("~g~Personal Garage:~w~ Driving out ~y~" + car.DisplayName + "~w~!", false);
            }
        }

        private void DeliverSavedCarNearPlayer(SavedGarageVehicle car)
        {
            Ped me = Game.Player.Character;
            if (me == null || !me.Exists()) return;

            if (_location != PropertyLocationMode.Outside)
            {
                ExitPropertyToStreet();
                me = Game.Player.Character;
            }

            PersonalVehicleFactory.FindSafeRoadSpawn(me.Position, me.Heading, out Vector3 spawnPos, out float spawnHdg);
            Vehicle v = SpawnTrackedPersonalVehicle(car, spawnPos, spawnHdg);
            if (v != null && v.Exists())
            {
                Notification.PostTicker("~g~Mechanic:~w~ Delivered your ~y~" + car.DisplayName + "~w~ nearby!", false);
            }
            else
            {
                Notification.PostTicker("~r~Mechanic:~w~ Could not deliver right here — try stepping near a road.", false);
            }
        }

        private Vehicle SpawnTrackedPersonalVehicle(SavedGarageVehicle car, Vector3 pos, float heading)
        {
            // Clean up previous active personal vehicle if unoccupied
            if (_activePersonalVehHandle != 0 && Function.Call<bool>(Hash.DOES_ENTITY_EXIST, _activePersonalVehHandle))
            {
                Vehicle oldV = Entity.FromHandle(_activePersonalVehHandle) as Vehicle;
                if (oldV != null && oldV.Exists() && oldV.Driver == null)
                {
                    oldV.Delete();
                }
            }
            RemoveBlipSafe(ref _personalVehBlip);
            _activePersonalVehHandle = 0;

            Vehicle spawned = PersonalVehicleFactory.SpawnVehicle(car, pos, heading, showroomDisplay: false);
            if (spawned == null || !spawned.Exists()) return null;

            _activePersonalVehHandle = spawned.Handle;
            CoopSessionBus.RegisterPersonalVehicleHandle?.Invoke(spawned.Handle);
            _personalVehBlip = CreateEntityBlip(spawned, BlipSprite.PersonalVehicleCar, BlipColor.Blue, "Personal Vehicle");
            return spawned;
        }

        private void SpawnShowroomVehicles(ApartmentPropertyDef prop)
        {
            ClearShowroomVehicles();
            GarageBaySpot[] bays = ApartmentCatalog.GetBaysForCapacity(prop.GarageCapacity);
            for (int i = 0; i < _state.Vehicles.Count; i++)
            {
                SavedGarageVehicle car = _state.Vehicles[i];
                if (car == null || car.Slot < 0 || car.Slot >= bays.Length) continue;
                GarageBaySpot bay = bays[car.Slot];
                Vehicle disp = PersonalVehicleFactory.SpawnVehicle(car, new Vector3(bay.X, bay.Y, bay.Z), bay.Heading, showroomDisplay: true);
                if (disp != null && disp.Exists())
                {
                    _showroomHandleToSlot[disp.Handle] = car.Slot;
                    CoopSessionBus.RegisterPersonalVehicleHandle?.Invoke(disp.Handle);
                }
            }
        }

        private void ClearShowroomVehicles()
        {
            foreach (int handle in _showroomHandleToSlot.Keys)
            {
                if (handle != 0 && Function.Call<bool>(Hash.DOES_ENTITY_EXIST, handle))
                {
                    Vehicle v = Entity.FromHandle(handle) as Vehicle;
                    if (v != null && v.Exists()) v.Delete();
                }
            }
            _showroomHandleToSlot.Clear();
        }

        private void BeginInteriorWarp(Ped me, Vector3 pos, float heading, bool spawnShowroom)
        {
            StopInteriorLoadSceneAndUnpin();
            Function.Call(Hash.REQUEST_COLLISION_AT_COORD, pos.X, pos.Y, pos.Z);
            Function.Call(Hash.NEW_LOAD_SCENE_START_SPHERE, pos.X, pos.Y, pos.Z, 28.0f, 0);
            int interiorId = Function.Call<int>(Hash.GET_INTERIOR_AT_COORDS, pos.X, pos.Y, pos.Z);
            if (interiorId > 0)
            {
                Function.Call(Hash.DISABLE_INTERIOR, interiorId, false);
                Function.Call(Hash.CAP_INTERIOR, interiorId, false);
                Function.Call(Hash.PIN_INTERIOR_IN_MEMORY, interiorId);
                Function.Call(Hash.REFRESH_INTERIOR, interiorId);
            }

            me.Task.ClearAllImmediately();
            me.IsInvincible = true;
            _interiorShieldUntil = DateTime.UtcNow.AddSeconds(3.5);
            me.IsPositionFrozen = true;
            me.PositionNoOffset = pos;
            me.Heading = heading;
            me.Velocity = Vector3.Zero;

            _pendingInteriorSettle = true;
            _pendingInteriorPos = pos;
            _pendingInteriorHeading = heading;
            _pendingInteriorId = interiorId;
            _pendingInteriorSpawnShowroom = spawnShowroom;
            _pendingInteriorStartedAt = DateTime.UtcNow;
        }

        private void StopInteriorLoadSceneAndUnpin()
        {
            try
            {
                if (Function.Call<bool>(Hash.IS_NEW_LOAD_SCENE_ACTIVE))
                {
                    Function.Call(Hash.NEW_LOAD_SCENE_STOP);
                }
                if (_pendingInteriorId > 0)
                {
                    Function.Call(Hash.UNPIN_INTERIOR, _pendingInteriorId);
                    _pendingInteriorId = 0;
                }
            }
            catch (Exception ex) { CoopLog.WarnThrottled("PersonalGarageController.StopInteriorLoadScene", ex); }
        }

        private void TickPendingInteriorSettle(Ped me, DateTime now)
        {
            if (me == null || !me.Exists()) return;

            if (!_pendingInteriorSettle)
            {
                // If GTA V's out-of-bounds failsafe warped an underground interior player back to surface (e.g. Legion Square),
                // exit property state cleanly so the garage help prompt never gets stuck outdoors.
                if (_pendingInteriorPos.Z < -50f && me.Position.Z > -50f)
                {
                    ClearShowroomVehicles();
                    StopInteriorLoadSceneAndUnpin();
                    _location = PropertyLocationMode.Outside;
                    CoopSessionBus.IsInsidePersonalProperty = false;
                }
                return;
            }

            Function.Call(Hash.REQUEST_COLLISION_AT_COORD, _pendingInteriorPos.X, _pendingInteriorPos.Y, _pendingInteriorPos.Z);
            if (_pendingInteriorId <= 0)
            {
                _pendingInteriorId = Function.Call<int>(Hash.GET_INTERIOR_AT_COORDS, _pendingInteriorPos.X, _pendingInteriorPos.Y, _pendingInteriorPos.Z);
                if (_pendingInteriorId > 0)
                {
                    Function.Call(Hash.DISABLE_INTERIOR, _pendingInteriorId, false);
                    Function.Call(Hash.CAP_INTERIOR, _pendingInteriorId, false);
                    Function.Call(Hash.PIN_INTERIOR_IN_MEMORY, _pendingInteriorId);
                    Function.Call(Hash.REFRESH_INTERIOR, _pendingInteriorId);
                }
            }

            double elapsedMs = (now - _pendingInteriorStartedAt).TotalMilliseconds;
            bool colLoaded = Function.Call<bool>(Hash.HAS_COLLISION_LOADED_AROUND_ENTITY, me.Handle);
            bool intReady = _pendingInteriorId > 0 && Function.Call<bool>(Hash.IS_INTERIOR_READY, _pendingInteriorId);
            bool sceneLoaded = !Function.Call<bool>(Hash.IS_NEW_LOAD_SCENE_ACTIVE) ||
                               Function.Call<bool>(Hash.IS_NEW_LOAD_SCENE_LOADED);

            if (elapsedMs < 400.0 || ((!colLoaded || !intReady || !sceneLoaded) && elapsedMs < 3200.0))
            {
                me.IsPositionFrozen = true;
                me.PositionNoOffset = _pendingInteriorPos;
                me.Heading = _pendingInteriorHeading;
                me.Velocity = Vector3.Zero;
                return;
            }

            if (Function.Call<bool>(Hash.IS_NEW_LOAD_SCENE_ACTIVE))
            {
                Function.Call(Hash.NEW_LOAD_SCENE_STOP);
            }

            _pendingInteriorSettle = false;

            // If an underground interior never became ready in Story Mode, return cleanly to the street door instead of dropping into void.
            if (_pendingInteriorPos.Z < -50f && !intReady)
            {
                Notification.PostTicker("~y~Personal Garage:~w~ Underground interior unavailable right now — use Mechanic in F7 to deliver cars.", false);
                ExitPropertyToStreet();
                return;
            }

            Vector3 finalPos = _pendingInteriorPos;
            using (OutputArgument gzArg = new OutputArgument())
            {
                if (Function.Call<bool>(Hash.GET_GROUND_Z_FOR_3D_COORD, finalPos.X, finalPos.Y, finalPos.Z + 1.5f, gzArg, false))
                {
                    float gz = gzArg.GetResult<float>();
                    if (Math.Abs(gz - finalPos.Z) <= 3.5f)
                    {
                        finalPos.Z = gz + 0.05f;
                    }
                }
            }
            me.PositionNoOffset = finalPos;
            me.Heading = _pendingInteriorHeading;
            me.Velocity = Vector3.Zero;
            me.IsPositionFrozen = false;
            _interiorShieldUntil = now.AddMilliseconds(800);

            if (_pendingInteriorSpawnShowroom)
            {
                SpawnShowroomVehicles(ApartmentCatalog.GetById(_enteredPropertyId));
            }
        }

        private void SaveStateToServer()
        {
            if (!API.IsOnServer) return;
            API.SendCustomEvent(CoopEvents.GarageSave, _state.Serialize());
        }

        private void RefreshHomeBlip()
        {
            if (_isHost() || !_isRoleKnown())
            {
                RemoveBlipSafe(ref _homeBlip);
                _homeBlipPropertyId = -1;
                return;
            }
            if (_homeBlip != null && _homeBlip.Exists() && _homeBlipPropertyId == _state.ActivePropertyId)
            {
                return;
            }
            RemoveBlipSafe(ref _homeBlip);
            ApartmentPropertyDef prop = ApartmentCatalog.GetById(_state.ActivePropertyId);
            Blip b = Blip.Create(new Vector3(prop.DoorX, prop.DoorY, prop.DoorZ));
            if (b != null && b.Exists())
            {
                b.Sprite = BlipSprite.Safehouse;
                b.Color = BlipColor.Green;
                b.IsShortRange = true;
                b.Name = prop.Name;
                _homeBlip = b;
                _homeBlipPropertyId = prop.Id;
            }
        }

        private void MaintainPersonalVehicleBlip()
        {
            if (_activePersonalVehHandle != 0 && !Function.Call<bool>(Hash.DOES_ENTITY_EXIST, _activePersonalVehHandle))
            {
                _activePersonalVehHandle = 0;
                RemoveBlipSafe(ref _personalVehBlip);
            }
        }

        private static Blip CreateEntityBlip(Vehicle veh, BlipSprite sprite, BlipColor color, string label)
        {
            if (veh == null || !veh.Exists()) return null;
            Blip b = veh.AddBlip();
            if (b != null && b.Exists())
            {
                b.Sprite = sprite;
                b.Color = color;
                b.Name = label;
            }
            return b;
        }

        private static void RemoveBlipSafe(ref Blip blip)
        {
            if (blip != null)
            {
                try
                {
                    if (blip.Exists()) blip.Delete();
                }
                catch (Exception ex)
                {
                    CoopLog.WarnThrottled("PersonalGarageController.RemoveBlipSafe", ex);
                }
                blip = null;
            }
        }

        private static void ShowHelp(string text)
        {
            Function.Call(Hash.BEGIN_TEXT_COMMAND_DISPLAY_HELP, "STRING");
            Function.Call(Hash.ADD_TEXT_COMPONENT_SUBSTRING_PLAYER_NAME, text);
            Function.Call(Hash.END_TEXT_COMMAND_DISPLAY_HELP, 0, false, false, -1);
        }

        private static bool WasInteractPressed() =>
            Function.Call<bool>(Hash.IS_CONTROL_JUST_PRESSED, 0, 51) ||
            Function.Call<bool>(Hash.IS_DISABLED_CONTROL_JUST_PRESSED, 0, 51);
    }
}
