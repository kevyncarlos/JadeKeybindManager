using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Unity.IL2CPP;
using HarmonyLib;
using Il2CppInterop.Runtime.Injection;
using UnityEngine;

namespace JadeKeybindManager;

[BepInPlugin(PluginGuid, PluginName, PluginVersion)]
public class Plugin : BasePlugin
{
    public const string PluginGuid = "com.tiohub.jadekeybindmanager";
    public const string PluginName = "JadeKeybindManager";
    public const string PluginVersion = "1.0";

    public static ConfigEntry<KeyCode> ToggleKey { get; private set; }

    public override void Load()
    {
        ToggleKey = Config.Bind("Atalhos", "AbrirFechar", KeyCode.F1, "Tecla para abrir/fechar o Gerenciador de Atalhos.");
        ClassInjector.RegisterTypeInIl2Cpp<KeybindOverlay>();

        var go = new GameObject("JadeKeybindManager_Overlay");
        UnityEngine.Object.DontDestroyOnLoad(go);
        go.hideFlags = HideFlags.HideAndDontSave;
        go.AddComponent<KeybindOverlay>();

        new Harmony(PluginGuid).PatchAll(typeof(UiBlockHook));
        KeybindStore.LoadAndApply();

        Log.LogInfo($"{PluginName} v{PluginVersion} loaded! Press {ToggleKey.Value} to toggle.");
    }
}

public static class UiBlockHook
{
    [HarmonyPatch(typeof(SimpleMove), nameof(SimpleMove.PointerOverGameplayUI))]
    [HarmonyPostfix]
    public static void OnPointerOverGameplayUI(Vector2 pointer, ref bool __result)
    {
        if (__result || !KeybindOverlay.IsMouseOverWindow(pointer)) return;
        __result = true;
    }
}

public class KeybindItem
{
    public string Id;
    public string ModName;
    public string Label;
    public ConfigEntry<KeyCode> Entry;
    public ConfigFile Config;
}

public static class KeybindStore
{
    private static readonly string FilePath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "JadeKeybindManager",
        "keybinds.json");

    public static Dictionary<string, string> Saved { get; private set; } = new();

    public static void LoadAndApply()
    {
        try
        {
            if (File.Exists(FilePath))
            {
                var data = JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(FilePath));
                if (data != null) Saved = data;
            }
        }
        catch { Saved = new(); }

        if (Saved.Count == 0) return;

        foreach (var kv in IL2CPPChainloader.Instance.Plugins)
        {
            var info = kv.Value;
            if (info?.Instance is not BasePlugin plugin || plugin.Config == null) continue;
            bool changed = false;
            foreach (var entryKv in plugin.Config)
            {
                if (entryKv.Value is ConfigEntry<KeyCode> keyEntry)
                {
                    string id = $"{info.Metadata.GUID}|{entryKv.Key.Section}|{entryKv.Key.Key}";
                    if (Saved.TryGetValue(id, out var keyStr) && Enum.TryParse<KeyCode>(keyStr, out var parsed) && keyEntry.Value != parsed)
                    {
                        keyEntry.Value = parsed;
                        changed = true;
                    }
                }
            }
            if (changed) plugin.Config.Save();
        }
    }

    public static void SaveEntry(string id, KeyCode key)
    {
        Saved[id] = key.ToString();
        WriteFile();
    }

    public static void RemoveEntry(string id)
    {
        if (Saved.Remove(id)) WriteFile();
    }

    public static void ClearAll()
    {
        Saved.Clear();
        WriteFile();
    }

    private static void WriteFile()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(Saved, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch { }
    }
}

public class KeybindOverlay : MonoBehaviour
{
    public KeybindOverlay(IntPtr ptr) : base(ptr) { }

    private static bool _visibleStatic = false;
    private static Rect _windowRectStatic = new(360, 140, 420, 340);
    private bool _visible = false;
    private Rect _windowRect = new(360, 140, 420, 340);
    private bool _styled;
    private Vector2 _scrollPos;
    private readonly List<KeybindItem> _items = new();
    private int _listeningIndex = -1;

    public static bool IsMouseOverWindow(Vector2 screenPointer)
    {
        if (!_visibleStatic) return false;
        var guiPos = new Vector2(screenPointer.x, Screen.height - screenPointer.y);
        return _windowRectStatic.Contains(guiPos);
    }

    private static Texture2D MakeTex(Color col)
    {
        var tex = new Texture2D(1, 1);
        tex.SetPixel(0, 0, col);
        tex.Apply();
        tex.hideFlags = HideFlags.HideAndDontSave;
        return tex;
    }

