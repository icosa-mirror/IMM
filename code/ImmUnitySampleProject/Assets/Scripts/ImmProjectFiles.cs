using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using ImmStrokeReader;
using SharpQuill;

namespace ImmPlayer
{
    // Quill.json and Quill.qbin are the portable project. For features the
    // Quill writer cannot encode, retain the exact native revision alongside
    // them. Never use it after a change to either authoritative Quill file.
    internal static class ImmProjectFiles
    {
        private const string Manifest = "Quill.json", Data = "Quill.qbin", State = "State.json";
        private const string Extra = "ImmEditor.snapshot", Index = "ImmEditor.snapshot.v1";
        private static readonly string[] Files = { Data, State, Extra, Index, Manifest };

        private static string Digest(string path)
        {
            using var stream = File.OpenRead(path);
            using var sha = SHA256.Create();
            return Convert.ToBase64String(sha.ComputeHash(stream));
        }

        private static string Stamp(string folder) =>
            $"{Digest(Path.Combine(folder, Manifest))} {Digest(Path.Combine(folder, Data))} {Digest(Path.Combine(folder, Extra))}";

        public static bool Restore(string folder, string destination, out bool stale)
        {
            string index = Path.Combine(folder, Index);
            string extra = Path.Combine(folder, Extra);
            stale = File.Exists(index) || File.Exists(extra);
            if (!File.Exists(index) || !File.Exists(extra) || new FileInfo(index).Length > 256 ||
                File.ReadAllText(index) != Stamp(folder)) return false;
            File.Copy(extra, destination);
            stale = false;
            return true;
        }

        public static void Save(string folder, bool replace, Action<string> capture, string sourceFolder)
        {
            folder = Path.GetFullPath(folder);
            string parent = Path.GetDirectoryName(folder);
            if (string.IsNullOrEmpty(parent) || File.Exists(folder) || (!replace && Directory.Exists(folder)))
                throw new IOException("Choose a new project name.");
            if (replace && !File.Exists(Path.Combine(folder, Manifest)))
                throw new IOException("Project moved. Use Save as.");
            string stage = Path.Combine(parent, $".imm-save-{Guid.NewGuid():N}");
            Directory.CreateDirectory(stage);
            try
            {
                string native = Path.Combine(stage, Extra);
                capture(native);
                var result = SharpQuillCompat.ReadEditorHierarchy(native);
                bool supplement = false;
                foreach (var issue in result.Issues)
                {
                    switch (issue.Code)
                    {
                        case SharpQuillConversionIssueCode.RootMetadataNotPreserved:
                        case SharpQuillConversionIssueCode.StrokeMetadataNotPreserved:
                        case SharpQuillConversionIssueCode.ViewpointMetadataNotPreserved:
                            break;
                        case SharpQuillConversionIssueCode.AnimationNotPreserved:
                        case SharpQuillConversionIssueCode.SoundMetadataNotPreserved:
                        case SharpQuillConversionIssueCode.ModelGeometryNotPreserved:
                        case SharpQuillConversionIssueCode.CameraTrackNotPreserved:
                            supplement = true;
                            break;
                        default:
                            throw new InvalidDataException(issue.Message);
                    }
                }
                if (!result.Succeeded) throw new InvalidDataException("Unable to read the edited hierarchy.");
                var project = result.Sequence;
                if (sourceFolder != null)
                {
                    var original = QuillSequenceReader.ReadMetadata(sourceFolder);
                    if (replace && original.Gallery?.Pictures.Count > 0)
                        throw new NotSupportedException("This project has gallery pictures. Use Save as to preserve the original.");
                    project.Metadata = original.Metadata;
                    project.ExportStart = original.ExportStart;
                    project.ExportEnd = original.ExportEnd;
                    project.CameraResolution = original.CameraResolution;
                }
                QuillSequenceWriter.Write(project, stage);
                if (sourceFolder != null && File.Exists(Path.Combine(sourceFolder, State)))
                    File.Copy(Path.Combine(sourceFolder, State), Path.Combine(stage, State), true);
                if (supplement) File.WriteAllText(Path.Combine(stage, Index), Stamp(stage));
                else File.Delete(native);

                if (replace) ReplaceFiles(stage, folder);
                else Directory.Move(stage, folder);
            }
            finally
            {
                if (Directory.Exists(stage)) Directory.Delete(stage, true);
            }
        }

        // Stage all files before replacing any. Keep unrelated project files
        // and restore every changed file on a failed install, manifest last.
        private static void ReplaceFiles(string stage, string folder)
        {
            string backup = Path.Combine(Path.GetDirectoryName(folder), $".imm-backup-{Guid.NewGuid():N}");
            Directory.CreateDirectory(backup);
            var installed = new List<string>();
            try
            {
                foreach (string name in Files)
                {
                    string target = Path.Combine(folder, name);
                    string next = Path.Combine(stage, name);
                    if (File.Exists(target)) File.Move(target, Path.Combine(backup, name));
                    if (!File.Exists(next)) continue;
                    File.Move(next, target);
                    installed.Add(target);
                }
            }
            catch
            {
                foreach (string path in installed) File.Delete(path);
                foreach (string name in Files)
                {
                    string old = Path.Combine(backup, name);
                    if (File.Exists(old)) File.Move(old, Path.Combine(folder, name));
                }
                Directory.Delete(backup);
                throw;
            }
            Directory.Delete(backup, true);
        }
    }
}
