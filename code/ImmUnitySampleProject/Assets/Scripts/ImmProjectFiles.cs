using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;

namespace ImmPlayer
{
    // Install the standard Quill files and optional editor settings together.
    internal static class ImmProjectFiles
    {
        private const string Manifest = "Quill.json", Data = "Quill.qbin", State = "State.json";
        private const string CameraEdits = Authoring.QuillPaintProject.CameraEditsFile;
        private const string LayerEdits = Authoring.QuillPaintProject.LayerEditsFile;
        private static readonly string[] Files = { Data, State, CameraEdits, LayerEdits, Manifest };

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
            string layers = Path.Combine(folder, LayerEdits);
            string settings = File.Exists(layers) ? Digest(layers) : "";
            return $"{Digest(Path.Combine(folder, Manifest))} {Digest(Path.Combine(folder, Data))} {edits} {settings}";
        }

        internal static void SaveStandardCopy(string folder, string sourceFolder, Action<string> writeProject,
            Func<string> selectedCamera = null, Action<Newtonsoft.Json.Linq.JObject> updateWorkspace = null)
            => StageProject(folder, false, sourceFolder, writeProject, selectedCamera, updateWorkspace);

        internal static string SaveStandard(string folder, bool replace, string sourceFolder,
            Action<string> writeProject, string expectedStamp = null, Func<string> selectedCamera = null,
            Action<Newtonsoft.Json.Linq.JObject> updateWorkspace = null)
        {
            string nextStamp = null;
            StageProject(folder, replace, sourceFolder, stage =>
            {
                writeProject(stage);
                nextStamp = ProjectStamp(stage);
                if (!replace) return;
                if (expectedStamp == null || ProjectStamp(folder) != expectedStamp)
                    throw new IOException("Project changed on disk. Use Save as.");
            }, selectedCamera, updateWorkspace);
            return nextStamp;
        }

        private static void StageProject(string folder, bool replace, string sourceFolder, Action<string> writeProject,
            Func<string> selectedCamera, Action<Newtonsoft.Json.Linq.JObject> updateWorkspace)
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
                if (camera != null || updateWorkspace != null)
                {
                    string statePath = Path.Combine(stage, State);
                    var state = Newtonsoft.Json.JsonConvert.DeserializeObject<Newtonsoft.Json.Linq.JObject>(
                        File.ReadAllText(statePath), new Newtonsoft.Json.JsonSerializerSettings
                        { DateParseHandling = Newtonsoft.Json.DateParseHandling.None }) ?? new Newtonsoft.Json.Linq.JObject();
                    var before = state.DeepClone();
                    var quill = state["Quill"] as Newtonsoft.Json.Linq.JObject;
                    if (quill == null) state["Quill"] = quill = new Newtonsoft.Json.Linq.JObject();
                    if (camera != null) quill["CameraLayer"] = camera;
                    updateWorkspace?.Invoke(quill);
                    if (!Newtonsoft.Json.Linq.JToken.DeepEquals(state, before))
                        File.WriteAllText(statePath, state.ToString());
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
