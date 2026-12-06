using System;
using System.Globalization;

namespace GrandCoopV.Core
{
    public enum RegroupTrigger
    {
        HostCharacterSwitch = 0,
        HostGotControl = 1,
        CutsceneStop = 2,
        HostMissionRespawn = 3
    }

    public enum ParticipantActivityMode
    {
        None = 0,
        DrugSkyfall = 1,
        ParachuteFreefall = 2,
        ParachuteCanopy = 3
    }

    public readonly struct ParticipantActivityState
    {
        public ParticipantActivityMode Mode { get; }
        public float HostX { get; }
        public float HostY { get; }
        public float HostZ { get; }
        public float HostVelZ { get; }

        public ParticipantActivityState(ParticipantActivityMode mode, float hostX, float hostY, float hostZ, float hostVelZ)
        {
            Mode = mode;
            HostX = hostX;
            HostY = hostY;
            HostZ = hostZ;
            HostVelZ = hostVelZ;
        }
    }

    // Pure policy & codec for syncing special airborne/mission participant states (drug skyfall, parachute jumps)
    // so Partners actively skydive and trip alongside the Host instead of dropping to the ground or hovering stiffly.
    public static class CoopParticipantPolicy
    {
        public const string PacketDict = "ACT_SET";

        public static bool IsActivityPacket(string dict)
            => string.Equals(dict, PacketDict, StringComparison.OrdinalIgnoreCase);

        public static ParticipantActivityMode ClassifyHostAirborneActivity(
            bool inVehicle,
            float heightAboveGround,
            int parachuteState,
            bool isParaFreeFall,
            bool isFalling,
            bool hasDrugSkyfallFx)
        {
            if (inVehicle) return ParticipantActivityMode.None;
            if (hasDrugSkyfallFx && heightAboveGround > 12f) return ParticipantActivityMode.DrugSkyfall;
            if (parachuteState == 1 || parachuteState == 2) return ParticipantActivityMode.ParachuteCanopy;
            if (isParaFreeFall || parachuteState == 0) return ParticipantActivityMode.ParachuteFreefall;
            if (isFalling && heightAboveGround > 25f) return ParticipantActivityMode.DrugSkyfall;
            return ParticipantActivityMode.None;
        }

        public static bool IsHostAirborneOnFoot(
            bool inVehicle,
            float heightAboveGround,
            int parachuteState,
            bool isParaFreeFall,
            bool hasDrugSkyfallFx)
        {
            if (inVehicle) return false;
            if (parachuteState >= 0 || isParaFreeFall) return true;
            if (hasDrugSkyfallFx && heightAboveGround > 10f) return true;
            return heightAboveGround > 18f;
        }

        public static bool ShouldEnablePartnerMissionScuba(
            bool hostInMission,
            bool partnerSwimming,
            bool partnerSwimmingUnderwater,
            bool hostSwimmingUnderwater)
        {
            if (!hostInMission) return false;
            return partnerSwimming || partnerSwimmingUnderwater || hostSwimmingUnderwater;
        }

        public static string EncodePayload(ParticipantActivityState state)
        {
            if (state.Mode == ParticipantActivityMode.None)
            {
                return PacketDict + "|0,0,0,0,0";
            }
            return string.Format(
                CultureInfo.InvariantCulture,
                "{0}|{1},{2:F0},{3:F0},{4:F0},{5:F1}",
                PacketDict,
                (int)state.Mode,
                state.HostX,
                state.HostY,
                state.HostZ,
                Clamp(state.HostVelZ, -80f, 40f));
        }

