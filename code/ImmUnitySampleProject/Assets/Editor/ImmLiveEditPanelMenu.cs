using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using System.IO;

namespace ImmPlayer.Editor
{
    internal static class ImmLiveEditPanelMenu
    {
        [MenuItem("IMM/Live Edit Lab/Open sample and play")]
        private static void Open() => OpenSample(false);

#if UNITY_EDITOR_WIN
        private const string RuntimeKey = "IMM.LiveEdit.Runtime";
        private const string OverrideKey = "IMM.LiveEdit.Override";

        [MenuItem("IMM/Live Edit Lab/Open VR sample with Meta XR Simulator")]
        private static void OpenSimulator() => OpenSample(true);

        [InitializeOnLoadMethod]
        private static void WatchPlayMode()
        {
            EditorApplication.playModeStateChanged += state =>
            {
                if (state != PlayModeStateChange.EnteredEditMode || !SessionState.GetBool(OverrideKey, false)) return;
                string previous = SessionState.GetString(RuntimeKey, "");
                System.Environment.SetEnvironmentVariable("XR_RUNTIME_JSON", previous.Length == 0 ? null : previous);
                SessionState.EraseBool(OverrideKey);
                SessionState.EraseString(RuntimeKey);
            };
        }
#endif

        private static void OpenSample(bool simulator)
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode) return;
            if (!EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo()) return;
#if UNITY_EDITOR_WIN
            if (simulator)
            {
                const string preference = "IMM.MetaSimulatorManifest";
                string manifest = EditorPrefs.GetString(preference, "");
                if (!File.Exists(manifest))
                {
                    manifest = EditorUtility.OpenFilePanel("Select meta_openxr_simulator.json",
                        Path.Combine(System.Environment.GetFolderPath(System.Environment.SpecialFolder.ProgramFiles),
                            "MetaXRSimulator"), "json");
                    if (string.IsNullOrEmpty(manifest)) return;
                    EditorPrefs.SetString(preference, manifest);
                }
                string file = EditorUtility.OpenFilePanel("Open animation", "", "imm");
                if (string.IsNullOrEmpty(file)) return;
                EditorSceneManager.OpenScene("Assets/Scenes/SampleSceneVR.unity");
                SessionState.SetString("IMM.LiveEditFile", file);
                SessionState.SetBool("IMM.LiveEditAutoLoad", true);
                SessionState.SetString(RuntimeKey, System.Environment.GetEnvironmentVariable("XR_RUNTIME_JSON") ?? "");
                SessionState.SetBool(OverrideKey, true);
                System.Environment.SetEnvironmentVariable("XR_RUNTIME_JSON", manifest);
            }
            else
#endif
                EditorSceneManager.OpenScene("Assets/Scenes/SampleScene.unity");
            SessionState.SetBool("IMM.LiveEditPanel", true);
            EditorApplication.isPlaying = true;
            EditorApplication.ExecuteMenuItem("Window/General/Game");
            foreach (var window in Resources.FindObjectsOfTypeAll<EditorWindow>())
                if (window.GetType().Name == "GameView") { window.maximized = true; window.Focus(); break; }
        }

        [MenuItem("IMM/Live Edit Lab/Restart Editor with Direct3D12 (Windows)")]
        private static void RestartD3D12()
        {
            if (!EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo()) return;
            EditorApplication.OpenProject(Directory.GetParent(Application.dataPath).FullName, "-force-d3d12");
        }

        [MenuItem("IMM/Live Edit Lab/Restart Editor with Direct3D12 (Windows)", true)]
        private static bool CanRestart() => Application.platform == RuntimePlatform.WindowsEditor && !EditorApplication.isPlayingOrWillChangePlaymode;

        [MenuItem("IMM/Live Edit Lab/Disable automatic panel")]
        private static void Disable() => SessionState.SetBool("IMM.LiveEditPanel", false);
    }
}
