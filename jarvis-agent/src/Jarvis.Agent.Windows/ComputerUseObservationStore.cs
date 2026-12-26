using System.Drawing;
using Jarvis.Protocol;

namespace Jarvis.Agent.Windows;

public sealed record ComputerUseObservation<TElement>(
    string ObservationId,
    string? ScreenshotId,
    long Generation,
    string Scope,
    nint Window,
    Rectangle Bounds,
    IReadOnlyList<TElement> Elements,
    DateTimeOffset ObservedAt)
{
    /// <summary>Screen rectangle the screenshot and coordinates map to; defaults to <see cref="Bounds"/>.</summary>
    public Rectangle Frame { get; init; } = Bounds;

    /// <summary>Screenshot pixels per physical screen pixel. Coordinates are divided by this before input.</summary>
    public double Scale { get; init; } = 1;

    /// <summary>Coarse visual signature of the frame, used to detect content changes before coordinate input.</summary>
    public byte[]? Signature { get; init; }

    /// <summary>How the screenshot was captured ("screen" copy or "print_window"); later checks must capture the same way.</summary>
    public string? Backend { get; init; }

    public System.Drawing.Size ImageSize => new(
        Math.Max(1, (int)Math.Round(Frame.Width * Scale)), Math.Max(1, (int)Math.Round(Frame.Height * Scale)));

    /// <summary>Maps a screenshot pixel to a physical screen pixel.</summary>
    public Point ToScreen(Point image) => new(
        Frame.Left + (int)Math.Round(image.X / Scale), Frame.Top + (int)Math.Round(image.Y / Scale));

    /// <summary>Maps a screen rectangle into screenshot pixels, or null when it has no area.</summary>
    public Rectangle? ToImage(Rectangle screen) => screen.Width <= 0 || screen.Height <= 0 ? null : Rectangle.FromLTRB(
        (int)Math.Round((screen.Left - Frame.Left) * Scale), (int)Math.Round((screen.Top - Frame.Top) * Scale),
        (int)Math.Round((screen.Right - Frame.Left) * Scale), (int)Math.Round((screen.Bottom - Frame.Top) * Scale));
}

/// <summary>
/// Binds desktop inputs to one exact observation generation. A new observation for the same
/// session/window or the first attempted input invalidates every prior element index and coordinate.
/// </summary>
public sealed class ComputerUseObservationStore<TElement>
{
    private readonly object _sync = new();
    private readonly Dictionary<string, ComputerUseObservation<TElement>> _observations = new(StringComparer.Ordinal);
    private readonly Dictionary<(string Scope, nint Window), string> _current = new();
    private readonly Queue<string> _order = new();
    private readonly int _capacity;
    private readonly TimeSpan _ttl;
    private long _generation;

    public ComputerUseObservationStore(int capacity = 512, TimeSpan? ttl = null)
    {
        if (capacity < 1) throw new ArgumentOutOfRangeException(nameof(capacity));
        _capacity = capacity;
        _ttl = ttl ?? TimeSpan.FromMinutes(2);
        if (_ttl <= TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(ttl));
    }

    public int Count { get { lock (_sync) return _observations.Count; } }

    public ComputerUseObservation<TElement> Capture(string scope, nint window, Rectangle bounds,
        IReadOnlyList<TElement> elements, bool hasScreenshot, DateTimeOffset? observedAt = null,
        Rectangle? frame = null, double scale = 1, byte[]? signature = null, string? backend = null)
    {
        if (string.IsNullOrWhiteSpace(scope)) throw new ArgumentException("Observation scope is required.", nameof(scope));
        if (window == nint.Zero) throw new ArgumentException("Window is required.", nameof(window));
        if (scale is <= 0 or > 1) throw new ArgumentOutOfRangeException(nameof(scale));
        ArgumentNullException.ThrowIfNull(elements);
        var now = observedAt ?? DateTimeOffset.UtcNow;
        lock (_sync)
        {
            RemoveExpiredUnsafe(now);
            var key = (scope, window);
            if (_current.Remove(key, out var previous)) _observations.Remove(previous);
            var observation = new ComputerUseObservation<TElement>(
                "obs_" + Guid.NewGuid().ToString("N"),
                hasScreenshot ? "shot_" + Guid.NewGuid().ToString("N") : null,
                checked(++_generation), scope, window, bounds, elements, now)
            {
                Frame = frame ?? bounds,
                Scale = scale,
                Signature = signature,
                Backend = backend
            };
            _observations[observation.ObservationId] = observation;
            _current[key] = observation.ObservationId;
            _order.Enqueue(observation.ObservationId);
            TrimUnsafe();
            return observation;
        }
    }

