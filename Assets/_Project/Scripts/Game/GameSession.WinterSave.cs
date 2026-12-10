using System.Linq;
using Bushfire.Units;
using UnityEngine;

namespace Bushfire.Game
{
    public sealed partial class GameSession
    {
        private int CurrentBurnRecoveryWinterYear =>
            Mission.Season.Year + (Mission.Season.IsFireSeason ? 0 : 1);

        private WinterPreparationState CaptureWinterPreparation()
        {
            var state = new WinterPreparationState { burnedCells = Grid.PrescribedBurnCells.ToArray() };
            if (state.burnedCells.Length > 0) state.burnsRecoverInWinterYear = CurrentBurnRecoveryWinterYear;

            if (Mission.Phase == MissionPhase.OffSeason)
                for (int slot = 0; slot < Units.Crews.Count; slot++)
                {
                    CrewSquad crew = Units.Crews[slot];
                    if (!crew.HasPrescribedBurnPlan) continue;
                    state.burnPlans.Add(new PrescribedBurnPlanState
                    {
                        crewSlot = slot,
                        position = crew.Position,
                        working = crew.PrescribedBurnWorkCell.HasValue,
                        elapsedWorkSeconds = crew.PrescribedBurnWorkSeconds,
                        remainingCells = crew.PlannedCells.Skip(crew.PlanIndex).ToArray(),
                    });
                }

            foreach (var (key, progress) in training)
            {
                Unit unit = TrainingUnit(key);
                if (unit == null || unit.Lost) continue;
                state.training.Add(new UnitTrainingState
                {
                    kind = (int)key.kind, slot = key.slot, level = progress.Level,
                    effectiveLevel = progress.EffectiveLevel, finishesAtGameMinute = progress.FinishesAt,
                });
            }
            foreach (VillageFacility facility in villageFacilities)
                state.facilities.Add(new VillageFacilityState { kind = (int)facility.Kind, cell = facility.Cell });
            return state;
        }

        private void RestoreWinterPreparation(WinterPreparationState state)
        {
            if (state == null) return;
            if (state.burnsRecoverInWinterYear == CurrentBurnRecoveryWinterYear)
                Grid.RestorePrescribedBurns(state.burnedCells);

            if (state.facilities != null)
                foreach (VillageFacilityState facility in state.facilities)
                {
                    if (facility == null) continue;
                    VillageFacilityKind kind = (VillageFacilityKind)facility.kind;
                    if (kind is not (VillageFacilityKind.Sprinkler or VillageFacilityKind.WaterTank) ||
                        !Grid.InBounds(facility.cell.x, facility.cell.y) ||
                        villageFacilities.Any(installed => installed.Cell == facility.cell)) continue;
                    AddVillageFacility(kind, facility.cell);
                }
            if (villageFacilities.Count > 0) SyncSprinklerCoverage();

            if (state.training != null)
                foreach (UnitTrainingState course in state.training)
                {
                    if (course == null || course.slot < 0 || course.level < 0 || course.level > Config.WinterTrainingLevelLimit ||
                        course.effectiveLevel < 0 || course.effectiveLevel > course.level) continue;
                    var key = ((TrainedUnitKind)course.kind, course.slot);
                    if (TrainingUnit(key) == null) continue;
                    float finishesAt = course.finishesAtGameMinute;
                    if (Mission.Phase != MissionPhase.OffSeason || course.level == Config.WinterTrainingLevelLimit ||
                        finishesAt <= Mission.Season.ElapsedGameMinutes || finishesAt > Config.WinterGameMinutes)
                        finishesAt = 0f;
                    if (course.level > 0 || finishesAt > 0f)
                        training.TryAdd(key, new TrainingProgress
                        {
                            Level = course.level,
                            EffectiveLevel = course.effectiveLevel,
                            FinishesAt = finishesAt,
                        });
                }
            RestoreFleetTraining();

            if (Mission.Phase != MissionPhase.OffSeason || state.burnPlans == null) return;
            foreach (PrescribedBurnPlanState plan in state.burnPlans)
            {
                if (plan?.remainingCells == null || (uint)plan.crewSlot >= (uint)Units.Crews.Count) continue;
                CrewSquad crew = Units.Crews[plan.crewSlot];
                if (crew.IsTraining || crew.HasPrescribedBurnPlan) continue;
                var remaining = plan.remainingCells.Where(Grid.CanPrescribedBurn).Distinct().ToArray();
                if (remaining.Length == 0) continue;
                Vector2 position = plan.position;
                if (!Grid.InBounds(Mathf.FloorToInt(position.x), Mathf.FloorToInt(position.y)))
                    position = crew.Position;
                bool working = plan.working && remaining[0] == plan.remainingCells[0] &&
                    Vector2.Distance(position, (Vector2)remaining[0] + Vector2.one * .5f) < .05f;
                crew.RestorePrescribedBurn(remaining, position, working,
                    Mathf.Clamp(plan.elapsedWorkSeconds, 0f, Config.FirebreakSecondsPerCell));
            }
        }
    }
}
