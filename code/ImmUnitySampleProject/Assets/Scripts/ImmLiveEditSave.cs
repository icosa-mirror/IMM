using System;
using System.IO;
using UnityEngine;
using UnityEngine.UIElements;

namespace ImmPlayer
{
    public sealed partial class ImmLiveEditPanel
    {
        private string quickCopyBase, lastCopyPath;

        private sealed partial class TimelinePanel
        {
            private Button renameCopy;
            private string suggestedSaveName;
            private VisualElement documentBody, documentHome;
            private Button documentTab, documentClose, quickCopyButton, saveAsButton, saveButton;
            private bool snapshotOnly, publishingImm;
            private bool includeCameras = true, includeModels = true;
            private Button exportImm;
            private string SaveAction => publishingImm ? "Export" : snapshotOnly ? "Save copy" : "Save";
            private Label documentName, documentStatus, copyFolder, copyResult;
            private string displayedSource, displayedCopy;
            private bool DocumentVisible => activeTab == WorkspaceTab.Document || floating.ContainsKey(WorkspaceTab.Document);

            private void BuildDocumentPage()
            {
                documentTab = Shortcut(documentActions, "Document", "file", () => ShowTab(WorkspaceTab.Document));
                documentBody = new VisualElement();
                documentBody.style.display = DisplayStyle.None;
                documentBody.style.flexGrow = 1;
                panel.Add(documentBody);
                documentHome = Element(documentBody, "document-home");

                Label Line(string text, string style)
                {
                    var label = new Label(text) { enableRichText = false };
                    label.AddToClassList(style);
                    documentHome.Add(label);
                    return label;
                }

                documentName = Line("", "document-name");
                documentStatus = Line("", "document-status");
                var actions = Element(documentHome, "bar");
                Control(actions, "Open…", () => OpenFiles(false, fromDocument: true));
                Control(actions, "New…", () => OpenFiles(false, fromDocument: true, newBlank: true));
                saveButton = Control(actions, "Save", SaveCurrent);
                saveButton.AddToClassList("primary");
                saveAsButton = Control(actions, "Save as…", () => OpenFiles(true, fromDocument: true));
                quickCopyButton = Control(actions, "Quick copy", QuickCopy);
                quickCopyButton.tooltip = "Save a timestamped Quill project without overwriting previous copies";
                Line("Quick copy destination", "document-heading");
                copyFolder = Line("", "document-path");
                copyResult = Line("", "document-path");
                Line("Optional IMM extensions", "document-heading");
                var publish = Element(documentHome, "bar");
                void Option(string name, Func<bool> read, Action toggle)
                {
                    Button button = null;
                    void Refresh()
                    {
                        button.text = $"{name}: {(read() ? "On" : "Off")}";
                        button.EnableInClassList("primary", read());
                    }
                    button = Control(publish, name, () => { toggle(); Refresh(); });
                    Refresh();
                }
                Option("Cameras", () => includeCameras, () => includeCameras = !includeCameras);
                Option("3D models", () => includeModels, () => includeModels = !includeModels);
                exportImm = Control(publish, "Export IMM…", () => OpenFiles(true, fromDocument: true, publish: true));
                Line("Included extensions add file size. Older IMM players ignore them.", "document-path");
                UpdateDocumentPage();
            }

            private void UpdateDocumentPage()
            {
                if (displayedSource != owner.loadedPath || displayedCopy != owner.lastCopyPath ||
                    string.IsNullOrEmpty(documentName.text))
                {
                    displayedSource = owner.loadedPath;
                    displayedCopy = owner.lastCopyPath;
                    documentName.text = string.IsNullOrEmpty(displayedSource) ? "Untitled" : DocumentStem(displayedSource);
                    copyFolder.text = string.IsNullOrEmpty(owner.quickCopyBase)
                        ? owner.HasSaveTarget ? SourceFolder(owner.loadedPath) : "Choose a folder and name on your first quick copy."
                        : Path.GetDirectoryName(owner.quickCopyBase);
                    copyResult.text = displayedCopy == null ? "" : $"Saved {DocumentStem(displayedCopy)}";
                }
                documentStatus.text = !owner.canSavePaint ? "Saving is unavailable for this document." :
                    owner.partialProject ? "Partial import. Save creates a new project." :
                    owner.revisions.Presented != owner.savedRevision ? "Unsaved edits" : "No unsaved edits";
                bool canSave = owner.canSavePaint && Ready;
                if (quickCopyButton.enabledSelf != canSave)
                {
                    quickCopyButton.SetEnabled(canSave);
                    saveAsButton.SetEnabled(canSave);
                    saveButton.SetEnabled(canSave);
                    exportImm.SetEnabled(canSave);
                }
            }

