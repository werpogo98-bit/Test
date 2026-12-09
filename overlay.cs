using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using WinTimer = System.Windows.Forms.Timer;

/// <summary>
/// Persists user toggle preferences in overlay.cfg alongside the executable.
/// </summary>
public static class Settings
{
    public static bool  Overlay       = true;
    public static bool  HeroNames     = true;
    public static bool  Dist          = true;
    public static bool  AimEnabled    = false;
    public static int   AimKey        = 0x02;
    public static float FovPx         = 220f;
    public static float AimSmooth     = 0.35f;
    public static float AimMaxStep    = 45f;
    public static bool  AutoParry               = false;
    public static int   ParryKey                = 0x46;
    public static float ParryDelayMs            = 0f;
    public static float ParryDelayJitterMs      = 35f;
    public static float ParryMaxDist            = 700f;
    public static float ParryMaxAngleDeg        = 60f;
    public static bool  ParryLightAttack        = true;
    public static float LightParryDelayMs       = 15f;
    public static float LightParryDelayJitterMs = 15f;
    public static float LightParryMaxDist       = 260f;
    public static float LightParryMaxAngleDeg   = 45f;

    public const int FakeMeleeTypeItem    = 0;
    public const int FakeMeleeTypeAbility = 1;
    public const int FakeMeleeTypeCamera  = 2;
    public const int MaxFakeMeleeKeys     = 4;

    public static bool      FakeMeleeEnabled         = true;
    public static int       FakeMeleeType            = FakeMeleeTypeItem;
    public static List<int> FakeMeleeItemKeys        = new List<int>();
    public static float     FakeMeleeItemDelayMs     = 120f;
    public static float     FakeMeleeItemRandomMs    = 30f;
    public static List<int> FakeMeleeAbilityKeys     = new List<int>();
    public static float     FakeMeleeAbilityDelayMs  = 120f;
    public static float     FakeMeleeAbilityRandomMs = 30f;
    public static float     FakeMeleeCameraSharpness = 50f;
    public static float     FakeMeleeCameraTilt      = 45f;
    public static float     FakeMeleeCameraDelayMs   = 120f;
    public static bool      MeleeLogging             = false;
    public static bool      ActiveItemsOverlay       = true;
    public static bool      AbilitiesOverlay         = true;
    public static bool      MiscMapHack              = false;
    public static bool      MiscCameraFovEnabled     = false;
    public static float     MiscCameraFov            = 90f;
    public static bool      MiscCameraDistEnabled    = false;
    public static float     MiscCameraDist           = 100f;
    public static bool      MiscSpectators           = false;
    public static bool      MiscSpinbot              = false;
    public static bool      MiscCasino               = false;
    public static bool      MiscLeaderboard          = false;
    public static bool      MiscTimings              = false;
    public static bool      MiscSpeedometer          = false;
    public static int   MinimapWidth        = 240;
    public static int   MinimapHeight       = 240;
    public static int   MinimapMarginRight  = 20;
    public static int   MinimapMarginBottom = 20;
    public static float MinimapWorldMinX    = -10000f;
    public static float MinimapWorldMaxX    = 10000f;
    public static float MinimapWorldMinY    = -10000f;
    public static float MinimapWorldMaxY    = 10000f;
    public static bool  MinimapInvertY      = true;

    public const int TabCount = 4; // 0 = Aim, 1 = VH, 2 = Combat, 3 = Misc
    public static int ActiveTab = 0;

    public static int Version;

    public static int ClampTab(int tab)
    {
        return (tab < 0 || tab >= TabCount) ? 0 : tab;
    }

    private static bool TryParseTab(string raw, out int tab)
    {
        tab = 0;
        if (string.IsNullOrEmpty(raw)) return false;
        string s = raw.Trim();
        if (int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out tab))
            return tab >= 0 && tab < TabCount;
        if (string.Equals(s, "aim", StringComparison.OrdinalIgnoreCase)) { tab = 0; return true; }
        if (string.Equals(s, "vh", StringComparison.OrdinalIgnoreCase)) { tab = 1; return true; }
        if (string.Equals(s, "combat", StringComparison.OrdinalIgnoreCase)) { tab = 2; return true; }
        if (string.Equals(s, "misc", StringComparison.OrdinalIgnoreCase)) { tab = 3; return true; }
        return false;
    }

    private static readonly object FileLock = new object();
    private static readonly string CfgPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "overlay.cfg");

    public static void MarkChanged()
    {
        Interlocked.Increment(ref Version);
    }

    public static void Load()
    {
        lock (FileLock)
        {
            try
            {
                if (!File.Exists(CfgPath)) return;
                foreach (string raw in File.ReadAllLines(CfgPath))
                {
                    string[] p = raw.Split('=');
                    if (p.Length != 2) continue;
                    string key = p[0].Trim().ToLowerInvariant();
                    string val = p[1].Trim();
                    bool v = val == "1";
                    switch (key)
                    {
                        case "overlay": Overlay = v; break;
                        case "heronames":
                        case "names": HeroNames = v; break;
                        case "dist": Dist = v; break;
                        case "aimenabled": AimEnabled = v; break;
                        case "aimkey":
                            int vk;
                            if (TryParseKey(val, out vk)) AimKey = vk;
                            break;
                        case "fovpx":
                            float fov;
                            if (TryParseFloat(val, out fov) && fov >= 1f && fov <= 2000f) FovPx = fov;
                            break;
                        case "aimsmooth":
                            float sm;
                            if (TryParseFloat(val, out sm) && sm >= 0.01f && sm <= 1f) AimSmooth = sm;
                            break;
                        case "autoparry":
                        case "parryenabled": AutoParry = v; break;
                        case "parrykey":
                            int pvk;
                            if (TryParseKey(val, out pvk)) ParryKey = pvk;
                            break;
                        case "parrydelayms":
                        case "parrydelay":
                            float pdelay;
                            if (TryParseFloat(val, out pdelay) && pdelay >= 0f && pdelay <= 2000f) ParryDelayMs = pdelay;
                            break;
                        case "parrydelayjitterms":
                        case "parrydelayjitter":
                        case "parryjitter":
                            float pjitter;
                            if (TryParseFloat(val, out pjitter) && pjitter >= 0f && pjitter <= 1000f) ParryDelayJitterMs = pjitter;
                            break;
                        case "parrymaxdist":
                        case "parrydist":
                            float pdist;
                            if (TryParseFloat(val, out pdist) && pdist >= 50f && pdist <= 3000f)
                                ParryMaxDist = ClampFloat(pdist, 50f, 1500f);
                            break;
                        case "parrymaxangle":
                        case "parryangle":
                            float pangle;
                            if (TryParseFloat(val, out pangle) && pangle >= 0f && pangle <= 360f) ParryMaxAngleDeg = pangle;
                            break;
                        case "parrylightattack":
                        case "parrylight":
                            ParryLightAttack = v;
                            break;
                        case "lightparrydelayms":
                        case "lightparrydelay":
                            float lpdelay;
                            if (TryParseFloat(val, out lpdelay) && lpdelay >= 0f && lpdelay <= 1000f) LightParryDelayMs = lpdelay;
                            break;
                        case "lightparrydelayjitterms":
                        case "lightparrydelayjitter":
                        case "lightparryjitter":
                            float lpjitter;
                            if (TryParseFloat(val, out lpjitter) && lpjitter >= 0f && lpjitter <= 1000f) LightParryDelayJitterMs = lpjitter;
                            break;
                        case "lightparrymaxdist":
                        case "lightparrydist":
                            float lpdist;
                            if (TryParseFloat(val, out lpdist) && lpdist >= 50f && lpdist <= 3000f) LightParryMaxDist = lpdist;
                            break;
                        case "lightparrymaxangle":
                        case "lightparryangle":
                            float lpangle;
                            if (TryParseFloat(val, out lpangle) && lpangle >= 0f && lpangle <= 360f) LightParryMaxAngleDeg = lpangle;
                            break;
                        case "fakemelee":
                        case "fakemeleeenabled":
                            FakeMeleeEnabled = v;
                            break;
                        case "fakemeleetype":
                            int fmt;
                            if (TryParseFakeMeleeType(val, out fmt)) FakeMeleeType = fmt;
                            break;
                        case "fakemeleeitemkeys":
                            FakeMeleeItemKeys = ParseKeyList(val);
                            break;
                        case "fakemeleeitemdelayms":
                            float fmid;
                            if (TryParseFloat(val, out fmid) && fmid >= 0f && fmid <= 1000f) FakeMeleeItemDelayMs = fmid;
                            break;
                        case "fakemeleeitemrandomms":
                            float fmir;
                            if (TryParseFloat(val, out fmir) && fmir >= 0f && fmir <= 500f) FakeMeleeItemRandomMs = fmir;
                            break;
                        case "fakemeleeabilitykeys":
                            FakeMeleeAbilityKeys = ParseKeyList(val);
                            break;
                        case "fakemeleeabilitydelayms":
                            float fmad;
                            if (TryParseFloat(val, out fmad) && fmad >= 0f && fmad <= 1000f) FakeMeleeAbilityDelayMs = fmad;
                            break;
                        case "fakemeleeabilityrandomms":
                            float fmar;
                            if (TryParseFloat(val, out fmar) && fmar >= 0f && fmar <= 500f) FakeMeleeAbilityRandomMs = fmar;
                            break;
                        case "fakemeleecamerasharpness":
                            float fmcs;
                            if (TryParseFloat(val, out fmcs) && fmcs >= 1f && fmcs <= 100f) FakeMeleeCameraSharpness = fmcs;
                            break;
                        case "fakemeleecameratilt":
                            float fmct;
                            if (TryParseFloat(val, out fmct) && fmct >= 0f && fmct <= 180f) FakeMeleeCameraTilt = fmct;
                            break;
                        case "fakemeleecameradelayms":
                            float fmcd;
                            if (TryParseFloat(val, out fmcd) && fmcd >= 0f && fmcd <= 1000f) FakeMeleeCameraDelayMs = fmcd;
                            break;
                        case "activeitems":
                        case "activeitemsoverlay":
                            ActiveItemsOverlay = v;
                            break;
                        case "abilities":
                        case "abilitiesoverlay":
                            AbilitiesOverlay = v;
                            break;
                        case "miscmaphack":
                            MiscMapHack = v;
                            break;
                        case "misccamerafovenabled":
                            MiscCameraFovEnabled = v;
                            break;
                        case "misccamerafov":
                            float mcfov;
                            if (TryParseFloat(val, out mcfov) && mcfov >= 60f && mcfov <= 140f) MiscCameraFov = mcfov;
                            break;
                        case "misccameradistenabled":
                            MiscCameraDistEnabled = v;
                            break;
                        case "misccameradist":
                            float mcdist;
                            if (TryParseFloat(val, out mcdist) && mcdist >= 50f && mcdist <= 300f) MiscCameraDist = mcdist;
                            break;
                        case "miscspectators":
                            MiscSpectators = v;
                            break;
                        case "miscspinbot":
                            MiscSpinbot = v;
                            break;
                        case "misccasino":
                            MiscCasino = v;
                            break;
                        case "miscleaderboard":
                            MiscLeaderboard = v;
                            break;
                        case "misctimings":
                            MiscTimings = v;
                            break;
                        case "miscspeedometer":
                            MiscSpeedometer = v;
                            break;
                        case "minimapwidth":
                            int mw;
                            if (int.TryParse(val, NumberStyles.Integer, CultureInfo.InvariantCulture, out mw) && mw >= 64 && mw <= 1024) MinimapWidth = mw;
                            break;
                        case "minimapheight":
                            int mh;
                            if (int.TryParse(val, NumberStyles.Integer, CultureInfo.InvariantCulture, out mh) && mh >= 64 && mh <= 1024) MinimapHeight = mh;
                            break;
                        case "minimapmarginright":
                            int mr;
                            if (int.TryParse(val, NumberStyles.Integer, CultureInfo.InvariantCulture, out mr) && mr >= 0 && mr <= 2000) MinimapMarginRight = mr;
                            break;
                        case "minimapmarginbottom":
                            int mb;
                            if (int.TryParse(val, NumberStyles.Integer, CultureInfo.InvariantCulture, out mb) && mb >= 0 && mb <= 2000) MinimapMarginBottom = mb;
                            break;
                        case "minimapworldminx":
                            float wminx;
                            if (TryParseFloat(val, out wminx)) MinimapWorldMinX = wminx;
                            break;
                        case "minimapworldmaxx":
                            float wmaxx;
                            if (TryParseFloat(val, out wmaxx)) MinimapWorldMaxX = wmaxx;
                            break;
                        case "minimapworldminy":
                            float wminy;
                            if (TryParseFloat(val, out wminy)) MinimapWorldMinY = wminy;
                            break;
                        case "minimapworldmaxy":
                            float wmaxy;
                            if (TryParseFloat(val, out wmaxy)) MinimapWorldMaxY = wmaxy;
                            break;
                        case "minimapinverty":
                            MinimapInvertY = v;
                            break;
                        case "meleelog":
                        case "meleelogging":
                            MeleeLogging = v;
                            break;
                        case "activetab":
                        case "tab":
                            int tabIdx;
                            if (TryParseTab(val, out tabIdx)) ActiveTab = tabIdx;
                            break;
                    }
                }
            }
            catch { }
        }
        MarkChanged();
    }

    public static void Save()
    {
        MarkChanged();
        lock (FileLock)
        {
            try
            {
                File.WriteAllLines(CfgPath, new string[]
                {
                    "overlay=" + (Overlay ? "1" : "0"),
                    "heronames=" + (HeroNames ? "1" : "0"),
                    "dist=" + (Dist ? "1" : "0"),
                    "aimenabled=" + (AimEnabled ? "1" : "0"),
                    "aimkey=0x" + AimKey.ToString("X2", CultureInfo.InvariantCulture),
                    "fovpx=" + FovPx.ToString("0.##", CultureInfo.InvariantCulture),
                    "aimsmooth=" + AimSmooth.ToString("0.##", CultureInfo.InvariantCulture),
                    "autoparry=" + (AutoParry ? "1" : "0"),
                    "parrykey=0x" + ParryKey.ToString("X2", CultureInfo.InvariantCulture),
                    "parrydelayms=" + ParryDelayMs.ToString("0.##", CultureInfo.InvariantCulture),
                    "parrydelayjitterms=" + ParryDelayJitterMs.ToString("0.##", CultureInfo.InvariantCulture),
                    "parrymaxdist=" + ParryMaxDist.ToString("0.##", CultureInfo.InvariantCulture),
                    "parrymaxangle=" + ParryMaxAngleDeg.ToString("0.##", CultureInfo.InvariantCulture),
                    "parrylightattack=" + (ParryLightAttack ? "1" : "0"),
                    "lightparrydelayms=" + LightParryDelayMs.ToString("0.##", CultureInfo.InvariantCulture),
                    "lightparrydelayjitterms=" + LightParryDelayJitterMs.ToString("0.##", CultureInfo.InvariantCulture),
                    "lightparrymaxdist=" + LightParryMaxDist.ToString("0.##", CultureInfo.InvariantCulture),
                    "lightparrymaxangle=" + LightParryMaxAngleDeg.ToString("0.##", CultureInfo.InvariantCulture),
                    "fakemelee=" + (FakeMeleeEnabled ? "1" : "0"),
                    "fakemeleetype=" + FormatFakeMeleeType(FakeMeleeType),
                    "fakemeleeitemkeys=" + FormatKeyList(FakeMeleeItemKeys),
                    "fakemeleeitemdelayms=" + FakeMeleeItemDelayMs.ToString("0.##", CultureInfo.InvariantCulture),
                    "fakemeleeitemrandomms=" + FakeMeleeItemRandomMs.ToString("0.##", CultureInfo.InvariantCulture),
                    "fakemeleeabilitykeys=" + FormatKeyList(FakeMeleeAbilityKeys),
                    "fakemeleeabilitydelayms=" + FakeMeleeAbilityDelayMs.ToString("0.##", CultureInfo.InvariantCulture),
                    "fakemeleeabilityrandomms=" + FakeMeleeAbilityRandomMs.ToString("0.##", CultureInfo.InvariantCulture),
                    "fakemeleecamerasharpness=" + FakeMeleeCameraSharpness.ToString("0.##", CultureInfo.InvariantCulture),
                    "fakemeleecameratilt=" + FakeMeleeCameraTilt.ToString("0.##", CultureInfo.InvariantCulture),
                    "fakemeleecameradelayms=" + FakeMeleeCameraDelayMs.ToString("0.##", CultureInfo.InvariantCulture),
                    "meleelog=" + (MeleeLogging ? "1" : "0"),
                    "activeitems=" + (ActiveItemsOverlay ? "1" : "0"),
                    "abilities=" + (AbilitiesOverlay ? "1" : "0"),
                    "miscmaphack=" + (MiscMapHack ? "1" : "0"),
                    "misccamerafovenabled=" + (MiscCameraFovEnabled ? "1" : "0"),
                    "misccamerafov=" + MiscCameraFov.ToString("0.##", CultureInfo.InvariantCulture),
                    "misccameradistenabled=" + (MiscCameraDistEnabled ? "1" : "0"),
                    "misccameradist=" + MiscCameraDist.ToString("0.##", CultureInfo.InvariantCulture),
                    "miscspectators=" + (MiscSpectators ? "1" : "0"),
                    "miscspinbot=" + (MiscSpinbot ? "1" : "0"),
                    "misccasino=" + (MiscCasino ? "1" : "0"),
                    "miscleaderboard=" + (MiscLeaderboard ? "1" : "0"),
                    "misctimings=" + (MiscTimings ? "1" : "0"),
                    "miscspeedometer=" + (MiscSpeedometer ? "1" : "0"),
                    "minimapwidth=" + MinimapWidth.ToString(CultureInfo.InvariantCulture),
                    "minimapheight=" + MinimapHeight.ToString(CultureInfo.InvariantCulture),
                    "minimapmarginright=" + MinimapMarginRight.ToString(CultureInfo.InvariantCulture),
                    "minimapmarginbottom=" + MinimapMarginBottom.ToString(CultureInfo.InvariantCulture),
                    "minimapworldminx=" + MinimapWorldMinX.ToString("0.##", CultureInfo.InvariantCulture),
                    "minimapworldmaxx=" + MinimapWorldMaxX.ToString("0.##", CultureInfo.InvariantCulture),
                    "minimapworldminy=" + MinimapWorldMinY.ToString("0.##", CultureInfo.InvariantCulture),
                    "minimapworldmaxy=" + MinimapWorldMaxY.ToString("0.##", CultureInfo.InvariantCulture),
                    "minimapinverty=" + (MinimapInvertY ? "1" : "0"),
                    "activetab=" + ClampTab(ActiveTab).ToString(CultureInfo.InvariantCulture)
                });
            }
            catch { }
        }
    }

    public static float ClampFloat(float val, float min, float max)
    {
        if (val < min) return min;
        if (val > max) return max;
        return val;
    }

    public static int ClampFakeMeleeType(int t)
    {
        if (t < FakeMeleeTypeItem || t > FakeMeleeTypeCamera) return FakeMeleeTypeItem;
        return t;
    }

    public static bool TryParseFakeMeleeType(string raw, out int t)
    {
        t = FakeMeleeTypeItem;
        if (string.IsNullOrEmpty(raw)) return false;
        string s = raw.Trim();
        int idx;
        if (int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out idx))
            return idx >= FakeMeleeTypeItem && idx <= FakeMeleeTypeCamera && (t = idx) >= 0;
        if (string.Equals(s, "item", StringComparison.OrdinalIgnoreCase)) { t = FakeMeleeTypeItem; return true; }
        if (string.Equals(s, "ability", StringComparison.OrdinalIgnoreCase)) { t = FakeMeleeTypeAbility; return true; }
        if (string.Equals(s, "camera", StringComparison.OrdinalIgnoreCase)) { t = FakeMeleeTypeCamera; return true; }
        return false;
    }

    public static string FormatFakeMeleeType(int t)
    {
        switch (ClampFakeMeleeType(t))
        {
            case FakeMeleeTypeAbility: return "ability";
            case FakeMeleeTypeCamera:  return "camera";
            default:                   return "item";
        }
    }

    public static List<int> ParseKeyList(string raw)
    {
        List<int> list = new List<int>();
        if (string.IsNullOrEmpty(raw)) return list;
        string[] parts = raw.Split(',');
        for (int i = 0; i < parts.Length && list.Count < MaxFakeMeleeKeys; i++)
        {
            int vk;
            if (TryParseKey(parts[i], out vk) && !list.Contains(vk))
                list.Add(vk);
        }
        return list;
    }

    public static string FormatKeyList(List<int> keys)
    {
        if (keys == null || keys.Count == 0) return string.Empty;
        StringBuilder sb = new StringBuilder();
        int count = 0;
        for (int i = 0; i < keys.Count && count < MaxFakeMeleeKeys; i++)
        {
            int vk = keys[i];
            if (vk < 1 || vk > 254) continue;
            if (count > 0) sb.Append(',');
            sb.Append("0x").Append(vk.ToString("X2", CultureInfo.InvariantCulture));
            count++;
        }
        return sb.ToString();
    }

    public static string FormatVkLabel(int vk)
    {
        switch (vk)
        {
            case 0x01: return "LMB";
            case 0x02: return "RMB";
            case 0x04: return "MMB";
            case 0x05: return "X1";
            case 0x06: return "X2";
            case 0x08: return "Back";
            case 0x09: return "Tab";
            case 0x0D: return "Ent";
            case 0x10:
            case 0xA0:
            case 0xA1: return "Shift";
            case 0x11:
            case 0xA2:
            case 0xA3: return "Ctrl";
            case 0x12:
            case 0xA4:
            case 0xA5: return "Alt";
            case 0x14: return "Caps";
            case 0x20: return "Spc";
        }
        if ((vk >= '0' && vk <= '9') || (vk >= 'A' && vk <= 'Z'))
            return ((char)vk).ToString();
        if (vk >= 0x70 && vk <= 0x7B)
            return "F" + (vk - 0x70 + 1).ToString(CultureInfo.InvariantCulture);
        if (vk >= 0x60 && vk <= 0x69)
            return "N" + (vk - 0x60).ToString(CultureInfo.InvariantCulture);
        return "0x" + vk.ToString("X2", CultureInfo.InvariantCulture);
    }

    public static bool TryParseKey(string raw, out int vk)
    {
        vk = 0;
        if (string.IsNullOrEmpty(raw)) return false;
        string s = raw.Trim();
        bool ok;
        if (s.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
            ok = int.TryParse(s.Substring(2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out vk);
        else
            ok = int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out vk);

        if (!ok && s.Length == 1)
        {
            char c = char.ToUpperInvariant(s[0]);
            if ((c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9'))
            {
                vk = (int)c;
                ok = true;
            }
        }
        if (!ok)
        {
            try
            {
                Keys parsed = (Keys)Enum.Parse(typeof(Keys), s, true);
                if (Enum.IsDefined(typeof(Keys), parsed))
                {
                    vk = (int)parsed;
                    ok = true;
                }
            }
            catch { }
        }
        return ok && vk >= 1 && vk <= 254;
    }

    public static bool TryParseFloat(string raw, out float val)
    {
        val = 0f;
        if (string.IsNullOrEmpty(raw)) return false;
        string s = raw.Trim().Replace(',', '.');
        return float.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out val)
            && !float.IsNaN(val) && !float.IsInfinity(val);
    }
}

internal static class UiGfx
{
    public static GraphicsPath CreateRoundRect(RectangleF r, float radius)
    {
        float d = radius * 2f;
        GraphicsPath path = new GraphicsPath();
        path.AddArc(r.X, r.Y, d, d, 180, 90);
        path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }
}

/// <summary>
/// Custom dark-themed toggle switch row with optional hotkey badge.
/// </summary>
public sealed class ToggleOption : Control
{
    private bool isChecked;
    private bool hovered;
    private string hotkey = string.Empty;
    private readonly float dpiScale;
    private readonly bool isCategoryHeader;

    private static readonly Color BgHover = Color.FromArgb(37, 42, 54);
    private static readonly Color BgCategory = Color.FromArgb(31, 36, 47);
    private static readonly Color CategoryBorder = Color.FromArgb(48, 55, 72);
    private static readonly Color CategoryTitleOn = Color.FromArgb(118, 174, 255);
    private static readonly Color CategoryTitleOff = Color.FromArgb(148, 158, 180);
    private static readonly Color TrackOff = Color.FromArgb(56, 63, 79);
    private static readonly Color TrackOn = Color.FromArgb(74, 140, 255);
    private static readonly Color TrackOffDisabled = Color.FromArgb(40, 45, 56);
    private static readonly Color TrackOnDisabled = Color.FromArgb(46, 72, 118);
    private static readonly Color BadgeBg = Color.FromArgb(40, 46, 59);
    private static readonly Color BadgeBorder = Color.FromArgb(62, 70, 88);
    private static readonly Color BadgeText = Color.FromArgb(164, 175, 198);
    private static readonly Color BadgeBgDisabled = Color.FromArgb(32, 36, 46);
    private static readonly Color BadgeTextDisabled = Color.FromArgb(95, 103, 120);
    private static readonly Color TitleColor = Color.FromArgb(232, 236, 244);
    private static readonly Color TitleDisabled = Color.FromArgb(95, 103, 120);
    private static readonly Color KnobDisabled = Color.FromArgb(132, 140, 156);

    public event EventHandler CheckedChanged;

    public ToggleOption(string title, string hotkeyText, bool initialValue, float scale)
        : this(title, hotkeyText, initialValue, scale, false)
    {
    }

    public ToggleOption(string title, string hotkeyText, bool initialValue, float scale, bool categoryHeader)
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.UserPaint | ControlStyles.SupportsTransparentBackColor, true);
        dpiScale = scale > 0.5f ? scale : 1f;
        isCategoryHeader = categoryHeader;
        Text = title;
        hotkey = hotkeyText ?? string.Empty;
        isChecked = initialValue;
        Height = Sc(categoryHeader ? 30 : 32);
        Cursor = Cursors.Hand;
        Font = categoryHeader
            ? new Font("Segoe UI", 8.5f, FontStyle.Bold)
            : new Font("Segoe UI", 9.25f, FontStyle.Regular);
        BackColor = Color.Transparent;
    }

    private int Sc(int v) { return (int)Math.Round(v * dpiScale); }

    public bool Checked
    {
        get { return isChecked; }
        set
        {
            if (isChecked == value) return;
            isChecked = value;
            Invalidate();
            EventHandler handler = CheckedChanged;
            if (handler != null) handler(this, EventArgs.Empty);
        }
    }

    public void SetCheckedSilent(bool value)
    {
        if (isChecked == value) return;
        isChecked = value;
        Invalidate();
    }

    protected override void OnEnabledChanged(EventArgs e)
    {
        if (!Enabled) hovered = false;
        Cursor = Enabled ? Cursors.Hand : Cursors.Default;
        Invalidate();
        base.OnEnabledChanged(e);
    }

    protected override void OnMouseEnter(EventArgs e) { if (!Enabled) return; hovered = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { hovered = false; Invalidate(); base.OnMouseLeave(e); }
    protected override void OnClick(EventArgs e) { if (!Enabled) return; Checked = !Checked; base.OnClick(e); }

    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;

        bool enabled = Enabled;
        if (isCategoryHeader)
        {
            using (GraphicsPath catPath = UiGfx.CreateRoundRect(new RectangleF(0, 1, Width - 1, Height - 2), Sc(6)))
            using (SolidBrush catBrush = new SolidBrush((enabled && hovered) ? BgHover : BgCategory))
            using (Pen catPen = new Pen(isChecked ? Color.FromArgb(56, 78, 118) : CategoryBorder, 1f))
            {
                g.FillPath(catBrush, catPath);
                g.DrawPath(catPen, catPath);
            }
        }
        else if (enabled && hovered)
        {
            using (GraphicsPath rowPath = UiGfx.CreateRoundRect(new RectangleF(0, 1, Width - 1, Height - 2), Sc(6)))
            using (SolidBrush hoverBrush = new SolidBrush(BgHover))
            {
                g.FillPath(hoverBrush, rowPath);
            }
        }

        int switchW = Sc(34);
        int switchH = Sc(18);
        int switchX = Width - switchW - Sc(10);
        int switchY = (Height - switchH) / 2;

        int textRightLimit = switchX - Sc(8);
        if (!string.IsNullOrEmpty(hotkey))
        {
            using (Font hkFont = new Font("Consolas", 7.75f, FontStyle.Bold))
            {
                SizeF hkSize = g.MeasureString(hotkey, hkFont);
                int badgeW = (int)Math.Ceiling(hkSize.Width) + Sc(10);
                int badgeH = Sc(18);
                int badgeX = switchX - badgeW - Sc(8);
                int badgeY = (Height - badgeH) / 2;
                textRightLimit = badgeX - Sc(6);

                using (GraphicsPath badgePath = UiGfx.CreateRoundRect(new RectangleF(badgeX, badgeY, badgeW, badgeH), Sc(4)))
                using (SolidBrush bFill = new SolidBrush(enabled ? BadgeBg : BadgeBgDisabled))
                using (Pen bPen = new Pen(enabled ? BadgeBorder : TrackOffDisabled, 1f))
                using (SolidBrush bText = new SolidBrush(enabled ? BadgeText : BadgeTextDisabled))
                {
                    g.FillPath(bFill, badgePath);
                    g.DrawPath(bPen, badgePath);
                    using (StringFormat sf = new StringFormat())
                    {
                        sf.Alignment = StringAlignment.Center;
                        sf.LineAlignment = StringAlignment.Center;
                        g.DrawString(hotkey, hkFont, bText, new RectangleF(badgeX, badgeY, badgeW, badgeH), sf);
                    }
                }
            }
        }

        int leftPad = Sc(10);
        Color textColor = isCategoryHeader
            ? (enabled ? (isChecked ? CategoryTitleOn : CategoryTitleOff) : TitleDisabled)
            : (enabled ? TitleColor : TitleDisabled);
        using (SolidBrush tBrush = new SolidBrush(textColor))
        using (StringFormat lsf = new StringFormat())
        {
            lsf.Alignment = StringAlignment.Near;
            lsf.LineAlignment = StringAlignment.Center;
            lsf.Trimming = StringTrimming.EllipsisCharacter;
            lsf.FormatFlags = StringFormatFlags.NoWrap;
            g.DrawString(Text, Font, tBrush, new RectangleF(leftPad, 0, Math.Max(10, textRightLimit - leftPad), Height), lsf);
        }

        Color trackCol = enabled ? (isChecked ? TrackOn : TrackOff) : (isChecked ? TrackOnDisabled : TrackOffDisabled);
        using (GraphicsPath trackPath = UiGfx.CreateRoundRect(new RectangleF(switchX, switchY, switchW, switchH), switchH * 0.5f))
        using (SolidBrush trackBrush = new SolidBrush(trackCol))
        {
            g.FillPath(trackBrush, trackPath);
        }

        int inset = Sc(2);
        int knobSize = switchH - inset * 2;
        int knobX = isChecked ? (switchX + switchW - knobSize - inset) : (switchX + inset);
        int knobY = switchY + inset;
        using (SolidBrush knobBrush = new SolidBrush(enabled ? Color.White : KnobDisabled))
        {
            g.FillEllipse(knobBrush, knobX, knobY, knobSize, knobSize);
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing && Font != null) Font.Dispose();
        base.Dispose(disposing);
    }
}

/// <summary>
/// Smooth custom dark-themed slider row with live value readout and mouse/wheel/keyboard interaction.
/// </summary>
public sealed class SliderOption : Control
{
    private readonly float minVal;
    private readonly float maxVal;
    private readonly float stepVal;
    private readonly string unitSuffix;
    private readonly float dpiScale;
    private readonly Font valueFont;

    private float curVal;
    private bool hovered;
    private bool dragging;

    private static readonly Color BgHover = Color.FromArgb(37, 42, 54);
    private static readonly Color TrackOff = Color.FromArgb(56, 63, 79);
    private static readonly Color TrackOn = Color.FromArgb(74, 140, 255);
    private static readonly Color TrackOffDisabled = Color.FromArgb(40, 45, 56);
    private static readonly Color TrackOnDisabled = Color.FromArgb(48, 76, 124);
    private static readonly Color KnobHalo = Color.FromArgb(90, 74, 140, 255);
    private static readonly Color TitleColor = Color.FromArgb(232, 236, 244);
    private static readonly Color TitleDisabled = Color.FromArgb(95, 103, 120);
    private static readonly Color ValueColor = Color.FromArgb(148, 194, 255);
    private static readonly Color ValueDisabled = Color.FromArgb(92, 110, 142);
    private static readonly Color KnobDisabled = Color.FromArgb(130, 138, 154);

    public event EventHandler ValueChanged;
    public event EventHandler ValueCommitted;

