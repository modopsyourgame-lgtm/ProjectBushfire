using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using Bushfire.Game;
using Bushfire.Render;
using Bushfire.Sim;
using UnityEditor;
using UnityEngine;

namespace Bushfire.EditorTools
{
    public static class AirSiteProbes
    {
        [MenuItem("Tools/ProjectBushfire/Probe Air Sites")]
        public static void Run()
        {
            var config = AssetDatabase.LoadAssetAtPath<SimConfig>("Assets/_Project/Data/SimConfig.asset");
            var catalog = AssetDatabase.LoadAssetAtPath<ShopCatalog>("Assets/_Project/Data/ShopCatalog.asset");
            using var session = new GameSession(config, catalog, config.Seed, stationStorage: true);
            // Keep the same probe runnable against the previous commit.
            var sitesProperty = typeof(GameSession).GetProperty("AirSites");
            if (sitesProperty == null) throw new InvalidOperationException("항공 기지 후보지 5곳이 없다.");
            var sites = (IEnumerable)sitesProperty.GetValue(session);
            var occupied = new HashSet<Vector2Int>();
            var headquarters = session.Units.Station.Cell;
            for (int y = -5; y <= 5; y++)
                for (int x = -5; x <= 5; x++)
                    occupied.Add(headquarters + new Vector2Int(x, y));
            foreach (var point in session.Units.WaterPoints) occupied.Add(point.Cell);
            foreach (var garage in session.GarageSites)
            {
                occupied.Add(garage.Cell);
                occupied.Add(garage.GarageCell);
                foreach (var cell in garage.GarageFootprint.allPositionsWithin) occupied.Add(cell);
                foreach (var cell in garage.AccessPath) occupied.Add(cell);
            }
            var buy = typeof(GameSession).GetMethod("TryBuyAirStation", BindingFlags.Instance | BindingFlags.NonPublic);
            var gradeMethod = typeof(FireStation).GetMethod("AirGrade");
            var boundsMethod = typeof(FireStation).GetMethod("AirBounds");
            session.Profile.Earn(100000);
            int helipads = 0, runways = 0;
            foreach (object site in sites)
            {
                T Read<T>(string property) => (T)site.GetType().GetProperty(property).GetValue(site);
                bool runway = Read<object>("Kind").ToString() == "Runway";
                if (runway) runways++; else helipads++;
                RectInt footprint = Read<RectInt>("AirFootprint");
                bool horizontal = Read<bool>("AirAxisIsHorizontal");
                float grade = Read<float>("AirAxisGrade");
                var opposite = (RectInt)boundsMethod.Invoke(null, new object[] { ((FireStation)site).Cell, !horizontal, runway });
                float other = (float)gradeMethod.Invoke(null, new object[] { session.Grid, config, opposite, !horizontal, occupied });
                if (runway && grade > .04f) throw new InvalidOperationException("활주로 최대 경사를 넘었다.");
                if (runway && grade > other)
                    throw new InvalidOperationException("활주로가 더 가파른 쪽을 향한다.");
                foreach (var cell in footprint.allPositionsWithin)
                    if (!session.Grid.InBounds(cell.x, cell.y) || session.Grid.IsRoad(cell.x, cell.y) ||
                        session.Grid.IsWater(cell.x, cell.y) || session.Grid.GetCell(cell.x, cell.y).fuel == config.BuildingFuel ||
                        !occupied.Add(cell))
                        throw new InvalidOperationException($"항공 기지 후보지가 겹친다. {cell}");
                if (((FireStation)site).HasGarageAccess) throw new InvalidOperationException("항공 기지에 도로 연결로가 생겼다.");
                int id = Read<int>("AirStationId");
                float before = session.Profile.Points;
                if (!(bool)buy.Invoke(session, new object[] { id, null }) ||
                    session.Profile.Points != before - (runway ? 25000 : 15000) ||
                    (bool)buy.Invoke(session, new object[] { id, null }))
                    throw new InvalidOperationException("항공 기지 구매 가격 또는 중복 검사가 틀리다.");
                Debug.Log($"[항공 후보지] {Read<string>("AirStationName")} {((FireStation)site).Cell} {(horizontal ? "가로" : "세로")} {grade:P2}");
            }
            if (helipads != 3 || runways != 2)
                throw new InvalidOperationException($"조건을 만족하는 항공 기지가 부족하다. 헬기장 {helipads}/3, 활주로 {runways}/2");
            foreach (bool runway in new[] { false, true })
            {
                var mesh = (Mesh)typeof(UnitMeshes).GetMethod("BuildAirFacility").Invoke(null, new object[] { runway });
                try
                {
                    Vector3[] vertices = mesh.vertices, normals = mesh.normals;
                    int[] tris = mesh.triangles;
                    for (int i = 0; i < tris.Length; i += 3)
                    {
                        int a = tris[i], b = tris[i + 1], c = tris[i + 2];
                        if (Vector3.Dot(Vector3.Cross(vertices[b] - vertices[a], vertices[c] - vertices[a]), normals[a]) <= 0f)
                            throw new InvalidOperationException($"{mesh.name}의 삼각형 감는 방향이 틀리다.");
                    }
                    if (SimBench.CountBoundaryEdges(mesh) != 0) throw new InvalidOperationException($"{mesh.name}에 열린 모서리가 있다.");
                }
                finally { UnityEngine.Object.DestroyImmediate(mesh); }
            }
            Debug.Log("[항공 후보지] 겹침·경사·구매·메시 검사 통과");
        }
    }
}
