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
            private Button documentTab, documentClose, quickCopyButton, saveAsButton;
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
                saveAsButton = Control(actions, "Save as…", () => OpenFiles(true, fromDocument: true));
                quickCopyButton = Control(actions, "Quick copy", QuickCopy);
                quickCopyButton.AddToClassList("primary");
                quickCopyButton.tooltip = "Save a timestamped IMM copy without overwriting previous copies";
                Line("Quick copy destination", "document-heading");
                copyFolder = Line("", "document-path");
                copyResult = Line("", "document-path");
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
                        ? "Choose a folder and name on your first quick copy."
                        : Path.GetDirectoryName(owner.quickCopyBase);
                    copyResult.text = displayedCopy == null ? "" : $"Saved {Path.GetFileName(displayedCopy)}";
                }
                documentStatus.text = !owner.canSavePaint ? "Saving is unavailable for this document." :
                    owner.revisions.Presented != owner.savedRevision ? "Unsaved edits" : "No unsaved edits";
                bool canSave = owner.canSavePaint && Ready;
                if (quickCopyButton.enabledSelf != canSave)
                {
                    quickCopyButton.SetEnabled(canSave);
                    saveAsButton.SetEnabled(canSave);
                }
            }

            private void QuickCopy()
            {
                if (string.IsNullOrEmpty(owner.quickCopyBase))
                {
                    OpenFiles(true, fromDocument: true);
                    return;
                }
                try
                {
                    string path = $"{owner.quickCopyBase}-{DateTime.Now:yyyyMMdd-HHmmss-fff}.imm";
                    owner.WritePaintCopy(path);
                    Notice($"Saved {Path.GetFileName(path)}");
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
                return string.IsNullOrEmpty(documents) ? Application.persistentDataPath : documents;
            }

            private void PrepareSaveName()
            {
                string stem = DocumentStem(owner.loadedPath);
                suggestedSaveName = inputText = $"{stem}-{DateTime.Now:yyyyMMdd-HHmmss}";
            }

            private void ShowSaveName()
            {
                bool valid = folder != null && !string.IsNullOrWhiteSpace(inputText);
                message.text = folder == null ? "Choose a destination folder." :
                    valid ? $"{inputText.Trim()}.imm" : "Enter a name for this copy.";
                renameCopy.SetEnabled(folder != null);
                open.SetEnabled(valid);
            }

            private void SaveSelectedCopy()
            {
                if (folder == null || string.IsNullOrWhiteSpace(inputText)) return;
                try
                {
                    string name = $"{inputText.Trim()}.imm";
                    owner.WritePaintCopy(Path.Combine(folder, name));
                    string stem = inputText.Trim() == suggestedSaveName ? DocumentStem(owner.loadedPath) : inputText.Trim();
                    owner.quickCopyBase = Path.Combine(folder, stem);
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
