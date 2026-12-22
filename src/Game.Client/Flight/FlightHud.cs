using System.Numerics;
using Game.Core.Flight;
using ImGuiNET;

namespace Game.Client.Flight;

/// <summary>In-flight instruments. Reads telemetry only; commands go back through the session.</summary>
internal sealed class FlightHud(GameServices services)
{
    private string _message = ""; private double _messageAge = 99;
    internal bool Visible { get; set; } = true;
    internal void On(FlightEvent e) { _message = e.Message; _messageAge = 0; }

    internal void Draw(FlightSession session, bool map, double frameSeconds)
    {
        if (!Visible) return;
        _messageAge += frameSeconds; var t = session.Telemetry; var size = ImGui.GetIO().DisplaySize;
        ImGui.SetNextWindowPos(new(size.X / 2, size.Y - 14), ImGuiCond.Always, new Vector2(.5f, 1));
        ImGui.Begin("##flight", ImGuiWindowFlags.NoDecoration | ImGuiWindowFlags.AlwaysAutoResize | ImGuiWindowFlags.NoMove);
        ImGui.Text($"ALT {t.AltitudeTerrain,10:N0} m   V/S {t.VerticalSpeed,8:N1}   SPD {(session.Controls.Frame == SpeedFrame.Orbit ? t.OrbitalSpeed : t.SurfaceSpeed),8:N1} m/s");
        ImGui.Text($"THR {t.Throttle:P0}   TWR {t.ThrustToWeight:N2}   FUEL {t.StageFuelKg:N0} kg   dV {t.StageDeltaV:N0} / {t.TotalDeltaV:N0}   G {t.GForce:N1}");
        ImGui.Text($"PITCH {t.PitchDegrees:N0}  HDG {t.HeadingDegrees:N0}   SAS {session.Controls.Sas}   WARP {session.AppliedWarp}x   T+{session.MissionSeconds:N0}s");
        if (t.Orbit is { } o) ImGui.Text($"AP {o.ApoapsisAltitude / 1000:N1} km   PE {o.PeriapsisAltitude / 1000:N1} km");
        ImGui.End();
        if (_messageAge < 4) ImGui.GetForegroundDrawList().AddText(new(size.X / 2 - ImGui.CalcTextSize(_message).X / 2, size.Y * .2f), Ui.Theme.Color(Ui.Theme.Accent), _message);
    }
}
