using System;
using ImmPlayer.Authoring;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.UIElements;

namespace ImmPlayer
{
    public sealed partial class ImmLiveEditPanel
    {
        private string lastFolder, lastSaveFolder;

        private static bool HasAllFilesAccess()
        {
            using var version = new AndroidJavaClass("android.os.Build$VERSION");
            if (version.GetStatic<int>("SDK_INT") < 30) return true;
            using var environment = new AndroidJavaClass("android.os.Environment");
            return environment.CallStatic<bool>("isExternalStorageManager");
        }

        private static bool RequestAllFilesAccess()
        {
            try
            {
                using var player = new AndroidJavaClass("com.unity3d.player.UnityPlayer");
                using var activity = player.GetStatic<AndroidJavaObject>("currentActivity");
                using var uri = new AndroidJavaClass("android.net.Uri");
                string packageName = activity.Call<string>("getPackageName");
                using var package = uri.CallStatic<AndroidJavaObject>("parse", $"package:{packageName}");
                using var intent = new AndroidJavaObject("android.content.Intent",
                    "android.settings.MANAGE_APP_ALL_FILES_ACCESS_PERMISSION", package);
                using var category = intent.Call<AndroidJavaObject>("addCategory", "android.intent.category.DEFAULT");
                try
                {
                    activity.Call("startActivity", intent);
                }
                catch (AndroidJavaException)
                {
                    using var settings = new AndroidJavaObject("android.content.Intent",
                        "android.settings.MANAGE_ALL_FILES_ACCESS_PERMISSION");
                    activity.Call("startActivity", settings);
                }
                return true;
            }
            catch (AndroidJavaException error)
            {
                Debug.LogWarning($"[IMM_EDITOR_STORAGE] {error.Message}");
                return false;
            }
        }

        private sealed partial class TimelinePanel
        {
            private readonly struct FileEntry
            {
                internal readonly string Name, Path;
                internal readonly bool IsFolder;

                internal FileEntry(string path, string name, bool folder = true)
                {
                    Path = path;
                    Name = name;
                    IsFolder = folder;
                }
            }

            private ListView fileList;
            private Label location, message;
            private Button up, open;
            private string folder, selectedFile;
            private int folderRequest;
            private int? importParent;
            private bool importingPicture;
            private string ImportLabel => importingPicture ? "Import picture" : "Import WAV";

            private bool savingCopy, allowPartial;
            private VisualElement rates;
            private static readonly int[] BlankRates = { 8, 12, 15, 18, 24, 25, 30, 60 };
            private int blankRate = 24;

            private readonly VisualElement documentActions;

            private void ConfirmQuit()
            {
                if (!BeginPage(SettingsSize)) return;
                bool edited = owner.revisions.Presented != owner.savedRevision;
                var prompt = new Label(edited ? "Quit with unsaved edits?" : "Quit the editor?");
                prompt.AddToClassList("title");
                page.Add(prompt);
                var actions = Element(page, "bar");
                Control(actions, "Cancel", ClosePage);
                if (edited && owner.canSavePaint)
                    Control(actions, "Save copy", () => { ClosePage(); OpenFiles(true); });
                Control(actions, edited ? "Discard edits and quit" : "Quit", () =>
                {
                    if (owner.loading || owner.awaitingCommit || owner.pending != 0) return;
                    if (!edited && owner.revisions.Presented != owner.savedRevision)
                    {
                        ClosePage();
                        ConfirmQuit();
                        return;
                    }
#if UNITY_EDITOR
                    UnityEditor.EditorApplication.isPlaying = false;
#else
                    Application.Quit();
#endif
                });
            }

