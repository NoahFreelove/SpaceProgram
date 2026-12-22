using System;
using System.Collections.Generic;
using System.Numerics;

namespace Game.Client.Ui;

internal static partial class Portrait
{
    private static readonly Dictionary<string, Action<Ink, Pose>> Cast = new(StringComparer.Ordinal)
    {
        ["okafor"] = Okafor, ["varga"] = Varga, ["halloran"] = Halloran, ["rendell"] = Rendell, ["pemberton-ash"] = PembertonAsh,
        ["quayle"] = Quayle, ["hollis"] = Hollis, ["ostrander"] = Ostrander, ["adeyemi"] = Adeyemi, ["pell"] = Pell,
    };

    // ---- staff ----------------------------------------------------------

    /// <summary>Flight director: short grey hair, headset, reading glasses pushed up.</summary>
    private static void Okafor(Ink ink, Pose pose)
    {
        var f = new Face("#8A5A40") { Hair = "#A9A7A3", BrowColor = "#6E6660", Width = 18.5f, Jaw = .76f, Lid = .36f, Lips = "#6E3437", Mouth = 62 };
        Backdrop(ink, "#B98A3E", "#E3B565");
        ink.Shape(Ink.Hex("#8C8A87"), [28.5f, 47, 28, 32, 35, 17, 50, 11.5f, 65, 17, 72, 32, 71.5f, 47, 66, 52, 34, 52]);
        Shoulders(ink, "#2F4F58"); Neck(ink, f);
        ink.Shape(Ink.Hex("#D9C9A8"), [36, 80, 43, 76, 50, 79.5f, 57, 76, 64, 80, 60, 87, 50, 90, 40, 87]);
        ink.Shape(Ink.Hex("#C2AF8A"), [51, 80, 57, 76, 64, 80, 60, 87, 51, 90]);
        Head(ink, f); Features(ink, f, pose);
        // Close curls: a scalloped edge over the brow.
        var hair = Ink.Hex(f.Hair);
        ink.Shape(hair, [29.5f, 42, 29, 30, 37, 18, 50, 13, 63, 18, 71, 30, 70.5f, 42, 67.5f, 33, 59, 27, 50, 25.6f, 41, 27, 32.5f, 33]);
        for (int i = 0; i < 9; i++)
        {
            float a = MathF.PI * (1.02f + i * .12f); ink.Dot(hair, 50 + MathF.Cos(a) * 19.5f, 35 + MathF.Sin(a) * 18.5f, 3.6f);
        }
        for (int i = 0; i < 5; i++) ink.Bow(Ink.Hex("#C9C7C3"), 38 + i * 5.6f, 19.5f - (i is 1 or 2 or 3 ? 2 : 0), 2, 190, 330, .8f);
        Glasses(ink, "#3B2A24", 25.5f, 7.4f, 5.4f, 1.3f, false);
        ink.Bow(Ink.Hex("#23272C"), 50, 40, 24.5f, 196, 344, 2.6f); ink.Box(Ink.Hex("#23272C"), 24.5f, 42, 31, 56, 3);
        ink.Box(Ink.Hex("#3A4149"), 25.4f, 44, 28, 54, 1.4f);
        ink.Curve(Ink.Hex("#23272C"), 1.4f, 28, 55, 30, 66, 41, 66.5f); ink.Oval(Ink.Hex("#23272C"), 42, 66.4f, 2.8f, 1.9f);
    }

