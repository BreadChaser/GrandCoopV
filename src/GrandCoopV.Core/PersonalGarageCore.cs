using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using GrandCoopV.Protocol;

namespace GrandCoopV.Core
{
    // Pure hysteresis policy for Partner Clean World:
    // Near Host -> suppress local traffic/peds so Host's world is authoritative (zero duplicates).
    // Far from Host -> pause local suppression so Partner gets living GTA V traffic/peds/parked cars.
    public static class CleanWorldPolicy
    {
        public const float FreeRoamSuppressRadius = 260f;
        public const float FreeRoamResumeRadius = 320f;
        public const float MissionSuppressRadius = 340f;
        public const float MissionResumeRadius = 400f;

        public static bool ShouldSuppressLocalWorld(
            bool cleanWorldEnabled,
            bool hasHostPos,
            float distanceToHost,
            bool hostInMission,
            bool currentlySuppressing)
        {
            if (!cleanWorldEnabled) return false;
            if (!hasHostPos) return false;
            if (float.IsNaN(distanceToHost) || float.IsInfinity(distanceToHost) || distanceToHost < 0f)
                return true;

            float suppressRadius = hostInMission ? MissionSuppressRadius : FreeRoamSuppressRadius;
            float resumeRadius = hostInMission ? MissionResumeRadius : FreeRoamResumeRadius;

            if (currentlySuppressing)
            {
                return distanceToHost < resumeRadius;
            }
            return distanceToHost <= suppressRadius;
        }
    }

    public readonly struct GarageBaySpot
    {
        public float X { get; }
        public float Y { get; }
        public float Z { get; }
        public float Heading { get; }

        public GarageBaySpot(float x, float y, float z, float heading)
        {
            X = x; Y = y; Z = z; Heading = heading;
        }
    }

    public sealed class ApartmentPropertyDef
    {
        public int Id { get; set; }
        public string Name { get; set; }
        public string Description { get; set; }
        public int Price { get; set; }
        public int GarageCapacity { get; set; }
        // Exterior street door & garage drive-in positions
        public float DoorX { get; set; }
        public float DoorY { get; set; }
        public float DoorZ { get; set; }
        public float DoorHeading { get; set; }
        public float DriveX { get; set; }
        public float DriveY { get; set; }
        public float DriveZ { get; set; }
        public float DriveHeading { get; set; }
        // Interior apartment & garage spawn points (base GTA V Legacy GTA Online interiors)
        public float AptIntX { get; set; }
        public float AptIntY { get; set; }
        public float AptIntZ { get; set; }
        public float AptIntHeading { get; set; }
        public float GarIntX { get; set; }
        public float GarIntY { get; set; }
        public float GarIntZ { get; set; }
        public float GarIntHeading { get; set; }
    }