        public static bool TryParse(string dict, string clip, out ParticipantActivityState state)
        {
            state = default;
            if (!IsActivityPacket(dict) || string.IsNullOrEmpty(clip)) return false;
            string[] parts = clip.Split(',');
            if (parts.Length < 5) return false;
            if (!int.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out int modeInt)) return false;
            if (modeInt < 0 || modeInt > (int)ParticipantActivityMode.ParachuteCanopy) return false;
            if (!float.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out float hx)) return false;
            if (!float.TryParse(parts[2], NumberStyles.Float, CultureInfo.InvariantCulture, out float hy)) return false;
            if (!float.TryParse(parts[3], NumberStyles.Float, CultureInfo.InvariantCulture, out float hz)) return false;
            if (!float.TryParse(parts[4], NumberStyles.Float, CultureInfo.InvariantCulture, out float vz)) return false;
            if (float.IsNaN(hx) || float.IsInfinity(hx) || float.IsNaN(hy) || float.IsInfinity(hy) ||
                float.IsNaN(hz) || float.IsInfinity(hz) || float.IsNaN(vz) || float.IsInfinity(vz))
            {
                return false;
            }
            state = new ParticipantActivityState((ParticipantActivityMode)modeInt, hx, hy, hz, Clamp(vz, -80f, 40f));
            return true;
        }

        public static bool ShouldSnapPartnerIntoSkyfall(
            ParticipantActivityMode mode,
            float distToHost,
            float hostHeightAboveGround,
            float partnerHeightAboveGround,
            bool partnerInVehicle)
        {
            if (partnerInVehicle || mode == ParticipantActivityMode.None) return false;
            if (mode == ParticipantActivityMode.DrugSkyfall)
            {
                return hostHeightAboveGround > 22f && (partnerHeightAboveGround < 8f || distToHost > 65f);
            }
            return hostHeightAboveGround > 35f && partnerHeightAboveGround < 6f && distToHost > 75f;
        }

        // Gently guides Partner's vertical fall speed to match Host's slow-mo drug skyfall descent
        // so both players glide side-by-side instead of Partner plummeting 150m ahead of Host.
        public static float ComputeDrugSkyfallVerticalVelocity(float currentVz, float hostVz, float partnerZ, float hostZ)
        {
            float targetZ = hostZ + 1.5f;
            float altCorrection = Clamp((targetZ - partnerZ) * 0.45f, -8.0f, 8.0f);
            float desiredVz = Clamp(hostVz, -28f, 4f) + altCorrection;
            return currentVz + (desiredVz - currentVz) * 0.30f;
        }

        public static bool ShouldAutoRegroupPartner(
            RegroupTrigger trigger,
            float distToHost,
            float deltaZ,
            bool partnerInVehicle,
            bool hostInVehicle,
            bool wasInCutscene,
            bool protectedForCutscene)
        {
            if (float.IsNaN(distToHost) || float.IsInfinity(distToHost)) distToHost = 0f;
            if (float.IsNaN(deltaZ) || float.IsInfinity(deltaZ)) deltaZ = 0f;

            switch (trigger)
            {
                case RegroupTrigger.HostCharacterSwitch:
                    // Partner handles moving themselves around during same-area mission switches
                    // (e.g. Predator heli <-> ground, Paleto Score, Blitz Play). Only auto-regroup
                    // on true cross-map character switches.
                    return partnerInVehicle ? distToHost > 500f : distToHost > 350f;

                case RegroupTrigger.HostGotControl:
                    if (wasInCutscene || protectedForCutscene) return true;
                    // Never yank Partner out of their own car/heli or force-seat them when already
                    // in the same scene; only regroup if Host checkpoint-warped far away or high above.
                    if (partnerInVehicle) return distToHost > 260f;
                    return distToHost > 95f || deltaZ > 25f;

                case RegroupTrigger.CutsceneStop:
                    if (wasInCutscene || protectedForCutscene)
                    {
                        return distToHost > 12f || (hostInVehicle && !partnerInVehicle);
                    }
                    if (partnerInVehicle) return distToHost > 220f;
                    return distToHost > 95f || deltaZ > 25f;

                case RegroupTrigger.HostMissionRespawn:
                    // Host died or reloaded a mission checkpoint: always regroup Partner to the
                    // checkpoint unless they are already right next to Host (<12m).
                    return distToHost > 12f || deltaZ > 5f || (hostInVehicle && !partnerInVehicle);

                default:
                    return false;
            }
        }

        private static float Clamp(float v, float min, float max)
            => v < min ? min : (v > max ? max : v);
    }
}
