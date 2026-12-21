using System;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.Build.Reporting;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEditor.XR.Management;
using UnityEngine.XR.Management;

namespace ImmPlayer.Editor
{
    public static class BuildAutomation
    {
        private static readonly string[] SmokeScenes =
        {
            "Assets/Scenes/SampleScene.unity"
        };
        private const string VrSmokeScene = "Assets/Scenes/SampleSceneVR.unity";
        private const string EditorSmokeCapturePathEnv = "IMM_UNITY_EDITOR_SMOKE_CAPTURE_PATH";
        private const string RuntimeSmokeCapturePathEnv = "IMM_UNITY_SMOKE_CAPTURE_PATH";
        private const string RuntimeSmokeFramesEnv = "IMM_UNITY_SMOKE_FRAMES";
        private const string RuntimeSmokeQuitEnv = "IMM_UNITY_SMOKE_QUIT";
        private const string RuntimeSmokeCompositionProbeEnv = "IMM_UNITY_SMOKE_COMPOSITION_PROBE";
        private const string RuntimeSmokeOverlayProbeEnv = "IMM_UNITY_SMOKE_OVERLAY_PROBE";
        private const string RuntimeSmokeXrProbeEnv = "IMM_UNITY_SMOKE_XR_PROBE";
        private const string RuntimeSmokeDisabledEnv = "IMM_UNITY_SMOKE_DISABLED";
        private const string EditorOverlayFixtureEnv = "IMM_UNITY_EDITOR_OVERLAY_FIXTURE";
        private const string EditorOverlayFixtureSolidClearEnv = "IMM_UNITY_EDITOR_OVERLAY_FIXTURE_SOLID_CLEAR";
        private const string EditorOverlayFixtureSecondCameraEnv = "IMM_UNITY_EDITOR_OVERLAY_FIXTURE_SECOND_CAMERA";
        private const string EditorSmokeActiveKey = "IMM_EDITOR_SMOKE_ACTIVE";
        private const string EditorSmokeCapturePathKey = "IMM_EDITOR_SMOKE_CAPTURE_PATH";
        private const string EditorSmokeCaptureRequestedKey = "IMM_EDITOR_SMOKE_CAPTURE_REQUESTED";
        private const string EditorSmokeNativeLogPathKey = "IMM_EDITOR_SMOKE_NATIVE_LOG_PATH";
        private const string EditorSmokePreviousFileLoggingKey = "IMM_EDITOR_SMOKE_PREVIOUS_FILE_LOGGING";
        private const string EditorSmokeStartTicksKey = "IMM_EDITOR_SMOKE_START_TICKS";
        private const string EditorSmokeCapturePathArg = "-immSmokeCapturePath";
        private const string EditorSmokePlayerPathArg = "-immSmokePlayerPath";
        private const string IosPlayerPathArg = "-immIosPlayerPath";
        private const int EditorSmokeReadyPumpCount = 3;
        private static readonly TimeSpan EditorSmokePumpInterval = TimeSpan.FromMilliseconds(100.0);

        private static string s_EditorSmokeCapturePath;
        private static DateTime s_EditorSmokeStartTimeUtc;
        private static DateTime s_EditorSmokeLastPumpTimeUtc;
        private static bool s_EditorSmokeRequestedExit;
        private static int s_EditorSmokeReadyPumpCount;

        public static void BuildAndroidDebug()
        {
            string projectPath = Directory.GetCurrentDirectory();
            string outputDir = Path.Combine(projectPath, "Builds", "Android");
            Directory.CreateDirectory(outputDir);

            string outputApk = Path.Combine(outputDir, "IMMUnityTest.apk");
            string[] scenes = EditorBuildSettings.scenes
                .Where(s => s.enabled)
                .Select(s => s.path)
                .ToArray();

            if (scenes.Length == 0)
            {
                throw new InvalidOperationException("No enabled scenes in EditorBuildSettings.");
            }

            var options = new BuildPlayerOptions
            {
                scenes = scenes,
                locationPathName = outputApk,
                target = BuildTarget.Android,
                options = BuildOptions.Development | BuildOptions.AllowDebugging
            };

            BuildReport report = BuildPipeline.BuildPlayer(options);
            if (report.summary.result != BuildResult.Succeeded)
            {
                throw new InvalidOperationException($"Android build failed: {report.summary.result}");
            }

            UnityEngine.Debug.Log($"[IMM_AUTOBUILD] Android build succeeded: {outputApk}");
        }

        public static void BuildAndroidVulkanSmokePlayer() => BuildAndroidVulkanSmokePlayers(true, true);

        public static void BuildAndroidVulkanNonXrSmokePlayer() => BuildAndroidVulkanSmokePlayers(true, false);

        public static void BuildAndroidVulkanUrpSmokePlayer() => BuildAndroidVulkanSmokePlayers(false, true);

