using System;
using System.Collections.Generic;
using GTA;
using GTA.Math;
using GTA.Native;
using GTA.UI;
using GrandCoopV.Core;
using LemonUI;
using LemonUI.Menus;

namespace GrandCoopV.Client
{
    // Owns Partner's full Los Santos Customs menu, Safehouse & Bar interactions, Car Wash,
    // and dynamic world-prop interactions (Vending Machines, ATMs, Benches/Chairs) so Partners
    // using Freemode characters can interact with the same world objects as the Story Mode Host.
    internal sealed class CoopWorldInteractions
    {
        private static readonly string[] LscColorNames = new string[]
        {
            "Black", "Graphite", "Silver", "Pure White", "Red", "Torino Red",
            "Dark Blue", "Racing Blue", "Ultra Blue", "Midnight Blue",
            "Racing Green", "Lime Green", "Yellow", "Race Yellow", "Orange",
            "Purple", "Hot Pink", "Gold", "Chrome", "Matte Black"
        };

        private static readonly int[] LscColorIds = new int[]
        {
            0, 1, 4, 111, 27, 28,
            62, 73, 70, 141,
            50, 92, 88, 89, 38,
            145, 135, 158, 120, 12
        };

        private static readonly string[] LscWindowTintNames = new string[]
        {
            "None", "Pure Black (Limo)", "Dark Smoke", "Light Smoke", "Stock", "Green"
        };
        private static readonly int[] LscWindowTintIds = new int[] { 0, 1, 2, 3, 4, 6 };

        private static readonly string[] LscPlateNames = new string[]
        {
            "Blue on White 1", "Yellow on Black", "Yellow on Blue", "Blue on White 2", "Blue on White 3", "Yankton"
        };

        private static readonly string[] NeonColorNames = new string[]
        {
            "Off", "White", "Electric Blue", "Mint Green", "Lime", "Yellow",
            "Golden Shower", "Orange", "Red", "Pony Pink", "Hot Pink", "Purple"
        };

        private static readonly int[,] NeonRgb = new int[,]
        {
            { 0, 0, 0 }, { 222, 222, 255 }, { 2, 21, 255 }, { 0, 255, 140 },
            { 94, 255, 1 }, { 255, 255, 0 }, { 255, 150, 5 }, { 255, 62, 0 },
            { 255, 1, 1 }, { 255, 50, 100 }, { 255, 5, 190 }, { 120, 1, 255 }
        };

        private struct ModSlotDef
        {
            public string Name;
            public int SlotId;
            public int Price;
            public ModSlotDef(string name, int slotId, int price) { Name = name; SlotId = slotId; Price = price; }
        }

        private static readonly ModSlotDef[] PerfModSlots = new ModSlotDef[]
        {
            new ModSlotDef("Engine", 11, 600),
            new ModSlotDef("Brakes", 12, 500),
            new ModSlotDef("Transmission", 13, 550),
            new ModSlotDef("Suspension", 15, 450),
            new ModSlotDef("Armor", 16, 750)
        };

        private static readonly ModSlotDef[] BodyModSlots = new ModSlotDef[]
        {
            new ModSlotDef("Spoiler", 0, 350),
            new ModSlotDef("Front Bumper", 1, 350),
            new ModSlotDef("Rear Bumper", 2, 350),
            new ModSlotDef("Side Skirt", 3, 300),
            new ModSlotDef("Exhaust", 4, 300),
            new ModSlotDef("Roll Cage / Frame", 5, 400),
            new ModSlotDef("Grille", 6, 250),
            new ModSlotDef("Hood", 7, 350),
            new ModSlotDef("Fender", 8, 300),
            new ModSlotDef("Roof", 10, 350),
            new ModSlotDef("Horn", 14, 200),
            new ModSlotDef("Wheels", 23, 500),
            new ModSlotDef("Livery", 48, 450)
        };

        private readonly Action<int, Action> _requestPurchase;
        private readonly Action _openStudio;

        private NativeMenu _lscMenu;
        private NativeMenu _lscPerfMenu;
        private NativeMenu _lscBodyMenu;
        private NativeMenu _lscPaintMenu;
        private NativeMenu _barMenu;
        private NativeMenu _safehouseMenu;

        private DateTime _lastPropScan = DateTime.MinValue;
        private DateTime _lastAnimEndAt = DateTime.MinValue;
        private WorldPropInteractionKind _nearPropKind = WorldPropInteractionKind.None;
        private Vector3 _nearPropPos = Vector3.Zero;
        private float _nearPropHeading = 0f;
        private bool _isSittingOnBench = false;

