using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Engine.Core;
using System.Numerics;
using Game.Client.Screens;
using Game.Client.Screens.Centre;
using Game.Client.Ui;
using Game.Core.Campaigns;
using ImGuiNET;

namespace Game.Client.Capture;

internal static partial class CaptureScenes
{
    /// <summary>Every face, in every mood.</summary>
    private sealed class PortraitSheet(GameServices services) : IScreen
    {
        private static readonly string[] Cast = ["okafor", "varga", "halloran", "rendell", "pemberton-ash", "quayle", "hollis", "ostrander",
            "adeyemi", "pell"];
        private static readonly string[] Crew = ["marsh", "rao", "lindqvist", "fell", "sorrell", "castellanos", "blum", "okonjo-pike",
            "vantongeren", "wainwright"];
        public void Render(double alpha)
        {
            services.Renderer.BeginFrame(new(new(default, Engine.Core.QuatD.Identity, 1, .1), new(1e11, 0, 0), 1, 0)); services.Renderer.EndFrame();
        }
        public void DrawUi(double seconds)
        {
            var canvas = Canvas.Background; canvas.Fill(Vector2.Zero, ImGui.GetIO().DisplaySize, Theme.Color(new Vector4(.05f, .07f, .1f, 1)));
            for (int i = 0; i < 10; i++)
            {
                float x = 20 + i * 156; Portrait.Draw(canvas, new(x, 20), 148, Cast[i]);
                Portrait.Draw(canvas, new(x, 180), 148, Cast[i], new(Expression.Pleased, 0, .8f));
                Portrait.Draw(canvas, new(x, 340), 148, Cast[i], new(Expression.Worried));
                Portrait.Draw(canvas, new(x, 520), 148, Crew[i], new(Expression.Calm), 1, (CrewRole)(i % 3));
                Portrait.Draw(canvas, new(x, 680), 148, Crew[i], new(Expression.Pleased), 1, (CrewRole)(i % 3), true);
                Portrait.Draw(canvas, new(x, 838), 48, Cast[i]);
            }
        }
    }

    // ---- careers to look at ---------------------------------------------

    /// <summary>A store in a scratch folder that goes away with the process: pictures never show or touch the player's own.</summary>
    private static CareerStore ScratchCareers() => new(ScratchFolder("careers"));
    private static string ScratchFolder(string what)
    {
        string folder = Path.Combine(Path.GetTempPath(), $"spaceprogram-{what}-{Environment.ProcessId}-{Guid.NewGuid():N}");
        AppDomain.CurrentDomain.ProcessExit += (_, _) => { try { Directory.Delete(folder, true); } catch (IOException) { } };
        return folder;
    }
    private static Career Fresh(GameServices s, bool told = true)
    {
        var career = Career.Begin(s.Content, ScratchCareers(), "Meridian", 7); if (!told) return career;
        career.MarkSeen("opening"); career.MarkSeen("act-1"); career.Waiting.Clear(); career.Save(); return career;
    }

