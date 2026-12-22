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
        private const string CameraEdits = Authoring.QuillPaintProject.CameraEditsFile;
        private const string AnimationEdits = Authoring.QuillPaintProject.AnimationEditsFile;
        private static readonly string[] Files = { Data, State, Extra, Index, CameraEdits, AnimationEdits, Manifest };

        private static string Digest(string path)
        {
            using var stream = File.OpenRead(path);
            using var sha = SHA256.Create();
            return Convert.ToBase64String(sha.ComputeHash(stream));
        }

        // State.json belongs to the local session. Copy its current contents on
        // save, but only a change to the authored files invalidates the edit.
        internal static string ProjectStamp(string folder)
        {
            string cameras = Path.Combine(folder, CameraEdits);
            string edits = File.Exists(cameras) ? Digest(cameras) : "";
            string animation = Path.Combine(folder, AnimationEdits);
            string keys = File.Exists(animation) ? Digest(animation) : "";
            return $"{Digest(Path.Combine(folder, Manifest))} {Digest(Path.Combine(folder, Data))} {edits} {keys}";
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
            StageProject(folder, replace, sourceFolder, stage =>
            {
                if (replace && (File.Exists(Path.Combine(folder, CameraEdits)) ||
                                File.Exists(Path.Combine(folder, AnimationEdits))))
                    throw new IOException("This project has supplemental edits. Use Save as.");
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
                    if (original.Gallery?.Pictures.Count > 0)
                    {
                        using var stream = File.OpenRead(Path.Combine(sourceFolder, Data));
                        using var reader = new QBinReader(stream);
                        QuillSequenceReader.ReadGalleryData(original.Gallery, reader);
                        project.Gallery = original.Gallery;
                    }
                    project.Metadata = original.Metadata;
                    project.ExportStart = original.ExportStart;
                    project.ExportEnd = original.ExportEnd;
                    project.CameraResolution = original.CameraResolution;
                }
                QuillSequenceWriter.Write(project, stage);
                if (supplement) File.WriteAllText(Path.Combine(stage, Index), Stamp(stage));
                else File.Delete(native);
            });
        }

        internal static void SaveStandardCopy(string folder, string sourceFolder, Action<string> writeProject,
            Func<string> selectedCamera = null)
            => StageProject(folder, false, sourceFolder, writeProject, selectedCamera);

        internal static string SaveStandard(string folder, bool replace, string sourceFolder,
            Action<string> writeProject, string expectedStamp = null, Func<string> selectedCamera = null)
        {
            string nextStamp = null;
            StageProject(folder, replace, sourceFolder, stage =>
            {
                writeProject(stage);
                nextStamp = ProjectStamp(stage);
                if (!replace) return;
                if (File.Exists(Path.Combine(folder, Extra)) || File.Exists(Path.Combine(folder, Index)))
                    throw new IOException("This project contains editor extras. Use Save as.");
                if (expectedStamp == null || ProjectStamp(folder) != expectedStamp)
                    throw new IOException("Project changed on disk. Use Save as.");
            }, selectedCamera);
            return nextStamp;
        }

        private static void StageProject(string folder, bool replace, string sourceFolder, Action<string> writeProject,
            Func<string> selectedCamera = null)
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
                writeProject(stage);
                if (!File.Exists(Path.Combine(stage, Manifest)) || !File.Exists(Path.Combine(stage, Data)))
                    throw new InvalidDataException("The project writer did not produce both Quill files.");
                if (sourceFolder != null && File.Exists(Path.Combine(sourceFolder, State)))
                    File.Copy(Path.Combine(sourceFolder, State), Path.Combine(stage, State), true);
                string camera = selectedCamera?.Invoke();
                if (camera != null)
                {
                    string statePath = Path.Combine(stage, State);
                    var state = Newtonsoft.Json.Linq.JObject.Parse(File.ReadAllText(statePath));
                    var quill = state["Quill"] as Newtonsoft.Json.Linq.JObject;
                    if (quill == null) state["Quill"] = quill = new Newtonsoft.Json.Linq.JObject();
                    if ((string)quill["CameraLayer"] != camera)
                    {
                        quill["CameraLayer"] = camera;
                        File.WriteAllText(statePath, state.ToString());
                    }
                }
                if (replace) ReplaceFiles(stage, folder);
                else InstallNewFolder(stage, folder);
            }
            finally
            {
                if (Directory.Exists(stage)) Directory.Delete(stage, true);
            }
        }

        private static void InstallNewFolder(string stage, string folder)
        {
            // Windows can briefly deny a directory rename immediately after
            // the staged files are closed. Retry only the atomic rename, and
            // never replace a destination created by another writer.
            for (int retry = 0; ; ++retry)
            {
                try
                {
                    Directory.Move(stage, folder);
                    return;
                }
                catch (IOException ex) when (Path.DirectorySeparatorChar == '\\' && retry < 3 &&
                    ((ex.HResult & 0xffff) == 5 || (ex.HResult & 0xffff) == 32) &&
                    !Directory.Exists(folder) && !File.Exists(folder))
                {
                    System.Threading.Thread.Sleep(20 << retry);
                }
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