    /// <summary>Chief engineer: broad, moustache, a pencil behind each ear.</summary>
    private static void Varga(Ink ink, Pose pose)
    {
        var f = new Face("#D9A07C") { Hair = "#5B4335", Width = 23, Top = 22, Chin = 74, Jaw = .84f, Apart = 9, BrowWidth = 3, Brow = 40, Nose = 7,
            Mouth = 66.5f, MouthWidth = 5, Lid = .3f };
        Backdrop(ink, "#9E4A26", "#D9713C");
        Shoulders(ink, "#E6DBC4", 78, 49); ink.Cut(Ink.Hex("#4B6273"), [20, 100, 27, 84, 33, 82, 34, 100]);
        ink.Cut(Ink.Hex("#3E5262"), [66, 100, 67, 82, 73, 84, 80, 100]); Neck(ink, f, 12, 82);
        ink.Cut(Ink.Hex("#F2E9D6"), [36, 78, 50, 90, 41, 93, 31, 82]);
        ink.Cut(Ink.Hex("#DDD0B8"), [64, 78, 50, 90, 59, 93, 69, 82]);
        ink.Stroke(Ink.Hex("#E9B83A"), 2.6f, 28, 47, 20.4f, 31);
        ink.Cut(Ink.Hex("#F0D9B5"), [19.1f, 31.4f, 18.4f, 27, 21.6f, 30.2f]); ink.Dot(Line, 18.7f, 27.8f, .6f);
        ink.Stroke(Ink.Hex("#E9B83A"), 2.6f, 72, 47, 77.6f, 34.6f);
        ink.Stroke(Ink.Hex("#AEB6BD"), 2.7f, 77.7f, 34.4f, 78.3f, 33);
        ink.Stroke(Ink.Hex("#E08A8A"), 2.7f, 78.6f, 32.2f, 79.3f, 30.8f);
        Head(ink, f); Features(ink, f, pose);
        // Thin on top, thick everywhere else.
        var hair = Ink.Hex(f.Hair);
        ink.Shape(hair, [26.5f, 47, 25.6f, 34, 31, 24, 39, 19, 50, 17.5f, 61, 19, 69, 24, 74.4f, 34, 73.5f, 47, 70.4f, 36, 64, 29, 56, 27.5f, 47,
            26.6f, 37, 28, 29.6f, 36]);
        ink.Shape(hair, [50, 57.6f, 56, 57.8f, 63, 61, 68, 67, 61, 66.8f, 55, 65.2f, 50, 64, 45, 65.2f, 39, 66.8f, 32, 67, 37, 61, 44, 57.8f]);
        ink.Shape(Ink.Light(hair, .13f), [49, 58.6f, 44, 59.4f, 38, 62.4f, 35.5f, 65.4f, 41, 63.6f, 49, 61.4f]);
    }

    /// <summary>Astronomer: cardigan, wind-blown, always looking slightly past you.</summary>
    private static void Halloran(Ink ink, Pose pose)
    {
        var f = new Face("#EBC3A0") { Hair = "#2B2530", Width = 17.6f, Top = 21, Jaw = .7f, Gaze = 1.7f, Lid = .12f, Apart = 8, Brow = 38.4f,
            BrowWidth = 1.3f, Nose = 3.8f, Lips = "#B9605A", Mouth = 62, MouthWidth = 5 };
        Backdrop(ink, "#3D6A9E", "#7FB4E8");
        var hair = Ink.Hex(f.Hair);
        ink.Shape(hair, [28, 58, 24, 44, 27, 26, 40, 13, 54, 10, 63, 7, 75, 9, 69, 14, 80, 16, 88, 24, 77, 23, 86, 32, 90, 41, 79, 35, 84, 48, 82,
            58, 75, 49, 73, 62, 65, 66, 36, 67]);
        Shoulders(ink, "#5B7FA6"); Neck(ink, f, 7.4f);
        ink.Cut(Ink.Hex("#F4EEE2"), [42.5f, 79, 50, 97, 57.5f, 79, 50, 84]);
        ink.Cut(Ink.Hex("#46668A"), [41, 77, 51, 100, 46.5f, 100, 37, 80]);
        ink.Cut(Ink.Hex("#3B5878"), [59, 77, 51, 100, 55, 100, 63, 80]);
        foreach (float y in (ReadOnlySpan<float>)[90, 97]) ink.Dot(Ink.Hex("#F0D9A8"), 47.4f + (y - 90) * .1f, y, 1.1f);
        f.Ears = false; Head(ink, f); Features(ink, f, pose);
        ink.Shape(hair, [31, 52, 28.5f, 38, 33, 24, 45, 16, 60, 14, 72, 24, 71.5f, 40, 68, 31, 60, 25, 52, 30, 45, 34, 36, 36, 33, 43]);
        var gloss = Ink.Light(hair, .16f);
        ink.Curve(gloss, 1.1f, 36, 30, 46, 19, 62, 17.5f); ink.Curve(gloss, .9f, 40, 32, 49, 24, 60, 21.5f);
        ink.Curve(hair, 1.5f, 60, 15, 70, 3, 82, 4.5f); ink.Curve(hair, 1.2f, 70, 24, 82, 26, 90, 35);
        ink.Cut(Ink.Hex("#E9B83A"), [66, 29, 77, 14, 78.6f, 15.2f, 67.6f, 30.2f]);
    }