    public static class ApartmentCatalog
    {
        public static readonly ApartmentPropertyDef[] Properties = new ApartmentPropertyDef[]
        {
            new ApartmentPropertyDef
            {
                Id = 0,
                Name = "Sandy Shores Starter House",
                Description = "Free 2-Car Starter Home & Garage near Sandy Shores.",
                Price = 0,
                GarageCapacity = 2,
                DoorX = 1979.4f, DoorY = 3816.2f, DoorZ = 32.4f, DoorHeading = 210f,
                DriveX = 1986.5f, DriveY = 3811.0f, DriveZ = 32.3f, DriveHeading = 210f,
                AptIntX = 261.5f, AptIntY = -999.0f, AptIntZ = -99.0f, AptIntHeading = 270f,
                GarIntX = 173.3f, GarIntY = -1003.6f, GarIntZ = -99.0f, GarIntHeading = 0f
            },
            new ApartmentPropertyDef
            {
                Id = 1,
                Name = "Paleto Bay 6-Car House",
                Description = "Cozy 6-Car mid-end home & garage in Paleto Bay.",
                Price = 15000,
                GarageCapacity = 6,
                DoorX = -14.1f, DoorY = 6558.0f, DoorZ = 33.2f, DoorHeading = 135f,
                DriveX = -19.5f, DriveY = 6551.8f, DriveZ = 31.9f, DriveHeading = 135f,
                AptIntX = 346.5f, AptIntY = -1001.5f, AptIntZ = -99.2f, AptIntHeading = 0f,
                GarIntX = 197.8f, GarIntY = -1001.5f, GarIntZ = -99.0f, GarIntHeading = 0f
            },
            new ApartmentPropertyDef
            {
                Id = 2,
                Name = "Del Perro Heights Apt 7",
                Description = "High-end Los Santos apartment with luxury 10-Car Garage.",
                Price = 35000,
                GarageCapacity = 10,
                DoorX = -1443.1f, DoorY = -545.2f, DoorZ = 34.7f, DoorHeading = 215f,
                DriveX = -1456.6f, DriveY = -509.1f, DriveZ = 31.8f, DriveHeading = 305f,
                AptIntX = -1452.2f, AptIntY = -540.6f, AptIntZ = 74.0f, AptIntHeading = 35f,
                GarIntX = 228.0f, GarIntY = -995.0f, GarIntZ = -99.0f, GarIntHeading = 0f
            },
            new ApartmentPropertyDef
            {
                Id = 3,
                Name = "Alta Street Apt 57",
                Description = "Downtown high-end apartment with 10-Car Garage.",
                Price = 40000,
                GarageCapacity = 10,
                DoorX = -268.9f, DoorY = -962.0f, DoorZ = 31.2f, DoorHeading = 250f,
                DriveX = -282.3f, DriveY = -990.5f, DriveZ = 24.1f, DriveHeading = 250f,
                AptIntX = -269.0f, AptIntY = -960.0f, AptIntZ = 77.2f, AptIntHeading = 160f,
                GarIntX = 228.0f, GarIntY = -995.0f, GarIntZ = -99.0f, GarIntHeading = 0f
            },
            new ApartmentPropertyDef
            {
                Id = 4,
                Name = "Eclipse Towers Penthouse",
                Description = "Luxury Vinewood high-rise apartment with 10-Car Garage.",
                Price = 50000,
                GarageCapacity = 10,
                DoorX = -774.2f, DoorY = 312.6f, DoorZ = 85.7f, DoorHeading = 180f,
                DriveX = -795.6f, DriveY = 308.9f, DriveZ = 85.7f, DriveHeading = 270f,
                AptIntX = -778.0f, AptIntY = 322.0f, AptIntZ = 216.8f, AptIntHeading = 180f,
                GarIntX = 228.0f, GarIntY = -995.0f, GarIntZ = -99.0f, GarIntHeading = 0f
            },
            new ApartmentPropertyDef
            {
                Id = 5,
                Name = "Integrity Way Apt 30",
                Description = "Downtown skyscraper luxury apartment with 10-Car Garage.",
                Price = 60000,
                GarageCapacity = 10,
                DoorX = -47.5f, DoorY = -585.8f, DoorZ = 37.9f, DoorHeading = 250f,
                DriveX = -32.2f, DriveY = -621.4f, DriveZ = 35.1f, DriveHeading = 160f,
                AptIntX = -18.2f, AptIntY = -589.5f, AptIntZ = 90.1f, AptIntHeading = 120f,
                GarIntX = 228.0f, GarIntY = -995.0f, GarIntZ = -99.0f, GarIntHeading = 0f
            }
        };

        private static readonly GarageBaySpot[] TwoCarBays = new GarageBaySpot[]
        {
            new GarageBaySpot(171.2f, -1001.2f, -99.0f, 180f),
            new GarageBaySpot(175.4f, -1001.2f, -99.0f, 180f)
        };

        private static readonly GarageBaySpot[] SixCarBays = new GarageBaySpot[]
        {
            new GarageBaySpot(193.6f, -996.4f, -99.4f, 270f),
            new GarageBaySpot(193.6f, -1000.4f, -99.4f, 270f),
            new GarageBaySpot(193.6f, -1004.4f, -99.4f, 270f),
            new GarageBaySpot(202.0f, -996.4f, -99.4f, 90f),
            new GarageBaySpot(202.0f, -1000.4f, -99.4f, 90f),
            new GarageBaySpot(202.0f, -1004.4f, -99.4f, 90f)
        };

