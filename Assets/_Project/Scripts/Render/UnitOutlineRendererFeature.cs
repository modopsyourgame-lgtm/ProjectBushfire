using System.Collections.Generic;
using Bushfire.Units;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using UnityEngine.Rendering.Universal;

namespace Bushfire.Render
{
    /// <summary>가려진 장비의 현재 메시로 화면에 실루엣 외곽선만 그린다.</summary>
    public sealed class UnitOutlineRendererFeature : ScriptableRendererFeature
    {
        [SerializeField] private Shader outlineShader;

        private static readonly Dictionary<Camera, Frame> frames = new();
        private Material material;
        private OutlinePass pass;

        public override void Create()
        {
            CoreUtils.Destroy(material);
            material = outlineShader != null ? CoreUtils.CreateEngineMaterial(outlineShader) : null;
            pass = material != null ? new OutlinePass(material) : null;
        }

        public override void AddRenderPasses(ScriptableRenderer renderer, ref RenderingData renderingData)
        {
            if (pass == null || !frames.TryGetValue(renderingData.cameraData.camera, out Frame frame) ||
                frame.FrameIndex != Time.frameCount || frame.Count == 0) return;

            renderer.EnqueuePass(pass);
        }

        protected override void Dispose(bool disposing)
        {
            CoreUtils.Destroy(material);
            material = null;
            pass = null;
        }

        internal readonly struct Part
        {
            public readonly UnitModels.DrawRecord draw;
            public readonly Vector4 maskValue;

            public Part(UnitModels.DrawRecord draw, Vector4 maskValue)
            {
                this.draw = draw;
                this.maskValue = maskValue;
            }
        }

        internal sealed class Frame
        {
            private readonly Dictionary<Unit, Vector4> units = new();
            public readonly List<Part> Parts = new();
            public int FrameIndex { get; private set; }
            public int Count => units.Count;
            public Vector4 ViewportBounds { get; private set; }
            public Color DarkEdge { get; private set; }
            private Camera camera;
            private Vector2 minimum;
            private Vector2 maximum;

            public void Clear()
            {
                if (!ReferenceEquals(camera, null) && frames.TryGetValue(camera, out Frame active) &&
                    ReferenceEquals(active, this))
                {
                    frames.Remove(camera);
                }
                camera = null;
                units.Clear();
                Parts.Clear();
                minimum = Vector2.one;
                maximum = Vector2.zero;
            }

            public void Add(UnitModels.DrawRecord draw, Camera target, Color color)
            {
                if (draw.mesh == null) return;
                if (!units.TryGetValue(draw.unit, out Vector4 maskValue))
                {
                    if (QualitySettings.activeColorSpace == ColorSpace.Linear) color = color.linear;
                    // 마스크 알파 한 채널의 1~255는 유닛 번호다. 같은 차체 색도 서로 구분한다.
                    float id = (units.Count % 255 + 1) / 255f;
                    maskValue = new Vector4(color.r, color.g, color.b, id);
                    units.Add(draw.unit, maskValue);
                }
                Parts.Add(new Part(draw, maskValue));

                Bounds bounds = draw.mesh.bounds;
                for (int corner = 0; corner < 8; corner++)
                {
                    var offset = new Vector3((corner & 1) == 0 ? -bounds.extents.x : bounds.extents.x,
                                             (corner & 2) == 0 ? -bounds.extents.y : bounds.extents.y,
                                             (corner & 4) == 0 ? -bounds.extents.z : bounds.extents.z);
                    Vector3 world = draw.matrix.MultiplyPoint3x4(bounds.center + offset);
                    Vector3 viewport = target.WorldToViewportPoint(world);
                    if (viewport.z <= target.nearClipPlane)
                    {
                        // 가까운 클립 면과 교차하면 화면 전체를 여유 범위로 둔다.
                        minimum = Vector2.zero;
                        maximum = Vector2.one;
                        return;
                    }
                    minimum = Vector2.Min(minimum, viewport);
                    maximum = Vector2.Max(maximum, viewport);
                }
            }

            public void Submit(Camera target, Color darkEdge)
            {
                var padding = new Vector2((UnitModels.OccludedOutlineWidthPixels + 1f) / target.pixelWidth,
                                          (UnitModels.OccludedOutlineWidthPixels + 1f) / target.pixelHeight);
                ViewportBounds = new Vector4(Mathf.Clamp01(minimum.x - padding.x), Mathf.Clamp01(minimum.y - padding.y),
                                     Mathf.Clamp01(maximum.x + padding.x), Mathf.Clamp01(maximum.y + padding.y));
                DarkEdge = darkEdge;
                FrameIndex = Time.frameCount;
                camera = target;
                frames[target] = this;
            }
        }