    /// <summary>Years in: two acts done, people hired and lost, craft out there and the first strays seen.</summary>
    private static Career Late(GameServices s)
    {
        var career = Fresh(s); var c = career.Campaign; var state = c.State; double day = career.Calendar.DaySeconds;
        state.TimeSeconds = 611 * day + 8100;
        state.Funds = 143_250; state.Science = 131; state.Reputation = 236; state.Act = 3; state.Flags["disclosure"] = "public"; state.Active.Clear();
        double at = 2 * day;
        foreach (var m in c.Content.Missions.Values.Where(m => m.Act <= 2 && m.Kind != MissionKind.Contract).OrderBy(m => m.Act).ThenBy(m => m.Order))
        { state.Completed[m.Id] = new(at, m.Title, m.Reward, Math.Min(1, m.Bonus.Count), 1, m.Choices.FirstOrDefault()?.Id); at += 31 * day; }
        foreach (string id in new[] { "matches", "coming-back", "separation", "legs", "bigger-shed", "room-for-one", "unattended", "nudging",
            "good-look", "long-nozzles", "loud-engines",
            "strapped-on", "patient-bell", "two-and-a-half", "sunday-engine", "atlas", "company", "lights-on", "sensible-legs" }) state.Tech.Add(id);
        foreach (string body in new[] { "Terra", "Luna", "Rust" }) state.Visited.Add(body);
        void Join(string id, int flights, double xp, CrewStatus status, string? vessel = null, string[]? deeds = null, double? lost = null)
        {
            var d = c.Content.Crew[id];
            state.Crew[id] = new() { Id = id, Name = d.Name, Role = d.Role, Bio = d.Bio, Character = d.Character, Essential = d.Essential,
                Experience = xp, Status = status, Vessel = vessel, Flights = flights,
                SecondsFlown = flights * 41_000.0, Bodies = new(deeds ?? ["space"], StringComparer.Ordinal),
                Epitaph = lost is null ? null : d.Epitaph, LostAt = lost, ReadyAt = status == CrewStatus.Injured ? state.TimeSeconds + 11 * day : 0 };
        }
        Join("rendell", 14, 160, CrewStatus.Ready, null, ["space", "orbit:Terra", "reach:Luna", "orbit:Luna", "land:Luna"]);
        Join("rao", 5, 42, CrewStatus.Ready, null, ["space", "orbit:Terra"]);
        Join("marsh", 4, 75, CrewStatus.Away, "Kettle One", ["space", "orbit:Terra", "reach:Luna", "land:Luna"]);
        Join("blum", 2, 14, CrewStatus.Injured); Join("fell", 3, 20, CrewStatus.Lost, null, null, 233 * day);
        Join("lindqvist", 7, 60, CrewStatus.Lost, null, null, 402 * day);
        FlightRecord Flown(string name, params string[] crew) =>
            new() { Vessel = name, Crew = crew,
            Data = name == "Kettle One" ? [new("d1", "surface-sample/Luna/landed/Mare", "surface-sample", "Luna", "landed", "Mare", "", 14, 0, "")]
            : [] };
        var terra = s.Content.Get<Game.Core.Flight.WorldDefinition>("systems", "sol").Build(); double Mu(string b) => terra[b].GravitationalParameter;
        state.Vessels["Kettle One"] =
            new("Kettle One", "Luna", true, 8.5, 31.2, null, ["marsh"], 588 * day, 592 * day, 31_400, Flown("Kettle One", "marsh"));
        state.Vessels["Long Look"] =
            new("Long Look", "Terra", false, 0, 0, new(2.1e7, .58, .42, .3, 1.1, .4, 0, Mu("Terra")), [], 310 * day, 311 * day, 18_200,
            Flown("Long Look"));
        state.Vessels["Postcard"] =
            new("Postcard", "Rust", false, 0, 0, new(6.4e6, .12, 1.4, 2, .3, 2.2, 0, Mu("Rust")), [], 402 * day, 560 * day, 27_900,
            Flown("Postcard"));
        foreach (var (key, value) in new (string, double)[] { ("flights", 41), ("recoveries", 27), ("vesselsLost", 6), ("landings", 33),
            ("maxAltitude", 6.1e10), ("maxSpeed", 11_240), ("flightSeconds", 9.4e6), ("scienceEarned", 912), ("missionsCompleted", 22),
            ("contractsCompleted", 6), ("fundsEarned", 611_000), ("fundsSpent", 498_000), ("crewLost", 2), ("experiments", 74) })
                state.Statistics[key] = value;
        foreach (string key in new[] { "temperature/Terra/landed/Shores", "pressure/Terra/lowAir/Shores", "surface-sample/Luna/landed/Mare",
            "seismic/Luna/landed/Mare" })
            state.Collected[key] = 1;
        state.Events.Add(new("strays", 190 * day) { StartedAt = 192 * day });
        foreach (string seen in new[] { "stray-1-strike", "stray-2-strike", "stray-3-strike" }) state.Flags["seen." + seen] = "true";
        FlightOutcome[] fates = [FlightOutcome.Recovered, FlightOutcome.Recovered, FlightOutcome.LeftInOrbit, FlightOutcome.Recovered,
            FlightOutcome.Destroyed, FlightOutcome.LeftOnSurface];
        string[] names = ["Firefly", "Charabanc", "Long Look", "Daymark", "Dray Horse", "Kettle One"];
        for (int i = 0; i < 18; i++)
            state.Log.Add(new($"{names[i % 6]}{(i < 6 ? "" : $" {i / 6 + 1}")}", (20 + i * 33) * day, (21 + i * 33) * day, fates[i % 6], i % 6 == 5
                ? "Luna" : "Terra", i % 3 == 0 ? ["rendell", "rao"] : [], 4_000 + i * 900, fates[i % 6] == FlightOutcome.Recovered ? 3_000 + i * 700 : 0,
                i * 2.5, 40_000 + i * 90_000, 1200 + i * 400, []));
        var past = c.Content.Missions.Values.Where(m => m.Act < 3 && m.Reward.Funds > 0).ToArray();
        var ledger = career.Journal.Ledger; double balance = 24_000; var random = new Random(4);
        for (int i = 0; i < 90; i++)
        {
            double sum = i % 3 == 0 ? -(2_000 + random.Next(9_000)) : i % 7 == 0 ? 2_400 : 1_500 + random.Next(7_500);
            if (balance + sum < 1000) sum = 6_000;
            balance += sum;
            ledger.Add(new((3 + i * 6.7) * day, sum < 0 ? $"Launch of {names[i % 6]}"
                : i % 7 == 0 ? "Monthly grant" : past[i % past.Length].Title, sum, balance));
        }
        state.Funds = balance;
        state.NextGrantAt = state.TimeSeconds + 9.4 * day; state.NextContractsAt = state.TimeSeconds + .2 * day;
        career.MarkSeen("act-2"); career.MarkSeen("act-3"); career.Save();
        var again = career.Store.Read(s.Content, career.Folder); again.Wait(day * .25);
        foreach (var m in again.Campaign.AvailableMissions.Where(m => m.Kind == MissionKind.Contract).Take(1).ToArray())
            again.Do("", () => again.Campaign.Accept(m.Id));
        foreach (string id in new[] { "postcards-from-rust" })
            if (again.Campaign.AvailableMissions.Any(m => m.Id == id)) again.Do("", () => again.Campaign.Accept(id));
        again.Waiting.Clear(); return again;
    }
    private static CareerStore SampleCareers(GameServices s)
    {
        // The damaged one first: the menu offers the career that was played last.
        var store = ScratchCareers(); var broken = Career.Begin(s.Content, store, "Kettle and Fence", 3);
        File.WriteAllText(store.FileOf(broken.Folder), "{ half a career");
        var first = Career.Begin(s.Content, store, "Meridian", 7);
        first.Do("", () => first.Campaign.AdvanceTime(4 * first.Calendar.DaySeconds)); return store;
    }