    /// <summary>Chief pilot: cropped hair, flight jacket, one eyebrow.</summary>
    private static void Rendell(Ink ink, Pose pose)
    {
        var f = new Face("#C68B62") { Hair = "#7A3B22", Width = 18.4f, Jaw = .8f, Lid = .42f, BrowWidth = 2, Brow = 40.4f,
            Raise = pose.Expression == Expression.Worried ? 0 : 2.8f, Nose = 5.4f, Mouth = 62.6f, MouthWidth = 6 };
        Backdrop(ink, "#4C8059", "#8FCB9B");
        Shoulders(ink, "#6B4A33", 79, 46); Neck(ink, f, 9); ink.Cut(Ink.Hex("#E9E2D2"), [41, 80, 50, 92, 59, 80, 50, 84]);
        var fleece = Ink.Hex("#EAD8B0"); ink.Cut(fleece, [39.6f, 73, 49, 97, 43, 101, 28, 88, 30, 80]);
        ink.Cut(Ink.Dark(fleece, .13f), [60.4f, 73, 51, 97, 57, 101, 72, 88, 70, 80]);
        foreach (var (x, y) in (ReadOnlySpan<(float, float)>)[(39, 74.6f), (34, 77.6f), (30, 81), (28.8f, 85.6f), (33, 90), (38, 94.4f), (43, 98.6f)])
        {
            ink.Dot(fleece, x, y, 2.4f); ink.Dot(Ink.Dark(fleece, .13f), 100 - x, y, 2.4f);
        }
        ink.Stroke(Ink.Hex("#D9D5CB"), 1, 50, 93, 50, 101);
        ink.Cut(Ink.Hex("#E3B565"), [72, 94, 79, 91.5f, 86, 94, 79, 96.5f]);
        ink.Dot(Ink.Hex("#F4EEE2"), 79, 94, 1.3f);
        Head(ink, f); Features(ink, f, pose); var hair = Ink.Hex(f.Hair);
        ink.Shape(hair, [31, 43, 30, 31, 35, 20, 44, 15, 56, 14.4f, 65, 19, 70, 30, 69, 43, 66.8f, 34, 62, 27, 53, 28.6f, 44, 25.6f, 37, 28.6f,
            33.4f, 34]);
        ink.Curve(Ink.Light(hair, .16f), 1.2f, 37, 23.5f, 45, 17.4f, 57, 18);
        ink.Curve(f.Shade, .9f, 36.6f, 54, 38.6f, 57, 38.4f, 60);
    }