        private static void BuildAndroidVulkanSmokePlayers(bool buildNonXr, bool buildUrp)
        {
            EnsureBuildTargetSupported(BuildTargetGroup.Android, BuildTarget.Android, "Android");

            PlayerSettings.SetUseDefaultGraphicsAPIs(BuildTarget.Android, false);
            PlayerSettings.SetGraphicsAPIs(BuildTarget.Android, new[] { GraphicsDeviceType.Vulkan });

            string outputPath = GetCommandLineValue(EditorSmokePlayerPathArg);
            if (string.IsNullOrEmpty(outputPath))
            {
                outputPath = Path.Combine("..", "build", "unity-smoke", "android-vulkan-smoke-player", "ImmUnitySmoke.apk");
            }
            outputPath = Path.GetFullPath(outputPath);

            string outputDir = Path.GetDirectoryName(outputPath);
            if (!string.IsNullOrEmpty(outputDir))
            {
                Directory.CreateDirectory(outputDir);
            }

            AndroidArchitecture previousArchitectures = PlayerSettings.Android.targetArchitectures;
            bool previousOptimizedFramePacing = PlayerSettings.Android.optimizedFramePacing;
            UIOrientation previousOrientation = PlayerSettings.defaultInterfaceOrientation;
            XRGeneralSettings androidXrSettings =
                XRGeneralSettingsPerBuildTarget.XRGeneralSettingsForBuildTarget(BuildTargetGroup.Android);
            bool previousInitManagerOnStart = androidXrSettings != null && androidXrSettings.InitManagerOnStart;
            try
            {
                PlayerSettings.Android.targetArchitectures = AndroidArchitecture.ARM64;
                // Robo relaunches can rotate the device and overwrite landscape evidence
                // with a portrait framebuffer resampled to the fixed capture dimensions.
                PlayerSettings.defaultInterfaceOrientation = UIOrientation.LandscapeLeft;
                // Firebase may focus the activity twice during a Robo run. Unity
                // 6.0.3's Swappy Vulkan wrapper can dereference an uninitialized
                // mutex during that second focus transition, after valid captures
                // were already produced. This validation build does not measure
                // frame pacing, so keep Swappy out of its presentation path.
                PlayerSettings.Android.optimizedFramePacing = false;
                Debug.Log("[IMM_UNITY_ANDROID_VK_CI_FRAME_PACING_20260803] optimizedFramePacing=0");
                if (androidXrSettings != null)
                {
                    androidXrSettings.InitManagerOnStart = false;
                }

                if (buildNonXr)
                {
                    BuildPlayer(
                        BuildTarget.Android,
                        outputPath,
                        BuildOptions.Development,
                        "Android Vulkan non-XR smoke player",
                        new[] { "IMM_UNITY_ANDROID_VULKAN_CI" });
                }
                if (buildUrp)
                {
                    BuildUrpPlayer(BuildTarget.Android, GraphicsDeviceType.Vulkan,
                        buildNonXr ? Path.Combine(Path.GetDirectoryName(outputPath), "urp", "ImmUnityUrpSmoke.apk") : outputPath);
                }
            }
            finally
            {
                PlayerSettings.Android.targetArchitectures = previousArchitectures;
                PlayerSettings.Android.optimizedFramePacing = previousOptimizedFramePacing;
                PlayerSettings.defaultInterfaceOrientation = previousOrientation;
                if (androidXrSettings != null)
                {
                    androidXrSettings.InitManagerOnStart = previousInitManagerOnStart;
                }
            }
        }

        public static void BuildMacOSDevelopment()
        {
            EnsureBuildTargetSupported(BuildTargetGroup.Standalone, BuildTarget.StandaloneOSX, "macOS");

            string projectPath = Directory.GetCurrentDirectory();
            string outputDir = Path.Combine(projectPath, "Builds", "macOS");
            Directory.CreateDirectory(outputDir);

            PlayerSettings.SetUseDefaultGraphicsAPIs(BuildTarget.StandaloneOSX, false);
            PlayerSettings.SetGraphicsAPIs(BuildTarget.StandaloneOSX, new[] { GraphicsDeviceType.Metal });

            string outputApp = Path.Combine(outputDir, "IMMUnityTest.app");
            BuildPlayer(BuildTarget.StandaloneOSX, outputApp, BuildOptions.Development, "macOS");
        }

        public static void BuildMacOSMetalSmokePlayer()
        {
            EnsureBuildTargetSupported(BuildTargetGroup.Standalone, BuildTarget.StandaloneOSX, "macOS");

            PlayerSettings.SetUseDefaultGraphicsAPIs(BuildTarget.StandaloneOSX, false);
            PlayerSettings.SetGraphicsAPIs(BuildTarget.StandaloneOSX, new[] { GraphicsDeviceType.Metal });

            string outputPath = GetCommandLineValue(EditorSmokePlayerPathArg);
            if (string.IsNullOrEmpty(outputPath))
            {
                outputPath = Path.Combine("..", "build", "unity-smoke", "macos-metal-smoke-player", "ImmUnitySmoke.app");
            }
            outputPath = Path.GetFullPath(outputPath);

            string outputDir = Path.GetDirectoryName(outputPath);
            if (!string.IsNullOrEmpty(outputDir))
            {
                Directory.CreateDirectory(outputDir);
            }

            BuildPlayer(BuildTarget.StandaloneOSX, outputPath, BuildOptions.Development, "macOS Metal smoke player");
        }

        public static void BuildMacOSMetalSmokePlayerAndRunEditorPlayModeSmoke()
        {
            BuildMacOSMetalSmokePlayer();
            string basePath = GetCommandLineValue(EditorSmokePlayerPathArg);
            string outputDirectory = string.IsNullOrEmpty(basePath)
                ? Path.Combine("..", "build", "unity-smoke", "macos-metal")
                : Path.GetDirectoryName(Path.GetFullPath(basePath));
            BuildUrpPlayer(BuildTarget.StandaloneOSX, GraphicsDeviceType.Metal,
                Path.GetFullPath(Path.Combine(outputDirectory, "urp", "ImmUnityUrpSmoke.app")));
            RunMacOSEditorPlayModeSmoke();
        }

        public static void BuildIOSDevelopment()
        {
            EnsureBuildTargetSupported(BuildTargetGroup.iOS, BuildTarget.iOS, "iOS");

            string projectPath = Directory.GetCurrentDirectory();
            string outputDir = Path.Combine(projectPath, "Builds", "iOS");
            Directory.CreateDirectory(outputDir);

            PlayerSettings.iOS.sdkVersion = iOSSdkVersion.DeviceSDK;
            PlayerSettings.SetUseDefaultGraphicsAPIs(BuildTarget.iOS, false);
            PlayerSettings.SetGraphicsAPIs(BuildTarget.iOS, new[] { GraphicsDeviceType.Metal });

            BuildPlayer(BuildTarget.iOS, outputDir, BuildOptions.Development, "iOS");
        }

        public static void BuildIOSSimulatorDevelopment()
        {
            EnsureBuildTargetSupported(BuildTargetGroup.iOS, BuildTarget.iOS, "iOS Simulator");

            string projectPath = Directory.GetCurrentDirectory();
            string outputDir = Path.Combine(projectPath, "Builds", "iOSSimulator");
            Directory.CreateDirectory(outputDir);

            PlayerSettings.iOS.sdkVersion = iOSSdkVersion.SimulatorSDK;
            PlayerSettings.SetUseDefaultGraphicsAPIs(BuildTarget.iOS, false);
            PlayerSettings.SetGraphicsAPIs(BuildTarget.iOS, new[] { GraphicsDeviceType.Metal });

            BuildPlayer(BuildTarget.iOS, outputDir, BuildOptions.Development, "iOS Simulator");
        }

