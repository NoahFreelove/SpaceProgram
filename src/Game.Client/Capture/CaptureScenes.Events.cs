using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Engine.Core;
using Engine.Sim;
using Game.Client.Flight;
using Game.Client.Screens;
using Game.Client.Screens.Centre;
using Game.Client.Visuals;
using Game.Core.Flight;

namespace Game.Client.Capture;

/// <summary>The universe events, each at its moment.</summary>
internal static partial class CaptureScenes
{
    /// <summary>A session seen from a camera that follows a body instead of a craft.</summary>
    private sealed class OrreryScreen(GameServices services, FlightSession session, string body, double distance, double yaw, double pitch) : IScreen
    {
        private readonly FlightView _view = new(services);
        public void Render(double alpha)
        {
            var camera = new FlightCamera { Focus = session.System[body].AbsolutePosition(session.Clock.CurrentSeconds), Distance = distance,
                Yaw = yaw, Pitch = pitch };
            _view.Draw(session, camera, alpha, map: false); _view.Finish();
        }
        public void Dispose() => _view.Dispose();
    }

    /// <summary>With SPACE_EVENT_FRAMES set, holds each scene still for that many frames and prints what a frame of it costs.</summary>
    [CaptureGroup]
    private static IEnumerable<CaptureScene> EventScenes() => Weighed(EventSceneList());
    private static IEnumerable<CaptureScene> Weighed(IEnumerable<CaptureScene> scenes)
    {
        if (!int.TryParse(Environment.GetEnvironmentVariable("SPACE_EVENT_FRAMES"), out int frames)) return scenes;
        long before = 0; GameServices? using_ = null; var costs = new PassCosts();
        return scenes.Select(scene => scene with
        {
            Frames = frames, Create = s => {
                using_ = s; s.Renderer.TimingsEnabled = true; return scene.Create(s); },
            Step = (_, frame) =>
            {
                costs.Note(using_!.Renderer);
                if (frame == frames - 101) before = GC.GetAllocatedBytesForCurrentThread(); if (frame != frames - 1) return;
                long each = (GC.GetAllocatedBytesForCurrentThread() - before) / 100; var r = using_!.Renderer;
                Console.WriteLine($"  {r.DeviceName} {r.Width}x{r.Height} {r.Quality}: {r.Timings.Sum(t => t.Milliseconds):N2} ms GPU, {each / 1024.0:N1} KB a frame\n  "
                    + string.Join("  ", r.Timings.Select(t => $"{t.Name} {t.Milliseconds:N2}")) + "\n" + costs);
            },
        });
    }

    /// <summary>What each pass costs by itself, on a GPU that other programs are using too.</summary>
    private sealed class PassCosts
    {
        private readonly Dictionary<string, double> _most = [], _least = [], _longest = [];
        internal void Note(Game.Rendering.SceneRenderer renderer)
        {
            foreach (var t in renderer.Timings)
            {
                if (t.Milliseconds > _most.GetValueOrDefault(t.Name)) _most[t.Name] = t.Milliseconds;
                if (t.Longest > 0 && t.Longest < _longest.GetValueOrDefault(t.Name, 1e9)) _longest[t.Name] = t.Longest;
                if (t.Milliseconds > 0 && t.Milliseconds < _least.GetValueOrDefault(t.Name, 1e9)) _least[t.Name] = t.Milliseconds;
            }
        }
        /// <summary>The quietest moment of what runs every frame, and the longest run of what does not: the average waters that down.
        /// With --time-draws the last line gives the longest single draw of each pass.</summary>
        /// <remarks>Whatever is timed first in the first frame also waits for all the driver still had to do from starting up. A ring map
        /// of 70 ms or more is that; drawn with nothing queued before it, it takes 1 ms.</remarks>
        public override string ToString()
        {
            static bool Rare(string name) => name is "lens sky" or "ring map";
            return "  quietest: " + string.Join("  ", _least.Where(t => !Rare(t.Key)).Select(t => $"{t.Key} {t.Value:N2}"))
                + "\n  now and then: " + string.Join("  ", _most.Where(t => Rare(t.Key)).Select(t => $"{t.Key} {t.Value:N2}"))
                + "\n  longest piece: " + string.Join("  ", _longest.Select(t => $"{t.Key} {t.Value:N2}"));
        }
    }