        public CoopWorldInteractions(Action<int, Action> requestPurchase, Action openStudio)
        {
            _requestPurchase = requestPurchase;
            _openStudio = openStudio;
        }

        public void RegisterMenus(ObjectPool pool)
        {
            if (pool == null || _lscMenu != null) return;
            BuildLscMenus();
            BuildBarMenu();
            BuildSafehouseMenu();

            pool.Add(_lscMenu);
            pool.Add(_lscPerfMenu);
            pool.Add(_lscBodyMenu);
            pool.Add(_lscPaintMenu);
            pool.Add(_barMenu);
            pool.Add(_safehouseMenu);
        }

        public void OpenLsc()
        {
            if (_lscMenu == null) return;
            RebuildDynamicLscSubmenus();
            _lscMenu.Visible = true;
        }

        public void OpenBar()
        {
            if (_barMenu != null) _barMenu.Visible = true;
        }

        public void OpenSafehouse()
        {
            if (_safehouseMenu != null) _safehouseMenu.Visible = true;
        }

        public void TriggerCarWash()
        {
            Ped me = Game.Player.Character;
            if (me == null || !me.Exists() || !me.IsInVehicle() || me.CurrentVehicle == null || !me.CurrentVehicle.Exists())
            {
                Notification.PostTicker("~y~Car Wash:~w~ Drive a vehicle into the wash bay first.", false);
                return;
            }
            _requestPurchase(15, () =>
            {
                Ped p = Game.Player.Character;
                if (p == null || !p.Exists() || !p.IsInVehicle() || p.CurrentVehicle == null || !p.CurrentVehicle.Exists()) return;
                Vehicle v = p.CurrentVehicle;
                Function.Call(Hash.SET_VEHICLE_DIRT_LEVEL, v.Handle, 0.0f);
                Function.Call(Hash.WASH_DECALS_FROM_VEHICLE, v.Handle, 1.0f);
                if (v.BodyHealth < 980f) v.BodyHealth = 1000f;
                Notification.PostTicker("~g~Car Wash:~w~ Vehicle washed & waxed!", false);
            });
        }

        // Called from TickCoopShops when Partner is NOT inside a named shop zone.
        // Enables E-to-interact with Vending Machines, ATMs, and Benches/Chairs anywhere in Los Santos.
        public void TickDynamicWorldPropInteraction(Ped me, DateTime now)
        {
            if (me == null || !me.Exists()) return;

            if (_isSittingOnBench)
            {
                TickSittingOnBench(me);
                return;
            }

            if (me.IsInVehicle())
            {
                _nearPropKind = WorldPropInteractionKind.None;
                return;
            }

            if ((now - _lastPropScan).TotalMilliseconds >= 300.0)
            {
                _lastPropScan = now;
                ScanNearestInteractableProp(me);
            }

            if (_nearPropKind == WorldPropInteractionKind.None) return;

            string prompt = GetPropPrompt(_nearPropKind);
            if (!string.IsNullOrEmpty(prompt))
            {
                Function.Call(Hash.BEGIN_TEXT_COMMAND_DISPLAY_HELP, "STRING");
                Function.Call(Hash.ADD_TEXT_COMPONENT_SUBSTRING_PLAYER_NAME, prompt);
                Function.Call(Hash.END_TEXT_COMMAND_DISPLAY_HELP, 0, false, false, -1);
            }

            bool pressedE = Function.Call<bool>(Hash.IS_CONTROL_JUST_PRESSED, 0, 51) ||
                            Function.Call<bool>(Hash.IS_DISABLED_CONTROL_JUST_PRESSED, 0, 51);
            if (!pressedE) return;

            ExecutePropInteraction(me, _nearPropKind, now);
        }