            internal void OpenFiles(bool save, int? importInto = null, bool picture = false, bool fromDocument = false)
            {
                if (!BeginPage(FilesSize, fromDocument)) return;
                page.AddToClassList("file-browser");
                savingCopy = save;
                importParent = importInto;
                importingPicture = picture;
                var top = Element(page, "bar");
                Control(top, "Locations", () => Browse(null));
                up = Control(top, "Up", () => Browse(Directory.GetParent(folder)?.FullName));
                location = new Label { enableRichText = false };
                location.AddToClassList("title");
                location.AddToClassList("file-path");
                top.Add(location);
                Control(top, "Cancel", ClosePage);
                if (Application.platform == RuntimePlatform.Android && !HasAllFilesAccess())
                    ShowStorageRequest();

                fileList = new ListView(null, 44, MakeFileRow, BindFileRow) { selectionType = SelectionType.None };
                fileList.style.flexGrow = 1;
                page.Add(fileList);
                var scroll = fileList.Q<ScrollView>();
                if (pointer != null) pointer.ScrollTarget = scroll;
                if (!save && !importParent.HasValue)
                {
                    rates = Element(page, "bar");
                    rates.Add(new Label("Frame rate    "));
                    foreach (int fps in BlankRates)
                    {
                        var button = Control(rates, $"{fps} fps", () => SelectBlank(fps));
                        button.style.flexGrow = 1;
                    }
                    rates.style.display = DisplayStyle.None;
                }
                var footer = Element(page, "bar");
                message = new Label { enableRichText = false };
                message.AddToClassList("file-path");
                if (!save && !importParent.HasValue) Control(footer, "New blank", () => SelectBlank(blankRate));
                footer.Add(message);
                if (save)
                {
                    renameCopy = Control(footer, "Name…", ToggleKeyboard);
                    open = Control(footer, "Save copy", SaveSelectedCopy);
                    PrepareSaveName();
                }
                else if (importParent.HasValue) open = Control(footer, ImportLabel, ImportAsset);
                else open = Control(footer, "Open", OpenSelectedFile);
                open.AddToClassList("primary");
                Browse(save ? SaveFolder() : owner.lastFolder);
            }

            private void ShowStorageRequest()
            {
                var row = Element(page, "bar");
                var prompt = new Label("Shared folders need access. Android may restart IMM. Save first.");
                prompt.AddToClassList("file-path");
                row.Add(prompt);
                var grant = Control(row, "Allow all files", () =>
                {
                    if (HasAllFilesAccess()) return;
                    prompt.text = RequestAllFilesAccess()
                        ? "Enable all-files access for IMM Editor in Android settings."
                        : "Open Android settings to allow all files for IMM Editor.";
                });
                grant.AddToClassList("primary");
                // Quest can display Settings as an overlay without a Unity focus change.
                // The schedule stops automatically when the row leaves the panel.
                row.schedule.Execute(() =>
                {
                    if (!HasAllFilesAccess()) return;
                    row.RemoveFromHierarchy();
                    if (fileList != null && !owner.loading) Browse(folder);
                }).Every(1000);
            }

            private VisualElement MakeFileRow()
            {
                var row = new VisualElement();
                row.AddToClassList("layer");
                var button = Control(row, "", () => Choose((FileEntry)row.userData));
                button.enableRichText = false;
                button.AddToClassList("name");
                button.style.flexGrow = 1;
                return row;
            }

            private void BindFileRow(VisualElement row, int index)
            {
                var entry = (FileEntry)fileList.itemsSource[index];
                row.userData = entry;
                row.EnableInClassList("chosen", entry.Path == selectedFile);
                string type = entry.IsFolder ? "Folder" : importingPicture ? "Picture" : importParent.HasValue ? "WAV" : IsQuill(entry.Path) ? "Quill" : "IMM";
                var button = (Button)row[0];
                button.text = $"{type}     {entry.Name}";
                button.tooltip = entry.Name;
            }

            private void Choose(FileEntry entry)
            {
                if (entry.IsFolder) { Browse(entry.Path); return; }
                if (savingCopy)
                {
                    inputText = Path.GetFileNameWithoutExtension(entry.Name);
                    ShowSaveName();
                    return;
                }
                if (importParent.HasValue)
                {
                    selectedFile = entry.Path;
                    message.text = entry.Name;
                    open.SetEnabled(true);
                    fileList.RefreshItems();
                    return;
                }
                SelectSource(entry.Path, entry.Name);
            }

            private void SelectBlank(int rate)
            {
                blankRate = rate;
                for (int i = 0; i < BlankRates.Length; i++)
                    rates[i + 1].EnableInClassList("primary", BlankRates[i] == rate);
                SelectSource(null, $"Blank drawing at {rate} fps");
            }