            private void SaveCurrent()
            {
                if (!owner.HasSaveTarget)
                {
                    OpenFiles(true, fromDocument: DocumentVisible);
                    return;
                }
                try
                {
                    owner.WriteDocument(owner.loadedPath, SaveMode.Current);
                    Notice($"Saved {DocumentStem(owner.loadedPath)}");
                }
                catch (Exception error)
                {
                    copyResult.text = error.Message;
                    Notice(error.Message);
                }
            }

            private void QuickCopy()
            {
                if (owner.quickCopyBase == null && owner.HasSaveTarget)
                    owner.quickCopyBase = Path.Combine(SourceFolder(owner.loadedPath), DocumentStem(owner.loadedPath));
                if (string.IsNullOrEmpty(owner.quickCopyBase))
                {
                    OpenFiles(true, fromDocument: true, snapshot: true);
                    return;
                }
                try
                {
                    string path = Path.Combine($"{owner.quickCopyBase}-{DateTime.Now:yyyyMMdd-HHmmss-fff}", "Quill.json");
                    owner.WriteDocument(path, SaveMode.Copy);
                    Notice($"Saved {DocumentStem(path)}");
                }
                catch (Exception error)
                {
                    copyResult.text = error.Message;
                    Notice(error.Message);
                }
            }

            private string SaveFolder()
            {
                if (owner.lastSaveFolder != null) return owner.lastSaveFolder;
                string source = SourceFolder(owner.loadedPath);
                if (!string.IsNullOrEmpty(source) && !string.Equals(Path.GetFullPath(source), Path.GetFullPath(Application.temporaryCachePath),
                    StringComparison.OrdinalIgnoreCase)) return source;
                string documents = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
                string root = string.IsNullOrEmpty(documents) ? Application.persistentDataPath : documents;
                string quill = Path.Combine(root, "Quill");
                return !publishingImm && Directory.Exists(quill) ? quill : root;
            }

            private void PrepareSaveName()
            {
                string stem = DocumentStem(owner.loadedPath);
                suggestedSaveName = inputText = snapshotOnly ? $"{stem}-{DateTime.Now:yyyyMMdd-HHmmss}" : stem;
            }

            private void ShowSaveName()
            {
                string name = inputText.Trim();
                bool valid = folder != null && name.Length > 0 && name != "." && name != ".." &&
                    name.IndexOfAny(Path.GetInvalidFileNameChars()) < 0 && Path.GetFileName(name) == name;
                message.text = folder == null ? "Choose a destination folder." :
                    valid ? (publishingImm ? $"{name}.imm" : $"{name}/Quill.json") : "Enter a name.";
                renameCopy.SetEnabled(folder != null);
                open.SetEnabled(valid);
            }

            private void SaveSelectedCopy()
            {
                if (folder == null || !open.enabledSelf || string.IsNullOrWhiteSpace(inputText)) return;
                try
                {
                    string name = inputText.Trim();
                    if (publishingImm)
                    {
                        owner.PublishDocument(Path.Combine(folder, $"{name}.imm"), includeCameras, includeModels);
                        ClosePage();
                        Notice($"Exported {name}.imm");
                        return;
                    }
                    owner.WriteDocument(Path.Combine(folder, name, "Quill.json"), snapshotOnly ? SaveMode.Copy : SaveMode.SaveAs);
                    if (snapshotOnly)
                    {
                        string stem = inputText.Trim() == suggestedSaveName ? DocumentStem(owner.loadedPath) : inputText.Trim();
                        owner.quickCopyBase = Path.Combine(folder, stem);
                    }
                    owner.lastSaveFolder = owner.lastFolder = folder;
                    ClosePage();
                    Notice($"Saved {name}");
                }
                catch (Exception error) { message.text = error.Message; }
            }

            private void ToggleKeyboard()
            {
                if (keyboard != null)
                {
                    keyboard.RemoveFromHierarchy();
                    keyboard = null;
                    fileList.style.display = DisplayStyle.Flex;
                    renameCopy.text = "Name…";
                    return;
                }

                fileList.style.display = DisplayStyle.None;
                renameCopy.text = "Folders";
                AddKeyboard(ShowSaveName);
            }

        }
    }
}