        private void TickSittingOnBench(Ped me)
        {
            Function.Call(Hash.BEGIN_TEXT_COMMAND_DISPLAY_HELP, "STRING");
            Function.Call(Hash.ADD_TEXT_COMPONENT_SUBSTRING_PLAYER_NAME, "Press ~INPUT_CONTEXT~ or move to stand up");
            Function.Call(Hash.END_TEXT_COMMAND_DISPLAY_HELP, 0, false, false, -1);

            bool standUp = Function.Call<bool>(Hash.IS_CONTROL_JUST_PRESSED, 0, 51) ||
                           Function.Call<bool>(Hash.IS_CONTROL_JUST_PRESSED, 0, 32) ||
                           Function.Call<bool>(Hash.IS_CONTROL_JUST_PRESSED, 0, 33) ||
                           Function.Call<bool>(Hash.IS_CONTROL_JUST_PRESSED, 0, 34) ||
                           Function.Call<bool>(Hash.IS_CONTROL_JUST_PRESSED, 0, 35) ||
                           Function.Call<bool>(Hash.IS_CONTROL_JUST_PRESSED, 0, 22);
            if (standUp || me.IsInVehicle() || me.IsDead)
            {
                _isSittingOnBench = false;
                me.Task.ClearAll();
            }
        }

        private void ScanNearestInteractableProp(Ped me)
        {
            _nearPropKind = WorldPropInteractionKind.None;
            Vector3 myPos = me.Position;
            Prop[] props = World.GetNearbyProps(myPos, 2.6f);
            if (props == null || props.Length == 0) return;

            float bestDistSq = 2.6f * 2.6f;
            int bestPriority = -1;

            for (int i = 0; i < props.Length; i++)
            {
                Prop prop = props[i];
                if (prop == null || !prop.Exists()) continue;
                WorldPropInteractionKind kind = WorldInteractionPolicy.ClassifyWorldProp(prop.Model.Hash);
                if (kind == WorldPropInteractionKind.None) continue;

                float dSq = myPos.DistanceToSquared(prop.Position);
                if (dSq > 2.4f * 2.4f) continue;

                // Prioritize ATMs & Vending Machines over nearby chairs/benches
                int priority = (kind == WorldPropInteractionKind.BenchSeat) ? 0 : 1;
                if (priority > bestPriority || (priority == bestPriority && dSq < bestDistSq))
                {
                    bestPriority = priority;
                    bestDistSq = dSq;
                    _nearPropKind = kind;
                    _nearPropPos = prop.Position;
                    _nearPropHeading = prop.Heading;
                }
            }
        }

        private static string GetPropPrompt(WorldPropInteractionKind kind)
        {
            switch (kind)
            {
                case WorldPropInteractionKind.VendingSoda: return "Press ~INPUT_CONTEXT~ to buy a cold soda ($1)";
                case WorldPropInteractionKind.VendingSnack: return "Press ~INPUT_CONTEXT~ to buy a snack ($1)";
                case WorldPropInteractionKind.VendingCoffee: return "Press ~INPUT_CONTEXT~ to buy a hot coffee ($1)";
                case WorldPropInteractionKind.VendingWater: return "Press ~INPUT_CONTEXT~ to drink fresh water";
                case WorldPropInteractionKind.Atm: return "Press ~INPUT_CONTEXT~ to check Shared Co-op ATM";
                case WorldPropInteractionKind.BenchSeat: return "Press ~INPUT_CONTEXT~ to sit down";
                default: return "";
            }
        }

        private void ExecutePropInteraction(Ped me, WorldPropInteractionKind kind, DateTime now)
        {
            if (now < _lastAnimEndAt) return;

            if (kind == WorldPropInteractionKind.Atm)
            {
                Function.Call(Hash.TASK_START_SCENARIO_IN_PLACE, me.Handle, "PROP_HUMAN_ATM", 0, true);
                _lastAnimEndAt = now.AddSeconds(2.0);
                int cash = CoopSessionBus.GetCoopWalletCash != null ? CoopSessionBus.GetCoopWalletCash() : -1;
                string balStr = cash >= 0 ? "~g~$" + cash.ToString("N0") : "~y~Syncing...";
                Notification.PostTicker("~b~Maze Bank ATM:~w~ Shared Co-op Wallet Balance: " + balStr, false);
                return;
            }

            if (kind == WorldPropInteractionKind.BenchSeat)
            {
                float seatHeading = (_nearPropHeading + 180f) % 360f;
                Function.Call(Hash.TASK_START_SCENARIO_AT_POSITION, me.Handle, "PROP_HUMAN_SEAT_BENCH",
                    _nearPropPos.X, _nearPropPos.Y, _nearPropPos.Z + 0.45f, seatHeading, 0, true, true);
                _isSittingOnBench = true;
                return;
            }

            int cost = (kind == WorldPropInteractionKind.VendingWater) ? 0 : 1;
            _requestPurchase(cost, () =>
            {
                Ped p = Game.Player.Character;
                if (p == null || !p.Exists()) return;
                string scenario = (kind == WorldPropInteractionKind.VendingSnack) ? "WORLD_HUMAN_STAND_IMPATIENT" : "WORLD_HUMAN_DRINKING";
                PlayBriefActionScenario(p, scenario, 3000);
                p.Health = Math.Min(p.MaxHealth, p.Health + 35);
                string item = kind == WorldPropInteractionKind.VendingSnack ? "snack"
                    : kind == WorldPropInteractionKind.VendingCoffee ? "coffee"
                    : kind == WorldPropInteractionKind.VendingWater ? "water" : "soda";
                Notification.PostTicker("~g~Vending Machine:~w~ Enjoyed a " + item + " (+35 HP)!", false);
            });
            _lastAnimEndAt = now.AddSeconds(2.5);
        }

