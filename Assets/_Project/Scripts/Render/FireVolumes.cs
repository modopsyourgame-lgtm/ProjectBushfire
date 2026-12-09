using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace Bushfire.Render
{
    internal sealed class FireVolumes : IDisposable
    {
        internal const string MaterialResource = "FireVolume";
        private readonly Matrix4x4[] instances;
        private Mesh shape;
        private Material material;
        private bool tried;
        private bool warmed;
        private int count;

        internal FireVolumes(int capacity) => instances = new Matrix4x4[capacity];

        internal void Clear() => count = 0;

        internal void Add(Vector3 source, float width, float height)
        {
            instances[count++] = Matrix4x4.TRS(source, Quaternion.identity, new Vector3(width, height, width));
        }

        internal void Draw(Camera camera, int layer, Color core, Color edge, float time)
        {
            if (!tried)
            {
                tried = true;
                var template = Resources.Load<Material>(MaterialResource);
                if (template != null && template.enableInstancing && template.shader.isSupported)
                {
                    shape = CreateShape();
                    material = new Material(template) { name = "Instanced fire volume" };
                }
            }
            if (material == null || (count == 0 && warmed)) return;

            if (count == 0)
                instances[0] = Matrix4x4.TRS(camera.transform.position + camera.transform.forward * (camera.nearClipPlane + .8f),
                    Quaternion.identity, Vector3.one * .01f);
            material.SetColor("_Core", core);
            material.SetColor("_Edge", edge);
            material.SetVector("_Motion", new Vector4(time, count > 0 ? 1f : 0f, 0, 0));
            var render = new RenderParams(material)
            {
                camera = camera,
                layer = layer,
                shadowCastingMode = ShadowCastingMode.Off,
                receiveShadows = false,
                lightProbeUsage = LightProbeUsage.Off,
                reflectionProbeUsage = ReflectionProbeUsage.Off,
            };
            Graphics.RenderMeshInstanced(render, shape, 0, instances, Mathf.Max(1, count));
            warmed = true;
        }

        private static Mesh CreateShape()
        {
            const int sides = 8;
            var heights = new[] { 0f, .12f, .37f, .65f, .86f, 1f };
            var radii = new[] { .36f, .50f, .43f, .32f, .17f, .018f };
            var vertices = new List<Vector3>(heights.Length * sides * 2);
            var shapeData = new List<Vector2>(vertices.Capacity);
            var indices = new List<int>((heights.Length - 1) * sides * 12);
            for (int shell = 0; shell < 2; shell++)
            {
                float radiusScale = shell == 0 ? 1f : .58f;
                float heightScale = shell == 0 ? 1f : .84f;
                int start = vertices.Count;
                for (int ring = 0; ring < heights.Length; ring++)
                {
                    for (int side = 0; side < sides; side++)
                    {
                        float angle = 2f * Mathf.PI * side / sides;
                        float radius = radiusScale * radii[ring];
                        vertices.Add(new Vector3(Mathf.Cos(angle) * radius, heights[ring] * heightScale,
                            Mathf.Sin(angle) * radius));
                        shapeData.Add(new Vector2(heights[ring], shell));
                        if (ring == 0) continue;
                        int current = start + ring * sides + side;
                        int next = start + ring * sides + (side + 1) % sides;
                        indices.Add(current - sides);
                        indices.Add(current);
                        indices.Add(next);
                        indices.Add(current - sides);
                        indices.Add(next);
                        indices.Add(next - sides);
                    }
                }
            }

            var mesh = new Mesh { name = "Two tapered flame shells" };
            mesh.SetVertices(vertices);
            mesh.SetUVs(0, shapeData);
            mesh.SetTriangles(indices, 0);
            // The vertex shader bends the taper. Keep the animated surface within culling bounds.
            mesh.bounds = new Bounds(Vector3.up * .5f, new Vector3(1.24f, 1.08f, 1.24f));
            return mesh;
        }

        public void Dispose()
        {
            if (shape != null) UnityEngine.Object.Destroy(shape);
            if (material != null) UnityEngine.Object.Destroy(material);
        }
    }
}