    private void EnsureStyles()
    {
        if (_styled) return;
        _styled = true;

        var winBg = MakeTex(new Color(0.08f, 0.08f, 0.10f, 0.92f));
        GUI.skin.window.normal.background = winBg;
        GUI.skin.window.onNormal.background = winBg;
        GUI.skin.window.normal.textColor = new Color(0.88f, 0.76f, 0.48f, 1f);

        GUI.skin.button.normal.background = MakeTex(new Color(0.16f, 0.16f, 0.20f, 0.95f));
        GUI.skin.button.hover.background = MakeTex(new Color(0.24f, 0.22f, 0.18f, 1f));
        GUI.skin.button.active.background = MakeTex(new Color(0.30f, 0.26f, 0.16f, 1f));
        GUI.skin.button.normal.textColor = new Color(0.92f, 0.88f, 0.78f, 1f);
        GUI.skin.button.hover.textColor = new Color(1f, 0.90f, 0.60f, 1f);

        GUI.skin.label.normal.textColor = new Color(0.90f, 0.89f, 0.86f, 1f);
    }

    private void RefreshKeybinds()
    {
        _items.Clear();
        foreach (var kv in IL2CPPChainloader.Instance.Plugins)
        {
            var info = kv.Value;
            if (info?.Instance is not BasePlugin plugin || plugin.Config == null) continue;

            foreach (var entryKv in plugin.Config)
            {
                if (entryKv.Value is ConfigEntry<KeyCode> keyEntry)
                {
                    _items.Add(new KeybindItem
                    {
                        Id = $"{info.Metadata.GUID}|{entryKv.Key.Section}|{entryKv.Key.Key}",
                        ModName = info.Metadata.Name,
                        Label = entryKv.Key.Key,
                        Entry = keyEntry,
                        Config = plugin.Config
                    });
                }
            }
        }
    }

    private void OnGUI()
    {
        var e = Event.current;
        if (e != null && e.type == EventType.KeyDown && e.keyCode != KeyCode.None)
        {
            if (_visible && _listeningIndex >= 0 && _listeningIndex < _items.Count)
            {
                if (e.keyCode != KeyCode.Escape)
                {
                    var item = _items[_listeningIndex];
                    item.Entry.Value = e.keyCode;
                    item.Config.Save();
                    KeybindStore.SaveEntry(item.Id, e.keyCode);
                }
                _listeningIndex = -1;
                e.Use();
                return;
            }

            if (e.keyCode == Plugin.ToggleKey.Value)
            {
                _visible = !_visible;
                _listeningIndex = -1;
                if (_visible) RefreshKeybinds();
                e.Use();
            }
        }

        _visibleStatic = _visible;
        _windowRectStatic = _windowRect;
        if (!_visible) return;

        EnsureStyles();
        _windowRect = GUI.Window(84923, _windowRect, (GUI.WindowFunction)DrawWindow, "Atalhos dos Mods (F1)");
    }

    private void DrawWindow(int id)
    {
        if (GUI.Button(new Rect(_windowRect.width - 26, 2, 22, 18), "X"))
        {
            _visible = false;
            _listeningIndex = -1;
        }

        if (GUI.Button(new Rect(12, 26, 110, 22), "Recarregar"))
        {
            RefreshKeybinds();
            _listeningIndex = -1;
        }
        if (GUI.Button(new Rect(128, 26, 130, 22), "Restaurar Todos"))
        {
            foreach (var item in _items)
            {
                item.Entry.Value = (KeyCode)item.Entry.DefaultValue;
                item.Config.Save();
            }
            KeybindStore.ClearAll();
            _listeningIndex = -1;
        }

        float viewH = _windowRect.height - 86;
        float contentH = Math.Max(viewH, _items.Count * 28 + 6);
        _scrollPos = GUI.BeginScrollView(
            new Rect(12, 54, _windowRect.width - 24, viewH),
            _scrollPos,
            new Rect(0, 0, _windowRect.width - 44, contentH));

        for (int i = 0; i < _items.Count; i++)
        {
            var item = _items[i];
            float rowY = i * 28;
            GUI.Label(new Rect(0, rowY + 2, 210, 22), $"[{item.ModName}] {item.Label}");

            string btnText = _listeningIndex == i ? "Pressione..." : item.Entry.Value.ToString();
            if (GUI.Button(new Rect(214, rowY, 96, 24), btnText))
            {
                _listeningIndex = i;
            }
            if (GUI.Button(new Rect(314, rowY, 58, 24), "Padrão"))
            {
                item.Entry.Value = (KeyCode)item.Entry.DefaultValue;
                item.Config.Save();
                KeybindStore.RemoveEntry(item.Id);
                if (_listeningIndex == i) _listeningIndex = -1;
            }
        }

        GUI.EndScrollView();

        GUI.Label(new Rect(_windowRect.width - 82, _windowRect.height - 24, 74, 20), "by: Yiegall");
        GUI.DragWindow(new Rect(0, 0, _windowRect.width - 30, 24));
    }
}