        public static void BuildIOSCIPlayer()
        {
            EnsureBuildTargetSupported(BuildTargetGroup.iOS, BuildTarget.iOS, "iOS");

            string outputPath = GetCommandLineValue(IosPlayerPathArg);
            if (string.IsNullOrEmpty(outputPath))
            {
                outputPath = Path.Combine("..", "build", "unity-smoke", "ios-metal-player");
            }
            outputPath = Path.GetFullPath(outputPath);
            Directory.CreateDirectory(outputPath);

            iOSSdkVersion previousSdkVersion = PlayerSettings.iOS.sdkVersion;
            bool previousDefaultGraphicsApis = PlayerSettings.GetUseDefaultGraphicsAPIs(BuildTarget.iOS);
            GraphicsDeviceType[] previousGraphicsApis = PlayerSettings.GetGraphicsAPIs(BuildTarget.iOS);
            XRGeneralSettings iosXrSettings =
                XRGeneralSettingsPerBuildTarget.XRGeneralSettingsForBuildTarget(BuildTargetGroup.iOS);
            bool previousInitManagerOnStart = iosXrSettings != null && iosXrSettings.InitManagerOnStart;
            try
            {
                PlayerSettings.iOS.sdkVersion = iOSSdkVersion.DeviceSDK;
                PlayerSettings.SetUseDefaultGraphicsAPIs(BuildTarget.iOS, false);
                PlayerSettings.SetGraphicsAPIs(BuildTarget.iOS, new[] { GraphicsDeviceType.Metal });
                if (iosXrSettings != null)
                {
                    iosXrSettings.InitManagerOnStart = false;
                }

                Debug.Log($"[IMM_UNITY_IOS_BUILD_20260812] renderer=Metal sdk=DeviceSDK scene={SmokeScenes[0]} xrStartup=disabled output={outputPath}");
                BuildPlayer(
                    BuildTarget.iOS,
                    outputPath,
                    BuildOptions.Development,
                    "iOS Metal CI player");
            }
            finally
            {
                PlayerSettings.iOS.sdkVersion = previousSdkVersion;
                PlayerSettings.SetUseDefaultGraphicsAPIs(BuildTarget.iOS, previousDefaultGraphicsApis);
                if (!previousDefaultGraphicsApis && previousGraphicsApis != null && previousGraphicsApis.Length > 0)
                {
                    PlayerSettings.SetGraphicsAPIs(BuildTarget.iOS, previousGraphicsApis);
                }
                if (iosXrSettings != null)
                {
                    iosXrSettings.InitManagerOnStart = previousInitManagerOnStart;
                }
            }
        }

        public static void BuildIOSSimulatorCIPlayer()
        {
            EnsureBuildTargetSupported(BuildTargetGroup.iOS, BuildTarget.iOS, "iOS Simulator");

            string outputPath = GetCommandLineValue(IosPlayerPathArg);
            if (string.IsNullOrEmpty(outputPath))
            {
                outputPath = Path.Combine("..", "build", "unity-smoke", "ios-metal-simulator");
            }
            outputPath = Path.GetFullPath(outputPath);
            Directory.CreateDirectory(outputPath);

            iOSSdkVersion previousSdkVersion = PlayerSettings.iOS.sdkVersion;
            bool previousDefaultGraphicsApis = PlayerSettings.GetUseDefaultGraphicsAPIs(BuildTarget.iOS);
            GraphicsDeviceType[] previousGraphicsApis = PlayerSettings.GetGraphicsAPIs(BuildTarget.iOS);
            XRGeneralSettings iosXrSettings =
                XRGeneralSettingsPerBuildTarget.XRGeneralSettingsForBuildTarget(BuildTargetGroup.iOS);
            bool previousInitManagerOnStart = iosXrSettings != null && iosXrSettings.InitManagerOnStart;
            try
            {
                PlayerSettings.iOS.sdkVersion = iOSSdkVersion.SimulatorSDK;
                PlayerSettings.SetUseDefaultGraphicsAPIs(BuildTarget.iOS, false);
                PlayerSettings.SetGraphicsAPIs(BuildTarget.iOS, new[] { GraphicsDeviceType.Metal });
                if (iosXrSettings != null)
                {
                    iosXrSettings.InitManagerOnStart = false;
                }

                Debug.Log($"[IMM_UNITY_IOS_SIM_BUILD_20260813] renderer=Metal sdk=SimulatorSDK scene={SmokeScenes[0]} xrStartup=disabled output={outputPath}");
                BuildPlayer(
                    BuildTarget.iOS,
                    outputPath,
                    BuildOptions.Development,
                    "iOS Simulator Metal CI player");
                BuildUrpPlayer(BuildTarget.iOS, GraphicsDeviceType.Metal,
                    Path.Combine(Path.GetDirectoryName(outputPath), "simulator-urp-xcode"));
            }
            finally
            {
                PlayerSettings.iOS.sdkVersion = previousSdkVersion;
                PlayerSettings.SetUseDefaultGraphicsAPIs(BuildTarget.iOS, previousDefaultGraphicsApis);
                if (!previousDefaultGraphicsApis && previousGraphicsApis != null && previousGraphicsApis.Length > 0)
                {
                    PlayerSettings.SetGraphicsAPIs(BuildTarget.iOS, previousGraphicsApis);
                }
                if (iosXrSettings != null)
                {
                    iosXrSettings.InitManagerOnStart = previousInitManagerOnStart;
                }
            }
        }

        public static void RunMacOSEditorPlayModeSmoke()
        {
            EnsureBuildTargetSupported(BuildTargetGroup.Standalone, BuildTarget.StandaloneOSX, "macOS");

            PlayerSettings.SetUseDefaultGraphicsAPIs(BuildTarget.StandaloneOSX, false);
            PlayerSettings.SetGraphicsAPIs(BuildTarget.StandaloneOSX, new[] { GraphicsDeviceType.Metal });

            RunEditorPlayModeSmoke("macOS", SmokeScenes[0], Path.Combine("..", "build", "unity-smoke", "macos-editor-playmode.png"), false, false);
        }

        public static void RunWindowsDirectXEditorPlayModeSmoke()
        {
            EnsureBuildTargetSupported(BuildTargetGroup.Standalone, BuildTarget.StandaloneWindows64, "Windows");

            PlayerSettings.SetUseDefaultGraphicsAPIs(BuildTarget.StandaloneWindows64, false);
            PlayerSettings.SetGraphicsAPIs(BuildTarget.StandaloneWindows64, new[] { GraphicsDeviceType.Direct3D11 });

            RunEditorPlayModeSmoke("Windows DirectX", SmokeScenes[0], Path.Combine("..", "build", "unity-smoke", "windows-directx-editor-playmode.png"), true, false);
        }

        public static void RunWindowsD3D11EditorPlayModeSmoke()
        {
            RunWindowsDirectXEditorPlayModeSmoke();
        }