        private static readonly GarageBaySpot[] TenCarBays = new GarageBaySpot[]
        {
            new GarageBaySpot(223.4f, -978.0f, -99.4f, 240f),
            new GarageBaySpot(223.4f, -982.5f, -99.4f, 240f),
            new GarageBaySpot(223.4f, -987.0f, -99.4f, 240f),
            new GarageBaySpot(223.4f, -991.5f, -99.4f, 240f),
            new GarageBaySpot(223.4f, -996.0f, -99.4f, 240f),
            new GarageBaySpot(233.1f, -978.0f, -99.4f, 120f),
            new GarageBaySpot(233.1f, -982.5f, -99.4f, 120f),
            new GarageBaySpot(233.1f, -987.0f, -99.4f, 120f),
            new GarageBaySpot(233.1f, -991.5f, -99.4f, 120f),
            new GarageBaySpot(233.1f, -996.0f, -99.4f, 120f)
        };

        public static ApartmentPropertyDef GetById(int id)
        {
            for (int i = 0; i < Properties.Length; i++)
            {
                if (Properties[i].Id == id) return Properties[i];
            }
            return Properties[0];
        }

        public static GarageBaySpot[] GetBaysForCapacity(int capacity)
        {
            if (capacity <= 2) return TwoCarBays;
            if (capacity <= 6) return SixCarBays;
            return TenCarBays;
        }
    }

    public sealed class SavedGarageVehicle
    {
        public int Slot { get; set; }
        public string DisplayName { get; set; } = "Vehicle";
        public int ModelHash { get; set; }
        public string PlateText { get; set; } = "COOP";
        public int PlateIndex { get; set; }
        public int PrimaryColor { get; set; }
        public int SecondaryColor { get; set; }
        public int PearlColor { get; set; }
        public int WheelColor { get; set; }
        public int WindowTint { get; set; }
        public int WheelType { get; set; }
        public int Livery { get; set; } = -1;
        public bool Turbo { get; set; }
        public bool Xenon { get; set; }
        public bool BulletproofTires { get; set; }
        public bool NeonEnabled { get; set; }
        public int NeonR { get; set; }
        public int NeonG { get; set; }
        public int NeonB { get; set; }
        public Dictionary<int, int> Mods { get; set; } = new Dictionary<int, int>();
    }

    public sealed class PlayerGarageState
    {
        public const int FormatVersion = 1;
        public const int MaxGaragePayloadLength = 16384;
        public const int MaxVehicleSlots = 10;

        public int OwnedPropertyMask { get; set; } = 1; // Bit 0 = free starter house
        public int ActivePropertyId { get; set; } = 0;
        public List<SavedGarageVehicle> Vehicles { get; set; } = new List<SavedGarageVehicle>();

        public bool OwnsProperty(int propId)
        {
            if (propId < 0 || propId >= ApartmentCatalog.Properties.Length) return false;
            return (OwnedPropertyMask & (1 << propId)) != 0;
        }

        public void GrantProperty(int propId)
        {
            if (propId < 0 || propId >= ApartmentCatalog.Properties.Length) return;
            OwnedPropertyMask |= (1 << propId) | 1;
        }

        public int GetEffectiveCapacity()
        {
            int cap = 2;
            for (int i = 0; i < ApartmentCatalog.Properties.Length; i++)
            {
                if (OwnsProperty(ApartmentCatalog.Properties[i].Id))
                {
                    cap = Math.Max(cap, ApartmentCatalog.Properties[i].GarageCapacity);
                }
            }
            return cap;
        }

        public SavedGarageVehicle FindBySlot(int slot)
        {
            for (int i = 0; i < Vehicles.Count; i++)
            {
                if (Vehicles[i] != null && Vehicles[i].Slot == slot) return Vehicles[i];
            }
            return null;
        }

