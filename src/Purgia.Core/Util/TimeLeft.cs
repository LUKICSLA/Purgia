namespace Purgia.Core.Util;

/// <summary>Estimates how long an operation still takes from the share of the work done.
/// The recent speed counts, so the estimate follows a drive that slows down</summary>
public sealed class TimeLeft
{
    private static readonly TimeSpan MinElapsed = TimeSpan.FromSeconds(5), MinWindow = TimeSpan.FromSeconds(20);
    private const double MinShare = 0.0005;

    private readonly Queue<(TimeSpan Time, double Share)> _samples = new();
    private (TimeSpan Time, double Share) _first, _last, _sampled;

    /// <summary>Call regularly</summary>
    /// <param name="share">Work done, 0 to 1; null = unknown</param>
    /// <param name="now">Any clock that only goes forward</param>
    /// <returns>Null = nothing useful can be said (yet)</returns>
    public TimeSpan? Update(double? share, TimeSpan now)
    {
        if (share is not { } s || !double.IsFinite(s)) { _samples.Clear(); return null; }
        if (_samples.Count == 0 || s < _last.Share)
        {
            // the start, or the next phase counts from zero again
            _samples.Clear();
            _first = _last = _sampled = (now, s);
            _samples.Enqueue(_first);
            return null;
        }
        // the window grows with the running time: quick to react at first, steady in operations that take hours
        var elapsed = now - _first.Time;
        var window = elapsed / 4 > MinWindow ? elapsed / 4 : MinWindow;
        if (s > _last.Share)
        {
            _last = (now, s);
            if (now - _sampled.Time >= window / 100) _samples.Enqueue(_sampled = _last);
            // one sample from before the window stays, large files can take longer than the window
            while (_samples.Count > 2 && _samples.ElementAt(1).Time <= now - window) _samples.Dequeue();
        }
        var from = _samples.Peek();
        if (s >= 1 || elapsed < MinElapsed || s - _first.Share < MinShare || _last.Share <= from.Share || _last.Time <= from.Time) return null;

        var atLastStep = (_last.Time - from.Time) * ((1 - s) / (_last.Share - from.Share));
        var left = atLastStep - (now - _last.Time);
        // no step for far too long: the drive hangs or the rest is not like the beginning
        return left < atLastStep / 2 && now - _last.Time > MinElapsed ? null : left;
    }

    /// <summary>"about 12 min left"; rounded, because it is an estimate</summary>
    public static string Format(TimeSpan left)
    {
        if (left < TimeSpan.Zero) left = TimeSpan.Zero;
        if (left.TotalSeconds <= 55) return $"about {Math.Max(1, (int)Math.Ceiling(left.TotalSeconds / 5)) * 5} s left";
        if (left.TotalDays > 99) return "more than 99 days left";
        long min = (long)Math.Ceiling(left.TotalMinutes);
        if (min < 60) return $"about {min} min left";
        long h = min / 60;
        return h < 24 ? $"about {h} h{(min % 60 > 0 ? $" {min % 60} min" : "")} left"
            : $"about {h / 24} d{(h % 24 > 0 ? $" {h % 24} h" : "")} left";
    }
}
