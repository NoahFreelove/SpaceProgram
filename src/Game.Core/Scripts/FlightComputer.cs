using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Engine.Core;
using Game.Core.Campaigns;
using Game.Core.Content;
using Game.Core.Flight;
using Game.Scripting;

namespace Game.Core.Scripts;

public enum ScriptNewsKind
{
    /// <summary>It flies the craft from now on.</summary>
    TookControls,
    /// <summary>The pilot has put a hand on the controls, and has them.</summary>
    HandedOver,
    Finished, Failed
}
/// <summary>Something about a script that whoever sits at the controls should be told.</summary>
public sealed record ScriptNews(ScriptNewsKind Kind, RunningScript Script);

/// <summary>Something that a script has said and nobody has heard yet.</summary>
internal sealed record WaitingLine(string Who, string Text);
/// <summary>A script in a save. What has been written by the player is in there with it, so a flight goes on the same after the file was changed.</summary>
/// <param name="SpeaksUntil">Not used any more. It is in saves from before 23 December 2026.</param>
internal sealed record ScriptSave(string Id, string? Pack, string Name, string? Craft, ScriptState State, byte[]? Machine, long[]? Turns, string[] Lines, string? Problem, string? Details,
    bool IsOffControls, Grip? Had, [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] long SpeaksUntil, SortedDictionary<string, string>? Texts,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] long Given = 0, [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] long Said = 0,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] byte[]? Storage = null);
/// <param name="Pilot">Which of them has the controls.</param>
/// <param name="Talk">Steps of the game until what a script is saying has been said.</param>
internal sealed record ComputerSave(ScriptSave[] Scripts, int? Pilot, Grip? Grip, string Active, ScriptEvent[]? Events, [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] PilotsWord? Word = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] long Talk = 0,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] long Legs = 0, [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] long Panels = 0,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] WaitingLine[]? Waiting = null);
/// <summary>What the player has said to scripts by what they did. Each such act has the next number, so that the last word counts.</summary>
/// <param name="Hand">A hand took the controls.</param>
/// <param name="Warp">Somebody stopped a warp that a script wanted.</param>
/// <param name="WarpRests">The tick before which no script warps on, unless it has been told to go on since.</param>
/// <param name="WarpTo">Where the warp is heading that a script wanted.</param>
/// <param name="Left">The script that let go of the controls last, and when.</param>
internal sealed record PilotsWord(long Acts = 0, long Hand = 0, long Warp = 0, long WarpRests = 0, long? WarpTo = null, int? Left = null, long LeftAt = 0);

/// <summary>Runs scripts beside a flight: the programs that the player has started on the computer of the craft, and those of mods that watch every flight.</summary>
/// <remarks>
/// Scripts live in ticks. They have their turns between two ticks of the world, at any warp, and a coast is cut short so that a wait ends at its very
/// tick. What they take is counted in instructions and never measured with a clock, so that a flight is the same on every computer:
/// <list type="bullet">
/// <item>A wait takes at least <see cref="ShortestWait"/> ticks. Ten turns a second are plenty for flying, with a stability system that works every tick.</item>
/// <item>All scripts together get <see cref="Instructions"/> in one turn. Who needs more goes on in the next tick at the same instruction.</item>
/// <item>One script gets at most <see cref="TurnsPerStep"/> turns in one step of the game, however fast time runs, and all of them together
/// <see cref="StopsPerStep"/>. A step at 10x is ten ticks long, so nothing changes while flying; at 1,000x a script that always wants to be asked is asked every two seconds.</item>
/// <item>All of them together get <see cref="StepInstructions"/> in one step, in equal shares, and every turn counts as <see cref="InstructionsToLook"/> besides, because the
/// instruments have to be read for it. Whoever has used up its share goes on in the next step. Whoever has not is woken at the right tick, whatever the others do.</item>
/// </list>
/// A step has 20 ms. Measured on a desktop computer of 2021, eight scripts that never rest take 0.15 ms of it. An instruction costs 5 to 15 ns, and the slowest that is known 60 ns,
/// so the worst that scripts can do in a typical step is 0.75 ms; one in a hundred takes up to 3 ms while memory is counted. docs/SCRIPTING.md has the table.
/// </remarks>
public sealed partial class FlightComputer
{
    internal const long ShortestWait = 5, Instructions = 4000, StepInstructions = 12_000, InstructionsToLook = 100, TurnsPerStep = 10, StopsPerStep = 40; internal const double LongestWait = 1e10;
    internal const int LinesInAMinute = 10, MostWaiting = 6; private const int MostPrograms = 8, MostFiles = 256; private const long Minute = 3000;
    /// <summary>Ticks. For how long a hand still takes the craft from a script that has let go; for how long at least a stopped warp stays stopped; how often the screen is told who flies; how long legs and panels take before a script may move them again.</summary>
    private const long LetGoCounts = 3000, WarpRests = 3000, TellAgain = 500, MoveAgain = 50;
    internal static readonly ScriptLimits Limits = new() { Memory = 2 << 20, TextLength = 64 << 10, Coroutines = 64, SourceLength = 256 << 10 };