    public SliderOption(string title, string suffix, float min, float max, float step, float initialValue, float scale)
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.UserPaint | ControlStyles.SupportsTransparentBackColor | ControlStyles.Selectable, true);
        dpiScale = scale > 0.5f ? scale : 1f;
        minVal = min;
        maxVal = max > min ? max : (min + 1f);
        stepVal = step > 0f ? step : 1f;
        unitSuffix = suffix ?? string.Empty;
        Text = title ?? string.Empty;
        curVal = Normalize(initialValue);
        Height = Sc(40);
        Cursor = Cursors.Hand;
        Font = new Font("Segoe UI", 8.75f, FontStyle.Regular);
        valueFont = new Font("Consolas", 8.5f, FontStyle.Bold);
        BackColor = Color.Transparent;
    }

    private int Sc(int v) { return (int)Math.Round(v * dpiScale); }

    public float Value
    {
        get { return curVal; }
        set
        {
            float next = Normalize(value);
            if (Math.Abs(next - curVal) < 1e-4f) return;
            curVal = next;
            Invalidate();
            EventHandler h = ValueChanged;
            if (h != null) h(this, EventArgs.Empty);
        }
    }

    public void SetValueSilent(float value)
    {
        if (dragging) return;
        float next = Normalize(value);
        if (Math.Abs(next - curVal) < 1e-4f) return;
        curVal = next;
        Invalidate();
    }

    private float Normalize(float v)
    {
        if (float.IsNaN(v) || float.IsInfinity(v)) v = minVal;
        if (stepVal > 0f)
        {
            double steps = Math.Round((v - minVal) / (double)stepVal);
            v = minVal + (float)(steps * stepVal);
        }
        return Settings.ClampFloat(v, minVal, maxVal);
    }

    private Rectangle GetTrackRect()
    {
        int pad = Sc(12);
        int w = Math.Max(Sc(24), Width - pad * 2);
        int h = Sc(4);
        int y = Math.Max(Sc(22), Height - Sc(10));
        return new Rectangle(pad, y, w, h);
    }

    private void UpdateFromClientX(int x)
    {
        Rectangle tr = GetTrackRect();
        float t = (float)(x - tr.Left) / (float)Math.Max(1, tr.Width);
        if (t < 0f) t = 0f;
        else if (t > 1f) t = 1f;
        Value = minVal + t * (maxVal - minVal);
    }

    private void RaiseCommitted()
    {
        EventHandler h = ValueCommitted;
        if (h != null) h(this, EventArgs.Empty);
    }

    protected override void OnEnabledChanged(EventArgs e)
    {
        if (!Enabled)
        {
            hovered = false;
            if (dragging)
            {
                dragging = false;
                Capture = false;
            }
        }
        Cursor = Enabled ? Cursors.Hand : Cursors.Default;
        Invalidate();
        base.OnEnabledChanged(e);
    }

    protected override void OnMouseEnter(EventArgs e) { if (!Enabled) return; hovered = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { hovered = false; Invalidate(); base.OnMouseLeave(e); }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        if (!Enabled) return;
        if (e.Button == MouseButtons.Left)
        {
            Focus();
            dragging = true;
            Capture = true;
            UpdateFromClientX(e.X);
            Invalidate();
        }
        base.OnMouseDown(e);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        if (Enabled && dragging)
            UpdateFromClientX(e.X);
        base.OnMouseMove(e);
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        if (dragging && e.Button == MouseButtons.Left)
        {
            dragging = false;
            Capture = false;
            Invalidate();
            RaiseCommitted();
        }
        base.OnMouseUp(e);
    }

    protected override void OnMouseCaptureChanged(EventArgs e)
    {
        if (dragging)
        {
            dragging = false;
            Invalidate();
            RaiseCommitted();
        }
        base.OnMouseCaptureChanged(e);
    }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        if (!Enabled) return;
        if (e.Delta != 0)
        {
            float span = maxVal - minVal;
            float wheelStep = span >= 1000f ? (stepVal * 10f) : (span >= 300f ? (stepVal * 5f) : stepVal);
            Value = curVal + (e.Delta > 0 ? wheelStep : -wheelStep);
            RaiseCommitted();
        }
        base.OnMouseWheel(e);
    }

    protected override bool IsInputKey(Keys keyData)
    {
        switch (keyData & Keys.KeyCode)
        {
            case Keys.Left:
            case Keys.Right:
            case Keys.Up:
            case Keys.Down:
                return true;
        }
        return base.IsInputKey(keyData);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (!Enabled) return;
        float fineStep = e.Shift ? (stepVal * 10f) : stepVal;
        bool handled = true;
        switch (e.KeyCode)
        {
            case Keys.Left:
            case Keys.Down:
                Value = curVal - fineStep;
                break;
            case Keys.Right:
            case Keys.Up:
                Value = curVal + fineStep;
                break;
            case Keys.Home:
                Value = minVal;
                break;
            case Keys.End:
                Value = maxVal;
                break;
            default:
                handled = false;
                break;
        }
        if (handled)
        {
            e.Handled = true;
            RaiseCommitted();
        }
        base.OnKeyDown(e);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;

        bool enabled = Enabled;
        if (enabled && (hovered || dragging))
        {
            using (GraphicsPath rowPath = UiGfx.CreateRoundRect(new RectangleF(0, 1, Width - 1, Height - 2), Sc(6)))
            using (SolidBrush hoverBrush = new SolidBrush(BgHover))
            {
                g.FillPath(hoverBrush, rowPath);
            }
        }

        string valStr = curVal.ToString("0.##", CultureInfo.InvariantCulture) + unitSuffix;
        SizeF valSize = g.MeasureString(valStr, valueFont);
        int rightPad = Sc(10);
        int leftPad = Sc(10);
        int valW = (int)Math.Ceiling(valSize.Width) + Sc(4);
        int valX = Math.Max(leftPad + Sc(40), Width - rightPad - valW);

        using (SolidBrush tBrush = new SolidBrush(enabled ? TitleColor : TitleDisabled))
        using (StringFormat lsf = new StringFormat())
        {
            lsf.Alignment = StringAlignment.Near;
            lsf.LineAlignment = StringAlignment.Center;
            lsf.Trimming = StringTrimming.EllipsisCharacter;
            lsf.FormatFlags = StringFormatFlags.NoWrap;
            g.DrawString(Text, Font, tBrush, new RectangleF(leftPad, Sc(1), Math.Max(10, valX - leftPad - Sc(4)), Sc(18)), lsf);
        }

        using (SolidBrush vBrush = new SolidBrush(enabled ? ValueColor : ValueDisabled))
        using (StringFormat rsf = new StringFormat())
        {
            rsf.Alignment = StringAlignment.Far;
            rsf.LineAlignment = StringAlignment.Center;
            rsf.FormatFlags = StringFormatFlags.NoWrap;
            g.DrawString(valStr, valueFont, vBrush, new RectangleF(valX, Sc(1), valW, Sc(18)), rsf);
        }

        Rectangle tr = GetTrackRect();
        float frac = (curVal - minVal) / (maxVal - minVal);
        if (frac < 0f) frac = 0f;
        else if (frac > 1f) frac = 1f;

        using (GraphicsPath bgTrack = UiGfx.CreateRoundRect(new RectangleF(tr.X, tr.Y, tr.Width, tr.Height), tr.Height * 0.5f))
        using (SolidBrush offBrush = new SolidBrush(enabled ? TrackOff : TrackOffDisabled))
        {
            g.FillPath(offBrush, bgTrack);
        }

        float fillW = tr.Width * frac;
        if (fillW >= 1f)
        {
            using (GraphicsPath fgTrack = UiGfx.CreateRoundRect(new RectangleF(tr.X, tr.Y, Math.Max(tr.Height, fillW), tr.Height), tr.Height * 0.5f))
            using (SolidBrush onBrush = new SolidBrush(enabled ? TrackOn : TrackOnDisabled))
            {
                g.FillPath(onBrush, fgTrack);
            }
        }

        float knobD = (enabled && (hovered || dragging)) ? Sc(12) : Sc(10);
        float knobX = tr.X + fillW - knobD * 0.5f;
        float knobY = tr.Y + tr.Height * 0.5f - knobD * 0.5f;
        if (enabled && (dragging || hovered))
        {
            float haloD = knobD + Sc(4);
            using (SolidBrush haloBrush = new SolidBrush(KnobHalo))
            {
                g.FillEllipse(haloBrush, knobX - Sc(2), knobY - Sc(2), haloD, haloD);
            }
        }
        using (SolidBrush knobBrush = new SolidBrush(enabled ? Color.White : KnobDisabled))
        {
            g.FillEllipse(knobBrush, knobX, knobY, knobD, knobD);
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            if (Font != null) Font.Dispose();
            if (valueFont != null) valueFont.Dispose();
        }
        base.Dispose(disposing);
    }
}

/// <summary>
/// Dark-themed selector row with a clickable pill box and popup dropdown menu.
/// </summary>
public sealed class DropdownOption : Control
{
    private readonly string[] items;
    private readonly float dpiScale;
    private readonly Font valueFont;
    private readonly ContextMenuStrip menu;
    private int selectedIndex;
    private bool hovered;
    private bool menuOpen;

    private static readonly Color BgHover = Color.FromArgb(37, 42, 54);
    private static readonly Color BoxBg = Color.FromArgb(34, 40, 52);
    private static readonly Color BoxBorder = Color.FromArgb(54, 62, 79);
    private static readonly Color BoxBgDisabled = Color.FromArgb(29, 34, 44);
    private static readonly Color BoxBorderDisabled = Color.FromArgb(40, 45, 56);
    private static readonly Color AccentBlue = Color.FromArgb(74, 140, 255);
    private static readonly Color TitleColor = Color.FromArgb(232, 236, 244);
    private static readonly Color TitleDisabled = Color.FromArgb(95, 103, 120);
    private static readonly Color TextMuted = Color.FromArgb(148, 160, 184);

    public event EventHandler SelectedIndexChanged;

    private sealed class DarkColorTable : ProfessionalColorTable
    {
        public override Color MenuItemSelected { get { return Color.FromArgb(44, 52, 68); } }
        public override Color MenuItemSelectedGradientBegin { get { return Color.FromArgb(44, 52, 68); } }
        public override Color MenuItemSelectedGradientEnd { get { return Color.FromArgb(44, 52, 68); } }
        public override Color MenuItemBorder { get { return Color.FromArgb(62, 72, 92); } }
        public override Color MenuBorder { get { return Color.FromArgb(52, 60, 76); } }
        public override Color ToolStripDropDownBackground { get { return Color.FromArgb(26, 30, 39); } }
        public override Color ImageMarginGradientBegin { get { return Color.FromArgb(26, 30, 39); } }
        public override Color ImageMarginGradientMiddle { get { return Color.FromArgb(26, 30, 39); } }
        public override Color ImageMarginGradientEnd { get { return Color.FromArgb(26, 30, 39); } }
    }

    private sealed class DarkMenuRenderer : ToolStripProfessionalRenderer
    {
        public DarkMenuRenderer() : base(new DarkColorTable()) { }

        protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
        {
            e.TextColor = e.Item.Selected ? Color.White : Color.FromArgb(222, 228, 240);
            base.OnRenderItemText(e);
        }
    }

    public DropdownOption(string title, string[] choices, int initialIndex, float scale)
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.UserPaint | ControlStyles.SupportsTransparentBackColor, true);
        dpiScale = scale > 0.5f ? scale : 1f;
        items = choices ?? new string[0];
        selectedIndex = ClampIndex(initialIndex);
        Text = title ?? string.Empty;
        Height = Sc(30);
        Cursor = Cursors.Hand;
        Font = new Font("Segoe UI", 9f, FontStyle.Regular);
        valueFont = new Font("Segoe UI", 8.5f, FontStyle.Bold);
        BackColor = Color.Transparent;

        menu = new ContextMenuStrip();
        menu.ShowImageMargin = false;
        menu.Renderer = new DarkMenuRenderer();
        menu.BackColor = Color.FromArgb(26, 30, 39);
        menu.ForeColor = TitleColor;
        menu.Font = new Font("Segoe UI", 8.75f, FontStyle.Regular);
        menu.Opened += delegate { menuOpen = true; Invalidate(); };
        menu.Closed += delegate { menuOpen = false; Invalidate(); };

        for (int i = 0; i < items.Length; i++)
        {
            int idx = i;
            ToolStripMenuItem mi = new ToolStripMenuItem(items[i]);
            mi.Padding = new Padding(Sc(4), Sc(2), Sc(10), Sc(2));
            mi.Click += delegate { SelectedIndex = idx; };
            menu.Items.Add(mi);
        }
    }

    private int Sc(int v) { return (int)Math.Round(v * dpiScale); }

    private int ClampIndex(int idx)
    {
        if (items.Length == 0) return -1;
        if (idx < 0 || idx >= items.Length) return 0;
        return idx;
    }

    public int SelectedIndex
    {
        get { return selectedIndex; }
        set
        {
            int next = ClampIndex(value);
            if (next == selectedIndex) return;
            selectedIndex = next;
            Invalidate();
            EventHandler h = SelectedIndexChanged;
            if (h != null) h(this, EventArgs.Empty);
        }
    }

    public void SetSelectedIndexSilent(int idx)
    {
        int next = ClampIndex(idx);
        if (next == selectedIndex) return;
        selectedIndex = next;
        Invalidate();
    }

    private Rectangle GetBoxRect()
    {
        int boxW = Sc(132);
        int boxH = Sc(22);
        return new Rectangle(Width - boxW - Sc(10), (Height - boxH) / 2, boxW, boxH);
    }

    protected override void OnEnabledChanged(EventArgs e)
    {
        if (!Enabled)
        {
            hovered = false;
            if (menuOpen && menu != null) menu.Close();
        }
        Cursor = Enabled ? Cursors.Hand : Cursors.Default;
        Invalidate();
        base.OnEnabledChanged(e);
    }

    protected override void OnMouseEnter(EventArgs e) { if (!Enabled) return; hovered = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { hovered = false; Invalidate(); base.OnMouseLeave(e); }

    protected override void OnClick(EventArgs e)
    {
        if (!Enabled) return;
        if (items.Length > 0)
        {
            Rectangle box = GetBoxRect();
            menu.MinimumSize = new Size(box.Width, 0);
            for (int i = 0; i < menu.Items.Count; i++)
            {
                ToolStripMenuItem mi = menu.Items[i] as ToolStripMenuItem;
                if (mi != null)
                    mi.ForeColor = (i == selectedIndex) ? AccentBlue : TitleColor;
            }
            menu.Show(this, new Point(box.Left, box.Bottom + Sc(2)));
        }
        base.OnClick(e);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;

        bool enabled = Enabled;
        if (enabled && (hovered || menuOpen))
        {
            using (GraphicsPath rowPath = UiGfx.CreateRoundRect(new RectangleF(0, 1, Width - 1, Height - 2), Sc(6)))
            using (SolidBrush hoverBrush = new SolidBrush(BgHover))
            {
                g.FillPath(hoverBrush, rowPath);
            }
        }

        Rectangle box = GetBoxRect();
        int leftPad = Sc(10);
        using (SolidBrush tBrush = new SolidBrush(enabled ? TitleColor : TitleDisabled))
        using (StringFormat lsf = new StringFormat())
        {
            lsf.Alignment = StringAlignment.Near;
            lsf.LineAlignment = StringAlignment.Center;
            lsf.Trimming = StringTrimming.EllipsisCharacter;
            lsf.FormatFlags = StringFormatFlags.NoWrap;
            g.DrawString(Text, Font, tBrush, new RectangleF(leftPad, 0, Math.Max(10, box.Left - leftPad - Sc(8)), Height), lsf);
        }

        using (GraphicsPath boxPath = UiGfx.CreateRoundRect(new RectangleF(box.X, box.Y, box.Width - 1, box.Height - 1), Sc(5)))
        using (SolidBrush bFill = new SolidBrush(enabled ? BoxBg : BoxBgDisabled))
        using (Pen bPen = new Pen(enabled ? ((hovered || menuOpen) ? AccentBlue : BoxBorder) : BoxBorderDisabled, 1f))
        {
            g.FillPath(bFill, boxPath);
            g.DrawPath(bPen, boxPath);
        }

        string selText = (selectedIndex >= 0 && selectedIndex < items.Length) ? items[selectedIndex] : "-";
        using (SolidBrush vBrush = new SolidBrush(enabled ? TitleColor : TitleDisabled))
        using (StringFormat vsf = new StringFormat())
        {
            vsf.Alignment = StringAlignment.Near;
            vsf.LineAlignment = StringAlignment.Center;
            vsf.Trimming = StringTrimming.EllipsisCharacter;
            vsf.FormatFlags = StringFormatFlags.NoWrap;
            g.DrawString(selText, valueFont, vBrush, new RectangleF(box.Left + Sc(9), box.Top, box.Width - Sc(26), box.Height), vsf);
        }

        float cx = box.Right - Sc(12);
        float cy = box.Top + box.Height * 0.5f;
        float r = Sc(3);
        PointF[] tri = menuOpen
            ? new PointF[] { new PointF(cx - r, cy + r * 0.5f), new PointF(cx + r, cy + r * 0.5f), new PointF(cx, cy - r * 0.6f) }
            : new PointF[] { new PointF(cx - r, cy - r * 0.5f), new PointF(cx + r, cy - r * 0.5f), new PointF(cx, cy + r * 0.6f) };
        using (SolidBrush triBrush = new SolidBrush(enabled ? (menuOpen ? AccentBlue : TextMuted) : TitleDisabled))
        {
            g.FillPolygon(triBrush, tri);
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            if (menu != null)
            {
                if (menu.Font != null) menu.Font.Dispose();
                menu.Dispose();
            }
            if (Font != null) Font.Dispose();
            if (valueFont != null) valueFont.Dispose();
        }
        base.Dispose(disposing);
    }
}

/// <summary>
/// Dark-themed key list editor allowing 0 to 4 unique keys with interactive capture and removal.
/// </summary>
public sealed class KeyListOption : Control
{
    private readonly List<int> keys = new List<int>();
    private readonly int maxKeys;
    private readonly float dpiScale;
    private readonly Font chipFont;
    private readonly Font badgeFont;
    private int capturingSlot = -1; // >= 0: keys.Count for append, or [0..keys.Count-1] for rebind

    private static readonly Color ChipBg = Color.FromArgb(34, 40, 52);
    private static readonly Color ChipBorder = Color.FromArgb(54, 62, 79);
    private static readonly Color ChipBgDisabled = Color.FromArgb(29, 34, 44);
    private static readonly Color ChipBorderDisabled = Color.FromArgb(40, 45, 56);
    private static readonly Color AccentBlue = Color.FromArgb(74, 140, 255);
    private static readonly Color TitleColor = Color.FromArgb(232, 236, 244);
    private static readonly Color TitleDisabled = Color.FromArgb(95, 103, 120);
    private static readonly Color TextMuted = Color.FromArgb(142, 152, 172);
    private static readonly Color RemoveText = Color.FromArgb(196, 110, 118);
    private static readonly Color RemoveTextDisabled = Color.FromArgb(118, 86, 92);

    public event EventHandler KeysChanged;

    public KeyListOption(string title, int maxCount, float scale)
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.UserPaint | ControlStyles.SupportsTransparentBackColor | ControlStyles.Selectable, true);
        dpiScale = scale > 0.5f ? scale : 1f;
        maxKeys = Math.Max(1, Math.Min(8, maxCount));
        Text = title ?? "Кнопки";
        Height = Sc(54);
        Font = new Font("Segoe UI", 8.75f, FontStyle.Regular);
        chipFont = new Font("Consolas", 8f, FontStyle.Bold);
        badgeFont = new Font("Segoe UI", 7.75f, FontStyle.Bold);
        BackColor = Color.Transparent;
    }

    private int Sc(int v) { return (int)Math.Round(v * dpiScale); }

    public List<int> GetKeysCopy()
    {
        return new List<int>(keys);
    }

    public void SetKeysSilent(IList<int> source)
    {
        capturingSlot = -1;
        keys.Clear();
        if (source != null)
        {
            for (int i = 0; i < source.Count && keys.Count < maxKeys; i++)
            {
                int vk = source[i];
                if (vk >= 1 && vk <= 254 && !keys.Contains(vk))
                    keys.Add(vk);
            }
        }
        Invalidate();
    }

    private Rectangle GetAddButtonRect()
    {
        int btnW = Sc(82);
        int btnH = Sc(20);
        return new Rectangle(Width - btnW - Sc(10), Sc(2), btnW, btnH);
    }

    private Rectangle GetChipRect(int index, int count)
    {
        int pad = Sc(10);
        int gap = Sc(5);
        int availW = Math.Max(Sc(60), Width - pad * 2);
        int slotCount = Math.Max(maxKeys, count);
        int chipW = (availW - gap * (slotCount - 1)) / slotCount;
        int chipH = Sc(22);
        int y = Sc(28);
        return new Rectangle(pad + index * (chipW + gap), y, chipW, chipH);
    }

    private Rectangle GetChipRemoveRect(Rectangle chip)
    {
        int w = Math.Min(Sc(16), Math.Max(Sc(12), chip.Width / 3));
        return new Rectangle(chip.Right - w, chip.Top, w, chip.Height);
    }

    private void RaiseKeysChanged()
    {
        EventHandler h = KeysChanged;
        if (h != null) h(this, EventArgs.Empty);
    }

    private void ApplyCapturedVk(int vk)
    {
        if (capturingSlot < 0) return;
        int target = capturingSlot;
        capturingSlot = -1;

        if (vk < 1 || vk > 254 || vk == (int)Keys.Escape)
        {
            Invalidate();
            return;
        }

        int existing = keys.IndexOf(vk);
        if (existing >= 0 && existing != target)
        {
            Invalidate();
            return;
        }

        bool changed = false;
        if (target < keys.Count)
        {
            if (keys[target] != vk)
            {
                keys[target] = vk;
                changed = true;
            }
        }
        else if (keys.Count < maxKeys && existing < 0)
        {
            keys.Add(vk);
            changed = true;
        }

        Invalidate();
        if (changed) RaiseKeysChanged();
    }

    protected override void OnEnabledChanged(EventArgs e)
    {
        if (!Enabled) capturingSlot = -1;
        Invalidate();
        base.OnEnabledChanged(e);
    }

    protected override void OnLostFocus(EventArgs e)
    {
        if (capturingSlot >= 0)
        {
            capturingSlot = -1;
            Invalidate();
        }
        base.OnLostFocus(e);
    }

    protected override bool IsInputKey(Keys keyData)
    {
        if (Enabled && capturingSlot >= 0) return true;
        return base.IsInputKey(keyData);
    }

    protected override bool ProcessDialogKey(Keys keyData)
    {
        if (Enabled && capturingSlot >= 0)
        {
            Keys code = keyData & Keys.KeyCode;
            if (code == Keys.Escape || code == Keys.Tab || code == Keys.Return)
            {
                ApplyCapturedVk(code == Keys.Escape ? 0 : (int)code);
                return true;
            }
        }
        return base.ProcessDialogKey(keyData);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (Enabled && capturingSlot >= 0)
        {
            e.Handled = true;
            e.SuppressKeyPress = true;
            ApplyCapturedVk((int)e.KeyCode);
            return;
        }
        base.OnKeyDown(e);
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        if (!Enabled) return;
        if (capturingSlot >= 0 && e.Button != MouseButtons.Left)
        {
            int vk = 0;
            if (e.Button == MouseButtons.Right) vk = 0x02;
            else if (e.Button == MouseButtons.Middle) vk = 0x04;
            else if (e.Button == MouseButtons.XButton1) vk = 0x05;
            else if (e.Button == MouseButtons.XButton2) vk = 0x06;
            if (vk != 0)
            {
                ApplyCapturedVk(vk);
                return;
            }
        }

        if (e.Button == MouseButtons.Left)
        {
            Rectangle addBtn = GetAddButtonRect();
            if (addBtn.Contains(e.Location))
            {
                if (capturingSlot == keys.Count)
                {
                    capturingSlot = -1;
                    Invalidate();
                }
                else if (keys.Count < maxKeys)
                {
                    capturingSlot = keys.Count;
                    Focus();
                    Invalidate();
                }
                return;
            }

            for (int i = 0; i < keys.Count; i++)
            {
                Rectangle chip = GetChipRect(i, keys.Count);
                if (!chip.Contains(e.Location)) continue;

                Rectangle rem = GetChipRemoveRect(chip);
                if (rem.Contains(e.Location))
                {
                    capturingSlot = -1;
                    keys.RemoveAt(i);
                    Invalidate();
                    RaiseKeysChanged();
                }
                else
                {
                    capturingSlot = (capturingSlot == i) ? -1 : i;
                    if (capturingSlot >= 0) Focus();
                    Invalidate();
                }
                return;
            }

            if (capturingSlot >= 0)
            {
                capturingSlot = -1;
                Invalidate();
            }
        }

        base.OnMouseDown(e);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;

        bool enabled = Enabled;
        Rectangle addBtn = GetAddButtonRect();
        string headerTitle = string.Format(CultureInfo.InvariantCulture, "{0} ({1}/{2})", Text, keys.Count, maxKeys);
        using (SolidBrush tBrush = new SolidBrush(enabled ? TitleColor : TitleDisabled))
        using (StringFormat lsf = new StringFormat())
        {
            lsf.Alignment = StringAlignment.Near;
            lsf.LineAlignment = StringAlignment.Center;
            lsf.FormatFlags = StringFormatFlags.NoWrap;
            g.DrawString(headerTitle, Font, tBrush, new RectangleF(Sc(10), Sc(1), Math.Max(20, addBtn.Left - Sc(14)), Sc(22)), lsf);
        }

        bool isAdding = enabled && (capturingSlot == keys.Count);
        bool canAdd = enabled && (keys.Count < maxKeys);
        using (GraphicsPath btnPath = UiGfx.CreateRoundRect(new RectangleF(addBtn.X, addBtn.Y, addBtn.Width - 1, addBtn.Height - 1), Sc(5)))
        using (SolidBrush btnFill = new SolidBrush(enabled ? (isAdding ? Color.FromArgb(40, 66, 114) : ChipBg) : ChipBgDisabled))
        using (Pen btnPen = new Pen(isAdding ? AccentBlue : (canAdd ? ChipBorder : ChipBorderDisabled), 1f))
        using (SolidBrush btnText = new SolidBrush(isAdding ? Color.White : (canAdd ? AccentBlue : TitleDisabled)))
        using (StringFormat csf = new StringFormat())
        {
            g.FillPath(btnFill, btnPath);
            g.DrawPath(btnPen, btnPath);
            csf.Alignment = StringAlignment.Center;
            csf.LineAlignment = StringAlignment.Center;
            csf.FormatFlags = StringFormatFlags.NoWrap;
            g.DrawString(isAdding ? "Нажмите..." : "+ Добавить", badgeFont, btnText, addBtn, csf);
        }

        if (keys.Count == 0)
        {
            using (SolidBrush emptyBrush = new SolidBrush(enabled ? TextMuted : TitleDisabled))
            using (StringFormat esf = new StringFormat())
            {
                esf.Alignment = StringAlignment.Near;
                esf.LineAlignment = StringAlignment.Center;
                esf.FormatFlags = StringFormatFlags.NoWrap;
                g.DrawString("Список пуст (можно от 0 до 4 кнопок)", badgeFont, emptyBrush, new RectangleF(Sc(10), Sc(28), Width - Sc(20), Sc(22)), esf);
            }
            return;
        }

        for (int i = 0; i < keys.Count; i++)
        {
            Rectangle chip = GetChipRect(i, keys.Count);
            Rectangle rem = GetChipRemoveRect(chip);
            bool rebinding = enabled && (capturingSlot == i);

            using (GraphicsPath chipPath = UiGfx.CreateRoundRect(new RectangleF(chip.X, chip.Y, chip.Width - 1, chip.Height - 1), Sc(5)))
            using (SolidBrush cFill = new SolidBrush(enabled ? (rebinding ? Color.FromArgb(40, 66, 114) : ChipBg) : ChipBgDisabled))
            using (Pen cPen = new Pen(enabled ? (rebinding ? AccentBlue : ChipBorder) : ChipBorderDisabled, 1f))
            {
                g.FillPath(cFill, chipPath);
                g.DrawPath(cPen, chipPath);
            }

            string lbl = rebinding ? "..." : Settings.FormatVkLabel(keys[i]);
            Rectangle lblRect = new Rectangle(chip.Left + Sc(4), chip.Top, Math.Max(8, rem.Left - chip.Left - Sc(4)), chip.Height);
            using (SolidBrush kBrush = new SolidBrush(enabled ? TitleColor : TitleDisabled))
            using (StringFormat ksf = new StringFormat())
            {
                ksf.Alignment = StringAlignment.Center;
                ksf.LineAlignment = StringAlignment.Center;
                ksf.Trimming = StringTrimming.EllipsisCharacter;
                ksf.FormatFlags = StringFormatFlags.NoWrap;
                g.DrawString(lbl, chipFont, kBrush, lblRect, ksf);
            }

            using (SolidBrush xBrush = new SolidBrush(enabled ? RemoveText : RemoveTextDisabled))
            using (StringFormat xsf = new StringFormat())
            {
                xsf.Alignment = StringAlignment.Center;
                xsf.LineAlignment = StringAlignment.Center;
                g.DrawString("×", badgeFont, xBrush, rem, xsf);
            }
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            if (Font != null) Font.Dispose();
            if (chipFont != null) chipFont.Dispose();
            if (badgeFont != null) badgeFont.Dispose();
        }
        base.Dispose(disposing);
    }
}

