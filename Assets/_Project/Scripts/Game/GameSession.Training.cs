using System.Collections.Generic;
using Bushfire.Units;
using UnityEngine;

namespace Bushfire.Game
{
    public sealed partial class GameSession
    {
        private enum TrainedUnitKind { Truck, Crew, Dozer }

        private sealed class TrainingProgress
        {
            public int Level;
            public int EffectiveLevel;
            public float FinishesAt;
        }

        // Rebuilt units keep the slot of their predecessor. A lost unit's slot is cleared before reuse.
        private readonly Dictionary<(TrainedUnitKind kind, int slot), TrainingProgress> training = new();

        public (int level, float remainingMinutes) TrainingOf(Unit unit)
        {
            if (unit == null || unit.Lost || !TryGetTrainingKey(unit, out var key) ||
                !training.TryGetValue(key, out var progress)) return default;
            return (progress.Level, Mathf.Max(0f, progress.FinishesAt - Mission.Season.ElapsedGameMinutes));
        }

        public bool TryStartTraining(Unit unit, out string message)
        {
            if (Mission.Phase != MissionPhase.OffSeason)
            {
                message = "훈련은 겨울에만 할 수 있습니다.";
                return false;
            }
            if (unit == null || unit.Lost || !TryGetTrainingKey(unit, out var key))
            {
                message = "훈련할 수 있는 장비가 아닙니다.";
                return false;
            }
            training.TryGetValue(key, out var progress);
            if (progress?.FinishesAt > 0f)
            {
                message = "이미 훈련 중입니다.";
                return false;
            }
            int level = progress?.Level ?? 0;
            if (level >= Config.WinterTrainingLevelLimit)
            {
                message = "최대 훈련 단계입니다.";
                return false;
            }
            if (Mission.Season.RemainingGameMinutes < Config.WinterTrainingGameMinutes)
            {
                message = $"훈련하려면 겨울이 {Config.WinterTrainingGameMinutes:F0}분 이상 남아야 합니다.";
                return false;
            }
            int price = Config.WinterTrainingCost(level);
            if (!Profile.TrySpendPoints(price))
            {
                message = $"훈련에 {price:N0}점이 필요합니다.";
                return false;
            }

            if (progress == null) training.Add(key, progress = new TrainingProgress());
            progress.FinishesAt = Mission.Season.ElapsedGameMinutes + Config.WinterTrainingGameMinutes;
            Units.ParkForTraining(unit);
            NotifyCheckpoint(CheckpointReason.WinterPreparation);
            message = $"{unit.Name} · {level + 1}단계 훈련 시작";
            return true;
        }

        private void UpdateTraining()
        {
            if (training.Count == 0) return;

            foreach (Unit unit in Units.Units)
            {
                if (unit.Lost && TryGetTrainingKey(unit, out var key))
                    training.Remove(key);
            }

            bool completed = false;
            foreach (var (key, progress) in training)
            {
                if (progress.FinishesAt <= 0f || progress.FinishesAt > Mission.Season.ElapsedGameMinutes) continue;
                progress.Level++;
                progress.FinishesAt = 0f;
                Unit unit = TrainingUnit(key);
                if (unit != null) unit.IsTraining = false;
                completed = true;
            }
            if (completed) NotifyCheckpoint(CheckpointReason.WinterPreparation);
        }

        private void ActivateCompletedTraining()
        {
            foreach (TrainingProgress progress in training.Values) progress.EffectiveLevel = progress.Level;
        }

        private void RestoreFleetTraining()
        {
            foreach (var (key, progress) in training)
            {
                Unit unit = TrainingUnit(key);
                if (unit == null) continue;
                unit.TrainingWorkMultiplier = 1f + progress.EffectiveLevel * Config.TrainingWorkBonusPerLevel;
                if (progress.FinishesAt > 0f) Units.ParkForTraining(unit);
            }
        }

        private bool TryGetTrainingKey(Unit unit, out (TrainedUnitKind kind, int slot) key)
        {
            key = unit switch
            {
                FireTruck => (TrainedUnitKind.Truck, SlotOf(Units.Trucks, unit)),
                CrewSquad => (TrainedUnitKind.Crew, SlotOf(Units.Crews, unit)),
                Bulldozer => (TrainedUnitKind.Dozer, SlotOf(Units.Dozers, unit)),
                _ => (default, -1),
            };
            return key.slot >= 0;
        }

        private static int SlotOf<T>(IReadOnlyList<T> fleet, Unit unit) where T : Unit
        {
            for (int slot = 0; slot < fleet.Count; slot++)
                if (ReferenceEquals(fleet[slot], unit)) return slot;
            return -1;
        }

        private Unit TrainingUnit((TrainedUnitKind kind, int slot) key) => key.kind switch
        {
            TrainedUnitKind.Truck when key.slot < Units.Trucks.Count => Units.Trucks[key.slot],
            TrainedUnitKind.Crew when key.slot < Units.Crews.Count => Units.Crews[key.slot],
            TrainedUnitKind.Dozer when key.slot < Units.Dozers.Count => Units.Dozers[key.slot],
            _ => null,
        };
    }
}
