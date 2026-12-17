using System;
using System.Collections.Generic;
using UnityEngine;

namespace Bushfire.Render
{
    /// <summary>
    /// 그래픽 품질 단계(낮음 0 · 보통 1 · 높음 2)별 불 효과 크기(B3 · 2026-12-17 · 임시값). 입자 수 · 동적 광원 수 · 연기 층 수가 단계마다 눈에 띄게 다르다.
    /// </summary>
    internal readonly struct FireLookTier
    {
        public readonly int Particles;      // 한 프레임 입자 상한
        public readonly float Density;      // 방출구마다 입자 수 배율
        public readonly int Lights;         // 동적 점 광원 상한
        public readonly float Embers;       // 불씨 배율
        public readonly float SmokeScale;   // 연기 덩어리 수 배율
        public readonly int WildCells;      // 산불 앞줄에서 불꽃을 세우는 칸 상한

        private FireLookTier(int particles, float density, int lights, float embers, float smoke, int wild)
        {
            Particles = particles; Density = density; Lights = lights; Embers = embers; SmokeScale = smoke; WildCells = wild;
        }

        public static FireLookTier For(int quality) => quality switch
        {
            0 => new FireLookTier(1400, .45f, 0, .25f, .6f, 60),
            2 => new FireLookTier(9000, 1.6f, 3, 1.6f, 1.4f, 260),
            _ => new FireLookTier(4200, .9f, 1, 1f, .8f, 140),
        };
    }

    /// <summary>한 프레임 동안 효과들이 같이 읽는 값 — 시계 · 카메라 · 바람 · 해 · 장비 위치.</summary>
    internal sealed class FireLookFrame
    {
        public Camera Camera;
        public float Time, Dt;
        public Vector3 Wind;            // 지면 위 단위 방향(바람이 가는 쪽)
        public float WindStrength;      // 0~1
        public Vector3 SunToward;       // 해를 향하는 월드 방향
        public float CellSize = 20f;
        public float ZoomCells;
        public FireEffects.Detail Detail;
        public FireLookTier Tier = FireLookTier.For(1);
        public FireLookParticles Particles;
        public Func<Vector2, Vector3> GridToWorld;     // 격자 좌표(칸 단위 · 연속) → 월드(지형 높이 포함)
        public readonly List<Vector3> Equipment = new();   // 연기가 가리지 말아야 할 장비의 월드 위치

        public Vector3 CameraPosition => Camera.transform.position;

        /// <summary>해가 있는 쪽 면은 밝은 연기를 만든다 — 카메라 뷰 공간의 해 방향.</summary>
        public Vector3 SunView => Camera.transform.InverseTransformDirection(SunToward).normalized;

        public bool Visible(Vector3 point, float radius, Plane[] frustum)
        {
            for (int i = 0; i < frustum.Length; i++)
                if (frustum[i].GetDistanceToPoint(point) < -radius) return false;
            return true;
        }

        /// <summary>
        /// 연기가 장비를 가리는 정도에 따른 투명도 배율(0.28~1). 입자 중심이 장비 화면 위치 둘레 안이고 장비보다 카메라에 가까우면 옅게 한다.
        /// 입자 반지름(화면 px)이 클수록 넓게 본다. 장비가 없으면 1.
        /// </summary>
        public float EquipmentFade(Vector3 center, float radiusMeters)
        {
            if (Equipment.Count == 0) return 1f;
            Camera cam = Camera;
            Vector3 view = cam.worldToCameraMatrix.MultiplyPoint3x4(center);
            float depth = -view.z;
            if (depth <= .1f) return 1f;
            float pixelsPerMeter = cam.pixelHeight * .5f / (Mathf.Tan(cam.fieldOfView * .5f * Mathf.Deg2Rad) * depth);
            float radiusPixels = radiusMeters * pixelsPerMeter;
            Vector3 particleScreen = cam.WorldToScreenPoint(center);
            float fade = 1f;
            foreach (Vector3 equipment in Equipment)
            {
                Vector3 screen = cam.WorldToScreenPoint(equipment);
                if (screen.z <= 0f || screen.z < depth - radiusMeters * .6f) continue;   // 장비가 연기 앞에 있으면 가리지 않는다
                float distance = Vector2.Distance(screen, particleScreen);
                float reach = radiusPixels + 34f;
                if (distance >= reach) continue;
                float closeness = 1f - Mathf.SmoothStep(.25f, 1f, distance / reach);
                fade = Mathf.Min(fade, 1f - .72f * closeness);
            }
            return fade;
        }
    }

    internal static class FireLookMath
    {
        public static uint Hash(uint value)
        {
            unchecked
            {
                value = (value ^ (value >> 16)) * 0x7feb352du;
                value = (value ^ (value >> 15)) * 0x846ca68bu;
                return value ^ (value >> 16);
            }
        }

        public static float Unit(uint seed) => (seed & 0x00ffffffu) / 16777216f;
        public static float Hash01(int a, int b = 0) => Unit(Hash(unchecked((uint)a * 0x9e3779b9u ^ (uint)b * 0x85ebca6bu)));

        /// <summary>0 → 1 → 0 종 모양(입자 수명 동안의 투명도). 처음과 끝이 0이라 튀지 않는다.</summary>
        public static float Bell(float age, float rise = .18f, float fall = .55f)
        {
            float up = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01(age / rise));
            float down = 1f - Mathf.SmoothStep(0f, 1f, Mathf.Clamp01((age - (1f - fall)) / fall));
            return up * down;
        }

        public static Color32 C(float r, float g, float b, float a = 1f) =>
            new((byte)Mathf.Clamp(Mathf.RoundToInt(r * 255f), 0, 255), (byte)Mathf.Clamp(Mathf.RoundToInt(g * 255f), 0, 255),
                (byte)Mathf.Clamp(Mathf.RoundToInt(b * 255f), 0, 255), (byte)Mathf.Clamp(Mathf.RoundToInt(a * 255f), 0, 255));

        public static float SmoothStep(float a, float b, float x) => Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(a, b, x));
    }
}