        public int FindFirstFreeSlot()
        {
            int cap = GetEffectiveCapacity();
            for (int s = 0; s < cap; s++)
            {
                if (FindBySlot(s) == null) return s;
            }
            return -1;
        }

        public void UpsertVehicle(SavedGarageVehicle veh)
        {
            if (veh == null || veh.ModelHash == 0 || veh.Slot < 0 || veh.Slot >= MaxVehicleSlots) return;
            for (int i = 0; i < Vehicles.Count; i++)
            {
                if (Vehicles[i] != null && Vehicles[i].Slot == veh.Slot)
                {
                    Vehicles[i] = veh;
                    return;
                }
            }
            Vehicles.Add(veh);
            Vehicles.Sort((a, b) => a.Slot.CompareTo(b.Slot));
        }

        public bool RemoveSlot(int slot)
        {
            for (int i = 0; i < Vehicles.Count; i++)
            {
                if (Vehicles[i] != null && Vehicles[i].Slot == slot)
                {
                    Vehicles.RemoveAt(i);
                    return true;
                }
            }
            return false;
        }

        public string Serialize()
        {
            var sb = new StringBuilder(512);
            sb.Append("gv=").Append(FormatVersion)
              .Append(";own=").Append(OwnedPropertyMask | 1)
              .Append(";act=").Append(ActivePropertyId);

            int count = Math.Min(Vehicles.Count, MaxVehicleSlots);
            for (int i = 0; i < count; i++)
            {
                SavedGarageVehicle v = Vehicles[i];
                if (v == null || v.ModelHash == 0) continue;
                string safeName = SanitizeToken(v.DisplayName, 24, "Vehicle");
                string safePlate = SanitizeToken(v.PlateText, 8, "COOP");
                int flags = (v.Turbo ? 1 : 0) | (v.Xenon ? 2 : 0) | (v.BulletproofTires ? 4 : 0) | (v.NeonEnabled ? 8 : 0);

                sb.Append('\n').Append("c=")
                  .Append(v.Slot.ToString(CultureInfo.InvariantCulture)).Append('|')
                  .Append(safeName).Append('|')
                  .Append(v.ModelHash.ToString(CultureInfo.InvariantCulture)).Append('|')
                  .Append(safePlate).Append('|')
                  .Append(v.PlateIndex.ToString(CultureInfo.InvariantCulture)).Append('|')
                  .Append(v.PrimaryColor.ToString(CultureInfo.InvariantCulture)).Append('|')
                  .Append(v.SecondaryColor.ToString(CultureInfo.InvariantCulture)).Append('|')
                  .Append(v.PearlColor.ToString(CultureInfo.InvariantCulture)).Append('|')
                  .Append(v.WheelColor.ToString(CultureInfo.InvariantCulture)).Append('|')
                  .Append(v.WindowTint.ToString(CultureInfo.InvariantCulture)).Append('|')
                  .Append(v.WheelType.ToString(CultureInfo.InvariantCulture)).Append('|')
                  .Append(v.Livery.ToString(CultureInfo.InvariantCulture)).Append('|')
                  .Append(flags.ToString(CultureInfo.InvariantCulture)).Append('|')
                  .Append(v.NeonR.ToString(CultureInfo.InvariantCulture)).Append(',')
                  .Append(v.NeonG.ToString(CultureInfo.InvariantCulture)).Append(',')
                  .Append(v.NeonB.ToString(CultureInfo.InvariantCulture)).Append('|');

                if (v.Mods != null && v.Mods.Count > 0)
                {
                    bool first = true;
                    foreach (KeyValuePair<int, int> kv in v.Mods)
                    {
                        if (kv.Key < 0 || kv.Key > 64 || kv.Value < 0) continue;
                        if (!first) sb.Append(',');
                        first = false;
                        sb.Append(kv.Key.ToString(CultureInfo.InvariantCulture)).Append(':')
                          .Append(kv.Value.ToString(CultureInfo.InvariantCulture));
                    }
                }
            }
            return sb.ToString();
        }

