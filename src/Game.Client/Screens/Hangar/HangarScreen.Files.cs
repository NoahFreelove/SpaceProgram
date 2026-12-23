using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Game.Client.Screens.Start;
using Game.Client.Ui;
using Game.Core.Flight;
using Game.Core.Vehicles;
using Game.Craft;

namespace Game.Client.Screens.Hangar;

// Keeping designs, and rolling them out of the door.
internal sealed partial class HangarScreen
{
    private const double DraftDelay = 1.5;
    private string? _file; private CraftDesign? _saved, _drafted; private double _sinceChange;

    /// <summary>The design as it stands, counting a lifted part as still attached.</summary>
    internal CraftDesign Design => Bench.Held?.Before ?? Bench.Editor.Design;
    internal bool Changed => _saved is null ? Design.Parts.Count > 0 : !ReferenceEquals(Design, _saved);
    internal CraftWork Work => new(Design, _file, Changed);

    private void Remember(CraftWork work)
    {
        _file = work.File; _saved = work.Changed || work.Design.Parts.Count == 0 ? null : work.Design; _drafted = work.Design;
    }

    /// <summary>Puts another design on the floor. Asks first when that would lose something.</summary>
    private void Replace(CraftWork work, bool asked = false)
    {
        if (Changed && !asked)
        {
            Overlays.Push(new UnsavedOverlay(Design.Name, save: () => Save(() => Replace(work, true)), discard: () => Replace(work, true))); return;
        }
        Overlays.Clear(); _menu = null; Bench.Load(work.Design); Remember(work); _drafted = null;
        Shelf.Query = new(work.Design.Parts.Count == 0 ? PartCategory.Command : null);
    }
    internal void StartNew() => Replace(new(CraftDesign.Empty()));
    internal void Open() => Overlays.Push(new CraftBrowser(Library, _pictures, _services.Parts, Request, Since, entry =>
    {
        // A ready-made craft is a template: changing it makes a craft of the player's own.
        var design = entry.Design!; void Go() => Replace(new(design, entry.File)); var gone = Since(design).Where(d => !d.IsInUse).ToArray();
        if (gone.Length == 0 || design.Parts.All(p => _services.Parts.Find(p.Part) is not null)) Go();
        else Overlays.Push(new ModQuestionOverlay(_services, $"\"{design.Name}\"", gone, "The parts that are missing stay in the drawing, and are there again when the mod is. You can also take them out.", () => { Go(); return null; }));
    }));
    private IReadOnlyList<ModDifference> Since(CraftDesign design) => SavedMods.Since(design.Mods?.Where(m => m is not null), _services.Content, _services.Mods);

    /// <summary>Saves under the craft's own name, asking for one first if it has none.</summary>
    internal void Save(Action? then = null)
    {
        if (Bench.Held is not null) Bench.Cancel();
        if (Design.Parts.Count == 0) { _toasts.Add("There is nothing to save yet", Theme.Warning); return; }
        if (_file is null && Design.Name == CraftDesign.Empty().Name) { Rename(() => Save(then)); return; }
        string file = CraftLibrary.FileFor(Design.Name);
        if (file == _file || !Library.Exists(file)) Write(then);
        else
            Overlays.Push(new ConfirmOverlay("Replace that craft?", $"There is already a craft called \"{Design.Name}\". Saving replaces it.",
                "Replace", () => Write(then)));
    }
    /// <summary>Asks for a name and a description.</summary>
    internal void Rename(Action? then = null) => Overlays.Push(new CraftNameOverlay(Design, then is null ? "Done" : "Save", (name, about) =>
    {
        if (Bench.Held is not null) Bench.Cancel();
        Bench.Editor.Rename(name, about); then?.Invoke();
    }));

    private void Write(Action? then)
    {
        // What was kept of it so far does not know that it is safe now.
        try { _file = Library.Save(Design); _saved = Design; _drafted = null; _toasts.Add($"{Design.Name} saved", Theme.Good); }
        catch (Exception ex) when (SafeFile.IsFileError(ex)) { _toasts.Add($"Could not save, because {SafeFile.Say(ex)}", Theme.Danger, 8); return; }
        then?.Invoke();
    }

    // ---- work in progress ------------------------------------------------------

    private void KeepDraft(double seconds)
    {
        if (ReferenceEquals(Design, _drafted)) { _sinceChange = 0; return; }
        if ((_sinceChange += seconds) > DraftDelay) WriteDraft();
    }
    private void WriteDraft()
    {
        if (ReferenceEquals(Design, _drafted)) return;
        _drafted = Design; _sinceChange = 0;
        try { Library.SaveDraft(Request.Workspace, Work); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _toasts.Add($"Your work cannot be kept, because {SafeFile.Say(ex)}", Theme.Danger, 8);
        }
    }

    public string Called => "you were in the hangar";
    public string Details => $"{Design.Parts.Count} parts on the floor{(Bench.Held is null ? "" : ", one in hand")}{(Overlays.Top is { } top ? $", {top.GetType().Name}" : "")}";
    public Kept Keep(bool proven) { WriteDraft(); return new(Design.Parts.Count > 0, null); }
    /// <summary>The craft on the floor may be what the hangar cannot cope with, and it would be there again the next time.</summary>
    public IEnumerable<WayOn> WaysOn()
    {
        foreach (var way in Request.WaysOn?.Invoke() ?? [new WayOn("Back into the hangar", "With the craft as it was last kept", () => Again(false), "hangar")]) yield return way;
        yield return new("Go on with an empty hangar", "The craft is put aside as a file in the crafts folder", () => Again(true));
    }
    private string? Again(bool empty)
    {
        if (empty) Library.PutDraftAside(Request.Workspace);
        if (Request.WaysOn?.Invoke().FirstOrDefault() is { } way) return way.Go(); GameFlow.Hangar(_services); return null;
    }

    // ---- the way out -------------------------------------------------------------

    /// <summary>Goes straight on when there is nothing to say about the craft.</summary>
    /// <param name="again">From where the last flight of the sandbox began, without asking.</param>
    internal void Launch(bool again = false)
    {
        if (Bench.Held is not null) Bench.Cancel();
        var notes = Preflight.Check(Design, Bench.Editor.Compiled, Bench.Editor.Stats, _services.Parts, Request);
        if (notes.Count == 0) RollOut(again);
        else Overlays.Push(new PreflightOverlay(Design.Name, notes, () => RollOut(again), node => { Overlays.Clear(); Show(node); }));
    }

    /// <summary>Hands the craft to whoever ordered it, or in the sandbox asks where to.</summary>
    internal void RollOut(bool again = false)
    {
        var work = Work; CraftLoadout loadout;
        try { loadout = _services.Parts.Build(work.Design); }
        catch (Exception ex) when (ex is InvalidDataException or ArgumentException) { Overlays.Clear(); _toasts.Add(ex.Message, Theme.Danger, 8); return; }
        if (Request.Launch is { } launch) { launch(work.Design, loadout); return; }
        void Back() => _services.App.Show(new HangarScreen(_services, Request, work, Library));
        // A sandbox flight has no other home, however it ends.
        var start = new StartRequest(loadout, work.Design.Name, Back, "Back to the hangar", (session, note) => GameFlow.Fly(_services, session, note, Back, Back, "Hangar"));
        if (again && _services.Settings.LastStart is not null) { var choice = StartScreen.Remembered(_services, start); if (StartScreen.Begin(_services, start, choice, choice.Way) is null) return; }
        _services.App.Show(new StartScreen(_services, start));
    }

    internal void Leave() { if (Request.Leave is { } leave) leave(); else GameFlow.QuitToMenu(_services); }
}