    /// <summary>Comptroller: three-piece suit, fountain pen, exact parting.</summary>
    private static void PembertonAsh(Ink ink, Pose pose)
    {
        var f = new Face("#EFCDB4") { Hair = "#4A4048", Width = 16.2f, Top = 18, Chin = 74, Jaw = .64f, Eyes = 47, Apart = 7.4f, Brow = 38,
            BrowWidth = 1.2f, Nose = 6.6f, Mouth = 64.5f, MouthWidth = 4.6f, Lid = .38f };
        Backdrop(ink, "#75588A", "#B79AC8");
        Shoulders(ink, "#3E3A49", 79, 41); Neck(ink, f, 7, 82);
        ink.Cut(Ink.Hex("#F6F1E8"), [41.5f, 77, 58.5f, 77, 54, 100, 46, 100]);
        ink.Cut(Ink.Hex("#5A5468"), [40, 92, 50, 100, 60, 92, 62, 101, 38, 101]);
        ink.Cut(Ink.Hex("#8C5BA8"), [47.4f, 82, 52.6f, 82, 53.6f, 98, 50, 101, 46.4f, 98]);
        ink.Cut(Ink.Hex("#73478C"), [47.4f, 82, 52.6f, 82, 51.6f, 86, 48.4f, 86]);
        ink.Cut(Ink.Hex("#4C4759"), [41, 76, 44, 82, 46.5f, 101, 38, 101, 34, 88, 38, 87, 35.4f, 83]);
        ink.Cut(Ink.Hex("#2F2B38"), [59, 76, 56, 82, 53.5f, 101, 62, 101, 66, 88, 62, 87, 64.6f, 83]);
        ink.Box(Ink.Hex("#25222D"), 67, 93.4f, 77, 94.6f); ink.Box(Ink.Hex("#7A2E3A"), 70.6f, 85, 73.6f, 93.6f, 1.4f);
        ink.Box(Ink.Hex("#E3C069"), 71.6f, 86.4f, 72.6f, 92.4f, .5f);
        Head(ink, f); Features(ink, f, pose); var hair = Ink.Hex(f.Hair);
        // The parting is ruled, not combed.
        ink.Shape(hair, [32.6f, 46, 31.8f, 33, 34.5f, 22, 41, 16, 41.6f, 24.5f, 36.6f, 29.5f, 34.8f, 38]);
        ink.Shape(hair, [42.8f, 24.6f, 42.4f, 15.4f, 53, 12, 63, 16.4f, 68, 27, 67.4f, 46, 65.2f, 37, 62, 29.4f, 53, 25.6f]);
        ink.Curve(Ink.Light(hair, .2f), 1, 45, 18.6f, 54, 14.6f, 63, 21.5f);
        ink.Curve(Ink.Light(hair, .12f), .8f, 45, 21.6f, 54, 18.4f, 62.6f, 25.4f);
    }

    // ---- clients --------------------------------------------------------

    /// <summary>Broadcaster: enormous earrings, two telephones.</summary>
    private static void Quayle(Ink ink, Pose pose)
    {
        var f = new Face("#F0C6A6") { Hair = "#8E2F4F", Width = 17.4f, Jaw = .68f, Lashes = true, Lips = "#D43B5E", MouthWidth = 7, Lid = .26f,
            Brow = 37.6f, BrowWidth = 1.3f, Ears = false };
        Backdrop(ink, "#B24A78", "#E87FA8"); var hair = Ink.Hex(f.Hair);
        ink.Shape(hair, [25, 52, 21, 36, 27, 17, 41, 6, 59, 6, 73, 17, 79, 36, 75, 52, 66, 60, 34, 60]);
        Shoulders(ink, "#F3E7D3", 79, 40); Neck(ink, f, 7);
        ink.Shape(Ink.Hex("#D43B5E"), [38, 82, 50, 90, 62, 82, 58, 96, 50, 92, 42, 96]);
        Head(ink, f); Features(ink, f, pose);
        ink.Shape(hair, [31, 48, 27.6f, 33, 34, 18, 48, 11, 62, 13, 71, 24, 71, 48, 67, 38, 66, 30, 55, 31.4f, 42, 26, 34.6f, 36]);
        ink.Curve(Ink.Light(hair, .2f), 1.6f, 36, 20, 46, 12.5f, 60, 15);
        ink.Curve(Ink.Light(hair, .14f), 1.2f, 33, 27, 42, 17.5f, 58, 20);
        foreach (int s in (ReadOnlySpan<int>)[-1, 1])
        {
            float x = 50 + s * 20.5f; ink.Hoop(Ink.Hex("#F0D060"), x, 66, 6.4f, 2.4f); ink.Dot(Ink.Hex("#F0D060"), x, 58, 1.7f);
            // One handset at each ear; the cords cross somewhere below.
            var phone = Ink.Hex(s < 0 ? "#2B2A33" : "#C8433C"); float h = 50 + s * 27;
            ink.Cut(phone, [h - 2, 38, h + 2, 38, h + 2 + s * 1.5f, 72, h - 2 + s * 1.5f, 72]);
            ink.Oval(phone, h - s * 2.4f, 39, 5.4f, 4.6f); ink.Oval(phone, h - s * 1.4f, 73, 5.2f, 4.4f);
            ink.Curve(phone, 1, h, 77, h + s * 6, 90, h - s * 8, 104);
        }
    }