    public ComputerUseObservation<TElement> RequireCurrent(string scope, nint window, string observationId,
        Rectangle currentBounds, string? screenshotId = null, bool requireScreenshot = false)
    {
        if (string.IsNullOrWhiteSpace(observationId))
            throw Stale("observation_id is required. Call get_window_state and use its current observation_id.");
        lock (_sync)
        {
            RemoveExpiredUnsafe(DateTimeOffset.UtcNow);
            if (!_observations.TryGetValue(observationId, out var observation) ||
                !StringComparer.Ordinal.Equals(observation.Scope, scope) || observation.Window != window ||
                !_current.TryGetValue((scope, window), out var current) ||
                !StringComparer.Ordinal.Equals(current, observationId))
                throw Stale("The observation is stale, belongs to another session/window, or has already been consumed. Call get_window_state again.");
            if (observation.Bounds != currentBounds)
            {
                RemoveUnsafe(observation);
                throw Stale("The window moved or changed size after the observation. Call get_window_state again.");
            }
            if (requireScreenshot)
            {
                if (observation.ScreenshotId is null || string.IsNullOrWhiteSpace(screenshotId) ||
                    !StringComparer.Ordinal.Equals(observation.ScreenshotId, screenshotId))
                    throw Stale("A coordinate action requires the matching screenshot_id from the same observation.");
            }
            else if (screenshotId is not null &&
                     !StringComparer.Ordinal.Equals(observation.ScreenshotId, screenshotId))
                throw Stale("screenshot_id does not belong to the requested observation.");
            return observation;
        }
    }

    public void Consume(ComputerUseObservation<TElement> observation)
    {
        ArgumentNullException.ThrowIfNull(observation);
        lock (_sync) RemoveUnsafe(observation);
    }

    public void Invalidate(string scope, nint window)
    {
        lock (_sync)
        {
            if (_current.Remove((scope, window), out var id)) _observations.Remove(id);
        }
    }

    public void InvalidateScope(string scope)
    {
        lock (_sync)
        {
            foreach (var pair in _current.Where(pair => StringComparer.Ordinal.Equals(pair.Key.Scope, scope)).ToArray())
            {
                _current.Remove(pair.Key);
                _observations.Remove(pair.Value);
            }
        }
    }

    private void RemoveUnsafe(ComputerUseObservation<TElement> observation)
    {
        _observations.Remove(observation.ObservationId);
        if (_current.TryGetValue((observation.Scope, observation.Window), out var current) &&
            StringComparer.Ordinal.Equals(current, observation.ObservationId))
            _current.Remove((observation.Scope, observation.Window));
    }

    private void RemoveExpiredUnsafe(DateTimeOffset now)
    {
        foreach (var observation in _observations.Values.Where(value => now - value.ObservedAt > _ttl).ToArray())
            RemoveUnsafe(observation);
    }

    private void TrimUnsafe()
    {
        while (_observations.Count > _capacity && _order.TryDequeue(out var id))
            if (_observations.TryGetValue(id, out var observation)) RemoveUnsafe(observation);
        while (_order.Count > _capacity * 4 && _order.TryDequeue(out _)) { }
    }

    private static AgentRequestException Stale(string message) => new("STALE_OBSERVATION", message);
}
