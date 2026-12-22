using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Game.Client.Ui;
using Game.Craft;
using ImGuiNET;
using Silk.NET.Input;

namespace Game.Client.Screens.Hangar;

internal sealed class HangarScreen : IScreen
{
    private readonly GameServices _services; private readonly HangarView _view; private double _seconds;
    internal HangarBench Bench { get; }
    internal HangarScreen(GameServices services, CraftDesign? design = null) { _services = services; _view = new(services); Bench = new(services.Parts, design); }
    public void Update(double seconds) { _seconds = seconds; Bench.Screen = _services.Ui.Size; Bench.Camera.Margins = (340, 320, 60, 20); }
    public void Render(double alpha) { Bench.FrameAll(); Bench.Camera.Settle(Bench.Screen); _view.Draw(Bench, _seconds); }
    public void Dispose() => _view.Dispose();
}