        public static void RunWindowsVulkanEditorPlayModeSmoke()
        {
            EnsureBuildTargetSupported(BuildTargetGroup.Standalone, BuildTarget.StandaloneWindows64, "Windows");

            PlayerSettings.SetUseDefaultGraphicsAPIs(BuildTarget.StandaloneWindows64, false);
            PlayerSettings.SetGraphicsAPIs(BuildTarget.StandaloneWindows64, new[] { GraphicsDeviceType.Vulkan });

            RunEditorPlayModeSmoke("Windows Vulkan", SmokeScenes[0], Path.Combine("..", "build", "unity-smoke", "windows-vulkan-editor-playmode.png"), true, false);
        }

        public static void BuildWindowsDirectXSmokePlayer()
        {
            EnsureBuildTargetSupported(BuildTargetGroup.Standalone, BuildTarget.StandaloneWindows64, "Windows");

            PlayerSettings.SetUseDefaultGraphicsAPIs(BuildTarget.StandaloneWindows64, false);
            // Existing scene-composition checks use D3D11. The separate lifecycle check
            // forces D3D12; it does not yet advertise D3D12 scene rendering support.
            PlayerSettings.SetGraphicsAPIs(BuildTarget.StandaloneWindows64,
                new[] { GraphicsDeviceType.Direct3D11, GraphicsDeviceType.Direct3D12 });

            string outputPath = GetCommandLineValue(EditorSmokePlayerPathArg);
            if (string.IsNullOrEmpty(outputPath))
            {
                outputPath = Path.Combine("..", "build", "unity-smoke", "windows-directx-smoke-player", "ImmUnitySmoke.exe");
            }
            outputPath = Path.GetFullPath(outputPath);

            string outputDir = Path.GetDirectoryName(outputPath);
            if (!string.IsNullOrEmpty(outputDir))
            {
                Directory.CreateDirectory(outputDir);
            }

            BuildPlayer(BuildTarget.StandaloneWindows64, outputPath, BuildOptions.Development, "Windows DirectX smoke player");
            BuildWindowsUrpPlayer(Path.Combine(outputDir, "urp", "ImmUnityUrpSmoke.exe"));
        }

        public static void BuildWindowsUrpSmokePlayer()
        {
            string outputPath = GetCommandLineValue(EditorSmokePlayerPathArg);
            if (string.IsNullOrEmpty(outputPath))
                throw new InvalidOperationException("Pass -immSmokePlayerPath for the URP player output.");
            BuildWindowsUrpPlayer(Path.GetFullPath(outputPath));
        }

        private static void BuildWindowsUrpPlayer(string outputPath)
        {
            BuildUrpPlayer(BuildTarget.StandaloneWindows64, GraphicsDeviceType.Direct3D12, outputPath);
        }

        internal const string EditorScene = "Assets/Scenes/Editor UI.unity";
        internal static bool BuildingUrpXrSample { get; private set; }
        internal static bool UrpXrSceneProcessed { get; set; }

        internal static void BuildUrpPlayer(BuildTarget target, GraphicsDeviceType api, string outputPath,
            bool useXr = false, bool editorUI = false)
        {
            bool previousDefaultApis = PlayerSettings.GetUseDefaultGraphicsAPIs(target);
            var previousApis = PlayerSettings.GetGraphicsAPIs(target);
            var xrSettings = XRGeneralSettingsPerBuildTarget.XRGeneralSettingsForBuildTarget(BuildPipeline.GetBuildTargetGroup(target));
            bool previousXrStartup = xrSettings != null && xrSettings.InitManagerOnStart;
            var xrManager = xrSettings != null ? xrSettings.AssignedSettings : null;
            var previousLoaders = xrManager != null ? xrManager.activeLoaders.ToList() : null;
            bool previousXrBuild = BuildingUrpXrSample;
            bool previousXrSceneProcessed = UrpXrSceneProcessed;
            string contentAssets = Path.Combine(Application.dataPath, "StreamingAssets", "urp-content");
            bool ownsContentAssets = false;
            try
            {
                if (!editorUI)
                {
                    string contentSource = Path.GetFullPath(Path.Combine(Application.dataPath, "../../../exampleImmFiles/urp-content"));
                    if (!Directory.Exists(contentSource))
                        throw new DirectoryNotFoundException($"URP content fixtures are missing: {contentSource}");
                    if (Directory.Exists(contentAssets) || File.Exists($"{contentAssets}.meta"))
                        throw new InvalidOperationException($"Refusing to replace existing URP build inputs: {contentAssets}");
                    Directory.CreateDirectory(contentAssets);
                    ownsContentAssets = true;
                    foreach (string source in Directory.GetFiles(contentSource, "*.imm"))
                        File.Copy(source, Path.Combine(contentAssets, Path.GetFileName(source)));
                    // CI reserves manifest.json for evidence manifests, including nested player files.
                    File.Copy(Path.Combine(contentSource, "manifest.json"), Path.Combine(contentAssets, "content-fixtures.json"));
                    AssetDatabase.Refresh();
                }
                BuildingUrpXrSample = useXr;
                UrpXrSceneProcessed = false;
                var pipeline = AssetDatabase.LoadAssetAtPath<UnityEngine.Rendering.Universal.UniversalRenderPipelineAsset>(ImmUrpSampleSetup.PipelinePath);
                if (pipeline == null) throw new InvalidOperationException("Configured IMM URP asset is missing.");
                // XR Management adds a native pre-init library even when managed
                // auto-start is disabled. This dedicated flat player needs no loaders.
                if (!useXr && xrManager != null)
                {
                    if (!xrManager.TrySetLoaders(new System.Collections.Generic.List<XRLoader>()))
                        throw new InvalidOperationException("Could not disable XR loaders for the flat URP build.");
                    EditorUtility.SetDirty(xrManager);
                }
                if (xrSettings != null)
                {
                    xrSettings.InitManagerOnStart = false;
                    EditorUtility.SetDirty(xrSettings);
                    AssetDatabase.SaveAssets();
                }
                PlayerSettings.SetUseDefaultGraphicsAPIs(target, false);
                PlayerSettings.SetGraphicsAPIs(target, new[] { api });
                Directory.CreateDirectory(Path.GetDirectoryName(outputPath));
                BuildPlayer(target, outputPath, editorUI ? BuildOptions.None : BuildOptions.Development,
                    editorUI ? $"{target} Editor UI" : $"{target} {api} URP {(useXr ? "OpenXR single-pass" : "mono")} smoke player",
                    extraScriptingDefines: target == BuildTarget.Android && !useXr ? new[] { "IMM_UNITY_ANDROID_URP_CI" } : null,
                    scenes: new[] { editorUI ? EditorScene : ImmUrpSampleSetup.ScenePath }, pipeline: pipeline);
                if (useXr && !UrpXrSceneProcessed)
                    throw new InvalidOperationException("The URP OpenXR build did not process its tracked sample scene.");
            }
            finally
            {
                BuildingUrpXrSample = previousXrBuild;
                UrpXrSceneProcessed = previousXrSceneProcessed;
                PlayerSettings.SetGraphicsAPIs(target, previousApis);
                PlayerSettings.SetUseDefaultGraphicsAPIs(target, previousDefaultApis);
                if (xrManager != null)
                {
                    if (!xrManager.TrySetLoaders(previousLoaders))
                        throw new InvalidOperationException("Could not restore XR loaders after the flat URP build.");
                    EditorUtility.SetDirty(xrManager);
                }
                if (xrSettings != null)
                {
                    xrSettings.InitManagerOnStart = previousXrStartup;
                    EditorUtility.SetDirty(xrSettings);
                    AssetDatabase.SaveAssets();
                }
                if (ownsContentAssets)
                {
                    FileUtil.DeleteFileOrDirectory(contentAssets);
                    FileUtil.DeleteFileOrDirectory($"{contentAssets}.meta");
                    AssetDatabase.Refresh();
                }
            }
        }

