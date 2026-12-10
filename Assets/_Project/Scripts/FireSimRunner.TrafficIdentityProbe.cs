using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Linq.Expressions;
using System.Reflection;
using System.Security.Cryptography;
using Bushfire.Diagnostics;
using Bushfire.Game;
using Bushfire.Render;
using Bushfire.Sim;
using UnityEngine;

namespace Bushfire
{
    public partial class FireSimRunner
    {
        private IEnumerator VerifyVillageTrafficIdentity(Action<bool, string> check)
        {
            const int seed = PerformanceFixture.Seed;
            const int finalTick = 64;
            int[] checkpoints = { 0, 1, 2, 8, 16, 32, finalTick };
            var baseline = new byte[checkpoints.Length][];
            var encode = new TrafficIdentityCellWriter();
            var end = new WaitForEndOfFrame();
            bool oldTraffic = villageTrafficProbeOff;
            bool oldAutoSave = autoSaver.Enabled;
            float oldShadow = config.RevenueTimeScaleFraction;
            bool oldSpot = config.SpotFireEnabled;
            Vector2Int firstIgnition = default;
            bool allEqual = true;
            string baselineHash = "", activeHash = "";

            try
            {
                SetPrivate(config, "revenueTimeScaleFraction", 0f);
                SetPrivate(config, "spotFireEnabled", false);
                UserSettings.Current.tutorialFinished = true;
                UserSettings.Current.winterTutorialFinished = true;
                SetSituationTipsDisabled(true);
                StartNewGame();
                paused = true;
                autoSaver.Enabled = false;

                for (int pass = 0; pass < 2; pass++)
                {
                    bool trafficOn = pass != 0;
                    villageTrafficProbeOff = !trafficOn;
                    ClearIncidentMessages();
                    session.NewGame(seed);
                    SyncRenderAfterRebuild();
                    var calendar = session.Capture().calendar;
                    calendar.season = (int)Season.Fire;
                    calendar.year = 1;
                    calendar.clockGameMinutes = 0f;
                    calendar.armed = true;
                    calendar.phaseClock = config.IgnitionIntervalGameMinutes * 60f / config.FireTimeScale;
                    mission.ImportCheckpoint(calendar);

                    bool controlled = session.IgnitionSeed == seed && mission.Season.Year == 1 && profile.Points == 0f &&
                        session.Regions == null && !grid.MeasurementMode && !config.SpotFireEnabled &&
                        config.RevenueTimeScaleFraction == 0f;
                    check(controlled, $"교통 {(trafficOn ? "켜기" : "끄기")} · 지도 {config.Seed}, 발화 {seed}, 1년 차, 0점");
                    if (!controlled) yield break;

                    SetCameraProbeView(unitManager.Station.Center, 32f, 0f);
                    float warmDeadline = Time.realtimeSinceStartup + 2f;
                    do
                    {
                        yield return end;
                    } while (trafficOn && !BothKindsDrawn() && Time.realtimeSinceStartup < warmDeadline);

                    check(trafficOn ? BothKindsDrawn() : NoTrafficDrawn(),
                        $"첫 시뮬 틱 전에 교통 {(trafficOn ? "차량과 보행자 제출" : "제출 0건")} 확인");
                    int nextCheckpoint = 0;
                    int activeFrames = 0, withBoth = 0, withAny = 0, peakCars = 0, peakPeople = 0;
                    bool stayedOnIncident = true;

                    using var hash = SHA256.Create();
                    for (int tick = 0; tick <= finalTick; tick++)
                    {
                        if (tick > 0)
                        {
                            CalendarStep step = TickOnce(config.TickInterval);
                            yield return end;
                            stayedOnIncident &= step == CalendarStep.None && mission.Phase == MissionPhase.Active;
                            if (mission.Phase == MissionPhase.Active && grid.BurningCount > 0)
                            {
                                activeFrames++;
                                if (BothKindsDrawn()) withBoth++;
                                if (!NoTrafficDrawn()) withAny++;
                                peakCars = Mathf.Max(peakCars, gridRenderer.TrafficVisuals?.DrawnCars ?? 0);
                                peakPeople = Mathf.Max(peakPeople, gridRenderer.TrafficVisuals?.DrawnPedestrians ?? 0);
                            }
                            if (tick == 1)
                            {
                                if (!trafficOn) firstIgnition = mission.IgnitionCell;
                                bool ignited = mission.Phase == MissionPhase.Active && mission.IgnitionCount > 0 &&
                                    mission.IgnitionCell == firstIgnition;
                                check(ignited, $"실제 첫 시뮬 틱의 발화 좌표 {mission.IgnitionCell}");
                                if (!ignited) yield break;
                            }
                        }

                        if (tick != checkpoints[nextCheckpoint]) continue;
                        byte[] cells = encode.Encode(grid);
                        if (!trafficOn) baseline[nextCheckpoint] = cells;
                        else if (!baseline[nextCheckpoint].SequenceEqual(cells))
                        {
                            allEqual = false;
                            check(false, $"틱 {tick} 격자 차이 {encode.DescribeDifference(baseline[nextCheckpoint], cells, grid.Width)}");
                        }

                        if (tick == finalTick)
                        {
                            string digest = BitConverter.ToString(hash.ComputeHash(cells)).Replace("-", "").ToLowerInvariant();
                            if (trafficOn) activeHash = digest;
                            else baselineHash = digest;
                        }
                        nextCheckpoint++;
                    }

                    check(stayedOnIncident && activeFrames >= finalTick - 2 &&
                        (trafficOn ? withBoth > 0 : withAny == 0),
                        $"활성 화재 {activeFrames}/{finalTick}프레임 · 차량·보행자 동시 제출 {withBoth}프레임 · " +
                        $"교통 제출 {withAny}프레임 · 최대 {peakCars}대·{peakPeople}명");
                }

                check(allEqual && baselineHash == activeHash && activeHash.Length == 64,
                    $"교통 끔/켬 {checkpoints.Length}개 시점 · {grid.Width * grid.Height:N0}셀 · " +
                    $"공개 필드 {encode.FieldCount}개 비트 동일 · 마지막 SHA256 {activeHash}");
                if (!allEqual || baselineHash != activeHash)
                    check(false, $"마지막 SHA256 끔 {baselineHash} · 켬 {activeHash}");

                bool BothKindsDrawn()
                {
                    VillageTraffic traffic = gridRenderer.TrafficVisuals;
                    return traffic != null && traffic.ModelsReady && traffic.DrawnCars > 0 && traffic.DrawnPedestrians > 0;
                }

                bool NoTrafficDrawn()
                {
                    VillageTraffic traffic = gridRenderer.TrafficVisuals;
                    return traffic == null || (traffic.DrawnCars == 0 && traffic.DrawnPedestrians == 0);
                }
            }
            finally
            {
                villageTrafficProbeOff = oldTraffic;
                autoSaver.Enabled = oldAutoSave;
                SetPrivate(config, "revenueTimeScaleFraction", oldShadow);
                SetPrivate(config, "spotFireEnabled", oldSpot);
            }
        }

