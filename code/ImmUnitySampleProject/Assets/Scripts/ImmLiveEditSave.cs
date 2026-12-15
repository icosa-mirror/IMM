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
            private VisualElement keyboard;
            private string copyName;
            private bool uppercase;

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
                copyName = $"{stem}-{DateTime.Now:yyyyMMdd-HHmmss}";
            }

            private void ShowSaveName()
            {
                bool valid = folder != null && !string.IsNullOrWhiteSpace(copyName);
                message.text = folder == null ? "Choose a destination folder." :
                    valid ? $"{copyName.Trim()}.imm" : "Enter a name for this copy.";
                renameCopy.SetEnabled(folder != null);
                open.SetEnabled(valid);
            }

            private void SaveSelectedCopy()
            {
                if (folder == null || string.IsNullOrWhiteSpace(copyName)) return;
                try
                {
                    string name = $"{copyName.Trim()}.imm";
                    owner.WritePaintCopy(Path.Combine(folder, name));
                    owner.lastSaveFolder = owner.lastFolder = folder;
                    CloseFiles();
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
                keyboard = new VisualElement();
                keyboard.style.flexGrow = 1;
                keyboard.style.justifyContent = Justify.Center;
                files.Insert(1, keyboard);
                renameCopy.text = "Folders";
                uppercase = false;
                BuildKeys();
            }

            private void BuildKeys()
            {
                keyboard.Clear();
                void Key(VisualElement row, string label, Action action)
                {
                    var button = Control(row, label, action);
                    button.style.flexGrow = 1;
                    button.style.fontSize = 19;
                }
                foreach (string letters in new[] { "1234567890", "qwertyuiop", "asdfghjkl", "zxcvbnm-_" })
                {
                    var row = Element(keyboard, "bar");
                    foreach (char c in letters)
                    {
                        string letter = (uppercase ? char.ToUpperInvariant(c) : c).ToString();
                        Key(row, letter, () => TypeCharacter(letter));
                    }
                }
                var actions = Element(keyboard, "bar");
                Key(actions, uppercase ? "abc" : "ABC", () => { uppercase = !uppercase; BuildKeys(); });
                Key(actions, "Space", () => TypeCharacter(" "));
                Key(actions, "Backspace", () =>
                {
                    if (copyName.Length == 0) return;
                    int end = copyName.Length - 1;
                    if (end > 0 && char.IsLowSurrogate(copyName[end])) end--;
                    copyName = copyName.Substring(0, end);
                    ShowSaveName();
                });
                Key(actions, "Clear", () => { copyName = ""; ShowSaveName(); });
            }

            private void TypeCharacter(string letter)
            {
                if (copyName.Length < 120) copyName = $"{copyName}{letter}";
                ShowSaveName();
            }
        }
    }
}