        private static int _briefScenarioPedHandle;
        private static DateTime _briefScenarioStartedAt = DateTime.MinValue;
        private static DateTime _briefScenarioEndAt = DateTime.MinValue;

        public static void PlayBriefActionScenario(Ped ped, string scenarioName, int durationMs)
        {
            if (ped == null || !ped.Exists() || ped.IsInVehicle() || ped.IsDead) return;
            DateTime now = DateTime.UtcNow;
            _briefScenarioPedHandle = ped.Handle;
            _briefScenarioStartedAt = now;
            _briefScenarioEndAt = now.AddMilliseconds(Math.Max(800, durationMs));
            Function.Call(Hash.TASK_START_SCENARIO_IN_PLACE, ped.Handle, scenarioName, 0, true);
        }

        public static void TickBriefActionScenario(Ped me, DateTime now)
        {
            if (_briefScenarioEndAt == DateTime.MinValue) return;
            if (me == null || !me.Exists() || me.Handle != _briefScenarioPedHandle || me.IsDead || me.IsInVehicle())
            {
                _briefScenarioEndAt = DateTime.MinValue;
                return;
            }
            bool expired = now >= _briefScenarioEndAt;
            bool allowCancel = (now - _briefScenarioStartedAt).TotalMilliseconds >= 450.0;
            bool wantsMove = allowCancel && (
                Math.Abs(Function.Call<float>(Hash.GET_CONTROL_NORMAL, 0, 30)) > 0.25f ||
                Math.Abs(Function.Call<float>(Hash.GET_CONTROL_NORMAL, 0, 31)) > 0.25f ||
                Function.Call<bool>(Hash.IS_CONTROL_JUST_PRESSED, 0, 21) ||
                Function.Call<bool>(Hash.IS_CONTROL_JUST_PRESSED, 0, 22) ||
                Function.Call<bool>(Hash.IS_CONTROL_JUST_PRESSED, 0, 24) ||
                Function.Call<bool>(Hash.IS_CONTROL_JUST_PRESSED, 0, 25) ||
                Function.Call<bool>(Hash.IS_CONTROL_JUST_PRESSED, 0, 177));
            if (expired || wantsMove)
            {
                _briefScenarioEndAt = DateTime.MinValue;
                Function.Call(Hash.CLEAR_PED_TASKS, me.Handle);
            }
        }