        private sealed class OutlinePass : ScriptableRenderPass
        {
            private static readonly int MaskId = Shader.PropertyToID("_UnitOutlineMask");
            private static readonly int MaskValueId = Shader.PropertyToID("_UnitOutlineMaskValue");
            private static readonly int BoundsId = Shader.PropertyToID("_UnitOutlineBounds");
            private static readonly int SampleSizeId = Shader.PropertyToID("_UnitOutlineSampleSize");
            private static readonly int DarkEdgeId = Shader.PropertyToID("_UnitOutlineDarkEdge");

            private readonly Material material;
            private readonly MaterialPropertyBlock maskProperties = new();
            private readonly MaterialPropertyBlock outlineProperties = new();

            private sealed class MaskData
            {
                public List<Part> parts;
                public Material material;
                public MaterialPropertyBlock properties;
            }

            private sealed class CompositeData
            {
                public TextureHandle mask;
                public Vector4 bounds;
                public Vector4 sampleSize;
                public Color darkEdge;
                public Material material;
                public MaterialPropertyBlock properties;
            }

            public OutlinePass(Material material)
            {
                this.material = material;
                // 불꽃·증기·나무 위로 보이고, 화면 UI 밑에 놓인다.
                renderPassEvent = RenderPassEvent.AfterRenderingTransparents;
            }

            public override void RecordRenderGraph(RenderGraph renderGraph, ContextContainer frameData)
            {
                var cameraData = frameData.Get<UniversalCameraData>();
                if (!frames.TryGetValue(cameraData.camera, out Frame frame)) return;

                var resources = frameData.Get<UniversalResourceData>();
                TextureHandle target = resources.activeColorTexture;
                RenderTargetInfo targetInfo = renderGraph.GetRenderTargetInfo(target);
                // 가져온 백 버퍼에는 TextureDesc가 없지만 실제 크기는 등록돼 있다.
                TextureDesc descriptor = resources.isActiveTargetBackBuffer
                    ? new TextureDesc(targetInfo.width, targetInfo.height)
                    : target.GetDescriptor(renderGraph);
                descriptor.name = "Unit silhouette mask";
                descriptor.format = GraphicsFormat.R8G8B8A8_UNorm;
                descriptor.msaaSamples = MSAASamples.None;
                descriptor.bindTextureMS = false;
                descriptor.memoryless = RenderTextureMemoryless.None;
                descriptor.clearBuffer = true;
                descriptor.clearColor = Color.clear;
                TextureHandle mask = renderGraph.CreateTexture(descriptor);

                using (var builder = renderGraph.AddRasterRenderPass("Unit silhouette mask", out MaskData data))
                {
                    data.parts = frame.Parts;
                    data.material = material;
                    data.properties = maskProperties;
                    builder.SetRenderAttachment(mask, 0, AccessFlags.Write);
                    builder.SetRenderFunc(static (MaskData passData, RasterGraphContext context) =>
                    {
                        foreach (Part part in passData.parts)
                        {
                            passData.properties.SetVector(MaskValueId, part.maskValue);
                            UnitModels.DrawRecord draw = part.draw;
                            context.cmd.DrawMesh(draw.mesh, draw.matrix, passData.material, draw.slot, 0,
                                                 passData.properties);
                        }
                    });
                }

                using (var builder = renderGraph.AddRasterRenderPass("Occluded unit outlines", out CompositeData data))
                {
                    data.mask = mask;
                    data.bounds = frame.ViewportBounds;
                    data.darkEdge = frame.DarkEdge;
                    data.material = material;
                    data.properties = outlineProperties;
                    float radius = UnitModels.OccludedOutlineWidthPixels;
                    data.sampleSize = new Vector4(radius * targetInfo.width / cameraData.camera.pixelWidth,
                                                  radius * targetInfo.height / cameraData.camera.pixelHeight,
                                                  targetInfo.width - 1, targetInfo.height - 1);

                    builder.UseTexture(mask, AccessFlags.Read);
                    builder.SetRenderAttachment(target, 0, AccessFlags.Write);
                    builder.SetRenderFunc(static (CompositeData passData, RasterGraphContext context) =>
                    {
                        passData.properties.SetTexture(MaskId, (Texture)passData.mask);
                        passData.properties.SetVector(BoundsId, passData.bounds);
                        passData.properties.SetVector(SampleSizeId, passData.sampleSize);
                        passData.properties.SetColor(DarkEdgeId, passData.darkEdge);
                        context.cmd.DrawProcedural(Matrix4x4.identity, passData.material, 1,
                                                    MeshTopology.Triangles, 6, 1, passData.properties);
                    });
                }
            }
        }
    }
}