/// <summary>
/// Sleek dark control panel that manages process attachment, diagnostics, settings, and offset refresh.
/// </summary>
public sealed class MenuForm : Form
{
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumProc cb, IntPtr p);
    [DllImport("user32.dll")] private static extern bool GetClientRect(IntPtr h, out RECT r);
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassNameW(IntPtr h, StringBuilder lpClassName, int nMaxCount);
    private delegate bool EnumProc(IntPtr h, IntPtr p);
    [StructLayout(LayoutKind.Sequential)] private struct RECT { public int L, T, R, B; }

    private static readonly Color BgWindow = Color.FromArgb(18, 21, 28);
    private static readonly Color BgCard = Color.FromArgb(26, 30, 39);
    private static readonly Color BorderCard = Color.FromArgb(44, 50, 65);
    private static readonly Color TextPrimary = Color.FromArgb(236, 240, 248);
    private static readonly Color TextMuted = Color.FromArgb(142, 152, 172);
    private static readonly Color AccentBlue = Color.FromArgb(74, 140, 255);

    private readonly ToggleOption optOverlay, optHeroNames, optDist, optActiveItems, optAbilities, optAimEnabled, optAutoParry, optParryLightAttack, optFakeMelee;
    private readonly ToggleOption optMiscMapHack, optMiscCameraFov, optMiscCameraDist, optMiscSpectators, optMiscSpinbot, optMiscCasino, optMiscLeaderboard, optMiscTimings, optMiscSpeedometer;
    private readonly TextBox txtAimKey, txtFovPx, txtAimSmooth;
    private readonly SliderOption sldParryDelay, sldParryDelayJitter, sldParryMaxAngle, sldParryMaxDist;
    private readonly DropdownOption ddFakeMeleeType;
    private readonly Panel pnlFakeItem, pnlFakeAbility, pnlFakeCamera;
    private readonly KeyListOption klFakeItemKeys, klFakeAbilityKeys;
    private readonly SliderOption sldFakeItemDelay, sldFakeItemRandom;
    private readonly SliderOption sldFakeAbilityDelay, sldFakeAbilityRandom;
    private readonly SliderOption sldFakeCameraSharpness, sldFakeCameraTilt, sldFakeCameraDelay;
    private readonly SliderOption sldMiscCameraFov, sldMiscCameraDist;
    private readonly Panel statusDot;
    private readonly Label lblStatus, lblDiag, lblOffsets;
    private readonly Button btnRefreshOffsets;
    private readonly WinTimer attachTimer;

    private static readonly string[] TabTitles = new string[] { "Aim", "VH", "Combat", "Misc" };
    private static readonly Color TabActiveBg = Color.FromArgb(38, 44, 58);
    private readonly Button[] tabButtons = new Button[Settings.TabCount];
    private readonly Panel[] tabPages = new Panel[Settings.TabCount];
    private readonly Font tabFontActive;
    private readonly Font tabFontInactive;
    private int activeTabIndex = -1;

    private Color dotColor = Color.FromArgb(245, 183, 73);
    private ProcessMemory mem;
    private OverlayForm overlay;
    private bool refreshingOffsets;
    private bool syncingUi;
    private DateTime lastDeniedCheck = DateTime.MinValue;
    private readonly float dpiScale;

    public MenuForm()
    {
        using (Graphics g = CreateGraphics())
        {
            dpiScale = g.DpiX / 96f;
            if (dpiScale < 1f) dpiScale = 1f;
        }

        Text = "Deadlock Overlay";
        FormBorderStyle = FormBorderStyle.FixedSingle;
        MaximizeBox = false;
        StartPosition = FormStartPosition.Manual;
        ClientSize = new Size(Sc(420), Sc(636));
        Location = new Point(40, 40);
        BackColor = BgWindow;
        ForeColor = TextPrimary;
        Font = new Font("Segoe UI", 9f);
        TopMost = true;
        ShowInTaskbar = true;

        tabFontActive = new Font("Segoe UI", 9f, FontStyle.Bold);
        tabFontInactive = new Font("Segoe UI", 9f, FontStyle.Regular);

        Label lblHeader = new Label();
        lblHeader.Text = "DEADLOCK OVERLAY";
        lblHeader.Font = new Font("Segoe UI", 10.5f, FontStyle.Bold);
        lblHeader.ForeColor = TextPrimary;
        lblHeader.SetBounds(Sc(16), Sc(10), Sc(360), Sc(22));
        Controls.Add(lblHeader);

        Label lblSub = new Label();
        lblSub.Text = "Внешний оверлей • x64 (Окно без рамки)";
        lblSub.Font = new Font("Segoe UI", 8f);
        lblSub.ForeColor = TextMuted;
        lblSub.SetBounds(Sc(16), Sc(33), Sc(380), Sc(18));
        Controls.Add(lblSub);

        // Tab strip
        Panel tabBar = CreateCard(Sc(14), Sc(56), Sc(392), Sc(32));
        Controls.Add(tabBar);

        int gap = Sc(2);
        int innerW = tabBar.Width - gap * 2;
        int btnW = (innerW - gap * (Settings.TabCount - 1)) / Settings.TabCount;
        int btnX = gap;
        for (int i = 0; i < Settings.TabCount; i++)
        {
            int tabIdx = i;
            int w = (i == Settings.TabCount - 1) ? (tabBar.Width - gap - btnX) : btnW;

            Button b = new Button();
            b.Text = TabTitles[i];
            b.SetBounds(btnX, gap, w, tabBar.Height - gap * 2);
            b.FlatStyle = FlatStyle.Flat;
            b.FlatAppearance.BorderSize = 0;
            b.FlatAppearance.MouseOverBackColor = Color.FromArgb(32, 37, 48);
            b.BackColor = BgCard;
            b.ForeColor = TextMuted;
            b.Font = tabFontInactive;
            b.Cursor = Cursors.Hand;
            b.TabStop = false;
            b.Click += delegate { SelectTab(tabIdx, true); };
            b.Paint += delegate(object s, PaintEventArgs pe)
            {
                if (activeTabIndex != tabIdx) return;
                using (SolidBrush ab = new SolidBrush(AccentBlue))
                {
                    int barH = Sc(2);
                    pe.Graphics.FillRectangle(ab, 0, b.Height - barH, b.Width, barH);
                }
            };
            tabBar.Controls.Add(b);
            tabButtons[i] = b;
            btnX += w + gap;
        }

        // Tab content card: only the active page is visible
        Panel optionsCard = CreateCard(Sc(14), Sc(94), Sc(392), Sc(420));
        Controls.Add(optionsCard);

        for (int i = 0; i < Settings.TabCount; i++)
        {
            Panel page = new Panel();
            page.SetBounds(1, 1, optionsCard.Width - 2, optionsCard.Height - 2);
            page.BackColor = BgCard;
            page.Visible = false;
            optionsCard.Controls.Add(page);
            tabPages[i] = page;
        }

        // Aim: targeting toggle and its parameters
        int y = Sc(8);
        optAimEnabled = AddOption(tabPages[0], "Включить Aim", "", Settings.AimEnabled, ref y);
        AddSeparator(tabPages[0], ref y);
        txtAimKey = AddKeyField(tabPages[0], "Кнопка Aim (VK)", Settings.AimKey, delegate(int v) { Settings.AimKey = v; }, ref y);
        txtFovPx = AddFloatField(tabPages[0], "Радиус FOV (px)", Settings.FovPx, 1f, 2000f, delegate(float v) { Settings.FovPx = v; }, ref y);
        txtAimSmooth = AddFloatField(tabPages[0], "Плавность Aim", Settings.AimSmooth, 0.01f, 1f, delegate(float v) { Settings.AimSmooth = v; }, ref y);

        // VH: everything about drawing
        y = Sc(8);
        optOverlay = AddOption(tabPages[1], "Включить Overlay", "F1", Settings.Overlay, ref y);
        optHeroNames = AddOption(tabPages[1], "Название персонажа", "", Settings.HeroNames, ref y);
        optDist = AddOption(tabPages[1], "Дистанция", "", Settings.Dist, ref y);
        optActiveItems = AddOption(tabPages[1], "Активные предметы", "", Settings.ActiveItemsOverlay, ref y);
        optAbilities = AddOption(tabPages[1], "Способности", "", Settings.AbilitiesOverlay, ref y);

        // Combat: Auto Perry toggle-category + Fake Melee toggle-category
        y = Sc(6);
        optAutoParry = AddCategoryToggle(tabPages[2], "AUTO PERRY", Settings.AutoParry, ref y);
        optParryLightAttack = AddOption(tabPages[2], "Пари лёгкого удара", "", Settings.ParryLightAttack, ref y);
        sldParryDelay = AddSliderField(tabPages[2], "Задержка до удара", " мс", Settings.ParryDelayMs, 0f, 2000f, 1f, delegate(float v) { Settings.ParryDelayMs = v; }, ref y);
        sldParryDelayJitter = AddSliderField(tabPages[2], "Разброс задержки", " мс", Settings.ParryDelayJitterMs, 0f, 1000f, 1f, delegate(float v) { Settings.ParryDelayJitterMs = v; }, ref y);
        sldParryMaxAngle = AddSliderField(tabPages[2], "Угол срабатывания", "°", Settings.ParryMaxAngleDeg, 0f, 360f, 1f, delegate(float v) { Settings.ParryMaxAngleDeg = v; }, ref y);
        sldParryMaxDist = AddSliderField(tabPages[2], "Дистанция", "", Settings.ParryMaxDist, 50f, 1500f, 1f, delegate(float v) { Settings.ParryMaxDist = v; }, ref y);

        y += Sc(4);
        optFakeMelee = AddCategoryToggle(tabPages[2], "FAKE MELEE", Settings.FakeMeleeEnabled, ref y);
        ddFakeMeleeType = AddDropdownField(
            tabPages[2],
            "Тип",
            new string[] { "Item", "Ability", "Camera" },
            Settings.FakeMeleeType,
            delegate(int v)
            {
                Settings.FakeMeleeType = Settings.ClampFakeMeleeType(v);
                UpdateFakeMeleeTypePanel();
                Settings.Save();
            },
            ref y);

        int subH = Math.Max(Sc(130), tabPages[2].Height - y);
        pnlFakeItem = BuildFakeKeyPanel(
            tabPages[2], y, subH,
            Settings.FakeMeleeItemKeys, delegate(List<int> k) { Settings.FakeMeleeItemKeys = k; },
            Settings.FakeMeleeItemDelayMs, delegate(float v) { Settings.FakeMeleeItemDelayMs = v; },
            Settings.FakeMeleeItemRandomMs, delegate(float v) { Settings.FakeMeleeItemRandomMs = v; },
            out klFakeItemKeys, out sldFakeItemDelay, out sldFakeItemRandom);

        pnlFakeAbility = BuildFakeKeyPanel(
            tabPages[2], y, subH,
            Settings.FakeMeleeAbilityKeys, delegate(List<int> k) { Settings.FakeMeleeAbilityKeys = k; },
            Settings.FakeMeleeAbilityDelayMs, delegate(float v) { Settings.FakeMeleeAbilityDelayMs = v; },
            Settings.FakeMeleeAbilityRandomMs, delegate(float v) { Settings.FakeMeleeAbilityRandomMs = v; },
            out klFakeAbilityKeys, out sldFakeAbilityDelay, out sldFakeAbilityRandom);

        pnlFakeCamera = CreateSubPanel(tabPages[2], y, subH);
        int camY = Sc(2);
        sldFakeCameraSharpness = AddSliderField(pnlFakeCamera, "Резкость", "%", Settings.FakeMeleeCameraSharpness, 1f, 100f, 1f, delegate(float v) { Settings.FakeMeleeCameraSharpness = v; }, ref camY);
        sldFakeCameraTilt = AddSliderField(pnlFakeCamera, "Наклон", "°", Settings.FakeMeleeCameraTilt, 0f, 180f, 1f, delegate(float v) { Settings.FakeMeleeCameraTilt = v; }, ref camY);
        sldFakeCameraDelay = AddSliderField(pnlFakeCamera, "Задержка", " мс", Settings.FakeMeleeCameraDelayMs, 0f, 1000f, 1f, delegate(float v) { Settings.FakeMeleeCameraDelayMs = v; }, ref camY);

        UpdateAutoParryControlsEnabled();
        UpdateFakeMeleeControlsEnabled();
        UpdateFakeMeleeTypePanel();

        // Misc: visual tab options
        y = Sc(8);
        optMiscMapHack = AddOption(tabPages[3], "Map Hack", "", Settings.MiscMapHack, ref y);
        optMiscCameraFov = AddOption(tabPages[3], "Fov Камеры", "", Settings.MiscCameraFovEnabled, ref y);
        sldMiscCameraFov = AddSliderField(tabPages[3], "Значение FOV", "°", Settings.MiscCameraFov, 60f, 140f, 1f, delegate(float v) { Settings.MiscCameraFov = v; }, ref y);
        optMiscCameraDist = AddOption(tabPages[3], "Дальность Камеры", "", Settings.MiscCameraDistEnabled, ref y);
        sldMiscCameraDist = AddSliderField(tabPages[3], "Дальность", "%", Settings.MiscCameraDist, 50f, 300f, 1f, delegate(float v) { Settings.MiscCameraDist = v; }, ref y);
        optMiscSpectators = AddOption(tabPages[3], "Наблюдатели", "", Settings.MiscSpectators, ref y);
        optMiscSpinbot = AddOption(tabPages[3], "Вертелка", "", Settings.MiscSpinbot, ref y);
        optMiscCasino = AddOption(tabPages[3], "Казино", "", Settings.MiscCasino, ref y);
        optMiscLeaderboard = AddOption(tabPages[3], "Лидерборд", "", Settings.MiscLeaderboard, ref y);
        optMiscTimings = AddOption(tabPages[3], "Тайминги", "", Settings.MiscTimings, ref y);
        optMiscSpeedometer = AddOption(tabPages[3], "Спидометр", "", Settings.MiscSpeedometer, ref y);
        UpdateMiscCameraLayout();

        Panel statusCard = CreateCard(Sc(14), Sc(522), Sc(392), Sc(84));
        Controls.Add(statusCard);

        statusDot = new Panel();
        statusDot.SetBounds(Sc(12), Sc(14), Sc(10), Sc(10));
        statusDot.BackColor = Color.Transparent;
        statusDot.Paint += delegate(object s, PaintEventArgs pe)
        {
            pe.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            using (SolidBrush br = new SolidBrush(dotColor))
            {
                pe.Graphics.FillEllipse(br, 1, 1, Math.Max(4, statusDot.Width - 2), Math.Max(4, statusDot.Height - 2));
            }
        };
        statusCard.Controls.Add(statusDot);

        lblStatus = new Label();
        lblStatus.SetBounds(Sc(28), Sc(10), Sc(354), Sc(20));
        lblStatus.ForeColor = TextPrimary;
        lblStatus.Font = new Font("Segoe UI", 8.75f, FontStyle.Regular);
        lblStatus.Text = "Ожидание deadlock.exe...";
        statusCard.Controls.Add(lblStatus);

        lblDiag = new Label();
        lblDiag.SetBounds(Sc(11), Sc(32), Sc(370), Sc(18));
        lblDiag.ForeColor = TextMuted;
        lblDiag.Font = new Font("Consolas", 7.75f, FontStyle.Regular);
        lblDiag.Text = "Диагностика: ожидание процесса";
        statusCard.Controls.Add(lblDiag);

        lblOffsets = new Label();
        lblOffsets.SetBounds(Sc(11), Sc(56), Sc(286), Sc(20));
        lblOffsets.ForeColor = TextMuted;
        lblOffsets.Font = new Font("Segoe UI", 8f);
        lblOffsets.Text = "Офсеты: " + Offsets.Status;
        statusCard.Controls.Add(lblOffsets);

        btnRefreshOffsets = new Button();
        btnRefreshOffsets.SetBounds(Sc(306), Sc(53), Sc(76), Sc(22));
        btnRefreshOffsets.Text = "Обновить";
        btnRefreshOffsets.Font = new Font("Segoe UI", 7.75f, FontStyle.Bold);
        btnRefreshOffsets.FlatStyle = FlatStyle.Flat;
        btnRefreshOffsets.FlatAppearance.BorderSize = 1;
        btnRefreshOffsets.FlatAppearance.BorderColor = BorderCard;
        btnRefreshOffsets.FlatAppearance.MouseOverBackColor = Color.FromArgb(44, 52, 68);
        btnRefreshOffsets.BackColor = Color.FromArgb(34, 40, 52);
        btnRefreshOffsets.ForeColor = AccentBlue;
        btnRefreshOffsets.Cursor = Cursors.Hand;
        btnRefreshOffsets.Click += delegate { RefreshOffsetsAsync(); };
        statusCard.Controls.Add(btnRefreshOffsets);

        Label lblHint = new Label();
        lblHint.Text = "Insert — скрыть / показать меню";
        lblHint.Font = new Font("Segoe UI", 8f);
        lblHint.ForeColor = TextMuted;
        lblHint.TextAlign = ContentAlignment.MiddleCenter;
        lblHint.SetBounds(Sc(14), Sc(612), Sc(392), Sc(18));
        Controls.Add(lblHint);

        SelectTab(Settings.ActiveTab, false);

        attachTimer = new WinTimer();
        attachTimer.Interval = 400;
        attachTimer.Tick += delegate { TickAttach(); };
        attachTimer.Start();

        TickAttach();
    }

    private int Sc(int v) { return (int)Math.Round(v * dpiScale); }

    private Panel CreateCard(int x, int y, int w, int h)
    {
        Panel p = new Panel();
        p.SetBounds(x, y, w, h);
        p.BackColor = BgCard;
        p.Paint += delegate(object s, PaintEventArgs pe)
        {
            using (Pen pen = new Pen(BorderCard, 1f))
            {
                pe.Graphics.DrawRectangle(pen, 0, 0, p.Width - 1, p.Height - 1);
            }
        };
        return p;
    }

    private ToggleOption AddOption(Panel parent, string title, string hotkey, bool val, ref int y)
    {
        ToggleOption opt = new ToggleOption(title, hotkey, val, dpiScale);
        opt.SetBounds(Sc(6), y, parent.Width - Sc(12), Sc(28));
        opt.CheckedChanged += OnChange;
        parent.Controls.Add(opt);
        y += Sc(29);
        return opt;
    }

    private void AddSeparator(Panel parent, ref int y)
    {
        Panel sep = new Panel();
        sep.SetBounds(Sc(10), y + Sc(1), parent.Width - Sc(20), 1);
        sep.BackColor = BorderCard;
        parent.Controls.Add(sep);
        y += Sc(5);
    }

    private ToggleOption AddCategoryToggle(Panel parent, string title, bool val, ref int y)
    {
        ToggleOption opt = new ToggleOption(title, string.Empty, val, dpiScale, true);
        opt.SetBounds(Sc(6), y, parent.Width - Sc(12), Sc(30));
        opt.CheckedChanged += OnChange;
        parent.Controls.Add(opt);
        y += Sc(34);
        return opt;
    }

    private Panel CreateSubPanel(Panel parent, int topY, int height)
    {
        Panel p = new Panel();
        p.SetBounds(0, topY, parent.Width, height);
        p.BackColor = BgCard;
        p.Visible = false;
        parent.Controls.Add(p);
        return p;
    }

    private Panel BuildFakeKeyPanel(
        Panel parent,
        int topY,
        int height,
        List<int> initialKeys,
        Action<List<int>> applyKeys,
        float initialDelayMs,
        Action<float> applyDelay,
        float initialRandomMs,
        Action<float> applyRandom,
        out KeyListOption keyList,
        out SliderOption sldDelay,
        out SliderOption sldRandom)
    {
        Panel sub = CreateSubPanel(parent, topY, height);
        int sy = 0;

        KeyListOption kl = new KeyListOption("Кнопки", Settings.MaxFakeMeleeKeys, dpiScale);
        kl.SetBounds(Sc(6), sy, sub.Width - Sc(12), Sc(54));
        kl.SetKeysSilent(initialKeys);
        kl.KeysChanged += delegate
        {
            if (syncingUi) return;
            applyKeys(kl.GetKeysCopy());
            Settings.Save();
        };
        sub.Controls.Add(kl);
        sy += Sc(56);
        keyList = kl;

        sldDelay = AddSliderField(sub, "Задержка", " мс", initialDelayMs, 0f, 1000f, 1f, applyDelay, ref sy);
        sldRandom = AddSliderField(sub, "Рандом", " мс", initialRandomMs, 0f, 500f, 1f, applyRandom, ref sy);
        return sub;
    }

    private DropdownOption AddDropdownField(Panel parent, string title, string[] choices, int initialIdx, Action<int> apply, ref int y)
    {
        DropdownOption dd = new DropdownOption(title, choices, initialIdx, dpiScale);
        dd.SetBounds(Sc(6), y, parent.Width - Sc(12), Sc(30));
        dd.SelectedIndexChanged += delegate
        {
            if (syncingUi) return;
            apply(dd.SelectedIndex);
        };
        parent.Controls.Add(dd);
        y += Sc(32);
        return dd;
    }

    private void SelectTab(int index, bool persist)
    {
        index = Settings.ClampTab(index);

        // Commit pending text edits before the page holding them is hidden.
        if (activeTabIndex >= 0 && activeTabIndex != index)
            CommitFields();

        activeTabIndex = index;
        for (int i = 0; i < Settings.TabCount; i++)
        {
            bool active = (i == activeTabIndex);
            tabPages[i].Visible = active;
            Button b = tabButtons[i];
            b.BackColor = active ? TabActiveBg : BgCard;
            b.ForeColor = active ? TextPrimary : TextMuted;
            b.Font = active ? tabFontActive : tabFontInactive;
            b.Invalidate();
        }

        if (persist && Settings.ActiveTab != activeTabIndex)
        {
            Settings.ActiveTab = activeTabIndex;
            Settings.Save();
        }
    }

    private TextBox AddFieldRow(Panel parent, string title, string initialValue, ref int y)
    {
        int boxW = Sc(76);
        int boxH = Sc(22);

        Label lbl = new Label();
        lbl.Text = title;
        lbl.Font = new Font("Segoe UI", 9.25f, FontStyle.Regular);
        lbl.ForeColor = Color.FromArgb(232, 236, 244);
        lbl.BackColor = Color.Transparent;
        lbl.TextAlign = ContentAlignment.MiddleLeft;
        lbl.SetBounds(Sc(16), y, Math.Max(Sc(80), parent.Width - boxW - Sc(36)), Sc(28));
        parent.Controls.Add(lbl);

        Panel box = new Panel();
        box.SetBounds(parent.Width - boxW - Sc(16), y + Sc(3), boxW, boxH);
        box.BackColor = Color.FromArgb(34, 40, 52);

        TextBox tb = new TextBox();
        tb.BorderStyle = BorderStyle.None;
        tb.BackColor = box.BackColor;
        tb.ForeColor = TextPrimary;
        tb.Font = new Font("Consolas", 8.5f, FontStyle.Bold);
        tb.TextAlign = HorizontalAlignment.Center;
        tb.MaxLength = 12;
        tb.Text = initialValue;

        int tbTop = Math.Max(1, (boxH - tb.PreferredHeight) / 2);
        tb.SetBounds(Sc(4), tbTop, boxW - Sc(8), tb.PreferredHeight);
        tb.GotFocus += delegate { box.Invalidate(); };
        tb.LostFocus += delegate { box.Invalidate(); };
        tb.KeyDown += delegate(object s, KeyEventArgs ke)
        {
            if (ke.KeyCode == Keys.Return)
            {
                ke.SuppressKeyPress = true;
                CommitFields();
            }
        };
        tb.Leave += delegate { CommitFields(); };

        box.Paint += delegate(object s, PaintEventArgs pe)
        {
            using (Pen pen = new Pen(tb.Focused ? AccentBlue : BorderCard, 1f))
            {
                pe.Graphics.DrawRectangle(pen, 0, 0, box.Width - 1, box.Height - 1);
            }
        };
        box.Click += delegate { tb.Focus(); };
        box.Controls.Add(tb);
        parent.Controls.Add(box);

        y += Sc(30);
        return tb;
    }

    private TextBox AddKeyField(Panel parent, string title, int initialVk, Action<int> apply, ref int y)
    {
        TextBox tb = AddFieldRow(parent, title, "0x" + initialVk.ToString("X2", CultureInfo.InvariantCulture), ref y);
        tb.TextChanged += delegate
        {
            int vk;
            if (!syncingUi && Settings.TryParseKey(tb.Text, out vk))
            {
                apply(vk);
                Settings.Save();
            }
        };
        return tb;
    }

    private SliderOption AddSliderField(Panel parent, string title, string unitSuffix, float initialVal, float min, float max, float step, Action<float> apply, ref int y)
    {
        SliderOption sld = new SliderOption(title, unitSuffix, min, max, step, initialVal, dpiScale);
        sld.SetBounds(Sc(6), y, parent.Width - Sc(12), Sc(35));
        sld.ValueChanged += delegate
        {
            if (syncingUi) return;
            apply(sld.Value);
            Settings.MarkChanged();
        };
        sld.ValueCommitted += delegate
        {
            if (syncingUi) return;
            apply(sld.Value);
            Settings.Save();
        };
        parent.Controls.Add(sld);
        y += Sc(36);
        return sld;
    }

    private TextBox AddFloatField(Panel parent, string title, float initialVal, float min, float max, Action<float> apply, ref int y)
    {
        TextBox tb = AddFieldRow(parent, title, initialVal.ToString("0.##", CultureInfo.InvariantCulture), ref y);
        tb.TextChanged += delegate
        {
            float val;
            if (!syncingUi && Settings.TryParseFloat(tb.Text, out val) && val >= min && val <= max)
            {
                apply(val);
                Settings.Save();
            }
        };
        return tb;
    }

    private static bool CommitKey(TextBox tb, ref int field)
    {
        int vk;
        if (Settings.TryParseKey(tb.Text, out vk) && vk != field)
        {
            field = vk;
            return true;
        }
        return false;
    }

    private static bool CommitFloat(TextBox tb, float min, float max, ref float field)
    {
        float val;
        if (!Settings.TryParseFloat(tb.Text, out val)) return false;
        val = Settings.ClampFloat(val, min, max);
        if (Math.Abs(val - field) > 1e-4f)
        {
            field = val;
            return true;
        }
        return false;
    }

    private void CommitFields()
    {
        if (syncingUi) return;

        bool changed = false;
        if (CommitKey(txtAimKey, ref Settings.AimKey)) changed = true;
        if (CommitFloat(txtFovPx, 1f, 2000f, ref Settings.FovPx)) changed = true;
        if (CommitFloat(txtAimSmooth, 0.01f, 1f, ref Settings.AimSmooth)) changed = true;

        if (changed) Settings.Save();

        syncingUi = true;
        try
        {
            txtAimKey.Text = "0x" + Settings.AimKey.ToString("X2", CultureInfo.InvariantCulture);
            txtFovPx.Text = Settings.FovPx.ToString("0.##", CultureInfo.InvariantCulture);
            txtAimSmooth.Text = Settings.AimSmooth.ToString("0.##", CultureInfo.InvariantCulture);
        }
        finally { syncingUi = false; }
    }

    private void UpdateAutoParryControlsEnabled()
    {
        bool on = optAutoParry.Checked;
        optParryLightAttack.Enabled = on;
        sldParryDelay.Enabled = on;
        sldParryDelayJitter.Enabled = on;
        sldParryMaxAngle.Enabled = on;
        sldParryMaxDist.Enabled = on;
    }

    private void UpdateFakeMeleeControlsEnabled()
    {
        bool on = optFakeMelee.Checked;
        ddFakeMeleeType.Enabled = on;
        klFakeItemKeys.Enabled = on;
        sldFakeItemDelay.Enabled = on;
        sldFakeItemRandom.Enabled = on;
        klFakeAbilityKeys.Enabled = on;
        sldFakeAbilityDelay.Enabled = on;
        sldFakeAbilityRandom.Enabled = on;
        sldFakeCameraSharpness.Enabled = on;
        sldFakeCameraTilt.Enabled = on;
        sldFakeCameraDelay.Enabled = on;
    }

    private void UpdateFakeMeleeTypePanel()
    {
        int t = Settings.ClampFakeMeleeType(ddFakeMeleeType.SelectedIndex);
        pnlFakeItem.Visible = (t == Settings.FakeMeleeTypeItem);
        pnlFakeAbility.Visible = (t == Settings.FakeMeleeTypeAbility);
        pnlFakeCamera.Visible = (t == Settings.FakeMeleeTypeCamera);
    }

    private void UpdateMiscCameraLayout()
    {
        int cy = Sc(8);
        int optStep = Sc(29);
        int sldStep = Sc(36);

        optMiscMapHack.Top = cy; cy += optStep;

        optMiscCameraFov.Top = cy; cy += optStep;
        bool fovOn = optMiscCameraFov.Checked;
        sldMiscCameraFov.Visible = fovOn;
        if (fovOn)
        {
            sldMiscCameraFov.Top = cy;
            cy += sldStep;
        }

        optMiscCameraDist.Top = cy; cy += optStep;
        bool distOn = optMiscCameraDist.Checked;
        sldMiscCameraDist.Visible = distOn;
        if (distOn)
        {
            sldMiscCameraDist.Top = cy;
            cy += sldStep;
        }

        optMiscSpectators.Top = cy; cy += optStep;
        optMiscSpinbot.Top = cy; cy += optStep;
        optMiscCasino.Top = cy; cy += optStep;
        optMiscLeaderboard.Top = cy; cy += optStep;
        optMiscTimings.Top = cy; cy += optStep;
        optMiscSpeedometer.Top = cy;
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        CommitFields();
        Settings.Save();
        base.OnFormClosing(e);
    }

    private void OnChange(object s, EventArgs e)
    {
        if (syncingUi) return;
        Settings.Overlay = optOverlay.Checked;
        Settings.HeroNames = optHeroNames.Checked;
        Settings.Dist = optDist.Checked;
        Settings.ActiveItemsOverlay = optActiveItems.Checked;
        Settings.AbilitiesOverlay = optAbilities.Checked;
        Settings.AimEnabled = optAimEnabled.Checked;
        Settings.AutoParry = optAutoParry.Checked;
        Settings.ParryLightAttack = optParryLightAttack.Checked;
        Settings.FakeMeleeEnabled = optFakeMelee.Checked;
        Settings.MiscMapHack = optMiscMapHack.Checked;
        Settings.MiscCameraFovEnabled = optMiscCameraFov.Checked;
        Settings.MiscCameraDistEnabled = optMiscCameraDist.Checked;
        Settings.MiscSpectators = optMiscSpectators.Checked;
        Settings.MiscSpinbot = optMiscSpinbot.Checked;
        Settings.MiscCasino = optMiscCasino.Checked;
        Settings.MiscLeaderboard = optMiscLeaderboard.Checked;
        Settings.MiscTimings = optMiscTimings.Checked;
        Settings.MiscSpeedometer = optMiscSpeedometer.Checked;
        UpdateAutoParryControlsEnabled();
        UpdateFakeMeleeControlsEnabled();
        UpdateMiscCameraLayout();
        Settings.Save();
    }

    public void SyncFromSettings()
    {
        syncingUi = true;
        try
        {
            optOverlay.SetCheckedSilent(Settings.Overlay);
            optHeroNames.SetCheckedSilent(Settings.HeroNames);
            optDist.SetCheckedSilent(Settings.Dist);
            optActiveItems.SetCheckedSilent(Settings.ActiveItemsOverlay);
            optAbilities.SetCheckedSilent(Settings.AbilitiesOverlay);
            optAimEnabled.SetCheckedSilent(Settings.AimEnabled);
            optAutoParry.SetCheckedSilent(Settings.AutoParry);
            optParryLightAttack.SetCheckedSilent(Settings.ParryLightAttack);
            optFakeMelee.SetCheckedSilent(Settings.FakeMeleeEnabled);
            optMiscMapHack.SetCheckedSilent(Settings.MiscMapHack);
            optMiscCameraFov.SetCheckedSilent(Settings.MiscCameraFovEnabled);
            sldMiscCameraFov.SetValueSilent(Settings.MiscCameraFov);
            optMiscCameraDist.SetCheckedSilent(Settings.MiscCameraDistEnabled);
            sldMiscCameraDist.SetValueSilent(Settings.MiscCameraDist);
            optMiscSpectators.SetCheckedSilent(Settings.MiscSpectators);
            optMiscSpinbot.SetCheckedSilent(Settings.MiscSpinbot);
            optMiscCasino.SetCheckedSilent(Settings.MiscCasino);
            optMiscLeaderboard.SetCheckedSilent(Settings.MiscLeaderboard);
            optMiscTimings.SetCheckedSilent(Settings.MiscTimings);
            optMiscSpeedometer.SetCheckedSilent(Settings.MiscSpeedometer);
            UpdateMiscCameraLayout();
            if (!txtAimKey.Focused) txtAimKey.Text = "0x" + Settings.AimKey.ToString("X2", CultureInfo.InvariantCulture);
            if (!txtFovPx.Focused) txtFovPx.Text = Settings.FovPx.ToString("0.##", CultureInfo.InvariantCulture);
            if (!txtAimSmooth.Focused) txtAimSmooth.Text = Settings.AimSmooth.ToString("0.##", CultureInfo.InvariantCulture);
            sldParryDelay.SetValueSilent(Settings.ParryDelayMs);
            sldParryDelayJitter.SetValueSilent(Settings.ParryDelayJitterMs);
            sldParryMaxAngle.SetValueSilent(Settings.ParryMaxAngleDeg);
            sldParryMaxDist.SetValueSilent(Settings.ParryMaxDist);
            ddFakeMeleeType.SetSelectedIndexSilent(Settings.FakeMeleeType);
            klFakeItemKeys.SetKeysSilent(Settings.FakeMeleeItemKeys);
            sldFakeItemDelay.SetValueSilent(Settings.FakeMeleeItemDelayMs);
            sldFakeItemRandom.SetValueSilent(Settings.FakeMeleeItemRandomMs);
            klFakeAbilityKeys.SetKeysSilent(Settings.FakeMeleeAbilityKeys);
            sldFakeAbilityDelay.SetValueSilent(Settings.FakeMeleeAbilityDelayMs);
            sldFakeAbilityRandom.SetValueSilent(Settings.FakeMeleeAbilityRandomMs);
            sldFakeCameraSharpness.SetValueSilent(Settings.FakeMeleeCameraSharpness);
            sldFakeCameraTilt.SetValueSilent(Settings.FakeMeleeCameraTilt);
            sldFakeCameraDelay.SetValueSilent(Settings.FakeMeleeCameraDelayMs);
            UpdateAutoParryControlsEnabled();
            UpdateFakeMeleeControlsEnabled();
            UpdateFakeMeleeTypePanel();
        }
        finally { syncingUi = false; }
    }

    public void SetStatus(string text, Color color)
    {
        if (!string.Equals(lblStatus.Text, text, StringComparison.Ordinal))
            lblStatus.Text = text;
        if (dotColor != color)
        {
            dotColor = color;
            statusDot.Invalidate();
        }
    }

    private void RefreshOffsetsAsync()
    {
        if (refreshingOffsets) return;
        refreshingOffsets = true;
        btnRefreshOffsets.Enabled = false;
        lblOffsets.Text = "Офсеты: загрузка...";

        Thread t = new Thread(delegate()
        {
            Offsets.Load(true);
            if (mem != null && mem.IsOpen && overlay != null && !overlay.IsDisposed)
            {
                Offsets.ResolveForProcess(mem, overlay.ModuleBase, overlay.ModuleSize);
                overlay.ForceRefresh();
            }
            try
            {
                if (IsHandleCreated && !IsDisposed)
                {
                    BeginInvoke((MethodInvoker)delegate
                    {
                        lblOffsets.Text = "Офсеты: " + Offsets.Status;
                        btnRefreshOffsets.Enabled = true;
                        refreshingOffsets = false;
                    });
                }
            }
            catch { refreshingOffsets = false; }
        });
        t.IsBackground = true;
        t.Start();
    }

    private static Process FindTargetProcess()
    {
        string[] names = new string[] { "deadlock", "project8" };
        for (int n = 0; n < names.Length; n++)
        {
            Process[] procs = Process.GetProcessesByName(names[n]);
            if (procs.Length > 0)
            {
                for (int i = 1; i < procs.Length; i++) procs[i].Dispose();
                return procs[0];
            }
        }
        return null;
    }

    private void TickAttach()
    {
        Color green = Color.FromArgb(61, 214, 140);
        Color amber = Color.FromArgb(245, 183, 73);
        Color red = Color.FromArgb(242, 99, 99);

        if (overlay != null && !overlay.IsDisposed && mem != null && mem.IsAlive())
        {
            IntPtr fg = GetForegroundWindow();
            uint fgPid = 0;
            if (fg != IntPtr.Zero) GetWindowThreadProcessId(fg, out fgPid);
            bool active = (fg == overlay.TargetHwnd || fg == Handle || fg == overlay.Handle || fgPid == (uint)mem.Pid);
            SetStatus((active ? "Подключено • PID " : "Подключено (фон) • PID ") + mem.Pid, active ? green : amber);
            lblDiag.Text = overlay.DiagSummary;
            string offTxt = "Офсеты: " + Offsets.Status;
            if (!refreshingOffsets && !string.Equals(lblOffsets.Text, offTxt, StringComparison.Ordinal))
                lblOffsets.Text = offTxt;
            return;
        }

        DetachOverlay();

        Process targetProc = FindTargetProcess();
        if (targetProc == null)
        {
            SetStatus("Ожидание deadlock.exe...", amber);
            lblDiag.Text = "Диагностика: процесс не найден";
            return;
        }

        int pid = targetProc.Id;
        IntPtr mainHwnd = IntPtr.Zero;
        try { mainHwnd = targetProc.MainWindowHandle; } catch { }
        targetProc.Dispose();

        if ((DateTime.UtcNow - lastDeniedCheck).TotalMilliseconds < 1000)
        {
            return;
        }

        ProcessMemory candidate = new ProcessMemory();
        if (!candidate.Open(pid))
        {
            candidate.Dispose();
            lastDeniedCheck = DateTime.UtcNow;
            SetStatus("Нет доступа (запустите от админа)", red);
            lblDiag.Text = "OpenProcess отклонён системой";
            return;
        }

        ulong baseAddr;
        uint modSize;
        if (!candidate.GetModuleInfo("client.dll", out baseAddr, out modSize))
        {
            candidate.Dispose();
            SetStatus("Ожидание client.dll...", amber);
            lblDiag.Text = "Модуль client.dll ещё не загружен";
            return;
        }

        IntPtr hwnd = FindGameWindow(pid, mainHwnd);
        if (hwnd == IntPtr.Zero)
        {
            candidate.Dispose();
            SetStatus("Ожидание окна игры...", amber);
            lblDiag.Text = "Главное окно игры ещё не готово";
            return;
        }

        mem = candidate;
        overlay = new OverlayForm(hwnd, (uint)pid, mem, baseAddr, modSize, Handle);
        overlay.Show();
        SetStatus("Подключено • PID " + pid, green);
    }

    private void DetachOverlay()
    {
        if (overlay != null)
        {
            try
            {
                if (!overlay.IsDisposed) overlay.Close();
                overlay.Dispose();
            }
            catch { }
            overlay = null;
        }
        if (mem != null)
        {
            mem.Dispose();
            mem = null;
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            attachTimer.Stop();
            attachTimer.Dispose();
            DetachOverlay();
            tabFontActive.Dispose();
            tabFontInactive.Dispose();
        }
        base.Dispose(disposing);
    }

    private static IntPtr FindGameWindow(int pid, IntPtr preferred)
    {
        if (preferred != IntPtr.Zero && IsWindowVisible(preferred))
        {
            RECT prc;
            if (GetClientRect(preferred, out prc) && (prc.R - prc.L) >= 200 && (prc.B - prc.T) >= 200)
                return preferred;
        }

        IntPtr best = IntPtr.Zero;
        long bestScore = 0;
        uint target = (uint)pid;
        StringBuilder cls = new StringBuilder(64);

        EnumWindows(delegate(IntPtr h, IntPtr p)
        {
            if (!IsWindowVisible(h)) return true;
            uint wp;
            GetWindowThreadProcessId(h, out wp);
            if (wp != target) return true;
            RECT rc;
            if (!GetClientRect(h, out rc)) return true;
            long cw = rc.R - rc.L;
            long ch = rc.B - rc.T;
            if (cw < 200 || ch < 200) return true;

            long score = cw * ch;
            cls.Length = 0;
            if (GetClassNameW(h, cls, cls.Capacity) > 0 && cls.ToString() == "SDL_app")
                score += 100000000L;

            if (score > bestScore)
            {
                bestScore = score;
                best = h;
            }
            return true;
        }, IntPtr.Zero);

        return best;
    }
}

/// <summary>
/// Resolves Deadlock character/hero display names from CSkeletonInstance .vmdl model paths.
/// </summary>
public static class HeroNames
{
    private static readonly Dictionary<string, string> Map = CreateMap();

    private static Dictionary<string, string> CreateMap()
    {
        Dictionary<string, string> m = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        m["atlas"] = "Abrams";
        m["gigawatt"] = "Seven";
        m["inferno"] = "Infernus";
        m["hornet"] = "Vindicta";
        m["synth"] = "Pocket";
        m["tengu"] = "Ivy";
        m["chrono"] = "Paradox";
        m["astro"] = "Holliday";
        m["nano"] = "Calico";
        m["magician"] = "Sinclair";
        m["forge"] = "McGinnis";
        m["engineer"] = "McGinnis";
        m["orion"] = "Grey Talon";
        m["archer"] = "Grey Talon";
        m["ghost"] = "Lady Geist";
        m["spectre"] = "Lady Geist";
        m["geist"] = "Lady Geist";
        m["krill"] = "Mo & Krill";
        m["digger"] = "Mo & Krill";
        m["viper"] = "Vyper";
        m["kali"] = "Vyper";
        m["slork"] = "Fathom";
        m["fathom"] = "Fathom";
        m["frank"] = "Victor";
        m["vampirebat"] = "Mina";
        m["bookworm"] = "Paige";
        m["punkgoat"] = "Billy";
        m["bebop"] = "Bebop";
        m["dynamo"] = "Dynamo";
        m["haze"] = "Haze";
        m["kelvin"] = "Kelvin";
        m["lash"] = "Lash";
        m["mirage"] = "Mirage";
        m["shiv"] = "Shiv";
        m["viscous"] = "Viscous";
        m["warden"] = "Warden";
        m["wraith"] = "Wraith";
        m["yamato"] = "Yamato";
        m["wrecker"] = "Wrecker";
        m["trapper"] = "Trapper";
        m["drifter"] = "Drifter";
        m["doorman"] = "Doorman";
        return m;
    }

    public static string ReadModelPath(ProcessMemory mem, ulong sceneNode, byte[] scanBuf)
    {
        if (mem == null || !ProcessMemory.IsValidUserAddress(sceneNode)) return string.Empty;

        if (Offsets.ModelName > 0)
        {
            ulong cachedPtr = mem.ReadPtr(sceneNode + (ulong)Offsets.ModelName);
            if (ProcessMemory.IsValidUserAddress(cachedPtr))
            {
                string s = mem.ReadName(cachedPtr, 96);
                if (s.StartsWith("models/", StringComparison.OrdinalIgnoreCase)
                    || s.StartsWith("models\\", StringComparison.OrdinalIgnoreCase))
                {
                    return s;
                }
            }
        }

        if (scanBuf == null || scanBuf.Length < 0x240) return string.Empty;
        if (!mem.ReadBytes(sceneNode + 0x120, scanBuf, 0x240)) return string.Empty;

        for (int off = 0; off + 8 <= 0x240; off += 8)
        {
            ulong ptr = BitConverter.ToUInt64(scanBuf, off);
            if (!ProcessMemory.IsValidUserAddress(ptr)) continue;
            string s = mem.ReadName(ptr, 96);
            if ((s.StartsWith("models/", StringComparison.OrdinalIgnoreCase)
                 || s.StartsWith("models\\", StringComparison.OrdinalIgnoreCase))
                && s.IndexOf(".vmdl", StringComparison.OrdinalIgnoreCase) > 0)
            {
                Offsets.ModelName = 0x120 + off;
                Offsets.ModelState = Offsets.ModelName - 0xA8;
                return s;
            }
        }
        return string.Empty;
    }

    public static bool IsHeroModelPath(string modelPath)
    {
        if (string.IsNullOrEmpty(modelPath)) return false;
        string p = modelPath.Replace('\\', '/').ToLowerInvariant();
        if (p.Contains("trooper") || p.Contains("creep") || p.Contains("guardian")
            || p.Contains("walker") || p.Contains("patron") || p.Contains("shop") || p.Contains("prop"))
            return false;
        return p.Contains("/heroes") || p.Contains("hero_");
    }