    private readonly List<RunningScript> _scripts = []; private readonly List<ScriptEvent> _events = []; private Grip? _grip; private string _active; private bool _isLookedFor; private PilotsWord _word = new(); private RunningScript? _left;

    internal FlightSession Session { get; }
    internal IScriptCareer? Career { get; set; }
    /// <summary>All there are, also those that are over and those of other craft.</summary>
    public IReadOnlyList<RunningScript> Scripts => _scripts;
    /// <summary>The ones that concern the craft being flown: its own programs, and those of mods.</summary>
    public IEnumerable<RunningScript> Here => _scripts.Where(s => s.Craft is null || s.Craft == Session.Active.VesselName);
    /// <summary>Who flies the craft, if it is a script.</summary>
    public RunningScript? Pilot { get; private set; }
    /// <summary>Where a script holds the stick: pitch, roll and yaw.</summary>
    internal Vec3d Stick { get; set; }

    /// <summary>Raised between two ticks.</summary>
    public event Action<ScriptNews>? Told;
    /// <summary>Somebody speaks, outside of a career: who, and what.</summary>
    public event Action<string, string>? Spoke;

    internal FlightComputer(FlightSession session) { Session = session; _active = session.Active.VesselName; }

    private long Now => Session.Clock.TickCount;
    /// <summary>Instructions for each script in this step, and whether somebody has looked at the instruments in it.</summary>
    private long _share; private bool _hasLooked;
    private bool MayRun(RunningScript s) => CanRun(s) && s.Used < _share;
    private bool CanRun(RunningScript s) => s.Machine is not null && s.State == ScriptState.Running && (s.Craft is null || s.Craft == Session.Active.VesselName && Session.Answers);

    // ---- by hand