    // ---- being there ----------------------------------------------------

    /// <summary>Works a screen the way a player does: finds controls by name, moves the pointer there and presses.</summary>
    /// <remarks>Steps: <c>click name</c>, <c>hover name</c>, <c>key Name</c>, <c>wait frames</c>, <c>at x,y</c>.</remarks>
    private sealed class Tour(params string[] steps)
    {
        private int _step, _since; private GameServices? _services;
        internal Tour On(GameServices services) { _services = services; Kit.Seen = []; services.Ui.ScriptedPointer = new(-50, -50); return this; }
        internal void Run(IScreen screen, int frame)
        {
            var ui = _services!.Ui; _since++;
            if (_step >= steps.Length) return;
            var parts = steps[_step].Split(' ', 2);
            void Done() { _step++; _since = 0; }
            switch (parts[0])
            {
                case "wait": if (_since >= int.Parse(parts[1])) Done(); return;
                case "key": screen.KeyDown(Enum.Parse<Silk.NET.Input.Key>(parts[1])); Done(); return;
                case "at": var xy = parts[1].Split(',').Select(float.Parse).ToArray(); ui.ScriptedPointer = new(xy[0], xy[1]); Done(); return;
            }
            if (_services.Pad.InUse) { if (Walk(_services, parts[1], _since, press: parts[0] == "click")) Done(); return; }
            // A few quiet frames let panels settle, then point, press and release on frames of their own.
            if (_since < 8) return; if (_since == 8)
            {
                if (Kit.Seen!.TryGetValue(parts[1], out var box)) ui.ScriptedPointer = box.Min + box.Size / 2;
                else if (frame < 100000)
                {
                    Console.WriteLine($"  no control called \"{parts[1]}\"; there are: {string.Join(", ", Kit.Seen.Keys.Order())}");
                    Environment.ExitCode = 1; Done();
                }
                return;
            }
            if (parts[0] == "hover") { if (_since > 12) Done(); return; }
            if (_since == 11) ui.ScriptedPress = true;
            else if (_since == 13) { ui.ScriptedPress = false; Kit.Seen!.Clear(); } else if (_since > 16) Done();
        }
    }
    private static CaptureScene Visit(string name, Func<GameServices, IScreen> create, int frames, params string[] steps)
    { var tour = new Tour(steps); return new(name, s => { tour.On(s); return create(s); }, tour.Run, frames); }
    /// <param name="hour">Waits for this part of the day, and a little longer.</param>
    private static SpaceCentreScreen AtHome(GameServices s, Career career, string? hour = null, double longer = 0)
    {
        var centre = new SpaceCentreScreen(s, career); double now = career.State.TimeSeconds, t = now;
        if (hour is not null)
        {
            while (centre.Scene.HourAt(t) != hour) t += 60;
            career.Wait(t + longer - now); career.Waiting.Clear(); centre.Scene.ShowTime(career.State.TimeSeconds, settled: true);
        }
        centre.Speech.Clear(); return centre;
    }

