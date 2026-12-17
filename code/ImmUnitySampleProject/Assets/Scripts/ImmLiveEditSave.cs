using System;
using System.IO;
using UnityEngine;
using UnityEngine.UIElements;

namespace ImmPlayer
{
    public sealed partial class ImmLiveEditPanel
    {
        private string quickCopyBase;

        private sealed partial class TimelinePanel
        {
            private Button renameCopy;
            private string suggestedSaveName;

            private void QuickCopy()
            {
                if (string.IsNullOrEmpty(owner.quickCopyBase))
                {
                    OpenFiles(true);
                    return;
                }
                try
                {
                    string path = $"{owner.quickCopyBase}-{DateTime.Now:yyyyMMdd-HHmmss-fff}.imm";
                    owner.WritePaintCopy(path);
                    Notice($"Saved {Path.GetFileName(path)}");
                }
                catch (Exception error) { Notice(error.Message); }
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