    /// <summary>Starts a program on the computer of the craft being flown. One that is running already begins again from the top.
    /// If its text is no program, it is listed as failed, and says why.</summary>
    public RunningScript Start(ScriptProgram program) => Give(Start(program, Session.Active.VesselName));
    /// <summary>The player wants this one to go on, whatever they have said before.</summary>
    private RunningScript Give(RunningScript script) { script.Given = Act(); return script; }
    private long Act() { _word = _word with { Acts = _word.Acts + 1 }; return _word.Acts; }
    private RunningScript Start(ScriptProgram program, string? craft, bool fromNothing = false)
    {
        byte[]? stored = null; foreach (var same in _scripts.Where(s => s.Program.Id == program.Id && s.Program.Pack == program.Pack && s.Craft == craft).ToArray()) { Stop(same); _scripts.Remove(same); if (!fromNothing) stored = same.Stored; }
        // The texts are read once. What the player does to the file afterwards is for the next start.
        var texts = new Dictionary<string, string?>(StringComparer.Ordinal);
        var script = new RunningScript(this, program.IsOwn ? program with { Read = texts.GetValueOrDefault } : program, craft) { Texts = texts }; _scripts.Add(script);
        if (craft is not null && _scripts.Count(s => s.Craft == craft && s.Machine is not null) >= MostPrograms) { Fail(script, $"{MostPrograms} programs are running already"); return script; }
        try { if (program.IsOwn) { ReadAll(program, texts); Remember(script); } script.Begin(With(stored, script) ?? new(GameInterface.Host, Limits, SeedOf(program), FindModule(script)), Now); } catch (ScriptException ex) { Fail(script, ex.Problem); } catch (InvalidDataException ex) { Fail(script, $"{program.File}: {ex.Message}"); }
        return script;
    }
    /// <summary>A machine that has the storage of an earlier one. Null if there is none, or if it cannot be read.</summary>
    private static ScriptMachine? With(byte[]? stored, RunningScript script)
    {
        if (stored is null) return null; var machine = OnlyStorage(stored, FindModule(script)); if (machine is null) script.Print("What it had kept in its storage cannot be read any more."); return machine;
    }
    internal static ScriptMachine? OnlyStorage(byte[] save, Func<string, string?>? findModule = null)
    {
        // No program has this text, so that nothing else is taken over.
        try { return ScriptMachine.Restore(save, _ => "?", GameInterface.Host, Limits, findModule).Machine; } catch (ScriptSaveException) { return null; }
    }
    /// <summary>One of a mod that watches every flight, from the top. Its <c>storage</c> is as it was, unless the player wants it to forget that too.</summary>
    public void StartAgain(RunningScript script, bool fromNothing = false) { if (script.Craft is null && ScriptLibrary.Find(Session.Content, script.Program.Pack!, script.Program.Id) is { } program) Give(Start(program, null, fromNothing)); }
    public void Stop(RunningScript script)
    {
        if (script.Machine is null) return; if (Pilot == script) Release(); script.End(ScriptState.Stopped);
    }
    /// <summary>Takes one that is over off the list.</summary>
    public void Dismiss(RunningScript script) { if (script.Machine is null && script.State != ScriptState.Away) _scripts.Remove(script); }
    /// <summary>The pilot gives the controls back, and it goes on where it was, with the throttle and the nose as it had them.</summary>
    public void GoOn(RunningScript script)
    {
        if (script.Machine is null) return; if (script.IsStranger) { script.IsStranger = false; Remember(script); } Give(script); script.State = ScriptState.Running; script.IsOffControls = false; var had = script.Had; script.Had = null;
        if (had is null || Pilot is not null || !Session.Answers) return; var c = Session.Controls;
        c.Throttle = had.Throttle; c.Sas = had.Sas; c.Frame = had.Frame; c.CoursePitch = had.CoursePitch; c.CourseHeading = had.CourseHeading; Stick = new(had.Pitch, had.Roll, had.Yaw); Pilot = script; Look();
    }
    /// <summary>Nobody has been at the controls for a while, or they are those of another craft now. Programs of crafts wait for somebody's word.</summary>
    /// <param name="but">One whose programs run on.</param>
    internal void Rest(string? but = null)
    {
        if (Pilot is { } pilot) { pilot.Had = _grip; Pilot = null; Stick = Vec3d.Zero; _grip = null; } _left = null;
        foreach (var s in _scripts) if (s is { Craft: not null, State: ScriptState.Running } && s.Craft != but) s.State = ScriptState.Aside;
    }
    /// <summary>A craft has another name from now on.</summary>
    internal void Rename(string was, string now) { foreach (var s in _scripts) if (s.Craft == was) s.Craft = now; if (_active == was) _active = now; }

    private long SeedOf(ScriptProgram program)
    {
        ulong hash = 14695981039346656037; foreach (char c in $"{program.Pack}/{program.Id}/{Session.World.Id}/{Session.Active.VesselName}/{Now}/{Career?.Seed}") hash = (hash ^ c) * 1099511628211; return (long)hash;
    }
    /// <summary>It may run here, and so it may when it comes back with a save, whatever has become of its files.</summary>
    private void Remember(RunningScript script) => Session.Content.Programs.Remember(script.Texts.Values.OfType<string>());
    private static string FileOf(string module) => module.Replace('.', '/') + ScriptLibrary.Extension;
    private static Func<string, string?> FindModule(RunningScript script) => name =>
    {
        string? text = script.Program.Read(FileOf(name)); if (text is null && script.Program.IsOwn) script.Print($"{FileOf(name)} was not read when this program started. The name of a file has to be written out"); return text;
    };
    /// <summary>Everything that a program of the player's own names is read when it starts, also what it will only ask for later: a save has to have it,
    /// and the folder of somebody else, or what lies in this one tomorrow, is not to answer.</summary>
    private static void ReadAll(ScriptProgram program, Dictionary<string, string?> texts)
    {
        string? main = texts[program.File] = program.Read(program.File); var found = new Queue<string>([main ?? ""]); int length = main?.Length ?? 0;
        while (found.TryDequeue(out string? text))
            foreach (Match name in Regex.Matches(text, @"\brequire\b[\s(,]*([""'])([\w./-]+)\1", RegexOptions.CultureInvariant))
            {
                // More than fits into a script is of no use to it.
                string file = FileOf(name.Groups[2].Value); if (texts.ContainsKey(file) || texts.Count >= MostFiles || length > Limits.SourceLength) continue;
                try { texts[file] = program.Read(file); } catch (InvalidDataException) { texts[file] = null; } if (texts[file] is { } more) { length += more.Length; found.Enqueue(more); }
            }
    }