    private static IEnumerable<CaptureScene> EventSceneList()
    {
        // Reaching an event can take half a minute of simulation. While working on one, SPACE_EVENT_CACHE names a folder that remembers the way there.
        FlightSession Reach(GameServices services, LaunchKind launch, string set, string moment, Func<FlightSession, bool> until, long finest = 1, double after = 0)
        {
            string? memory = Environment.GetEnvironmentVariable("SPACE_EVENT_CACHE") is { Length: > 0 } folder ? Path.Combine(folder, $"{set}-{moment}.json") : null;
            if (memory is not null && File.Exists(memory)) return FlightSession.Load(services.Content, File.ReadAllText(memory));
            var flight = FlightScreen.StockFlight(services, launch); flight.AddEvents(set);
            for (int guard = 0; guard < 4000000 && !until(flight); guard++) {
                flight.RequestedWarp = flight.Controller.Vessels.Count > 1 || flight.Bodies.NBodyWindows.Count > 0 ? finest : 1000000; flight.Tick(); }
            // From the moment itself on, as fast as still lands within a few ticks of the time asked for.
            for (double goal = flight.Clock.CurrentSeconds + after; goal - flight.Clock.CurrentSeconds is > .03 and var left;) {
                flight.RequestedWarp = (long)Math.Pow(10, Math.Clamp(Math.Floor(Math.Log10(left / .06)), 0, 6)); flight.Tick(); }
            flight.RequestedWarp = 1; if (memory is not null) File.WriteAllText(memory, flight.Save()); return flight;
        }
        FlightScreen Stage(GameServices services, LaunchKind launch, string set, Func<FlightSession, bool> until, Action<FlightScreen> frame,
            long finest = 1, string moment = "", double after = 0)
        {
            var screen = new FlightScreen(services, Reach(services, launch, set, moment, until, finest, after)); screen.FixedTick(); frame(screen); return screen;
        }
        void Tick(IScreen screen, int _) => ((FlightScreen)screen).FixedTick();
        Vessel? Rock(FlightSession f) => f.Controller.Vessels.FirstOrDefault(v => !f.Crafts.Any(c => c.VesselName == v.Name));
        double RockAltitude(FlightSession f) => Rock(f) is { } r ? r.ParentRelativeState(f.Clock.CurrentSeconds).Position.Length - r.Parent.Radius : double.MaxValue;
        // The camera looks along -Z of its yaw; heading is where it looks, clockwise from north.
        void Look(FlightScreen s, double heading, double pitch, double distance) {
            s.Camera.Yaw = -heading * Math.PI / 180; s.Camera.Pitch = pitch * Math.PI / 180; s.Camera.Distance = distance; }

        CaptureScene Bolide(string name, Func<FlightSession, bool> until, double heading, double pitch, double after = 0, double distance = 60) =>
            new("bolide-" + name, s => Stage(s, LaunchKind.Pad, "first-light", until, f => {
                f.Hud.Visible = false; Look(f, heading, pitch, distance); }, moment: name, after: after), Tick, 4);
        bool Struck(FlightSession f) => f.System["Terra"].Craters.Count > 0;
        yield return Bolide("1", f => RockAltitude(f) < 52000, 162, -40);
        yield return Bolide("2", f => RockAltitude(f) < 34000, 180, -46);
        yield return Bolide("3", f => RockAltitude(f) < 13000, 339, -14);
        yield return Bolide("4", Struck, 339, -9, 1);
        yield return Bolide("5", Struck, 339, -12, 12);
        yield return Bolide("6", Struck, 339, -16, 100);
        yield return Bolide("8", Struck, 339, -16, 700);
        yield return Bolide("7", Struck, 339, -16, 260);

        // The strike itself as it is lived through, with eyes that need time to adapt: every tick from just before it is drawn.
        foreach (double after in new[] { .06, .3, 1, 2, 4, 8, 15, 30, 60 }) yield return new("strike-" + after, s => Stage(s, LaunchKind.Pad, "first-light",
            f => f.Bodies.Events is not null && EventChronicle.Of(f) is var c && Caught(c, f) is { } rock && rock.Landing - f.Clock.CurrentSeconds < .4,
            f => { f.Hud.Visible = false; Look(f, 327, -7, 75); }, moment: "eve"), Tick, 20 + (int)(after * 50));
        // The blast wave reaches the pad two and a half minutes later.
        foreach (double after in new[] { 153, 156, 157.6, 159, 163, 175 }) yield return Bolide("front-" + after, Struck, 327, -7, after, 75);
        Strike? Caught(EventChronicle c, FlightSession f) { c.Update(f); return c.Strikes.Count > 0 ? c.Strikes[0] : null; }

        CaptureScene Watched(string name, LaunchKind launch, string set, string moment, Func<FlightSession, bool> until, double after = 0, bool prompt = false) =>
            new("watch-" + name, s => Stage(s, launch, set, until, f => { if (prompt) Look(f, 160, 6, 60); else f.WatchEvent(); }, set == "visitor"
                ? 100 : 1, moment, after), Tick, 24);
        yield return Watched("prompt", LaunchKind.Pad, "first-light", "2", f => RockAltitude(f) < 34000, prompt: true);
        yield return Watched("prompt-orbit", LaunchKind.Orbit, "first-light", "orbit-chase", f => RockAltitude(f) < 33000, prompt: true);
        yield return Watched("fireball", LaunchKind.Pad, "first-light", "2", f => RockAltitude(f) < 34000);
        yield return Watched("impact", LaunchKind.Pad, "first-light", "7", Struck, 260);
        yield return Watched("chase", LaunchKind.Orbit, "first-light", "orbit-chase", f => RockAltitude(f) < 33000);
        yield return Watched("ground-zero", LaunchKind.Orbit, "first-light", "orbit-cloud", Struck, 45);

        // Seen from a body rather than from a craft; the map view's exposure would hide faint gas, so this draws as in flight.
        CaptureScene Orrery(string name, string set, string moment, Func<FlightSession, bool> until, string body, double distance, double yaw,
            double pitch, double after = 0) =>
            new(name, s => new OrreryScreen(s, Reach(s, LaunchKind.Orbit, set, moment, until, 100, after), body, distance, yaw, pitch), null, 6);
        Vec3d Hole(FlightSession f) => f.System.Bodies.FirstOrDefault(b => b.Name == "Visitor") is { } v ? v.AbsolutePosition(f.Clock.CurrentSeconds)
            : new(1e30, 0, 0);
        double ToLuna(FlightSession f) => (Hole(f) - f.System["Luna"].AbsolutePosition(f.Clock.CurrentSeconds)).Length;
        bool Broken(FlightSession f) => f.Bodies.DebrisFields.Count > 0;
        yield return Orrery("visitor-far", "visitor", "open", f => f.Bodies.NBodyWindows.Count > 0, "Visitor", 9e6, .6, .3);
        CaptureScene Charted(string name, string set, string moment, Func<FlightSession, bool> until, string focus, double distance, double after = 0) =>
            new(name, s => Stage(s, LaunchKind.Orbit, set, until, f => { f.ToggleMap(); f.Map.FocusOn(f.Session, focus); f.Map.Frame(f.Session);
                f.Map.Camera.Pitch = .7; f.Map.Settle(distance); }, 100, moment, after), Tick, 12);
        yield return Charted("visitor-map", "visitor", "near", f => ToLuna(f) < 2e6, "Luna", 2.4e7);
        yield return Charted("disruption-map", "visitor", "hours", Broken, "Terra", 3.4e7, 9000);
        // Under the sky of the Cape: the ring by day and night, a shower and a new star before a strike, and the guest itself.
        double Sun(FlightSession f) { double t = f.Clock.CurrentSeconds; Vec3d here = f.Vessel.Parent.AbsolutePosition(t);
            return Vec3d.Dot((f.Vessel.AbsolutePosition(t) - here).Normalized(), (f.System.Root.AbsolutePosition(t) - here).Normalized()); }
        double Height(FlightSession f, Vec3d what) { double t = f.Clock.CurrentSeconds; Vec3d at = f.Vessel.AbsolutePosition(t);
            return Vec3d.Dot((at - f.Vessel.Parent.AbsolutePosition(t)).Normalized(), (what - at).Normalized()); }
        CaptureScene Cape(string name, string set, string moment, Func<FlightSession, bool> until, Func<FlightSession, bool> when, Func<FlightSession,
            Vec3d> at, double aside = 14, int frames = 4, double after = 0, LaunchKind launch = LaunchKind.Pad) =>
            new(name, s =>
            {
                var screen = Stage(s, launch, set, until, f => f.Hud.Visible = false, 100, moment, after); var flight = screen.Session;
                for (int i = 0; i < 60000 && !when(flight); i++) { flight.RequestedWarp = 1000; flight.Tick(); }
                flight.RequestedWarp = 1; double t = flight.Clock.CurrentSeconds;
                Vec3d eye = flight.Vessel.AbsolutePosition(t), up = (eye - flight.Vessel.Parent.AbsolutePosition(t)).Normalized(),
                    east = Vec3d.Cross(flight.Vessel.Parent.Rotation!.Value.SpinAxis, up).Normalized(), to = (at(flight) - eye).Normalized();
                Look(screen, Math.Atan2(Vec3d.Dot(to, east), Vec3d.Dot(to, Vec3d.Cross(up, east))) * 180 / Math.PI + aside,
                    -Math.Clamp(Math.Asin(Vec3d.Dot(to, up)) * 180 / Math.PI, launch == LaunchKind.Pad ? 8 : -80, launch == LaunchKind.Pad ? 50 : 80), 44);
                return screen;
            }, Tick, frames);
        Vec3d East(FlightSession f) { double t = f.Clock.CurrentSeconds; Vec3d eye = f.Vessel.AbsolutePosition(t),
            up = (eye - f.Vessel.Parent.AbsolutePosition(t)).Normalized();
            return eye + (Vec3d.Cross(f.Vessel.Parent.Rotation!.Value.SpinAxis, up).Normalized() + up * .8) * 1e7; }
        yield return Cape("sky-ring-day", "visitor", "cape-ring", Broken, f => Sun(f) is > .5 and < .7, East, -26, after: 1420000);
        // Clouds hide it on most evenings; the third is clear.
        Func<FlightSession, bool> Third(Func<FlightSession, bool> hour) { int times = 0; bool before = false;
            return f => { bool now = hour(f); if (now && !before) times++; before = now; return now && times == 3; }; }
        yield return Cape("sky-ring-dusk", "visitor", "cape-ring", Broken, Third(f => Sun(f) is > -.3 and < -.1), East, -26, after: 1420000);
        yield return Cape("sky-ring-night", "visitor", "cape-ring", Broken, Third(f => Sun(f) is > -.45 and < -.2), East, -26, after: 1420000);
        yield return Cape("visitor-from-orbit", "visitor", "open", f => f.Bodies.NBodyWindows.Count > 0, f => Height(f, Hole(f)) is > .05 and < .25,
            Hole, -16, launch: LaunchKind.Orbit);
        // Minutes before first light the rock is a new star low in the dusk; the night after belongs to its small companions.
        yield return Cape("sky-new-star", "first-light", "star", f => f.Clock.CurrentSeconds > 9600, _ => true, f => EventCamera.Suggest(f)!.Value.Place, -12);
        yield return Cape("sky-shower", "first-light", "night", Struck, f => Sun(f) < -.5, East, -26, 130);
        yield return Watched("visitor", LaunchKind.Orbit, "visitor", "near", f => ToLuna(f) < 2e6);
        yield return Watched("breakup", LaunchKind.Orbit, "visitor", "hour", Broken, 1500);
        yield return Orrery("visitor-near", "visitor", "near", f => ToLuna(f) < 2e6, "Visitor", 1.7e6, .6, .12);
        yield return Orrery("disruption-1", "visitor", "near", f => ToLuna(f) < 2e6, "Luna", 7.5e5, 2.2, .15);
        yield return Orrery("disruption-2", "visitor", "closest", f => ToLuna(f) < 1.05e6, "Luna", 7.5e5, 2.2, .15);
        yield return Orrery("disruption-3", "visitor", "leaving", f => f.System.Bodies.Any(b => b.Name == "Visitor")
            && f.Bodies.NBodyWindows.Count > 0 && ToLuna(f) > 3e7 && f.Clock.CurrentSeconds > 18084400, "Luna", 7.5e5, 2.2, .15);
        yield return Orrery("disruption-4", "visitor", "broken", Broken, "Luna Minor", 9e5, 2.2, .15, 0);
        yield return Orrery("disruption-5", "visitor", "hour", Broken, "Luna Minor", 3.2e6, 2.2, .3, 1500);
        yield return Orrery("disruption-6", "visitor", "hours", Broken, "Terra", 2.6e7, .6, .6, 9000);
        yield return Orrery("disruption-7", "visitor", "days", Broken, "Terra", 2.6e7, .6, .6, 60000);
        yield return Orrery("disruption-8", "visitor", "months", Broken, "Terra", 2.6e7, .6, .45, 1500000);
        yield return Orrery("ring-goliath-1", "ring-maker", "eve", _ => true, "Morsel", 1.6e5, 2.2, .15, 214500);
        yield return Orrery("ring-goliath-2", "ring-maker", "hours", Broken, "Goliath", 5.2e7, .6, .4, 12000);
        yield return Orrery("ring-goliath-3", "ring-maker", "months", Broken, "Goliath", 5.2e7, .6, .4, 3000000);

        // The same skies as the space centre knows them: a career that has been through it.
        Career Since(GameServices s, string set, string moment, Func<FlightSession, bool> until, double after = 0)
        {
            var flight = Reach(s, LaunchKind.Orbit, set, moment, until, 100, after); var career = Late(s); var state = career.State;
            state.World = flight.Save(); state.WorldAt = state.TimeSeconds;
            state.Events.Add(new(set, state.TimeSeconds - flight.Clock.CurrentSeconds) { StartedAt = state.TimeSeconds - flight.Clock.CurrentSeconds });
            foreach (string lost in new[] { "Luna", "Morsel" }.Where(n => flight.System.Bodies.All(b => b.Name != n)))
            {
                state.Flags["lost." + lost] = "true";
                foreach (var v in state.Vessels.Values.Where(v => v.Body == lost).ToArray()) state.Vessels.Remove(v.Name);
            }
            return career;
        }
        CaptureScene Plate(string name, Func<GameServices, Career> career, string body) =>
            Visit("planetarium-" + name, s => AtHome(s, career(s)), 260, "click door5", "click tab1", "click b" + body, "wait 80");
        yield return Plate("lost", s => Since(s, "visitor", "cape-ring", Broken, 1420000), "Luna");
        yield return Plate("piece", s => Since(s, "visitor", "cape-ring", Broken, 1420000), "Luna Minor");
        yield return Plate("ring", s => Since(s, "ring-maker", "months", Broken, 3000000), "Goliath");
        yield return Plate("hole", s => Since(s, "visitor", "open", f => f.Bodies.NBodyWindows.Count > 0), "Visitor");
        yield return Plate("struck", s => Since(s, "first-light", "cape-noon", Struck, 14000), "Terra");
        yield return Visit("centre-ring", s => AtHome(s, Since(s, "visitor", "cape-ring", Broken, 1420000), "dusk", 25500), 60);
    }
}
