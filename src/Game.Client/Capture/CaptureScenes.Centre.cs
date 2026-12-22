using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Game.Client.Screens;
using Game.Client.Ui;
using Game.Core.Campaigns;
using ImGuiNET;

namespace Game.Client.Capture;

internal static partial class CaptureScenes
{
    /// <summary>Every face, in every mood.</summary>
    private sealed class PortraitSheet(GameServices services) : IScreen
    {
        private static readonly string[] Cast = ["okafor", "varga", "halloran", "rendell", "pemberton-ash", "quayle", "hollis", "ostrander", "adeyemi", "pell"];
        private static readonly string[] Crew = ["marsh", "rao", "lindqvist", "fell", "sorrell", "castellanos", "blum", "okonjo-pike", "vantongeren", "wainwright"];
        public void Render(double alpha) { services.Renderer.BeginFrame(new(new(default, Engine.Core.QuatD.Identity, 1, .1), new(1e11, 0, 0), 1, 0)); services.Renderer.EndFrame(); }
        public void DrawUi(double seconds)
        {
            var canvas = Canvas.Background; canvas.Fill(Vector2.Zero, ImGui.GetIO().DisplaySize, Theme.Color(new Vector4(.05f, .07f, .1f, 1)));
            for (int i = 0; i < 10; i++)
            {
                float x = 20 + i * 156; Portrait.Draw(canvas, new(x, 20), 148, Cast[i]); Portrait.Draw(canvas, new(x, 180), 148, Cast[i], new(Expression.Pleased, 0, .8f)); Portrait.Draw(canvas, new(x, 340), 148, Cast[i], new(Expression.Worried));
                Portrait.Draw(canvas, new(x, 520), 148, Crew[i], new(Expression.Calm), 1, (CrewRole)(i % 3)); Portrait.Draw(canvas, new(x, 680), 148, Crew[i], new(Expression.Pleased), 1, (CrewRole)(i % 3), true); Portrait.Draw(canvas, new(x, 838), 48, Cast[i]);
            }
        }
    }

    [CaptureGroup] private static IEnumerable<CaptureScene> CentreScenes()
    {
        yield return new("portraits", s => new PortraitSheet(s), Frames: 3);
    }
}