    /// <summary>Freight: oilskin, clipboard, looking at your axles.</summary>
    private static void Hollis(Ink ink, Pose pose)
    {
        var f = new Face("#B97C58") { Hair = "#D8D2C6", BrowColor = "#A79F92", Width = 19.6f, Jaw = .84f, Lid = .4f, Gaze = -1.1f, Mouth = 63.4f,
            Nose = 6.4f, Bags = true };
        Backdrop(ink, "#7F6340", "#C9A27A");
        ink.Shape(Ink.Hex(f.Hair), [31, 40, 28, 56, 31, 68, 39, 70, 61, 70, 69, 68, 72, 56, 69, 40]);
        Shoulders(ink, "#E2A92F", 78, 47); Neck(ink, f, 9.5f);
        ink.Shape(Ink.Hex("#C98F1E"), [34, 80, 42, 75, 50, 86, 58, 75, 66, 80, 60, 94, 50, 97, 40, 94]);
        Head(ink, f); Features(ink, f, pose);
        ink.Shape(Ink.Hex("#E2A92F"), [30, 31, 33, 16, 44, 8, 57, 8, 67, 16, 70, 31, 50, 28]);
        ink.Shape(Ink.Hex("#C98F1E"), [57, 8, 67, 16, 70, 31, 60, 29, 60, 18]);
        ink.Shape(Ink.Hex("#E2A92F"), [19, 38, 28, 29, 50, 25.4f, 72, 29, 81, 38, 70, 34.6f, 50, 32, 30, 34.6f]);
        ink.Curve(Ink.Hex("#B57F17"), 1, 29, 30.4f, 50, 26.4f, 71, 30.4f);
        ink.Cut(Ink.Hex("#8A5E3B"), [8, 104, 15, 78, 38, 83, 32, 108]);
        ink.Cut(Ink.Hex("#F4EEE2"), [11.6f, 104, 17.6f, 81.6f, 35, 85.4f, 30, 106]);
        ink.Cut(Ink.Hex("#5C6670"), [23, 77.6f, 31, 79.4f, 30, 84, 22, 82.2f]);
        foreach (float y in (ReadOnlySpan<float>)[88, 92, 96])
            ink.Stroke(Ink.Hex("#9AA3AB"), .8f, 19.4f - (y - 88) * .25f, y, 31.4f - (y - 88) * .25f, y + 2.6f);
    }