        public static PlayerGarageState Deserialize(string raw)
        {
            var state = new PlayerGarageState();
            if (string.IsNullOrWhiteSpace(raw) || raw.Length > MaxGaragePayloadLength) return state;

            string[] lines = raw.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
            for (int i = 0; i < lines.Length; i++)
            {
                string line = lines[i].Trim();
                if (line.StartsWith("gv=", StringComparison.Ordinal))
                {
                    ParseHeaderLine(line, state);
                }
                else if (line.StartsWith("c=", StringComparison.Ordinal) && state.Vehicles.Count < MaxVehicleSlots)
                {
                    if (TryParseVehicleLine(line.Substring(2), out SavedGarageVehicle veh))
                    {
                        state.UpsertVehicle(veh);
                    }
                }
            }

            state.OwnedPropertyMask |= 1;
            if (!state.OwnsProperty(state.ActivePropertyId)) state.ActivePropertyId = 0;
            return state;
        }

        private static void ParseHeaderLine(string line, PlayerGarageState state)
        {
            string[] parts = line.Split(';');
            for (int i = 0; i < parts.Length; i++)
            {
                int eq = parts[i].IndexOf('=');
                if (eq <= 0) continue;
                string k = parts[i].Substring(0, eq).Trim();
                string v = parts[i].Substring(eq + 1).Trim();
                if (!int.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out int num)) continue;
                if (k == "own") state.OwnedPropertyMask = num | 1;
                else if (k == "act") state.ActivePropertyId = num;
            }
        }

        private static bool TryParseVehicleLine(string payload, out SavedGarageVehicle veh)
        {
            veh = null;
            string[] f = payload.Split('|');
            if (f.Length < 14) return false;
            if (!TryInt(f[0], out int slot) || slot < 0 || slot >= MaxVehicleSlots) return false;
            if (!TryInt(f[2], out int modelHash) || modelHash == 0) return false;

            TryInt(f[4], out int plateIdx);
            TryInt(f[5], out int prim);
            TryInt(f[6], out int sec);
            TryInt(f[7], out int pearl);
            TryInt(f[8], out int wheelCol);
            TryInt(f[9], out int winTint);
            TryInt(f[10], out int wheelType);
            if (!TryInt(f[11], out int livery)) livery = -1;
            TryInt(f[12], out int flags);

            int nr = 0, ng = 0, nb = 0;
            string[] rgb = f[13].Split(',');
            if (rgb.Length >= 3)
            {
                TryInt(rgb[0], out nr);
                TryInt(rgb[1], out ng);
                TryInt(rgb[2], out nb);
            }

            var mods = new Dictionary<int, int>();
            if (f.Length >= 15 && !string.IsNullOrEmpty(f[14]))
            {
                string[] mParts = f[14].Split(',');
                for (int m = 0; m < mParts.Length && m < 64; m++)
                {
                    string[] kv = mParts[m].Split(':');
                    if (kv.Length == 2 && TryInt(kv[0], out int mSlot) && TryInt(kv[1], out int mVal) &&
                        mSlot >= 0 && mSlot <= 64 && mVal >= 0)
                    {
                        mods[mSlot] = mVal;
                    }
                }
            }

            veh = new SavedGarageVehicle
            {
                Slot = slot,
                DisplayName = SanitizeToken(f[1], 24, "Vehicle"),
                ModelHash = modelHash,
                PlateText = SanitizeToken(f[3], 8, "COOP"),
                PlateIndex = Math.Max(0, Math.Min(5, plateIdx)),
                PrimaryColor = prim,
                SecondaryColor = sec,
                PearlColor = pearl,
                WheelColor = wheelCol,
                WindowTint = Math.Max(0, Math.Min(6, winTint)),
                WheelType = Math.Max(0, Math.Min(12, wheelType)),
                Livery = livery,
                Turbo = (flags & 1) != 0,
                Xenon = (flags & 2) != 0,
                BulletproofTires = (flags & 4) != 0,
                NeonEnabled = (flags & 8) != 0,
                NeonR = ClampByte(nr),
                NeonG = ClampByte(ng),
                NeonB = ClampByte(nb),
                Mods = mods
            };
            return true;
        }

