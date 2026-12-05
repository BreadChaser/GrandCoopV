using System;
using System.Collections.Generic;
using System.Linq;
using GTA;
using GTA.Native;
using GrandCoopV.Core;
using static GrandCoopV.Client.PlayTogetherMissionObserver;

namespace GrandCoopV.Client
{
    internal sealed class PlayTogetherCombatStats
    {
        private sealed class Target
        {
            public int Serial;
            public Entity Entity;
            public int Model;
            public PlayTogetherKillKind Kind;
            public float Health;
            public int LastAttacker;
            public long DamageAt;
        }

        private readonly Dictionary<int, Target> _targets = new Dictionary<int, Target>();
        private readonly PlayTogetherMissionStats _stats;
        private int _serial;

        public PlayTogetherCombatStats(PlayTogetherMissionStats stats) { _stats = stats; }

        public void Observe(Entity entity, PlayTogetherKillKind kind)
        {
            if (!Exists(entity) || entity.IsDead || _targets.ContainsKey(entity.Handle)) return;
            _targets.Add(entity.Handle, new Target { Entity = entity, Kind = kind,
                Serial = ++_serial, Model = entity.Model.Hash, Health = DamageHealth(entity) });
        }

        public void Collect(Dictionary<int, Ped> team, long now)
        {
            var attackers = AttackerHandles(team);
            foreach (var pair in _targets.ToArray())
            {
                Target t = pair.Value;
                if (!Exists(t.Entity) || t.Entity.Model.Hash != t.Model)
                {
                    _targets.Remove(pair.Key);
                    continue;
                }
                float health = DamageHealth(t.Entity);
                if (t.Entity.IsDead)
                {
                    int killer = Killer(t, attackers, now);
                    _stats.RecordKill(t.Serial, killer, t.Kind);
                    _targets.Remove(pair.Key);
                }
                else if (health < t.Health)
                {
                    t.LastAttacker = Damager(t.Entity, attackers);
                    t.DamageAt = now;
                }
                t.Health = health;
            }
        }

        private static float DamageHealth(Entity entity) => entity is Vehicle ride
            ? Math.Min(ride.EngineHealth, ride.BodyHealth) : entity.Health;

        private static Dictionary<int, int> AttackerHandles(Dictionary<int, Ped> team)
        {
            var attackers = new Dictionary<int, int>();
            foreach (var player in team)
            {
                if (!Exists(player.Value)) continue;
                attackers[player.Value.Handle] = player.Key;
                Vehicle vehicle = DriverRide(player.Value);
                if (Exists(vehicle)) attackers[vehicle.Handle] = player.Key;
            }
            return attackers;
        }

        private static int Killer(Target target, Dictionary<int, int> attackers, long now)
        {
            if (target.Kind != PlayTogetherKillKind.Vehicle)
            {
                int killer = Function.Call<int>(Hash.GET_PED_SOURCE_OF_DEATH, target.Entity.Handle);
                if (killer != 0) return attackers.TryGetValue(killer, out int peer) ? peer : 0;
            }
            int damager = Damager(target.Entity, attackers);
            return damager == 0 && now - target.DamageAt <= 2200 ? target.LastAttacker : damager;
        }

        private static int Damager(Entity target, Dictionary<int, int> attackers)
        {
            int found = 0;
            foreach (var attacker in attackers)
            {
                if (!Function.Call<bool>(Hash.HAS_ENTITY_BEEN_DAMAGED_BY_ENTITY, target.Handle, attacker.Key, true)) continue;
                if (found != 0 && found != attacker.Value) return 0;
                found = attacker.Value;
            }
            return found;
        }

        public void Clear()
        {
            _targets.Clear();
            _serial = 0;
        }
    }
}
