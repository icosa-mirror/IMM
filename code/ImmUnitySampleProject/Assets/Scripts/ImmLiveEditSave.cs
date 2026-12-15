using System;
using System.IO;
using UnityEngine;
using UnityEngine.UIElements;

namespace ImmPlayer
{
    public sealed partial class ImmLiveEditPanel
    {
        private sealed partial class TimelinePanel
        {
            private Button renameCopy;

            private string SaveFolder()
            {
                if (owner.lastSaveFolder != null) return owner.lastSaveFolder;
                string source = Path.GetDirectoryName(owner.loadedPath);
                if (!string.IsNullOrEmpty(source) && !string.Equals(Path.GetFullPath(source), Path.GetFullPath(Application.temporaryCachePath),
                    StringComparison.OrdinalIgnoreCase)) return source;
                string documents = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
                return string.IsNullOrEmpty(documents) ? Application.persistentDataPath : documents;
            }

            private void PrepareSaveName()
            {
                string stem = Path.GetFileNameWithoutExtension(owner.loadedPath);
                inputText = $"{stem}-{DateTime.Now:yyyyMMdd-HHmmss}";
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