        public static void BuildWindowsVulkanSmokePlayer()
        {
            EnsureBuildTargetSupported(BuildTargetGroup.Standalone, BuildTarget.StandaloneWindows64, "Windows");

            PlayerSettings.SetUseDefaultGraphicsAPIs(BuildTarget.StandaloneWindows64, false);
            PlayerSettings.SetGraphicsAPIs(BuildTarget.StandaloneWindows64, new[] { GraphicsDeviceType.Vulkan });

            string outputPath = GetCommandLineValue(EditorSmokePlayerPathArg);
            if (string.IsNullOrEmpty(outputPath))
            {
                outputPath = Path.Combine("..", "build", "unity-smoke", "windows-vulkan-smoke-player", "ImmUnitySmoke.exe");
            }
            outputPath = Path.GetFullPath(outputPath);

            string outputDir = Path.GetDirectoryName(outputPath);
            if (!string.IsNullOrEmpty(outputDir))
            {
                Directory.CreateDirectory(outputDir);
            }

            BuildPlayer(BuildTarget.StandaloneWindows64, outputPath, BuildOptions.Development, "Windows Vulkan smoke player");
            BuildUrpPlayer(BuildTarget.StandaloneWindows64, GraphicsDeviceType.Vulkan,
                Path.Combine(outputDir, "urp", "ImmUnityUrpSmoke.exe"));
        }

        public static void RunWindowsOpenXREditorPlayModeSmoke()
        {
            EnsureBuildTargetSupported(BuildTargetGroup.Standalone, BuildTarget.StandaloneWindows64, "Windows");
            if (!File.Exists(VrSmokeScene))
            {
                throw new FileNotFoundException($"Required VR smoke scene is missing: {VrSmokeScene}", VrSmokeScene);
            }

            PlayerSettings.SetUseDefaultGraphicsAPIs(BuildTarget.StandaloneWindows64, false);
            PlayerSettings.SetGraphicsAPIs(BuildTarget.StandaloneWindows64, new[] { GraphicsDeviceType.Direct3D11 });

            RunEditorPlayModeSmoke("Windows OpenXR VR", VrSmokeScene, Path.Combine("..", "build", "unity-smoke", "windows-openxr-vr-editor-playmode.png"), false, true);
        }

        private static void RunEditorPlayModeSmoke(string label, string scenePath, string defaultCapturePath, bool enableCompositionProbe, bool enableXrProbe)
        {
            string capturePath = GetCommandLineValue(EditorSmokeCapturePathArg);
            if (string.IsNullOrEmpty(capturePath))
            {
                capturePath = Environment.GetEnvironmentVariable(EditorSmokeCapturePathEnv);
            }
            if (string.IsNullOrEmpty(capturePath))
            {
                capturePath = Path.GetFullPath(defaultCapturePath);
            }
            else
            {
                capturePath = Path.GetFullPath(capturePath);
            }

            string captureDir = Path.GetDirectoryName(capturePath);
            if (!string.IsNullOrEmpty(captureDir))
            {
                Directory.CreateDirectory(captureDir);
            }

            if (File.Exists(capturePath))
            {
                File.Delete(capturePath);
            }

            Environment.SetEnvironmentVariable(RuntimeSmokeCapturePathEnv, capturePath);
            if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable(RuntimeSmokeFramesEnv)))
            {
                Environment.SetEnvironmentVariable(RuntimeSmokeFramesEnv, "90");
            }
            Environment.SetEnvironmentVariable(RuntimeSmokeQuitEnv, "0");
            Environment.SetEnvironmentVariable(RuntimeSmokeCompositionProbeEnv, enableCompositionProbe ? "1" : string.Empty);
            Environment.SetEnvironmentVariable(RuntimeSmokeOverlayProbeEnv, string.Empty);
            Environment.SetEnvironmentVariable(RuntimeSmokeXrProbeEnv, enableXrProbe ? "1" : string.Empty);
            Environment.SetEnvironmentVariable(RuntimeSmokeDisabledEnv, "1");

            SessionState.SetBool(EditorSmokePreviousFileLoggingKey, ImmNativeLogging.EnableFileLogging);
            if (Application.platform == RuntimePlatform.OSXEditor)
            {
                ImmNativeLogging.EnableFileLogging = true;
            }
            string nativeLogPath = ImmNativeLogging.ResolveLogPath("imm_player_log.txt");
            if (Application.platform == RuntimePlatform.OSXEditor && string.IsNullOrEmpty(nativeLogPath))
            {
                ImmNativeLogging.EnableFileLogging = SessionState.GetBool(EditorSmokePreviousFileLoggingKey, false);
                SessionState.EraseBool(EditorSmokePreviousFileLoggingKey);
                throw new InvalidOperationException("CI Editor smoke could not prepare its required native audio log.");
            }
            if (!string.IsNullOrEmpty(nativeLogPath) && File.Exists(nativeLogPath))
            {
                File.Delete(nativeLogPath);
            }

            SessionState.SetBool(EditorSmokeActiveKey, true);
            SessionState.SetString(EditorSmokeCapturePathKey, capturePath);
            SessionState.SetString(EditorSmokeNativeLogPathKey, nativeLogPath ?? string.Empty);
            SessionState.SetString(EditorSmokeStartTicksKey, DateTime.UtcNow.Ticks.ToString());