            private void SelectSource(string path, string label)
            {
                if (owner.loading) return;
                allowPartial = false;
                rates.style.display = path == null ? DisplayStyle.Flex : DisplayStyle.None;
                selectedFile = path;
                bool edited = owner.revisions.Presented != owner.savedRevision;
                message.text = edited ? "You have unsaved edits." : label;
                string action = path == null ? "Create blank" : "Open";
                open.text = edited ? $"Discard edits and {action.ToLowerInvariant()}" : action;
                open.SetEnabled(true);
                fileList.RefreshItems();
            }

            private static byte[] ReadPicture(string path)
            {
                using var stream = File.OpenRead(path);
                if (stream.Length < 8 || stream.Length > 32 * 1024 * 1024)
                    throw new InvalidDataException("Choose a PNG or JPEG up to 32 MiB.");
                using var reader = new BinaryReader(stream);
                return reader.ReadBytes((int)stream.Length);
            }

            private async void ImportAsset()
            {
                if (!Ready || selectedFile == null || !importParent.HasValue) return;
                int parentId = importParent.Value;
                int doc = owner.Doc;
                string path = selectedFile;
                int request = ++folderRequest;
                open.SetEnabled(false);
                fileList.SetEnabled(false);
                bool picture = importingPicture;
                message.text = picture ? "Reading picture..." : "Reading WAV...";
                try
                {
                    byte[] image = picture ? await Task.Run(() => ReadPicture(path)) : null;
                    var audio = picture ? null : await Task.Run(() => ImmAuthoringAudio.ReadPcm16Wav(path));
                    if (request != folderRequest) return;
                    if (!Ready || owner.Doc != doc || !owner.treeNodes.TryGetValue(parentId, out var parent) || Locked(parent))
                    {
                        message.text = "Choose an editable group for the import.";
                        return;
                    }
                    string stem = Path.GetFileNameWithoutExtension(path).Trim();
                    string name = NextLayerName(parent, stem.Length == 0 ? (picture ? "Picture" : "Sound") : stem);
                    int index = owner.InsertionIndex(parentId);
                    owner.QueueLayerCreation(picture ? "Import picture" : "Import sound", (out int id) =>
                        picture ? ImmLiveDrawingEdits.CreatePictureLayer(doc, parentId, name, image, out id, index)
                            : ImmLiveDrawingEdits.CreateSoundLayer(doc, parentId, name, audio, out id));
                    if (owner.awaitingCommit || owner.pending != 0) ClosePage();
                    else message.text = owner.status;
                }
                catch (Exception error)
                {
                    if (request == folderRequest) message.text = error.Message;
                }
                finally
                {
                    if (request == folderRequest)
                    {
                        fileList.SetEnabled(true);
                        open.SetEnabled(true);
                    }
                }
            }

            private void OpenSelectedFile()
            {
                if (owner.loading || owner.awaitingCommit || owner.pending != 0) return;
                if (selectedFile == null)
                {
                    ClosePage();
                    owner.Run(() => owner.NewDocument(blankRate));
                    return;
                }
                if (!File.Exists(selectedFile)) { message.text = "File no longer available."; return; }
                if (IsQuill(selectedFile))
                {
                    open.SetEnabled(false);
                    fileList.SetEnabled(false);
                    message.text = $"Importing {DocumentStem(selectedFile)}…";
                    owner.ImportProject(selectedFile, this, allowPartial);
                    return;
                }
                owner.file = selectedFile;
                ClosePage();
                owner.BeginLoad();
            }

            internal void ImportError(string reason, bool retry)
            {
                fileList.SetEnabled(true);
                message.text = reason;
                allowPartial = retry;
                open.text = retry ? "Open supported content" : "Retry";
                open.SetEnabled(true);
            }

            internal void CloseImport() => ClosePage();

