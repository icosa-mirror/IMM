using System;
using System.IO;
using System.Linq;
using ImmPlayer;
using ImmPlayer.Authoring;

internal static class EditorProjectChecks
{
    // Use the matching native WARP authoring fixtures. Convert the standard
    // project independently of the editor supplement in every case.
    public static void Run(string fixtures)
    {
        string output = Path.Combine(fixtures, $"projects-{Guid.NewGuid():N}");
        foreach (string name in new[] { "paint", "published-0", "published-1", "published-2", "published-3" })
        {
            string input = Path.Combine(fixtures, $"{name}.imm");
            string folder = Path.Combine(output, name);
            void Capture(string destination) => File.Copy(input, destination);
            ImmProjectFiles.Save(folder, false, Capture, null);
            ImmProjectFiles.Save(folder, true, Capture, folder);
            var roundTrip = QuillToImmConverter.ConvertProject(folder, $"{folder}.imm");
            if (!roundTrip.Succeeded)
                throw new InvalidDataException(string.Join(", ", roundTrip.Issues.Select(issue => issue.Message)));
            string copy = $"{folder}.restore";
            bool restored = ImmProjectFiles.Restore(folder, copy, out bool stale);
            if (stale || (name == "paint" && restored) || (name.StartsWith("published-") && name != "published-0" && !restored))
                throw new InvalidDataException($"Unexpected companion for {name}.");
            if (!restored) continue;
            if (!File.ReadAllBytes(copy).SequenceEqual(File.ReadAllBytes(input)))
                throw new InvalidDataException($"Wrong revision for {name}.");
            File.AppendAllText(Path.Combine(folder, "Quill.json"), " ");
            if (ImmProjectFiles.Restore(folder, $"{folder}.stale", out stale) || !stale)
                throw new InvalidDataException("An external project edit must invalidate the companion.");
        }
        Console.WriteLine("[IMM_EDITOR_PROJECT] Quill project and IMM extension checks passed.");
    }
}
