using System;
using System.IO;
using UnityEditor;
using UnityEditor.Build;
using UnityEngine;

namespace ImmPlayer.Editor
{
    // The executable lives outside Assets so it cannot leak into Android or sample players.
    internal sealed class ImmWindowsEncoderBuild : BuildPlayerProcessor
    {
        public override void PrepareForBuild(BuildPlayerContext context)
        {
            var options = context.BuildPlayerOptions;
            if (options.target != BuildTarget.StandaloneWindows64 || options.scenes == null ||
                !Array.Exists(options.scenes, scene => string.Equals(scene.Replace('\\', '/'),
                    BuildAutomation.EditorScene, StringComparison.OrdinalIgnoreCase))) return;

            string root = Path.GetFullPath(Path.Combine(Application.dataPath, "..", "Support", "ThirdParty", "ffmpeg"));
            foreach (string path in new[] { "bin/ffmpeg.exe", "licenses", "README.md", "BuildFfmpeg.ps1", "BuildFfmpeg.sh" })
            {
                string source = Path.Combine(root, path);
                if (!File.Exists(source) && !Directory.Exists(source))
                    throw new BuildFailedException($"Missing Windows camera encoder dependency at {source}");
                context.AddAdditionalPathToStreamingAssets(source, $"ffmpeg/{path}");
            }
        }
    }
}
