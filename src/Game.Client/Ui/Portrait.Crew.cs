using System;
using System.Numerics;
using Game.Core.Campaigns;

namespace Game.Client.Ui;

internal static partial class Portrait
{
    private static readonly string[] Skins = ["#F0CDB0", "#E4B48F", "#D49C72", "#B97C54", "#94603F", "#6E4530"];
    private static readonly string[] Hairs = ["#2A2226", "#4A3127", "#7A4A2A", "#A9713A", "#D3A85C", "#8E3B26", "#8F8D8B", "#D9D5CC"];
    private static readonly string[] Fields = ["#7D8FA3", "#A3907D", "#7DA38F", "#9A85A8", "#A87F85", "#8C9C74"];

    /// <summary>People whose files say enough about them that chance should not decide: skin, hair and style.</summary>
    private static readonly System.Collections.Generic.Dictionary<string, (int Skin, int Hair, int Style)> Likenesses = new()
    {
        ["rao"] = (3, 0, 1), ["sorrell"] = (5, 0, 6), ["okonjo-pike"] = (4, 6, 0), ["wainwright"] = (3, 0, 4), ["vantongeren"] = (1, 4, 2),
    };

    /// <summary>A face for somebody without a drawing of their own. The same id always gives the same person.</summary>
    private static void Recruit(Ink ink, in Pose pose, string id, CrewRole? role)
    {
        uint seed = 2166136261;
        foreach (char c in id) seed = (seed ^ c) * 16777619;
        seed ^= seed >> 15;
        int Pick(int n) { seed = seed * 1664525 + 1013904223; return (int)((seed >> 16) % (uint)n); }
        int skin = Pick(6), style = Pick(8); string hairs = Hairs[skin >= 4 ? Pick(3) == 2 ? 6 : Pick(2) : Pick(8)];
        if (Likenesses.TryGetValue(id, out var like)) { skin = like.Skin; style = like.Style; hairs = Hairs[like.Hair]; }
        var f = new Face(Skins[skin]) { Hair = hairs, Width = 16.8f + Pick(5), Jaw = .68f + Pick(5) * .04f, Chin = 70 + Pick(5),
            Lid = .15f + Pick(4) * .08f, BrowWidth = 1.2f + Pick(4) * .4f, Apart = 7.6f + Pick(3) * .5f, Nose = 4 + Pick(4) * .9f,
            MouthWidth = 5.2f + Pick(4) * .6f, BrowTilt = Pick(3) * .5f - .4f, Lashes = style is 2 or 3 or 4 or 6 };
        if (f.Lashes) f.Lips = skin >= 4 ? "#7E3D40" : "#B9605A";
        var field = Ink.Hex(Fields[Pick(Fields.Length)]); ink.Box(Ink.Dark(field, .28f), 0, 0, 100, 100);
        ink.Oval(field, 50, 47, 39, 39);
        var hair = Ink.Hex(f.Hair); float w = f.Width;
        if (style == 2)
            ink.Shape(hair, [50 - w - 5, 34, 50 - w - 7, 54, 50 - w - 2, 68, 50, 70, 50 + w + 2, 68, 50 + w + 7, 54, 50 + w + 5, 34, 50, 14]);
        if (style == 3) ink.Oval(hair, 50, 11, 9, 7.6f);
        if (style == 4)
        {
            ink.Shape(hair, [50 - w - 3, 36, 50 - w - 6, 60, 50 - w - 3, 84, 50 - w + 6, 88, 50, 74, 50 + w - 6, 88, 50 + w + 3, 84, 50 + w + 6,
                60, 50 + w + 3, 36, 50, 14]);
        }
        if (style == 6) for (int i = 0; i < 13; i++)
        {
            float a = MathF.PI * (.86f + i * .107f); ink.Dot(hair, 50 + MathF.Cos(a) * (w + 6), 39 + MathF.Sin(a) * 23, 7.4f);
        }

        string suit = role switch { CrewRole.Pilot => "#3F6A52", CrewRole.Engineer => "#A8552C", CrewRole.Scientist => "#3E648C", _ => "#66707C" };
        Shoulders(ink, suit, 79, 43); Neck(ink, f, 7.4f + (w - 17) * .4f);
        ink.Shape(Ink.Light(Ink.Hex(suit), .16f), [38, 81, 43, 76.6f, 50, 87, 57, 76.6f, 62, 81, 57, 92, 50, 90, 43, 92]);
        ink.Stroke(Ink.Hex("#D9D5CB"), 1, 50, 90, 50, 101);
        ink.Dot(Ink.Hex("#F4EEE2"), 73, 94, 4.4f);
        if (role == CrewRole.Pilot) ink.Cut(Ink.Hex(suit), [69.6f, 95, 73, 90.6f, 76.4f, 95, 73, 94]);
        else if (role == CrewRole.Engineer) { ink.Hoop(Ink.Hex(suit), 73, 94, 2, 1.4f); } else ink.Stroke(Ink.Hex(suit), 1.3f, 71, 96, 75, 92);
        Head(ink, f); Features(ink, f, pose); float t = f.Top;
        switch (style)
        {
            case 0:
                ink.Shape(hair, [50 - w - .6f, 43, 50 - w - 1, 30, 50 - w * .6f, t - 3, 50, t - 6, 50 + w * .7f, t - 4, 50 + w + 1, 30,
                    50 + w + .6f, 43, 50 + w - 2.4f, 33, 50 + w * .3f, 27, 50 - w * .3f, 28.6f, 50 - w + 2.4f, 33]);
                break;
            case 1:
                ink.Shape(hair, [50 - w - .4f, 43, 50 - w - 1, 29, 50 - w * .5f, t - 4, 50 + w * .3f, t - 8, 50 + w * .9f, t - 2, 50 + w + 1, 32,
                    50 + w, 42, 50 + w * .8f, 31, 50 + w * .2f, 30.4f, 50 - w * .4f, 25, 50 - w + 2, 33]);
                break;
            case 2:
                ink.Shape(hair, [50 - w - 1, 48, 50 - w - 2, 30, 50 - w * .5f, t - 5, 50 + w * .5f, t - 5, 50 + w + 2, 30, 50 + w + 1, 48,
                    50 + w - 2, 35, 50, 31.4f, 50 - w + 2, 35]);
                break;
            case 3:
                ink.Shape(hair, [50 - w - .6f, 42, 50 - w - .4f, 28, 50 - w * .6f, t - 4, 50, t - 6, 50 + w * .6f, t - 4, 50 + w + .4f, 28,
                    50 + w + .6f, 42, 50 + w * .8f, 30, 50, 24, 50 - w * .8f, 30]);
                break;
            case 4:
                ink.Shape(hair, [50 - w - 1, 50, 50 - w - 2, 28, 50 - w * .4f, t - 6, 50 + w * .6f, t - 5, 50 + w + 2, 30, 50 + w + 1, 50,
                    50 + w - 1, 36, 50 + w * .1f, 25, 50 - w * .6f, 32]);
                break;
            case 5: // Bald, and a beard to make up for it.
                ink.Shape(hair, [50 - w - .2f, 51, 50 - w + 2, 55, 50 - w * .4f, 57.6f, 50, 56.6f, 50 + w * .4f, 57.6f, 50 + w - 2, 55,
                    50 + w + .2f, 51, 50 + w * f.Jaw + 1, f.Chin - 7, 50 + w * .35f, f.Chin + 4, 50 - w * .35f, f.Chin + 4, 50 - w * f.Jaw - 1,
                    f.Chin - 7]);
                ink.Shape(f.Tone, [50 - f.MouthWidth, 62, 50, 60.4f, 50 + f.MouthWidth, 62, 50, 65.6f]);
                Mouth(ink, f, pose, pose.Expression == Expression.Worried, pose.Expression == Expression.Pleased);
                break;
            case 6:
                ink.Shape(hair, [50 - w - 1, 42, 50 - w * .7f, 27, 50, 24.4f, 50 + w * .7f, 27, 50 + w + 1, 42, 50 + w + 2, 26, 50, t - 8,
                    50 - w - 2, 26]);
                break;
            default: // Short back and sides under a mission cap.
                ink.Shape(Ink.Hex(suit), [50 - w - 1, 33, 50 - w, 20, 50 - w * .5f, 12, 50 + w * .5f, 12, 50 + w, 20, 50 + w + 1, 33, 50, 28]);
                ink.Shape(Ink.Dark(Ink.Hex(suit), .3f),
                    [50 - w - 1, 32.4f, 50, 27, 50 + w + 1, 32.4f, 50 + w * .8f, 36, 50, 33.6f, 50 - w * .8f, 36]);
                ink.Dot(Ink.Hex("#F4EEE2"), 50, 21.4f, 3); break;
        }
        if (Pick(4) == 0) Glasses(ink, "#2C2A2E", f.Eyes + .4f, f.Apart, 5.8f, 1.2f);
    }
}
