using System.Numerics;
using Dalamud.Bindings.ImGui;

namespace DalamudRepoBrowser.UI;

/// <summary>
/// Calm, theme-neutral dark palette designed to blend naturally with any Dalamud theme.
/// </summary>
internal static class Theme
{
    // Layered dark neutral surfaces
    public static readonly Vector4 WindowBg = new(0.075f, 0.078f, 0.090f, 0.99f);        // #131417
    public static readonly Vector4 SidebarBg = new(0.062f, 0.065f, 0.076f, 1.00f);       // #101113
    public static readonly Vector4 PanelBg = new(0.094f, 0.098f, 0.114f, 1.00f);         // #18191D
    public static readonly Vector4 SurfaceBg = new(0.112f, 0.118f, 0.136f, 1.00f);       // #1D1E23
    public static readonly Vector4 SurfaceElevated = new(0.136f, 0.143f, 0.165f, 1.00f); // #23242A
    public static readonly Vector4 SurfaceHoverBg = new(0.160f, 0.168f, 0.194f, 1.00f);  // #292B31
    public static readonly Vector4 RowHoverBg = new(0.118f, 0.124f, 0.144f, 1.00f);      // gentle hover clearly subtler than selection
    public static readonly Vector4 SelectionBg = new(0.180f, 0.205f, 0.255f, 0.72f);     // soft calm highlight
    public static readonly Vector4 InputBg = new(0.068f, 0.071f, 0.082f, 1.00f);         // #111215
    public static readonly Vector4 ControlBg = new(0.145f, 0.152f, 0.175f, 1.00f);       // visible unchecked checkbox / control fill
    public static readonly Vector4 FeedBg = new(0.082f, 0.086f, 0.100f, 1.00f);          // subtle tint for flush master list
    public static readonly Vector4 SubtleBg = new(1.00f, 1.00f, 1.00f, 0.032f);
    public static readonly Vector4 SubtleHoverBg = new(1.00f, 1.00f, 1.00f, 0.075f);

    // Subtle hairlines
    public static readonly Vector4 Border = new(1.00f, 1.00f, 1.00f, 0.085f);
    public static readonly Vector4 BorderStrong = new(1.00f, 1.00f, 1.00f, 0.15f);
    public static readonly Vector4 Divider = new(1.00f, 1.00f, 1.00f, 0.07f);

    // Typography
    public static readonly Vector4 TextPrimary = new(0.94f, 0.94f, 0.96f, 1.00f);
    public static readonly Vector4 TextSecondary = new(0.66f, 0.68f, 0.74f, 1.00f);
    public static readonly Vector4 TextMuted = new(0.46f, 0.49f, 0.55f, 1.00f);

    // Restrained accents (calm slate-blue + soft emerald, never neon)
    public static readonly Vector4 Accent = new(0.45f, 0.68f, 0.96f, 1.00f);
    public static readonly Vector4 AccentSolid = new(0.24f, 0.48f, 0.82f, 1.00f);
    public static readonly Vector4 AccentSolidHover = new(0.30f, 0.55f, 0.90f, 1.00f);
    public static readonly Vector4 AccentBg = new(0.35f, 0.58f, 0.90f, 0.15f);

    public static readonly Vector4 Success = new(0.30f, 0.78f, 0.52f, 1.00f);
    public static readonly Vector4 SuccessSolid = new(0.20f, 0.58f, 0.38f, 1.00f);
    public static readonly Vector4 SuccessSolidHover = new(0.24f, 0.66f, 0.44f, 1.00f);
    public static readonly Vector4 SuccessBg = new(0.30f, 0.78f, 0.52f, 0.14f);

    public static readonly Vector4 Warning = new(0.92f, 0.70f, 0.28f, 1.00f);
    public static readonly Vector4 WarningBg = new(0.92f, 0.70f, 0.28f, 0.14f);

    public static readonly Vector4 Danger = new(0.90f, 0.40f, 0.42f, 1.00f);
    public static readonly Vector4 DangerSolid = new(0.74f, 0.22f, 0.24f, 1.00f);
    public static readonly Vector4 DangerSolidHover = new(0.84f, 0.28f, 0.30f, 1.00f);
    public static readonly Vector4 DangerBg = new(0.90f, 0.40f, 0.42f, 0.14f);

    public static readonly Vector4 Violet = new(0.70f, 0.58f, 0.94f, 1.00f);
    public static readonly Vector4 VioletBg = new(0.70f, 0.58f, 0.94f, 0.14f);

    public static readonly Vector4 Teal = new(0.30f, 0.76f, 0.74f, 1.00f);
    public static readonly Vector4 TealBg = new(0.30f, 0.76f, 0.74f, 0.14f);

    // Puni.sh brand coral hue (sampled from punish-logo.png, distinct from Warning/Violet/Accent)
    public static readonly Vector4 PunishBrand = new(0.98f, 0.52f, 0.42f, 1.00f);
    public static readonly Vector4 PunishPartnerText = new(0.95f, 0.73f, 0.67f, 1.00f);
    public static readonly Vector4 PunishCoreBg = new(0.24f, 0.15f, 0.14f, 1.00f);

    public static uint Col32(Vector4 color) => ImGui.GetColorU32(color);
}
