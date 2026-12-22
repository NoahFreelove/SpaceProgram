using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Game.Client.Ui;
using Game.Craft;

namespace Game.Client.Screens.Hangar;

/// <summary>Pictures of every part, and of craft for the browser. Painting happens on background threads; until a picture is
/// ready its card is drawn without it.</summary>
internal sealed class PartPictures : IDisposable
{
    internal const int Size = 192, CraftSize = 256;
    private static readonly ConcurrentDictionary<PartDefinition, byte[]> Painted = new();
    private readonly UiHost _ui; private readonly bool _wait; private readonly CancellationTokenSource _stop = new();
    private readonly Dictionary<PartDefinition, nint> _images = [];
    private readonly Dictionary<CraftDesign, (Task<byte[]?> Work, nint Image)> _craft = new(ReferenceEqualityComparer.Instance);

    /// <param name="wait">Finish before returning, for captures that must not depend on timing.</param>
    internal PartPictures(UiHost ui, IReadOnlyList<PartDefinition> parts, bool wait)
    {
        _ui = ui; _wait = wait; var token = _stop.Token; int workers = Math.Clamp(Environment.ProcessorCount / 2, 1, wait ? 16 : 4);
        var options = new ParallelOptions { MaxDegreeOfParallelism = workers, CancellationToken = token };
        var work = Task.Run(() =>
        {
            try
            {
                Parallel.ForEach(parts.Where(p => !Painted.ContainsKey(p)), options, p => Painted[p] = PartPainter.Paint(p, Size));
                Parallel.ForEach(parts, options, PartOutline.Prepare);
            }
            catch (OperationCanceledException) { }
        });
        if (wait) work.Wait();
    }

    /// <summary>Texture for <see cref="Canvas.Image"/>, or 0 while it is still being painted.</summary>
    internal nint this[PartDefinition part]
    {
        get
        {
            if (_images.TryGetValue(part, out nint image)) return image;
            return Painted.TryGetValue(part, out var pixels) ? _images[part] = _ui.CreateImage(Size, Size, pixels) : 0;
        }
    }

    /// <summary>The same for a whole craft; 0 as well when it cannot be put together.</summary>
    internal nint Of(CraftDesign design, IPartSource parts)
    {
        if (!_craft.TryGetValue(design, out var known))
        {
            var work = Task.Run(() => HeldModel.PlacedParts(DesignCompiler.Compile(design, parts)) is { Count: > 0 } placed
                ? PartPainter.Paint(placed, CraftSize) : null);
            if (_wait) work.Wait();
            _craft[design] = known = (work, 0);
        }
        if (known.Image == 0 && known.Work is { IsCompletedSuccessfully: true, Result: { } pixels })
            _craft[design] = known = known with { Image = _ui.CreateImage(CraftSize, CraftSize, pixels) };
        return known.Image;
    }

    public void Dispose()
    {
        _stop.Cancel();
        foreach (nint image in _images.Values) _ui.DeleteImage(image);
        foreach (var (_, image) in _craft.Values) if (image != 0) _ui.DeleteImage(image);
        _images.Clear(); _craft.Clear();
    }
}