        private static bool TryInt(string s, out int value) =>
            int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out value);

        private static int ClampByte(int v) => v < 0 ? 0 : (v > 255 ? 255 : v);

        private static string SanitizeToken(string raw, int maxLen, string fallback)
        {
            if (string.IsNullOrWhiteSpace(raw)) return fallback;
            var sb = new StringBuilder(Math.Min(raw.Length, maxLen));
            for (int i = 0; i < raw.Length && sb.Length < maxLen; i++)
            {
                char c = raw[i];
                if (c == '|' || c == ';' || c == '\r' || c == '\n' || c == '=' || c == ',') continue;
                if (c >= 32 && c <= 126) sb.Append(c);
            }
            string s = sb.ToString().Trim();
            return string.IsNullOrEmpty(s) ? fallback : s;
        }
    }

    public interface IGaragePersistence
    {
        bool SaveGarage(string username, string garageData);
        string LoadGarage(string username);
    }

    // Pure, testable server coordinator for per-player personal garage & apartment persistence.
    public sealed class PersonalGarageRouter
    {
        private readonly object _lock = new object();
        private readonly SaveRateLimiter _rateLimiter;
        private readonly IServerSessionTransport _transport;
        private readonly IGaragePersistence _persistence;
        private readonly SessionMembership _membership;

        public PersonalGarageRouter(
            IServerSessionTransport transport,
            IGaragePersistence persistence,
            int maxSavesPerWindow = 6,
            int windowSeconds = 5,
            SessionMembership membership = null)
        {
            _transport = transport ?? throw new ArgumentNullException(nameof(transport));
            _persistence = persistence ?? throw new ArgumentNullException(nameof(persistence));
            _rateLimiter = new SaveRateLimiter(maxSavesPerWindow, windowSeconds);
            _membership = membership;
        }

        private bool IsPeerAccepted(int playerId) => _membership == null || _membership.IsAccepted(playerId);

        public void HandlePlayerDisconnected(int playerId)
        {
            lock (_lock) { _rateLimiter.Remove(playerId); }
        }

        public bool HandleGarageSave(int playerId, string username, object[] args, DateTime nowUtc)
        {
            if (!IsPeerAccepted(playerId)) return false;

            string rawPayload = (args != null && args.Length > 0) ? args[0] as string : null;
            if (string.IsNullOrWhiteSpace(rawPayload)) return false;
            if (rawPayload.Length > PlayerGarageState.MaxGaragePayloadLength)
            {
                _transport.LogWarning($"[GarageServer] Rejected oversized garage save ({rawPayload.Length} chars) from '{username}'");
                return false;
            }

            bool allowed;
            lock (_lock) { allowed = _rateLimiter.Allow(playerId, nowUtc); }
            if (!allowed)
            {
                _transport.LogWarning($"[GarageServer] Rate-limited garage save from '{username}' (id={playerId})");
                return false;
            }

            // Round-trip through canonical parser so only clean, bounded garage payloads are persisted
            string normalized = PlayerGarageState.Deserialize(rawPayload).Serialize();
            if (!_persistence.SaveGarage(username ?? string.Empty, normalized))
            {
                return false;
            }
            _transport.LogInfo($"[GarageServer] Saved garage for '{username}' (id={playerId}, chars={normalized.Length})");
            return true;
        }

        public void HandleGarageReq(int playerId, string username)
        {
            if (!IsPeerAccepted(playerId)) return;
            string saved = _persistence.LoadGarage(username ?? string.Empty) ?? string.Empty;
            _transport.SendToClient(playerId, CoopEvents.GarageLoad, saved);
        }

        public void Clear()
        {
            lock (_lock) { _rateLimiter.Clear(); }
        }
    }
}