        private void BuildLscMenus()
        {
            _lscMenu = new NativeMenu("LOS SANTOS CUSTOMS", "Co-op Vehicle Repair & Full Upgrades");
            _lscPerfMenu = new NativeMenu("LOS SANTOS CUSTOMS", "Performance Upgrades");
            _lscBodyMenu = new NativeMenu("LOS SANTOS CUSTOMS", "Body, Wheels, Horn & Livery");
            _lscPaintMenu = new NativeMenu("LOS SANTOS CUSTOMS", "Paint, Neon, Tint & Plates");

            NativeItem repairItem = new NativeItem("Repair & Wash Vehicle", "Fix all body/engine damage and wash off dirt.", "$250");
            repairItem.Activated += (s, a) => ApplyToVehicle(250, v =>
            {
                Function.Call(Hash.SET_VEHICLE_FIXED, v.Handle);
                Function.Call(Hash.SET_VEHICLE_DIRT_LEVEL, v.Handle, 0.0f);
                Notification.PostTicker("~g~LS Customs:~w~ Vehicle repaired & detailed!", false);
            });
            _lscMenu.Add(repairItem);

            NativeItem maxTuneItem = new NativeItem("Max Performance Tune (All)", "Max Engine, Brakes, Trans, Suspension, Armor, Turbo & Bulletproof Tires.", "$2500");
            maxTuneItem.Activated += (s, a) => ApplyToVehicle(2500, v =>
            {
                Function.Call(Hash.SET_VEHICLE_MOD_KIT, v.Handle, 0);
                for (int i = 0; i < PerfModSlots.Length; i++)
                {
                    int cnt = Function.Call<int>(Hash.GET_NUM_VEHICLE_MODS, v.Handle, PerfModSlots[i].SlotId);
                    if (cnt > 0) Function.Call(Hash.SET_VEHICLE_MOD, v.Handle, PerfModSlots[i].SlotId, cnt - 1, false);
                }
                Function.Call(Hash.TOGGLE_VEHICLE_MOD, v.Handle, 18, true);
                Function.Call(Hash.SET_VEHICLE_TYRES_CAN_BURST, v.Handle, false);
                Notification.PostTicker("~g~LS Customs:~w~ Max performance tune installed!", false);
            });
            _lscMenu.Add(maxTuneItem);

            NativeSubmenuItem perfSub = _lscMenu.AddSubMenu(_lscPerfMenu);
            perfSub.Title = "Performance Upgrades";
            perfSub.Description = "Engine, Brakes, Transmission, Suspension, Armor, Turbo & Bulletproof Tires.";
            perfSub.Activated += (s, a) => RebuildLscPerformanceMenu();

            NativeSubmenuItem bodySub = _lscMenu.AddSubMenu(_lscBodyMenu);
            bodySub.Title = "Body, Wheels & Cosmetics";
            bodySub.Description = "Spoilers, bumpers, skirts, exhaust, hood, grille, roof, wheels, horn & livery.";
            bodySub.Activated += (s, a) => RebuildLscBodyMenu();

            NativeSubmenuItem paintSub = _lscMenu.AddSubMenu(_lscPaintMenu);
            paintSub.Title = "Paint, Neon, Tint & Plates";
            paintSub.Description = "Primary, Secondary, Pearlescent, Neon Underglow, Window Tint, Xenon & Plates.";

            BuildLscPaintItems();
        }

