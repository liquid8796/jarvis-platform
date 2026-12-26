using System.Collections.Concurrent;
using System.Drawing;

namespace Jarvis.Agent.Windows.ComputerUse;

/// <summary>
/// Zoom crops the model may act in: coordinates given with a zoom_id are pixels of that zoom image, mapped back through
/// the crop to the observation's screenshot (and so keep sub-pixel precision a downscaled screenshot lacks).
/// </summary>
internal sealed class ZoomLedger(int capacity = 32)
{
    internal sealed record Crop(string Id, string Scope, string ObservationId, Rectangle Region, Size Image);

    private readonly object _sync = new();
    private readonly Dictionary<string, Crop> _crops = new(StringComparer.Ordinal);
    private readonly Queue<string> _order = new();

    public Crop Add(string scope, string observationId, Rectangle region, Size image)
    {
        var crop = new Crop("zoom_" + Guid.NewGuid().ToString("N")[..20], scope, observationId, region, image);
        lock (_sync)
        {
            _crops[crop.Id] = crop;
            _order.Enqueue(crop.Id);
            while (_crops.Count > capacity && _order.TryDequeue(out var old)) _crops.Remove(old);
        }
        return crop;
    }

    public Crop? Get(string id, string scope)
    {
        lock (_sync) return _crops.TryGetValue(id, out var crop) && crop.Scope == scope ? crop : null;
    }
}

/// <summary>
/// Remembers the last input call per session and target and how many times in a row it ran with no visible effect, so an
/// agent stuck clicking the same dead spot is stopped before the third identical attempt (opensky/deskdive loop guards).
/// </summary>
internal sealed class RepeatLedger
{
    internal sealed record Attempt(string Key, Point[] Points);

    private sealed record Entry(Attempt Attempt, int NoEffect, long Ticks);

    private const int Tolerance = 8;
    private static readonly long Lifetime = (long)TimeSpan.FromMinutes(10).TotalMilliseconds;
    private readonly ConcurrentDictionary<(string Scope, nint Target), Entry> _entries = new();

    internal static bool Same(Attempt a, Attempt b) =>
        a.Key == b.Key && a.Points.Length == b.Points.Length &&
        a.Points.Zip(b.Points).All(pair => Math.Abs(pair.First.X - pair.Second.X) <= Tolerance && Math.Abs(pair.First.Y - pair.Second.Y) <= Tolerance);

    /// <summary>How many times in a row this same attempt just ran without any visible effect.</summary>
    public int NoEffectRepeats(string scope, nint target, Attempt attempt) =>
        _entries.TryGetValue((scope, target), out var entry) && Environment.TickCount64 - entry.Ticks < Lifetime && Same(entry.Attempt, attempt)
            ? entry.NoEffect : 0;

    /// <param name="changed">false when the attempt completed and nothing visibly changed; true or null resets the count.</param>
    public void Record(string scope, nint target, Attempt attempt, bool? changed)
    {
        var previous = NoEffectRepeats(scope, target, attempt);
        _entries[(scope, target)] = new Entry(attempt, changed == false ? previous + 1 : 0, Environment.TickCount64);
        if (_entries.Count > 256)
            foreach (var stale in _entries.Where(pair => Environment.TickCount64 - pair.Value.Ticks >= Lifetime).Select(pair => pair.Key).ToArray())
                _entries.TryRemove(stale, out _);
    }
}
