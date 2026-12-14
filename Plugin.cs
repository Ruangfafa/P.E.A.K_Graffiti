using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using BepInEx;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;
using UnityEngine.UI;
using Object = UnityEngine.Object;

namespace PeakGraffiti;

[BepInPlugin(Id, "P.E.A.K_Graffiti", "0.1.0")]
[HarmonyPatch]
public sealed class Plugin : BaseUnityPlugin
{
    private const string Id = "ruangfafa.peakgraffiti";
    private static readonly FieldInfo Page = AccessTools.Field(typeof(EmoteWheel), "page");
    private static Plugin instance;
    private readonly Harmony harmony = new Harmony(Id);
    private ConfigEntry<KeyCode> key;
    private ConfigEntry<float> hold, size, range;
    private string folder;
    private float pressed;
    private bool waiting;
    private EmoteWheel wheel;
    private Character owner;
    private int savedPage, savedPages, hovered = -1;
    private string[] files;
    private Texture2D plus;
    private readonly List<Media> cache = new();
    private readonly List<Spray> sprays = new();
    private readonly Media[] slots = new Media[7];
    private readonly RawImage[] icons = new RawImage[8];
    private readonly List<Media> keep = new();
    private string hint;
    private float hintUntil;

    private void Awake()
    {
        instance = this;
        key = Config.Bind("Input", "Key", KeyCode.G, "长按打开喷漆轮盘");
        hold = Config.Bind("Input", "HoldSeconds", .25f,
            new ConfigDescription("长按时长（秒）", new AcceptableValueRange<float>(0, 2)));
        size = Config.Bind("Spray", "Size", 1.2f,
            new ConfigDescription("喷漆长边（米）", new AcceptableValueRange<float>(.1f, 4)));
        range = Config.Bind("Spray", "Distance", 6f,
            new ConfigDescription("最远距离（米）", new AcceptableValueRange<float>(1, 20)));
        folder = Path.Combine(Paths.ConfigPath, "P.E.A.K_Graffiti");
        Directory.CreateDirectory(folder);
        plus = new Texture2D(96, 96, TextureFormat.RGBA32, false);
        for (int y = 0; y < 96; y++)
        for (int x = 0; x < 96; x++)
        {
            float a = Mathf.Abs(x - 47.5f), b = Mathf.Abs(y - 47.5f);
            plus.SetPixel(x, y, Mathf.Min(a,b) < 6 && Mathf.Max(a,b) < 34 ? Color.white : Color.clear);
        }
        plus.Apply(false, true);
        harmony.PatchAll(typeof(Plugin));
        Logger.LogInfo("Graffiti folder: " + folder);
    }

    [HarmonyPrefix, HarmonyPatch(typeof(GUIManager), "UpdateEmoteWheel")]
    private static bool HandleInput(GUIManager __instance)
    {
        if (!instance || !instance.isActiveAndEnabled) return true;
        try { return instance.InputFrame(__instance); }
        catch (Exception e)
        {
            instance.Logger.LogError(e);
            instance.Close();
            return true;
        }
    }

    // Let the game manage cursor capture, movement and hotbar blocking via its own wheel.
    private bool InputFrame(GUIManager gui)
    {
        var local = Character.localCharacter;
        bool allowed = Application.isFocused && !gui.windowBlockingInput && !local.data.dead &&
                       !local.data.isClimbing && !local.refs.stats.won;
        if (wheel)
        {
            if (!allowed || owner != local || !wheel.gameObject.activeInHierarchy ||
                Input.GetKeyDown(KeyCode.Escape) || Input.GetMouseButtonDown(1))
            {
                Close();
                return false;
            }
            if (!Input.GetKey(key.Value) || (hovered >= 0 && Input.GetMouseButtonDown(0)))
            {
                int slot = hovered;
                var selected = slot >= 0 && slot < slots.Length ? slots[slot] : null;
                Close();
                if (slot == 7)
                {
                    Directory.CreateDirectory(folder);
                    System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(folder)
                        { UseShellExecute = true });
                }
                else if (selected != null)
                {
                    if (!selected.Texture) Notify(selected.Failed ? "Cannot load file" : "Loading...");
                    else
                    {
                        var spray = Spray.Place(selected, range.Value, size.Value);
                        if (spray == null) Notify("Aim at a closer surface");
                        else
                        {
                            sprays.Add(spray);
                            if (sprays.Count > 12) { sprays[0].Dispose(); sprays.RemoveAt(0); }
                        }
                    }
                }
            }
            return false;
        }

