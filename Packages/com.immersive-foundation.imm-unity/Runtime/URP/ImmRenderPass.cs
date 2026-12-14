using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using UnityEngine.Rendering.Universal;

namespace ImmPlayer
{
    // The session owner supplies an acknowledged transport; camera IDs come from opt-in.
    internal sealed class ImmRenderPass : ScriptableRenderPass
    {
        private sealed class PassData
        {
            internal TextureHandle Color, Depth;
            internal bool SinglePassStereo;
            internal bool DynamicResolution;
            internal Rect XrViewport;
            internal int XrPassIndex;
            internal ImmRenderGraphTransport Transport;
            internal ImmRenderPass Owner;
            internal int CameraId;
            internal int FrameIndex;
            internal Camera SourceCamera;
            internal Matrix4x4 View, Projection;
            internal Matrix4x4 LeftView, LeftProjection, RightView, RightProjection;
        }

        private readonly HashSet<string> reported = new HashSet<string>();
        private readonly ImmRenderGraphTransport transport;

        internal ImmRenderPass(ImmRenderGraphTransport transport)
        {
            this.transport = transport ?? throw new ArgumentNullException(nameof(transport));
            // Backdrops must survive Unity's skybox while sharing opaque depth;
            // later transparent geometry must still compose over IMM surfaces.
            renderPassEvent = RenderPassEvent.AfterRenderingSkybox;
            // Request addressable attachments explicitly. Do not infer that URP always
            // renders to a RenderTexture, or reinterpret a native texture as a render buffer.
            requiresIntermediateTexture = true;
        }

        public override void RecordRenderGraph(RenderGraph graph, ContextContainer frameData)
        {
            using var allocation = ImmRenderingDiagnostics.Measure(ImmRenderCallback.RecordRenderGraph);
            if (transport.IsDisposed) return;
            transport.Poll();
            if (!transport.IsReady) return;
            var camera = frameData.Get<UniversalCameraData>();
            if (!ImmCamera.TryAcquire(camera.camera, out int cameraId)) return;
            bool xr = camera.xr.enabled;
            bool singlePassStereo = xr && camera.xr.singlePassEnabled;
            var api = SystemInfo.graphicsDeviceType;
            if (xr && api == GraphicsDeviceType.Metal)
            {
                if (camera.xr.xrLayoutType != XRLayoutType.TwoPassStereo ||
                    camera.xr.viewCount != 1 || (uint)camera.xr.multipassId >= 2)
                {
                    Report("IMM Metal XR requires OpenXR Multi Pass with one view per eye pass.");
                    return;
                }
            }
            else if (xr && (!singlePassStereo || camera.xr.viewCount != 2 ||
                !camera.xr.isFirstCameraPass || !camera.xr.isLastCameraPass ||
                camera.xr.GetTextureArraySlice(0) != 0 || camera.xr.GetTextureArraySlice(1) != 1 ||
                camera.xr.GetViewport(0) != camera.xr.GetViewport(1)))
            {
                Report("IMM XR requires one XR pass with two single-pass views in slices 0 and 1 and matching viewports.");
                return;
            }
            if (camera.renderType != CameraRenderType.Base || camera.camera.rect != new Rect(0, 0, 1, 1))
            {
                Report("Camera stacks and partial camera viewports are not implemented yet.");
                return;
            }
            var resources = frameData.Get<UniversalResourceData>();
            if (!resources.activeColorTexture.IsValid() || !resources.activeDepthTexture.IsValid())
            {
                Report("The IMM pass requires active colour and depth attachments.");
                return;
            }
            if (api == GraphicsDeviceType.Vulkan)
            {
                // A raster pass establishes the host native render pass. An unsafe
                // pass declares resource access but supplies no attachment binding.
                using (var builder = graph.AddRasterRenderPass<PassData>("IMM Vulkan rendering", out var data))
                {
                    PopulateData(data, camera, resources, cameraId, singlePassStereo);
                    builder.SetRenderAttachment(data.Color, 0, AccessFlags.ReadWrite);
                    builder.SetRenderAttachmentDepth(data.Depth, AccessFlags.ReadWrite);
                    builder.AllowGlobalStateModification(true);
                    builder.AllowPassCulling(false);
                    builder.SetRenderFunc(static (PassData pass, RasterGraphContext context) =>
                        ExecuteNative(pass, null, context.GetTextureUVOrigin(pass.Color) == TextureUVOrigin.BottomLeft, context.cmd));
                }
                return;
            }
            using (var builder = graph.AddUnsafePass<PassData>("IMM native rendering", out var data))
            {
                PopulateData(data, camera, resources, cameraId, singlePassStereo);
                builder.UseTexture(data.Color, AccessFlags.ReadWrite);
                builder.UseTexture(data.Depth, AccessFlags.ReadWrite);
                builder.AllowPassCulling(false);
                builder.SetRenderFunc(static (PassData pass, UnsafeGraphContext context) => ExecuteNative(pass, CommandBufferHelpers.GetNativeCommandBuffer(context.cmd),
                    context.GetTextureUVOrigin(pass.Color) == TextureUVOrigin.BottomLeft));
            }
        }

