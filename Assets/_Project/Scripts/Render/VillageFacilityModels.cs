using System.Collections.Generic;
using Bushfire.Game;
using UnityEngine;
using UnityEngine.Rendering;

namespace Bushfire.Render
{
    internal sealed class VillageFacilityModels
    {
        private static readonly int BaseColor = Shader.PropertyToID("_BaseColor");
        private MaterialPropertyBlock properties;
        private Mesh cylinder;
        private Material material;

        internal void Draw(VillageFacilityKind kind, Vector3 ground, float cellSize, Camera camera, int layer, Color color)
        {
            if (camera == null) return;
            if (material == null)
            {
                Shader shader = Shader.Find("Universal Render Pipeline/Lit");
                if (shader == null || !shader.isSupported) return;
                material = new Material(shader) { name = "Village facilities" };
                cylinder = MakeCylinder();
                properties = new MaterialPropertyBlock();
            }

            properties.SetColor(BaseColor, color);
            var render = new RenderParams(material)
            {
                camera = camera, layer = layer, matProps = properties, receiveShadows = true,
                shadowCastingMode = ShadowCastingMode.On,
            };
            void Cylinder(float center, float diameter, float height)
            {
                var matrix = Matrix4x4.TRS(ground + Vector3.up * (center * cellSize), Quaternion.identity,
                    new Vector3(diameter, height, diameter) * cellSize);
                Graphics.RenderMesh(render, cylinder, 0, matrix);
            }

            if (kind == VillageFacilityKind.Sprinkler)
            {
                Cylinder(.21f, .09f, .42f);
                Cylinder(.43f, .3f, .12f);
            }
            else
            {
                Cylinder(.05f, .6f, .1f);
                Cylinder(.25f, .5f, .34f);
                Cylinder(.44f, .32f, .06f);
            }
        }

        private static Mesh MakeCylinder()
        {
            const int sides = 10;
            var vertices = new List<Vector3>();
            var triangles = new List<int>();
            void Triangle(Vector3 a, Vector3 b, Vector3 c)
            {
                int start = vertices.Count;
                vertices.Add(a);
                vertices.Add(b);
                vertices.Add(c);
                triangles.Add(start);
                triangles.Add(start + 1);
                triangles.Add(start + 2);
            }

            for (int side = 0; side < sides; side++)
            {
                float a = side * (2f * Mathf.PI / sides);
                float b = (side + 1) * (2f * Mathf.PI / sides);
                var lowerA = new Vector3(.5f * Mathf.Cos(a), -.5f, .5f * Mathf.Sin(a));
                var lowerB = new Vector3(.5f * Mathf.Cos(b), -.5f, .5f * Mathf.Sin(b));
                Vector3 upperA = lowerA + Vector3.up;
                Vector3 upperB = lowerB + Vector3.up;
                Triangle(lowerA, upperA, upperB);
                Triangle(lowerA, upperB, lowerB);
                Triangle(Vector3.up * .5f, upperB, upperA);
                Triangle(Vector3.down * .5f, lowerA, lowerB);
            }
            var mesh = new Mesh { name = "Village facility cylinder" };
            mesh.SetVertices(vertices);
            mesh.SetTriangles(triangles, 0);
            mesh.RecalculateNormals();
            return mesh;
        }

        internal void Dispose()
        {
            if (Application.isPlaying)
            {
                Object.Destroy(cylinder);
                Object.Destroy(material);
            }
            else
            {
                Object.DestroyImmediate(cylinder);
                Object.DestroyImmediate(material);
            }
        }
    }
}