    public static string ParseHeroDisplayName(string modelPath, string fallbackDesigner)
    {
        string key = string.Empty;
        if (!string.IsNullOrEmpty(modelPath))
        {
            string norm = modelPath.Replace('\\', '/');
            string lower = norm.ToLowerInvariant();
            string[] markers = new string[] { "/heroes_staging/", "/heroes_wip/", "/heroes/" };
            for (int i = 0; i < markers.Length; i++)
            {
                int idx = lower.IndexOf(markers[i], StringComparison.Ordinal);
                if (idx >= 0)
                {
                    int start = idx + markers[i].Length;
                    int slash = norm.IndexOf('/', start);
                    key = slash > start ? norm.Substring(start, slash - start) : norm.Substring(start);
                    break;
                }
            }
            if (string.IsNullOrEmpty(key))
            {
                int lastSlash = norm.LastIndexOf('/');
                key = lastSlash >= 0 ? norm.Substring(lastSlash + 1) : norm;
            }
            if (key.EndsWith(".vmdl", StringComparison.OrdinalIgnoreCase))
                key = key.Substring(0, key.Length - 5);
        }
        else if (!string.IsNullOrEmpty(fallbackDesigner))
        {
            key = fallbackDesigner;
            if (key.StartsWith("citadel_", StringComparison.OrdinalIgnoreCase)) key = key.Substring(8);
            if (key.StartsWith("npc_", StringComparison.OrdinalIgnoreCase)) key = key.Substring(4);
        }

        if (string.IsNullOrEmpty(key)) return string.Empty;

        if (key.StartsWith("hero_", StringComparison.OrdinalIgnoreCase)) key = key.Substring(5);
        string[] suffixes = new string[] { "_v2", "_model", "_dummy", "_bot" };
        for (int i = 0; i < suffixes.Length; i++)
        {
            if (key.EndsWith(suffixes[i], StringComparison.OrdinalIgnoreCase))
                key = key.Substring(0, key.Length - suffixes[i].Length);
        }

        string mapped;
        if (Map.TryGetValue(key, out mapped)) return mapped;

        string[] parts = key.Split(new char[] { '_' }, StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0) return string.Empty;
        StringBuilder sb = new StringBuilder();
        for (int i = 0; i < parts.Length; i++)
        {
            if (sb.Length > 0) sb.Append(' ');
            string w = parts[i];
            sb.Append(char.ToUpperInvariant(w[0]));
            if (w.Length > 1) sb.Append(w.Substring(1));
        }
        return sb.ToString();
    }
}