        // The Windows comparison checks every exposed field and rejects unsupported additions.
        // Fuel asset references are represented by stable encounter IDs shared by the two runs.
        private sealed class TrafficIdentityCellWriter
        {
            private readonly (string Name, int Size)[] fields;
            private readonly Action<BinaryWriter, Cell> writeCell;
            private readonly Dictionary<FuelType, int> fuels = new();
            private readonly int bytesPerCell;

            public int FieldCount => fields.Length;

            public TrafficIdentityCellWriter()
            {
                FieldInfo[] source = typeof(Cell).GetFields(BindingFlags.Instance | BindingFlags.Public)
                    .OrderBy(field => field.Name, StringComparer.Ordinal).ToArray();
                fields = new (string, int)[source.Length];
                var writer = Expression.Parameter(typeof(BinaryWriter), "writer");
                var cell = Expression.Parameter(typeof(Cell), "cell");
                var ops = new List<Expression>(source.Length);
                var fuelId = new Func<FuelType, int>(FuelId);

                for (int i = 0; i < source.Length; i++)
                {
                    FieldInfo field = source[i];
                    Expression value = Expression.Field(cell, field);
                    Type type = field.FieldType;
                    if (type == typeof(FuelType))
                    {
                        type = typeof(int);
                        value = Expression.Invoke(Expression.Constant(fuelId), value);
                    }
                    else if (type.IsEnum)
                    {
                        type = Enum.GetUnderlyingType(type);
                        value = Expression.Convert(value, type);
                    }
                    else if (type == typeof(float))
                    {
                        type = typeof(int);
                        value = Expression.Call(typeof(BitConverter), nameof(BitConverter.SingleToInt32Bits), null, value);
                    }
                    else if (type == typeof(double))
                    {
                        type = typeof(long);
                        value = Expression.Call(typeof(BitConverter), nameof(BitConverter.DoubleToInt64Bits), null, value);
                    }

                    int size = type == typeof(bool) || type == typeof(byte) || type == typeof(sbyte) ? 1 :
                        type == typeof(short) || type == typeof(ushort) ? 2 :
                        type == typeof(int) || type == typeof(uint) ? 4 :
                        type == typeof(long) || type == typeof(ulong) ? 8 :
                        throw new InvalidOperationException($"지원하지 않는 Cell 필드 {field.Name} ({field.FieldType})");
                    fields[i] = (field.Name, size);
                    bytesPerCell += size;
                    MethodInfo write = typeof(BinaryWriter).GetMethod(nameof(BinaryWriter.Write), new[] { type });
                    ops.Add(Expression.Call(writer, write, value));
                }
                writeCell = Expression.Lambda<Action<BinaryWriter, Cell>>(Expression.Block(ops), writer, cell).Compile();
            }

            public byte[] Encode(FireGrid grid)
            {
                var cells = new byte[checked(grid.Width * grid.Height * bytesPerCell)];
                using var buffer = new MemoryStream(cells, writable: true);
                using var writer = new BinaryWriter(buffer);
                for (int y = 0; y < grid.Height; y++)
                    for (int x = 0; x < grid.Width; x++)
                        writeCell(writer, grid.GetCell(x, y));
                if (buffer.Position != cells.Length) throw new InvalidOperationException("Cell 직렬화 길이 불일치");
                return cells;
            }

            private int FuelId(FuelType fuel)
            {
                if (fuel == null) return 0;
                if (fuels.TryGetValue(fuel, out int id)) return id;
                id = fuels.Count + 1;
                fuels.Add(fuel, id);
                return id;
            }

            public string DescribeDifference(byte[] expected, byte[] actual, int width)
            {
                if (expected.Length != actual.Length) return $"{expected.Length}/{actual.Length} 바이트";
                for (int at = 0; at < expected.Length; at++)
                {
                    if (expected[at] == actual[at]) continue;
                    int cell = at / bytesPerCell;
                    int offset = at % bytesPerCell;
                    foreach ((string name, int size) in fields)
                    {
                        if (offset < size)
                        {
                            int start = at - offset;
                            return $"({cell % width}, {cell / width}) {name} " +
                                $"{BitConverter.ToString(expected, start, size)} → {BitConverter.ToString(actual, start, size)}";
                        }
                        offset -= size;
                    }
                }
                return "비교 위치를 찾지 못함";
            }
        }
    }
}