    [CaptureGroup] private static IEnumerable<CaptureScene> CentreScenes()
    {
        yield return new("portraits", s => new PortraitSheet(s), Frames: 3);
        yield return Visit("opening-title", s => new SpaceCentreScreen(s, Fresh(s, false)), 150);
        yield return Visit("opening-cast", s => new SpaceCentreScreen(s, Fresh(s, false)), 420, "wait 60", "key Space", "wait 150", "key Space",
            "wait 4", "key Space");
        yield return Visit("centre-day", s => AtHome(s, Fresh(s), "afternoon", 600), 60);
        yield return Visit("centre-morning", s => AtHome(s, Fresh(s)), 60);
        yield return Visit("centre-night", s => AtHome(s, Late(s), "night", 3000), 60);
        yield return Visit("centre-dusk", s => AtHome(s, Late(s), "dusk"), 60);
        yield return Visit("centre-hover", s => AtHome(s, Late(s), "morning", 1200), 60, "wait 20", "at 800,360");
        yield return Visit("centre-wait", s => AtHome(s, Fresh(s)), 90, "key T", "wait 20");
        yield return Visit("centre-calendar", s => AtHome(s, Fresh(s)), 170, "click Wait…", "click Until the next grant", "wait 70");
        yield return Visit("missions", s => AtHome(s, Late(s)), 160, "click door1", "wait 60");
        yield return Visit("briefing", s => AtHome(s, Fresh(s)), 160, "click door1", "wait 60");
        yield return Visit("missions-done", s => AtHome(s, Late(s)), 190, "click door1", "click tab2", "wait 40");
        yield return Visit("hangar-room", s => AtHome(s, Fresh(s)), 160, "click door2", "wait 60");
        yield return Visit("launch", s => AtHome(s, Late(s)), 260, "click door2", "wait 60", "click Take it to the pad", "wait 90");
        yield return Visit("research", s => AtHome(s, Late(s)), 160, "click door3", "wait 60");
        yield return Visit("research-early", s =>
        {
            var c = Fresh(s); c.State.Science = 22; return AtHome(s, c);
        }, 220, "click door3", "wait 60", "click Start work · 14", "wait 18");
        yield return Visit("crew", s => AtHome(s, Late(s)), 160, "click door4", "wait 60");
        yield return Visit("applicants", s => AtHome(s, Fresh(s)), 190, "click door4", "click tab1", "wait 40");
        yield return Visit("memorial", s => AtHome(s, Late(s)), 260, "click door4", "click tab2", "wait 100");
        yield return Visit("memorial-empty", s => AtHome(s, Fresh(s)), 260, "click door4", "click tab2", "wait 100");
        yield return Visit("tracking", s => AtHome(s, Late(s)), 190, "click door5", "click tab0", "click vLong Look", "wait 30");
        yield return Visit("planetarium", s => AtHome(s, Late(s)), 260, "click door5", "click tab1", "click bLuna", "wait 80");
        yield return Visit("sky-news", s => AtHome(s, Late(s)), 190, "click door5", "click tab2", "wait 40");
        yield return Visit("office", s => AtHome(s, Late(s)), 160, "click door6", "wait 60");
        yield return Visit("policy", s => AtHome(s, Late(s)), 190, "click door6", "click tab2", "wait 40");
        yield return Visit("letters", s => AtHome(s, Late(s)), 190, "click door6", "click tab3", "wait 40");
        yield return Visit("logbook", s => AtHome(s, Late(s)), 190, "click door6", "click tab4", "wait 40");
        yield return Visit("decision", s => AtHome(s, Deciding(s)), 170, "click door1", "wait 40", "click Decide…", "wait 60", "hover choice1");
        yield return Visit("decided", s => AtHome(s, Deciding(s)), 330, "click door1", "wait 40", "click Decide…", "wait 60", "click choice0",
            "wait 10", "click That is my decision", "wait 90");
        yield return Visit("decision-roof", s => AtHome(s, Decided(s, "push-luna", 5)), 170, "click door1", "wait 40", "click cardthe-roof", "click Decide…", "wait 60");
        // The middle of the career: a question with a price, four voyages, and the things that happen while everybody waits.
        yield return Visit("act2-question", s => AtHome(s, Before(s, "a-good-year", 166_000, 140)), 170, "click door1", "wait 40", "click Decide…", "wait 60");
        yield return Visit("act3-stone", s => AtHome(s, Before(s, "into-the-kettle", 197_000, 250)), 160, "click door1", "wait 60");
        yield return Visit("act3-question", s => AtHome(s, Before(s, "one-long-table", 171_000, 716)), 170, "click door1", "wait 40", "click Decide…", "wait 60");
        yield return Visit("act3-scales", s => AtHome(s, Before(s, "past-the-last-light", 223_000, 545)), 160, "click door1", "click cardpast-the-last-light", "wait 60");
        yield return Visit("wait-seat", s => AtHome(s, Decided(s, "push-luna", 232)), 170, "click door1", "click tab0", "wait 40", "click cardone-spare-seat", "wait 60");
        yield return Visit("wait-coast", s => AtHome(s, Decided(s, "push-luna", 332)), 170, "click door1", "wait 40", "click cardthe-coast", "click Decide…", "wait 60");
        yield return Visit("wait-shift", s => AtHome(s, Decided(s, "push-luna", 682)), 170, "click door1", "wait 40", "click cardwhere-to-stand", "click Decide…", "wait 60");
        yield return Visit("wait-yard", s => AtHome(s, Decided(s, "push-luna", 682), "dusk"), 60);
        yield return Visit("act4-yard", s => AtHome(s, Decided(s, "push-luna", 45, landed: true), "afternoon", 600), 60);
        yield return Visit("act4-cost", s => AtHome(s, Decided(s, "push-luna", 45, landed: true)), 190, "click door1", "click tab0", "wait 20", "click cardone-arm", "wait 40");
        yield return Visit("act4-too-dear", s => AtHome(s, Decided(s, "go-and-meet-it", 45, 61_000)), 220, "click door1", "click tab0", "wait 20", "click cardalongside", "wait 40", "at 1480,806", "wait 30");
        yield return Visit("act4-eve", s =>
        {
            var c = Decided(s, "push-luna", 760); c.Campaign.State.Flags["window-flown"] = "true"; c.Wait(3600); c.Waiting.Clear(); return AtHome(s, c, "dusk");
        }, 60);
        yield return Visit("act4-wait", s => AtHome(s, Decided(s, "push-luna", 5)), 90, "key T", "wait 20");
        yield return Visit("works", s => AtHome(s, Keeping(s)), 190, "click door6", "click tab1", "wait 40");
        yield return Visit("works-accounts", s => AtHome(s, Keeping(s)), 160, "click door6", "wait 60");
        yield return Visit("act4-passed", s => AtHome(s, Decided(s, "empty-the-hut", 850)), 190, "click door1", "wait 60");
        yield return Visit("epilogue-title", s => AtHome(s, Told(s)), 150);
        yield return Visit("epilogue-page", s => AtHome(s, Told(s)), 330, "wait 120", "key Space", "wait 150");
        var endings = new List<(string, Func<GameServices, Career>)> { ("lost", Told), ("saved", Pushed), ("old", Forgotten) };
        // Real careers too, such as those a played-through career leaves behind: a folder of saves that have reached the epilogue.
        if (Environment.GetEnvironmentVariable("SPACE_ENDING_SAVES") is { Length: > 0 } saves)
            foreach (string file in Directory.EnumerateFiles(saves, "*.json").Order(StringComparer.Ordinal))
                endings.Add((Path.GetFileNameWithoutExtension(file), s => Played(s, file)));
        foreach (var (ending, career) in endings)
            foreach (string part in new[] { "title", "luna", "hut", "record", "known", "credit", "lost", "relief", "closing", "credits" })
                yield return Visit($"ending-{ending}-{part}", s => Ended(AtHome(s, career(s)), part), part == "credits" ? 700 : 330);
        yield return Visit("ending-over", s => AtHome(s, Told(s)), 9000, Enumerable.Range(0, 24).SelectMany(_ => new[] { "wait 230", "key Space" }).ToArray());
        yield return Visit("career-hangar", s => AtHome(s, Fresh(s)), 220, "click door2", "wait 40", "click Change it in the hall", "wait 100");
        yield return Visit("career-poll", s => AtHome(s, Fresh(s)), 330, "click door2", "wait 40", "click Change it in the hall", "wait 90",
            "click Launch", "wait 80");
        yield return Visit("new-career", s => new MainMenuScreen(s, SampleSaves(s), SampleCareers(s)), 60, "click New career", "wait 20");
        yield return Visit("load-career", s => new MainMenuScreen(s, SampleSaves(s), SampleCareers(s)), 60, "click Load game", "wait 20");
        yield return Visit("career-flight", s => Hopping(s, false), 60, "wait 30");
        yield return Visit("career-science", s => Hopping(s, false), 90, "key B", "wait 60");
        yield return Visit("career-pause", s => Hopping(s, false), 60, "key Escape", "wait 30");
        yield return Visit("report", s => Hopping(s, true), 120, "wait 90");
        yield return Visit("homecoming", s => Hopping(s, true), 260, "wait 20", "click Recover craft", "wait 180");
        yield return Visit("memoriam", Mourning, 220, "wait 200");
    }