            private async void Browse(string path)
            {
                owner.CancelImport();
                fileList.SetEnabled(true);
                allowPartial = false;
                if (keyboard != null) ToggleKeyboard();
                if (savingCopy) renameCopy.SetEnabled(false);
                int request = ++folderRequest;
                folder = path;
                selectedFile = null;
                if (rates != null) rates.style.display = DisplayStyle.None;
                location.text = path ?? (savingCopy ? "Save IMM copy" : importParent.HasValue ? ImportLabel : "Open IMM or Quill");
                up.SetEnabled(path != null);
                open.SetEnabled(false);
                open.text = savingCopy ? "Save copy" : importParent.HasValue ? ImportLabel : "Open";
                fileList.itemsSource = Array.Empty<FileEntry>();
                message.text = "Reading folder…";
                try
                {
                    // Slow drives must not block the headset. Only the most recent folder may update this view.
                    string current = owner.loadedPath;
                    string local = Application.persistentDataPath;
                    bool android = Application.platform == RuntimePlatform.Android;
                    bool picture = importingPicture;
                    bool audio = importParent.HasValue && !picture;
                    bool importing = !savingCopy && !importParent.HasValue;
                    var entries = await Task.Run(() => Entries(path, current, local, android, importing, audio, picture));
                    if (request != folderRequest) return;
                    if (importing) owner.lastFolder = path;
                    fileList.itemsSource = entries;
                    fileList.Q<ScrollView>().scrollOffset = Vector2.zero;
                    if (savingCopy) ShowSaveName();
                    else if (!open.enabledSelf) message.text = entries.Count != 0
                        ? picture ? "Choose a PNG or JPEG (up to 4096 px per side, 32 MiB)."
                        : audio ? "Choose a mono or stereo 16-bit PCM WAV." : "Choose an IMM file or Quill project."
                        : android && !HasAllFilesAccess() ? "Shared files may be hidden. Select Allow all files."
                        : picture ? "No PNG or JPEG files here." : audio ? "No WAV files here." : "No projects or files here.";
                }
                catch (Exception error)
                {
                    if (request == folderRequest && !open.enabledSelf) message.text = error.Message;
                }
            }

            private static List<FileEntry> Entries(string path, string current, string local, bool android, bool importing, bool audio, bool picture)
            {
                var entries = new List<FileEntry>();
                if (path == null)
                {
                    void Add(string directory, string label)
                    {
                        if (!string.IsNullOrEmpty(directory) && Directory.Exists(directory))
                            entries.Add(new FileEntry(directory, label));
                    }
                    if (android)
                    {
                        Add(local, "App files");
                        if (importing) Add(Path.Combine(local, "Quill"), "Quill");
                        if (!string.IsNullOrEmpty(current)) Add(SourceFolder(current), "Current document folder");
                        return entries;
                    }
                    string documents = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
                    if (importing && !string.IsNullOrEmpty(documents)) Add(Path.Combine(documents, "Quill"), "Quill");
                    Add(documents, "Documents");
                    Add(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "Desktop");
                    string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
                    if (!string.IsNullOrEmpty(home)) Add(Path.Combine(home, "Downloads"), "Downloads");
                    if (!string.IsNullOrEmpty(current)) Add(SourceFolder(current), "Current document folder");
                    foreach (string drive in Directory.GetLogicalDrives()) entries.Add(new FileEntry(drive, drive));
                    return entries;
                }

                foreach (var item in new DirectoryInfo(path).EnumerateFileSystemInfos())
                {
                    if ((item.Attributes & (FileAttributes.Hidden | FileAttributes.System)) != 0) continue;
                    bool directory = item is DirectoryInfo;
                    string manifest = directory ? Path.Combine(item.FullName, "Quill.json") : item.FullName;
                    if (importing && IsQuill(manifest) && File.Exists(manifest))
                        entries.Add(new FileEntry(manifest, DocumentStem(manifest), false));
                    else if (directory || (picture
                        ? item.Extension.ToLowerInvariant() is ".png" or ".jpg" or ".jpeg"
                        : string.Equals(item.Extension, audio ? ".wav" : ".imm", StringComparison.OrdinalIgnoreCase)))
                        entries.Add(new FileEntry(item.FullName, item.Name, directory));
                }
                entries.Sort((a, b) => a.IsFolder != b.IsFolder ? b.IsFolder.CompareTo(a.IsFolder)
                    : StringComparer.OrdinalIgnoreCase.Compare(a.Name, b.Name));
                return entries;
            }
        }
    }
}
