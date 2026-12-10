using System;
using UnityEngine;
using UnityEngine.Rendering;

namespace Bushfire.Render
{
    /// <summary>A small, camera-facing snowfall layer with its own real-time animation.</summary>
    public sealed class WinterSnowfall : IDisposable
    {
        private const int FlakeCount = 72;
        private readonly Vector3[] vertices = new Vector3[FlakeCount * 4];
        private Mesh mesh;
        private Material material;

        public int VisibleFlakeCount { get; private set; }

        public void Draw(Camera camera, float blend, Color color, float unscaledTime)
        {
            VisibleFlakeCount = 0;
            if (camera == null || blend <= 0f || color.a <= 0f ||
                camera.pixelWidth <= 0 || camera.pixelHeight <= 0 ||
                SystemInfo.graphicsDeviceType == GraphicsDeviceType.Null || !EnsureResources())
                return;

            // Project a shallow plane in front of the terrain, then measure a pixel on that plane.
            float depth = camera.nearClipPlane + Mathf.Min(4f, (camera.farClipPlane - camera.nearClipPlane) * .25f);
            Vector3 origin = camera.ViewportToWorldPoint(new Vector3(0f, 0f, depth));
            Vector3 right = camera.ViewportToWorldPoint(new Vector3(1f, 0f, depth)) - origin;
            Vector3 up = camera.ViewportToWorldPoint(new Vector3(0f, 1f, depth)) - origin;
            Vector3 pixelRight = right / camera.pixelWidth;
            Vector3 pixelUp = up / camera.pixelHeight;

            for (int i = 0; i < FlakeCount; i++)
            {
                // Fixed phases distribute the flakes without consuming any random stream.
                float variation = Mathf.Repeat(i * .7548777f, 1f);
                float speed = Mathf.Lerp(.05f, .12f, variation);
                float x = Mathf.Repeat(i * .618034f + unscaledTime * speed * .15f, 1f);
                float y = 1f - Mathf.Repeat(i * .4142136f + unscaledTime * speed, 1f);
                Vector3 center = origin + right * x + up * y;
                float radius = Mathf.Lerp(1f, 2.4f, variation);
                int vertex = i * 4;
                vertices[vertex] = center - pixelRight * radius;
                vertices[vertex + 1] = center + pixelUp * radius;
                vertices[vertex + 2] = center + pixelRight * radius;
                vertices[vertex + 3] = center - pixelUp * radius;
            }

            mesh.SetVertices(vertices);
            mesh.RecalculateBounds();
            color.a *= .55f * Mathf.Clamp01(blend);
            material.color = color;

            var render = new RenderParams(material)
            {
                camera = camera,
                shadowCastingMode = ShadowCastingMode.Off,
                receiveShadows = false,
                worldBounds = mesh.bounds,
            };
            Graphics.RenderMesh(render, mesh, 0, Matrix4x4.identity);
            VisibleFlakeCount = FlakeCount;
        }

        private bool EnsureResources()
        {
            if (mesh != null) return true;

            Shader shader = Shader.Find("Universal Render Pipeline/Unlit");
            if (shader == null || !shader.isSupported) return false;

            material = new Material(shader) { name = "Winter snowfall" };
            // Set blend state without adding a shader keyword or an asset variant.
            material.SetFloat("_Surface", 1f);
            material.SetFloat("_SrcBlend", (float)BlendMode.SrcAlpha);
            material.SetFloat("_DstBlend", (float)BlendMode.OneMinusSrcAlpha);
            material.SetFloat("_DstBlendAlpha", (float)BlendMode.OneMinusSrcAlpha);
            material.SetFloat("_ZWrite", 0f);
            material.SetFloat("_Cull", (float)CullMode.Off);
            material.renderQueue = (int)RenderQueue.Transparent + 10;

            mesh = new Mesh { name = "Winter snowfall" };
            mesh.MarkDynamic();
            mesh.SetVertices(vertices);
            int[] indices = new int[FlakeCount * 6];
            for (int i = 0; i < FlakeCount; i++)
            {
                int vertex = i * 4;
                int index = i * 6;
                indices[index] = vertex;
                indices[index + 1] = vertex + 1;
                indices[index + 2] = vertex + 2;
                indices[index + 3] = vertex;
                indices[index + 4] = vertex + 2;
                indices[index + 5] = vertex + 3;
            }
            mesh.SetIndices(indices, MeshTopology.Triangles, 0, false);
            return true;
        }

        public void Dispose()
        {
            if (Application.isPlaying)
            {
                UnityEngine.Object.Destroy(mesh);
                UnityEngine.Object.Destroy(material);
            }
            else
            {
                UnityEngine.Object.DestroyImmediate(mesh);
                UnityEngine.Object.DestroyImmediate(material);
            }
            mesh = null;
            material = null;
            VisibleFlakeCount = 0;
        }
    }
}
