using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace GrandCoopV.Core
{
    public enum WorldDiffSeverity
    {
        Low = 0,
        Medium = 1,
        High = 2
    }

    public sealed class WorldDiffAlert
    {
        public WorldDiffSeverity Severity { get; }
        public string Code { get; }
        public string Detail { get; }

        public WorldDiffAlert(WorldDiffSeverity severity, string code, string detail)
        {
            Severity = severity;
            Code = code ?? string.Empty;
            Detail = detail ?? string.Empty;
        }
    }

    public sealed class WorldTelemetrySnapshot
    {
        public string Role { get; set; } = string.Empty;
        public string Username { get; set; } = string.Empty;
        public long UtcMs { get; set; }

        public float PosX { get; set; }
        public float PosY { get; set; }
        public float PosZ { get; set; }
        public float Heading { get; set; }
        public int ModelHash { get; set; }
        public int Health { get; set; }
        public uint WeaponHash { get; set; }
        public bool InVehicle { get; set; }
        public int VehicleModelHash { get; set; }
        public int VehicleSyncId { get; set; }
        public int SeatIndex { get; set; } = -2;
        public float HeightAboveGround { get; set; }
        public int InteriorId { get; set; }
        public int RoomKey { get; set; }
        public bool IsDead { get; set; }
        public bool IsRagdoll { get; set; }
        public bool IsVisible { get; set; } = true;
        public bool ControlEnabled { get; set; } = true;
        public bool FadedOut { get; set; }

        public bool MissionActive { get; set; }
        public bool CutsceneActive { get; set; }
        public bool CutscenePlaying { get; set; }
        public bool BuddyCutscene { get; set; }
        public string CutsceneName { get; set; } = string.Empty;
        public bool SpeechPlaying { get; set; }
        public bool ScriptedConvOngoing { get; set; }
        public bool SubtitleDisplayed { get; set; }
        public string LastDialogueTag { get; set; } = string.Empty;
        public int WeatherHash { get; set; }
        public int ClockHour { get; set; }
        public int ClockMinute { get; set; }
        public int WantedLevel { get; set; }
        public string RadioStation { get; set; } = string.Empty;
        public bool HasObjBlip { get; set; }
        public float ObjX { get; set; }
        public float ObjY { get; set; }
        public float ObjZ { get; set; }

        public bool PeerPresent { get; set; }
        public float PeerDriftMeters { get; set; }
        public bool PeerVisible { get; set; } = true;
        public bool PeerDead { get; set; }
        public bool PeerRagdoll { get; set; }
        public bool PeerInVehicle { get; set; }
        public uint PeerWeaponHash { get; set; }

        public int VehCount { get; set; }
        public int RemoteVehCount { get; set; }
        public int MissionVehCount { get; set; }
        public int DuplicateVehPairs { get; set; }
        public int AirborneGroundVehCount { get; set; }
        public string VehSummary { get; set; } = string.Empty;

        public int PedCount { get; set; }
        public int RemotePedCount { get; set; }
        public int MissionPedCount { get; set; }
        public int DuplicatePedPairs { get; set; }
        public int InvisibleRemotePedCount { get; set; }
        public int FloatingPedCount { get; set; }

        public int MissionPropCount { get; set; }
        public int MissionPropMirrorCount { get; set; }
        public int OrphanWeaponCount { get; set; }
        public int NearbyOpenDoorCount { get; set; }

        public string Serialize()
        {
            var sb = new StringBuilder(512);
            Append(sb, "role", Role);
            Append(sb, "user", Username);
            Append(sb, "utc", UtcMs.ToString(CultureInfo.InvariantCulture));
            Append(sb, "pos", F(PosX) + "," + F(PosY) + "," + F(PosZ));
            Append(sb, "hdg", F(Heading));
            Append(sb, "mod", ModelHash.ToString("X", CultureInfo.InvariantCulture));
            Append(sb, "hp", Health.ToString(CultureInfo.InvariantCulture));
            Append(sb, "wep", WeaponHash.ToString("X", CultureInfo.InvariantCulture));
            Append(sb, "inV", B(InVehicle));
            Append(sb, "vMod", VehicleModelHash.ToString("X", CultureInfo.InvariantCulture));
            Append(sb, "vSid", VehicleSyncId.ToString(CultureInfo.InvariantCulture));
            Append(sb, "seat", SeatIndex.ToString(CultureInfo.InvariantCulture));
            Append(sb, "hAbv", F(HeightAboveGround));
            Append(sb, "intId", InteriorId.ToString(CultureInfo.InvariantCulture));
            Append(sb, "room", RoomKey.ToString(CultureInfo.InvariantCulture));
            Append(sb, "dead", B(IsDead));
            Append(sb, "rag", B(IsRagdoll));
            Append(sb, "vis", B(IsVisible));
            Append(sb, "ctrl", B(ControlEnabled));
            Append(sb, "fade", B(FadedOut));
            Append(sb, "miss", B(MissionActive));
            Append(sb, "csA", B(CutsceneActive));
            Append(sb, "csP", B(CutscenePlaying));
            Append(sb, "bCs", B(BuddyCutscene));
            Append(sb, "csN", San(CutsceneName));
            Append(sb, "spch", B(SpeechPlaying));
            Append(sb, "conv", B(ScriptedConvOngoing));
            Append(sb, "sub", B(SubtitleDisplayed));
            Append(sb, "dlg", San(LastDialogueTag));
            Append(sb, "wth", WeatherHash.ToString("X", CultureInfo.InvariantCulture));
            Append(sb, "clk", ClockHour.ToString(CultureInfo.InvariantCulture) + ":" + ClockMinute.ToString(CultureInfo.InvariantCulture));
            Append(sb, "wnt", WantedLevel.ToString(CultureInfo.InvariantCulture));
            Append(sb, "rad", San(RadioStation));
            Append(sb, "oBlp", B(HasObjBlip));
            Append(sb, "oPos", F(ObjX) + "," + F(ObjY) + "," + F(ObjZ));
            Append(sb, "pOk", B(PeerPresent));
            Append(sb, "pDrf", F(PeerDriftMeters));
            Append(sb, "pVis", B(PeerVisible));
            Append(sb, "pDed", B(PeerDead));
            Append(sb, "pRag", B(PeerRagdoll));
            Append(sb, "pInV", B(PeerInVehicle));
            Append(sb, "pWep", PeerWeaponHash.ToString("X", CultureInfo.InvariantCulture));
            Append(sb, "vCnt", VehCount.ToString(CultureInfo.InvariantCulture));
            Append(sb, "vRem", RemoteVehCount.ToString(CultureInfo.InvariantCulture));
            Append(sb, "vMis", MissionVehCount.ToString(CultureInfo.InvariantCulture));
            Append(sb, "vDup", DuplicateVehPairs.ToString(CultureInfo.InvariantCulture));
            Append(sb, "vAir", AirborneGroundVehCount.ToString(CultureInfo.InvariantCulture));
            Append(sb, "vSum", San(VehSummary));
            Append(sb, "nCnt", PedCount.ToString(CultureInfo.InvariantCulture));
            Append(sb, "nRem", RemotePedCount.ToString(CultureInfo.InvariantCulture));
            Append(sb, "nMis", MissionPedCount.ToString(CultureInfo.InvariantCulture));
            Append(sb, "nDup", DuplicatePedPairs.ToString(CultureInfo.InvariantCulture));
            Append(sb, "nInv", InvisibleRemotePedCount.ToString(CultureInfo.InvariantCulture));
            Append(sb, "nFlt", FloatingPedCount.ToString(CultureInfo.InvariantCulture));
            Append(sb, "mPrp", MissionPropCount.ToString(CultureInfo.InvariantCulture));
            Append(sb, "mMir", MissionPropMirrorCount.ToString(CultureInfo.InvariantCulture));
            Append(sb, "oWep", OrphanWeaponCount.ToString(CultureInfo.InvariantCulture));
            Append(sb, "door", NearbyOpenDoorCount.ToString(CultureInfo.InvariantCulture));
            return sb.ToString();
        }

        public static bool TryDeserialize(string text, out WorldTelemetrySnapshot snap)
        {
            snap = null;
            if (string.IsNullOrWhiteSpace(text)) return false;

            var s = new WorldTelemetrySnapshot();
            int detailStart = text.IndexOfAny(new[] { '\r', '\n' });
            string header = detailStart >= 0 ? text.Substring(0, detailStart) : text;
            string[] parts = header.Split('|');
            int parsed = 0;
            for (int i = 0; i < parts.Length; i++)
            {
                string kv = parts[i];
                int eq = kv.IndexOf('=');
                if (eq <= 0) continue;
                string k = kv.Substring(0, eq);
                string v = kv.Substring(eq + 1);
                if (ApplyField(s, k, v)) parsed++;
            }
            if (parsed < 8) return false;
            snap = s;
            return true;
        }

        private static bool ApplyField(WorldTelemetrySnapshot s, string k, string v)
        {
            switch (k)
            {
                case "role": s.Role = v; return true;
                case "user": s.Username = v; return true;
                case "utc": s.UtcMs = ParseLong(v); return true;
                case "pos": ParseVec3(v, out float px, out float py, out float pz); s.PosX = px; s.PosY = py; s.PosZ = pz; return true;
                case "hdg": s.Heading = ParseFloat(v); return true;
                case "mod": s.ModelHash = ParseHexInt(v); return true;
                case "hp": s.Health = ParseInt(v); return true;
                case "wep": s.WeaponHash = ParseHexUInt(v); return true;
                case "inV": s.InVehicle = v == "1"; return true;
                case "vMod": s.VehicleModelHash = ParseHexInt(v); return true;
                case "vSid": s.VehicleSyncId = ParseInt(v); return true;
                case "seat": s.SeatIndex = ParseInt(v); return true;
                case "hAbv": s.HeightAboveGround = ParseFloat(v); return true;
                case "intId": s.InteriorId = ParseInt(v); return true;
                case "room": s.RoomKey = ParseInt(v); return true;
                case "dead": s.IsDead = v == "1"; return true;
                case "rag": s.IsRagdoll = v == "1"; return true;
                case "vis": s.IsVisible = v == "1"; return true;
                case "ctrl": s.ControlEnabled = v == "1"; return true;
                case "fade": s.FadedOut = v == "1"; return true;
                case "miss": s.MissionActive = v == "1"; return true;
                case "csA": s.CutsceneActive = v == "1"; return true;
                case "csP": s.CutscenePlaying = v == "1"; return true;
                case "bCs": s.BuddyCutscene = v == "1"; return true;
                case "csN": s.CutsceneName = v; return true;
                case "spch": s.SpeechPlaying = v == "1"; return true;
                case "conv": s.ScriptedConvOngoing = v == "1"; return true;
                case "sub": s.SubtitleDisplayed = v == "1"; return true;
                case "dlg": s.LastDialogueTag = v; return true;
                case "wth": s.WeatherHash = ParseHexInt(v); return true;
                case "clk": ParseClock(v, out int h, out int m); s.ClockHour = h; s.ClockMinute = m; return true;
                case "wnt": s.WantedLevel = ParseInt(v); return true;
                case "rad": s.RadioStation = v; return true;
                case "oBlp": s.HasObjBlip = v == "1"; return true;
                case "oPos": ParseVec3(v, out float ox, out float oy, out float oz); s.ObjX = ox; s.ObjY = oy; s.ObjZ = oz; return true;
                case "pOk": s.PeerPresent = v == "1"; return true;
                case "pDrf": s.PeerDriftMeters = ParseFloat(v); return true;
                case "pVis": s.PeerVisible = v == "1"; return true;
                case "pDed": s.PeerDead = v == "1"; return true;
                case "pRag": s.PeerRagdoll = v == "1"; return true;
                case "pInV": s.PeerInVehicle = v == "1"; return true;
                case "pWep": s.PeerWeaponHash = ParseHexUInt(v); return true;
                case "vCnt": s.VehCount = ParseInt(v); return true;
                case "vRem": s.RemoteVehCount = ParseInt(v); return true;
                case "vMis": s.MissionVehCount = ParseInt(v); return true;
                case "vDup": s.DuplicateVehPairs = ParseInt(v); return true;
                case "vAir": s.AirborneGroundVehCount = ParseInt(v); return true;
                case "vSum": s.VehSummary = v; return true;
                case "nCnt": s.PedCount = ParseInt(v); return true;
                case "nRem": s.RemotePedCount = ParseInt(v); return true;
                case "nMis": s.MissionPedCount = ParseInt(v); return true;
                case "nDup": s.DuplicatePedPairs = ParseInt(v); return true;
                case "nInv": s.InvisibleRemotePedCount = ParseInt(v); return true;
                case "nFlt": s.FloatingPedCount = ParseInt(v); return true;
                case "mPrp": s.MissionPropCount = ParseInt(v); return true;
                case "mMir": s.MissionPropMirrorCount = ParseInt(v); return true;
                case "oWep": s.OrphanWeaponCount = ParseInt(v); return true;
                case "door": s.NearbyOpenDoorCount = ParseInt(v); return true;
                default: return false;
            }
        }

        private static void Append(StringBuilder sb, string key, string val)
        {
            if (sb.Length > 0) sb.Append('|');
            sb.Append(key).Append('=').Append(val ?? string.Empty);
        }

        private static string B(bool v) => v ? "1" : "0";
        private static string F(float v) => v.ToString("F1", CultureInfo.InvariantCulture);

        private static string San(string raw)
        {
            if (string.IsNullOrEmpty(raw)) return string.Empty;
            var sb = new StringBuilder(raw.Length);
            for (int i = 0; i < raw.Length && sb.Length < 140; i++)
            {
                char c = raw[i];
                if (c == '|' || c == '\r' || c == '\n' || c == '=') sb.Append('_');
                else if (c >= 32 && c < 127) sb.Append(c);
            }
            return sb.ToString();
        }

        private static int ParseInt(string v) => int.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out int r) ? r : 0;
        private static long ParseLong(string v) => long.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out long r) ? r : 0L;
        private static float ParseFloat(string v) => float.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out float r) ? r : 0f;
        private static int ParseHexInt(string v) => int.TryParse(v, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int r) ? r : 0;
        private static uint ParseHexUInt(string v) => uint.TryParse(v, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out uint r) ? r : 0u;

        private static void ParseVec3(string v, out float x, out float y, out float z)
        {
            x = y = z = 0f;
            if (string.IsNullOrEmpty(v)) return;
            string[] p = v.Split(',');
            if (p.Length >= 3)
            {
                x = ParseFloat(p[0]);
                y = ParseFloat(p[1]);
                z = ParseFloat(p[2]);
            }
        }

        private static void ParseClock(string v, out int h, out int m)
        {
            h = m = 0;
            if (string.IsNullOrEmpty(v)) return;
            string[] p = v.Split(':');
            if (p.Length >= 2)
            {
                h = ParseInt(p[0]);
                m = ParseInt(p[1]);
            }
        }
    }

    public sealed class WorldDiffReport
    {
        public WorldTelemetrySnapshot Host { get; }
        public WorldTelemetrySnapshot Partner { get; }
        public float PeerDistanceMeters { get; }
        public long SkewMs { get; }
        public IReadOnlyList<WorldDiffAlert> Alerts { get; }

        public WorldDiffReport(
            WorldTelemetrySnapshot host,
            WorldTelemetrySnapshot partner,
            float peerDistanceMeters,
            long skewMs,
            IReadOnlyList<WorldDiffAlert> alerts)
        {
            Host = host;
            Partner = partner;
            PeerDistanceMeters = peerDistanceMeters;
            SkewMs = skewMs;
            Alerts = alerts ?? Array.Empty<WorldDiffAlert>();
        }

        public string FormatSummary()
        {
            var sb = new StringBuilder(1024);
            sb.AppendFormat(CultureInfo.InvariantCulture,
                "WORLD_DIFF dist={0:F1}m skew={1}ms alerts={2} mission={3}\n",
                PeerDistanceMeters, SkewMs, Alerts.Count, Host.MissionActive ? 1 : 0);
            sb.AppendFormat(CultureInfo.InvariantCulture,
                "  HOST({0}): pos=({1:F1},{2:F1},{3:F1}) hAbv={4:F1} int={5} inV={6}(sid={7}) cs={8}/{9}({10}) dlg={11}(spch={12},conv={13},sub={14}) vehs={15}(rem={16},dup={17},air={18}) peds={19}(mis={20},dup={21},flt={22}) props={23} oWep={24} doors={25} wth=0x{26:X} clk={27:D2}:{28:D2} wnt={29} rad={30}\n",
                Host.Username, Host.PosX, Host.PosY, Host.PosZ, Host.HeightAboveGround, Host.InteriorId,
                Host.InVehicle ? 1 : 0, Host.VehicleSyncId, Host.CutsceneActive ? 1 : 0, Host.CutscenePlaying ? 1 : 0, Host.CutsceneName,
                Host.LastDialogueTag, Host.SpeechPlaying ? 1 : 0, Host.ScriptedConvOngoing ? 1 : 0, Host.SubtitleDisplayed ? 1 : 0,
                Host.VehCount, Host.RemoteVehCount, Host.DuplicateVehPairs, Host.AirborneGroundVehCount,
                Host.PedCount, Host.MissionPedCount, Host.DuplicatePedPairs, Host.FloatingPedCount,
                Host.MissionPropCount, Host.OrphanWeaponCount, Host.NearbyOpenDoorCount,
                Host.WeatherHash, Host.ClockHour, Host.ClockMinute, Host.WantedLevel, Host.RadioStation);
            sb.AppendFormat(CultureInfo.InvariantCulture,
                "  PARTNER({0}): pos=({1:F1},{2:F1},{3:F1}) hAbv={4:F1} int={5} inV={6}(sid={7}) cs={8}/{9}({10}) dlg={11}(spch={12},conv={13},sub={14}) vehs={15}(rem={16},dup={17},air={18}) peds={19}(rem={20},dup={21},flt={22}) mirrors={23} oWep={24} doors={25} wth=0x{26:X} clk={27:D2}:{28:D2} wnt={29} rad={30}\n",
                Partner.Username, Partner.PosX, Partner.PosY, Partner.PosZ, Partner.HeightAboveGround, Partner.InteriorId,
                Partner.InVehicle ? 1 : 0, Partner.VehicleSyncId, Partner.CutscenePlaying ? 1 : 0, Partner.BuddyCutscene ? 1 : 0, Partner.CutsceneName,
                Partner.LastDialogueTag, Partner.SpeechPlaying ? 1 : 0, Partner.ScriptedConvOngoing ? 1 : 0, Partner.SubtitleDisplayed ? 1 : 0,
                Partner.VehCount, Partner.RemoteVehCount, Partner.DuplicateVehPairs, Partner.AirborneGroundVehCount,
                Partner.PedCount, Partner.RemotePedCount, Partner.DuplicatePedPairs, Partner.FloatingPedCount,
                Partner.MissionPropMirrorCount, Partner.OrphanWeaponCount, Partner.NearbyOpenDoorCount,
                Partner.WeatherHash, Partner.ClockHour, Partner.ClockMinute, Partner.WantedLevel, Partner.RadioStation);
            if (!string.IsNullOrEmpty(Host.VehSummary)) sb.AppendLine("  HOST_VEHS: " + Host.VehSummary);
            if (!string.IsNullOrEmpty(Partner.VehSummary)) sb.AppendLine("  PARTNER_VEHS: " + Partner.VehSummary);
            for (int i = 0; i < Alerts.Count; i++)
            {
                WorldDiffAlert a = Alerts[i];
                sb.AppendFormat(CultureInfo.InvariantCulture, "  ALERT[{0}] {1}: {2}\n", a.Severity, a.Code, a.Detail);
            }
            return sb.ToString();
        }
    }

    // Pure side-by-side Host vs Partner world-state divergence analyzer.
    // Flags missing peers, duplicates, airborne cars, void falls, interior/cutscene/dialogue/prop/world mismatches.
    public static class WorldDiffAnalyzer
    {
        public static WorldDiffReport Compare(WorldTelemetrySnapshot host, WorldTelemetrySnapshot partner, long maxSkewMs = 9000)
        {
            if (host == null || partner == null) return null;
            long skew = Math.Abs(host.UtcMs - partner.UtcMs);
            if (maxSkewMs > 0 && skew > maxSkewMs) return null;

            float dx = host.PosX - partner.PosX;
            float dy = host.PosY - partner.PosY;
            float dz = host.PosZ - partner.PosZ;
            float dist = (float)Math.Sqrt((double)dx * dx + (double)dy * dy + (double)dz * dz);

            var alerts = new List<WorldDiffAlert>();
            bool inCutscene = host.CutsceneActive || host.CutscenePlaying || partner.BuddyCutscene || partner.CutscenePlaying;

            CheckPeerPresenceAndPose(host, partner, dist, inCutscene, alerts);
            CheckEntitiesAndPhysics(host, partner, dist, inCutscene, alerts);
            CheckWorldAndMissionParity(host, partner, dist, inCutscene, alerts);

            return new WorldDiffReport(host, partner, dist, skew, alerts);
        }

        private static void CheckPeerPresenceAndPose(
            WorldTelemetrySnapshot host, WorldTelemetrySnapshot partner, float dist, bool inCutscene, List<WorldDiffAlert> alerts)
        {
            if (!inCutscene && dist < 110f)
            {
                if (!host.PeerPresent)
                    alerts.Add(new WorldDiffAlert(WorldDiffSeverity.High, "HOST_PEER_MISSING", $"Host sees Partner MainPed=NULL at {dist:F1}m"));
                if (!partner.PeerPresent)
                    alerts.Add(new WorldDiffAlert(WorldDiffSeverity.High, "PARTNER_PEER_MISSING", $"Partner sees Host MainPed=NULL at {dist:F1}m"));
                if (host.PeerPresent && !host.PeerVisible)
                    alerts.Add(new WorldDiffAlert(WorldDiffSeverity.High, "HOST_SEES_INVISIBLE_PEER", $"Host sees Partner invisible at {dist:F1}m"));
                if (partner.PeerPresent && !partner.PeerVisible)
                    alerts.Add(new WorldDiffAlert(WorldDiffSeverity.High, "PARTNER_SEES_INVISIBLE_PEER", $"Partner sees Host invisible at {dist:F1}m"));
                if (host.PeerPresent && host.PeerDriftMeters > 7.0f)
                    alerts.Add(new WorldDiffAlert(WorldDiffSeverity.Medium, "HOST_PEER_DRIFT", $"Partner ped drifts {host.PeerDriftMeters:F1}m on Host"));
                if (partner.PeerPresent && partner.PeerDriftMeters > 7.0f)
                    alerts.Add(new WorldDiffAlert(WorldDiffSeverity.Medium, "PARTNER_PEER_DRIFT", $"Host ped drifts {partner.PeerDriftMeters:F1}m on Partner"));
            }

            if (!partner.InVehicle && (partner.PosZ < -25f || (partner.HeightAboveGround > 5.0f && partner.IsRagdoll)))
                alerts.Add(new WorldDiffAlert(WorldDiffSeverity.High, "PARTNER_FALLING_VOID", $"Partner posZ={partner.PosZ:F1} hAbv={partner.HeightAboveGround:F1}m"));

            if (!inCutscene && host.ControlEnabled && !host.FadedOut && (!partner.ControlEnabled || partner.FadedOut))
                alerts.Add(new WorldDiffAlert(WorldDiffSeverity.High, "PARTNER_STUCK_LOCKED", $"Partner ctrl={(partner.ControlEnabled ? 1 : 0)} fade={(partner.FadedOut ? 1 : 0)} while Host is free"));
        }

        private static void CheckEntitiesAndPhysics(
            WorldTelemetrySnapshot host, WorldTelemetrySnapshot partner, float dist, bool inCutscene, List<WorldDiffAlert> alerts)
        {
            if (host.DuplicateVehPairs > 0)
                alerts.Add(new WorldDiffAlert(WorldDiffSeverity.High, "HOST_DUP_VEH", $"Host has {host.DuplicateVehPairs} overlapping duplicate vehicle pair(s)"));
            if (partner.DuplicateVehPairs > 0)
                alerts.Add(new WorldDiffAlert(WorldDiffSeverity.High, "PARTNER_DUP_VEH", $"Partner has {partner.DuplicateVehPairs} overlapping duplicate vehicle pair(s)"));

            if (host.DuplicatePedPairs > 0)
                alerts.Add(new WorldDiffAlert(WorldDiffSeverity.Medium, "HOST_DUP_PED", $"Host has {host.DuplicatePedPairs} overlapping duplicate ped pair(s)"));
            if (partner.DuplicatePedPairs > 0)
                alerts.Add(new WorldDiffAlert(WorldDiffSeverity.Medium, "PARTNER_DUP_PED", $"Partner has {partner.DuplicatePedPairs} overlapping duplicate ped pair(s)"));

            if (host.AirborneGroundVehCount > 0)
                alerts.Add(new WorldDiffAlert(WorldDiffSeverity.High, "HOST_AIRBORNE_CAR", $"Host sees {host.AirborneGroundVehCount} airborne ground car(s)"));
            if (partner.AirborneGroundVehCount > 0)
                alerts.Add(new WorldDiffAlert(WorldDiffSeverity.High, "PARTNER_AIRBORNE_CAR", $"Partner sees {partner.AirborneGroundVehCount} airborne ground car(s)"));

            if (host.OrphanWeaponCount > 0)
                alerts.Add(new WorldDiffAlert(WorldDiffSeverity.Medium, "HOST_FLOATING_WEAPON", $"Host sees {host.OrphanWeaponCount} orphan weapon prop(s)"));
            if (partner.OrphanWeaponCount > 0)
                alerts.Add(new WorldDiffAlert(WorldDiffSeverity.Medium, "PARTNER_FLOATING_WEAPON", $"Partner sees {partner.OrphanWeaponCount} orphan weapon prop(s)"));

            if (!inCutscene && dist < 45f && host.VehCount > 0 && partner.VehCount == 0)
                alerts.Add(new WorldDiffAlert(WorldDiffSeverity.High, "PARTNER_MISSING_VEHS", $"Host sees {host.VehCount} vehicles at {dist:F1}m but Partner sees 0"));

            if (!inCutscene && host.MissionActive && dist < 55f && host.MissionPedCount >= 3 && partner.RemotePedCount == 0)
                alerts.Add(new WorldDiffAlert(WorldDiffSeverity.High, "PARTNER_MISSING_MISSION_PEDS", $"Host has {host.MissionPedCount} mission peds at {dist:F1}m but Partner has 0 remote peds"));

            if (!inCutscene && host.MissionActive && dist < 110f && host.MissionPropCount > 0 && partner.MissionPropMirrorCount == 0)
                alerts.Add(new WorldDiffAlert(WorldDiffSeverity.Medium, "MISSION_PROP_MIRROR_MISSING", $"Host has {host.MissionPropCount} mission prop(s) but Partner has 0 mirrors"));
        }

        private static void CheckWorldAndMissionParity(
            WorldTelemetrySnapshot host, WorldTelemetrySnapshot partner, float dist, bool inCutscene, List<WorldDiffAlert> alerts)
        {
            if (!inCutscene && dist < 25f && host.InteriorId != partner.InteriorId && (host.InteriorId != 0 || partner.InteriorId != 0))
                alerts.Add(new WorldDiffAlert(WorldDiffSeverity.High, "INTERIOR_MISMATCH", $"Host int={host.InteriorId} vs Partner int={partner.InteriorId} at {dist:F1}m"));

            bool hostCs = host.CutscenePlaying;
            bool partnerCs = partner.BuddyCutscene || partner.CutscenePlaying;
            if (hostCs != partnerCs)
                alerts.Add(new WorldDiffAlert(WorldDiffSeverity.Medium, "CUTSCENE_MISMATCH", $"Host cs={hostCs}({host.CutsceneName}) vs Partner cs={partnerCs}({partner.CutsceneName})"));

            bool hostTalking = host.ScriptedConvOngoing || host.SubtitleDisplayed;
            bool partnerTalking = partner.ScriptedConvOngoing || partner.SubtitleDisplayed || partner.SpeechPlaying;
            if (!inCutscene && host.MissionActive && hostTalking && !partnerTalking)
                alerts.Add(new WorldDiffAlert(WorldDiffSeverity.Medium, "DIALOGUE_MISMATCH", $"Host dialogue active (conv={(host.ScriptedConvOngoing ? 1 : 0)},sub={(host.SubtitleDisplayed ? 1 : 0)},tag={host.LastDialogueTag}) but Partner silent (tag={partner.LastDialogueTag})"));

            if (!inCutscene && host.WeatherHash != 0 && partner.WeatherHash != 0 && host.WeatherHash != partner.WeatherHash)
                alerts.Add(new WorldDiffAlert(WorldDiffSeverity.Low, "WEATHER_MISMATCH", $"Host weather=0x{host.WeatherHash:X} vs Partner=0x{partner.WeatherHash:X}"));

            int hourDiff = Math.Abs(host.ClockHour - partner.ClockHour);
            if (hourDiff > 12) hourDiff = 24 - hourDiff;
            if (!inCutscene && hourDiff > 1)
                alerts.Add(new WorldDiffAlert(WorldDiffSeverity.Low, "CLOCK_MISMATCH", $"Host {host.ClockHour:D2}:{host.ClockMinute:D2} vs Partner {partner.ClockHour:D2}:{partner.ClockMinute:D2}"));

            if (!inCutscene && host.WantedLevel != partner.WantedLevel && dist < 90f)
                alerts.Add(new WorldDiffAlert(WorldDiffSeverity.Medium, "WANTED_MISMATCH", $"Host wanted={host.WantedLevel} vs Partner wanted={partner.WantedLevel}"));

            if (host.InVehicle && partner.InVehicle && host.VehicleSyncId != 0 && host.VehicleSyncId == partner.VehicleSyncId &&
                !string.IsNullOrEmpty(host.RadioStation) && !string.IsNullOrEmpty(partner.RadioStation) &&
                !string.Equals(host.RadioStation, partner.RadioStation, StringComparison.OrdinalIgnoreCase))
            {
                alerts.Add(new WorldDiffAlert(WorldDiffSeverity.Low, "RADIO_MISMATCH", $"Same car sid={host.VehicleSyncId}: Host radio={host.RadioStation} vs Partner={partner.RadioStation}"));
            }
        }
    }
}