        private void BuildLscPaintItems()
        {
            NativeListItem<string> primCol = new NativeListItem<string>("Primary Paint ($200)", "Press Enter to paint primary color.", LscColorNames);
            primCol.Activated += (s, a) =>
            {
                int idx = Clamp(primCol.SelectedIndex, 0, LscColorIds.Length - 1);
                ApplyToVehicle(200, v =>
                {
                    Function.Call(Hash.SET_VEHICLE_COLOURS, v.Handle, LscColorIds[idx], (int)v.Mods.SecondaryColor);
                    Notification.PostTicker("~g~LS Customs:~w~ Painted primary " + LscColorNames[idx] + "!", false);
                });
            };
            _lscPaintMenu.Add(primCol);

            NativeListItem<string> secCol = new NativeListItem<string>("Secondary Paint ($200)", "Press Enter to paint secondary color.", LscColorNames);
            secCol.Activated += (s, a) =>
            {
                int idx = Clamp(secCol.SelectedIndex, 0, LscColorIds.Length - 1);
                ApplyToVehicle(200, v =>
                {
                    Function.Call(Hash.SET_VEHICLE_COLOURS, v.Handle, (int)v.Mods.PrimaryColor, LscColorIds[idx]);
                    Notification.PostTicker("~g~LS Customs:~w~ Painted secondary " + LscColorNames[idx] + "!", false);
                });
            };
            _lscPaintMenu.Add(secCol);

            NativeListItem<string> pearlCol = new NativeListItem<string>("Pearlescent Coat ($250)", "Press Enter to apply pearlescent finish.", LscColorNames);
            pearlCol.Activated += (s, a) =>
            {
                int idx = Clamp(pearlCol.SelectedIndex, 0, LscColorIds.Length - 1);
                ApplyToVehicle(250, v =>
                {
                    Function.Call(Hash.SET_VEHICLE_EXTRA_COLOURS, v.Handle, LscColorIds[idx], (int)v.Mods.RimColor);
                    Notification.PostTicker("~g~LS Customs:~w~ Applied " + LscColorNames[idx] + " pearlescent!", false);
                });
            };
            _lscPaintMenu.Add(pearlCol);

            NativeListItem<string> tintItem = new NativeListItem<string>("Window Tint ($150)", "Press Enter to apply window tint.", LscWindowTintNames);
            tintItem.Activated += (s, a) =>
            {
                int idx = Clamp(tintItem.SelectedIndex, 0, LscWindowTintIds.Length - 1);
                ApplyToVehicle(150, v =>
                {
                    Function.Call(Hash.SET_VEHICLE_MOD_KIT, v.Handle, 0);
                    Function.Call(Hash.SET_VEHICLE_WINDOW_TINT, v.Handle, LscWindowTintIds[idx]);
                    Notification.PostTicker("~g~LS Customs:~w~ Applied " + LscWindowTintNames[idx] + " tint!", false);
                });
            };
            _lscPaintMenu.Add(tintItem);

            NativeListItem<string> neonItem = new NativeListItem<string>("Neon Underglow ($400)", "Select Neon color (or Off) and press Enter.", NeonColorNames);
            neonItem.Activated += (s, a) =>
            {
                int idx = Clamp(neonItem.SelectedIndex, 0, NeonColorNames.Length - 1);
                int cost = idx == 0 ? 0 : 400;
                ApplyToVehicle(cost, v =>
                {
                    bool enable = idx > 0;
                    for (int side = 0; side < 4; side++)
                    {
                        Function.Call(Hash.SET_VEHICLE_NEON_ENABLED, v.Handle, side, enable);
                    }
                    if (enable)
                    {
                        Function.Call(Hash.SET_VEHICLE_NEON_COLOUR, v.Handle, NeonRgb[idx, 0], NeonRgb[idx, 1], NeonRgb[idx, 2]);
                        Notification.PostTicker("~g~LS Customs:~w~ Installed " + NeonColorNames[idx] + " Neon Underglow!", false);
                    }
                    else
                    {
                        Notification.PostTicker("~y~LS Customs:~w~ Neon Underglow removed.", false);
                    }
                });
            };
            _lscPaintMenu.Add(neonItem);

            NativeListItem<string> plateItem = new NativeListItem<string>("License Plate Style ($100)", "Press Enter to apply plate style.", LscPlateNames);
            plateItem.Activated += (s, a) =>
            {
                int idx = Clamp(plateItem.SelectedIndex, 0, LscPlateNames.Length - 1);
                ApplyToVehicle(100, v =>
                {
                    Function.Call(Hash.SET_VEHICLE_NUMBER_PLATE_TEXT_INDEX, v.Handle, idx);
                    Notification.PostTicker("~g~LS Customs:~w~ Applied " + LscPlateNames[idx] + " plate!", false);
                });
            };
            _lscPaintMenu.Add(plateItem);

            NativeItem xenonItem = new NativeItem("Xenon Headlights", "Install bright Xenon headlights.", "$300");
            xenonItem.Activated += (s, a) => ApplyToVehicle(300, v =>
            {
                Function.Call(Hash.SET_VEHICLE_MOD_KIT, v.Handle, 0);
                Function.Call(Hash.TOGGLE_VEHICLE_MOD, v.Handle, 22, true);
                Notification.PostTicker("~g~LS Customs:~w~ Installed Xenon Headlights!", false);
            });
            _lscPaintMenu.Add(xenonItem);
        }

        private void RebuildDynamicLscSubmenus()
        {
            RebuildLscPerformanceMenu();
            RebuildLscBodyMenu();
        }

