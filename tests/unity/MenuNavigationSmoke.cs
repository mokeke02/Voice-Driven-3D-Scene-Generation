// Editor Play without XR, ImageEditFixture on port 8775.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using SceneGen.App;
using SceneGen.Execution;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

public static class MenuNavigationSmoke
{
    public static async Task<string> Run()
    {
        var menu = UnityEngine.Object.FindFirstObjectByType<WorldMenu>();
        var generator = menu.GetComponent<CachedFocusObjectGenerator>();
        const string key = "SceneGen.GeneratorUrl";
        string preference = PlayerPrefs.HasKey(key) ? PlayerPrefs.GetString(key) : null;
        bool open = menu.IsOpen;
        try
        {
            menu.SetOpen(true);
            menu.ShowPage("Create");
            var panel = GameObject.Find("World menu").transform;
            foreach (string tab in new[] { "Create", "Library", "Worlds", "Settings" })
                if (panel.Find(tab)?.GetComponent<Button>() == null) throw new Exception("Missing tab: " + tab);

            var settings = panel.Find("Settings").GetComponent<Button>();
            Canvas.ForceUpdateCanvases();
            var mouse = new PointerEventData(EventSystem.current)
            { position = settings.GetComponentInParent<Canvas>().worldCamera.WorldToScreenPoint(settings.transform.position) };
            var hits = new List<RaycastResult>();
            EventSystem.current.RaycastAll(mouse, hits);
            if (hits.Count == 0 || hits[0].gameObject != settings.gameObject)
                throw new Exception("Desktop ray did not hit Settings.");
            ExecuteEvents.Execute(hits[0].gameObject, mouse, ExecuteEvents.pointerClickHandler);

            generator.SetServiceUrl("http://127.0.0.1:8775");
            Button("Page/Connections").onClick.Invoke();
            generator.CheckService();
            for (int i = 0; i < 140 && generator.ServiceCheckedAt == null; i++)
            {
                generator.CheckService();
                await Task.Delay(50);
            }
            if (!generator.ServiceStatus.StartsWith("Ready")) throw new Exception(generator.ServiceStatus);
            Canvas.ForceUpdateCanvases();
            foreach (var text in panel.Find("Page").GetComponentsInChildren<TMP_Text>())
            {
                text.ForceMeshUpdate();
                if (text.isTextOverflowing && text.overflowMode != TextOverflowModes.Ellipsis)
                    throw new Exception("Connections text overflows: " + text.text);
            }

            Button("Back").onClick.Invoke();
            Button("Page/Controls and help").onClick.Invoke();
            string first = Title();
            Button("Page/Next").onClick.Invoke();
            await Task.Yield();
            if (Title() == first) throw new Exception("Next did not change the help page.");
            Button("Page/Previous").onClick.Invoke();
            await Task.Yield();
            if (Title() != first) throw new Exception("Previous did not return to the first help page.");
            Button("Back").onClick.Invoke();
            if (panel.Find("Page/Audio and voice") == null) throw new Exception("Back did not return to Settings.");
            return "Desktop hit, Settings controls, live fixture health and help navigation passed.";

            Button Button(string path) => panel.Find(path)?.GetComponent<Button>() ?? throw new Exception("Missing " + path);
            string Title() => panel.Find("Page").GetComponentsInChildren<TMP_Text>()
                .Single(t => WorldManual.Pages.Any(p => p.Title == t.text)).text;
        }
        finally
        {
            if (preference == null) PlayerPrefs.DeleteKey(key); else PlayerPrefs.SetString(key, preference);
            PlayerPrefs.Save();
            menu.ShowPage("Create");
            menu.SetOpen(open);
        }
    }
}
