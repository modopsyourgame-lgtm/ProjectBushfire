using UnityEngine;

namespace Bushfire.Render
{
    /// <summary>
    /// 사다리차 펴기 자세(2026-12-20 · 사다리차 1 · 4단계). 그리기 · 물줄기 · 검사가 같은 함수를 쓴다 — 사다리 끝 자리를 한 곳에서만 안다.
    ///   입력: 펴기 진행도(0 = 다 접힘 · 1 = 다 폄) · 사다리가 향할 방향(차 기준 좌우 각) · 올림각 · 늘일 길이.
    ///   진행도 구간 — 0~0.3 받침다리(밖으로 0~0.6 · 내리기 0.6~1) · 0.3~0.75 사다리 들기(올림각 · 돌림) · 0.5~1 늘이기. 접기는 같은 길을 거꾸로.
    ///   사다리 마디는 셋 — 바닥 마디는 모델에서 자른 사다리 그대로, 위 마디 둘은 같은 메시를 폭 · 높이만 줄여(0.9 · 0.8) 바닥 마디 안에서 밀려 나온다.
    ///   받침다리 넷은 코드로 만든 상자(가로 들보 · 다리 · 발판) — 운전석 바로 뒤와 뒤 끝, 차체 양옆에서 밖으로.
    /// 좌표: 모델 좌표(실제 크기 m · 바닥 가운데 원점 · 앞 +Z). 차 행렬을 곱하면 세계.
    /// </summary>
    public static class LadderRig
    {
        public const int Sections = 3;
        /// <summary>위 마디가 바닥 마디와 겹쳐 남기는 길이(마디 길이 비율).</summary>
        public const float SectionOverlap = .1f;
        public static readonly float[] SectionScale = { 1f, .9f, .8f };

        // 받침다리(모델 좌표 m). 차 폭 3.3m — 접혔을 때 들보 끝은 차체 안(±1.2), 폈을 때 ±2.7. 들보 높이 0.9m.
        public const float OutriggerStowedX = 1.2f, OutriggerDeployedX = 2.7f, OutriggerBeamY = .9f;
        public static readonly float[] OutriggerZ = { 1.2f, -4.9f };
        public const float BeamSize = .26f, LegSize = .3f, PadSize = .7f, PadThick = .08f, LegStowedLift = .55f;

        /// <summary>사다리가 최대로 늘었을 때 회전 축에서 끝까지 길이(m).</summary>
        public static float MaxLength(LadderTruckParts parts) => parts.ladderLength * (1f + (Sections - 1) * (1f - SectionOverlap));

        public struct Pose
        {
            public float outriggerOut, outriggerDown;   // 0~1
            public float raise;                         // 0~1(올림각 · 돌림 진행)
            public float extend;                        // 0~1(늘이기 진행)
            public float yawDegrees, elevationDegrees, extraLength;   // 목표에서 정한 값에 진행을 곱한 실제 값
        }

        /// <summary>진행도 → 각 부분 진행. 목표 각 · 길이는 <see cref="Aim"/>이 정한다.</summary>
        public static Pose PoseAt(float progress, float targetYaw, float targetElevation, float targetExtra)
        {
            float p = Mathf.Clamp01(progress);
            float o = Mathf.Clamp01(p / .3f);
            var pose = new Pose
            {
                outriggerOut = Smooth(Mathf.Clamp01(o / .6f)),
                outriggerDown = Smooth(Mathf.Clamp01((o - .6f) / .4f)),
                raise = Smooth(Mathf.Clamp01((p - .3f) / .45f)),
                extend = Smooth(Mathf.Clamp01((p - .5f) / .5f)),
            };
            pose.yawDegrees = targetYaw * pose.raise;
            pose.elevationDegrees = targetElevation * pose.raise;
            pose.extraLength = targetExtra * pose.extend;
            return pose;
        }

        private static float Smooth(float t) => t * t * (3f - 2f * t);

        /// <summary>
        /// 회전 축(모델 좌표 → 세계)에서 목표(세계 · 불 난 층의 벽 점)를 겨눌 각과 늘일 길이. 끝은 목표에서 standoff m 떨어져 멈춘다 — 나머지는 물줄기가 메운다.
        /// 바닥 마디만으로도 그보다 가까워지면(목표가 가까우면) 사다리를 겨눈 선보다 더 들어올려 끝이 standoff만큼 떨어지게 한다(2026-12-23).
        /// yaw = 차 앞(+Z) 기준 좌우 각(도) · elevation = 수평에서 위로(도, 0~80) · extra = 바닥 마디 길이를 넘는 늘이기(m, 0~최대).
        /// </summary>
        public static void Aim(LadderTruckParts parts, Matrix4x4 truck, Vector3 targetWorld, float standoff,
                               out float yaw, out float elevation, out float extra)
        {
            Vector3 pivotWorld = truck.MultiplyPoint3x4(parts.pivot);
            Vector3 local = truck.inverse.MultiplyVector(targetWorld - pivotWorld);
            float horizontal = new Vector2(local.x, local.z).magnitude;
            yaw = Mathf.Atan2(local.x, local.z) * Mathf.Rad2Deg;
            float line = Mathf.Atan2(local.y, Mathf.Max(.01f, horizontal)) * Mathf.Rad2Deg;
            float distance = local.magnitude;
            float reach = Mathf.Max(0f, distance - standoff);
            extra = Mathf.Clamp(reach - parts.ladderLength, 0f, MaxLength(parts) - parts.ladderLength);
            // 바닥 마디가 standoff 안까지 닿으면 — 끝이 목표에서 standoff가 되는 각만큼 위로(코사인 법칙).
            float length = parts.ladderLength;
            if (distance - length < standoff && distance > .01f)
            {
                float cos = (distance * distance + length * length - standoff * standoff) / (2f * distance * length);
                if (cos < 1f) line += Mathf.Acos(Mathf.Max(-1f, cos)) * Mathf.Rad2Deg;
            }
            elevation = Mathf.Clamp(line, 0f, 80f);
        }