    /// <summary>The day the last window has to be decided on.</summary>
    private static Career Deciding(GameServices s)
    {
        var career = Late(s); var c = career.Campaign; c.State.Act = 4; c.State.Active.Clear(); c.State.Contracts.Clear();
        foreach (var m in c.Content.Missions.Values.Where(m => m.Kind != MissionKind.Contract
            && (m.Act < 4 || m.Order < c.Content.Missions["the-last-window"].Order)))
            c.State.Completed.TryAdd(m.Id, new(career.State.TimeSeconds, m.Title, m.Reward, 0, 1, m.Choices.FirstOrDefault()?.Id));
        // One look at the pad, so that there is a world for the Visitor to come to.
        var design = s.Content.Get<Game.Craft.CraftDesign>("crafts", "firefly"); c.EndFlight(c.BeginFlight(new(s.Parts.Build(design), "Firefly")));
        career.Wait(60); career.MarkSeen("act-4"); career.Waiting.Clear(); return career;
    }
    /// <summary>The morning on which one of the programme's jobs comes up, with all before it done.</summary>
    private static Career Before(GameServices s, string id, double funds, double science)
    {
        var career = Fresh(s); var c = career.Campaign; var job = c.Content.Missions[id]; c.State.Active.Clear(); c.State.Contracts.Clear();
        foreach (var m in c.Content.Missions.Values.Where(m => m.Kind != MissionKind.Contract && (m.Act < job.Act || m.Act == job.Act && m.Order < job.Order)))
            c.State.Completed.TryAdd(m.Id, new(0, m.Title, m.Reward, 0, 1, m.Choices.FirstOrDefault()?.Id));
        c.State.Act = job.Act; c.State.Funds = funds; c.State.Science = science; c.State.Reputation = 120; if (job.Act > 2) c.State.Flags["luna-hut"] = "true"; career.Wait(60);
        for (int act = 1; act <= job.Act; act++) career.MarkSeen($"act-{act}");
        career.Waiting.Clear(); return career;
    }
    /// <summary>After the decision, some days on, with whatever that has opened.</summary>
    private static Career Decided(GameServices s, string choice, double days, double funds = 143_250, bool landed = false)
    {
        var career = Deciding(s); var c = career.Campaign; if (career.Do("", () => c.Choose("the-last-window", choice)) is { } problem) throw new InvalidOperationException(problem);
        if (landed) { c.State.Completed["the-heel"] = new(career.State.TimeSeconds, "The Heel", Reward.None, 0, 1); c.State.Opened.Add("one-arm"); }
        c.State.Funds = funds; career.Wait(days * career.Calendar.DaySeconds); career.Waiting.Clear(); career.MarkSeen("epilogue"); return career;
    }
    private static Career Keeping(GameServices s)
    {
        var career = Decided(s, "empty-the-hut", 20, 260_000);
        foreach (string id in new[] { "long-shed", "desmonds-ring", "the-hut", "night-desk" }) career.Do("", () => career.Campaign.OpenFacility(id));
        career.Do("", () => career.Campaign.CloseFacility("night-desk")); career.Waiting.Clear(); return career;
    }
    /// <summary>The Visitor has gone by, and the last flight has been flown.</summary>
    private static Career Told(GameServices s)
    {
        var career = Decided(s, "empty-the-hut", 850); var c = career.Campaign; career.State.Flags["epilogue"] = "true"; career.State.Act = 4;
        career.Journal.Seen.Remove("epilogue"); career.Waiting.Clear(); return career;
    }