        private void RebuildLscPerformanceMenu()
        {
            if (_lscPerfMenu == null) return;
            _lscPerfMenu.Clear();

            Vehicle v = GetLocalVehicle();
            if (v == null)
            {
                _lscPerfMenu.Add(new NativeItem("Sit inside a vehicle", "Drive into LS Customs to upgrade your ride."));
                return;
            }
            Function.Call(Hash.SET_VEHICLE_MOD_KIT, v.Handle, 0);

            for (int i = 0; i < PerfModSlots.Length; i++)
            {
                ModSlotDef slot = PerfModSlots[i];
                int cnt = Function.Call<int>(Hash.GET_NUM_VEHICLE_MODS, v.Handle, slot.SlotId);
                if (cnt <= 0) continue;
                var opts = new string[cnt + 1];
                opts[0] = "Stock";
                for (int lvl = 0; lvl < cnt; lvl++) opts[lvl + 1] = "Level " + (lvl + 1);
                int cur = Function.Call<int>(Hash.GET_VEHICLE_MOD, v.Handle, slot.SlotId);
                NativeListItem<string> listItem = new NativeListItem<string>(slot.Name + " ($" + slot.Price + ")", "Press Enter to install.", opts);
                listItem.SelectedIndex = Clamp(cur + 1, 0, opts.Length - 1);
                listItem.Activated += (s, a) =>
                {
                    int modIdx = listItem.SelectedIndex - 1;
                    int price = modIdx < 0 ? 0 : slot.Price;
                    ApplyToVehicle(price, veh =>
                    {
                        Function.Call(Hash.SET_VEHICLE_MOD_KIT, veh.Handle, 0);
                        Function.Call(Hash.SET_VEHICLE_MOD, veh.Handle, slot.SlotId, modIdx, false);
                        Notification.PostTicker("~g~LS Customs:~w~ Installed " + slot.Name + " (" + opts[listItem.SelectedIndex] + ")!", false);
                    });
                };
                _lscPerfMenu.Add(listItem);
            }

            NativeItem turbo = new NativeItem("Turbo Tuning", "Install Turbocharger for faster acceleration.", "$1000");
            turbo.Activated += (s, a) => ApplyToVehicle(1000, veh =>
            {
                Function.Call(Hash.SET_VEHICLE_MOD_KIT, veh.Handle, 0);
                Function.Call(Hash.TOGGLE_VEHICLE_MOD, veh.Handle, 18, true);
                Notification.PostTicker("~g~LS Customs:~w~ Installed Turbo Tuning!", false);
            });
            _lscPerfMenu.Add(turbo);

            NativeItem bpTires = new NativeItem("Bulletproof Tires", "Prevent tires from being shot out.", "$1200");
            bpTires.Activated += (s, a) => ApplyToVehicle(1200, veh =>
            {
                Function.Call(Hash.SET_VEHICLE_TYRES_CAN_BURST, veh.Handle, false);
                Notification.PostTicker("~g~LS Customs:~w~ Installed Bulletproof Tires!", false);
            });
            _lscPerfMenu.Add(bpTires);
        }

        private void RebuildLscBodyMenu()
        {
            if (_lscBodyMenu == null) return;
            _lscBodyMenu.Clear();

            Vehicle v = GetLocalVehicle();
            if (v == null)
            {
                _lscBodyMenu.Add(new NativeItem("Sit inside a vehicle", "Drive into LS Customs to customize body parts."));
                return;
            }
            Function.Call(Hash.SET_VEHICLE_MOD_KIT, v.Handle, 0);

            int added = 0;
            for (int i = 0; i < BodyModSlots.Length; i++)
            {
                ModSlotDef slot = BodyModSlots[i];
                int cnt = Function.Call<int>(Hash.GET_NUM_VEHICLE_MODS, v.Handle, slot.SlotId);
                if (cnt <= 0) continue;
                int capped = Math.Min(cnt, 45);
                var opts = new string[capped + 1];
                opts[0] = "Stock";
                for (int m = 0; m < capped; m++) opts[m + 1] = "Option " + (m + 1);
                int cur = Function.Call<int>(Hash.GET_VEHICLE_MOD, v.Handle, slot.SlotId);
                NativeListItem<string> listItem = new NativeListItem<string>(slot.Name + " ($" + slot.Price + ")", "Press Enter to install.", opts);
                listItem.SelectedIndex = Clamp(cur + 1, 0, opts.Length - 1);
                listItem.Activated += (s, a) =>
                {
                    int modIdx = listItem.SelectedIndex - 1;
                    int price = modIdx < 0 ? 0 : slot.Price;
                    ApplyToVehicle(price, veh =>
                    {
                        Function.Call(Hash.SET_VEHICLE_MOD_KIT, veh.Handle, 0);
                        Function.Call(Hash.SET_VEHICLE_MOD, veh.Handle, slot.SlotId, modIdx, false);
                        Notification.PostTicker("~g~LS Customs:~w~ Installed " + slot.Name + " (" + opts[listItem.SelectedIndex] + ")!", false);
                    });
                };
                _lscBodyMenu.Add(listItem);
                added++;
            }

            if (added == 0)
            {
                _lscBodyMenu.Add(new NativeItem("No body mods for this vehicle", "Use Paint, Neon & Performance menus instead."));
            }
        }