        private void PopulateData(PassData data, UniversalCameraData camera,
            UniversalResourceData resources, int cameraId, bool singlePassStereo)
        {
            data.Color = resources.activeColorTexture;
            data.Depth = resources.activeDepthTexture;
            data.Transport = transport;
            data.CameraId = cameraId;
            data.FrameIndex = Time.frameCount;
            data.SourceCamera = camera.camera;
            data.Owner = this;
            data.View = camera.GetViewMatrix();
            data.Projection = camera.GetProjectionMatrix();
            data.SinglePassStereo = singlePassStereo;
            data.XrPassIndex = camera.xr.enabled ? camera.xr.multipassId : -1;
            data.DynamicResolution = camera.camera.allowDynamicResolution;
            if (singlePassStereo)
            {
                data.XrViewport = camera.xr.GetViewport(0);
                data.View = camera.xr.cullingParams.stereoViewMatrix;
                data.Projection = camera.xr.cullingParams.stereoProjectionMatrix;
                data.LeftView = camera.GetViewMatrix(0);
                data.LeftProjection = camera.GetProjectionMatrix(0);
                data.RightView = camera.GetViewMatrix(1);
                data.RightProjection = camera.GetProjectionMatrix(1);
            }
        }

        private static void ExecuteNative(PassData data, CommandBuffer commands, bool flipped, RasterCommandBuffer rasterCommands = null)
        {
            using var allocation = ImmRenderingDiagnostics.Measure(ImmRenderCallback.ExecuteNative);
            if (data.Transport.IsDisposed) return;
            // Resolve handles only while the graph's resource registry is active.
            RTHandle color = data.Color;
            RTHandle depth = data.Depth;
            if (color.rt == null || depth.rt == null)
            {
                data.Owner.Report("IMM requires addressable intermediate colour and depth attachments.");
                return;
            }
            var c = color.rt;
            var d = depth.rt;
            var dimension = data.SinglePassStereo ? TextureDimension.Tex2DArray : TextureDimension.Tex2D;
            int slices = data.SinglePassStereo ? 2 : 1;
            // Vulkan borrows Unity's current raster pass and already accepts a
            // viewport smaller than its attachments. XR supplies the active eye
            // region; allowDynamicResolution alone is not an invalid attachment.
            bool scaledXr = data.SinglePassStereo && SystemInfo.graphicsDeviceType == GraphicsDeviceType.Vulkan;
            bool activeScaling = data.DynamicResolution ||
                ((c.useDynamicScale || d.useDynamicScale) &&
                    (ScalableBufferManager.widthScaleFactor != 1f || ScalableBufferManager.heightScaleFactor != 1f));
            if (c.dimension != dimension || d.dimension != dimension ||
                c.volumeDepth != slices || d.volumeDepth != slices || c.width != d.width || c.height != d.height ||
                c.antiAliasing != d.antiAliasing ||
                (c.antiAliasing != 1 && c.antiAliasing != 2 && c.antiAliasing != 4 && c.antiAliasing != 8) ||
                (!scaledXr && activeScaling))
            {
                data.Owner.Report($"IMM attachment validation failed: xrPass={data.XrPassIndex} singlePassStereo={data.SinglePassStereo} color={c.width}x{c.height}/{c.volumeDepth}/{c.dimension}/{c.antiAliasing} depth={d.width}x{d.height}/{d.volumeDepth}/{d.dimension}/{d.antiAliasing} dynamicResolution={data.DynamicResolution} scale={ScalableBufferManager.widthScaleFactor},{ScalableBufferManager.heightScaleFactor}. Dynamic resolution is supported only for Vulkan XR.");
                return;
            }
            uint colorFormat = AttachmentFormat(c.graphicsFormat);
            uint depthFormat = AttachmentFormat(d.depthStencilFormat);
            if (colorFormat == 0 || depthFormat == 0)
            {
                data.Owner.Report($"Unsupported IMM attachment formats: {c.graphicsFormat}, {d.depthStencilFormat}.");
                return;
            }
            // Send Unity GPU projections unchanged. The Vulkan adapter separately
            // matches Unity's vertex-compiler clip-Y conversion and raster winding.
            Matrix4x4 projection = GL.GetGPUProjectionMatrix(data.Projection, flipped);
            var size = color.useScaling
                ? color.GetScaledSize(color.rtHandleProperties.currentViewportSize)
                : new Vector2Int(c.width, c.height);
            var depthSize = depth.useScaling
                ? depth.GetScaledSize(depth.rtHandleProperties.currentViewportSize)
                : new Vector2Int(d.width, d.height);
            // Unity scales SetViewport's logical coordinates for dynamic render
            // targets. Native Vulkan commands need physical pixel coordinates instead.
            var unityViewport = new Rect(0, 0, size.x, size.y);
            var colorPhysical = new Vector2Int(c.width, c.height);
            var depthPhysical = new Vector2Int(d.width, d.height);
            if (scaledXr)
            {
                colorPhysical = new Vector2Int(XRSystem.ScaleTextureWidthForXR(c), XRSystem.ScaleTextureHeightForXR(c));
                depthPhysical = new Vector2Int(XRSystem.ScaleTextureWidthForXR(d), XRSystem.ScaleTextureHeightForXR(d));
                size = GetPhysicalViewportSize(size, new Vector2Int(c.width, c.height), colorPhysical);
                depthSize = GetPhysicalViewportSize(depthSize, new Vector2Int(d.width, d.height), depthPhysical);
            }
            if (size.x > c.width || size.y > c.height || depthSize.x > d.width || depthSize.y > d.height ||
                !TryResolveViewport(data.SinglePassStereo, scaledXr, data.XrViewport, size, depthSize, out var viewport))
            {
                data.Owner.Report($"IMM intermediate viewport validation failed: display=({data.XrViewport.x:R},{data.XrViewport.y:R},{data.XrViewport.width:R},{data.XrViewport.height:R}) logical={unityViewport} colorViewport={size} depthViewport={depthSize} colorPhysical={colorPhysical} depthPhysical={depthPhysical} scale={ScalableBufferManager.widthScaleFactor:R},{ScalableBufferManager.heightScaleFactor:R} scaledXr={scaledXr}.");
                return;
            }
            if (!scaledXr) unityViewport = new Rect(viewport.x, viewport.y, viewport.width, viewport.height);
            var colorTarget = new RenderTargetIdentifier(color.nameID, 0, CubemapFace.Unknown, data.SinglePassStereo ? -1 : 0);
            var depthTarget = new RenderTargetIdentifier(depth.nameID, 0, CubemapFace.Unknown, data.SinglePassStereo ? -1 : 0);
            if (commands != null)
            {
                commands.SetRenderTarget(colorTarget, RenderBufferLoadAction.Load, RenderBufferStoreAction.Store,
                    depthTarget, RenderBufferLoadAction.Load, RenderBufferStoreAction.Store);
                commands.SetViewport(unityViewport);
            }
            else rasterCommands.SetViewport(unityViewport);
            IntPtr colorBuffer = c.colorBuffer.GetNativeRenderBufferPtr();
            IntPtr depthBuffer = d.depthBuffer.GetNativeRenderBufferPtr();
            // iOS MSAA depth can have a texture without a Unity RenderBuffer wrapper.
            // Keep the native texture's type explicit in the packet operation.
            bool depthIsMetalTexture = depthBuffer == IntPtr.Zero && SystemInfo.graphicsDeviceType == GraphicsDeviceType.Metal;
            if (depthIsMetalTexture) depthBuffer = d.GetNativeDepthBufferPtr();
            if (depthBuffer == IntPtr.Zero && (SystemInfo.graphicsDeviceType == GraphicsDeviceType.Vulkan ||
                SystemInfo.graphicsDeviceType == GraphicsDeviceType.Direct3D12))
            {
                d.GetNativeDepthBufferPtr();
                depthBuffer = d.depthBuffer.GetNativeRenderBufferPtr();
            }
            if (colorBuffer == IntPtr.Zero)
            {
                // RenderGraph allocation can precede native surface creation.
                // Materialize the texture, then fetch its Unity buffer wrapper again.
                // The texture pointer may refer to the resolve image, so do not submit
                // it in place of the multisample colour attachment.
                c.GetNativeTexturePtr();
                colorBuffer = c.colorBuffer.GetNativeRenderBufferPtr();
            }
            if (colorBuffer == IntPtr.Zero || depthBuffer == IntPtr.Zero)
                throw new InvalidOperationException($"[IMM_RENDER_GRAPH] Missing native attachments: colorMissing={colorBuffer == IntPtr.Zero} depthMissing={depthBuffer == IntPtr.Zero} color={c.name} format={c.graphicsFormat} samples={c.antiAliasing} memoryless={c.memorylessMode} created={c.IsCreated()} depth={d.name} format={d.depthStencilFormat} samples={d.antiAliasing} memoryless={d.memorylessMode} created={d.IsCreated()}.");
            data.Transport.QueueRender(commands, data.CameraId,
                colorBuffer, depthBuffer,
                colorFormat, depthFormat, viewport, data.View, projection,
                data.SinglePassStereo ? data.LeftView : null,
                data.SinglePassStereo ? GL.GetGPUProjectionMatrix(data.LeftProjection, flipped) : null,
                data.SinglePassStereo ? data.RightView : null,
                data.SinglePassStereo ? GL.GetGPUProjectionMatrix(data.RightProjection, flipped) : null,
                depthIsMetalTexture: depthIsMetalTexture, rasterCommands: rasterCommands,
                sourceCamera: data.SourceCamera, frameIndex: data.FrameIndex, xrPassIndex: data.XrPassIndex);
            // The native event uses its own command list and restores resource states.
            // Rebind Unity attachments/viewport after the event for subsequent graph work.
            if (commands != null)
            {
                commands.SetRenderTarget(colorTarget, RenderBufferLoadAction.Load, RenderBufferStoreAction.Store,
                    depthTarget, RenderBufferLoadAction.Load, RenderBufferStoreAction.Store);
                commands.SetViewport(unityViewport);
            }
            else rasterCommands.SetViewport(unityViewport);
        }