    // ---- the controls

    // An angle that is not being held is not in the save of a flight either.
    private Grip Hold() { var c = Session.Controls; bool course = c.Sas == SasMode.Course; return new(c.Throttle, c.Sas, c.Frame, course ? c.CoursePitch : 0, course ? c.CourseHeading : 0, Stick.X, Stick.Y, Stick.Z); }
    private void Look() => _grip = Pilot is null && _left is null ? null : Hold();
    /// <summary>Whether somebody has touched the controls since the last tick.</summary>
    private bool IsHandOn()
    {
        var c = Session.Controls; if (c.HasRotationInput || c.Translate != Vec3d.Zero) return true; if (_grip is not { } was) return false;
        return c.Throttle != was.Throttle || c.Sas != was.Sas || c.Frame != was.Frame && c.Sas is SasMode.Prograde or SasMode.Retrograde;
    }
    /// <summary>From here on the pilot flies. That goes for all scripts: whoever wants the controls has to be told to go on first.</summary>
    private void HandOver()
    {
        long act = Act(); _word = _word with { Hand = act };
        // One that had let go already runs on. It does not get them again, and that is all.
        if (Pilot is not { } script) { _left!.IsOffControls = true; _left = null; return; }
        script.Had = _grip; script.IsOffControls = true; if (script.Craft is not null) script.State = ScriptState.Aside; Release(); Told?.Invoke(new(ScriptNewsKind.HandedOver, script));
    }
    /// <summary>Lets go of everything. The throttle and the nose stay as they are.</summary>
    private void Release() { Pilot = null; Stick = Vec3d.Zero; _grip = null; if (Session.Controls.Sas == SasMode.Course) Session.Controls.Sas = SasMode.Hold; }
    /// <summary>What it has set stays set. A hand on the controls soon after is still meant for this script.</summary>
    internal void LetGo(RunningScript script) { if (Pilot != script) return; Release(); _left = script; _word = _word with { LeftAt = Now }; }

    /// <summary>Gives a script the controls if they are free. Otherwise says why not, and writes it down for whoever wonders why nothing happens.</summary>
    internal string? TakeControls(RunningScript script)
    {
        if (script.Given < _word.Hand) script.IsOffControls = true;
        string? why = !Session.Answers ? "the craft does not answer" : script.IsOffControls ? "the pilot has the controls" : Pilot is { } other && other != script ? $"{other.Program.Name} has the controls" : null;
        if (why is not null) { string line = $"No controls: {why}"; if (script.Lines.LastOrDefault() != line) script.Print(line); return why; }
        if (Pilot is not null) return null; Pilot = script; _left = null;
        if (script.ToldAt is not { } told || Now - told >= TellAgain) { script.ToldAt = Now; Told?.Invoke(new(ScriptNewsKind.TookControls, script)); } return null;
    }

    private long _legs, _panels;
    /// <summary>Asks before legs or panels are moved for a script. Each time is a sound and a line in the log of the flight.</summary>
    /// <returns>Why not, or null.</returns>
    internal string? Moves(bool panels)
    {
        ref long at = ref panels ? ref _panels : ref _legs; if (at > 0 && Now - at < MoveAgain) return "they have only just moved"; at = Now; return null;
    }

