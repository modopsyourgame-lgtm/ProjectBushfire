using UnityEngine;

namespace Bushfire
{
    /// <summary>
    /// 인스펙터 참조가 비었을 때의 안전망. 에디터에서만 동작한다.
    /// 정상 상태라면 쓰이지 않아야 한다 — 쓰이면 경고를 남긴다.
    /// </summary>
    public static class AssetFallback
    {
        /// <summary>프로젝트에서 해당 타입의 애셋을 아무거나 하나 찾는다. 빌드에서는 항상 null.</summary>
        public static T Find<T>() where T : ScriptableObject
        {
#if UNITY_EDITOR
            foreach (string guid in UnityEditor.AssetDatabase.FindAssets("t:" + typeof(T).Name))
            {
                string path = UnityEditor.AssetDatabase.GUIDToAssetPath(guid);
                var asset = UnityEditor.AssetDatabase.LoadAssetAtPath<T>(path);
                if (asset != null) return asset;
            }
#endif
            return null;
        }
    }
}
