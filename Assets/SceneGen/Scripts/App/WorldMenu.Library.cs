using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using SceneGen.SceneState;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace SceneGen.App
{
    public partial class WorldMenu
    {
        private ObjectLibraryController _library;
        private int _libraryPage;
        private string _libraryAsset;
        private TMP_Text _libraryMessage, _selectedObjectTitle;
        private TMP_InputField _variantName, _variantDescription;
        private Button _saveVariant, _refineVariant, _recordVariant, _createVariation;
        private readonly List<Button> _libraryActions = new List<Button>();
        private Texture2D _libraryThumbnail;

        private void ResetLibraryControls()
        {
            _libraryMessage = _selectedObjectTitle = null;
            _variantName = _variantDescription = null;
            _saveVariant = _refineVariant = _recordVariant = _createVariation = null;
            _libraryActions.Clear();
            if (_libraryThumbnail != null) Destroy(_libraryThumbnail);
            _libraryThumbnail = null;
        }

        private void RefreshLibraryControls()
        {
            if (_library == null) return;
            if (_libraryMessage != null) _libraryMessage.text = _library.Message;
            if (_selectedObjectTitle != null)
            {
                var selected = _library.Selected;
                _selectedObjectTitle.text = selected == null ? "Select an object first" : "Selected: " + selected.Id.Replace('_', ' ');
            }
            foreach (var button in _libraryActions) button.interactable = _library.CanAct;
            if (_saveVariant != null) _saveVariant.interactable = _library.CanSave;
            if (_createVariation != null) _createVariation.interactable = _library.CanRefine;
            if (_refineVariant != null) _refineVariant.interactable = _library.CanRefine && !_voice.IsActive && !string.IsNullOrWhiteSpace(_variantDescription?.text);
            if (_recordVariant != null) _recordVariant.interactable = _library.CanRefine && !_voice.IsActive && _speech.MicrophoneReady;
            foreach (var input in new[] { _variantName, _variantDescription })
            {
                if (input == null) continue;
                input.interactable = _library.CanAct;
                if (_hands.UsesXR && input.isFocused) input.OnUpdateSelected(new BaseEventData(EventSystem.current));
            }
        }

        private void BuildObjectActions()
        {
            _selectedObjectTitle = Label(_content, "", 0, 270, 1500, 90, 46);
            Label(_content, "Use voice or text to move, turn or resize the selected object.", 0, 145, 1500, 100, 32);
            _createVariation = AddButton(_content, "Create AI variation", -385, 15, 730, () => ShowPage("Variant"));
            _saveVariant = AddButton(_content, "Save to library", 385, 15, 730, async () => await SaveToLibrary(_library.DefaultName));
            _libraryMessage = Label(_content, _library.Message, 0, -175, 1500, 130, 30);
            RefreshLibraryControls();
        }

        private void BuildLibrary()
        {
            Label(_content, "Your reusable objects", -220, 270, 1050, 85, 46);
            var entries = GeneratedAssetLibrary.Shared.Entries;
            int pages = Mathf.Max(1, (entries.Count + 2) / 3);
            _libraryPage = Mathf.Clamp(_libraryPage, 0, pages - 1);
            for (int i = 0; i < 3 && _libraryPage * 3 + i < entries.Count; i++)
            {
                var asset = entries[_libraryPage * 3 + i];
                string uri = asset.AssetUri;
                AddButton(_content, asset.Name, 0, 140 - i * 125, 1480, () => { _libraryAsset = uri; ShowPage("LibraryAsset"); });
            }
            if (entries.Count == 0)
                Label(_content, "Select a generated object and open its actions to save it here.", 0, 45, 1480, 230, 38);
            LibraryPaging(_libraryPage, pages, -270, offset => { _libraryPage += offset; ShowPage("Library"); });
            _libraryMessage = Label(_content, _library.Message, 0, -405, 1480, 130, 30);
        }

        private void BuildLibraryAsset()
        {
            var asset = GeneratedAssetLibrary.Shared.Find(_libraryAsset);
            if (asset == null || asset.Removed) { BuildLibrary(); return; }
            Label(_content, asset.Name, 0, 250, 1480, 115, 42);
            var image = MakeRect(_content, "Library reference", -525, 0, 420, 420).gameObject.AddComponent<RawImage>();
            image.raycastTarget = false;
            image.color = Panel;
            try
            {
                var bytes = GeneratedAssetLibrary.Shared.ReadImage(asset.AssetUri);
                if (bytes != null)
                {
                    _libraryThumbnail = new Texture2D(2, 2);
                    if (_libraryThumbnail.LoadImage(bytes)) { image.texture = _libraryThumbnail; image.color = Color.white; }
                }
            }
            catch (Exception error) { _orchestrator.ReportLocalStatus("Reference image unavailable. " + error.Message); }
            Label(_content, asset.Category + "\n" + asset.Description, 235, 70, 980, 245, 32);
            Label(_content, "Place a copy, then ask to move it or open Object actions to refine it.", 235, -145, 980, 155, 32);
            _libraryActions.Add(AddButton(_content, "Place a copy", 510, -290, 460, () => _library.Place(asset.AssetUri)));
            _libraryActions.Add(AddButton(_content, "Delete from library", 0, -290, 510, () => ShowPage("LibraryDelete")));
            AddButton(_content, "Back to library", -510, -290, 460, () => ShowPage("Library"));
            _libraryMessage = Label(_content, _library.Message, 0, -420, 1480, 120, 30);
        }

        private void BuildLibraryDelete()
        {
            var asset = GeneratedAssetLibrary.Shared.Find(_libraryAsset);
            if (asset == null || asset.Removed) { BuildLibrary(); return; }
            Label(_content, "Delete from library?", 0, 245, 1480, 90, 46);
            Label(_content, asset.Name, 0, 110, 1480, 120, 42);
            Label(_content, "This removes the object from the library. Worlds that use it can still open.", 0, -45, 1480, 155, 36);
            AddButton(_content, "Cancel", -385, -240, 730, () => ShowPage("LibraryAsset"));
            _libraryActions.Add(AddButton(_content, "Delete", 385, -240, 730, () =>
            {
                if (!_library.Delete(asset.AssetUri)) return;
                _libraryAsset = null;
                ShowPage("Library");
            }));
            _libraryMessage = Label(_content, _library.Message, 0, -405, 1480, 130, 30);
        }

        private void BuildVariant()
        {
            Label(_content, "Create a variation of this object", 0, 265, 1480, 80, 44);
            if (_library.Selected == null)
            {
                Label(_content, "Select an object in the world first.", 0, 100, 1480, 100, 38);
                AddButton(_content, "Object actions", 0, -240, 1480, () => ShowPage("ObjectActions"));
                return;
            }
            if (_hands.UsesXR)
            {
                Label(_content, "Describe the change. AI uses the selected object as an image reference and keeps it until the new mesh is ready.", 0, 120, 1480, 160, 36);
                _recordVariant = AddButton(_content, "Record an AI variation", 0, -15, 1480, RecordVariant);
                Label(_content, "Library name: " + _library.DefaultName, 0, -150, 1480, 140, 32);
                _saveVariant = AddButton(_content, "Save to library", 385, -290, 730, async () => await SaveToLibrary(_library.DefaultName));
            }
            else
            {
                Label(_content, "Variation description (AI generation)", -275, 165, 940, 55, 30);
                _variantDescription = LibraryInput("Variation description", "Describe the change to this object", 70);
                _refineVariant = AddButton(_content, "Generate variation", 385, -40, 730, () =>
                { if (_library.Refine(_variantDescription.text)) { ShowPage("Create"); SetOpen(false); } });
                _recordVariant = AddButton(_content, "Record variation", -385, -40, 730, RecordVariant);
                _variantName = LibraryInput("Variant name", _library.DefaultName, -160);
                _variantName.text = _library.DefaultName;
                _saveVariant = AddButton(_content, "Save to library", 385, -290, 730, async () => await SaveToLibrary(_variantName.text));
            }
            AddButton(_content, "Object actions", -385, -290, 730, () => ShowPage("ObjectActions"));
            _libraryMessage = Label(_content, _library.Message, 0, -420, 1480, 120, 30);
            RefreshLibraryControls();
        }

        private async Task SaveToLibrary(string name)
        {
            var selected = _library.Selected;
            await _library.SaveSelected(name);
            if (selected == null || GeneratedAssetLibrary.Shared.Find(selected.AssetUri) == null) return;
            _libraryAsset = selected.AssetUri;
            ShowPage("LibraryAsset");
        }

        private void RecordVariant()
        {
            if (!_library.CanRefine) return;
            if (!_generator.CanEditSourceImage)
            {
                _orchestrator.ReportLocalStatus("Choose an image source that supports reference edits in Settings > AI models to refine the selected shape.");
                ShowPage("Models");
                return;
            }
            ToggleRecording(true);
        }

        private TMP_InputField LibraryInput(string name, string hint, float y)
        {
            var rect = MakeRect(_content, name, 0, y, 1480, 90);
            rect.gameObject.AddComponent<Image>().color = ButtonColor;
            var input = rect.gameObject.AddComponent<TMP_InputField>();
            input.textViewport = rect;
            input.textComponent = (TextMeshProUGUI)Label(rect, "", 0, 0, 1410, 85, 32);
            input.placeholder = Label(rect, hint, 0, 0, 1410, 85, 32);
            input.characterLimit = name == "Variant name" ? 120 : 2000;
            return input;
        }

        private void LibraryPaging(int page, int pages, float y, Action<int> change)
        {
            AddButton(_content, "Previous", -550, y, 380, () => change(-1)).interactable = page > 0;
            Label(_content, (page + 1) + " / " + pages, 0, y, 300, 80, 34).alignment = TextAlignmentOptions.Center;
            AddButton(_content, "Next", 550, y, 380, () => change(1)).interactable = page + 1 < pages;
        }
    }
}