    /// <summary>Institute director: bow tie, framed by his own books.</summary>
    private static void Ostrander(Ink ink, Pose pose)
    {
        var f = new Face("#E6BE9C") { Hair = "#EDE8DE", BrowColor = "#D9D2C5", Width = 18, Top = 15, Chin = 72, Jaw = .74f, Lid = .3f,
            BrowWidth = 2.4f, Mouth = 63.6f, Nose = 6 };
        ink.Box(Ink.Hex("#4E5B6A"), 0, 0, 100, 100);
        ReadOnlySpan<string> spines = ["#9AA7B8", "#7C3B3B", "#C2A25C", "#39505F", "#9AA7B8", "#5E6E4C", "#7C3B3B", "#D8D2C4", "#39505F",
            "#9AA7B8", "#C2A25C", "#5E6E4C", "#7C3B3B", "#39505F"];
        for (int row = 0; row < 2; row++)
        {
            for (int i = 0; i < 14; i++)
            {
                float x = i * 7.3f - 1, top = row * 45 + 3 + (i * 7 % 5); var c = Ink.Hex(spines[(i + row * 5) % 14]);
                ink.Box(c, x, top, x + 6.4f, row * 45 + 41);
                ink.Box(Ink.Light(c, .3f), x + 1.4f, top + 6, x + 5, top + 7.4f);
            }
            ink.Box(Ink.Hex("#3A2A22"), 0, row * 45 + 41, 100, row * 45 + 45);
        }
        Shoulders(ink, "#6D5A48", 80, 42); Neck(ink, f, 8);
        ink.Cut(Ink.Hex("#F6F1E8"), [40, 79, 60, 79, 54, 100, 46, 100]);
        ink.Cut(Ink.Hex("#7E6A56"), [39, 78, 47, 100, 38, 100, 33, 86]);
        ink.Cut(Ink.Hex("#54443A"), [61, 78, 53, 100, 62, 100, 67, 86]);
        ink.Cut(Ink.Hex("#B23A3A"), [49, 82.6f, 38.6f, 78.4f, 38.6f, 89, 49, 85.4f]);
        ink.Cut(Ink.Hex("#922C2C"), [51, 82.6f, 61.4f, 78.4f, 61.4f, 89, 51, 85.4f]);
        ink.Box(Ink.Hex("#D15050"), 48, 81.6f, 52, 86.4f, 1);
        var hair = Ink.Hex(f.Hair); ink.Shape(hair, [32, 34, 25, 38, 23, 48, 27, 56, 33, 55, 33, 44]);
        ink.Shape(Ink.Dark(hair, .1f), [68, 34, 75, 38, 77, 48, 73, 56, 67, 55, 67, 44]); Head(ink, f);
        Features(ink, f, pose); ink.Curve(White, 1.6f, 40, 23, 43, 18.6f, 48, 17.6f);
        if (pose.Talk <= .12f) ink.Shape(hair, [42, 60, 50, 58.6f, 58, 60, 55.6f, 62, 50, 61.4f, 44.4f, 62]);
        ink.Shape(hair, [45, 67.4f, 50, 68, 55, 67.4f, 53.6f, 76, 50, 80, 46.4f, 76]);
        Glasses(ink, "#C2A25C", 47.4f, 8.2f, 6.4f);
    }