    /// <summary>Lets time run faster for a script, unless the player has something against it.</summary>
    internal string? Warp(RunningScript script, double clock)
    {
        if (script.Given < _word.Warp && Now < _word.WarpRests) return "somebody has stopped the warp";
        if (Session.WarpTarget is { } wanted && wanted != _word.WarpTo && Session.TickOf(clock) > wanted) return "the pilot is warping already";
        string? why = Session.Asked(() => Session.WarpTo(clock)); if (why is null) _word = _word with { WarpTo = Session.WarpTarget }; return why;
    }
    /// <summary>A warp was stopped on its way. If a script wanted it, no script warps on for a minute.</summary>
    /// <param name="to">The tick it was heading for.</param>
    /// <param name="byPilot">The player did not want it: then nobody does until the moment it was meant for.</param>
    internal void StopWarp(long to, bool byPilot)
    {
        if (to != _word.WarpTo) return; long act = Act(); _word = _word with { Warp = act, WarpTo = null, WarpRests = Math.Max(byPilot ? to : 0, Now + WarpRests) };
    }

    // ---- what happens

    internal void Hear(FlightEvent e, bool isOther) { if (!isOther && GameInterface.EventNames.TryGetValue(e.Kind, out string? name)) Hear(name, e.Subject, e.Message, e.Magnitude); }
    internal void Hear(string name, string subject, string text, double amount) { if (_scripts.Exists(s => Listens(s) && s.Hears(name))) _events.Add(new(name, Session.MissionSeconds, subject, text, amount, Session.Vessel.Parent.Name)); }
    private bool Listens(RunningScript s) => s.Machine is not null && (s.Craft is null || s.Craft == Session.Active.VesselName);

    /// <summary>What scripts have to say waits until the people of the game are silent, and then one line comes after the other.</summary>
    private readonly List<WaitingLine> _waiting = [];
    /// <summary>Steps of the game until the line that is being said is over. People speak in their own time, however fast that of the flight runs.</summary>
    private long _talk;
    private static long StepsFor(string text) => (long)Math.Ceiling(Campaign.ReadingSeconds(text) / FlightSession.TickSeconds);
    private void SayNext()
    {
        if (_waiting.Count == 0 || _talk > 0 || Career?.SpeaksFor > 0) return; var (who, text) = _waiting[0]; _waiting.RemoveAt(0); _talk = StepsFor(text);
        if (Career is { } career) career.Say(who, text); else Spoke?.Invoke(who, text);
    }
    /// <returns>Seconds of the flight until this has been said at 1x if nobody comes between, or null if it will not be said.</returns>
    internal double? Say(RunningScript script, string who, string text)
    {
        if (who.Length == 0 || text.Length == 0) return 0; const long line = Minute / LinesInAMinute;
        if ((script.Said + line > Minute ? $"more than {LinesInAMinute} lines in a minute" : _waiting.Count >= MostWaiting ? $"{MostWaiting} lines are waiting already" : null) is { } why)
        { why = $"Not said: {why}"; if (script.Lines.LastOrDefault() != why) script.Print(why); return null; }
        script.Said += line; _waiting.Add(new(who, text)); return (Career?.SpeaksFor ?? 0) + (_talk + _waiting.Sum(w => StepsFor(w.Text))) * FlightSession.TickSeconds;
    }

    // ---- turns

    internal long WakeAfter(double seconds) => Now + Math.Max(ShortestWait, (long)Math.Ceiling(seconds / FlightSession.TickSeconds - 1e-6));
    /// <summary>Ticks between two turns of one script at a warp.</summary>
    private static long Gap(long warp) => Math.Max(1, warp / TurnsPerStep);
    internal bool IsIdle => _scripts.Count == 0;
    /// <summary>The next tick at which somebody wants a turn.</summary>
    internal long Next(long warp)
    {
        if (_events.Count > 0) return Now + 1; long next = long.MaxValue, gap = Gap(warp);
        foreach (var s in _scripts) if (MayRun(s)) foreach (var job in s.Jobs) next = Math.Min(next, job.Due(gap)); return Math.Max(next, Now + 1);
    }

    private bool IsDue(long now, long gap)
    {
        if (_events.Count > 0) return true; foreach (var s in _scripts) if (MayRun(s)) foreach (var job in s.Jobs) if (job.Due(gap) <= now) return true; return false;
    }