    /// <summary>Luna got out of the way in time.</summary>
    private static Career Pushed(GameServices s)
    {
        var career = Decided(s, "push-luna", 45, 900_000); var c = career.Campaign;
        foreach (var (flag, value) in new[] { ("luna-pushed", "true"), ("push", "early"), ("arms", "two") }) c.State.Flags[flag] = value;
        career.Wait(806 * career.Calendar.DaySeconds); c.State.Flags["epilogue"] = "true"; career.Journal.Seen.Remove("epilogue"); career.Waiting.Clear(); return career;
    }
    /// <summary>A save that says the story is over and hardly anything else.</summary>
    private static Career Forgotten(GameServices s)
    {
        var career = Fresh(s); var state = career.Campaign.State; state.Flags.Clear(); state.Flags["epilogue"] = "true"; state.World = null; state.Act = 4; return career;
    }
    private static Career Played(GameServices s, string file)
    {
        var campaign = Campaign.Load(s.Content, File.ReadAllText(file), out _);
        if (!campaign.State.Flags.ContainsKey("epilogue")) throw new InvalidDataException($"{file} has not reached the epilogue.");
        var career = new Career(ScratchCareers(), "played", "Meridian", campaign, new()); career.Waiting.Clear();
        career.MarkSeen("opening"); for (int act = 1; act <= campaign.State.Act; act++) career.MarkSeen($"act-{act}");
        return career;
    }
    private static SpaceCentreScreen Ended(SpaceCentreScreen centre, string part)
    {
        if (centre.Chapter is not Epilogue end) throw new InvalidOperationException("The yard did not open the epilogue.");
        if (part != "title") end.OpenAt(part); return centre;
    }