    /// <summary>Surveyor: sun hat, ink on both hands and, it turns out, one cheek.</summary>
    private static void Adeyemi(Ink ink, Pose pose)
    {
        var f = new Face("#6B4330") { Hair = "#1F1A1C", Width = 18, Jaw = .72f, Lid = .2f, Lips = "#8E4247", Mouth = 62, Nose = 5.4f, Lashes = true };
        Backdrop(ink, "#33786F", "#6FC2B4");
        ink.Shape(Ink.Hex(f.Hair), [30, 34, 25, 48, 27, 62, 35, 66, 65, 66, 73, 62, 75, 48, 70, 34]);
        Shoulders(ink, "#F0E6CF", 79, 42); Neck(ink, f, 7.6f);
        ink.Cut(Ink.Hex("#D9CCB0"), [41, 78, 50, 91, 42, 97, 35, 83]);
        ink.Cut(Ink.Hex("#C5B798"), [59, 78, 50, 91, 58, 97, 65, 83]);
        Head(ink, f); Features(ink, f, pose);
        ink.Shape(Ink.Hex("#D8B26A"), [33, 32, 34, 18, 42, 10, 58, 10, 66, 18, 67, 32]);
        ink.Shape(Ink.Hex("#BF9750"), [58, 10, 66, 18, 67, 32, 58, 32, 59, 20]);
        ink.Cut(Ink.Hex("#33786F"), [32.6f, 27, 67.4f, 27, 67.4f, 31.6f, 32.6f, 31.6f]);
        ink.Oval(Ink.Hex("#E3C07B"), 50, 33.4f, 36, 5.4f, -3);
        ink.Shape(Ink.Hex("#B98F49"), [17, 37, 34, 38.4f, 50, 37.6f, 68, 36, 84, 32, 70, 34.4f, 50, 36, 32, 36.6f]);
        ink.Shape(Ink.Hex("#26406B"), [38, 55, 41, 54, 42, 57, 40, 59.6f, 37.6f, 58]); ink.Dot(Ink.Hex("#26406B"), 43.6f, 60, .8f);
        // A rolled sheet under one arm, held by a hand inked to the second knuckle.
        ink.Stroke(Ink.Hex("#F4EEE2"), 11, 70, 104, 93, 70);
        ink.Oval(Ink.Hex("#D9CCB0"), 93.2f, 69.6f, 5.6f, 3.2f, 34);
        ink.Oval(Ink.Hex("#A89A7C"), 93.4f, 69.4f, 3, 1.6f, 34);
        for (int i = 0; i < 4; i++)
        {
            float x = 71 + i * 3.4f, y = 92.4f - i * 4.6f;
            ink.Stroke(i < 2 ? f.Tone : f.Shade, 4, x + 10, y + 7, x + 3, y + 2);
            ink.Stroke(Ink.Hex("#26406B"), 4, x + 3.6f, y + 2.4f, x + 1.6f, y + 1);
        }
    }

    /// <summary>Excursions: good blazer, tired smile.</summary>
    private static void Pell(Ink ink, Pose pose)
    {
        var f = new Face("#E2B48E") { Hair = "#C99A4B", Width = 18, Jaw = .76f, Bags = true, Lid = .44f, Mouth = 62.6f, MouthWidth = 7.4f, Nose = 5 };
        Backdrop(ink, "#A98A24", "#F0D060");
        Shoulders(ink, "#27406B", 79, 45); Neck(ink, f, 8.4f);
        ink.Cut(Ink.Hex("#F6F1E8"), [40, 77, 60, 77, 55, 100, 45, 100, 50, 88]);
        ink.Cut(f.Shade, [45.6f, 78, 54.4f, 78, 50, 86]);
        ink.Cut(Ink.Hex("#335288"), [40, 76, 48, 101, 37, 101, 31, 87, 36, 85, 33, 81]);
        ink.Cut(Ink.Hex("#1D3152"), [60, 76, 52, 101, 63, 101, 69, 87, 64, 85, 67, 81]);
        ink.Cut(Ink.Hex("#F0D060"), [71, 95, 74, 88, 76.6f, 91, 79, 87, 81, 95]);
        foreach (float y in (ReadOnlySpan<float>)[96]) ink.Dot(Ink.Hex("#E3C069"), 46, y, 1.2f);
        Head(ink, f);
        Features(ink, f, pose with { Expression = pose.Expression == Expression.Calm ? Expression.Pleased : pose.Expression });
        var hair = Ink.Hex(f.Hair);
        ink.Shape(hair, [31.6f, 43, 30, 30, 34, 19, 44, 11.6f, 58, 11, 68, 18, 71, 30, 69, 43, 67, 33, 63, 26, 55, 22.6f, 43, 24.6f, 36, 30]);
        ink.Curve(Ink.Light(hair, .3f), 1.6f, 38, 22, 47, 14.4f, 62, 17.6f);
        ink.Curve(Ink.Light(hair, .2f), 1, 37, 26, 48, 18, 64, 21.6f);
    }
}
