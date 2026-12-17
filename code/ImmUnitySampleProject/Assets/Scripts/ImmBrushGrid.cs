using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using UnityEngine.Rendering.Universal;

namespace ImmPlayer
{
    // Request the depth copy only while the artist is using the guide.
    internal sealed class ImmBrushGrid : ScriptableRenderPass, System.IDisposable
    {
        private readonly Camera camera;
        private readonly Material material;
        private bool active;

        internal ImmBrushGrid(Camera camera)
        {
            this.camera = camera;
            material = new Material(Resources.Load<Shader>("ImmBrushGrid"));
            renderPassEvent = RenderPassEvent.AfterRenderingTransparents + 1;
            ConfigureInput(ScriptableRenderPassInput.Depth);
            RenderPipelineManager.beginCameraRendering += Enqueue;
        }

        internal void UpdateTip(Vector3? tip, Matrix4x4 scene)
        {
            active = tip.HasValue;
            if (!active) return;
            material.SetVector("_Tip", tip.Value);
            material.SetMatrix("_WorldToScene", scene.inverse);
        }

        private void Enqueue(ScriptableRenderContext context, Camera target)
        {
            if (active && target == camera && target.TryGetComponent<UniversalAdditionalCameraData>(out var data))
                data.scriptableRenderer.EnqueuePass(this);
        }

        private sealed class PassData { internal Material Material; }

        public override void RecordRenderGraph(RenderGraph graph, ContextContainer frameData)
        {
            var resources = frameData.Get<UniversalResourceData>();
            if (!resources.cameraDepthTexture.IsValid() || !resources.activeColorTexture.IsValid()) return;
            using var builder = graph.AddRasterRenderPass<PassData>("IMM brush grid", out var pass);
            pass.Material = material;
            builder.UseTexture(resources.cameraDepthTexture, AccessFlags.Read);
            builder.SetRenderAttachment(resources.activeColorTexture, 0, AccessFlags.Write);
            builder.SetRenderFunc(static (PassData data, RasterGraphContext context) =>
                Blitter.BlitTexture(context.cmd, new Vector4(1, 1, 0, 0), data.Material, 0));
        }

        public void Dispose()
        {
            RenderPipelineManager.beginCameraRendering -= Enqueue;
            Object.Destroy(material);
        }
    }
}