        /// <summary>사다리 바닥 마디의 틀(회전 축 원점 · +Z 길이 방향 · +Y 위) — 모델 좌표.</summary>
        public static Matrix4x4 LadderFrame(LadderTruckParts parts, in Pose pose) =>
            Matrix4x4.TRS(parts.pivot, Quaternion.Euler(-pose.elevationDegrees, pose.yawDegrees, 0f), Vector3.one);

        /// <summary>마디 k(0 = 바닥)의 모델 행렬. 늘이기는 마디마다 고르게 나눈다.</summary>
        public static Matrix4x4 SectionMatrix(LadderTruckParts parts, in Pose pose, int k)
        {
            float step = Sections > 1 ? pose.extraLength / (Sections - 1) : 0f;
            float s = SectionScale[k];
            // 줄인 마디는 바닥 마디 가운데 높이에 맞춘다(아래로 처지지 않게).
            float lift = parts.ladderHeight * (1f - s) * .5f;
            return LadderFrame(parts, pose) * Matrix4x4.TRS(new Vector3(0f, lift, step * k), Quaternion.identity, new Vector3(s, s, 1f));
        }

        /// <summary>위 마디가 보이는가(바닥 마디 밖으로 나왔나) — 접혀 있으면 안 그린다(바닥 마디 안에 숨어 겹쳐 그리지 않게).</summary>
        public static bool SectionVisible(in Pose pose, int k) => k == 0 || pose.extraLength > .05f;

        /// <summary>사다리 끝(물줄기가 나가는 점) — 모델 좌표.</summary>
        public static Vector3 TipModel(LadderTruckParts parts, in Pose pose)
        {
            int last = Sections - 1;
            float s = SectionScale[last];
            Matrix4x4 m = SectionMatrix(parts, pose, pose.extraLength > .05f ? last : 0);
            return m.MultiplyPoint3x4(new Vector3(0f, parts.ladderHeight * (pose.extraLength > .05f ? s : 1f) * .6f, parts.ladderLength));
        }

        /// <summary>받침다리 i(0~3: 앞 왼 · 앞 오 · 뒤 왼 · 뒤 오)의 들보 · 다리 · 발판 행렬(단위 상자 메시용 · 모델 좌표).</summary>
        public static void Outrigger(in Pose pose, int i, out Matrix4x4 beam, out Matrix4x4 leg, out Matrix4x4 pad)
        {
            float side = (i % 2 == 0) ? -1f : 1f;
            float z = OutriggerZ[i / 2];
            float outerX = Mathf.Lerp(OutriggerStowedX, OutriggerDeployedX, pose.outriggerOut);
            float innerX = .35f;
            float beamLen = outerX - innerX;
            beam = Matrix4x4.TRS(new Vector3(side * (innerX + beamLen * .5f), OutriggerBeamY, z), Quaternion.identity, new Vector3(beamLen, BeamSize, BeamSize));
            // 다리: 접힘이면 들보 아래로 조금만(바닥에서 LegStowedLift 떠 있음) · 내리면 땅까지.
            float bottom = Mathf.Lerp(LegStowedLift, PadThick, pose.outriggerDown);
            float top = OutriggerBeamY;
            float legX = side * (outerX - LegSize * .5f);
            leg = Matrix4x4.TRS(new Vector3(legX, (top + bottom) * .5f, z), Quaternion.identity, new Vector3(LegSize, top - bottom, LegSize));
            float padScale = Mathf.Lerp(LegSize, PadSize, pose.outriggerDown);
            pad = Matrix4x4.TRS(new Vector3(legX, bottom - PadThick * .5f, z), Quaternion.identity, new Vector3(padScale, PadThick, padScale));
        }

        private static Mesh cube;

        /// <summary>단위 상자(가운데 원점 · 변 1) — 받침다리.</summary>
        public static Mesh Cube
        {
            get
            {
                if (cube != null) return cube;
                GameObject temp = GameObject.CreatePrimitive(PrimitiveType.Cube);
                cube = Object.Instantiate(temp.GetComponent<MeshFilter>().sharedMesh);
                cube.name = "LadderRigCube";
                if (Application.isPlaying) Object.Destroy(temp); else Object.DestroyImmediate(temp);
                return cube;
            }
        }
    }
}