        internal static Vector2Int GetPhysicalViewportSize(Vector2Int logicalViewport,
            Vector2Int logicalAllocation, Vector2Int physicalAllocation)
        {
            if (logicalViewport.x <= 0 || logicalViewport.y <= 0 ||
                logicalAllocation.x <= 0 || logicalAllocation.y <= 0 ||
                physicalAllocation.x <= 0 || physicalAllocation.y <= 0 ||
                logicalViewport.x > logicalAllocation.x || logicalViewport.y > logicalAllocation.y)
                return Vector2Int.zero;
            // Round up pixel boundaries as Unity's dynamic-resolution sizing does.
            // Use integer arithmetic so normalized XR floats never decide validity.
            return new Vector2Int(
                (int)(((long)logicalViewport.x * physicalAllocation.x + logicalAllocation.x - 1) / logicalAllocation.x),
                (int)(((long)logicalViewport.y * physicalAllocation.y + logicalAllocation.y - 1) / logicalAllocation.y));
        }

        internal static bool TryResolveViewport(bool stereo, bool scaledXr, Rect xrViewport,
            Vector2Int colorSize, Vector2Int depthSize, out RectInt viewport)
        {
            viewport = default;
            if (colorSize != depthSize || colorSize.x <= 0 || colorSize.y <= 0) return false;
            viewport = new RectInt(0, 0, colorSize.x, colorSize.y);
            // URP applies xr.GetViewport only to its backbuffer. This pass requires
            // intermediate attachments, whose physical region starts at (0,0).
            // Keep the existing full-eye contract for the other graphics backends.
            return !stereo || scaledXr || xrViewport == new Rect(0, 0, colorSize.x, colorSize.y);
        }

        private void Report(string message)
        {
            if (reported.Add(message)) Debug.LogError($"[IMM_RENDER_GRAPH] {message}");
        }

        private static uint AttachmentFormat(GraphicsFormat format)
        {
            switch (format)
            {
                case GraphicsFormat.R8G8B8A8_UNorm: return 28;
                case GraphicsFormat.R8G8B8A8_SRGB: return 29;
                case GraphicsFormat.B8G8R8A8_UNorm: return 87;
                case GraphicsFormat.B8G8R8A8_SRGB: return 91;
                case GraphicsFormat.R16G16B16A16_SFloat: return 10;
                case GraphicsFormat.B10G11R11_UFloatPack32: return 26;
                case GraphicsFormat.D16_UNorm: return 55;
                case GraphicsFormat.D24_UNorm_S8_UInt: return 45;
                case GraphicsFormat.D32_SFloat: return 40;
                case GraphicsFormat.D32_SFloat_S8_UInt: return 20;
                default: return 0;
            }
        }
    }
}
