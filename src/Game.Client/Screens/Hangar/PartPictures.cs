using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Game.Client.Ui;
using Game.Craft;

namespace Game.Client.Screens.Hangar;

/// <summary>Pictures of every part. Painting happens on a few background threads; until one is ready its card is drawn
/// without it.</summary>
internal sealed class PartPictures : IDisposable
{
    internal const int Size = 192;
    private static readonly ConcurrentDictionary<PartDefinition, byte[]> Painted = new();
    private readonly UiHost _ui; private readonly Dictionary<PartDefinition, nint> _images = []; private readonly CancellationTokenSource _stop = new(); private readonly Task _work;

    /// <param name="wait">Finish before returning, for captures that must not depend on timing.</param>
    internal PartPictures(UiHost ui, IReadOnlyList<PartDefinition> parts, bool wait)
    {
        _ui = ui; var token = _stop.Token; int workers = Math.Clamp(Environment.ProcessorCount / 2, 1, wait ? 16 : 4);
        _work = Task.Run(() =>
        {
            try { Parallel.ForEach(parts.Where(p => !Painted.ContainsKey(p)), new() { MaxDegreeOfParallelism = workers, CancellationToken = token }, p => Painted[p] = PartPainter.Paint(p, Size)); }
            catch (OperationCanceledException) { }
        }, token);
        if (wait) _work.Wait();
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

    public void Dispose() { _stop.Cancel(); foreach (nint image in _images.Values) _ui.DeleteImage(image); _images.Clear(); }
}
