using System;
using ImmPlayer.Authoring;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.UIElements;
using UnityEngine.Networking;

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
                internal readonly DateTime Modified;
                internal readonly long Bytes;

                internal FileEntry(string path, string name, bool folder = true, FileSystemInfo info = null)
                {
                    Path = path;
                    Name = name;
                    IsFolder = folder;
                    Modified = DateTime.MinValue;
                    Bytes = -1;
                    if (info == null) return;
                    try
                    {
                        Modified = info.LastWriteTimeUtc;
                        if (info is FileInfo file)
                        {
                            Bytes = file.Length;
                            if (IsQuill(path))
                            {
                                var binary = new FileInfo(System.IO.Path.ChangeExtension(path, ".qbin"));
                                if (binary.Exists)
                                {
                                    Bytes += binary.Length;
                                    if (binary.LastWriteTimeUtc > Modified) Modified = binary.LastWriteTimeUtc;
                                }
                            }
                        }
                    }
                    catch (IOException) { }
                    catch (UnauthorizedAccessException) { }
                }
            }

            private enum FileSort { Name, Date, Size }
            private const string FileSortKey = "IMM.FileBrowser.Sort";
            private FileSort fileSort;
            private bool descendingFiles;
            private VisualElement sortBar;
            private readonly Button[] sortButtons = new Button[3];

            private void ShowFileSort()
            {
                for (int i = 0; i < sortButtons.Length; i++)
                {
                    bool active = i == (int)fileSort;
                    sortButtons[i].text = $"{(FileSort)i}{(active ? descendingFiles ? " ↓" : " ↑" : "")}";
                    sortButtons[i].EnableInClassList("primary", active);
                }
            }

            private void ChooseFileSort(FileSort column)
            {
                descendingFiles = column == fileSort ? !descendingFiles : column != FileSort.Name;
                fileSort = column;
                PlayerPrefs.SetInt(FileSortKey, (int)column + (descendingFiles ? 3 : 0));
                ShowFileSort();
                if (fileList.itemsSource is not List<FileEntry> entries) return;
                SortFiles(entries, column, descendingFiles);
                fileList.RefreshItems();
                fileList.Q<ScrollView>().scrollOffset = Vector2.zero;
            }

            private static void SortFiles(List<FileEntry> entries, FileSort column, bool descending)
            {
                entries.Sort((a, b) =>
                {
                    if (a.IsFolder != b.IsFolder) return a.IsFolder ? -1 : 1;
                    int byName = StringComparer.OrdinalIgnoreCase.Compare(a.Name, b.Name);
                    int order = column switch
                    {
                        FileSort.Date => a.Modified.CompareTo(b.Modified),
                        FileSort.Size => a.Bytes.CompareTo(b.Bytes),
                        _ => byName
                    };
                    return order == 0 ? byName : descending ? -order : order;
                });
            }

            private ListView fileList;
            private Label location, message;
            private Button up, open, importProject;
            private string folder, selectedFile;
            private int folderRequest;
            private int? importParent;
            internal enum ImportKind { Sound, ReplaceSound, Picture, Model, ReplaceModel }
            private ImportKind importKind;
            private bool ImportingModel => importKind is ImportKind.Model or ImportKind.ReplaceModel;
            private int modelUnit;
            private static readonly string[] ModelUnits = { "cm", "m", "mm", "in", "ft" };
            private static readonly float[] MetresPerUnit = { .01f, 1f, .001f, .0254f, .3048f };
            private string ImportLabel => importKind switch
            {
                ImportKind.Model => "Import OBJ",
                ImportKind.ReplaceModel => "Reimport OBJ",
                ImportKind.Picture => "Import picture",
                ImportKind.ReplaceSound => "Reimport sound",
                _ => "Import sound"
            };

            private bool savingCopy, allowPartial;
            private VisualElement rates;
            private static readonly int[] BlankRates = { 8, 12, 15, 18, 24, 25, 30, 60 };
            private int blankRate = 24;

            private readonly VisualElement documentActions;

            private void ConfirmQuit()
            {
                if (!BeginPage(SettingsSize)) return;
                bool edited = owner.HasUnsavedEdits;
                var prompt = new Label(edited ? "Quit with unsaved edits?" : "Quit the editor?");
                prompt.AddToClassList("title");
                page.Add(prompt);
                var actions = Element(page, "bar");
                Control(actions, "Cancel", ClosePage);
                if (edited && owner.canSavePaint)
                    Control(actions, "Save", () => { ClosePage(); SaveCurrent(); });
                Control(actions, edited ? "Discard edits and quit" : "Quit", () =>
                {
                    if (owner.loading || owner.awaitingCommit || owner.pending != 0) return;
                    if (!edited && owner.HasUnsavedEdits)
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

            internal void OpenFiles(bool save, int? importInto = null, ImportKind kind = ImportKind.Sound, bool fromDocument = false,
                bool newBlank = false, bool snapshot = false, bool publish = false)
            {
                if (!BeginPage(FilesSize, fromDocument)) return;
                page.AddToClassList("file-browser");
                savingCopy = save;
                snapshotOnly = snapshot;
                publishingImm = publish;
                importParent = importInto;
                importKind = kind;
                var top = Element(page, "bar");
                fileLocations = Control(top, "Locations", () => Browse(null));
                up = Control(top, "Up", () => Browse(Directory.GetParent(folder)?.FullName));
                location = new Label { enableRichText = false };
                location.AddToClassList("title");
                location.AddToClassList("file-path");
                top.Add(location);
                Control(top, "Cancel", () =>
                {
                    bool needsDocument = !owner.attached && loadNotice != null;
                    ClosePage();
                    if (needsDocument) owner.Run(owner.NewDocument);
                });
                if (Application.platform == RuntimePlatform.Android && !HasAllFilesAccess())
                    ShowStorageRequest();

                sortBar = Element(page, "bar");
                int saved = Mathf.Clamp(PlayerPrefs.GetInt(FileSortKey, 0), 0, 5);
                fileSort = (FileSort)(saved % 3);
                descendingFiles = saved >= 3;
                for (int i = 0; i < sortButtons.Length; i++)
                {
                    var column = (FileSort)i;
                    sortButtons[i] = Control(sortBar, "", () => ChooseFileSort(column));
                    sortButtons[i].style.minWidth = 100;
                }
                ShowFileSort();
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
                if (ImportingModel)
                {
                    Button units = null;
                    units = Control(footer, $"Unit   {ModelUnits[modelUnit]}", () =>
                    {
                        modelUnit = (modelUnit + 1) % ModelUnits.Length;
                        units.text = $"Unit   {ModelUnits[modelUnit]}";
                    });
                    units.style.minWidth = 104;
                }
                message = new Label { enableRichText = false };
                message.AddToClassList("file-path");
                if (!save && !importParent.HasValue) Control(footer, "New blank", () => SelectBlank(blankRate));
                footer.Add(message);
                if (save)
                {
                    renameCopy = Control(footer, "Name…", ToggleKeyboard);
                    open = Control(footer, SaveAction, SaveSelectedCopy);
                    PrepareSaveName();
                }
                else if (importParent.HasValue) open = Control(footer, ImportLabel, ImportAsset);
                else
                {
                    importProject = Control(footer, "Import Project", ImportSelectedProject);
                    importProject.tooltip = "Add as a group and start a new undo history";
                    open = Control(footer, "Open", OpenSelectedFile);
                }
                open.AddToClassList("primary");
                Browse(save ? SaveFolder() : owner.lastFolder);
                if (newBlank) SelectBlank(blankRate);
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
                var detail = new Label { pickingMode = PickingMode.Ignore };
                detail.AddToClassList("file-detail");
                button.Add(detail);
                button.RegisterCallback<GeometryChangedEvent>(_ => FitFileDetail(button, detail));
                return row;
            }

            private static void FitFileDetail(Button button, Label detail)
            {
                float Width(string text) => button.MeasureTextSize(text, 0, VisualElement.MeasureMode.Undefined,
                    0, VisualElement.MeasureMode.Undefined).x;
                detail.style.display = detail.text.Length > 0 && button.contentRect.width > 0 &&
                    Width(button.text) + Width(detail.text) + 32 <= button.contentRect.width
                    ? DisplayStyle.Flex : DisplayStyle.None;
            }

            private static string FileSizeLabel(long bytes) => bytes switch
            {
                < 0 => "",
                < 1024 => $"{bytes} B",
                < 1048576 => $"{bytes / 1024d:0.#} KiB",
                < 1073741824 => $"{bytes / 1048576d:0.#} MiB",
                _ => $"{bytes / 1073741824d:0.#} GiB"
            };

            private void BindFileRow(VisualElement row, int index)
            {
                var entry = (FileEntry)fileList.itemsSource[index];
                row.userData = entry;
                row.EnableInClassList("chosen", entry.Path == selectedFile);
                string type = entry.IsFolder ? "Folder" : importKind == ImportKind.Picture ? "Picture" :
                    ImportingModel ? "OBJ" : importParent.HasValue ? Path.GetExtension(entry.Path).TrimStart('.').ToUpperInvariant() :
                    IsQuill(entry.Path) ? "Quill" : "IMM";
                var button = (Button)row[0];
                button.text = $"{type}     {entry.Name}";
                button.tooltip = entry.Name;
                var detail = (Label)button[0];
                detail.text = fileSort switch
                {
                    FileSort.Date when entry.Modified != DateTime.MinValue => $"{entry.Modified.ToLocalTime():yyyy-MM-dd HH:mm}",
                    FileSort.Size => FileSizeLabel(entry.Bytes),
                    _ => ""
                };
                FitFileDetail(button, detail);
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
                bool canImport = IsQuill(path) && owner.attached && owner.boundProject != null;
                importProject.style.display = canImport ? DisplayStyle.Flex : DisplayStyle.None;
                bool edited = owner.HasUnsavedEdits;
                message.text = canImport ? "Import clears undo history." : edited ? "You have unsaved edits." : label;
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
                if (ImportingModel)
                {
                    ImportModel(path, modelUnit, parentId, importKind == ImportKind.ReplaceModel, message, page);
                    return;
                }
                int request = ++folderRequest;
                open.SetEnabled(false);
                fileList.SetEnabled(false);
                bool picture = importKind == ImportKind.Picture;
                bool replacingSound = importKind == ImportKind.ReplaceSound;
                message.text = picture ? "Reading picture..." : "Reading sound...";
                try
                {
                    byte[] image = picture ? await Task.Run(() => ReadPicture(path)) : null;
                    var audio = picture ? null : await ReadSoundFile(path, request);
                    if (request != folderRequest) return;
                    if (!Ready || owner.Doc != doc || !owner.treeNodes.TryGetValue(parentId, out var parent) || Locked(parent))
                    {
                        message.text = "The import target is no longer editable.";
                        return;
                    }
                    if (replacingSound)
                    {
                        if (Playing || owner.TimelinePreviewActive || owner.selected != parentId ||
                            parent.Info.Type != ImmDocument.LayerType.Sound || !owner.canSavePaint)
                        {
                            message.text = "Stop playback and select the sound layer again.";
                            return;
                        }
                        owner.ReplaceSound(parentId, audio);
                        if (owner.awaitingCommit || owner.pending != 0) ClosePage();
                        else message.text = owner.status;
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

            private async Task<ImmAuthoringAudio> ReadSoundFile(string path, int request)
            {
                var extension = Path.GetExtension(path).ToLowerInvariant();
                if (extension == ".wav")
                    return await Task.Run(() => ImmAuthoringAudio.ReadPcm16Wav(path));

                // Decode locally with Unity, then reuse the PCM layer and source-swap paths.
                var type = extension == ".ogg" ? AudioType.OGGVORBIS : AudioType.MPEG;
                using var reader = UnityWebRequestMultimedia.GetAudioClip(new Uri(Path.GetFullPath(path)), type);
                var operation = reader.SendWebRequest();
                while (!operation.isDone)
                {
                    if (request != folderRequest) { reader.Abort(); return null; }
                    await Task.Yield();
                }
                if (reader.result != UnityWebRequest.Result.Success)
                    throw new InvalidDataException($"Cannot decode sound. {reader.error}");
                var clip = DownloadHandlerAudioClip.GetContent(reader);
                if (clip == null) throw new InvalidDataException("Cannot decode this sound.");
                try
                {
                    int channels = clip.channels;
                    if (channels != 1 && channels != 2)
                        throw new InvalidDataException("Choose a mono or stereo recording.");
                    int frames = clip.samples;
                    if (frames == 0) throw new InvalidDataException("Empty recording.");
                    var pcm = new byte[checked(frames * channels * 2)];
                    const int block = 16384;
                    var samples = new float[Math.Min(block, frames) * channels];
                    for (int start = 0; start < frames; start += block)
                    {
                        if (request != folderRequest) return null;
                        int count = Math.Min(frames - start, block) * channels;
                        if (count != samples.Length) samples = new float[count];
                        if (!clip.GetData(samples, start)) throw new InvalidDataException("Cannot read audio samples.");
                        int offset = start * channels * 2;
                        for (int i = 0; i < count; ++i)
                        {
                            int sample = Mathf.Clamp(Mathf.RoundToInt(samples[i] * 32768f), -32768, 32767);
                            pcm[offset++] = (byte)sample;
                            pcm[offset++] = (byte)(sample >> 8);
                        }
                        if ((start / block & 7) == 7) await Task.Yield();
                    }
                    int rate = clip.frequency;
                    var audio = await Task.Run(() => ImmAuthoringAudio.CreatePcm16(rate, channels, pcm));
                    if (!audio.Succeeded) throw new InvalidDataException(audio.Message);
                    return audio.Value;
                }
                finally { UnityEngine.Object.Destroy(clip); }
            }

            private void ImportSelectedProject()
            {
                if (!Ready || Playing)
                {
                    message.text = "Pause playback and finish editing first.";
                    return;
                }
                if (!IsQuill(selectedFile)) return;
                importProject.SetEnabled(false);
                open.SetEnabled(false);
                fileList.SetEnabled(false);
                message.text = $"Importing {DocumentStem(selectedFile)}…";
                owner.ImportIntoScene(selectedFile, this);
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
                    importProject.SetEnabled(false);
                    open.SetEnabled(false);
                    fileList.SetEnabled(false);
                    message.text = $"Opening {DocumentStem(selectedFile)}…";
                    owner.OpenQuillProject(selectedFile, this, allowPartial);
                    return;
                }
                owner.file = selectedFile;
                owner.BeginLoad();
            }

            private VisualElement fileLocations;
            private Label loadNotice;
            private int loadStage;
            private string loadLabel;
            private float loadStarted;
            private int loadSeconds;

            private void SetFileBrowsing(bool enabled)
            {
                // Keep Cancel and the progress label active during native loading.
                fileLocations.SetEnabled(enabled);
                up.SetEnabled(enabled && folder != null);
                sortBar.SetEnabled(enabled);
                fileList.SetEnabled(enabled);
                open.parent.SetEnabled(enabled);
            }

            internal bool FileLoadStage(int stage, string label)
            {
                if (page == null || fileList?.parent != page || savingCopy || importParent.HasValue || loadStage == stage)
                    return false;
                if (loadNotice == null)
                {
                    loadNotice = new Label { enableRichText = false };
                    loadNotice.style.whiteSpace = WhiteSpace.Normal;
                    page.Insert(page.IndexOf(fileList), loadNotice);
                }
                if (stage == 1)
                {
                    loadStarted = Time.realtimeSinceStartup;
                    SetFileBrowsing(false);
                    message.text = Path.GetFileName(owner.file);
                }
                loadStage = stage;
                loadLabel = label;
                loadSeconds = -1;
                RefreshLoadNotice();
                return true;
            }

            private void RefreshLoadNotice()
            {
                int seconds = (int)(Time.realtimeSinceStartup - loadStarted);
                if (seconds == loadSeconds) return;
                loadSeconds = seconds;
                loadNotice.text = $"{loadStage}/3   {loadLabel}…   {seconds}s";
            }

            internal bool UpdateFileLoad()
            {
                if (loadNotice == null || page == null) return false;
                if (loadStage != 0) RefreshLoadNotice();
                pointer?.Update(false, true, false);
                return true;
            }

            internal void FileLoadFailed(string reason)
            {
                if (page == null || loadNotice == null) return;
                loadStage = 0;
                SetFileBrowsing(true);
                loadNotice.text = reason;
                open.text = "Retry";
                importProject.SetEnabled(false);
            }

            internal void ImportError(string reason, bool retry, bool merging = false)
            {
                fileList.SetEnabled(true);
                message.text = reason;
                allowPartial = retry;
                importProject.SetEnabled(true);
                if (!merging) open.text = retry ? "Open supported content" : "Retry";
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
                sortBar.style.display = path == null ? DisplayStyle.None : DisplayStyle.Flex;
                selectedFile = null;
                if (rates != null) rates.style.display = DisplayStyle.None;
                location.text = path ?? (savingCopy ? (publishingImm ? "Export IMM" : "Save Quill project") : importParent.HasValue ? ImportLabel : "Open IMM or Quill");
                up.SetEnabled(path != null);
                open.SetEnabled(false);
                if (importProject != null)
                {
                    importProject.SetEnabled(owner.attached);
                    importProject.style.display = DisplayStyle.None;
                }
                open.text = savingCopy ? SaveAction : importParent.HasValue ? ImportLabel : "Open";
                fileList.itemsSource = Array.Empty<FileEntry>();
                message.text = "Reading folder…";
                try
                {
                    // Slow drives must not block the headset. Only the most recent folder may update this view.
                    string current = owner.loadedPath;
                    string local = Application.persistentDataPath;
                    bool android = Application.platform == RuntimePlatform.Android;
                    bool picture = importKind == ImportKind.Picture;
                    bool model = ImportingModel;
                    bool audio = importParent.HasValue && !picture && !model;
                    bool importing = !savingCopy && !importParent.HasValue;
                    var column = fileSort;
                    bool descending = descendingFiles;
                    var entries = await Task.Run(() =>
                    {
                        var result = Entries(path, current, local, android, importing, audio, picture, model);
                        if (path != null) SortFiles(result, column, descending);
                        return result;
                    });
                    if (request != folderRequest) return;
                    if (path != null && (column != fileSort || descending != descendingFiles))
                        SortFiles(entries, fileSort, descendingFiles);
                    if (importing) owner.lastFolder = path;
                    fileList.itemsSource = entries;
                    fileList.Q<ScrollView>().scrollOffset = Vector2.zero;
                    if (savingCopy) ShowSaveName();
                    else if (!open.enabledSelf) message.text = entries.Count != 0
                        ? picture ? "Choose a PNG or JPEG (up to 4096 px per side, 32 MiB)."
                        : model ? "Choose an OBJ."
                        : audio ? "Choose mono or stereo WAV, OGG or MP3." : "Choose an IMM file or Quill project."
                        : android && !HasAllFilesAccess() ? "Shared files may be hidden. Select Allow all files."
                        : picture ? "No PNG or JPEG files here." : model ? "No OBJ files here." :
                            audio ? "No WAV, OGG or MP3 files here." : "No projects or files here.";
                }
                catch (Exception error)
                {
                    if (request == folderRequest && !open.enabledSelf) message.text = error.Message;
                }
            }

            private static List<FileEntry> Entries(string path, string current, string local, bool android, bool importing,
                bool audio, bool picture, bool model)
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
                        if (!audio && !picture && !model) Add(Path.Combine(local, "Quill"), "Quill");
                        if (!string.IsNullOrEmpty(current)) Add(SourceFolder(current), "Current document folder");
                        return entries;
                    }
                    string documents = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
                    if (!audio && !picture && !model && !string.IsNullOrEmpty(documents)) Add(Path.Combine(documents, "Quill"), "Quill");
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
                        entries.Add(new FileEntry(manifest, DocumentStem(manifest), false, new FileInfo(manifest)));
                    else if (directory || (picture
                        ? item.Extension.ToLowerInvariant() is ".png" or ".jpg" or ".jpeg"
                        : audio ? item.Extension.ToLowerInvariant() is ".wav" or ".ogg" or ".mp3"
                        : string.Equals(item.Extension, model ? ".obj" : ".imm", StringComparison.OrdinalIgnoreCase)))
                        entries.Add(new FileEntry(item.FullName, item.Name, directory, item));
                }
                return entries;
            }
        }
    }
}