/// <summary>
/// High-performance DIBSection + UpdateLayeredWindowIndirect transparent overlay synced to the target game window.
/// </summary>
public sealed class OverlayForm : Form
{
    [DllImport("user32.dll")] private static extern bool IsWindow(IntPtr h);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr h);
    [DllImport("user32.dll")] private static extern bool GetClientRect(IntPtr h, out RECT r);
    [DllImport("user32.dll")] private static extern bool ClientToScreen(IntPtr h, ref POINT p);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint f);
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int vKey);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    private delegate IntPtr LowLevelKeyboardProc(int nCode, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll", SetLastError = true)] private static extern IntPtr SetWindowsHookEx(int idHook, LowLevelKeyboardProc lpfn, IntPtr hMod, uint dwThreadId);
    private delegate IntPtr LowLevelMouseProc(int nCode, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SetWindowsHookEx(int idHook, LowLevelMouseProc lpfn, IntPtr hMod, uint dwThreadId);

    [StructLayout(LayoutKind.Sequential)]
    private struct MSLLHOOKSTRUCT
    {
        public POINT pt;
        public uint mouseData;
        public uint flags;
        public uint time;
        public IntPtr dwExtraInfo;
    }

    private const int WH_MOUSE_LL = 14;
    private const int WM_LBUTTONDOWN = 0x0201;
    private const uint LLMHF_INJECTED = 0x00000001;
    [DllImport("user32.dll", SetLastError = true)] private static extern bool UnhookWindowsHookEx(IntPtr hhk);
    [DllImport("user32.dll", SetLastError = true)] private static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr GetModuleHandle(string lpModuleName);
    [DllImport("user32.dll")] private static extern uint MapVirtualKeyW(uint uCode, uint uMapType);
    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint SendInput(uint n, INPUT[] p, int size);
    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UpdateLayeredWindow(IntPtr hwnd, IntPtr hdcDst, ref POINT pptDst, ref SIZE psize,
        IntPtr hdcSrc, ref POINT pptSrc, int crKey, ref BLENDFUNCTION pblend, int dwFlags);
    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UpdateLayeredWindowIndirect(IntPtr hwnd, ref UPDATELAYEREDWINDOWINFO pULWInfo);
    [DllImport("user32.dll")] private static extern IntPtr GetDC(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleDC(IntPtr hdc);
    [DllImport("gdi32.dll")] private static extern bool DeleteDC(IntPtr hdc);
    [DllImport("gdi32.dll")] private static extern IntPtr SelectObject(IntPtr hdc, IntPtr hgdiobj);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr hObject);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateDIBSection(IntPtr hdc, ref BITMAPINFO pbmi, uint usage, out IntPtr ppvBits, IntPtr hSection, uint offset);
    [DllImport("gdi32.dll")] private static extern bool GdiFlush();

    [StructLayout(LayoutKind.Sequential)] private struct RECT { public int L, T, R, B; }
    [StructLayout(LayoutKind.Sequential)] private struct POINT { public int x, y; }
    [StructLayout(LayoutKind.Sequential)] private struct SIZE { public int cx, cy; }
    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    private struct BLENDFUNCTION
    {
        public byte BlendOp;
        public byte BlendFlags;
        public byte SourceConstantAlpha;
        public byte AlphaFormat;
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct BITMAPINFOHEADER
    {
        public uint biSize;
        public int biWidth;
        public int biHeight;
        public ushort biPlanes;
        public ushort biBitCount;
        public uint biCompression;
        public uint biSizeImage;
        public int biXPelsPerMeter;
        public int biYPelsPerMeter;
        public uint biClrUsed;
        public uint biClrImportant;
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct BITMAPINFO
    {
        public BITMAPINFOHEADER bmiHeader;
        public uint bmiColors;
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct UPDATELAYEREDWINDOWINFO
    {
        public uint cbSize;
        public IntPtr hdcDst;
        public IntPtr pptDst;
        public IntPtr psize;
        public IntPtr hdcSrc;
        public IntPtr pptSrc;
        public int crKey;
        public IntPtr pblend;
        public uint dwFlags;
        public IntPtr prcDirty;
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct MOUSEINPUT
    {
        public int dx, dy;
        public uint mouseData, dwFlags, time;
        public IntPtr dwExtraInfo;
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct KEYBDINPUT
    {
        public ushort wVk, wScan;
        public uint dwFlags, time;
        public IntPtr dwExtraInfo;
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct HARDWAREINPUT
    {
        public uint uMsg;
        public ushort wParamL, wParamH;
    }
    [StructLayout(LayoutKind.Explicit)]
    private struct INPUTUNION
    {
        [FieldOffset(0)] public MOUSEINPUT mi;
        [FieldOffset(0)] public KEYBDINPUT ki;
        [FieldOffset(0)] public HARDWAREINPUT hi;
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct INPUT
    {
        public uint type;
        public INPUTUNION u;
    }

    private static readonly IntPtr HWND_TOPMOST = new IntPtr(-1);
    private const int WS_EX_TRANSPARENT = 0x00000020;
    private const int WS_EX_TOOLWINDOW = 0x00000080;
    private const int WS_EX_LAYERED = 0x00080000;
    private const int WS_EX_NOACTIVATE = 0x08000000;
    private const int WM_NCHITTEST = 0x0084;
    private const int HTTRANSPARENT = -1;
    private const uint SWP_NOSIZE = 0x0001;
    private const uint SWP_NOMOVE = 0x0002;
    private const uint SWP_NOACTIVATE = 0x0010;
    private const uint SWP_SHOWWINDOW = 0x0040;
    private const byte AC_SRC_OVER = 0;
    private const byte AC_SRC_ALPHA = 1;
    private const int ULW_ALPHA = 2;
    private const uint INPUT_MOUSE = 0;
    private const uint INPUT_KEYBOARD = 1;
    private const uint KEYEVENTF_EXTENDEDKEY = 0x0001;
    private const uint KEYEVENTF_KEYUP = 0x0002;
    private const int WH_KEYBOARD_LL = 13;
    private const int WM_KEYDOWN = 0x0100;
    private const int WM_SYSKEYDOWN = 0x0104;
    private const uint LLKHF_INJECTED = 0x10;
    private const double FakeMeleeBlockDurationMs = 2000.0;
    private const uint MOUSEEVENTF_MOVE = 0x0001;
    private const uint MOUSEEVENTF_LEFTDOWN = 0x0002;
    private const uint MOUSEEVENTF_LEFTUP = 0x0004;
    private const uint MOUSEEVENTF_RIGHTDOWN = 0x0008;
    private const uint MOUSEEVENTF_RIGHTUP = 0x0010;
    private const uint MOUSEEVENTF_MIDDLEDOWN = 0x0020;
    private const uint MOUSEEVENTF_MIDDLEUP = 0x0040;
    private const uint MOUSEEVENTF_XDOWN = 0x0080;
    private const uint MOUSEEVENTF_XUP = 0x0100;
    private const uint MOUSEEVENTF_MOVE_NOCOALESCE = 0x2000;
    private const uint XBUTTON1 = 0x0001;
    private const uint XBUTTON2 = 0x0002;

    private sealed class TrackedEntity
    {
        public ulong Entity;
        public ulong SceneNode;
        public ulong Owner;
        public int EntityIndex;
        public int CtrlHandle;
        public bool HasPlayerDesigner;
        public byte Team;
        public float ViewHeight;
        public float OriginX, OriginY, OriginZ;
        public string Name;
        public long Generation;
    }

    private struct ControllerCandidate
    {
        public ulong Entity;
        public int EntityIndex;
        public int Handle;
        public ulong SteamId;
    }

    private sealed class PawnMatchCandidate
    {
        public ulong Entity;
        public int EntityIndex;
        public int EntHandle;
        public int CtrlHandle;
        public bool HasPlayerDesigner;
        public float X, Y, Z;
        public float ViewHeight;
        public int PassIndex;
    }

    private struct Box
    {
        public Rectangle Rect;
        public int Dist;
        public string Name;
    }

    private struct AimTarget
    {
        public int PawnIndex;
        public float Sx, Sy;
        public int Hp;
        public string Name;
    }

    private struct AimStep
    {
        public int Dx, Dy;
    }

    private struct Vec3
    {
        public float X, Y, Z;
    }

    private readonly IntPtr target;
    private readonly uint targetPid;
    private readonly IntPtr menuHandle;
    private readonly ProcessMemory mem;
    private readonly ulong module;
    private readonly uint moduleSize;
    private readonly WinTimer sync;
    private readonly Thread worker;

    private readonly Pen penShadow = new Pen(Color.FromArgb(185, 8, 10, 14), 1f);
    private readonly Pen penEnemy = new Pen(Color.FromArgb(245, 255, 82, 82), 1f);
    private readonly SolidBrush clearBrush = new SolidBrush(Color.Transparent);
    private readonly SolidBrush shadowTextBrush = new SolidBrush(Color.FromArgb(215, 0, 0, 0));
    private readonly SolidBrush nameTextBrush = new SolidBrush(Color.FromArgb(90, 170, 255));
    private readonly SolidBrush distTextBrush = new SolidBrush(Color.FromArgb(130, 195, 255));
    private readonly SolidBrush counterTextBrush = new SolidBrush(Color.FromArgb(120, 195, 255));
    private readonly SolidBrush enemyCounterTextBrush = new SolidBrush(Color.FromArgb(255, 130, 120));
    private readonly SolidBrush readyTextBrush = new SolidBrush(Color.FromArgb(115, 235, 145));
    private readonly SolidBrush cooldownTextBrush = new SolidBrush(Color.FromArgb(255, 165, 95));
    private readonly SolidBrush parryingTextBrush = new SolidBrush(Color.FromArgb(255, 225, 110));
    private readonly SolidBrush itemsBgBrush = new SolidBrush(Color.FromArgb(168, 12, 16, 24));
    private readonly Pen itemsBorderPen = new Pen(Color.FromArgb(200, 56, 74, 102), 1f);
    private readonly Pen itemsDividerPen = new Pen(Color.FromArgb(145, 52, 68, 94), 1f);
    private readonly SolidBrush itemsHeaderBrush = new SolidBrush(Color.FromArgb(230, 155, 195, 245));
    private readonly SolidBrush itemsLabelBrush = new SolidBrush(Color.FromArgb(245, 234, 240, 248));
    private readonly SolidBrush itemsDimBrush = new SolidBrush(Color.FromArgb(175, 136, 150, 168));
    private readonly SolidBrush itemsBindBrush = new SolidBrush(Color.FromArgb(235, 120, 195, 255));
    private readonly Font fontName = new Font("Segoe UI", 16f, FontStyle.Bold, GraphicsUnit.Pixel);
    private readonly Font fontDist = new Font("Consolas", 14f, FontStyle.Bold, GraphicsUnit.Pixel);
    private readonly Font fontCounter = new Font("Segoe UI", 22f, FontStyle.Bold, GraphicsUnit.Pixel);
    private readonly Font fontItemsHeader = new Font("Segoe UI", 12f, FontStyle.Bold, GraphicsUnit.Pixel);
    private readonly Font fontItems = new Font("Segoe UI", 14f, FontStyle.Bold, GraphicsUnit.Pixel);
    private readonly StringFormat centerFormat = new StringFormat();

    private struct CombatHudSnapshot
    {
        public int OwnMelee;
        public int OwnParry;
        public int OwnCombatState;
        public bool OwnParryReady;
        public bool OwnParrying;
        public PawnCombatCounter.AutoParryStatus ParryStatus;
        public bool HasParryAngle;
        public double ParryAngleDeg;
        public int EnemyMelee;
        public int EnemyParry;
        public int EnemyCombatState;
        public bool HasEnemyCombatState;
        public int ReadFailures;
        public bool ListAlive;
        public int PassFound;
        public int ListCount;
        public string DiagLine;
        public PawnCombatCounter.EnemyTickSnapshot[] TickEnemies;
        public ActiveItemsTracker.ActiveItemHudEntry[] ActiveItems;
        public ActiveItemsTracker.ActiveItemHudEntry[] Abilities;
    }

    private readonly object syncLock = new object();
    private List<Box> snapshot = new List<Box>();
    private CombatHudSnapshot snapCombat;
    private const float EnemyTrackRadiusSq = 1500f * 1500f;
    private const int MaxTrackedEnemiesPerTick = 12;
    private readonly List<ulong> _nearbyEnemies = new List<ulong>(MaxTrackedEnemiesPerTick);
    private readonly float[] _nearbyEnemyDistSq = new float[MaxTrackedEnemiesPerTick];
    private TrackedEntity[] _pawns = new TrackedEntity[0];
    private readonly List<AimTarget> _aimTargets = new List<AimTarget>();
    private bool _aimHeld = false;
    private bool _fakeCamSwingDone;
    private bool _fakeCamDelayPending;
    private bool _fakeCamTurning;
    private ulong _fakeCamTargetPawn;
    private DateTime _fakeCamParryDetectedUtc = DateTime.MinValue;
    private DateTime _fakeCamTurnStartUtc = DateTime.MinValue;
    private int _fakeCamTurnSign;
    private double _fakeCamTargetTurnDeg;
    private double _fakeCamTurnedDeg;
    private bool _fakeCamHasPrevBasis;
    private double _fakeCamPrevFx;
    private double _fakeCamPrevFy;
    private double _fakeCamPrevRx;
    private double _fakeCamPrevRy;
    private int _fakeCamLastSentDx;
    private bool _fakeCamCalibrated;
    private double _fakeCamCountsPerDeg = 5.0;
    private const double FakeMeleeItemMaxAngleDeg = 75.0;
    private readonly Random _fakeItemRng = new Random(Guid.NewGuid().GetHashCode());
    private bool _fakeItemSwingDone;
    private bool _fakeItemDelayPending;
    private bool _fakeItemPolledAtTrigger;
    private ulong _fakeItemTargetPawn;
    private DateTime _fakeItemParryDetectedUtc = DateTime.MinValue;
    private double _fakeItemSampledDelayMs;
    private int _fakeKeyLastMode = -1;
    private static readonly Dictionary<string, int> HeadBone = new Dictionary<string, int>(StringComparer.Ordinal)
    {
        { "Abrams", 7 },
        { "Bebop", 7 },
        { "Dynamo", 7 },
        { "Grey Talon", 7 },
        { "Haze", 7 },
        { "Infernus", 7 },
        { "Ivy", 7 },
        { "Kelvin", 7 },
        { "Lady Geist", 7 },
        { "Lash", 7 },
        { "McGinnis", 7 },
        { "Mo & Krill", 7 },
        { "Paradox", 7 },
        { "Pocket", 7 },
        { "Seven", 7 },
        { "Shiv", 7 },
        { "Vindicta", 7 },
        { "Viscous", 7 },
        { "Warden", 7 },
        { "Wraith", 7 },
        { "Yamato", 7 },
        { "Calico", 7 },
        { "Holliday", 7 },
        { "Mirage", 7 },
        { "Sinclair", 7 },
        { "Vyper", 7 }
    };
    private int snapshotVersion;
    private int lastRenderedVersion = -1;
    private int lastSettingsVersion = -1;
    private int lastX = int.MinValue, lastY = int.MinValue, lastW = -1, lastH = -1;
    private volatile bool alive = true;
    private volatile int viewWidth;
    private volatile int viewHeight;
    private volatile bool overlayVisibleState;
    private volatile string diagSummary = "Поиск офсетов...";
    private const double DiagSummaryIntervalMs = 200.0;
    private DateTime _lastDiagSummaryUtc = DateTime.MinValue;
    private ulong _lastRawEntityListPtr = 0;
    private ulong _lastActiveListPtr = 0;
    private DateTime lastTopMostEnsure = DateTime.MinValue;
    private DateTime lastInactiveTime = DateTime.MinValue;
    private const double LocalRetryCooldownMs = 400.0;
    private DateTime lastDiscoverTime = DateTime.MinValue;
    private DateTime _lastLocalProbeUtc = DateTime.MinValue;
    private IntPtr lastFg = IntPtr.Zero;
    private bool resolvedOnce = false;
    private ulong _mapListPtr = 0;
    private ulong _mapWorldEnt = 0;

    // Persistent DIBSection + unmanaged ULWI structs
    private IntPtr screenDc;
    private IntPtr memDc;
    private IntPtr hDib;
    private IntPtr oldDib;
    private IntPtr dibBits;
    private Bitmap dibBmp;
    private Graphics dibGfx;
    private int dibW, dibH;
    private bool needFullUpload = true;
    private readonly List<Rectangle> prevDirtyRects = new List<Rectangle>(32);
    private readonly List<Rectangle> currDirtyRects = new List<Rectangle>(32);
    private IntPtr pSz, pSrc, pDst, pBl, pDirty;

    // Scanner caches & pre-allocated read buffers
    private List<TrackedEntity> tracked = new List<TrackedEntity>(32);
    private readonly Dictionary<ulong, TrackedEntity> _trackedByEntity = new Dictionary<ulong, TrackedEntity>(32);
    private long _discoverGeneration = 0;
    private int _lastPassFoundCount = 0;
    private int _lastCleanListCount = 0;
    private bool _hasRosterFingerprint = false;
    private int _lastRosterCount = 0;
    private ulong _lastRosterFirst = 0;
    private ulong _lastRosterLast = 0;
    private ulong localPawn;
    private ulong localController;
    private ulong localSceneNode;
    private byte localTeam;
    private readonly PawnCombatCounter pawnCombatCounter = new PawnCombatCounter();
    private readonly ActiveItemsTracker activeItemsTracker = new ActiveItemsTracker();
    private const int DiscoverFailureThreshold = 3;
    private const int ListProbeResetThreshold = 3;
    private const int GoodListPromoteConfirmCount = 3;
    private const double QuickResolveMinCooldownMs = 400.0;
    private const double FullScanMinIntervalMs = 1500.0;
    private const double FullScanWindowMs = 5000.0;
    private const int MaxFullScansPerWindow = 2;
    private const double DeepListVerifyIntervalMs = 500.0;
    private const double ListBrokenWatchdogMs = 1000.0;
    private const double ErrorSnapshotPublishIntervalMs = 200.0;
    private static readonly List<Box> EmptyBoxes = new List<Box>(0);
    private bool _resetKeyDown = false;
    private bool _pendingPostPressDiscover = false;
    private bool _pendingRosterRescan = false;
    private bool _tableScannedThisFrame = false;
    private bool _pendingMapChangeResolve = false;
    private readonly object _parryInputLock = new object();
    private readonly AutoResetEvent _parryStartEvent = new AutoResetEvent(false);
    private readonly ManualResetEvent _parryStopEvent = new ManualResetEvent(false);
    private Thread _parryHoldThread;
    private int _queuedParryVk = 0;
    private int _queuedPostReleaseVk1 = 0;
    private int _queuedPostReleaseVk2 = 0;
    private int _activeHeldParryVk = 0;
    private LowLevelKeyboardProc _kbHookProc;
    private IntPtr _kbHookHandle = IntPtr.Zero;
    private readonly MinimapWidget _minimap = new MinimapWidget();
    private LowLevelMouseProc _mouseHookProc;
    private IntPtr _mouseHookHandle = IntPtr.Zero;
    private readonly List<MinimapObject> _minimapWorkBuf = new List<MinimapObject>(32);
    private MinimapObject[] _snapMinimap = new MinimapObject[0];
    private int _snapMinimapCount;
    private long _meleeBlockUntilTicks = 0;
    private int _blockedMeleeVk1 = 0;
    private int _blockedMeleeVk2 = 0;
    private ulong _goodEntityListPtr = 0;
    private ulong _candidateGoodListPtr = 0;
    private int _candidateGoodStreak = 0;
    private ulong _lastBadCandidateListPtr = 0;
    private int _consecutiveReadFailures = 0;
    private int _consecutiveDiscoverFailures = 0;
    private int _consecutiveListProbeFailures = 0;
    private bool _listAliveNow = false;
    private int _cachedCtrlSteamIdOff = -1;
    private ulong _cachedLocalSteamId = 0;
    private bool _localControllerValidNow = false;
    private DateTime _lastLcRvaRetryUtc = DateTime.MinValue;
    private DateTime _lastQuickReResolveUtc = DateTime.MinValue;
    private DateTime _lastFullRecoveryUtc = DateTime.MinValue;
    private DateTime _fullScanHist0 = DateTime.MinValue;
    private DateTime _fullScanHist1 = DateTime.MinValue;
    private int _fullScanInFlight = 0;
    private volatile bool _fullScanFinishedPending = false;
    private DateTime _lastErrorPublishUtc = DateTime.MinValue;
    private string _lastPublishedErrorDiag = null;
    private DateTime _lastDeepListVerifyUtc = DateTime.MinValue;
    private DateTime _lastCandidateProbeUtc = DateTime.MinValue;
    private DateTime _cheapListInvalidSinceUtc = DateTime.MinValue;
    private DateTime _lastWatchdogUtc = DateTime.MinValue;

    private byte[] chunkBuf;
    private byte[] headBuf;
    private readonly byte[] ctrlScanBuf = new byte[0x1200];
    private readonly byte[] pawnScanBuf = new byte[0x1200];
    private readonly byte[] _ctrlSteamScanBuf = new byte[0x380];
    private readonly byte[] modelScanBuf = new byte[0x240];
    private readonly byte[] vmBuf = new byte[64];
    private readonly float[] vm = new float[16];
    private readonly float[] _vmCandidate = new float[16];
    private readonly byte[] vecBuf = new byte[12];
    private readonly byte[] intBuf = new byte[4];
    private readonly byte[] _u64Buf = new byte[8];
    private readonly byte[] _u8Buf = new byte[1];
    private readonly Dictionary<ulong, string> _discoverDesignerCache = new Dictionary<ulong, string>(128);

    public IntPtr TargetHwnd { get { return target; } }
    public ulong ModuleBase { get { return module; } }
    public uint ModuleSize { get { return moduleSize; } }
    public string DiagSummary { get { return diagSummary; } }

    public void ForceRefresh()
    {
        lastDiscoverTime = DateTime.MinValue;
        needFullUpload = true;
    }

    public OverlayForm(IntPtr hwnd, uint pid, ProcessMemory memory, ulong baseAddr, uint baseSize, IntPtr menuHwnd)
    {
        target = hwnd;
        targetPid = pid;
        mem = memory;
        module = baseAddr;
        moduleSize = baseSize;
        menuHandle = menuHwnd;

        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        TopMost = true;
        StartPosition = FormStartPosition.Manual;
        Bounds = new Rectangle(0, 0, 1, 1);

        centerFormat.Alignment = StringAlignment.Center;
        centerFormat.LineAlignment = StringAlignment.Near;
        centerFormat.FormatFlags = StringFormatFlags.NoWrap;

        screenDc = GetDC(IntPtr.Zero);
        memDc = CreateCompatibleDC(screenDc);
        pSz = Marshal.AllocHGlobal(Marshal.SizeOf(typeof(SIZE)));
        pSrc = Marshal.AllocHGlobal(Marshal.SizeOf(typeof(POINT)));
        pDst = Marshal.AllocHGlobal(Marshal.SizeOf(typeof(POINT)));
        pBl = Marshal.AllocHGlobal(Marshal.SizeOf(typeof(BLENDFUNCTION)));
        pDirty = Marshal.AllocHGlobal(Marshal.SizeOf(typeof(RECT)));

        worker = new Thread(Loop);
        worker.IsBackground = true;
        worker.Start();

        _parryHoldThread = new Thread(ParryHoldLoop);
        _parryHoldThread.IsBackground = true;
        _parryHoldThread.Start();

        sync = new WinTimer();
        sync.Interval = 8;
        sync.Tick += delegate { Sync(); };
        sync.Start();

        InstallKeyboardHook();
        InstallMouseHook();
    }

    protected override CreateParams CreateParams
    {
        get
        {
            CreateParams cp = base.CreateParams;
            cp.ExStyle |= WS_EX_LAYERED | WS_EX_TRANSPARENT | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE;
            return cp;
        }
    }

    protected override bool ShowWithoutActivation { get { return true; } }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == WM_NCHITTEST) { m.Result = (IntPtr)HTTRANSPARENT; return; }
        base.WndProc(ref m);
    }

    private void CreateSurface(int w, int h)
    {
        DestroySurface();

        BITMAPINFO bmi = new BITMAPINFO();
        bmi.bmiHeader.biSize = (uint)Marshal.SizeOf(typeof(BITMAPINFOHEADER));
        bmi.bmiHeader.biWidth = w;
        bmi.bmiHeader.biHeight = -h;
        bmi.bmiHeader.biPlanes = 1;
        bmi.bmiHeader.biBitCount = 32;

        hDib = CreateDIBSection(screenDc, ref bmi, 0, out dibBits, IntPtr.Zero, 0);
        if (hDib != IntPtr.Zero && dibBits != IntPtr.Zero)
        {
            oldDib = SelectObject(memDc, hDib);
            dibBmp = new Bitmap(w, h, w * 4, PixelFormat.Format32bppPArgb, dibBits);
            dibGfx = Graphics.FromImage(dibBmp);
            dibW = w;
            dibH = h;
        }
        needFullUpload = true;
    }

    private void DestroySurface()
    {
        if (dibGfx != null) { dibGfx.Dispose(); dibGfx = null; }
        if (dibBmp != null) { dibBmp.Dispose(); dibBmp = null; }
        if (oldDib != IntPtr.Zero && memDc != IntPtr.Zero) { SelectObject(memDc, oldDib); oldDib = IntPtr.Zero; }
        if (hDib != IntPtr.Zero) { DeleteObject(hDib); hDib = IntPtr.Zero; }
        dibBits = IntPtr.Zero;
        dibW = 0;
        dibH = 0;
        prevDirtyRects.Clear();
        currDirtyRects.Clear();
    }

    private void Sync()
    {
        if (!IsWindow(target)) { Close(); return; }

        IntPtr fg = GetForegroundWindow();
        uint fgPid = 0;
        if (fg != IntPtr.Zero) GetWindowThreadProcessId(fg, out fgPid);

        bool active = IsWindowVisible(target) && !IsIconic(target)
                      && (fg == target || fg == Handle || (menuHandle != IntPtr.Zero && fg == menuHandle) || fgPid == targetPid);

        if (!active)
        {
            if (lastInactiveTime == DateTime.MinValue) lastInactiveTime = DateTime.UtcNow;
            if ((DateTime.UtcNow - lastInactiveTime).TotalMilliseconds < 400)
            {
                return;
            }
            overlayVisibleState = false;
            lastFg = fg;
            if (Visible)
            {
                Visible = false;
                needFullUpload = true;
            }
            return;
        }
        lastInactiveTime = DateTime.MinValue;

        RECT rc;
        if (!GetClientRect(target, out rc) || (rc.R - rc.L) < 8 || (rc.B - rc.T) < 8)
        {
            overlayVisibleState = false;
            if (Visible)
            {
                Visible = false;
                needFullUpload = true;
            }
            return;
        }

        POINT pt = new POINT();
        pt.x = rc.L;
        pt.y = rc.T;
        if (!ClientToScreen(target, ref pt)) return;

        int w = rc.R - rc.L;
        int h = rc.B - rc.T;
        viewWidth = w;
        viewHeight = h;
        overlayVisibleState = true;

        bool wasHidden = !Visible;
        bool fgChanged = (fg != lastFg);
        lastFg = fg;
        bool movedOrSized = wasHidden || pt.x != lastX || pt.y != lastY || w != lastW || h != lastH;

        int curSnapVer = Thread.VolatileRead(ref snapshotVersion);
        int curSetVer = Thread.VolatileRead(ref Settings.Version);

        if (!needFullUpload && !movedOrSized && curSnapVer == lastRenderedVersion && curSetVer == lastSettingsVersion)
        {
            if (fgChanged || (DateTime.UtcNow - lastTopMostEnsure).TotalMilliseconds > 250)
            {
                lastTopMostEnsure = DateTime.UtcNow;
                SetWindowPos(Handle, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
            }
            return;
        }

        List<Box> list;
        CombatHudSnapshot combat;
        MinimapObject[] minimapArr = null;
        int minimapCnt = 0;
        lock (syncLock)
        {
            list = snapshot;
            combat = snapCombat;
            if (Settings.MiscMapHack && _snapMinimapCount > 0)
            {
                minimapCnt = _snapMinimapCount;
                minimapArr = new MinimapObject[minimapCnt];
                Array.Copy(_snapMinimap, minimapArr, minimapCnt);
            }
        }

        bool fullReset = needFullUpload || movedOrSized || dibBmp == null || dibW != w || dibH != h;
        RenderFrame(pt.x, pt.y, w, h, list, combat, minimapArr, minimapCnt, fullReset);

        if (wasHidden)
        {
            Visible = true;
            SetWindowPos(Handle, HWND_TOPMOST, pt.x, pt.y, w, h, SWP_NOACTIVATE | SWP_SHOWWINDOW);
            lastTopMostEnsure = DateTime.UtcNow;
        }
        else if (movedOrSized || fgChanged || (DateTime.UtcNow - lastTopMostEnsure).TotalMilliseconds > 250)
        {
            SetWindowPos(Handle, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
            lastTopMostEnsure = DateTime.UtcNow;
        }

        lastX = pt.x;
        lastY = pt.y;
        lastW = w;
        lastH = h;
        lastRenderedVersion = curSnapVer;
        lastSettingsVersion = curSetVer;
    }

    private static Rectangle ClampRect(int l, int t, int r, int b, int w, int h)
    {
        if (l < 0) l = 0;
        if (t < 0) t = 0;
        if (r > w) r = w;
        if (b > h) b = h;
        if (r <= l || b <= t) return Rectangle.Empty;
        return new Rectangle(l, t, r - l, b - t);
    }

    private void DrawHudLine(string text, SolidBrush brush, float y)
    {
        DrawHudLine(text, fontCounter, brush, y);
    }

    private void DrawHudLine(string text, Font font, SolidBrush brush, float y)
    {
        dibGfx.DrawString(text, font, shadowTextBrush, 13f, y + 1f);
        dibGfx.DrawString(text, font, brush, 12f, y);
    }

    private static string FormatTickEnemyStatus(PawnCombatCounter.EnemyRecordStatus status)
    {
        switch (status)
        {
            case PawnCombatCounter.EnemyRecordStatus.Off:           return "выкл";
            case PawnCombatCounter.EnemyRecordStatus.Queued:        return "очередь";
            case PawnCombatCounter.EnemyRecordStatus.WaitParrying:  return "жду(пари)";
            case PawnCombatCounter.EnemyRecordStatus.WaitCooldown:  return "жду(кд)";
            case PawnCombatCounter.EnemyRecordStatus.WaitFocus:     return "жду(фокус)";
            case PawnCombatCounter.EnemyRecordStatus.OutOfCone:     return "вне конуса";
            case PawnCombatCounter.EnemyRecordStatus.OutOfRange:    return "далеко";
            case PawnCombatCounter.EnemyRecordStatus.Latched:       return "защёлка";
            case PawnCombatCounter.EnemyRecordStatus.Stunned:       return "стан";
            case PawnCombatCounter.EnemyRecordStatus.EnemyParrying: return "пари врага";
            case PawnCombatCounter.EnemyRecordStatus.Pressed:       return "нажатие";
            case PawnCombatCounter.EnemyRecordStatus.Expired:       return "истекла";
            case PawnCombatCounter.EnemyRecordStatus.Dropped:       return "сброс";
            default:                                                return "нет";
        }
    }

    private SolidBrush ResolveTickEnemyBrush(PawnCombatCounter.EnemyRecordStatus status, out int priority)
    {
        switch (status)
        {
            case PawnCombatCounter.EnemyRecordStatus.Pressed:
                priority = 4;
                return parryingTextBrush;
            case PawnCombatCounter.EnemyRecordStatus.Queued:
                priority = 3;
                return readyTextBrush;
            case PawnCombatCounter.EnemyRecordStatus.WaitParrying:
            case PawnCombatCounter.EnemyRecordStatus.WaitCooldown:
            case PawnCombatCounter.EnemyRecordStatus.WaitFocus:
            case PawnCombatCounter.EnemyRecordStatus.OutOfCone:
            case PawnCombatCounter.EnemyRecordStatus.OutOfRange:
            case PawnCombatCounter.EnemyRecordStatus.Latched:
            case PawnCombatCounter.EnemyRecordStatus.Stunned:
            case PawnCombatCounter.EnemyRecordStatus.EnemyParrying:
            case PawnCombatCounter.EnemyRecordStatus.Expired:
            case PawnCombatCounter.EnemyRecordStatus.Dropped:
                priority = 2;
                return cooldownTextBrush;
            default:
                priority = 1;
                return counterTextBrush;
        }
    }

    private static void AppendEnemyTickRow(StringBuilder sb, ref PawnCombatCounter.EnemyTickSnapshot row, bool compact)
    {
        string distStr = row.HasDist
            ? ((int)Math.Round(row.Dist)).ToString(CultureInfo.InvariantCulture)
            : "-";
        string stateStr = row.CombatState.ToString(CultureInfo.InvariantCulture);
        string angleStr = row.HasAngle
            ? ((int)Math.Round(row.AngleDeg)).ToString(CultureInfo.InvariantCulture) + "°"
            : "-";
        string statusStr = FormatTickEnemyStatus(row.Status);

        if (compact)
        {
            sb.Append('#').Append(row.Index.ToString(CultureInfo.InvariantCulture))
              .Append(" Д:").Append(distStr)
              .Append(" С:").Append(stateStr)
              .Append(" У:").Append(angleStr)
              .Append(" [").Append(statusStr).Append(']');
        }
        else
        {
            sb.Append('#').Append(row.Index.ToString(CultureInfo.InvariantCulture))
              .Append(" | Дист:").Append(distStr)
              .Append(" | Сост:").Append(stateStr)
              .Append(" | Угол:").Append(angleStr)
              .Append(" | Запись:").Append(statusStr);
        }
    }

    private static string FormatParryStatus(PawnCombatCounter.AutoParryStatus status)
    {
        switch (status)
        {
            case PawnCombatCounter.AutoParryStatus.OutOfCone: return "вне конуса";
            case PawnCombatCounter.AutoParryStatus.Cooldown:  return "кулдаун";
            case PawnCombatCounter.AutoParryStatus.Parrying:  return "парирую";
            case PawnCombatCounter.AutoParryStatus.Pressing:  return "нажатие";
            default:                                          return "ожидание";
        }
    }

    private float DrawCooldownCard(
        ActiveItemsTracker.ActiveItemHudEntry[] items,
        string headerText,
        string rowPrefix,
        int w,
        int h,
        float startY)
    {
        if (items == null || items.Length == 0)
            return startY;

        dibGfx.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
        dibGfx.SmoothingMode = SmoothingMode.None;

        string[] labels = new string[items.Length];
        string[] cds = new string[items.Length];
        string[] binds = new string[items.Length];
        float maxLabelW = 0f;
        float maxCdW = 0f;
        float maxBindW = 0f;
        float rowH = Math.Max(19f, (float)Math.Ceiling((double)fontItems.Height) + 3f);

        for (int i = 0; i < items.Length; i++)
        {
            ActiveItemsTracker.ActiveItemHudEntry it = items[i];
            labels[i] = rowPrefix + it.SlotNumber.ToString(CultureInfo.InvariantCulture);
            if (!it.Equipped)
            {
                cds[i] = "КД: -";
            }
            else if (it.OnCooldown)
            {
                cds[i] = "КД: " + it.RemainingSec.ToString("0.0", CultureInfo.InvariantCulture) + "с"
                    + (it.Paused ? " [П]" : "");
            }
            else
            {
                cds[i] = "КД: Готов";
            }

            string bk = string.IsNullOrEmpty(it.BindKey) ? "-" : it.BindKey;
            binds[i] = "Бинд: " + bk;

            float lw = dibGfx.MeasureString(labels[i], fontItems).Width;
            float cw = dibGfx.MeasureString(cds[i], fontItems).Width;
            float bw = dibGfx.MeasureString(binds[i], fontItems).Width;
            if (lw > maxLabelW) maxLabelW = lw;
            if (cw > maxCdW) maxCdW = cw;
            if (bw > maxBindW) maxBindW = bw;
        }

        float minCdW = dibGfx.MeasureString("КД: 99.9с", fontItems).Width;
        if (minCdW > maxCdW) maxCdW = minCdW;
        float hdrW = dibGfx.MeasureString(headerText, fontItemsHeader).Width;

        float padX = 10f;
        float padY = 7f;
        float gap1 = 12f;
        float gap2 = 12f;
        float hdrH = Math.Max(17f, (float)Math.Ceiling((double)fontItemsHeader.Height) + 4f);
        float contentW = Math.Max(hdrW, maxLabelW + gap1 + maxCdW + gap2 + maxBindW);
        int panelX = 12;
        int panelY = (int)Math.Round(startY);
        int panelW = (int)Math.Ceiling((double)(padX * 2f + contentW));
        int panelH = (int)Math.Ceiling((double)(padY * 2f + hdrH + 4f + rowH * items.Length));

        if (panelX + panelW >= w || panelY + panelH >= h)
            return startY;

        Rectangle cardRect = new Rectangle(panelX, panelY, panelW, panelH);
        dibGfx.FillRectangle(itemsBgBrush, cardRect);
        dibGfx.DrawRectangle(itemsBorderPen, cardRect);

        float textX = panelX + padX;
        float hdrY = panelY + padY;
        dibGfx.DrawString(headerText, fontItemsHeader, shadowTextBrush, textX + 1f, hdrY + 1f);
        dibGfx.DrawString(headerText, fontItemsHeader, itemsHeaderBrush, textX, hdrY);

        int divY = (int)Math.Round(hdrY + hdrH);
        dibGfx.DrawLine(itemsDividerPen, panelX + 6, divY, panelX + panelW - 6, divY);

        float col1X = textX;
        float col2X = col1X + maxLabelW + gap1;
        float col3X = col2X + maxCdW + gap2;
        float ry = divY + 5f;

        for (int i = 0; i < items.Length; i++)
        {
            ActiveItemsTracker.ActiveItemHudEntry it = items[i];
            SolidBrush lblBrush = it.Equipped ? itemsLabelBrush : itemsDimBrush;
            SolidBrush cdBrush = !it.Equipped
                ? itemsDimBrush
                : (it.OnCooldown ? cooldownTextBrush : readyTextBrush);
            SolidBrush bkBrush = it.Equipped ? itemsBindBrush : itemsDimBrush;

            dibGfx.DrawString(labels[i], fontItems, shadowTextBrush, col1X + 1f, ry + 1f);
            dibGfx.DrawString(labels[i], fontItems, lblBrush, col1X, ry);

            dibGfx.DrawString(cds[i], fontItems, shadowTextBrush, col2X + 1f, ry + 1f);
            dibGfx.DrawString(cds[i], fontItems, cdBrush, col2X, ry);

            dibGfx.DrawString(binds[i], fontItems, shadowTextBrush, col3X + 1f, ry + 1f);
            dibGfx.DrawString(binds[i], fontItems, bkBrush, col3X, ry);

            ry += rowH;
        }

        Rectangle dirty = ClampRect(panelX - 2, panelY - 2, panelX + panelW + 3, panelY + panelH + 3, w, h);
        if (!dirty.IsEmpty) currDirtyRects.Add(dirty);
        return (float)(panelY + panelH + 8);
    }

    private void RenderFrame(int x, int y, int w, int h, List<Box> list, CombatHudSnapshot combat, MinimapObject[] minimapArr, int minimapCnt, bool fullReset)
    {
        if (dibBmp == null || dibW != w || dibH != h)
        {
            CreateSurface(w, h);
            fullReset = true;
        }
        if (dibGfx == null) return;

        if (fullReset)
        {
            dibGfx.CompositingMode = CompositingMode.SourceCopy;
            dibGfx.Clear(Color.Transparent);
            prevDirtyRects.Clear();
        }
        else
        {
            dibGfx.CompositingMode = CompositingMode.SourceCopy;
            for (int i = 0; i < prevDirtyRects.Count; i++)
            {
                dibGfx.FillRectangle(clearBrush, prevDirtyRects[i]);
            }
        }

        currDirtyRects.Clear();
        dibGfx.CompositingMode = CompositingMode.SourceOver;

        if (Settings.Overlay)
        {
            float activeItemsStartY = 12f;
            if (Settings.MeleeLogging)
            {
                string ownText = "Мои: кулак " + combat.OwnMelee + " | пари " + combat.OwnParry + " | 0x580=" + combat.OwnCombatState;
                string enemyText = "Враг: кулак " + combat.EnemyMelee + " | пари " + combat.EnemyParry + " | 0x580="
                    + (combat.HasEnemyCombatState ? combat.EnemyCombatState.ToString() : "-");
                string readyWord;
                SolidBrush readyBrush;
                if (combat.OwnParrying)
                {
                    readyWord = "Парирую";
                    readyBrush = parryingTextBrush;
                }
                else if (!combat.OwnParryReady)
                {
                    readyWord = "Кулдаун";
                    readyBrush = cooldownTextBrush;
                }
                else
                {
                    readyWord = "Готов";
                    if (combat.ParryStatus == PawnCombatCounter.AutoParryStatus.Pressing)
                        readyBrush = parryingTextBrush;
                    else if (combat.ParryStatus == PawnCombatCounter.AutoParryStatus.OutOfCone ||
                             combat.ParryStatus == PawnCombatCounter.AutoParryStatus.Cooldown)
                        readyBrush = cooldownTextBrush;
                    else
                        readyBrush = readyTextBrush;
                }
                string angleText = combat.HasParryAngle
                    ? ((int)Math.Round(combat.ParryAngleDeg)).ToString(CultureInfo.InvariantCulture) + "°"
                    : "-";
                string readyText = readyWord + " | Статус: " + FormatParryStatus(combat.ParryStatus)
                    + " | Угол:" + angleText
                    + " | " + (combat.ListAlive ? "Список:ЖИВ" : "Список:МЁРТВ")
                    + " | Ош:" + combat.ReadFailures + " | Найд:" + combat.PassFound + " Зап:" + combat.ListCount;

                dibGfx.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                SizeF s1 = dibGfx.MeasureString(ownText, fontCounter);
                SizeF s2 = dibGfx.MeasureString(enemyText, fontCounter);
                SizeF s3 = dibGfx.MeasureString(readyText, fontCounter);
                float lineStep = Math.Max(28f, (float)Math.Ceiling(s1.Height) + 2f);

                DrawHudLine(ownText, counterTextBrush, 12f);
                DrawHudLine(enemyText, enemyCounterTextBrush, 12f + lineStep);
                DrawHudLine(readyText, readyBrush, 12f + lineStep * 2f);

                float maxW = Math.Max(s1.Width, Math.Max(s2.Width, s3.Width));
                float hudBottomY = 12f + lineStep * 2f + s3.Height;
                float nextHudY = 12f + lineStep * 2f + Math.Max(lineStep, (float)Math.Ceiling((double)s3.Height) + 4f);
                float enemyStep = Math.Max(20f, (float)Math.Ceiling((double)fontName.Height) + 3f);

                string diagLine = combat.DiagLine;
                if (!string.IsNullOrEmpty(diagLine))
                {
                    SizeF ds = dibGfx.MeasureString(diagLine, fontName);
                    if (ds.Width > maxW) maxW = ds.Width;
                    SolidBrush diagBrush = diagLine.StartsWith("EL:ERR", StringComparison.Ordinal)
                        ? cooldownTextBrush
                        : counterTextBrush;
                    DrawHudLine(diagLine, fontName, diagBrush, nextHudY);
                    hudBottomY = nextHudY + ds.Height;
                    nextHudY += enemyStep;
                }

                const int MaxHudEnemyLines = 6;
                if (combat.TickEnemies != null && combat.TickEnemies.Length > 0)
                {
                    int enemyCount = combat.TickEnemies.Length;
                    int perLine = enemyCount > MaxHudEnemyLines ? ((enemyCount + MaxHudEnemyLines - 1) / MaxHudEnemyLines) : 1;
                    int lineCount = (enemyCount + perLine - 1) / perLine;
                    if (lineCount > MaxHudEnemyLines) lineCount = MaxHudEnemyLines;
                    float ey = nextHudY;
                    StringBuilder lineSb = new StringBuilder(96);

                    for (int li = 0; li < lineCount; li++)
                    {
                        int start = li * perLine;
                        int end = Math.Min(enemyCount, start + perLine);
                        lineSb.Length = 0;
                        SolidBrush lineBrush = counterTextBrush;
                        int bestPrio = -1;
                        for (int ei = start; ei < end; ei++)
                        {
                            if (ei > start) lineSb.Append("  |  ");
                            PawnCombatCounter.EnemyTickSnapshot row = combat.TickEnemies[ei];
                            AppendEnemyTickRow(lineSb, ref row, perLine > 1);
                            int prio;
                            SolidBrush rowBrush = ResolveTickEnemyBrush(row.Status, out prio);
                            if (prio > bestPrio)
                            {
                                bestPrio = prio;
                                lineBrush = rowBrush;
                            }
                        }

                        string rowText = lineSb.ToString();
                        SizeF rs = dibGfx.MeasureString(rowText, fontName);
                        if (rs.Width > maxW) maxW = rs.Width;
                        DrawHudLine(rowText, fontName, lineBrush, ey);
                        hudBottomY = ey + rs.Height;
                        ey += enemyStep;
                    }
                }

                int cntW = Math.Max(600, (int)Math.Ceiling(maxW) + 28);
                int cntH = Math.Max(104, (int)Math.Ceiling(hudBottomY) + 10);
                Rectangle cntRect = ClampRect(0, 0, cntW, cntH, w, h);
                if (!cntRect.IsEmpty) currDirtyRects.Add(cntRect);
                activeItemsStartY = (float)cntH + 8f;
            }

            if (list != null && list.Count > 0)
            {
                dibGfx.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;

                for (int i = 0; i < list.Count; i++)
                {
                    Box b = list[i];

                    dibGfx.SmoothingMode = SmoothingMode.None;
                    Rectangle outer = new Rectangle(b.Rect.X - 1, b.Rect.Y - 1, b.Rect.Width + 2, b.Rect.Height + 2);
                    dibGfx.DrawRectangle(penShadow, outer);
                    dibGfx.DrawRectangle(penEnemy, b.Rect);

                    float centerX = b.Rect.Left + b.Rect.Width * 0.5f;

                    if (Settings.HeroNames && !string.IsNullOrEmpty(b.Name))
                    {
                        float ty = b.Rect.Top - 16f;
                        dibGfx.DrawString(b.Name, fontName, shadowTextBrush, centerX + 1f, ty + 1f, centerFormat);
                        dibGfx.DrawString(b.Name, fontName, nameTextBrush, centerX, ty, centerFormat);
                    }

                    if (Settings.Dist && b.Dist >= 0)
                    {
                        string distText = b.Dist + " м";
                        float dy = b.Rect.Bottom + 3f;
                        dibGfx.DrawString(distText, fontDist, shadowTextBrush, centerX + 1f, dy + 1f, centerFormat);
                        dibGfx.DrawString(distText, fontDist, distTextBrush, centerX, dy, centerFormat);
                    }

                    int halfTextW = (Settings.HeroNames || Settings.Dist) ? Math.Max(b.Rect.Width / 2 + 12, 110) : (b.Rect.Width / 2 + 8);
                    int dl = Math.Min(b.Rect.Left - 6, (int)centerX - halfTextW);
                    int dr = Math.Max(b.Rect.Right + 6, (int)centerX + halfTextW);
                    int dt = b.Rect.Top - (Settings.HeroNames ? 22 : 4);
                    int db = b.Rect.Bottom + (Settings.Dist ? 24 : 4);
                    Rectangle bound = ClampRect(dl, dt, dr, db, w, h);
                    if (!bound.IsEmpty) currDirtyRects.Add(bound);
                }
            }

            if (Settings.FovPx > 1f)
            {
                float r = Settings.FovPx;
                float cx = w * 0.5f;
                float cy = h * 0.5f;
                float d = r * 2f;

                dibGfx.SmoothingMode = SmoothingMode.AntiAlias;
                using (Pen fovPen = new Pen(Color.FromArgb(165, 255, 255, 255), 1f))
                {
                    fovPen.DashStyle = DashStyle.Dash;
                    dibGfx.DrawEllipse(fovPen, cx - r, cy - r, d, d);
                }

                Rectangle fovBound = ClampRect(
                    (int)Math.Floor(cx - r) - 2,
                    (int)Math.Floor(cy - r) - 2,
                    (int)Math.Ceiling(cx + r) + 3,
                    (int)Math.Ceiling(cy + r) + 3,
                    w, h);
                if (!fovBound.IsEmpty) currDirtyRects.Add(fovBound);
            }

            float hudCardY = activeItemsStartY;
            if (Settings.ActiveItemsOverlay)
                hudCardY = DrawCooldownCard(combat.ActiveItems, "АКТИВНЫЕ ПРЕДМЕТЫ", "Предмет ", w, h, hudCardY);
            if (Settings.AbilitiesOverlay)
                hudCardY = DrawCooldownCard(combat.Abilities, "СПОСОБНОСТИ", "Способность ", w, h, hudCardY);

            if (Settings.MiscMapHack)
            {
                MinimapConfig cfg = MinimapConfig.CreateDefault();
                cfg.Enabled = true;
                cfg.Width = Settings.MinimapWidth;
                cfg.Height = Settings.MinimapHeight;
                cfg.MarginRight = Settings.MinimapMarginRight;
                cfg.MarginBottom = Settings.MinimapMarginBottom;
                cfg.WorldMinX = Settings.MinimapWorldMinX;
                cfg.WorldMaxX = Settings.MinimapWorldMaxX;
                cfg.WorldMinY = Settings.MinimapWorldMinY;
                cfg.WorldMaxY = Settings.MinimapWorldMaxY;
                cfg.InvertY = Settings.MinimapInvertY;

                _minimap.Configure(cfg);
                Rectangle mapDirty = _minimap.Render(dibGfx, w, h, x, y, minimapArr, minimapCnt);
                if (!mapDirty.IsEmpty)
                    currDirtyRects.Add(mapDirty);
            }
            else
            {
                MinimapConfig offCfg = default(MinimapConfig);
                offCfg.Enabled = false;
                _minimap.Configure(offCfg);
            }
        }

        GdiFlush();

        SIZE sz = new SIZE { cx = w, cy = h };
        POINT src = new POINT { x = 0, y = 0 };
        POINT dst = new POINT { x = x, y = y };
        BLENDFUNCTION blend = new BLENDFUNCTION
        {
            BlendOp = AC_SRC_OVER,
            BlendFlags = 0,
            SourceConstantAlpha = 255,
            AlphaFormat = AC_SRC_ALPHA
        };

        if (fullReset)
        {
            UpdateLayeredWindow(Handle, screenDc, ref dst, ref sz, memDc, ref src, 0, ref blend, ULW_ALPHA);
            needFullUpload = false;
        }
        else if (prevDirtyRects.Count > 0 || currDirtyRects.Count > 0)
        {
            int ul = w, ut = h, ur = 0, ub = 0;
            for (int i = 0; i < prevDirtyRects.Count; i++)
            {
                Rectangle r = prevDirtyRects[i];
                if (r.Left < ul) ul = r.Left;
                if (r.Top < ut) ut = r.Top;
                if (r.Right > ur) ur = r.Right;
                if (r.Bottom > ub) ub = r.Bottom;
            }
            for (int i = 0; i < currDirtyRects.Count; i++)
            {
                Rectangle r = currDirtyRects[i];
                if (r.Left < ul) ul = r.Left;
                if (r.Top < ut) ut = r.Top;
                if (r.Right > ur) ur = r.Right;
                if (r.Bottom > ub) ub = r.Bottom;
            }

            if (ur > ul && ub > ut)
            {
                RECT dirty = new RECT { L = ul, T = ut, R = ur, B = ub };
                Marshal.StructureToPtr(sz, pSz, false);
                Marshal.StructureToPtr(src, pSrc, false);
                Marshal.StructureToPtr(dst, pDst, false);
                Marshal.StructureToPtr(blend, pBl, false);
                Marshal.StructureToPtr(dirty, pDirty, false);

                UPDATELAYEREDWINDOWINFO info = new UPDATELAYEREDWINDOWINFO();
                info.cbSize = (uint)Marshal.SizeOf(typeof(UPDATELAYEREDWINDOWINFO));
                info.hdcDst = screenDc;
                info.pptDst = pDst;
                info.psize = pSz;
                info.hdcSrc = memDc;
                info.pptSrc = pSrc;
                info.crKey = 0;
                info.pblend = pBl;
                info.dwFlags = ULW_ALPHA;
                info.prcDirty = pDirty;
                UpdateLayeredWindowIndirect(Handle, ref info);
            }
        }

        prevDirtyRects.Clear();
        for (int i = 0; i < currDirtyRects.Count; i++) prevDirtyRects.Add(currDirtyRects[i]);
    }

    private int SelectTarget()
    {
        if (_pawns.Length == 0) return -1;
        float cx = viewWidth * 0.5f, cy = viewHeight * 0.5f;
        int bestIdx = -1;
        float bestScore = float.MaxValue;
        float fov = Settings.FovPx > 0f ? Settings.FovPx : 220f;
        for (int i = 0; i < _aimTargets.Count; i++)
        {
            AimTarget a = _aimTargets[i];
            if (a.PawnIndex < 0 || a.PawnIndex >= _pawns.Length) continue;
            float dx = a.Sx - cx, dy = a.Sy - cy;
            float d = (float)Math.Sqrt(dx * dx + dy * dy);
            if (d <= fov && d < bestScore) { bestScore = d; bestIdx = a.PawnIndex; }
        }
        if (bestIdx >= 0) return bestIdx;
        if (mem != null && localSceneNode != 0)
        {
            float lx, ly, lz;
            if (mem.ReadVec3(localSceneNode + (ulong)Offsets.AbsOrigin, vecBuf, out lx, out ly, out lz))
            {
                for (int i = 0; i < _pawns.Length; i++)
                {
                    TrackedEntity p = _pawns[i];
                    if (p == null || p.Entity == 0 || IsSelfOrOwnController(p.Entity, p.Owner)) continue;
                    if (ShouldExcludeByTeam(p.Team)) continue;
                    ulong sn = p.SceneNode;
                    if (sn == 0) continue;
                    float ox, oy, oz;
                    if (!mem.ReadVec3(sn + (ulong)Offsets.AbsOrigin, vecBuf, out ox, out oy, out oz)) continue;
                    float dx = ox - lx, dy = oy - ly, dz = oz - lz;
                    float d = dx * dx + dy * dy + dz * dz;
                    if (d < bestScore) { bestScore = d; bestIdx = i; }
                }
            }
        }
        return bestIdx;
    }

    private static void MoveMouse(int dx, int dy)
    {
        INPUT[] inputs = new INPUT[1];
        inputs[0].type = INPUT_MOUSE;
        inputs[0].u.mi.dx = dx;
        inputs[0].u.mi.dy = dy;
        inputs[0].u.mi.mouseData = 0;
        inputs[0].u.mi.dwFlags = MOUSEEVENTF_MOVE | MOUSEEVENTF_MOVE_NOCOALESCE;
        inputs[0].u.mi.time = 0;
        inputs[0].u.mi.dwExtraInfo = IntPtr.Zero;

        SendInput(1, inputs, Marshal.SizeOf(typeof(INPUT)));
    }

    private static bool IsExtendedKey(int vk)
    {
        return (vk >= 0x21 && vk <= 0x2E) || vk == 0x2F || (vk >= 0x5B && vk <= 0x5D)
            || vk == 0x6F || vk == 0xA3 || vk == 0xA5;
    }

    private static void SendInputVk(int vk, bool down)
    {
        if (vk < 1 || vk > 254) return;

        INPUT[] inputs = new INPUT[1];
        if (vk == 0x01 || vk == 0x02 || vk == 0x04 || vk == 0x05 || vk == 0x06)
        {
            inputs[0].type = INPUT_MOUSE;
            uint flags = 0;
            uint data = 0;
            if (vk == 0x01) flags = down ? MOUSEEVENTF_LEFTDOWN : MOUSEEVENTF_LEFTUP;
            else if (vk == 0x02) flags = down ? MOUSEEVENTF_RIGHTDOWN : MOUSEEVENTF_RIGHTUP;
            else if (vk == 0x04) flags = down ? MOUSEEVENTF_MIDDLEDOWN : MOUSEEVENTF_MIDDLEUP;
            else
            {
                flags = down ? MOUSEEVENTF_XDOWN : MOUSEEVENTF_XUP;
                data = (vk == 0x05) ? XBUTTON1 : XBUTTON2;
            }
            inputs[0].u.mi.mouseData = data;
            inputs[0].u.mi.dwFlags = flags;
            SendInput(1, inputs, Marshal.SizeOf(typeof(INPUT)));
            return;
        }

        inputs[0].type = INPUT_KEYBOARD;
        inputs[0].u.ki.wVk = (ushort)vk;
        inputs[0].u.ki.wScan = (ushort)(MapVirtualKeyW((uint)vk, 0) & 0xFFu);
        inputs[0].u.ki.dwFlags = (down ? 0u : KEYEVENTF_KEYUP) | (IsExtendedKey(vk) ? KEYEVENTF_EXTENDEDKEY : 0u);
        inputs[0].u.ki.time = 0;
        inputs[0].u.ki.dwExtraInfo = IntPtr.Zero;
        SendInput(1, inputs, Marshal.SizeOf(typeof(INPUT)));
    }

    private void ParryHoldLoop()
    {
        WaitHandle[] waits = new WaitHandle[] { _parryStopEvent, _parryStartEvent };
        while (alive)
        {
            int signaled = WaitHandle.WaitAny(waits);
            if (signaled == 0 || !alive)
                break;

            int vk;
            int postRel1;
            int postRel2;
            lock (_parryInputLock)
            {
                vk = _queuedParryVk;
                postRel1 = _queuedPostReleaseVk1;
                postRel2 = _queuedPostReleaseVk2;
                _queuedParryVk = 0;
                _queuedPostReleaseVk1 = 0;
                _queuedPostReleaseVk2 = 0;
            }
            if (vk < 1 || vk > 254)
                continue;

            Interlocked.Exchange(ref _activeHeldParryVk, vk);
            SendInputVk(vk, true);

            // Keep the key hold sleep off the main frame thread so capture and ESP never stall.
            bool stopped = _parryStopEvent.WaitOne(22);

            int held = Interlocked.Exchange(ref _activeHeldParryVk, 0);
            if (held >= 1 && held <= 254)
                SendInputVk(held, false);

            if (!stopped && alive && (postRel1 != 0 || postRel2 != 0))
            {
                bool safeToReleaseMelee = false;
                for (int waitIdx = 0; waitIdx < 5; waitIdx++)
                {
                    if (_parryStopEvent.WaitOne(15) || !alive)
                    {
                        stopped = true;
                        break;
                    }
                    if (pawnCombatCounter.OwnHoldMeleeAttackState != 1)
                    {
                        safeToReleaseMelee = true;
                        break;
                    }
                }

                if (!stopped && alive && safeToReleaseMelee)
                {
                    if (postRel1 >= 1 && postRel1 <= 254)
                        SendInputVk(postRel1, false);
                    if (postRel2 >= 1 && postRel2 <= 254 && postRel2 != postRel1 && (GetAsyncKeyState(postRel2) & 0x8000) != 0)
                        SendInputVk(postRel2, false);
                }
            }

            if (stopped || !alive)
                break;
        }
    }

    private void InstallKeyboardHook()
    {
        if (_kbHookHandle != IntPtr.Zero) return;
        _kbHookProc = KeyboardHookCallback;
        IntPtr hMod = GetModuleHandle(null);
        _kbHookHandle = SetWindowsHookEx(WH_KEYBOARD_LL, _kbHookProc, hMod, 0);
    }

    private void UninstallKeyboardHook()
    {
        ClearMeleeKeyBlock();
        IntPtr h = _kbHookHandle;
        _kbHookHandle = IntPtr.Zero;
        if (h != IntPtr.Zero)
            UnhookWindowsHookEx(h);
        _kbHookProc = null;
    }

    private void InstallMouseHook()
    {
        if (_mouseHookHandle != IntPtr.Zero) return;
        _mouseHookProc = MouseHookCallback;
        IntPtr hMod = GetModuleHandle(null);
        _mouseHookHandle = SetWindowsHookEx(WH_MOUSE_LL, _mouseHookProc, hMod, 0);
    }

    private void UninstallMouseHook()
    {
        IntPtr h = _mouseHookHandle;
        _mouseHookHandle = IntPtr.Zero;
        if (h != IntPtr.Zero)
            UnhookWindowsHookEx(h);
        _mouseHookProc = null;
    }

    private IntPtr MouseHookCallback(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode >= 0 && alive && Settings.Overlay && Settings.MiscMapHack && wParam.ToInt32() == WM_LBUTTONDOWN)
        {
            MSLLHOOKSTRUCT info = (MSLLHOOKSTRUCT)Marshal.PtrToStructure(lParam, typeof(MSLLHOOKSTRUCT));
            // Игнорируем собственный SendInput, чтобы не было рекурсии
            if ((info.flags & LLMHF_INJECTED) == 0 && IsTargetForegroundFast())
            {
                if (_minimap.TryHandleClickAsync(info.pt.x, info.pt.y))
                    return (IntPtr)1;
            }
        }
        return CallNextHookEx(_mouseHookHandle, nCode, wParam, lParam);
    }

    private void ActivateMeleeKeyBlock(int vk1, int vk2, double durationMs)
    {
        int norm1 = (vk1 >= 1 && vk1 <= 254) ? ActiveItemsTracker.NormalizeVk(vk1) : 0x51;
        int norm2 = (vk2 >= 1 && vk2 <= 254) ? ActiveItemsTracker.NormalizeVk(vk2) : 0;
        Thread.VolatileWrite(ref _blockedMeleeVk1, norm1);
        Thread.VolatileWrite(ref _blockedMeleeVk2, norm2);
        long until = DateTime.UtcNow.Ticks + (long)(durationMs * TimeSpan.TicksPerMillisecond);
        Interlocked.Exchange(ref _meleeBlockUntilTicks, until);
    }

    private void ClearMeleeKeyBlock()
    {
        Interlocked.Exchange(ref _meleeBlockUntilTicks, 0);
    }

    private bool IsTargetForegroundFast()
    {
        IntPtr fg = GetForegroundWindow();
        if (fg == IntPtr.Zero) return false;
        if (fg == target) return true;
        uint fgPid;
        GetWindowThreadProcessId(fg, out fgPid);
        return fgPid == targetPid;
    }

    private IntPtr KeyboardHookCallback(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode >= 0 && alive && Settings.FakeMeleeEnabled)
        {
            long untilTicks = Interlocked.Read(ref _meleeBlockUntilTicks);
            if (untilTicks != 0)
            {
                if (DateTime.UtcNow.Ticks < untilTicks)
                {
                    int msg = wParam.ToInt32();
                    if (msg == WM_KEYDOWN || msg == WM_SYSKEYDOWN)
                    {
                        uint flags = (uint)Marshal.ReadInt32(lParam, 8);
                        if ((flags & LLKHF_INJECTED) == 0)
                        {
                            int vk = ActiveItemsTracker.NormalizeVk(Marshal.ReadInt32(lParam, 0));
                            int b1 = Thread.VolatileRead(ref _blockedMeleeVk1);
                            int b2 = Thread.VolatileRead(ref _blockedMeleeVk2);
                            if (((b1 != 0 && vk == b1) || (b2 != 0 && vk == b2)) && IsTargetForegroundFast())
                                return (IntPtr)1;
                        }
                    }
                }
                else
                {
                    Interlocked.CompareExchange(ref _meleeBlockUntilTicks, 0, untilTicks);
                }
            }
        }

        return CallNextHookEx(_kbHookHandle, nCode, wParam, lParam);
    }

    private void TriggerParryKey(int vk)
    {
        if (!alive || vk < 1 || vk > 254) return;
        ReleasePendingParryKey();
        lock (_parryInputLock)
        {
            _queuedParryVk = vk;
            _queuedPostReleaseVk1 = 0;
            _queuedPostReleaseVk2 = 0;
        }
        _parryStartEvent.Set();
    }

    private void TriggerFakeMeleeItemKey(int itemVk, int meleeVk1, int meleeVk2)
    {
        if (!alive || itemVk < 1 || itemVk > 254) return;
        if (meleeVk1 < 1 || meleeVk1 > 254) meleeVk1 = 0x51;

        // 1. Arm the 2-second WH_KEYBOARD_LL block on physical melee presses & auto-repeat first.
        ActivateMeleeKeyBlock(meleeVk1, meleeVk2, FakeMeleeBlockDurationMs);

        // 2. Press Item/Ability FIRST while Q is still held (cancels HoldMelee without firing Light Melee),
        //    then release held Q right after inside ParryHoldLoop.
        ReleasePendingParryKey();
        lock (_parryInputLock)
        {
            _queuedParryVk = itemVk;
            _queuedPostReleaseVk1 = meleeVk1;
            _queuedPostReleaseVk2 = (meleeVk2 >= 1 && meleeVk2 <= 254 && meleeVk2 != meleeVk1) ? meleeVk2 : 0;
        }
        _parryStartEvent.Set();
    }

    private void ReleasePendingParryKey()
    {
        lock (_parryInputLock)
        {
            _queuedParryVk = 0;
            _queuedPostReleaseVk1 = 0;
            _queuedPostReleaseVk2 = 0;
        }
        int held = Interlocked.Exchange(ref _activeHeldParryVk, 0);
        if (held >= 1 && held <= 254)
            SendInputVk(held, false);
    }

    private AimStep ComputeStep(float tx, float ty)
    {
        if (Settings.AimSmooth <= 0f || Settings.AimMaxStep <= 0f ||
            float.IsNaN(tx) || float.IsNaN(ty) || float.IsInfinity(tx) || float.IsInfinity(ty))
        {
            return new AimStep { Dx = 0, Dy = 0 };
        }

        int w = viewWidth > 0 ? viewWidth : Width;
        int h = viewHeight > 0 ? viewHeight : Height;
        float cx = w * 0.5f;
        float cy = h * 0.5f;

        float sx = (tx - cx) * Settings.AimSmooth;
        float sy = (ty - cy) * Settings.AimSmooth;

        float maxStep = Settings.AimMaxStep;
        if (sx > maxStep) sx = maxStep;
        else if (sx < -maxStep) sx = -maxStep;

        if (sy > maxStep) sy = maxStep;
        else if (sy < -maxStep) sy = -maxStep;

        return new AimStep
        {
            Dx = (int)Math.Round(sx, MidpointRounding.AwayFromZero),
            Dy = (int)Math.Round(sy, MidpointRounding.AwayFromZero)
        };
    }

    private void ProbeBones(IntPtr skeleton)
    {
        if (mem == null || skeleton == IntPtr.Zero) return;

        ulong skelAddr = unchecked((ulong)skeleton.ToInt64());
        if (!ProcessMemory.IsValidUserAddress(skelAddr) || Offsets.ModelState <= 0)
        {
            Console.WriteLine("ProbeBones skip: skel=0x{0:X}, ModelState={1}", skelAddr, Offsets.ModelState);
            return;
        }

        byte[] buf12 = new byte[12];
        for (int off = 0x70; off <= 0xA0; off += 8)
        {
            ulong ptr = mem.ReadPtr(skelAddr + (ulong)Offsets.ModelState + (ulong)off);
            float vx, vy, vz;
            if (mem.ReadVec3(ptr, buf12, out vx, out vy, out vz))
            {
                Console.WriteLine("0x{0:X2} | ptr=0x{1:X} | ({2:F2}, {3:F2}, {4:F2})", off, ptr, vx, vy, vz);
            }
            else
            {
                Console.WriteLine("0x{0:X2} | ptr=0x{1:X} | <invalid>", off, ptr);
            }
        }
    }

    private Vec3 ReadBone(IntPtr pawn, int index)
    {
        if (mem == null || pawn == IntPtr.Zero || index < 0) return default(Vec3);

        ulong pawnAddr = unchecked((ulong)pawn.ToInt64());
        if (!ProcessMemory.IsValidUserAddress(pawnAddr)) return default(Vec3);

        ulong skeleton = mem.ReadPtr(pawnAddr + (ulong)Offsets.SceneNode);
        if (!ProcessMemory.IsValidUserAddress(skeleton)) return default(Vec3);

        if (Offsets.ModelState <= 0)
        {
            HeroNames.ReadModelPath(mem, skeleton, new byte[0x240]);
            if (Offsets.ModelState <= 0) return default(Vec3);
        }

        ulong boneArray = mem.ReadPtr(skeleton + (ulong)Offsets.ModelState + (ulong)Offsets.BoneArray);
        if (!ProcessMemory.IsValidUserAddress(boneArray)) return default(Vec3);

        byte[] buf12 = new byte[12];
        float x, y, z;
        if (!mem.ReadVec3(boneArray + (ulong)index * 0x20UL, buf12, out x, out y, out z))
            return default(Vec3);
        if (float.IsNaN(x) || float.IsNaN(y) || float.IsNaN(z))
            return default(Vec3);

        return new Vec3 { X = x, Y = y, Z = z };
    }

    private static int GetHeadBoneIndex(string heroName)
    {
        if (!string.IsNullOrEmpty(heroName))
        {
            int mapped;
            if (HeadBone.TryGetValue(heroName, out mapped))
                return mapped;
        }
        return 7;
    }

    private void AimTick()
    {
        if (!Settings.AimEnabled)
        {
            _aimHeld = false;
            return;
        }

        if (!IsTargetForeground())
        {
            _aimHeld = false;
            return;
        }

        _aimHeld = (GetAsyncKeyState(Settings.AimKey) & 0x8000) != 0;
        if (!_aimHeld) return;

        int tgtIdx = SelectTarget();
        if (tgtIdx < 0 || tgtIdx >= _pawns.Length) return;

        TrackedEntity tgtPawn = _pawns[tgtIdx];
        int boneIndex = GetHeadBoneIndex(tgtPawn.Name);

        Vec3 head = ReadBone((IntPtr)(long)tgtPawn.Entity, boneIndex);
        if (head.X == 0f && head.Y == 0f && head.Z == 0f) return;

        int w = viewWidth > 0 ? viewWidth : Width;
        int h = viewHeight > 0 ? viewHeight : Height;
        if (w < 8 || h < 8) return;

        float hx, hy, hw;
        if (!W2S(vm, head.X, head.Y, head.Z, w, h, out hx, out hy, out hw)) return;

        float dx = hx - w * 0.5f;
        float dy = hy - h * 0.5f;
        if (dx * dx + dy * dy < 4f) return;

        AimStep step = ComputeStep(hx, hy);
        if (step.Dx == 0 && step.Dy == 0) return;

        MoveMouse(step.Dx, step.Dy);
    }

    private bool IsTargetForeground()
    {
        IntPtr fg = GetForegroundWindow();
        if (fg == target) return true;
        if (fg == IntPtr.Zero) return false;
        uint fgPid = 0;
        GetWindowThreadProcessId(fg, out fgPid);
        return fgPid != 0 && fgPid == targetPid;
    }

    private static bool W2S(float[] m, float x, float y, float z, int w, int h, out float sx, out float sy, out float cwOut)
    {
        float cx = m[0] * x + m[1] * y + m[2] * z + m[3];
        float cy = m[4] * x + m[5] * y + m[6] * z + m[7];
        float cw = m[12] * x + m[13] * y + m[14] * z + m[15];

        cwOut = cw;
        if (cw < 0.01f)
        {
            sx = 0;
            sy = 0;
            return false;
        }
        sx = w * 0.5f + w * 0.5f * cx / cw;
        sy = h * 0.5f - h * 0.5f * cy / cw;
        return !float.IsNaN(sx) && !float.IsNaN(sy) && !float.IsInfinity(sx) && !float.IsInfinity(sy);
    }

    private static bool HasExcludedNonPawnToken(string lowerDesigner)
    {
        return lowerDesigner.Contains("controller") || lowerDesigner.Contains("trooper") || lowerDesigner.Contains("creep")
            || lowerDesigner.Contains("guardian") || lowerDesigner.Contains("walker") || lowerDesigner.Contains("patron")
            || lowerDesigner.Contains("ability") || lowerDesigner.Contains("weapon") || lowerDesigner.Contains("modifier")
            || lowerDesigner.Contains("projectile");
    }

    private static bool IsHeroOrDummy(string designer)
    {
        if (string.IsNullOrEmpty(designer)) return false;
        string d = designer.ToLowerInvariant();
        if (HasExcludedNonPawnToken(d)) return false;
        return d.Contains("hero") || d.Contains("player") || d.Contains("dummy");
    }

    private ulong EntityAt(ulong chunkArray, int index)
    {
        if (index <= 0) return 0;
        ulong chunk = mem.ReadPtr(chunkArray + (ulong)(8 * (index >> 9)));
        if (chunk == 0) return 0;
        int st = Offsets.Stride;
        if (st <= 0 || st > 0x1000) st = 0x70;
        return mem.ReadPtr(chunk + (ulong)st * (uint)(index & 0x1FF));
    }

    private static bool HasPlayerDesignerSigns(string designer)
    {
        if (string.IsNullOrEmpty(designer)) return false;
        string d = designer.ToLowerInvariant();
        if (HasExcludedNonPawnToken(d) || d.Contains("dummy"))
            return false;
        return d.Contains("player") || d.Contains("hero");
    }

    private static bool IsReasonableTeam(byte team)
    {
        return team == 2 || team == 3;
    }

    private static byte NormalizeTeam(byte rawTeam)
    {
        return IsReasonableTeam(rawTeam) ? rawTeam : (byte)0;
    }

    private bool IsSelfOrOwnController(ulong entity, ulong owner)
    {
        if (localPawn != 0 && entity == localPawn) return true;
        if (localController != 0 && (entity == localController || owner == localController)) return true;
        return false;
    }

    private bool ShouldExcludeByTeam(byte candidateTeam)
    {
        if (!IsReasonableTeam(localTeam)) return false;
        if (!IsReasonableTeam(candidateTeam)) return false;
        return candidateTeam == localTeam;
    }

    private bool ReadU64Fast(ulong address, out ulong value)
    {
        value = 0;
        if (mem == null || !mem.ReadBytes(address, _u64Buf, 8)) return false;
        value = BitConverter.ToUInt64(_u64Buf, 0);
        return true;
    }

    private string ReadValidatedDesigner(ulong entityPtr, Dictionary<ulong, string> designerCache, out ulong identity)
    {
        identity = 0;
        if (mem == null || !ProcessMemory.IsValidUserAddress(entityPtr)) return null;
        if (!ReadU64Fast(entityPtr + 0x10UL, out identity) || !ProcessMemory.IsValidUserAddress(identity)) return null;

        ulong backRef;
        if (!ReadU64Fast(identity, out backRef) || backRef != entityPtr) return null;
        if (Offsets.Designer < 0) return string.Empty;

        ulong dptr;
        if (!ReadU64Fast(identity + (ulong)Offsets.Designer, out dptr) || !ProcessMemory.IsValidUserAddress(dptr)) return null;

        string name;
        if (designerCache != null)
        {
            if (!designerCache.TryGetValue(dptr, out name))
            {
                name = mem.ReadName(dptr, 64);
                designerCache[dptr] = name;
            }
        }
        else
        {
            name = mem.ReadName(dptr, 64);
        }
        return string.IsNullOrEmpty(name) ? null : name;
    }

    private string TryReadEntityDesigner(ulong entityPtr, out ulong identity)
    {
        string name = ReadValidatedDesigner(entityPtr, null, out identity);
        return string.IsNullOrEmpty(name) ? null : name;
    }

    private bool HasValidIdentityAndHealth(ulong entityPtr, Dictionary<ulong, string> designerCache)
    {
        ulong identity;
        string designer = ReadValidatedDesigner(entityPtr, designerCache, out identity);
        if (designer == null)
            return false;
        if (Offsets.Designer >= 0 && !Offsets.IsReadableDesignerName(designer))
            return false;

        int hp;
        return mem.ReadIntFast(entityPtr + (ulong)Offsets.Health, intBuf, out hp)
            && hp > 0 && hp <= 100000;
    }

    private static int CompareTrackedByEntity(TrackedEntity a, TrackedEntity b)
    {
        if (a.Entity < b.Entity) return -1;
        if (a.Entity > b.Entity) return 1;
        return 0;
    }

    private void SyncTrackedAndPrune(List<TrackedEntity> passCandidates, long gen)
    {
        if (passCandidates != null)
        {
            for (int i = 0; i < passCandidates.Count; i++)
            {
                TrackedEntity cand = passCandidates[i];
                if (cand == null || !ProcessMemory.IsValidUserAddress(cand.Entity))
                    continue;
                if (IsSelfOrOwnController(cand.Entity, cand.Owner))
                    continue;

                TrackedEntity existing;
                if (_trackedByEntity.TryGetValue(cand.Entity, out existing))
                {
                    existing.SceneNode = cand.SceneNode;
                    existing.Owner = cand.Owner;
                    existing.EntityIndex = cand.EntityIndex;
                    existing.Team = cand.Team;
                    existing.ViewHeight = cand.ViewHeight;
                    existing.Name = cand.Name;
                    existing.Generation = gen;
                }
                else
                {
                    cand.Generation = gen;
                    _trackedByEntity[cand.Entity] = cand;
                    tracked.Add(cand);
                }
            }
        }

        for (int i = tracked.Count - 1; i >= 0; i--)
        {
            TrackedEntity te = tracked[i];
            bool keep = te != null
                && te.Generation == gen
                && !IsSelfOrOwnController(te.Entity, te.Owner)
                && HasValidIdentityAndHealth(te.Entity, _discoverDesignerCache);

            if (!keep)
            {
                if (te != null)
                    _trackedByEntity.Remove(te.Entity);
                tracked.RemoveAt(i);
            }
        }

        if (tracked.Count > 1)
            tracked.Sort(CompareTrackedByEntity);
    }

    private void UpdateRosterFingerprintAndCheckChange(out bool changed)
    {
        int count = tracked.Count;
        ulong first = count > 0 ? tracked[0].Entity : 0;
        ulong last = count > 0 ? tracked[count - 1].Entity : 0;

        if (!_hasRosterFingerprint)
        {
            _lastRosterCount = count;
            _lastRosterFirst = first;
            _lastRosterLast = last;
            _hasRosterFingerprint = true;
            changed = false;
            return;
        }

        changed = (count != _lastRosterCount || first != _lastRosterFirst || last != _lastRosterLast);
        if (changed)
        {
            _lastRosterCount = count;
            _lastRosterFirst = first;
            _lastRosterLast = last;
        }
    }

    private bool TryValidateLocalController(ulong ctrlPtr)
    {
        ulong identity;
        string designer = TryReadEntityDesigner(ctrlPtr, out identity);
        return !string.IsNullOrEmpty(designer)
            && designer.IndexOf("player_controller", StringComparison.OrdinalIgnoreCase) >= 0;
    }

    private static bool IsValidSteam64(ulong v)
    {
        return (v >> 32) == 0x01100001UL && (v & 0xFFFFFFFFUL) != 0;
    }

    private bool TryReadControllerSteamId(ulong ctrlPtr, out ulong steamId)
    {
        steamId = 0;
        if (mem == null || !ProcessMemory.IsValidUserAddress(ctrlPtr))
            return false;

        if (_cachedCtrlSteamIdOff >= 0)
        {
            ulong cachedVal;
            if (ReadU64Fast(ctrlPtr + (ulong)_cachedCtrlSteamIdOff, out cachedVal) && IsValidSteam64(cachedVal))
            {
                steamId = cachedVal;
                return true;
            }
        }

        const int scanStart = 0x580;
        const int scanLen = 0x380;
        if (!mem.ReadBytes(ctrlPtr + (ulong)scanStart, _ctrlSteamScanBuf, scanLen))
            return false;

        for (int off = 0; off + 8 <= scanLen; off += 4)
        {
            ulong val = BitConverter.ToUInt64(_ctrlSteamScanBuf, off);
            if (IsValidSteam64(val))
            {
                _cachedCtrlSteamIdOff = scanStart + off;
                steamId = val;
                return true;
            }
        }
        return false;
    }

    private bool ShouldAcceptControllerCandidate(ulong ctrlPtr)
    {
        if (!TryValidateLocalController(ctrlPtr))
            return false;
        if (_cachedLocalSteamId != 0)
        {
            ulong sid;
            if (TryReadControllerSteamId(ctrlPtr, out sid) && sid != _cachedLocalSteamId)
                return false;
        }
        return true;
    }

    private void ProbeLocalControllerState(bool allowRvaFallbackResolve, out ulong ctrl, out bool lcOk)
    {
        ctrl = (Offsets.LocalController != 0) ? mem.ReadPtr(module + Offsets.LocalController) : 0;
        lcOk = (Offsets.LocalController != 0)
            && Offsets.ValidateLocalController(mem, Offsets.LocalController, module)
            && ShouldAcceptControllerCandidate(ctrl);

        if (lcOk)
        {
            localController = ctrl;
            ulong sid;
            if (TryReadControllerSteamId(ctrl, out sid))
                _cachedLocalSteamId = sid;
            _localControllerValidNow = true;
            Offsets.ConfirmLocalControllerRva();
            return;
        }

        if (allowRvaFallbackResolve)
        {
            DateTime nowLc = DateTime.UtcNow;
            if (_lastLcRvaRetryUtc == DateTime.MinValue ||
                (nowLc - _lastLcRvaRetryUtc).TotalMilliseconds >= LocalRetryCooldownMs)
            {
                _lastLcRvaRetryUtc = nowLc;
                ulong resolvedCtrl = Offsets.ResolveLocalControllerOnly(mem, module, moduleSize);
                if (ProcessMemory.IsValidUserAddress(resolvedCtrl) && ShouldAcceptControllerCandidate(resolvedCtrl))
                {
                    ctrl = resolvedCtrl;
                    lcOk = true;
                    localController = resolvedCtrl;
                    ulong sid;
                    if (TryReadControllerSteamId(resolvedCtrl, out sid))
                        _cachedLocalSteamId = sid;
                    _localControllerValidNow = true;
                    return;
                }
            }
        }

        if (localController != 0 && TryValidateLocalController(localController))
        {
            ctrl = localController;
            _localControllerValidNow = true;
            ulong sid;
            if (_cachedLocalSteamId == 0 && TryReadControllerSteamId(localController, out sid))
                _cachedLocalSteamId = sid;
            Offsets.ReportDynamicLocalController("cache", false);
            return;
        }

        _localControllerValidNow = false;
        Offsets.LcValid = false;
    }

    private bool TryValidateLocalPawn(ulong pawnPtr, out ulong validNode, out byte validTeam)
    {
        validNode = 0;
        validTeam = 0;

        ulong identity;
        string designer = TryReadEntityDesigner(pawnPtr, out identity);
        if (!HasPlayerDesignerSigns(designer))
            return false;

        int hp;
        if (!mem.ReadIntFast(pawnPtr + (ulong)Offsets.Health, intBuf, out hp))
            return false;
        if (hp <= 0 || hp > 100000)
            return false;

        ulong node = mem.ReadPtr(pawnPtr + (ulong)Offsets.SceneNode);
        if (!ProcessMemory.IsValidUserAddress(node))
            return false;

        float x, y, z;
        if (!mem.ReadVec3(node + (ulong)Offsets.AbsOrigin, vecBuf, out x, out y, out z))
            return false;
        if (float.IsNaN(x) || float.IsNaN(y) || float.IsNaN(z)
            || Math.Abs(x) > 30000f || Math.Abs(y) > 30000f || Math.Abs(z) > 30000f)
            return false;

        byte rawTeam = 0;
        if (mem.ReadBytes(pawnPtr + (ulong)Offsets.TeamNum, _u8Buf, 1))
            rawTeam = _u8Buf[0];

        validNode = node;
        validTeam = NormalizeTeam(rawTeam);
        return true;
    }

    private ulong ReadValidatedWorldEntity(ulong chunkArray)
    {
        if (mem == null || !ProcessMemory.IsValidUserAddress(chunkArray)) return 0;
        ulong chunk0 = mem.ReadPtr(chunkArray);
        if (!ProcessMemory.IsValidUserAddress(chunk0)) return 0;

        ulong e0 = mem.ReadPtr(chunk0);
        if (!ProcessMemory.IsValidUserAddress(e0)) return 0;

        ulong id0 = mem.ReadPtr(e0 + 0x10);
        if (id0 != chunk0) return 0;

        if (Offsets.Designer >= 0)
        {
            ulong dptr = mem.ReadPtr(id0 + (ulong)Offsets.Designer);
            if (!ProcessMemory.IsValidUserAddress(dptr)) return 0;
            string name = mem.ReadName(dptr, 32);
            if (!string.Equals(name, "worldent", StringComparison.OrdinalIgnoreCase))
                return 0;
        }
        return e0;
    }

    private bool DetectMapChange(ulong list, ulong chunkArray)
    {
        if (!ProcessMemory.IsValidUserAddress(list) || !ProcessMemory.IsValidUserAddress(chunkArray))
            return false;

        if (_mapListPtr != 0 && list != _mapListPtr)
        {
            _mapListPtr = list;
            _mapWorldEnt = ReadValidatedWorldEntity(chunkArray);
            return true;
        }
        if (_mapListPtr == 0)
            _mapListPtr = list;

        ulong worldEnt = ReadValidatedWorldEntity(chunkArray);
        if (worldEnt == 0)
            return false;

        if (_mapWorldEnt != 0 && worldEnt != _mapWorldEnt)
        {
            _mapWorldEnt = worldEnt;
            return true;
        }
        if (_mapWorldEnt == 0)
            _mapWorldEnt = worldEnt;

        return false;
    }

    private bool IsCachedEntityListAlive(
        ulong listPtr,
        DateTime now,
        out ulong chunkArray,
        out bool cheapPassed,
        out bool performedDeepScan)
    {
        chunkArray = 0;
        cheapPassed = false;
        performedDeepScan = false;
        if (!ProcessMemory.IsValidUserAddress(listPtr)) return false;

        bool deepDue = (_lastDeepListVerifyUtc == DateTime.MinValue
            || (now - _lastDeepListVerifyUtc).TotalMilliseconds >= DeepListVerifyIntervalMs);

        int detStride;
        bool alive = Offsets.CheckCachedEntityListAlive(
            mem,
            listPtr,
            Offsets.Stride,
            deepDue,
            out chunkArray,
            out detStride,
            out cheapPassed,
            out performedDeepScan);

        if (performedDeepScan)
            _lastDeepListVerifyUtc = now;

        if (!alive)
            return false;

        if (detStride > 0 && detStride != Offsets.Stride)
        {
            Offsets.Stride = detStride;
            Offsets.StrideAutoDetected = true;
        }
        return true;
    }

    private static string FormatRejectReason(Offsets.CandidateRejectReason reason)
    {
        switch (reason)
        {
            case Offsets.CandidateRejectReason.Chunks:     return "чанки";
            case Offsets.CandidateRejectReason.Identities: return "идент";
            case Offsets.CandidateRejectReason.Designers:  return "диз";
            case Offsets.CandidateRejectReason.Owner:      return "влад";
            default:                                       return "-";
        }
    }

    private void UpdateDiagSummaryThrottled(
        DateTime nowUtc,
        bool listOk,
        ulong activeListPtr,
        bool lcReady,
        bool vmOk,
        int espCount)
    {
        if (_lastDiagSummaryUtc != DateTime.MinValue &&
            (nowUtc - _lastDiagSummaryUtc).TotalMilliseconds < DiagSummaryIntervalMs)
        {
            return;
        }

        _lastDiagSummaryUtc = nowUtc;
        ulong displayPtr = listOk ? activeListPtr : _lastRawEntityListPtr;
        string elSrc = Offsets.EntityListSource;
        string lcSrc = Offsets.LocalControllerSource;
        int acc = Offsets.SessionAcceptedCandidates;
        int rej = Offsets.SessionRejectedCandidates;
        int rejChunks = Offsets.RejectChunksCount;
        int rejId = Offsets.RejectIdentitiesCount;
        int rejDes = Offsets.RejectDesignersCount;
        int rejOwner = Offsets.RejectOwnerCount;
        string lastReason = FormatRejectReason(Offsets.LastRejectReason);
        string firstDes = Offsets.FirstChunkDesigner;
        if (string.IsNullOrEmpty(firstDes))
            firstDes = "-";

        StringBuilder sb = new StringBuilder(160);
        sb.Append("EL:").Append(listOk ? "OK" : "ERR")
          .Append('(').Append(elSrc)
          .Append("=0x").Append(displayPtr.ToString("X", CultureInfo.InvariantCulture)).Append(')')
          .Append(" LC:").Append(lcReady ? "1" : "0")
          .Append('(').Append(lcSrc).Append(')');

        if (!listOk)
            sb.Append(vmOk ? " VM:OK" : " VM:ERR");
        else
            sb.Append(localPawn != 0 ? " P:OK" : " P:0")
              .Append(" T:").Append(localTeam.ToString(CultureInfo.InvariantCulture));

        sb.Append(" | Сп:").Append(_listAliveNow ? "1" : "0")
          .Append(" Ош:").Append(_consecutiveReadFailures.ToString(CultureInfo.InvariantCulture))
          .Append(" Найд:").Append(_lastPassFoundCount.ToString(CultureInfo.InvariantCulture))
          .Append(" Зап:").Append(_lastCleanListCount.ToString(CultureInfo.InvariantCulture));

        if (listOk)
            sb.Append(" Э:").Append(espCount.ToString(CultureInfo.InvariantCulture));

        sb.Append(" | Канд:+").Append(acc.ToString(CultureInfo.InvariantCulture))
          .Append("/-").Append(rej.ToString(CultureInfo.InvariantCulture));
        if (rej > 0 || !listOk)
            sb.Append('(').Append(lastReason).Append(')');
        sb.Append(" Ч:").Append(rejChunks.ToString(CultureInfo.InvariantCulture))
          .Append(" И:").Append(rejId.ToString(CultureInfo.InvariantCulture))
          .Append(" Д:").Append(rejDes.ToString(CultureInfo.InvariantCulture))
          .Append(" В:").Append(rejOwner.ToString(CultureInfo.InvariantCulture))
          .Append(" | Диз:").Append(firstDes);

        diagSummary = sb.ToString();
    }

    private void PublishListErrorSnapshot(bool lcOk, bool vmOk)
    {
        _aimHeld = false;
        DateTime now = DateTime.UtcNow;
        if (localPawn != 0)
            pawnCombatCounter.RefreshOwnParryState(mem, module, moduleSize, localPawn);
        bool needSlotTracker = (Settings.Overlay && (Settings.ActiveItemsOverlay || Settings.AbilitiesOverlay))
            || (Settings.FakeMeleeEnabled && (Settings.FakeMeleeType == Settings.FakeMeleeTypeItem || Settings.FakeMeleeType == Settings.FakeMeleeTypeAbility));
        if (needSlotTracker)
            activeItemsTracker.Update(mem, module, moduleSize, 0, 0, _cachedLocalSteamId, now);

        UpdateDiagSummaryThrottled(now, false, _lastActiveListPtr, lcOk || _localControllerValidNow, vmOk, 0);

        bool hadBoxes;
        lock (syncLock)
        {
            hadBoxes = snapshot != null && snapshot.Count > 0;
        }

        string diagNow = diagSummary;
        bool diagChanged = !string.Equals(diagNow, _lastPublishedErrorDiag, StringComparison.Ordinal);
        bool due = (_lastErrorPublishUtc == DateTime.MinValue)
            || ((now - _lastErrorPublishUtc).TotalMilliseconds >= ErrorSnapshotPublishIntervalMs);

        if (hadBoxes || diagChanged || due)
        {
            _lastErrorPublishUtc = now;
            _lastPublishedErrorDiag = diagNow;
            PublishSnapshot(EmptyBoxes, BuildCombatSnapshot(), true);
        }
    }

    private CombatHudSnapshot BuildCombatSnapshot()
    {
        CombatHudSnapshot s;
        s.OwnMelee = pawnCombatCounter.OwnMeleeCount;
        s.OwnParry = pawnCombatCounter.OwnParryCount;
        s.OwnCombatState = pawnCombatCounter.OwnCombatStateRaw;
        s.OwnParryReady = pawnCombatCounter.OwnParryReady;
        s.OwnParrying = pawnCombatCounter.OwnParrying;
        s.ParryStatus = pawnCombatCounter.ParryStatus;
        s.HasParryAngle = pawnCombatCounter.HasAutoParryAngle;
        s.ParryAngleDeg = pawnCombatCounter.AutoParryAngleDeg;
        s.EnemyMelee = pawnCombatCounter.EnemyMeleeCount;
        s.EnemyParry = pawnCombatCounter.EnemyParryCount;
        s.EnemyCombatState = pawnCombatCounter.NearestEnemyCombatStateRaw;
        s.HasEnemyCombatState = pawnCombatCounter.HasNearestEnemyCombatState;
        s.ReadFailures = _consecutiveReadFailures;
        s.ListAlive = _listAliveNow;
        s.PassFound = _lastPassFoundCount;
        s.ListCount = _lastCleanListCount;
        s.DiagLine = diagSummary;
        s.TickEnemies = pawnCombatCounter.CopyTickEnemiesSnapshot();
        s.ActiveItems = Settings.ActiveItemsOverlay ? activeItemsTracker.CopySnapshot() : null;
        s.Abilities = Settings.AbilitiesOverlay ? activeItemsTracker.CopyAbilitiesSnapshot() : null;
        return s;
    }

    private bool CanStartFullModuleScan(DateTime now)
    {
        if (_tableScannedThisFrame)
            return false;
        if (Thread.VolatileRead(ref _fullScanInFlight) != 0)
            return false;
        if (_lastFullRecoveryUtc != DateTime.MinValue &&
            (now - _lastFullRecoveryUtc).TotalMilliseconds < FullScanMinIntervalMs)
        {
            return false;
        }

        int countInWindow = 0;
        if (_fullScanHist0 != DateTime.MinValue && (now - _fullScanHist0).TotalMilliseconds < FullScanWindowMs)
            countInWindow++;
        if (_fullScanHist1 != DateTime.MinValue && (now - _fullScanHist1).TotalMilliseconds < FullScanWindowMs)
            countInWindow++;
        return countInWindow < MaxFullScansPerWindow;
    }

    private bool TryStartFullModuleScanAsync(DateTime now, bool resetStaleBindingsIfPawnInvalid)
    {
        if (!CanStartFullModuleScan(now))
            return false;
        if (Interlocked.CompareExchange(ref _fullScanInFlight, 1, 0) != 0)
            return false;

        _lastFullRecoveryUtc = now;
        _fullScanHist0 = _fullScanHist1;
        _fullScanHist1 = now;

        if (resetStaleBindingsIfPawnInvalid)
        {
            ulong checkNode;
            byte checkTeam;
            bool ownPawnValid = (localPawn != 0) && TryValidateLocalPawn(localPawn, out checkNode, out checkTeam);
            if (!ownPawnValid)
            {
                Offsets.Controller = 0x1050;
                Offsets.ModelName = -1;
                Offsets.ModelState = Offsets.ModelName - 0xA8;
            }
        }

        Thread scanThread = new Thread(delegate()
        {
            try
            {
                Offsets.ResolveForProcess(mem, module, moduleSize);
                _fullScanFinishedPending = true;
            }
            catch { }
            finally
            {
                _lastFullRecoveryUtc = DateTime.UtcNow;
                Thread.VolatileWrite(ref _fullScanInFlight, 0);
            }
        });
        scanThread.IsBackground = true;
        scanThread.Start();
        return true;
    }

    private bool TryRunQuickCandidateResolve(DateTime now, bool forceAllowAfterSavedProbe = false)
    {
        if (_tableScannedThisFrame && !forceAllowAfterSavedProbe)
            return false;
        if (_lastQuickReResolveUtc != DateTime.MinValue &&
            (now - _lastQuickReResolveUtc).TotalMilliseconds < QuickResolveMinCooldownMs)
        {
            return false;
        }

        _lastQuickReResolveUtc = now;
        return Offsets.ResolveQuick(mem, module, moduleSize, _lastBadCandidateListPtr);
    }

    private void ReResolveAndRebindLocal(
        bool resetCountersAndCaches,
        bool updateWorldBaseline,
        bool allowFullModuleScan,
        ulong listHint,
        ulong chunkHint,
        out ulong outList,
        out ulong outChunkArray,
        out bool outListOk,
        out bool outVmOk,
        out ulong outCtrl,
        out bool outLcOk)
    {
        if (resetCountersAndCaches)
        {
            ReleasePendingParryKey();
            pawnCombatCounter.Reset();
            activeItemsTracker.Reset(false);
            ResetFakeMeleeCameraTurn();
            _fakeCamSwingDone = false;
            ResetFakeMeleeItemState();
            _fakeItemSwingDone = false;
            ClearMeleeKeyBlock();

            tracked.Clear();
            _trackedByEntity.Clear();
            _discoverGeneration = 0;
            _lastPassFoundCount = 0;
            _lastCleanListCount = 0;
            _hasRosterFingerprint = false;
            _lastRosterCount = 0;
            _lastRosterFirst = 0;
            _lastRosterLast = 0;
            _pawns = new TrackedEntity[0];
            _nearbyEnemies.Clear();
            _cheapListInvalidSinceUtc = DateTime.MinValue;
            _lastWatchdogUtc = DateTime.MinValue;
            _pendingPostPressDiscover = false;
            _pendingRosterRescan = false;
            _lastDeepListVerifyUtc = DateTime.MinValue;
            _lastBadCandidateListPtr = 0;
            _lastCandidateProbeUtc = DateTime.MinValue;
            _lastLocalProbeUtc = DateTime.MinValue;
            lastDiscoverTime = DateTime.MinValue;
        }

        DateTime nowResolve = DateTime.UtcNow;
        bool fullScanStarted = false;
        if (allowFullModuleScan)
        {
            fullScanStarted = TryStartFullModuleScanAsync(nowResolve, true);
        }

        if (!fullScanStarted && TryRunQuickCandidateResolve(nowResolve, false))
        {
            _lastBadCandidateListPtr = 0;
            _lastCandidateProbeUtc = DateTime.MinValue;
        }

        _consecutiveDiscoverFailures = 0;
        _consecutiveListProbeFailures = 0;

        TryProbeEntityListAndMatrix(out outList, out outChunkArray, out outListOk, out outVmOk);
        _listAliveNow = outListOk;
        if (outListOk || resetCountersAndCaches)
            _consecutiveReadFailures = 0;

        ProbeLocalControllerState(false, out outCtrl, out outLcOk);

        if (outListOk && ProcessMemory.IsValidUserAddress(outChunkArray))
        {
            bool unusedRosterChanged;
            bool unusedDiscoverFailed;
            DiscoverEntities(outList, outCtrl, outChunkArray, outLcOk, false, true, out unusedRosterChanged, out unusedDiscoverFailed);
            lastDiscoverTime = DateTime.UtcNow;
        }

        if (updateWorldBaseline && ProcessMemory.IsValidUserAddress(outList))
        {
            _mapListPtr = outList;
            _mapWorldEnt = ProcessMemory.IsValidUserAddress(outChunkArray)
                ? ReadValidatedWorldEntity(outChunkArray)
                : 0;
        }
        else if (resetCountersAndCaches && ProcessMemory.IsValidUserAddress(listHint))
        {
            _mapListPtr = listHint;
            _mapWorldEnt = ProcessMemory.IsValidUserAddress(chunkHint)
                ? ReadValidatedWorldEntity(chunkHint)
                : 0;
        }
        else if (resetCountersAndCaches)
        {
            _mapListPtr = 0;
            _mapWorldEnt = 0;
        }

        needFullUpload = true;
    }

    private void RefreshListAndControllerAfterPress(
        ref ulong list,
        ref ulong chunkArray,
        ref bool listOk,
        ref ulong ctrl,
        ref bool lcOk)
    {
        ulong freshList = (Offsets.EntityList != 0) ? mem.ReadPtr(module + Offsets.EntityList) : 0;
        _lastRawEntityListPtr = freshList;
        ulong goodChunk = ProcessMemory.IsValidUserAddress(_goodEntityListPtr)
            ? Offsets.GetChunkArrayFromFlag(_goodEntityListPtr, Offsets.EntityListUsesHolderOffset)
            : 0;
        if (ProcessMemory.IsValidUserAddress(goodChunk))
        {
            list = _goodEntityListPtr;
            chunkArray = goodChunk;
            listOk = true;
            _lastActiveListPtr = list;
        }
        else if (ProcessMemory.IsValidUserAddress(freshList))
        {
            list = freshList;
            ulong candChunk = Offsets.GetChunkArrayFromFlag(freshList, Offsets.EntityListUsesHolderOffset);
            if (ProcessMemory.IsValidUserAddress(candChunk))
                chunkArray = candChunk;
            listOk = true;
            _lastActiveListPtr = list;
        }
        else
        {
            listOk = false;
        }
        _listAliveNow = listOk;

        ulong freshCtrl = (Offsets.LocalController != 0) ? mem.ReadPtr(module + Offsets.LocalController) : 0;
        ctrl = freshCtrl;
        if (ProcessMemory.IsValidUserAddress(freshCtrl))
        {
            DateTime nowPress = DateTime.UtcNow;
            bool canRetryLocal = (_lastLocalProbeUtc == DateTime.MinValue
                || (nowPress - _lastLocalProbeUtc).TotalMilliseconds >= LocalRetryCooldownMs);
            if (freshCtrl == localController || canRetryLocal)
            {
                if (ShouldAcceptControllerCandidate(freshCtrl))
                {
                    localController = freshCtrl;
                    _localControllerValidNow = true;
                    lcOk = true;
                    Offsets.ConfirmLocalControllerRva();
                }
                else
                {
                    if (freshCtrl != localController)
                        _lastLocalProbeUtc = nowPress;
                    if (localController != 0 && TryValidateLocalController(localController))
                    {
                        ctrl = localController;
                        _localControllerValidNow = true;
                        lcOk = true;
                    }
                    else
                    {
                        lcOk = false;
                        _localControllerValidNow = false;
                    }
                }
            }
        }
        else if (localController != 0 && TryValidateLocalController(localController))
        {
            ctrl = localController;
            _localControllerValidNow = true;
            lcOk = true;
        }
        else
        {
            lcOk = false;
            _localControllerValidNow = false;
        }

        _pendingPostPressDiscover = true;
    }

    private bool CheckAndRunListWatchdog(
        DateTime now,
        ref ulong list,
        ref ulong chunkArray,
        ref bool outListOk,
        ref bool vmOk,
        ref ulong ctrl,
        ref bool lcOk)
    {
        if (_cheapListInvalidSinceUtc == DateTime.MinValue)
            return false;
        if ((now - _cheapListInvalidSinceUtc).TotalMilliseconds < ListBrokenWatchdogMs)
            return false;
        if (_lastWatchdogUtc != DateTime.MinValue &&
            (now - _lastWatchdogUtc).TotalMilliseconds < FullScanMinIntervalMs)
        {
            return false;
        }
        if (!CanStartFullModuleScan(now))
            return false;

        _lastWatchdogUtc = now;
        return TryStartFullModuleScanAsync(now, true);
    }

    private void PerformFullResetAndResolve(bool updateWorldBaseline, ulong list, ulong chunkArray)
    {
        ulong outList, outChunk, outCtrl;
        bool outListOk, outVmOk, outLcOk;
        ReResolveAndRebindLocal(
            true,
            updateWorldBaseline,
            true,
            list,
            chunkArray,
            out outList,
            out outChunk,
            out outListOk,
            out outVmOk,
            out outCtrl,
            out outLcOk);
    }

    private void Loop()
    {
        while (alive)
        {
            try
            {
                if (!resolvedOnce)
                {
                    Offsets.ResetSessionDiagnostics();
                    DateTime initNow = DateTime.UtcNow;
                    TryRunQuickCandidateResolve(initNow);
                    if (!Offsets.ElValid || !Offsets.LcValid || !Offsets.VmValid)
                        TryStartFullModuleScanAsync(initNow, true);
                    resolvedOnce = true;
                }

                if (!Settings.Overlay || !overlayVisibleState)
                {
                    _resetKeyDown = false;
                    ReleasePendingParryKey();
                    bool hadItems;
                    lock (syncLock)
                    {
                        hadItems = snapshot.Count > 0;
                        if (hadItems) snapshot = new List<Box>();
                    }
                    if (hadItems) Interlocked.Increment(ref snapshotVersion);
                    Thread.Sleep(50);
                    continue;
                }

                FastUpdate();
            }
            catch { }
            Thread.Sleep(8);
        }
    }

    private static void AddUniqueControllerCandidate(
        List<ControllerCandidate> list,
        Dictionary<ulong, int> indexMap,
        ulong entity,
        int entityIndex,
        int handle)
    {
        if (entity == 0 || indexMap.ContainsKey(entity))
            return;
        indexMap[entity] = list.Count;
        ControllerCandidate cc = new ControllerCandidate();
        cc.Entity = entity;
        cc.EntityIndex = entityIndex;
        cc.Handle = handle;
        cc.SteamId = 0;
        list.Add(cc);
    }

    private static bool IsValidCameraLocalPawnProjection(
        float[] matrix,
        float x,
        float y,
        float z,
        float viewHeight,
        int w,
        int h,
        out int camScore)
    {
        camScore = 0;
        if (w < 8 || h < 8 || !Offsets.IsValidViewMatrixArray(matrix))
            return false;

        float sx, sy, cw;
        if (!W2S(matrix, x, y, z + viewHeight * 0.55f, w, h, out sx, out sy, out cw))
            return false;
        if (cw < 8f || cw > 340f)
            return false;

        float dxNorm = Math.Abs(sx - w * 0.5f) / Math.Max(1f, w * 0.5f);
        if (dxNorm > 0.70f || sy < -h * 0.05f || sy > h * 1.15f)
            return false;

        int penalty = (int)(dxNorm * 140f + cw * 0.35f);
        camScore = Math.Max(50, 420 - penalty);
        return true;
    }

    private bool DoesControllerBufferHoldPawn(byte[] cBuf, int pawnHandle, int pawnIdx, ulong chunkArray, ulong pawnPtr)
    {
        if (cBuf == null) return false;
        for (int off = 0; off + 4 <= cBuf.Length; off += 4)
        {
            int hVal = BitConverter.ToInt32(cBuf, off);
            if (hVal == 0 || hVal == -1) continue;
            if (pawnHandle != 0 && pawnHandle != -1 && hVal == pawnHandle)
                return true;
            if (pawnIdx > 0 && (hVal & 0x7FFF) == pawnIdx && (((uint)hVal >> 15) != 0)
                && EntityAt(chunkArray, pawnIdx) == pawnPtr)
            {
                return true;
            }
        }
        return false;
    }

    private bool TryMatchLocalControllerAndPawnFromTable(
        ulong chunkArray,
        List<ControllerCandidate> tableCtrls,
        Dictionary<ulong, int> ctrlIndexMap,
        List<TrackedEntity> passCandidates,
        ulong existingValidPawn,
        out ulong matchedCtrl,
        out ulong matchedPawn,
        out ulong matchedSteamId)
    {
        matchedCtrl = 0;
        matchedPawn = 0;
        matchedSteamId = 0;

        if (tableCtrls.Count == 0)
        {
            List<ulong> fallback = Offsets.CollectPlayerControllers(mem, module, moduleSize, chunkArray);
            for (int i = 0; i < fallback.Count; i++)
            {
                ulong ce = fallback[i];
                int h = Offsets.ReadEntityHandle(mem, ce);
                AddUniqueControllerCandidate(tableCtrls, ctrlIndexMap, ce, h & 0x7FFF, h);
            }
        }
        if (tableCtrls.Count == 0)
            return false;

        List<ulong> allCtrlPtrs = new List<ulong>(tableCtrls.Count);
        int humanCtrlCount = 0;
        int steamMatchedIdx = -1;
        for (int i = 0; i < tableCtrls.Count; i++)
        {
            ControllerCandidate cc = tableCtrls[i];
            if (cc.Handle == 0 || cc.Handle == -1)
            {
                cc.Handle = Offsets.ReadEntityHandle(mem, cc.Entity);
                if (cc.EntityIndex <= 0 && cc.Handle != 0 && cc.Handle != -1)
                    cc.EntityIndex = cc.Handle & 0x7FFF;
            }
            ulong sid;
            if (TryReadControllerSteamId(cc.Entity, out sid))
            {
                cc.SteamId = sid;
                humanCtrlCount++;
                if (_cachedLocalSteamId != 0 && sid == _cachedLocalSteamId)
                    steamMatchedIdx = i;
            }
            tableCtrls[i] = cc;
            allCtrlPtrs.Add(cc.Entity);
        }

        bool[] isUniqueCtrl = new bool[tableCtrls.Count];
        int uniqueCtrlCount = 0;
        int singleUniqueCtrlIdx = -1;
        for (int i = 0; i < tableCtrls.Count; i++)
        {
            bool u = (tableCtrls.Count == 1)
                || Offsets.VerifyUniqueLocalController(mem, tableCtrls[i].Entity, allCtrlPtrs);
            isUniqueCtrl[i] = u;
            if (u)
            {
                uniqueCtrlCount++;
                singleUniqueCtrlIdx = i;
            }
        }

        List<PawnMatchCandidate> candPawns = new List<PawnMatchCandidate>(passCandidates.Count + 1);
        if (existingValidPawn != 0)
        {
            ulong eNode = mem.ReadPtr(existingValidPawn + (ulong)Offsets.SceneNode);
            float ex = 0f, ey = 0f, ez = 0f;
            if (ProcessMemory.IsValidUserAddress(eNode))
                mem.ReadVec3(eNode + (ulong)Offsets.AbsOrigin, vecBuf, out ex, out ey, out ez);
            int eh = Offsets.ReadEntityHandle(mem, existingValidPawn);
            int ch = (Offsets.Controller >= 0) ? mem.ReadInt(existingValidPawn + (ulong)Offsets.Controller) : 0;
            PawnMatchCandidate selfCand = new PawnMatchCandidate();
            selfCand.Entity = existingValidPawn;
            selfCand.EntityIndex = (eh != 0 && eh != -1) ? (eh & 0x7FFF) : 0;
            selfCand.EntHandle = eh;
            selfCand.CtrlHandle = ch;
            selfCand.HasPlayerDesigner = true;
            selfCand.X = ex;
            selfCand.Y = ey;
            selfCand.Z = ez;
            selfCand.ViewHeight = 72f;
            selfCand.PassIndex = -1;
            candPawns.Add(selfCand);
        }

        for (int i = 0; i < passCandidates.Count; i++)
        {
            TrackedEntity te = passCandidates[i];
            if (te == null || te.Entity == 0 || te.Entity == existingValidPawn) continue;
            ulong nTmp;
            byte tTmp;
            if (!TryValidateLocalPawn(te.Entity, out nTmp, out tTmp)) continue;

            PawnMatchCandidate pc = new PawnMatchCandidate();
            pc.Entity = te.Entity;
            pc.EntityIndex = te.EntityIndex;
            pc.EntHandle = Offsets.ReadEntityHandle(mem, te.Entity);
            pc.CtrlHandle = te.CtrlHandle;
            pc.HasPlayerDesigner = te.HasPlayerDesigner;
            pc.X = te.OriginX;
            pc.Y = te.OriginY;
            pc.Z = te.OriginZ;
            pc.ViewHeight = te.ViewHeight;
            pc.PassIndex = i;
            candPawns.Add(pc);
        }

        byte[][] ctrlBufs = new byte[tableCtrls.Count][];
        int bestScore = int.MinValue;
        int bestCtrlIdx = -1;
        PawnMatchCandidate bestPawn = null;
        int bestScannedCtrlOff = -1;

        for (int p = 0; p < candPawns.Count; p++)
        {
            PawnMatchCandidate pc = candPawns[p];
            int matchedCIdx = -1;
            int matchedBackHandle = 0;
            int scannedCtrlOff = -1;

            if (pc.CtrlHandle != 0 && pc.CtrlHandle != -1)
            {
                int cSlotIdx = pc.CtrlHandle & 0x7FFF;
                for (int c = 0; c < tableCtrls.Count; c++)
                {
                    if (tableCtrls[c].EntityIndex == cSlotIdx && EntityAt(chunkArray, cSlotIdx) == tableCtrls[c].Entity)
                    {
                        matchedCIdx = c;
                        matchedBackHandle = pc.CtrlHandle;
                        break;
                    }
                }
            }

            if (matchedCIdx < 0)
            {
                int owner51C = mem.ReadInt(pc.Entity + 0x51CUL);
                if (owner51C != 0 && owner51C != -1)
                {
                    int oSlotIdx = owner51C & 0x7FFF;
                    for (int c = 0; c < tableCtrls.Count; c++)
                    {
                        if (tableCtrls[c].EntityIndex == oSlotIdx && EntityAt(chunkArray, oSlotIdx) == tableCtrls[c].Entity)
                        {
                            matchedCIdx = c;
                            matchedBackHandle = owner51C;
                            break;
                        }
                    }
                }
            }

            if (matchedCIdx < 0 && mem.ReadBytes(pc.Entity + 0x600UL, pawnScanBuf, pawnScanBuf.Length))
            {
                for (int off = 0; off + 4 <= pawnScanBuf.Length && matchedCIdx < 0; off += 4)
                {
                    int hVal = BitConverter.ToInt32(pawnScanBuf, off);
                    if (hVal == 0 || hVal == -1) continue;
                    int hIdx = hVal & 0x7FFF;
                    if (hIdx <= 0) continue;

                    for (int c = 0; c < tableCtrls.Count; c++)
                    {
                        ControllerCandidate cc = tableCtrls[c];
                        bool exactH = (cc.Handle != 0 && cc.Handle != -1 && hVal == cc.Handle);
                        bool idxH = (cc.EntityIndex == hIdx && (((uint)hVal >> 15) != 0) && EntityAt(chunkArray, hIdx) == cc.Entity);
                        if (exactH || idxH)
                        {
                            matchedCIdx = c;
                            matchedBackHandle = hVal;
                            scannedCtrlOff = 0x600 + off;
                            break;
                        }
                    }
                }
            }

            if (matchedCIdx < 0)
                continue;

            ControllerCandidate linkedCtrl = tableCtrls[matchedCIdx];
            bool exactIdMatch = (linkedCtrl.Handle != 0 && linkedCtrl.Handle != -1 && matchedBackHandle == linkedCtrl.Handle);

            if (ctrlBufs[matchedCIdx] == null)
            {
                byte[] b = new byte[0x1200];
                if (mem.ReadBytes(linkedCtrl.Entity + 0x400UL, b, b.Length))
                    ctrlBufs[matchedCIdx] = b;
            }
            bool forwardMatch = DoesControllerBufferHoldPawn(ctrlBufs[matchedCIdx], pc.EntHandle, pc.EntityIndex, chunkArray, pc.Entity);

            if (!exactIdMatch && !forwardMatch && tableCtrls.Count > 1)
                continue;

            bool isOwnValidPawn = (existingValidPawn != 0 && pc.Entity == existingValidPawn);
            bool matchesSteamId = (_cachedLocalSteamId != 0 && linkedCtrl.SteamId == _cachedLocalSteamId);
            bool onlyHuman = (humanCtrlCount == 1 && linkedCtrl.SteamId != 0);
            int camScore;
            bool camMatch = IsValidCameraLocalPawnProjection(vm, pc.X, pc.Y, pc.Z, pc.ViewHeight, viewWidth, viewHeight, out camScore);

            bool hasDiscriminator = isOwnValidPawn
                || matchesSteamId
                || (tableCtrls.Count == 1)
                || onlyHuman
                || isUniqueCtrl[matchedCIdx]
                || (camMatch && (exactIdMatch || forwardMatch));
            if (!hasDiscriminator)
                continue;

            int score = 0;
            if (isOwnValidPawn) score += 2000;
            if (matchesSteamId) score += 1200;
            if (tableCtrls.Count == 1) score += 700;
            if (onlyHuman) score += 650;
            if (isUniqueCtrl[matchedCIdx]) score += 500;
            if (camMatch) score += camScore;
            if (exactIdMatch) score += 300;
            if (forwardMatch) score += 250;
            if (pc.HasPlayerDesigner) score += 150;
            if (scannedCtrlOff < 0) score += 50;

            if (score > bestScore)
            {
                bestScore = score;
                bestCtrlIdx = matchedCIdx;
                bestPawn = pc;
                bestScannedCtrlOff = scannedCtrlOff;
            }
        }

        if (bestCtrlIdx < 0)
        {
            if (steamMatchedIdx >= 0)
                bestCtrlIdx = steamMatchedIdx;
            else if (tableCtrls.Count == 1)
                bestCtrlIdx = 0;
            else if (humanCtrlCount == 1)
            {
                for (int i = 0; i < tableCtrls.Count; i++)
                {
                    if (tableCtrls[i].SteamId != 0) { bestCtrlIdx = i; break; }
                }
            }
            else if (uniqueCtrlCount == 1)
            {
                bestCtrlIdx = singleUniqueCtrlIdx;
            }
        }

        if (bestCtrlIdx < 0)
            return false;

        ControllerCandidate winCtrl = tableCtrls[bestCtrlIdx];
        if (!TryValidateLocalController(winCtrl.Entity))
            return false;

        matchedCtrl = winCtrl.Entity;
        matchedSteamId = winCtrl.SteamId;
        if (bestScannedCtrlOff > 0)
            Offsets.Controller = bestScannedCtrlOff;

        if (bestPawn != null)
        {
            matchedPawn = bestPawn.Entity;
            if (bestPawn.PassIndex >= 0 && bestPawn.PassIndex < passCandidates.Count
                && passCandidates[bestPawn.PassIndex] != null
                && passCandidates[bestPawn.PassIndex].Entity == bestPawn.Entity)
            {
                passCandidates.RemoveAt(bestPawn.PassIndex);
            }
        }

        return true;
    }

    private void DiscoverEntities(
        ulong list,
        ulong rawCtrl,
        ulong chunkArray,
        bool lcOk,
        bool allowRosterTrigger,
        bool forceRebindLocal,
        out bool rosterChanged,
        out bool discoverFailedThreshold)
    {
        rosterChanged = false;
        discoverFailedThreshold = false;

        int stride = Offsets.Stride;
        if (stride <= 0 || stride > 0x1000) stride = 0x70;

        int minOff = Math.Min(Offsets.SceneNode, Math.Min(Offsets.Health, Offsets.TeamNum));
        int maxOff = Math.Max(Offsets.SceneNode + 8, Math.Max(Offsets.Health + 4, Offsets.TeamNum + 1));
        int span = maxOff - minOff;
        if (minOff < 0 || span <= 0 || span > 0x1000) return;
        if (headBuf == null || headBuf.Length < span) headBuf = new byte[span];

        _discoverDesignerCache.Clear();

        List<TrackedEntity> passCandidates = new List<TrackedEntity>(32);
        bool tableOk = false;
        _tableScannedThisFrame = true;

        ulong activeChunkArray;
        int detectedStride, probeValidChunks, probeReadable;
        if (Offsets.ResolveChunkArrayForPass(
                mem,
                list,
                stride,
                !Offsets.HasEntityListLayout,
                false,
                out activeChunkArray,
                out detectedStride,
                out probeValidChunks,
                out probeReadable))
        {
            if (detectedStride > 0)
            {
                stride = detectedStride;
                if (detectedStride != Offsets.Stride)
                {
                    Offsets.Stride = detectedStride;
                    Offsets.StrideAutoDetected = true;
                }
            }
            chunkArray = activeChunkArray;

            int chunkSize = 512 * stride;
            if (chunkBuf == null || chunkBuf.Length != chunkSize) chunkBuf = new byte[chunkSize];

            DateTime now = DateTime.UtcNow;
            bool allowLocalProbe = forceRebindLocal || (_lastLocalProbeUtc == DateTime.MinValue
                || (now - _lastLocalProbeUtc).TotalMilliseconds >= LocalRetryCooldownMs);
            bool localValidationFailedThisPass = false;

            bool existingCtrlValid = (localController != 0) && TryValidateLocalController(localController);
            ulong candCtrl = existingCtrlValid ? localController : 0;

            if (rawCtrl != 0 && ShouldAcceptControllerCandidate(rawCtrl))
            {
                candCtrl = rawCtrl;
                localController = rawCtrl;
                _localControllerValidNow = true;
                ulong sid;
                if (TryReadControllerSteamId(rawCtrl, out sid))
                    _cachedLocalSteamId = sid;
                Offsets.ConfirmLocalControllerRva();
            }
            else if (candCtrl != 0)
            {
                _localControllerValidNow = true;
                ulong sid;
                if (_cachedLocalSteamId == 0 && TryReadControllerSteamId(candCtrl, out sid))
                    _cachedLocalSteamId = sid;
            }

            ulong activeCtrl = candCtrl;
            List<ControllerCandidate> tableCtrls = new List<ControllerCandidate>(16);
            Dictionary<ulong, int> tableCtrlIndexMap = new Dictionary<ulong, int>(16);

            HashSet<ulong> seen = new HashSet<ulong>();
            ulong candLocalPawn = 0;
            int ctrlIndexKnown = 0;
            int validChunks = 0;
            int verifiedIdentities = 0;
            bool capturedFirstDesignerInPass = false;

            const int MaxChunks = 64;
            byte[] discoverPtrTable = new byte[MaxChunks * 8];
            if (mem.ReadBytes(chunkArray, discoverPtrTable, discoverPtrTable.Length))
            {
                for (int chunkIdx = 0; chunkIdx < MaxChunks; chunkIdx++)
                {
                    ulong chunk = BitConverter.ToUInt64(discoverPtrTable, chunkIdx * 8);
                    if (!ProcessMemory.IsValidUserAddress(chunk)) continue;
                    if (!Offsets.ReadChunkBytesSafe(mem, chunk, chunkBuf, chunkSize)) continue;
                    validChunks++;

                    for (int j = 0; j < 512; j++)
                    {
                        int at = j * stride;
                        ulong e = BitConverter.ToUInt64(chunkBuf, at);
                        if (!ProcessMemory.IsValidUserAddress(e) || !seen.Add(e)) continue;

                        int entityIndex = (chunkIdx << 9) | j;
                        if (activeCtrl != 0 && e == activeCtrl) ctrlIndexKnown = entityIndex;

                        ulong slotAddr = chunk + (ulong)at;
                        ulong did;
                        if (!ReadU64Fast(e + 0x10UL, out did) || did != slotAddr) continue;
                        verifiedIdentities++;

                        string designerName = string.Empty;
                        if (Offsets.Designer >= 0)
                        {
                            ulong dptr = (Offsets.Designer + 8 <= stride)
                                ? BitConverter.ToUInt64(chunkBuf, at + Offsets.Designer)
                                : 0;
                            if (dptr == 0 && Offsets.Designer + 8 > stride)
                                ReadU64Fast(did + (ulong)Offsets.Designer, out dptr);
                            if (!ProcessMemory.IsValidUserAddress(dptr)) continue;
                            if (!_discoverDesignerCache.TryGetValue(dptr, out designerName))
                            {
                                designerName = mem.ReadName(dptr, 64);
                                _discoverDesignerCache[dptr] = designerName;
                            }
                            if (!capturedFirstDesignerInPass)
                            {
                                capturedFirstDesignerInPass = true;
                                Offsets.RecordFirstChunkDesigner(designerName, false);
                            }
                            if (!Offsets.IsReadableDesignerName(designerName)) continue;
                        }

                        if (chunkIdx == 0 && !string.IsNullOrEmpty(designerName)
                            && designerName.IndexOf("player_controller", StringComparison.OrdinalIgnoreCase) >= 0)
                        {
                            int cHandle = 0;
                            mem.ReadIntFast(did + 0x10UL, intBuf, out cHandle);
                            AddUniqueControllerCandidate(tableCtrls, tableCtrlIndexMap, e, entityIndex, cHandle);
                        }

                        if (!string.IsNullOrEmpty(designerName) && HasExcludedNonPawnToken(designerName.ToLowerInvariant()))
                            continue;

                        if (!mem.ReadBytes(e + (ulong)minOff, headBuf, span)) continue;

                        ulong node = BitConverter.ToUInt64(headBuf, Offsets.SceneNode - minOff);
                        if (!ProcessMemory.IsValidUserAddress(node)) continue;

                        int hp = BitConverter.ToInt32(headBuf, Offsets.Health - minOff);
                        if (hp <= 0 || hp > 100000) continue;

                        byte team = NormalizeTeam(headBuf[Offsets.TeamNum - minOff]);

                        int ctrlHandle = 0;
                        ulong owner = 0;
                        if (Offsets.Controller >= 0)
                        {
                            ctrlHandle = mem.ReadInt(e + (ulong)Offsets.Controller);
                            int ctrlIndex = (ctrlHandle != -1 && ctrlHandle != 0) ? (ctrlHandle & 0x7FFF) : 0;
                            if (ctrlIndex > 0)
                            {
                                for (int tc = 0; tc < tableCtrls.Count; tc++)
                                {
                                    if (tableCtrls[tc].EntityIndex == ctrlIndex)
                                    {
                                        owner = tableCtrls[tc].Entity;
                                        break;
                                    }
                                }
                                if (owner == 0)
                                    owner = EntityAt(chunkArray, ctrlIndex);
                            }
                        }

                        if (activeCtrl != 0 && owner != 0 && owner == activeCtrl)
                        {
                            if (candLocalPawn == 0)
                                candLocalPawn = e;
                            continue;
                        }

                        if ((activeCtrl != 0 && e == activeCtrl) || IsSelfOrOwnController(e, owner))
                            continue;

                        string modelPath = HeroNames.ReadModelPath(mem, node, modelScanBuf);
                        bool hasPlayerDes = HasPlayerDesignerSigns(designerName);
                        bool isHero = (owner != 0) || HeroNames.IsHeroModelPath(modelPath) || IsHeroOrDummy(designerName);
                        if (!isHero) continue;

                        string heroName = HeroNames.ParseHeroDisplayName(modelPath, designerName);

                        float ox = 0f, oy = 0f, oz = 0f;
                        mem.ReadVec3(node + (ulong)Offsets.AbsOrigin, vecBuf, out ox, out oy, out oz);
                        float vh = mem.ReadFloat(e + (ulong)Offsets.ViewOffset + 0x20);
                        if (vh < 40f || vh > 130f) vh = 72f;

                        TrackedEntity te = new TrackedEntity();
                        te.Entity = e;
                        te.SceneNode = node;
                        te.Owner = owner;
                        te.EntityIndex = entityIndex;
                        te.CtrlHandle = ctrlHandle;
                        te.HasPlayerDesigner = hasPlayerDes;
                        te.Team = team;
                        te.ViewHeight = vh;
                        te.OriginX = ox;
                        te.OriginY = oy;
                        te.OriginZ = oz;
                        te.Name = heroName;
                        te.Generation = 0;
                        passCandidates.Add(te);
                    }
                }

                if (validChunks >= Offsets.MinValidEntityChunks || (validChunks >= 1 && verifiedIdentities >= 12))
                {
                    tableOk = true;

                    ulong existingNode = 0;
                    byte existingTeam = 0;
                    bool existingLocalStillValid = (localPawn != 0)
                        && TryValidateLocalPawn(localPawn, out existingNode, out existingTeam);

                    if (candCtrl == 0 && allowLocalProbe)
                    {
                        ulong matchedCtrl, matchedPawn, matchedSid;
                        if (TryMatchLocalControllerAndPawnFromTable(
                                chunkArray,
                                tableCtrls,
                                tableCtrlIndexMap,
                                passCandidates,
                                existingLocalStillValid ? localPawn : 0,
                                out matchedCtrl,
                                out matchedPawn,
                                out matchedSid))
                        {
                            candCtrl = matchedCtrl;
                            activeCtrl = matchedCtrl;
                            localController = matchedCtrl;
                            _localControllerValidNow = true;
                            if (matchedSid != 0)
                                _cachedLocalSteamId = matchedSid;
                            Offsets.ReportDynamicLocalController("table", !lcOk);

                            int matchedCtrlIdxVal;
                            if (tableCtrlIndexMap.TryGetValue(matchedCtrl, out matchedCtrlIdxVal))
                                ctrlIndexKnown = tableCtrls[matchedCtrlIdxVal].EntityIndex;
                            if (matchedPawn != 0 && candLocalPawn == 0)
                                candLocalPawn = matchedPawn;
                        }
                        else
                        {
                            localValidationFailedThisPass = true;
                            _localControllerValidNow = false;
                            Offsets.LcValid = false;
                        }
                    }

                    // Layer 2 fallback: probe if we lack a valid localPawn or explicit rebind was forced.
                    if (candLocalPawn == 0 && activeCtrl != 0 && allowLocalProbe && (!existingLocalStillValid || forceRebindLocal) && passCandidates.Count > 0)
                    {
                        int ctrlHandle = Offsets.ReadEntityHandle(mem, activeCtrl);
                        if (mem.ReadBytes(activeCtrl + 0x400, ctrlScanBuf, ctrlScanBuf.Length))
                        {
                            for (int i = 0; i < passCandidates.Count && candLocalPawn == 0; i++)
                            {
                                TrackedEntity cand = passCandidates[i];
                                ulong nTmp;
                                byte tTmp;
                                if (!TryValidateLocalPawn(cand.Entity, out nTmp, out tTmp)) continue;
                                int entHandle = Offsets.ReadEntityHandle(mem, cand.Entity);

                                for (int off = 0; off + 4 <= ctrlScanBuf.Length; off += 4)
                                {
                                    int hVal = BitConverter.ToInt32(ctrlScanBuf, off);
                                    if (hVal == 0 || hVal == -1) continue;
                                    if ((entHandle != 0 && entHandle != -1 && hVal == entHandle)
                                        || (((hVal & 0x7FFF) == cand.EntityIndex) && (((uint)hVal >> 15) != 0) && EntityAt(chunkArray, hVal & 0x7FFF) == cand.Entity))
                                    {
                                        candLocalPawn = cand.Entity;
                                        passCandidates.RemoveAt(i);
                                        break;
                                    }
                                }
                            }
                        }

                        if (candLocalPawn == 0 && ((ctrlHandle != 0 && ctrlHandle != -1) || ctrlIndexKnown > 0))
                        {
                            for (int i = 0; i < passCandidates.Count && candLocalPawn == 0; i++)
                            {
                                TrackedEntity cand = passCandidates[i];
                                if (cand.Owner != 0 && cand.Owner != activeCtrl) continue;
                                ulong nTmp;
                                byte tTmp;
                                if (!TryValidateLocalPawn(cand.Entity, out nTmp, out tTmp)) continue;
                                if (!mem.ReadBytes(cand.Entity + 0x600, pawnScanBuf, pawnScanBuf.Length)) continue;

                                for (int off = 0; off + 4 <= pawnScanBuf.Length; off += 4)
                                {
                                    int hVal = BitConverter.ToInt32(pawnScanBuf, off);
                                    if (hVal == 0 || hVal == -1) continue;
                                    if ((ctrlHandle != 0 && ctrlHandle != -1 && hVal == ctrlHandle)
                                        || (ctrlIndexKnown > 0 && ((hVal & 0x7FFF) == ctrlIndexKnown) && (((uint)hVal >> 15) != 0) && EntityAt(chunkArray, hVal & 0x7FFF) == activeCtrl))
                                    {
                                        Offsets.Controller = 0x600 + off;
                                        candLocalPawn = cand.Entity;
                                        passCandidates.RemoveAt(i);
                                        break;
                                    }
                                }
                            }
                        }
                    }

                    bool localAccepted = false;
                    if (candLocalPawn != 0)
                    {
                        bool canValidateCand = (candLocalPawn == localPawn && existingLocalStillValid) || allowLocalProbe;
                        if (canValidateCand)
                        {
                            ulong validatedNode;
                            byte validatedTeam;
                            if (TryValidateLocalPawn(candLocalPawn, out validatedNode, out validatedTeam))
                            {
                                bool samePawn = (localPawn == candLocalPawn);
                                localPawn = candLocalPawn;
                                localSceneNode = validatedNode;
                                if (IsReasonableTeam(validatedTeam))
                                    localTeam = validatedTeam;
                                else if (!samePawn)
                                    localTeam = 0;

                                if (activeCtrl != 0 && TryValidateLocalController(activeCtrl))
                                {
                                    localController = activeCtrl;
                                    _localControllerValidNow = true;
                                }
                                localAccepted = true;
                            }
                        }
                    }

                    if (localValidationFailedThisPass)
                        _lastLocalProbeUtc = now;

                    if (!localAccepted)
                    {
                        if (existingLocalStillValid)
                        {
                            localSceneNode = existingNode;
                            if (IsReasonableTeam(existingTeam))
                                localTeam = existingTeam;
                        }
                        if (!existingLocalStillValid || candLocalPawn != 0)
                            _lastLocalProbeUtc = now;
                    }

                    for (int i = passCandidates.Count - 1; i >= 0; i--)
                    {
                        TrackedEntity pc = passCandidates[i];
                        if (pc != null && activeCtrl != 0 && pc.Owner == 0 && pc.CtrlHandle != 0 && pc.CtrlHandle != -1)
                        {
                            int cIdx = pc.CtrlHandle & 0x7FFF;
                            if (cIdx > 0 && EntityAt(chunkArray, cIdx) == activeCtrl)
                                pc.Owner = activeCtrl;
                        }
                        if (IsSelfOrOwnController(pc.Entity, pc.Owner))
                            passCandidates.RemoveAt(i);
                    }
                }
            }
        }

        if (!tableOk)
        {
            _consecutiveDiscoverFailures++;
            _lastCleanListCount = tracked.Count;
            if (_consecutiveDiscoverFailures >= DiscoverFailureThreshold)
                discoverFailedThreshold = true;
            return;
        }

        _consecutiveDiscoverFailures = 0;
        long gen = ++_discoverGeneration;
        _lastPassFoundCount = passCandidates.Count;
        SyncTrackedAndPrune(passCandidates, gen);
        _lastCleanListCount = tracked.Count;

        bool fpChanged;
        UpdateRosterFingerprintAndCheckChange(out fpChanged);
        if (allowRosterTrigger && fpChanged)
            rosterChanged = true;
    }

    private static TrackedEntity[] BuildUniquePawns(List<TrackedEntity> source)
    {
        if (source == null || source.Count == 0) return new TrackedEntity[0];

        HashSet<ulong> seenAddrs = new HashSet<ulong>();
        List<TrackedEntity> unique = new List<TrackedEntity>(source.Count);
        for (int i = 0; i < source.Count; i++)
        {
            TrackedEntity t = source[i];
            if (t == null || t.Entity == 0) continue;
            if (seenAddrs.Add(t.Entity))
                unique.Add(t);
        }
        return unique.ToArray();
    }

    private bool TryProbeEntityListAndMatrix(out ulong activeList, out ulong chunkArray, out bool listOk, out bool vmOk)
    {
        DateTime now = DateTime.UtcNow;
        activeList = 0;
        chunkArray = 0;
        listOk = false;
        bool cheapOk = false;

        // 1. Saved working pointer first (never cleared during re-resolve).
        bool savedDeep = false;
        if (ProcessMemory.IsValidUserAddress(_goodEntityListPtr))
        {
            ulong savedChunk;
            bool savedCheap;
            bool savedAlive = IsCachedEntityListAlive(_goodEntityListPtr, now, out savedChunk, out savedCheap, out savedDeep);
            if (savedDeep)
                _tableScannedThisFrame = true;
            if (savedAlive)
            {
                activeList = _goodEntityListPtr;
                chunkArray = savedChunk;
                listOk = true;
                cheapOk = savedCheap || !savedDeep;
            }
            else if (!savedDeep && savedCheap)
            {
                cheapOk = true;
            }
        }

        // 2. Current pointer from module (unconditional; failure of step 1 never aborts the chain).
        ulong listNow = (Offsets.EntityList != 0) ? mem.ReadPtr(module + Offsets.EntityList) : 0;
        _lastRawEntityListPtr = listNow;

        if (!ProcessMemory.IsValidUserAddress(listNow))
        {
            _candidateGoodListPtr = 0;
            _candidateGoodStreak = 0;
        }
        else if (listNow == _goodEntityListPtr)
        {
            if (listOk)
            {
                _candidateGoodListPtr = 0;
                _candidateGoodStreak = 0;
                _lastBadCandidateListPtr = 0;
                _lastCandidateProbeUtc = DateTime.MinValue;
            }
            else if (!savedDeep)
            {
                bool canValidateSame = (_lastBadCandidateListPtr != listNow)
                    || (_lastCandidateProbeUtc == DateTime.MinValue)
                    || ((now - _lastCandidateProbeUtc).TotalMilliseconds >= DeepListVerifyIntervalMs);

                if (canValidateSame)
                {
                    _tableScannedThisFrame = true;
                    int detStride;
                    ulong candChunk;
                    if (Offsets.ValidateEntityListPointer(mem, module, moduleSize, listNow, true, out detStride, out candChunk)
                        && ProcessMemory.IsValidUserAddress(candChunk))
                    {
                        if (detStride > 0) { Offsets.Stride = detStride; Offsets.StrideAutoDetected = true; }
                        _lastBadCandidateListPtr = 0;
                        _lastCandidateProbeUtc = DateTime.MinValue;
                        _lastDeepListVerifyUtc = now;
                        activeList = listNow;
                        chunkArray = candChunk;
                        listOk = true;
                        cheapOk = true;
                    }
                    else
                    {
                        _lastBadCandidateListPtr = listNow;
                        _lastCandidateProbeUtc = now;
                    }
                }
            }
        }
        else
        {
            bool canProbeCandidate = !listOk || !_tableScannedThisFrame;
            bool canValidateCandidate = (_lastBadCandidateListPtr != listNow)
                || (_lastCandidateProbeUtc == DateTime.MinValue)
                || ((now - _lastCandidateProbeUtc).TotalMilliseconds >= DeepListVerifyIntervalMs);

            if (canProbeCandidate && canValidateCandidate)
            {
                _tableScannedThisFrame = true;
                int nextStreak = (_candidateGoodListPtr == listNow) ? (_candidateGoodStreak + 1) : 1;
                bool promoteNow = nextStreak >= GoodListPromoteConfirmCount;
                bool commitLayout = !listOk || promoteNow;

                int detStride;
                ulong candChunk;
                if (Offsets.ValidateEntityListPointer(mem, module, moduleSize, listNow, commitLayout, out detStride, out candChunk)
                    && ProcessMemory.IsValidUserAddress(candChunk))
                {
                    _lastBadCandidateListPtr = 0;
                    _lastCandidateProbeUtc = DateTime.MinValue;
                    _candidateGoodListPtr = listNow;
                    _candidateGoodStreak = nextStreak;

                    if (promoteNow)
                    {
                        _goodEntityListPtr = listNow;
                        _candidateGoodListPtr = 0;
                        _candidateGoodStreak = 0;
                        if (detStride > 0) { Offsets.Stride = detStride; Offsets.StrideAutoDetected = true; }
                        _lastDeepListVerifyUtc = now;
                        activeList = listNow;
                        chunkArray = candChunk;
                        listOk = true;
                        cheapOk = true;
                    }
                    else if (!listOk)
                    {
                        if (detStride > 0) { Offsets.Stride = detStride; Offsets.StrideAutoDetected = true; }
                        _lastDeepListVerifyUtc = now;
                        activeList = listNow;
                        chunkArray = candChunk;
                        listOk = true;
                        cheapOk = true;
                    }
                }
                else
                {
                    _candidateGoodListPtr = 0;
                    _candidateGoodStreak = 0;
                    _lastBadCandidateListPtr = listNow;
                    _lastCandidateProbeUtc = now;
                }
            }
        }

        if (cheapOk)
            _cheapListInvalidSinceUtc = DateTime.MinValue;
        else if (_cheapListInvalidSinceUtc == DateTime.MinValue)
            _cheapListInvalidSinceUtc = now;

        // ElValid is updated strictly for status display and never gates control flow.
        if (listOk)
        {
            _lastActiveListPtr = activeList;
            _consecutiveListProbeFailures = 0;
            Offsets.ElValid = true;
        }
        else
        {
            _lastActiveListPtr = _lastRawEntityListPtr;
            _consecutiveListProbeFailures++;
            if (_consecutiveListProbeFailures >= ListProbeResetThreshold)
                Offsets.ElValid = false;
        }

        bool vmReadOk = mem.ReadMatrixFast(module + Offsets.ViewMatrix, vmBuf, _vmCandidate);
        vmOk = Offsets.VmValid && vmReadOk && Offsets.IsValidViewMatrixArray(_vmCandidate);
        if (vmOk)
            Array.Copy(_vmCandidate, vm, 16);

        return listOk && vmOk;
    }

    private void FastUpdate()
    {
        _tableScannedThisFrame = false;
        _aimTargets.Clear();
        _pawns = new TrackedEntity[0];

        if (_fullScanFinishedPending)
        {
            _fullScanFinishedPending = false;
            ulong curListPtr = (Offsets.EntityList != 0) ? mem.ReadPtr(module + Offsets.EntityList) : 0;
            bool needDeepReprobe = !ProcessMemory.IsValidUserAddress(_goodEntityListPtr)
                || _consecutiveReadFailures > 0
                || (curListPtr != 0 && curListPtr != _goodEntityListPtr);
            if (needDeepReprobe)
            {
                _lastDeepListVerifyUtc = DateTime.MinValue;
                _lastBadCandidateListPtr = 0;
                _lastCandidateProbeUtc = DateTime.MinValue;
                _candidateGoodListPtr = 0;
                _candidateGoodStreak = 0;
            }
            _lastLocalProbeUtc = DateTime.MinValue;
            lastDiscoverTime = DateTime.MinValue;
            needFullUpload = true;
        }

        bool fgOk = IsTargetForeground();

        bool manualReset = false;
        if (fgOk)
        {
            bool resetNow = (GetAsyncKeyState((int)Keys.R) & 0x8000) != 0;
            if (resetNow && !_resetKeyDown)
                manualReset = true;
            _resetKeyDown = resetNow;
        }
        else
        {
            _resetKeyDown = false;
        }

        int w = viewWidth;
        int h = viewHeight;
        if (module == 0 || w < 8 || h < 8)
        {
            _aimHeld = false;
            PublishSnapshot(new List<Box>());
            return;
        }

        DateTime nowStart = DateTime.UtcNow;
        bool fullCooldownReady = CanStartFullModuleScan(nowStart);
        bool runDeferredMap = !manualReset && _pendingMapChangeResolve && fullCooldownReady;
        bool didManualOrDeferredReset = manualReset || runDeferredMap;
        if (didManualOrDeferredReset)
        {
            if (runDeferredMap || fullCooldownReady)
                _pendingMapChangeResolve = false;
            PerformFullResetAndResolve(true, 0, 0);
        }

        ulong list, chunkArray;
        bool listOk, vmOk;
        TryProbeEntityListAndMatrix(out list, out chunkArray, out listOk, out vmOk);

        // 3. Re-resolve when both cached and module list pointers fail (never skips chain due to ElValid).
        if (!listOk)
        {
            DateTime nowRetry = DateTime.UtcNow;
            if (TryRunQuickCandidateResolve(nowRetry, true))
            {
                _lastBadCandidateListPtr = 0;
                _lastCandidateProbeUtc = DateTime.MinValue;
                TryProbeEntityListAndMatrix(out list, out chunkArray, out listOk, out vmOk);
            }
        }
        else if (!vmOk && !Offsets.VmValid)
        {
            DateTime nowRetry = DateTime.UtcNow;
            if (_lastQuickReResolveUtc == DateTime.MinValue ||
                (nowRetry - _lastQuickReResolveUtc).TotalMilliseconds >= QuickResolveMinCooldownMs)
            {
                _lastQuickReResolveUtc = nowRetry;
                if (Offsets.ResolveViewMatrixOnly(mem, module, moduleSize))
                {
                    bool vmReadOk = mem.ReadMatrixFast(module + Offsets.ViewMatrix, vmBuf, _vmCandidate);
                    vmOk = Offsets.VmValid && vmReadOk && Offsets.IsValidViewMatrixArray(_vmCandidate);
                    if (vmOk)
                        Array.Copy(_vmCandidate, vm, 16);
                }
            }
        }

        if (listOk)
            _consecutiveReadFailures = 0;
        else
            _consecutiveReadFailures++;

        _listAliveNow = listOk;
        ulong ctrl;
        bool lcOk;
        ProbeLocalControllerState(true, out ctrl, out lcOk);

        if (!listOk)
        {
            CheckAndRunListWatchdog(
                DateTime.UtcNow,
                ref list,
                ref chunkArray,
                ref listOk,
                ref vmOk,
                ref ctrl,
                ref lcOk);

            if (!listOk)
            {
                PublishListErrorSnapshot(lcOk, vmOk);
                return;
            }

            _consecutiveReadFailures = 0;
            _listAliveNow = true;
        }

        if (!didManualOrDeferredReset && DetectMapChange(list, chunkArray))
        {
            bool canFullOnMap = CanStartFullModuleScan(DateTime.UtcNow);
            if (canFullOnMap)
            {
                _pendingMapChangeResolve = false;
                PerformFullResetAndResolve(true, list, chunkArray);
            }
            else
            {
                _pendingMapChangeResolve = true;
                ReResolveAndRebindLocal(
                    true,
                    true,
                    false,
                    list,
                    chunkArray,
                    out list,
                    out chunkArray,
                    out listOk,
                    out vmOk,
                    out ctrl,
                    out lcOk);
            }

            if (!TryProbeEntityListAndMatrix(out list, out chunkArray, out listOk, out vmOk) || !listOk)
            {
                _listAliveNow = listOk;
                if (!listOk) _consecutiveReadFailures++;
                PublishListErrorSnapshot(lcOk, vmOk);
                return;
            }
            _consecutiveReadFailures = 0;
            ProbeLocalControllerState(false, out ctrl, out lcOk);
            _listAliveNow = listOk;
        }
        else if (didManualOrDeferredReset)
        {
            _mapListPtr = list;
            _mapWorldEnt = ReadValidatedWorldEntity(chunkArray);
        }

        bool ranDiscoverThisTick = false;
        DateTime now = DateTime.UtcNow;
        bool runPendingRoster = _pendingRosterRescan;
        bool needLocalControllerNow = !_localControllerValidNow
            && (_lastLocalProbeUtc == DateTime.MinValue || (now - _lastLocalProbeUtc).TotalMilliseconds >= LocalRetryCooldownMs);
        bool discoverIntervalDue = (now - lastDiscoverTime).TotalMilliseconds >= 250;
        if (runPendingRoster || discoverIntervalDue || needLocalControllerNow)
        {
            bool forceRebindLocal = runPendingRoster || _pendingPostPressDiscover;
            _pendingRosterRescan = false;
            _pendingPostPressDiscover = false;
            lastDiscoverTime = now;
            bool rosterChanged;
            bool discoverFailed;
            DiscoverEntities(
                list,
                ctrl,
                chunkArray,
                lcOk,
                !runPendingRoster,
                forceRebindLocal,
                out rosterChanged,
                out discoverFailed);
            if (!manualReset && discoverFailed)
            {
                ReResolveAndRebindLocal(
                    false,
                    false,
                    false,
                    list,
                    chunkArray,
                    out list,
                    out chunkArray,
                    out listOk,
                    out vmOk,
                    out ctrl,
                    out lcOk);
                _listAliveNow = listOk;
                if (listOk)
                {
                    _consecutiveReadFailures = 0;
                }
                else
                {
                    _consecutiveReadFailures++;
                    PublishListErrorSnapshot(lcOk, vmOk);
                    return;
                }
            }
            else if (!manualReset && !runPendingRoster && rosterChanged)
            {
                _pendingRosterRescan = true;
            }
            ranDiscoverThisTick = !discoverFailed || (!manualReset && listOk);
        }

        bool canProject = vmOk || Offsets.IsValidViewMatrixArray(vm);
        float lx = 0f, ly = 0f, lz = 0f;
        bool hasLocalOrigin = (localSceneNode != 0)
            && mem.ReadVec3(localSceneNode + (ulong)Offsets.AbsOrigin, vecBuf, out lx, out ly, out lz);

        _nearbyEnemies.Clear();
        bool minimapEnabled = Settings.MiscMapHack;
        _minimapWorkBuf.Clear();

        if (minimapEnabled && hasLocalOrigin)
        {
            MinimapObject localObj;
            localObj.X = lx;
            localObj.Y = ly;
            localObj.Z = lz;
            localObj.Team = localTeam;
            localObj.IsAlive = true;
            localObj.IsLocal = true;
            _minimapWorkBuf.Add(localObj);
        }

        List<TrackedEntity> listRef = tracked;
        _pawns = BuildUniquePawns(listRef);
        List<Box> result = new List<Box>(_pawns.Length);

        for (int i = 0; i < _pawns.Length; i++)
        {
            TrackedEntity t = _pawns[i];
            if (IsSelfOrOwnController(t.Entity, t.Owner)) continue;

            int hp;
            if (!mem.ReadIntFast(t.Entity + (ulong)Offsets.Health, intBuf, out hp)) continue;
            if (hp <= 0 || hp > 100000) continue;

            float ox, oy, oz;
            if (!mem.ReadVec3(t.SceneNode + (ulong)Offsets.AbsOrigin, vecBuf, out ox, out oy, out oz)) continue;
            if (float.IsNaN(ox) || float.IsNaN(oy) || float.IsNaN(oz)) continue;
            if (Math.Abs(ox) > 30000f || Math.Abs(oy) > 30000f || Math.Abs(oz) > 30000f) continue;

            if (minimapEnabled)
            {
                MinimapObject mo;
                mo.X = ox;
                mo.Y = oy;
                mo.Z = oz;
                mo.Team = t.Team;
                mo.IsAlive = true;
                mo.IsLocal = false;
                _minimapWorkBuf.Add(mo);
            }

            if (ShouldExcludeByTeam(t.Team)) continue;

            float dx = 0f, dy = 0f, dz = 0f, distSq = 0f;
            if (hasLocalOrigin)
            {
                dx = ox - lx;
                dy = oy - ly;
                dz = oz - lz;
                distSq = dx * dx + dy * dy + dz * dz;
                if (distSq <= EnemyTrackRadiusSq)
                    AddNearbyEnemy(t.Entity, distSq);
            }
            else
            {
                AddNearbyEnemy(t.Entity, 0f);
            }

            if (!canProject) continue;

            float x1, y1, cw1, x2, y2, cw2;
            if (!W2S(vm, ox, oy, oz + t.ViewHeight, w, h, out x1, out y1, out cw1)) continue;
            if (!W2S(vm, ox, oy, oz, w, h, out x2, out y2, out cw2)) continue;

            float top = Math.Min(y1, y2);
            float bottom = Math.Max(y1, y2);
            float boxH = bottom - top;
            if (boxH < 6f || boxH > h * 2.5f) continue;

            float cx = (x1 + x2) * 0.5f;
            if (cx < -w || cx > w * 2f || bottom < -100f || top > h + 100f) continue;

            float boxW = boxH * 0.54f;

            Box b = new Box();
            b.Rect = new Rectangle((int)(cx - boxW * 0.5f), (int)top, (int)Math.Max(2f, boxW), (int)boxH);
            b.Dist = hasLocalOrigin ? (int)(Math.Sqrt(distSq) * 0.0254f) : -1;
            b.Name = t.Name;
            result.Add(b);

            AimTarget aimTarget = new AimTarget();
            aimTarget.PawnIndex = i;
            aimTarget.Sx = x1;
            aimTarget.Sy = y1;
            aimTarget.Hp = hp;
            aimTarget.Name = t.Name;
            _aimTargets.Add(aimTarget);
        }

        if (canProject && !_fakeCamTurning)
            AimTick();
        ulong activeCtrl = (localController != 0 && _localControllerValidNow)
            ? localController
            : (lcOk ? ctrl : localController);
        PawnCombatCounter.AutoParryConfig parryConfig = new PawnCombatCounter.AutoParryConfig();
        parryConfig.Enabled = Settings.AutoParry;
        parryConfig.MaxDistSq = Settings.ParryMaxDist * Settings.ParryMaxDist;
        parryConfig.DelayMs = Settings.ParryDelayMs;
        parryConfig.DelayJitterMs = Settings.ParryDelayJitterMs;
        parryConfig.MaxAngleDeg = Settings.ParryMaxAngleDeg;
        parryConfig.LightEnabled = Settings.ParryLightAttack;
        parryConfig.LightMaxDistSq = Settings.LightParryMaxDist * Settings.LightParryMaxDist;
        parryConfig.LightDelayMs = Settings.LightParryDelayMs;
        parryConfig.LightDelayJitterMs = Settings.LightParryDelayJitterMs;
        parryConfig.LightMaxAngleDeg = Settings.LightParryMaxAngleDeg;
        parryConfig.EnableDiagLog = Settings.MeleeLogging;

        float[] liveVm = canProject ? vm : null;
        ulong viewMatrixAddr = (Offsets.ViewMatrix != 0 && Offsets.VmValid) ? (module + Offsets.ViewMatrix) : 0UL;

        DateTime pollNowUtc = DateTime.UtcNow;
        if (ranDiscoverThisTick || pawnCombatCounter.IsPollDue(pollNowUtc))
        {
            pawnCombatCounter.Update(
                mem,
                module,
                moduleSize,
                list,
                localPawn,
                activeCtrl,
                _nearbyEnemies,
                _nearbyEnemyDistSq,
                parryConfig,
                ranDiscoverThisTick,
                liveVm,
                viewMatrixAddr);
        }
        else
        {
            pawnCombatCounter.SampleEnemiesFast(
                mem,
                module,
                moduleSize,
                localPawn,
                _nearbyEnemies,
                _nearbyEnemyDistSq,
                parryConfig,
                liveVm,
                viewMatrixAddr);
        }

        if (pawnCombatCounter.ProcessAutoParry(
                mem,
                module,
                moduleSize,
                localPawn,
                parryConfig,
                fgOk,
                Offsets.Health,
                liveVm,
                viewMatrixAddr))
        {
            TriggerParryKey(Settings.ParryKey);
            RefreshListAndControllerAfterPress(ref list, ref chunkArray, ref listOk, ref ctrl, ref lcOk);
        }

        bool needSlotTracker = (Settings.Overlay && (Settings.ActiveItemsOverlay || Settings.AbilitiesOverlay))
            || (Settings.FakeMeleeEnabled && (Settings.FakeMeleeType == Settings.FakeMeleeTypeItem || Settings.FakeMeleeType == Settings.FakeMeleeTypeAbility));
        if (needSlotTracker)
        {
            activeItemsTracker.Update(
                mem,
                module,
                moduleSize,
                chunkArray,
                localPawn,
                _cachedLocalSteamId,
                DateTime.UtcNow);
        }

        ProcessFakeMeleeCameraTick(localPawn, fgOk, liveVm, viewMatrixAddr);
        ProcessFakeMeleeItemTick(localPawn, chunkArray, fgOk, liveVm, viewMatrixAddr);

        UpdateDiagSummaryThrottled(
            DateTime.UtcNow,
            listOk,
            list,
            lcOk || _localControllerValidNow,
            vmOk,
            result.Count);

        PublishSnapshot(result, BuildCombatSnapshot(), true);
    }

    private void AddNearbyEnemy(ulong pawn, float distSq)
    {
        int count = _nearbyEnemies.Count;
        for (int i = 0; i < count; i++)
        {
            if (_nearbyEnemies[i] == pawn)
                return;
        }

        int ins = count;
        for (int i = 0; i < count; i++)
        {
            if (distSq < _nearbyEnemyDistSq[i])
            {
                ins = i;
                break;
            }
        }

        if (ins >= MaxTrackedEnemiesPerTick)
            return;

        if (count < MaxTrackedEnemiesPerTick)
        {
            _nearbyEnemies.Add(0);
            for (int j = count; j > ins; j--)
            {
                _nearbyEnemies[j] = _nearbyEnemies[j - 1];
                _nearbyEnemyDistSq[j] = _nearbyEnemyDistSq[j - 1];
            }
        }
        else
        {
            for (int j = MaxTrackedEnemiesPerTick - 1; j > ins; j--)
            {
                _nearbyEnemies[j] = _nearbyEnemies[j - 1];
                _nearbyEnemyDistSq[j] = _nearbyEnemyDistSq[j - 1];
            }
        }

        _nearbyEnemies[ins] = pawn;
        _nearbyEnemyDistSq[ins] = distSq;
    }

    private void ResetFakeMeleeCameraTurn()
    {
        _fakeCamDelayPending = false;
        _fakeCamTurning = false;
        _fakeCamTargetPawn = 0;
        _fakeCamParryDetectedUtc = DateTime.MinValue;
        _fakeCamTurnStartUtc = DateTime.MinValue;
        _fakeCamTurnSign = 0;
        _fakeCamTargetTurnDeg = 0.0;
        _fakeCamTurnedDeg = 0.0;
        _fakeCamHasPrevBasis = false;
        _fakeCamPrevFx = 0.0;
        _fakeCamPrevFy = 0.0;
        _fakeCamPrevRx = 0.0;
        _fakeCamPrevRy = 0.0;
        _fakeCamLastSentDx = 0;
    }

    private void ResetFakeMeleeItemState()
    {
        _fakeItemDelayPending = false;
        _fakeItemPolledAtTrigger = false;
        _fakeItemTargetPawn = 0;
        _fakeItemParryDetectedUtc = DateTime.MinValue;
        _fakeItemSampledDelayMs = 0.0;
    }

    private void ProcessFakeMeleeCameraTick(ulong localPawn, bool fgOk, float[] liveVm, ulong viewMatrixAddr)
    {
        if (!fgOk || !Settings.FakeMeleeEnabled || Settings.FakeMeleeType != Settings.FakeMeleeTypeCamera || Settings.FakeMeleeCameraTilt <= 0.5f || localPawn == 0)
        {
            ResetFakeMeleeCameraTurn();
            _fakeCamSwingDone = false;
            return;
        }

        PawnCombatCounter.FakeMeleeCameraTarget tgt = pawnCombatCounter.EvaluateFakeMeleeCameraTarget(
            mem,
            module,
            moduleSize,
            localPawn,
            _nearbyEnemies,
            _nearbyEnemyDistSq,
            liveVm,
            viewMatrixAddr,
            Settings.FakeMeleeCameraTilt);

        if (!tgt.OwnHeavyMeleeActive)
        {
            ResetFakeMeleeCameraTurn();
            _fakeCamSwingDone = false;
            return;
        }

        if (!tgt.HasViewBasis || _fakeCamSwingDone)
        {
            ResetFakeMeleeCameraTurn();
            return;
        }

        DateTime nowUtc = DateTime.UtcNow;

        if (!_fakeCamTurning)
        {
            if (!tgt.HasParryingEnemy)
            {
                _fakeCamDelayPending = false;
                _fakeCamTargetPawn = 0;
                _fakeCamParryDetectedUtc = DateTime.MinValue;
                return;
            }

            if (!_fakeCamDelayPending || _fakeCamTargetPawn != tgt.EnemyPawn)
            {
                _fakeCamDelayPending = true;
                _fakeCamTargetPawn = tgt.EnemyPawn;
                _fakeCamParryDetectedUtc = nowUtc;
            }

            double delayMs = Settings.ClampFloat(Settings.FakeMeleeCameraDelayMs, 0f, 1000f);
            if (delayMs > 0.0 && (nowUtc - _fakeCamParryDetectedUtc).TotalMilliseconds < delayMs)
                return;

            double targetTilt = Settings.ClampFloat(Settings.FakeMeleeCameraTilt, 0f, 180f);
            double reqTurn = targetTilt - Math.Abs(tgt.SignedAngleToEnemyDeg);
            if (reqTurn <= 1.0)
            {
                _fakeCamSwingDone = true;
                ResetFakeMeleeCameraTurn();
                return;
            }

            _fakeCamTurning = true;
            _fakeCamDelayPending = false;
            _fakeCamTurnStartUtc = nowUtc;
            _fakeCamTurnSign = (tgt.SignedAngleToEnemyDeg >= 0.0) ? -1 : 1;
            _fakeCamTargetTurnDeg = reqTurn;
            _fakeCamTurnedDeg = 0.0;
            _fakeCamHasPrevBasis = true;
            _fakeCamPrevFx = tgt.ViewFx;
            _fakeCamPrevFy = tgt.ViewFy;
            _fakeCamPrevRx = tgt.ViewRx;
            _fakeCamPrevRy = tgt.ViewRy;
            _fakeCamLastSentDx = 0;

            pawnCombatCounter.LogFakeCamEvent(string.Format(
                CultureInfo.InvariantCulture,
                "FAKE_CAM TURN_START pawn=0x{0:X} dist={1:0.0} ang={2:0.0} sign={3} reqDeg={4:0.0} delay={5:0.0} sharp={6:0.0}",
                tgt.EnemyPawn,
                tgt.EnemyDist,
                tgt.SignedAngleToEnemyDeg,
                _fakeCamTurnSign,
                reqTurn,
                delayMs,
                Settings.FakeMeleeCameraSharpness));
        }

        if ((nowUtc - _fakeCamTurnStartUtc).TotalMilliseconds > 900.0)
        {
            pawnCombatCounter.LogFakeCamEvent(string.Format(
                CultureInfo.InvariantCulture,
                "FAKE_CAM TURN_DONE reason=TIMEOUT turned={0:0.0} target={1:0.0} cpd={2:0.00}",
                _fakeCamTurnedDeg,
                _fakeCamTargetTurnDeg,
                _fakeCamCountsPerDeg));
            _fakeCamSwingDone = true;
            ResetFakeMeleeCameraTurn();
            return;
        }

        if (_fakeCamHasPrevBasis)
        {
            double dotF = tgt.ViewFx * _fakeCamPrevFx + tgt.ViewFy * _fakeCamPrevFy;
            double dotR = tgt.ViewFx * _fakeCamPrevRx + tgt.ViewFy * _fakeCamPrevRy;
            double stepDeg = Math.Atan2(dotR, dotF) * (180.0 / Math.PI);
            double progressDeg = stepDeg * _fakeCamTurnSign;
            if (!double.IsNaN(progressDeg) && !double.IsInfinity(progressDeg))
            {
                _fakeCamTurnedDeg += progressDeg;
                if (_fakeCamLastSentDx != 0 && progressDeg >= 0.25)
                {
                    double measuredCpd = Math.Abs((double)_fakeCamLastSentDx) / progressDeg;
                    if (measuredCpd >= 1.0 && measuredCpd <= 120.0)
                    {
                        if (!_fakeCamCalibrated)
                        {
                            _fakeCamCountsPerDeg = measuredCpd;
                            _fakeCamCalibrated = true;
                        }
                        else if (measuredCpd <= _fakeCamCountsPerDeg * 2.5 && measuredCpd >= _fakeCamCountsPerDeg * 0.4)
                        {
                            _fakeCamCountsPerDeg = _fakeCamCountsPerDeg * 0.8 + measuredCpd * 0.2;
                        }
                    }
                }
            }
        }

        _fakeCamPrevFx = tgt.ViewFx;
        _fakeCamPrevFy = tgt.ViewFy;
        _fakeCamPrevRx = tgt.ViewRx;
        _fakeCamPrevRy = tgt.ViewRy;
        _fakeCamHasPrevBasis = true;

        double remainingDeg = _fakeCamTargetTurnDeg - _fakeCamTurnedDeg;
        if (remainingDeg <= 1.0)
        {
            pawnCombatCounter.LogFakeCamEvent(string.Format(
                CultureInfo.InvariantCulture,
                "FAKE_CAM TURN_DONE reason=REACHED turned={0:0.0} target={1:0.0} cpd={2:0.00}",
                _fakeCamTurnedDeg,
                _fakeCamTargetTurnDeg,
                _fakeCamCountsPerDeg));
            _fakeCamSwingDone = true;
            ResetFakeMeleeCameraTurn();
            return;
        }

        double s = Settings.ClampFloat(Settings.FakeMeleeCameraSharpness, 1f, 100f) / 100.0;
        double gain = 0.02 + 0.98 * Math.Pow(s, 1.8);
        double maxStepDeg = (s >= 0.98) ? 180.0 : (0.8 + 45.0 * Math.Pow(s, 2.0));
        double desiredDeg = Math.Min(remainingDeg, Math.Min(maxStepDeg, Math.Max(0.35, remainingDeg * gain)));
        double rawCounts = desiredDeg * _fakeCamCountsPerDeg;
        double countCap = _fakeCamCalibrated ? 650.0 : 120.0;
        if (rawCounts > countCap)
            rawCounts = countCap;

        int mag = (int)Math.Round(rawCounts, MidpointRounding.AwayFromZero);
        if (mag < 1)
            mag = 1;
        int dx = mag * _fakeCamTurnSign;
        _fakeCamLastSentDx = dx;
        MoveMouse(dx, 0);
    }

    private void ProcessFakeMeleeItemTick(ulong localPawn, ulong chunkArray, bool fgOk, float[] liveVm, ulong viewMatrixAddr)
    {
        int mode = Settings.FakeMeleeType;
        bool isItemMode = (mode == Settings.FakeMeleeTypeItem);
        bool isAbilityMode = (mode == Settings.FakeMeleeTypeAbility);
        if (!Settings.FakeMeleeEnabled || (!isItemMode && !isAbilityMode) || localPawn == 0)
        {
            ResetFakeMeleeItemState();
            _fakeItemSwingDone = false;
            _fakeKeyLastMode = -1;
            ClearMeleeKeyBlock();
            return;
        }

        if (!fgOk)
        {
            ResetFakeMeleeItemState();
            _fakeItemSwingDone = false;
            return;
        }

        if (_fakeKeyLastMode != mode)
        {
            _fakeKeyLastMode = mode;
            ResetFakeMeleeItemState();
            _fakeItemSwingDone = false;
        }

        List<int> configuredKeys = isItemMode ? Settings.FakeMeleeItemKeys : Settings.FakeMeleeAbilityKeys;
        if (configuredKeys == null || configuredKeys.Count == 0)
        {
            ResetFakeMeleeItemState();
            _fakeItemSwingDone = false;
            ClearMeleeKeyBlock();
            return;
        }

        PawnCombatCounter.FakeMeleeCameraTarget tgt = pawnCombatCounter.EvaluateFakeMeleeCameraTarget(
            mem,
            module,
            moduleSize,
            localPawn,
            _nearbyEnemies,
            _nearbyEnemyDistSq,
            liveVm,
            viewMatrixAddr,
            FakeMeleeItemMaxAngleDeg);

        if (!tgt.OwnHeavyMeleeActive)
        {
            ResetFakeMeleeItemState();
            _fakeItemSwingDone = false;
            return;
        }

        if (_fakeItemSwingDone || !tgt.HasParryingEnemy)
        {
            ResetFakeMeleeItemState();
            return;
        }

        DateTime nowUtc = DateTime.UtcNow;
        if (!_fakeItemDelayPending || _fakeItemTargetPawn != tgt.EnemyPawn)
        {
            _fakeItemDelayPending = true;
            _fakeItemPolledAtTrigger = false;
            _fakeItemTargetPawn = tgt.EnemyPawn;
            _fakeItemParryDetectedUtc = nowUtc;

            double baseDelay = Settings.ClampFloat(isItemMode ? Settings.FakeMeleeItemDelayMs : Settings.FakeMeleeAbilityDelayMs, 0f, 1000f);
            double jitter = Settings.ClampFloat(isItemMode ? Settings.FakeMeleeItemRandomMs : Settings.FakeMeleeAbilityRandomMs, 0f, 500f);
            if (jitter <= 0.001)
            {
                _fakeItemSampledDelayMs = baseDelay;
            }
            else
            {
                double lo = Math.Max(0.0, baseDelay - jitter);
                double hi = (baseDelay <= 0.0) ? jitter : (baseDelay + jitter);
                if (hi > 1000.0) hi = 1000.0;
                _fakeItemSampledDelayMs = lo + _fakeItemRng.NextDouble() * Math.Max(0.0, hi - lo);
            }
        }

        if (_fakeItemSampledDelayMs > 0.0 && (nowUtc - _fakeItemParryDetectedUtc).TotalMilliseconds < _fakeItemSampledDelayMs)
            return;

        if (!_fakeItemPolledAtTrigger)
        {
            _fakeItemPolledAtTrigger = true;
            activeItemsTracker.Update(
                mem,
                module,
                moduleSize,
                chunkArray,
                localPawn,
                _cachedLocalSteamId,
                nowUtc,
                true);
        }

        int matchedSlot;
        int pressVk = isItemMode
            ? activeItemsTracker.FindFirstReadyBoundKey(configuredKeys, out matchedSlot)
            : activeItemsTracker.FindFirstReadyAbilityKey(configuredKeys, out matchedSlot);
        if (pressVk == 0)
            return;

        int meleeVk1 = activeItemsTracker.MeleeVk1;
        int meleeVk2 = activeItemsTracker.MeleeVk2;
        TriggerFakeMeleeItemKey(pressVk, meleeVk1, meleeVk2);
        pawnCombatCounter.LogFakeCamEvent(string.Format(
            CultureInfo.InvariantCulture,
            "{0} PRESS pawn=0x{1:X} dist={2:0.0} ang={3:0.0} slot={4} vk=0x{5:X2} melee=0x{6:X2} delay={7:0.0}",
            isItemMode ? "FAKE_ITEM" : "FAKE_ABILITY",
            tgt.EnemyPawn,
            tgt.EnemyDist,
            tgt.SignedAngleToEnemyDeg,
            matchedSlot,
            pressVk,
            meleeVk1,
            _fakeItemSampledDelayMs));
        _fakeItemSwingDone = true;
        ResetFakeMeleeItemState();
    }

    private void PublishSnapshot(List<Box> next)
    {
        PublishSnapshot(next, new CombatHudSnapshot(), false);
    }

    private void PublishSnapshot(List<Box> next, CombatHudSnapshot combat, bool hasCombatData)
    {
        lock (syncLock)
        {
            snapshot = next;
            if (hasCombatData)
                snapCombat = combat;

            if (Settings.MiscMapHack && _minimapWorkBuf.Count > 0)
            {
                int cnt = _minimapWorkBuf.Count;
                if (_snapMinimap.Length < cnt)
                    _snapMinimap = new MinimapObject[cnt];
                for (int i = 0; i < cnt; i++)
                    _snapMinimap[i] = _minimapWorkBuf[i];
                _snapMinimapCount = cnt;
            }
            else
            {
                _snapMinimapCount = 0;
            }
        }
        Interlocked.Increment(ref snapshotVersion);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            alive = false;
            UninstallKeyboardHook();
            UninstallMouseHook();
            _minimap.Dispose();
            _parryStopEvent.Set();
            ReleasePendingParryKey();
            if (_parryHoldThread != null && _parryHoldThread.IsAlive)
            {
                _parryHoldThread.Join(100);
                _parryHoldThread = null;
            }
            _parryStartEvent.Dispose();
            _parryStopEvent.Dispose();
            sync.Stop();
            sync.Dispose();
            DestroySurface();
            if (memDc != IntPtr.Zero) { DeleteDC(memDc); memDc = IntPtr.Zero; }
            if (screenDc != IntPtr.Zero) { ReleaseDC(IntPtr.Zero, screenDc); screenDc = IntPtr.Zero; }
            if (pSz != IntPtr.Zero) { Marshal.FreeHGlobal(pSz); pSz = IntPtr.Zero; }
            if (pSrc != IntPtr.Zero) { Marshal.FreeHGlobal(pSrc); pSrc = IntPtr.Zero; }
            if (pDst != IntPtr.Zero) { Marshal.FreeHGlobal(pDst); pDst = IntPtr.Zero; }
            if (pBl != IntPtr.Zero) { Marshal.FreeHGlobal(pBl); pBl = IntPtr.Zero; }
            if (pDirty != IntPtr.Zero) { Marshal.FreeHGlobal(pDirty); pDirty = IntPtr.Zero; }

            penShadow.Dispose();
            penEnemy.Dispose();
            clearBrush.Dispose();
            shadowTextBrush.Dispose();
            nameTextBrush.Dispose();
            distTextBrush.Dispose();
            counterTextBrush.Dispose();
            enemyCounterTextBrush.Dispose();
            readyTextBrush.Dispose();
            cooldownTextBrush.Dispose();
            parryingTextBrush.Dispose();
            itemsBgBrush.Dispose();
            itemsBorderPen.Dispose();
            itemsDividerPen.Dispose();
            itemsHeaderBrush.Dispose();
            itemsLabelBrush.Dispose();
            itemsDimBrush.Dispose();
            itemsBindBrush.Dispose();
            fontName.Dispose();
            fontDist.Dispose();
            fontCounter.Dispose();
            fontItemsHeader.Dispose();
            fontItems.Dispose();
            centerFormat.Dispose();
        }
        base.Dispose(disposing);
    }
}

static class Program
{
    [DllImport("user32.dll")] private static extern bool SetProcessDPIAware();
    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int vk);
    [DllImport("winmm.dll")] private static extern uint timeBeginPeriod(uint uPeriod);
    [DllImport("winmm.dll")] private static extern uint timeEndPeriod(uint uPeriod);

    private static volatile bool running = true;

    [STAThread]
    static void Main()
    {
        SetProcessDPIAware();
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);

        timeBeginPeriod(1);
        try
        {
            Settings.Load();
            Offsets.Load();

            MenuForm menu = new MenuForm();
            running = true;
            menu.FormClosing += delegate { running = false; };

            Thread keys = new Thread(delegate()
            {
                bool f1 = (GetAsyncKeyState((int)Keys.F1) & 0x8000) != 0;
                bool ins = (GetAsyncKeyState((int)Keys.Insert) & 0x8000) != 0;

                while (running)
                {
                    bool changed = false;
                    if (IsEdgeDown(Keys.F1, ref f1)) { Settings.Overlay = !Settings.Overlay; Settings.Save(); changed = true; }
                    bool toggleMenu = IsEdgeDown(Keys.Insert, ref ins);

                    if (changed || toggleMenu)
                    {
                        bool doSync = changed;
                        bool doToggle = toggleMenu;
                        try
                        {
                            if (running && menu.IsHandleCreated && !menu.IsDisposed)
                            {
                                menu.BeginInvoke((MethodInvoker)delegate
                                {
                                    if (menu.IsDisposed) return;
                                    if (doSync) menu.SyncFromSettings();
                                    if (doToggle)
                                    {
                                        menu.Visible = !menu.Visible;
                                        if (menu.Visible) menu.Activate();
                                    }
                                });
                            }
                        }
                        catch { }
                    }
                    Thread.Sleep(25);
                }
            });
            keys.IsBackground = true;
            keys.Start();

            Application.Run(menu);
            running = false;
        }
        finally
        {
            timeEndPeriod(1);
        }
    }

    private static bool IsEdgeDown(Keys k, ref bool state)
    {
        bool now = (GetAsyncKeyState((int)k) & 0x8000) != 0;
        bool edge = now && !state;
        state = now;
        return edge;
    }
}
