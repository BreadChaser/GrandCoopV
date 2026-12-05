using System;
using System.Collections.Generic;
using System.Linq;
using Vector3 = GrandCoopV.Core.Vec3F;
using GrandCoopV.Protocol;

namespace GrandCoopV.Core
{
    public enum ParticipationFamily { Race, Traversal, Combat }
    public enum RaceSurface { Dry, Water }

    public sealed class PlayTogetherProfile
    {
        public int Id { get; }
        public int Leg { get; }
        public string Script { get; }
        public int ScriptHash { get; }
        public ParticipationFamily Family { get; }
        public RaceMedium Medium { get; }
        public int RouteId { get; }
        public PlayTogetherStage Stage { get; }
        public ObjectiveSite Cover { get; }

        public PlayTogetherProfile(int id, int leg, string script, ParticipationFamily family, RaceMedium medium,
            int routeId = 0, PlayTogetherStage stage = null, ObjectiveSite cover = null)
        {
            Id = id;
            Leg = leg;
            Script = script;
            ScriptHash = unchecked((int)WeaponAttachmentCatalog.ComputeJoaat(script));
            Family = family;
            Medium = medium;
            RouteId = routeId;
            Stage = stage;
            Cover = cover;
        }
    }

    public sealed class PlayTogetherStage
    {
        public Vector3 Anchor { get; }
        public float Heading { get; }
        public float Radius { get; }
        public GridBounds Bounds { get; }
        public Vector3 RivalStart { get; }
        public int RivalPedModel { get; }
        public int RivalVehicleModel { get; }
        public int HostModel { get; }
        public int GateSprite { get; }
        public int GateColor { get; }
        public int FinishSprite { get; }
        public int FinishColor { get; }
        public float? WaterlineOffset { get; }

        public PlayTogetherStage(Vector3 anchor, float heading, float radius, GridBounds bounds, Vector3 rivalStart,
            int rivalPedModel, int rivalVehicleModel, int hostModel, int gateSprite, int gateColor, int finishSprite, int finishColor,
            float? waterlineOffset = null)
        {
            Anchor = anchor;
            Heading = heading;
            Radius = radius;
            Bounds = bounds;
            RivalStart = rivalStart;
            RivalPedModel = rivalPedModel;
            RivalVehicleModel = rivalVehicleModel;
            HostModel = hostModel;
            GateSprite = gateSprite;
            GateColor = gateColor;
            FinishSprite = finishSprite;
            FinishColor = finishColor;
            WaterlineOffset = waterlineOffset;
        }
    }

    public static class PlayTogetherProfileCatalog
    {
        private static readonly IReadOnlyList<PlayTogetherProfile> Profiles = Array.AsReadOnly(new[]
        {
            new PlayTogetherProfile(1, 1, "armenian1", ParticipationFamily.Race, RaceMedium.Road),
            new PlayTogetherProfile(2, 1, "hao1", ParticipationFamily.Race, RaceMedium.Road),
            new PlayTogetherProfile(3, 1, "armenian2", ParticipationFamily.Combat, RaceMedium.Foot),
            new PlayTogetherProfile(3, 2, "armenian2", ParticipationFamily.Traversal, RaceMedium.Road),
            new PlayTogetherProfile(4, 1, "fanatic1", ParticipationFamily.Traversal, RaceMedium.Foot),
            new PlayTogetherProfile(5, 1, "family3", ParticipationFamily.Traversal, RaceMedium.Cycle),
            new PlayTogetherProfile(5, 2, "family3", ParticipationFamily.Traversal, RaceMedium.Swim),
            new PlayTogetherProfile(6, 1, "franklin1", ParticipationFamily.Traversal, RaceMedium.Water)
        });

        public static IReadOnlyList<PlayTogetherProfile> Candidates => Profiles;

        public static PlayTogetherProfile Find(int id, int leg) => Profiles.FirstOrDefault(p => p.Id == id && p.Leg == leg);

        public static bool NeedsVehicle(RaceMedium medium) => medium == RaceMedium.Road ||
            medium == RaceMedium.Cycle || medium == RaceMedium.Water;

        // GTA vehicle classes: 8 Motorcycles, 13 Cycles, 14 Boats.
        public static bool AllowsVehicleClass(RaceMedium medium, int vehicleClass) =>
            medium == RaceMedium.Cycle ? vehicleClass == 13 :
            medium == RaceMedium.Water ? vehicleClass == 14 :
            medium == RaceMedium.Road && ((vehicleClass >= 0 && vehicleClass <= 12) ||
                vehicleClass == 17 || vehicleClass == 18 || vehicleClass == 20 || vehicleClass == 22);

        public static RaceSurface Surface(RaceMedium medium) =>
            medium == RaceMedium.Water || medium == RaceMedium.Swim ? RaceSurface.Water : RaceSurface.Dry;

        public static float SpeedLimit(RaceMedium medium)
        {
            switch (medium)
            {
                case RaceMedium.Road: return 95f;
                case RaceMedium.Water: return 45f;
                case RaceMedium.Cycle: return 25f;
                case RaceMedium.Swim: return 8f;
                default: return 12f;
            }
        }
    }
}