        if (!allowed || gui.wheelActive || !Input.GetKey(key.Value))
        {
            waiting = false;
            return true;
        }
        if (Input.GetKeyDown(key.Value)) { pressed = Time.unscaledTime; waiting = true; }
        if (!waiting || Time.unscaledTime - pressed < hold.Value) return true;
        waiting = false;
        Directory.CreateDirectory(folder);
        files = Directory.GetFiles(folder)
            .Where(path => Path.GetExtension(path).ToLowerInvariant() is ".png" or ".apng" or ".gif" or ".mp4")
            .OrderBy(path => path, StringComparer.OrdinalIgnoreCase).ToArray();
        var native = gui.emoteWheel.GetComponentInChildren<EmoteWheel>(true);
        if (!native || native.slices.Length != 8) return true;
        savedPage = (int)Page.GetValue(native);
        savedPages = native.pages;
        wheel = native;
        owner = local;
        wheel.pages = Math.Max(1, (files.Length + 6) / 7);
        Page.SetValue(wheel, 0);
        owner.data.usingEmoteWheel = true;
        gui.emoteWheel.SetActive(true);
        return false;
    }

    [HarmonyPrefix, HarmonyPatch(typeof(EmoteWheel), nameof(EmoteWheel.InitWheel))]
    private static bool Populate(EmoteWheel __instance)
    {
        if (!instance || instance.wheel != __instance) return true;
        try { instance.ShowPage((int)Page.GetValue(__instance)); }
        catch (Exception e)
        {
            instance.Logger.LogError(e);
            instance.Close();
        }
        return false;
    }

    private void ShowPage(int page)
    {
        int previous = hovered;
        hovered = -1;
        wheel.selectedEmoteName.text = "";
        wheel.prevButton.gameObject.SetActive(page > 0);
        wheel.nextButton.gameObject.SetActive(page + 1 < wheel.pages);
        Array.Clear(slots, 0, slots.Length);
        for (int i = 0; i < icons.Length; ++i)
        {
            var slice = wheel.slices[i];
            slice.Init(null, wheel);
            if (!icons[i])
            {
                var go = new GameObject("Graffiti preview", typeof(RectTransform), typeof(RawImage));
                go.transform.SetParent(slice.image.transform, false);
                icons[i] = go.GetComponent<RawImage>();
                icons[i].raycastTarget = false;
            }
            icons[i].enabled = false;
            if (i == 7) { slice.button.interactable = true; DrawIcon(i, plus); continue; }
            int file = page * slots.Length + i;
            if (file >= files.Length) continue;
            string path = files[file];
            long stamp = File.GetLastWriteTimeUtc(path).Ticks;
            var media = cache.Find(m => m.Path == path && m.Stamp == stamp && !m.Failed);
            if (media == null)
            {
                media = new Media(path, stamp, transform, message => Logger.LogWarning(message));
                cache.Add(media);
            }
            slots[i] = media;
            slice.button.interactable = true;
        }
        // Scrolling does not send another pointer enter when the cursor stays still.
        if (previous >= 0 && wheel.slices[previous].button.interactable) hovered = previous;
    }

    private void DrawIcon(int i, Texture texture)
    {
        var icon = icons[i];
        float aspect = (float)texture.width / texture.height;
        var extent = new Vector2(Mathf.Min(1, aspect), Mathf.Min(1, 1 / aspect)) * .5f;
        var center = Vector2.one * .5f;
        icon.rectTransform.anchorMin = center - extent;
        icon.rectTransform.anchorMax = center + extent;
        icon.rectTransform.offsetMin = icon.rectTransform.offsetMax = Vector2.zero;
        icon.texture = texture;
        icon.enabled = true;
    }

    [HarmonyPrefix, HarmonyPatch(typeof(EmoteWheelSlice), nameof(EmoteWheelSlice.Hover))]
    private static bool Hover(EmoteWheelSlice __instance)
    {
        if (!instance || !instance.wheel) return true;
        int i = Array.IndexOf(instance.wheel.slices, __instance);
        if (i < 0) return true;
        instance.hovered = __instance.button.interactable ? i : -1;
        return false;
    }

    [HarmonyPrefix, HarmonyPatch(typeof(EmoteWheelSlice), nameof(EmoteWheelSlice.Dehover))]
    private static bool Leave(EmoteWheelSlice __instance)
    {
        if (!instance || !instance.wheel) return true;
        if (instance.hovered >= 0 && instance.wheel.slices[instance.hovered] == __instance)
            instance.hovered = -1;
        return false;
    }

    [HarmonyPrefix, HarmonyPatch(typeof(EmoteWheel), nameof(EmoteWheel.Choose))]
    private static bool AllowEmote(EmoteWheel __instance) => !instance || instance.wheel != __instance;

    private void Close()
    {
        waiting = false;
        if (wheel)
        {
            var gui = GUIManager.instance;
            if (gui && wheel.transform.IsChildOf(gui.emoteWheel.transform)) gui.emoteWheel.SetActive(false);
            else wheel.gameObject.SetActive(false);
            Page.SetValue(wheel, savedPage);
            wheel.pages = savedPages;
            wheel.selectedEmoteName.text = "";
        }
        if (owner) owner.data.usingEmoteWheel = false;
        owner = null;
        wheel = null;
        hovered = -1;
        foreach (var icon in icons)
            if (icon) { icon.enabled = false; icon.texture = null; }
        Array.Clear(slots, 0, slots.Length);
    }

    private void LateUpdate()
    {
        if (!ReferenceEquals(owner, null) &&
            (!owner || !wheel || owner != Character.localCharacter || !Application.isFocused)) Close();
        keep.Clear();
        for (int i = sprays.Count - 1; i >= 0; i--)
            if (!sprays[i].Alive) { sprays[i].Dispose(); sprays.RemoveAt(i); }
            else keep.Add(sprays[i].Media);
        for (int i = cache.Count - 1; i >= 0; i--)
        {
            var media = cache[i];
            if (Array.IndexOf(slots, media) < 0 && !keep.Contains(media))
            {
                media.Dispose();
                cache.RemoveAt(i);
            }
            else media.Tick();
        }
        if (!wheel) return;
        for (int i = 0; i < slots.Length; i++)
            if (slots[i]?.Texture && !icons[i].enabled) DrawIcon(i, slots[i].Texture);
        string label = "";
        if (hovered == 7) label = "+  Open folder";
        else if (hovered >= 0 && slots[hovered] is Media media)
        {
            string name = Path.GetFileName(media.Path);
            if (name.Length > 20) name = name.Substring(0, 17) + "...";
            label = media.Failed ? "Cannot load file" : media.Texture ? name : "Loading...";
        }
        wheel.selectedEmoteName.text = label;
    }

    private void Notify(string message)
    {
        hint = message;
        hintUntil = Time.unscaledTime + 2;
    }

    private void OnGUI()
    {
        if (Time.unscaledTime < hintUntil)
            GUI.Box(new Rect(Screen.width / 2 - 115, Screen.height * .65f, 230, 30), hint);
    }

    private void OnDisable() => Close();

    private void OnDestroy()
    {
        harmony.UnpatchSelf();
        foreach (var spray in sprays) spray.Dispose();
        foreach (var media in cache) media.Dispose();
        foreach (var icon in icons) if (icon) Object.Destroy(icon.gameObject);
        Object.Destroy(plus);
        instance = null;
    }
}

