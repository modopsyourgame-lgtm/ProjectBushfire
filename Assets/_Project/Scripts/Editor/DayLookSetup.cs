using Bushfire.Render;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace Bushfire.EditorTools
{
    /// <summary>
    /// 맑은 낮 후처리 프로필(<c>Resources/City/DayVolume</c>)을 만든다. 애셋으로 둬야 빌드가 후처리 셰이더 변형을 안 지운다.
    /// 배치: <c>Bushfire.EditorTools.DayLookSetup.RunBatch</c>.
    /// </summary>
    public static class DayLookSetup
    {
        private const string Path = "Assets/_Project/Resources/City/DayVolume.asset";

        [MenuItem("Tools/ProjectBushfire/City Look/Create Day Volume")]
        public static void Create()
        {
            AssetDatabase.DeleteAsset(Path);
            var profile = ScriptableObject.CreateInstance<VolumeProfile>();
            AssetDatabase.CreateAsset(profile, Path);

            T Add<T>() where T : VolumeComponent
            {
                T component = profile.Add<T>();
                component.name = typeof(T).Name;
                AssetDatabase.AddObjectToAsset(component, profile);
                return component;
            }

            var tone = Add<Tonemapping>();
            tone.mode.Override(TonemappingMode.ACES);

            var colour = Add<ColorAdjustments>();
            colour.postExposure.Override(.3f);       // ACES가 어둡게 누르는 만큼 올린다
            colour.contrast.Override(-6f);           // ACES의 어두운 쪽 뭉갬(도로 · 그늘)을 편다
            colour.saturation.Override(-6f);         // ACES가 풀 초록을 형광색으로 만든다
            colour.colorFilter.Override(new Color(1f, .975f, .945f));

            var balance = Add<WhiteBalance>();
            balance.temperature.Override(6f);

            var bloom = Add<Bloom>();
            bloom.threshold.Override(1.05f);
            bloom.intensity.Override(.28f);
            bloom.scatter.Override(.6f);

            EditorUtility.SetDirty(profile);
            AssetDatabase.SaveAssets();
            Debug.Log("[맑은 낮] DayVolume — ACES · 색 보정 · 화이트 밸런스 · 블룸");
        }

        public static void RunBatch()
        {
            try { Create(); EditorApplication.Exit(0); }
            catch (System.Exception e) { Debug.LogException(e); EditorApplication.Exit(1); }
        }
    }
}
