using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Textures.TextureWraps;

namespace AuraHud;

internal enum Badge { Crystal, Nadi, Song, Attunement, Health, Cast, Buff, Debuff, Cooldown }

internal readonly record struct IconArt(IDalamudTextureWrap? Texture, Vector2 Min, Vector2 Max, Badge Mark)
{
    public static Badge Symbol(Aura aura) => aura.Trigger.Type switch
    {
        TriggerType.TargetHp => Badge.Health,
        TriggerType.TargetCast => Badge.Cast,
        TriggerType.ActionCooldown => Badge.Cooldown,
        TriggerType.PlayerStatus => Badge.Buff,
        TriggerType.TargetDebuff => Badge.Debuff,
        _ => GaugeSymbol(aura.Trigger.GaugeKey),
    };

    public static Badge GaugeSymbol(string key) => key switch
    {
        "MNK.Nadi" => Badge.Nadi, "BRD.Song" => Badge.Song,
        "SMN.AttunementCount" => Badge.Attunement, _ => Badge.Crystal,
    };

    public static IconArt Place(GameData data, uint icon, Vector2 origin, Vector2 slot, IconAspect aspect, Badge mark)
    {
        var texture = data.GetIcon(icon);
        if (texture is { Width: <= 0 } or { Height: <= 0 }) texture = null;
        var size = IconGeometry.Fit(slot, texture?.Width ?? 0, texture?.Height ?? 0, aspect);
        var min = origin + (slot - size) * .5f;
        return new(texture, min, min + size, mark);
    }

    public static void Thumbnail(GameData data, uint icon, Vector2 size, IconAspect aspect = IconAspect.Fit,
                                 Badge badge = Badge.Crystal, bool lit = true)
    {
        var pos = ImGui.GetCursorScreenPos();
        ImGui.Dummy(size);
        if (ImGui.IsItemVisible())
            Place(data, icon, pos, size, aspect, badge).Draw(ImGui.GetWindowDrawList(), lit, lit ? 1f : .42f);
    }

    public void Draw(ImDrawListPtr dl, bool lit, float brightness)
    {
        if (Texture is { } tex)
        {
            var b = Math.Clamp(brightness, 0, 1);
            var inset = tex.Width == tex.Height ? new Vector2(.08f) : Vector2.Zero;
            dl.AddImage(tex.Handle, Min, Max, inset, Vector2.One - inset, ImGui.GetColorU32(new Vector4(b, b, b, 1)));
            return;
        }
        // Draw only in the reserved slot, even while a shared texture is loading.
        var c = (Min + Max) * .5f;
        float r = Math.Min(Max.X - Min.X, Max.Y - Min.Y) * .47f;
        float stroke = Math.Max(1, r * .12f);
        uint color = !lit ? 0xff817a73 : Mark switch
        {
            Badge.Debuff => 0xff846eff, Badge.Health or Badge.Buff => 0xffaeef69,
            Badge.Song or Badge.Nadi => 0xff78dfff, _ => 0xfff8dc6c,
        };
        uint plate = lit ? 0xff392419 : 0xff262221;
        var shine = lit ? 0xfff7ffffu : color;
        Vector2 P(float x, float y) => c + new Vector2(x, y) * r;
        void Line(float x, float y, float u, float v) => dl.AddLine(P(x, y), P(u, v), color, stroke);
        dl.AddCircleFilled(c, r, plate, 32);
        dl.AddCircle(c, r * .92f, color, 32, stroke * .65f);
        switch (Mark)
        {
            case Badge.Nadi:
                dl.AddCircleFilled(P(-.22f, -.12f), r * .49f, color, 24);
                dl.AddCircleFilled(P(-.06f, -.25f), r * .43f, plate, 24);
                dl.AddCircleFilled(P(.31f, .16f), r * .28f, shine, 20);
                break;
            case Badge.Song:
                Line(-.19f, .34f, -.19f, -.55f);
                Line(-.19f, -.55f, .42f, -.36f);
                dl.AddCircleFilled(P(-.34f, .37f), r * .23f, color, 16);
                break;
            case Badge.Health:
                dl.AddRectFilled(P(-.18f, -.56f), P(.18f, .56f), color);
                dl.AddRectFilled(P(-.56f, -.18f), P(.56f, .18f), color);
                break;
            case Badge.Buff:
            case Badge.Debuff:
                float sign = Mark == Badge.Buff ? 1 : -1;
                Line(-.5f, 0, 0, -.5f * sign);
                Line(.5f, 0, 0, -.5f * sign);
                Line(0, -.5f * sign, 0, .53f * sign);
                break;
            case Badge.Cast:
                dl.AddTriangleFilled(P(.2f, -.7f), P(-.5f, .12f), P(.22f, .12f), shine);
                dl.AddTriangleFilled(P(-.2f, .7f), P(.5f, -.12f), P(-.22f, -.12f), color);
                break;
            case Badge.Cooldown:
                Line(0, -.61f, 0, 0);
                Line(0, 0, .4f, .28f);
                break;
            default:
                dl.AddTriangleFilled(P(0, -.65f), P(.43f, 0), P(0, .65f), color);
                dl.AddTriangleFilled(P(0, -.65f), P(-.43f, 0), P(0, .65f), shine);
                if (Mark == Badge.Attunement)
                    for (int i = -1; i <= 1; i += 2) dl.AddCircleFilled(P(i * .62f, 0), stroke, color, 10);
                break;
        }
    }
}
