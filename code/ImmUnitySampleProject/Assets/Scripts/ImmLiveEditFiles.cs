using System;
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

            private VisualElement files;
            private ListView fileList;
            private Label location, message;
            private Button up, open;
            private string folder, selectedFile;
            private int folderRequest;

            private bool savingCopy;

            internal void OpenFiles(bool save)
            {
                if (files != null || owner.loading || owner.awaitingCommit || owner.pending != 0) return;
                if (pickerOpen) SetPickerVisible(false);
                if (brushBar != null) brushBar.style.display = DisplayStyle.None;
                header.style.display = zoomBar.style.display = transport.style.display = ruler.style.display =
                    exposureBar.style.display = list.style.display = needle.style.display = DisplayStyle.None;
                panel.style.width = IsSpatial ? 920 : 960;
                savingCopy = save;
                files = new VisualElement();
                files.style.flexGrow = 1;
                // Keep the pointer cursor above both views.
                panel.Insert(0, files);
                var top = Element(files, "bar");
                Control(top, "Locations", () => Browse(null));
                up = Control(top, "Up", () => Browse(Directory.GetParent(folder)?.FullName));
                location = new Label { enableRichText = false };
                location.AddToClassList("title");
                location.AddToClassList("file-path");
                top.Add(location);
                Control(top, "Cancel", CloseFiles);

                fileList = new ListView(null, 44, MakeFileRow, BindFileRow) { selectionType = SelectionType.None };
                fileList.style.flexGrow = 1;
                files.Add(fileList);
                var scroll = fileList.Q<ScrollView>();
                if (pointer != null) pointer.ScrollTarget = scroll;
                var footer = Element(files, "bar");
                message = new Label { enableRichText = false };
                message.AddToClassList("file-path");
                footer.Add(message);
                if (save)
                {
                    renameCopy = Control(footer, "Name…", ToggleKeyboard);
                    open = Control(footer, "Save copy", SaveSelectedCopy);
                    PrepareSaveName();
                }
                else open = Control(footer, "Open", OpenSelectedFile);
                open.AddToClassList("primary");
                Browse(save ? SaveFolder() : owner.lastFolder);
            }

            private void CloseFiles()
            {
                folderRequest++;
                files.RemoveFromHierarchy();
                files = null;
                fileList = null;
                keyboard = null;
                savingCopy = false;
                if (pointer != null) pointer.ScrollTarget = list.Q<ScrollView>();
                header.style.display = list.style.display = DisplayStyle.Flex;
                LayoutTimeline();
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
                ((Button)row[0]).text = $"{(entry.IsFolder ? "Folder" : "IMM")}     {entry.Name}";
            }

            private void Choose(FileEntry entry)
            {
                if (entry.IsFolder) { Browse(entry.Path); return; }
                if (savingCopy)
                {
                    copyName = Path.GetFileNameWithoutExtension(entry.Name);
                    ShowSaveName();
                    return;
                }
                selectedFile = entry.Path;
                bool edited = owner.revisions.Presented != owner.savedRevision;
                message.text = edited ? "Opening this file will discard unsaved edits." : entry.Name;
                open.text = edited ? "Discard edits and open" : "Open";
                open.SetEnabled(true);
                fileList.RefreshItems();
            }

            private void OpenSelectedFile()
            {
                if (selectedFile == null || owner.loading || owner.awaitingCommit || owner.pending != 0) return;
                if (!File.Exists(selectedFile)) { message.text = "File no longer available."; return; }
                owner.file = selectedFile;
                CloseFiles();
                owner.BeginLoad();
            }

            private async void Browse(string path)
            {
                if (keyboard != null) ToggleKeyboard();
                if (savingCopy) renameCopy.SetEnabled(false);
                int request = ++folderRequest;
                folder = path;
                selectedFile = null;
                location.text = path ?? (savingCopy ? "Save IMM copy" : "Open IMM");
                up.SetEnabled(path != null);
                open.SetEnabled(false);
                open.text = savingCopy ? "Save copy" : "Open";
                fileList.itemsSource = Array.Empty<FileEntry>();
                message.text = "Reading folder…";
                try
                {
                    // Slow drives must not block the headset. Only the most recent folder may update this view.
                    string current = owner.loadedPath;
                    var entries = await Task.Run(() => Entries(path, current));
                    if (request != folderRequest) return;
                    if (!savingCopy) owner.lastFolder = path;
                    fileList.itemsSource = entries;
                    fileList.Q<ScrollView>().scrollOffset = Vector2.zero;
                    if (savingCopy) ShowSaveName();
                    else message.text = entries.Count == 0 ? "No folders or IMM files here." : "Choose a folder or an IMM file.";
                }
                catch (Exception error)
                {
                    if (request == folderRequest) message.text = error.Message;
                }
            }

            private static List<FileEntry> Entries(string path, string current)
            {
                var entries = new List<FileEntry>();
                if (path == null)
                {
                    void Add(string directory, string label)
                    {
                        if (!string.IsNullOrEmpty(directory) && Directory.Exists(directory))
                            entries.Add(new FileEntry(directory, label));
                    }
                    Add(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "Documents");
                    Add(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "Desktop");
                    string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
                    if (!string.IsNullOrEmpty(home)) Add(Path.Combine(home, "Downloads"), "Downloads");
                    if (!string.IsNullOrEmpty(current)) Add(Path.GetDirectoryName(current), "Current document folder");
                    foreach (string drive in Directory.GetLogicalDrives()) entries.Add(new FileEntry(drive, drive));
                    return entries;
                }

                foreach (var item in new DirectoryInfo(path).EnumerateFileSystemInfos())
                {
                    if ((item.Attributes & (FileAttributes.Hidden | FileAttributes.System)) != 0) continue;
                    bool directory = item is DirectoryInfo;
                    if (directory || string.Equals(item.Extension, ".imm", StringComparison.OrdinalIgnoreCase))
                        entries.Add(new FileEntry(item.FullName, item.Name, directory));
                }
                entries.Sort((a, b) => a.IsFolder != b.IsFolder ? b.IsFolder.CompareTo(a.IsFolder)
                    : StringComparer.OrdinalIgnoreCase.Compare(a.Name, b.Name));
                return entries;
            }
        }
    }
}