            // Retain the historical Built-in visual baseline as an explicit CI
            // fixture; the downloadable project's saved default is URP.
            if (scenePath != ImmUrpSampleSetup.ScenePath)
            {
                GraphicsSettings.defaultRenderPipeline = null;
                QualitySettings.renderPipeline = null;
            }
            EditorSceneManager.OpenScene(scenePath);
            ConfigureSmokeMsaaIfRequested();
            ConfigureEditorOverlayFixtureIfRequested();

            s_EditorSmokeCapturePath = capturePath;
            s_EditorSmokeStartTimeUtc = DateTime.UtcNow;
            s_EditorSmokeLastPumpTimeUtc = DateTime.MinValue;
            s_EditorSmokeRequestedExit = false;
            s_EditorSmokeReadyPumpCount = 0;

            EditorApplication.update -= UpdateEditorPlayModeSmoke;
            EditorApplication.update += UpdateEditorPlayModeSmoke;
            EditorApplication.playModeStateChanged -= OnEditorPlayModeSmokeStateChanged;
            EditorApplication.playModeStateChanged += OnEditorPlayModeSmokeStateChanged;

            UnityEngine.Debug.Log($"[IMM_EDITOR_SMOKE] entering {label} play mode capture={capturePath}");
            EditorApplication.EnterPlaymode();
        }

        private static string GetCommandLineValue(string key)
        {
            string[] args = Environment.GetCommandLineArgs();
            for (int i = 0; i < args.Length - 1; ++i)
            {
                if (string.Equals(args[i], key, StringComparison.OrdinalIgnoreCase))
                {
                    return args[i + 1];
                }
            }

            return string.Empty;
        }

        [InitializeOnLoadMethod]
        private static void ResumeEditorPlayModeSmokeAfterReload()
        {
            if (!SessionState.GetBool(EditorSmokeActiveKey, false))
                return;

            EnableOwnedEditorSmokeLogging();
            s_EditorSmokeCapturePath = SessionState.GetString(EditorSmokeCapturePathKey, string.Empty);
            string ticksText = SessionState.GetString(EditorSmokeStartTicksKey, string.Empty);
            if (!long.TryParse(ticksText, out long ticks))
            {
                ticks = DateTime.UtcNow.Ticks;
            }

            s_EditorSmokeStartTimeUtc = new DateTime(ticks, DateTimeKind.Utc);
            s_EditorSmokeLastPumpTimeUtc = DateTime.MinValue;
            s_EditorSmokeRequestedExit = false;
            s_EditorSmokeReadyPumpCount = 0;

            EditorApplication.update -= UpdateEditorPlayModeSmoke;
            EditorApplication.update += UpdateEditorPlayModeSmoke;
            EditorApplication.playModeStateChanged -= OnEditorPlayModeSmokeStateChanged;
            EditorApplication.playModeStateChanged += OnEditorPlayModeSmokeStateChanged;
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
        private static void EnableOwnedEditorSmokeLogging()
        {
            // Play-mode domain reload resets static policy. Restore this owned
            // opt-in before scene Awake initializes the native player.
            if (Application.platform == RuntimePlatform.OSXEditor &&
                SessionState.GetBool(EditorSmokeActiveKey, false))
            {
                ImmNativeLogging.EnableFileLogging = true;
            }
        }

        private static void EnsureBuildTargetSupported(BuildTargetGroup group, BuildTarget target, string label)
        {
            if (!BuildPipeline.IsBuildTargetSupported(group, target))
            {
                throw new InvalidOperationException($"{label} build target is not supported by this Unity editor install. Install the matching platform Build Support module and rerun this build method.");
            }
        }

        private static void ConfigureEditorOverlayFixtureIfRequested()
        {
            string enabled = Environment.GetEnvironmentVariable(EditorOverlayFixtureEnv);
            if (string.IsNullOrEmpty(enabled) || enabled == "0")
                return;

            Camera cam = Camera.main;
            if (cam == null)
            {
                cam = UnityEngine.Object.FindObjectOfType<Camera>();
            }
            if (cam == null)
            {
                UnityEngine.Debug.LogError("[IMM_EDITOR_OVERLAY_FIXTURE_20260612] failed: no camera found");
                return;
            }

            string solidClear = Environment.GetEnvironmentVariable(EditorOverlayFixtureSolidClearEnv);
            if (!string.IsNullOrEmpty(solidClear) && solidClear != "0")
            {
                cam.clearFlags = CameraClearFlags.SolidColor;
                cam.backgroundColor = new Color(0.02f, 0.025f, 0.03f, 1.0f);
            }

            GameObject cube = GameObject.CreatePrimitive(PrimitiveType.Cube);
            cube.name = "IMM Editor Overlay Fixture Cube";
            cube.transform.position = cam.ViewportToWorldPoint(new Vector3(0.95f, 0.45f, 4.0f));
            cube.transform.rotation = Quaternion.identity;
            cube.transform.localScale = new Vector3(1.0f, 1.0f, 1.0f);

            Shader shader = Shader.Find("Unlit/Color");
            Material mat = shader != null ? new Material(shader) : new Material(Shader.Find("Standard"));
            mat.color = new Color(1.0f, 0.05f, 0.02f, 1.0f);
            Renderer renderer = cube.GetComponent<Renderer>();
            if (renderer != null)
            {
                renderer.sharedMaterial = mat;
            }

            string secondCamera = Environment.GetEnvironmentVariable(EditorOverlayFixtureSecondCameraEnv);
            if (!string.IsNullOrEmpty(secondCamera) && secondCamera != "0")
            {
                const int overlayLayer = 30;
                cube.layer = overlayLayer;
                cam.cullingMask = 0;

                GameObject overlayCameraObject = new GameObject("IMM Editor Overlay Fixture Camera");
                Camera overlayCamera = overlayCameraObject.AddComponent<Camera>();
                overlayCamera.CopyFrom(cam);
                overlayCamera.transform.SetPositionAndRotation(cam.transform.position, cam.transform.rotation);
                overlayCamera.clearFlags = CameraClearFlags.Nothing;
                overlayCamera.cullingMask = 1 << overlayLayer;
                overlayCamera.depth = cam.depth + 1.0f;
                overlayCamera.name = "IMM Overlay Fixture Camera";
                Environment.SetEnvironmentVariable(RuntimeSmokeOverlayProbeEnv, "1");
                ImmPlayerManager manager = UnityEngine.Object.FindObjectOfType<ImmPlayerManager>();
                if (manager != null)
                {
                    manager.SetRenderCamera(cam);
                }
                UnityEngine.Debug.Log($"[IMM_EDITOR_OVERLAY_FIXTURE_20260612] overlayCamera={overlayCamera.name} depth={overlayCamera.depth} layer={overlayLayer}");
            }

            UnityEngine.Debug.Log($"[IMM_EDITOR_OVERLAY_FIXTURE_20260612] camera={cam.name} cubePos={cube.transform.position} cubeScale={cube.transform.localScale}");
        }

        private static void ConfigureSmokeMsaaIfRequested()
        {
            string noMsaa = Environment.GetEnvironmentVariable("IMM_UNITY_FORCE_NO_MSAA");
            string forceMsaa = Environment.GetEnvironmentVariable("IMM_UNITY_FORCE_MSAA");
            if ((string.IsNullOrEmpty(noMsaa) || noMsaa == "0") && string.IsNullOrEmpty(forceMsaa))
            {
                return;
            }

            int antiAliasing = 0;
            if (!string.IsNullOrEmpty(forceMsaa))
            {
                int.TryParse(forceMsaa, out antiAliasing);
                antiAliasing = Mathf.Max(0, antiAliasing);
            }

            QualitySettings.antiAliasing = antiAliasing;
            Camera[] cameras = UnityEngine.Object.FindObjectsOfType<Camera>();
            foreach (Camera camera in cameras)
            {
                camera.allowMSAA = antiAliasing > 1;
            }

            UnityEngine.Debug.Log($"[IMM_EDITOR_SMOKE_MSAA_20260612] set camera MSAA for diagnostic smoke antiAliasing={antiAliasing}");
        }

        private static void BuildPlayer(
            BuildTarget target,
            string outputPath,
            BuildOptions options,
            string label,
            string[] extraScriptingDefines = null,
            string[] scenes = null,
            UnityEngine.Rendering.RenderPipelineAsset pipeline = null)
        {
            string[] selectedScenes = scenes ?? SmokeScenes;
            foreach (string scene in selectedScenes)
            {
                if (!File.Exists(scene))
                {
                    throw new FileNotFoundException($"Required smoke scene is missing: {scene}", scene);
                }
            }

            var buildOptions = new BuildPlayerOptions
            {
                scenes = selectedScenes,
                locationPathName = outputPath,
                target = target,
                options = options,
                extraScriptingDefines = extraScriptingDefines ?? Array.Empty<string>()
            };

            var previousPipeline = GraphicsSettings.defaultRenderPipeline;
            var previousQualityPipeline = QualitySettings.renderPipeline;
            BuildReport report;
            try
            {
                // Legacy smoke players use Built-in. URP callers supply their pipeline explicitly.
                GraphicsSettings.defaultRenderPipeline = pipeline;
                QualitySettings.renderPipeline = pipeline;
                if (selectedScenes.Contains(EditorScene))
                {
                    // Check the effective setting before Unity starts serializing scenes.
                    var effective = QualitySettings.renderPipeline != null
                        ? QualitySettings.renderPipeline : GraphicsSettings.defaultRenderPipeline;
                    if (effective == null || AssetDatabase.GetAssetPath(effective) != ImmUrpSampleSetup.PipelinePath)
                        throw new InvalidOperationException($"[IMM_WORKSPACE_XR] Expected {ImmUrpSampleSetup.PipelinePath}, got {effective}.");
                    UnityEngine.Debug.Log($"[IMM_WORKSPACE_XR] Editor UI pipeline={effective.name}");
                }
                report = BuildPipeline.BuildPlayer(buildOptions);
            }
            finally
            {
                GraphicsSettings.defaultRenderPipeline = previousPipeline;
                QualitySettings.renderPipeline = previousQualityPipeline;
            }
            if (report.summary.result != BuildResult.Succeeded)
            {
                throw new InvalidOperationException($"{label} build failed: {report.summary.result}");
            }

            UnityEngine.Debug.Log($"[IMM_AUTOBUILD] {label} build succeeded: {outputPath}");
        }

        private static void UpdateEditorPlayModeSmoke()
        {
            if (s_EditorSmokeRequestedExit)
                return;

            string nativeLogPath = SessionState.GetString(EditorSmokeNativeLogPathKey, string.Empty);
            if (string.IsNullOrEmpty(s_EditorSmokeCapturePath) &&
                !string.IsNullOrEmpty(nativeLogPath) &&
                File.Exists(nativeLogPath))
            {
                string nativeLog = File.ReadAllText(nativeLogPath);
                if (nativeLog.Contains("Loaded in SPU!") &&
                    nativeLog.Contains("Decoded Ogg Opus sound to PCM temp WAV for AVFoundation"))
                {
                    s_EditorSmokeRequestedExit = true;
                    UnityEngine.Debug.Log($"[IMM_EDITOR_SMOKE] native load/audio complete: {nativeLogPath}");
                    EditorApplication.ExitPlaymode();
                    return;
                }
            }

            bool requireNativeAudio = Application.platform == RuntimePlatform.OSXEditor;
            if (!string.IsNullOrEmpty(s_EditorSmokeCapturePath) &&
                File.Exists(s_EditorSmokeCapturePath) &&
                (!requireNativeAudio || EditorSmokeNativeLogPassed()))
            {
                s_EditorSmokeRequestedExit = true;
                UnityEngine.Debug.Log($"[IMM_EDITOR_SMOKE] capture complete: {s_EditorSmokeCapturePath}");
                EditorApplication.ExitPlaymode();
                return;
            }

            DateTime nowUtc = DateTime.UtcNow;
            if (!string.IsNullOrEmpty(s_EditorSmokeCapturePath) &&
                !SessionState.GetBool(EditorSmokeCaptureRequestedKey, false) &&
                nowUtc - s_EditorSmokeLastPumpTimeUtc >= EditorSmokePumpInterval)
            {
                s_EditorSmokeLastPumpTimeUtc = nowUtc;
                if (TryPumpEditorPlayCamera())
                {
                    ImmFeatureExamples featureExamples = UnityEngine.Object.FindObjectOfType<ImmFeatureExamples>();
                    if (featureExamples != null && featureExamples.IsDocumentRenderReady)
                    {
                        ++s_EditorSmokeReadyPumpCount;
                        if (s_EditorSmokeReadyPumpCount == 1)
                        {
                            UnityEngine.Debug.Log($"[IMM_EDITOR_RENDER_READY_20260804] document and viewpoint ready at frame {Time.frameCount}");
                        }

                        if (s_EditorSmokeReadyPumpCount >= EditorSmokeReadyPumpCount)
                        {
                            SessionState.SetBool(EditorSmokeCaptureRequestedKey, true);
                            if (!TryCaptureEditorPlayScreenshot(s_EditorSmokeCapturePath))
                            {
                                s_EditorSmokeRequestedExit = true;
                                ClearEditorPlayModeSmokeSession();
                                EditorApplication.Exit(2);
                                return;
                            }
                        }
                    }
                    else
                    {
                        s_EditorSmokeReadyPumpCount = 0;
                    }
                }
            }

            TimeSpan elapsed = nowUtc - s_EditorSmokeStartTimeUtc;
            if (elapsed.TotalSeconds > 90.0)
            {
                s_EditorSmokeRequestedExit = true;
                UnityEngine.Debug.LogError($"[IMM_EDITOR_SMOKE] timed out waiting for capture: {s_EditorSmokeCapturePath}");
                ClearEditorPlayModeSmokeSession();
                EditorApplication.Exit(2);
            }
        }

        private static Camera FindEditorPlayCamera()
        {
            Camera camera = Camera.main;
            return camera != null ? camera : UnityEngine.Object.FindObjectOfType<Camera>();
        }

        private static bool TryPumpEditorPlayCamera()
        {
            Camera camera = FindEditorPlayCamera();
            if (camera == null)
                return false;

            try
            {
                camera.Render();
                return true;
            }
            catch (Exception exception)
            {
                UnityEngine.Debug.LogError($"[IMM_EDITOR_CAMERA_PUMP_20260804] failed: {exception}");
                return false;
            }
        }

        private static bool TryCaptureEditorPlayScreenshot(string capturePath)
        {
            Camera camera = FindEditorPlayCamera();
            if (camera == null)
            {
                UnityEngine.Debug.LogError("[IMM_EDITOR_READY_CAPTURE_20260804] no active camera found");
                return false;
            }

            Texture2D capture = null;
            RenderTexture target = null;
            RenderTexture previousActive = RenderTexture.active;
            RenderTexture previousCameraTarget = camera.targetTexture;
            try
            {
                const int captureWidth = 1280;
                const int captureHeight = 720;
                target = RenderTexture.GetTemporary(
                    captureWidth,
                    captureHeight,
                    24,
                    RenderTextureFormat.ARGB32,
                    RenderTextureReadWrite.Default);
                target.name = "IMM Editor Play Ready Capture";
                camera.targetTexture = target;
                camera.Render();

                RenderTexture.active = target;
                capture = new Texture2D(captureWidth, captureHeight, TextureFormat.RGB24, false);
                capture.ReadPixels(new Rect(0, 0, captureWidth, captureHeight), 0, 0, false);
                capture.Apply(false, false);

                string directory = Path.GetDirectoryName(capturePath);
                if (!string.IsNullOrEmpty(directory))
                {
                    Directory.CreateDirectory(directory);
                }
                File.WriteAllBytes(capturePath, capture.EncodeToPNG());
                UnityEngine.Debug.Log($"[IMM_EDITOR_READY_CAPTURE_20260804] wrote {capture.width}x{capture.height} capture: {capturePath}");
                return true;
            }
            catch (Exception exception)
            {
                UnityEngine.Debug.LogError($"[IMM_EDITOR_READY_CAPTURE_20260804] failed: {exception}");
                return false;
            }
            finally
            {
                camera.targetTexture = previousCameraTarget;
                RenderTexture.active = previousActive;
                if (capture != null)
                {
                    UnityEngine.Object.DestroyImmediate(capture);
                }
                if (target != null)
                {
                    RenderTexture.ReleaseTemporary(target);
                }
            }
        }

        private static void OnEditorPlayModeSmokeStateChanged(PlayModeStateChange state)
        {
            if (state != PlayModeStateChange.EnteredEditMode || !s_EditorSmokeRequestedExit)
                return;

            EditorApplication.update -= UpdateEditorPlayModeSmoke;
            EditorApplication.playModeStateChanged -= OnEditorPlayModeSmokeStateChanged;

            bool requireNativeAudio = Application.platform == RuntimePlatform.OSXEditor;
            if (!string.IsNullOrEmpty(s_EditorSmokeCapturePath) &&
                File.Exists(s_EditorSmokeCapturePath) &&
                (!requireNativeAudio || EditorSmokeNativeLogPassed()))
            {
                ClearEditorPlayModeSmokeSession();
                UnityEngine.Debug.Log($"[IMM_EDITOR_SMOKE] passed: {s_EditorSmokeCapturePath}");
                EditorApplication.Exit(0);
            }
            else if (EditorSmokeNativeLogPassed())
            {
                ClearEditorPlayModeSmokeSession();
                UnityEngine.Debug.Log("[IMM_EDITOR_SMOKE] passed: native Editor play-mode load/audio smoke completed");
                EditorApplication.Exit(0);
            }
            else
            {
                ClearEditorPlayModeSmokeSession();
                UnityEngine.Debug.LogError($"[IMM_EDITOR_SMOKE] failed: capture missing after play mode exit: {s_EditorSmokeCapturePath}");
                EditorApplication.Exit(2);
            }
        }

        private static bool EditorSmokeNativeLogPassed()
        {
            string nativeLogPath = SessionState.GetString(EditorSmokeNativeLogPathKey, string.Empty);
            if (string.IsNullOrEmpty(nativeLogPath) || !File.Exists(nativeLogPath))
                return false;

            string nativeLog = File.ReadAllText(nativeLogPath);
            return nativeLog.Contains("Loaded in SPU!") &&
                   nativeLog.Contains("[IMM_AUDIO_PIPELINE_20260812] requested=AVFoundation active=AVFoundation") &&
                   nativeLog.Contains("Decoded Ogg Opus sound to PCM temp WAV for AVFoundation");
        }

        private static void ClearEditorPlayModeSmokeSession()
        {
            ImmNativeLogging.EnableFileLogging = SessionState.GetBool(EditorSmokePreviousFileLoggingKey, false);
            SessionState.EraseBool(EditorSmokePreviousFileLoggingKey);
            SessionState.EraseBool(EditorSmokeActiveKey);
            SessionState.EraseString(EditorSmokeCapturePathKey);
            SessionState.EraseBool(EditorSmokeCaptureRequestedKey);
            SessionState.EraseString(EditorSmokeNativeLogPathKey);
            SessionState.EraseString(EditorSmokeStartTicksKey);
        }
    }
}