    /// <summary>Before each step of the game: whether a hand is on the controls, and whether this is still the same craft.</summary>
    internal void Begin()
    {
        if (!_isLookedFor) { _isLookedFor = true; foreach (var p in ScriptLibrary.Always(Session.Content)) if (!_scripts.Exists(s => s.Program.Pack == p.Pack && s.Program.Id == p.Id)) Start(p, null); }
        if (_talk > 0) _talk--; foreach (var s in _scripts) if (s.Said > 0) s.Said--; if (_scripts.Count == 0) return; string active = Session.Active.VesselName;
        if (_active != active) { Rest(active); _active = active; }
        if (Session.Active.Condition == HullCondition.Destroyed) foreach (var s in _scripts) if (s.Craft == active && s.Machine is not null) { Stop(s); s.Problem = "The craft was lost"; }
        if (_left is not null && (_left.Machine is null || Now - _word.LeftAt > LetGoCounts)) _left = null;
        if ((Pilot ?? _left) is not null && IsHandOn()) HandOver();
        _hasLooked = false; int running = 0; foreach (var s in _scripts) { s.Used = 0; if (CanRun(s)) running++; } _share = StepInstructions / Math.Max(1, running);
    }
    /// <summary>After each step of the game.</summary>
    internal void End() { Look(); SayNext(); }

    /// <summary>Lets everybody have a turn whose time has come. The world stands still meanwhile, at the end of a tick.</summary>
    internal void Turn(long warp)
    {
        long now = Now, gap = Gap(warp); if (!IsDue(now, gap)) return;
        if (_events.Count > 0) { var heard = _events.ToArray(); _events.Clear(); foreach (var s in _scripts) if (Listens(s)) foreach (var e in heard) if (s.Hears(e.Name)) s.Hear(e); }
        var due = _scripts.Where(s => MayRun(s) && s.Jobs.Exists(j => j.Due(gap) <= now)).ToArray(); if (due.Length == 0) return;
        var moment = Session.LookAtInstruments(anew: !_hasLooked); _hasLooked = true; long left = Instructions;
        for (int i = 0; i < due.Length; i++) { long used = Run(due[i], moment, Math.Min(left / (due.Length - i), _share - due[i].Used), now, gap); due[i].Used += used + InstructionsToLook; left -= used; }
    }

    private long Run(RunningScript script, GameInterface.Moment moment, long share, long now, long gap)
    {
        GameInterface.Show(moment, script.Machine!); long used = 0; var jobs = script.Jobs.Where(j => j.Due(gap) <= now).ToArray();
        for (int i = 0; i < jobs.Length && CanRun(script); i++)
        {
            var task = jobs[i].Task; if (task.Status == ScriptStatus.Waiting) { if (task.WaitingFor == "wait_for") task.Answer(ScriptValue.Nil); else task.Answer(); }
            jobs[i].Last = now; try { task.Run((share - used) / (jobs.Length - i), goesOn: true); }
            catch (Exception ex) when (ex is not OutOfMemoryException) { Console.Error.WriteLine($"Script {script.Program.Id}: {ex}"); Fail(script, "something went wrong in the game while it did what the script asked for"); return used; }
            used += task.Used; if (task.Status == ScriptStatus.Failed) { Fail(script, task.Problem!); return used; }
            if (task.Status == ScriptStatus.Finished && script.Machine!.Tasks.Count > 1) { script.Machine.Remove(task); script.Jobs.Remove(jobs[i]); }
        }
        if (script.Machine is not null && script.IsDone) { if (Pilot == script) Release(); script.End(ScriptState.Finished); if (script.Craft is not null) Told?.Invoke(new(ScriptNewsKind.Finished, script)); }
        return used;
    }

    private void Fail(RunningScript script, ScriptProblem problem)
    { Fail(script, problem.File is null ? problem.Message : problem.Line > 0 ? $"{problem.File}, line {problem.Line}: {problem.Message}" : $"{problem.File}: {problem.Message}"); script.Details = SomeLines(problem.ToString()); }
    /// <summary>A script chooses the words of its own errors, and they are shown at the top of the screen.</summary>
    private static string? OneLine(string? text) => text is null ? null : FoundMods.Printable(text, RunningScript.LineLength);
    private static string? SomeLines(string? text) => text is null ? null : string.Join('\n', text.Split('\n').Take(RunningScript.MostLines).Select(l => FoundMods.Printable(l.TrimEnd(), RunningScript.LineLength)));
    /// <summary>The flight goes on without it.</summary>
    private void Fail(RunningScript script, string problem)
    {
        if (Pilot == script) Release(); script.End(ScriptState.Failed); script.Problem = OneLine(problem); script.Details = SomeLines(problem); Told?.Invoke(new(ScriptNewsKind.Failed, script));
    }
}
