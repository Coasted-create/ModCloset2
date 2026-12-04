using ModCloset2.Core;

namespace ModCloset2.Closet;

// The fit check, the closet's side (plan phase 1): a piece is checked when its panel shows it, on a thread of its own,
// one piece at a time; the answer is kept until the piece's options, the library or the body changes. Nothing is put on
// the character and nothing is written.

public sealed partial class ClosetSession
{
    /// <summary> Checks pieces, or null: then the panel shows no fit. </summary>
    public IFitChecker? FitChecker { get; set; }

    /// <summary>
    /// The body the player wears: a game path of the bare body → the bytes of the file the player's collection uses,
    /// and the mod it comes from. Called on the checker's thread.
    /// </summary>
    public Func<string, (byte[] Bytes, string Mod)?>? FitBody { get; set; }

    /// <summary> Changes whenever the body the player wears may have changed (a redraw, mods added or removed). </summary>
    public Func<int>? FitBodyStamp { get; set; }

    private readonly Dictionary<PartKey, (string Stamp, FitReport Report)> _fits = new();
    private (PartKey Key, string Stamp, Task<FitReport> Task, CancellationTokenSource Stop)? _fitRunning;

    /// <summary> What the panel shows about how a piece fits. Asking starts a check when none is known. Framework thread. </summary>
    public FitView Fit(PartKey part)
    {
        if (FitChecker is not { } checker || FitBody is null || !checker.Takes(part.Socket))
            return FitView.None;
        if (_library.PartsOf(part.Mod).FirstOrDefault(p => p.Key == part) is not { } lib || lib.Mod.Facts?.Folder is not { Length: > 0 } folder)
            return FitView.None;

        var options = _wardrobe.CurrentOptions(part.Mod);
        var stamp   = FitStamp(checker, lib.Mod.Facts?.Stamp ?? string.Empty, options);
        PickUpFit();
        if (_fits.TryGetValue(part, out var known) && known.Stamp == stamp)
            return new FitView(FitState.Done, known.Report);
        if (_fitRunning is { } run && run.Key == part && run.Stamp == stamp)
            return new FitView(FitState.Checking, null);

        // a new ask: the one running for another piece (or other options) is no longer wanted
        _fitRunning?.Stop.Cancel();
        var stop = new CancellationTokenSource();
        var ask = new FitAsk
        {
            ModFolder = folder,
            Socket    = part.Socket,
            Race      = PlayerRace(),
            Options   = options.ToDictionary(kv => kv.Key, kv => kv.Value.ToList()),
            Body      = FitBody,
        };
        var task = Task.Run(() => checker.Check(ask, stop.Token), stop.Token);
        _fitRunning = (part, stamp, task, stop);
        return new FitView(FitState.Checking, null);
    }

    /// <summary> Forgets what is known about a piece, so the panel checks it again. </summary>
    public void CheckFitAgain(PartKey part)
    {
        _fits.Remove(part);
        if (_fitRunning is { } run && run.Key == part)
        {
            run.Stop.Cancel();
            _fitRunning = null;
        }

        _version++;
    }

    private void PickUpFit()
    {
        if (_fitRunning is not { } run || !run.Task.IsCompleted)
            return;
        _fitRunning = null;
        if (run.Task.IsCompletedSuccessfully && !run.Stop.IsCancellationRequested)
        {
            var report = run.Task.Result;
            _fits[run.Key] = (run.Stamp, report);
            if (report.Detail.Length > 0)
                _log?.Invoke($"fit check of {run.Key}: {report.Problem} {report.Detail}");
            if (_fits.Count > 200)
                _fits.Remove(_fits.Keys.First());
            _version++;
        }

        run.Stop.Dispose();
    }

    private string FitStamp(IFitChecker checker, string modStamp, IReadOnlyDictionary<string, List<string>> options)
        => $"{checker.Version}|{modStamp}|{FitBodyStamp?.Invoke() ?? 0}|{PlayerRace()}|"
         + string.Join(";", options.OrderBy(kv => kv.Key, StringComparer.Ordinal).Select(kv => kv.Key + "=" + string.Join(",", kv.Value)));

    private void StopFit()
    {
        _fitRunning?.Stop.Cancel();
        _fitRunning = null;
    }
}