        private void BuildBarMenu()
        {
            _barMenu = new NativeMenu("BAR & LOUNGE", "Drinks & Refreshments");
            AddDrinkItem(_barMenu, "Pißwasser Beer", "Cold domestic beer (+40 HP).", 15, 40, "WORLD_HUMAN_PARTYING");
            AddDrinkItem(_barMenu, "Macbeth Whiskey Shot", "Top-shelf whiskey (+50 HP).", 25, 50, "WORLD_HUMAN_DRINKING");
            AddDrinkItem(_barMenu, "Bleuter'd Champagne", "Celebrate in style (+75 HP).", 50, 75, "WORLD_HUMAN_DRINKING");
            AddDrinkItem(_barMenu, "Green Juice", "Freshly blended, restores full health.", 15, 200, "WORLD_HUMAN_DRINKING");
        }

        private void BuildSafehouseMenu()
        {
            _safehouseMenu = new NativeMenu("SAFEHOUSE", "Co-op Safehouse Activities");

            NativeItem wardrobe = new NativeItem("Wardrobe / Change Outfit", "Open Character Studio to change your clothes & look.");
            wardrobe.Activated += (s, a) =>
            {
                _safehouseMenu.Visible = false;
                _openStudio?.Invoke();
            };
            _safehouseMenu.Add(wardrobe);

            NativeItem rest = new NativeItem("Rest & Recover", "Rest on the couch/bed to restore 100% health & clean up.");
            rest.Activated += (s, a) =>
            {
                Ped me = Game.Player.Character;
                if (me == null || !me.Exists()) return;
                me.Health = me.MaxHealth;
                me.ClearBloodDamage();
                PlayBriefActionScenario(me, "WORLD_HUMAN_SUNBATHE_BACK", 2500);
                _safehouseMenu.Visible = false;
                Notification.PostTicker("~g~Safehouse:~w~ Rested up — health 100% restored!", false);
            };
            _safehouseMenu.Add(rest);

            NativeItem drink = new NativeItem("Grab a Drink", "Pour a drink at the safehouse counter (+50 HP).");
            drink.Activated += (s, a) =>
            {
                Ped me = Game.Player.Character;
                if (me == null || !me.Exists()) return;
                me.Health = Math.Min(me.MaxHealth, me.Health + 50);
                PlayBriefActionScenario(me, "WORLD_HUMAN_DRINKING", 3000);
                _safehouseMenu.Visible = false;
                Notification.PostTicker("~g~Safehouse:~w~ Poured a drink (+50 HP)!", false);
            };
            _safehouseMenu.Add(drink);

            NativeItem relax = new NativeItem("Hit Bong / Smoke", "Kick back and relax inside the safehouse.");
            relax.Activated += (s, a) =>
            {
                Ped me = Game.Player.Character;
                if (me == null || !me.Exists()) return;
                PlayBriefActionScenario(me, "WORLD_HUMAN_SMOKING_POT", 3500);
                _safehouseMenu.Visible = false;
                Notification.PostTicker("~g~Safehouse:~w~ Taking a breather...", false);
            };
            _safehouseMenu.Add(relax);
        }

        private void AddDrinkItem(NativeMenu menu, string title, string desc, int price, int heal, string scenario)
        {
            NativeItem item = new NativeItem(title, desc, "$" + price);
            item.Activated += (s, a) => _requestPurchase(price, () =>
            {
                Ped me = Game.Player.Character;
                if (me == null || !me.Exists()) return;
                me.Health = Math.Min(me.MaxHealth, me.Health + heal);
                PlayBriefActionScenario(me, scenario, 3000);
                Notification.PostTicker("~g~Bar:~w~ Ordered " + title + "!", false);
            });
            menu.Add(item);
        }

        private void ApplyToVehicle(int price, Action<Vehicle> apply)
        {
            if (GetLocalVehicle() == null)
            {
                Notification.PostTicker("~y~LS Customs:~w~ Sit inside a vehicle first.", false);
                return;
            }
            _requestPurchase(price, () =>
            {
                Vehicle v = GetLocalVehicle();
                if (v != null) apply(v);
            });
        }

        private static Vehicle GetLocalVehicle()
        {
            Ped me = Game.Player.Character;
            if (me == null || !me.Exists() || !me.IsInVehicle()) return null;
            Vehicle v = me.CurrentVehicle;
            return (v != null && v.Exists()) ? v : null;
        }

        private static int Clamp(int v, int min, int max) => v < min ? min : (v > max ? max : v);
    }
}