    /// <summary>The first mission, flown for real by a script.</summary>
    private static FlightScreen Hopping(GameServices s, bool down)
    {
        var career = Fresh(s); var design = s.Content.Get<Game.Craft.CraftDesign>("crafts", "firefly");
        if (career.Launch(new(s.Parts.Build(design), "Firefly"), design) is { } problem) throw new InvalidOperationException(problem);
        var screen = CareerFlow.FlightScreenFor(s, career); screen.Session.Controls.Throttle = 1; screen.Session.Stage();
        var flight = screen.Session;
        for (int i = 0; i < 1100 || down && i < 90000; i++)
        {
            var t = flight.Telemetry;
            if (!down) Ascend(flight);
            else
            {
                Vec3d nose = t.Orientation.Conjugate().Rotate(t.Up), w = t.AngularVelocityBody;
                (flight.Controls.Pitch, flight.Controls.Yaw) = (Math.Clamp(nose.Z * 4 - w.X * 6, -1, 1), Math.Clamp(-nose.X * 4 - w.Z * 6, -1, 1));
                // One motor is plenty to see the sea from; the other stays packed until the way down.
                if (t.VerticalSpeed < 0 && t.AltitudeTerrain < 2500) flight.DeployParachutes();
                if (i == 900) foreach (string id in new[] { "temperature", "pressure" }) career.Campaign.PerformScience(flight, id);
                if (i > 3000 && flight.RecoveryProblem(flight.Active) is null) break;
            }
            screen.FixedTick();
        }
        if (down) screen.ShowSummary(); return screen;
    }
    /// <summary>The morning after somebody did not come back.</summary>
    private static SpaceCentreScreen Mourning(GameServices s)
    {
        var career = Late(s); var fell = career.State.Crew["fell"];
        var entry = career.State.Log[^1] with { Vessel = "Dray Horse 4", Outcome = FlightOutcome.Destroyed, Missions = [] };
        return new(s, career, new(entry, 0, 0, 0, 0, [new(fell.Id, fell.Name, CrewStatus.Lost, 0, false)], []));
    }
}
