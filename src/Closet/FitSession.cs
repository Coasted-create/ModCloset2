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

    /// <summary> Installed body mods (name, full folder path) a piece could be ported from. Framework thread. </summary>
    public Func<IReadOnlyList<(string Name, string Folder)>>? FitBodyMods { get; set; }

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
        PickUpFitChange();
        var change = FitChangeOf(part, stamp);
        if (_fits.TryGetValue(part, out var known) && known.Stamp == stamp)
            return new FitView(FitState.Done, known.Report) { Change = change };
        if (_fitRunning is { } run && run.Key == part && run.Stamp == stamp)
            return new FitView(FitState.Checking, null);

        // a new ask: the one running for another piece (or other options) is no longer wanted
        _fitRunning?.Stop.Cancel();
        var stop = new CancellationTokenSource();
        var ask  = FitAskOf(part, folder, options);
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

    private FitAsk FitAskOf(PartKey part, string folder, IReadOnlyDictionary<string, List<string>> options)
    {
        IReadOnlyList<(string, string)> bodies = Array.Empty<(string, string)>();
        try
        {
            bodies = FitBodyMods?.Invoke() ?? bodies;
        }
        catch (Exception ex)
        {
            _log?.Invoke($"listing body mods failed: {ex.Message}");
        }

        return new FitAsk
        {
            ModFolder = folder,
            Socket    = part.Socket,
            Race      = PlayerRace(),
            Options   = options.ToDictionary(kv => kv.Key, kv => kv.Value.ToList()),
            Body      = FitBody,
            BodyMods  = bodies,
        };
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

    // ======== changes: fix automatically, port from another body, save as a new mod (plan phases 2 and 3) ========

    private sealed class FitChangeJob
    {
        public PartKey Key;
        public string Stamp = string.Empty;
        public FitChangeKind Kind;
        public string From = string.Empty;
        public Task<FitChange>? Task;
        public CancellationTokenSource Stop = new();
        public FitChange? Result;
        public bool Saving;
    }

    /// <summary> The change of one piece the user asked for (one at a time: asking for another drops it). </summary>
    private FitChangeJob? _fitChange;

    private FitChangeView? FitChangeOf(PartKey part, string stamp)
    {
        if (_fitChange is not { } job || job.Key != part)
            return null;
        if (job.Stamp != stamp)
        {
            // the piece's options, the mod or the body changed: the change was for something else
            DropFitChange(part);
            return null;
        }

        return new FitChangeView(job.Kind, job.From, job.Result is null, job.Result, job.Saving);
    }

    /// <summary> Works out the automatic fix of a piece (nothing is written until it is saved). </summary>
    public void FixFit(PartKey part)
        => StartFitChange(part, FitChangeKind.Fix, null);

    /// <summary> Works out the piece ported from one of the bodies its check offers (<see cref="FitReport.Sources"/>). </summary>
    public void PortFit(PartKey part, int source)
    {
        if (_fits.TryGetValue(part, out var known) && source >= 0 && source < known.Report.Sources.Count)
            StartFitChange(part, FitChangeKind.Port, known.Report.Sources[source]);
    }

    private void StartFitChange(PartKey part, FitChangeKind kind, FitBodySource? from)
    {
        if (FitChecker is not { } checker || FitBody is null)
            return;
        if (_library.PartsOf(part.Mod).FirstOrDefault(p => p.Key == part) is not { } lib || lib.Mod.Facts?.Folder is not { Length: > 0 } folder)
            return;
        if (_fitChange is { Saving: true })
        {
            SetStatus(Loc.T("A mod of its own is still being made. Wait until it is done."), false);
            return;
        }

        DropFitChange(_fitChange?.Key ?? part);
        var options = _wardrobe.CurrentOptions(part.Mod);
        var job = new FitChangeJob
        {
            Key   = part,
            Stamp = FitStamp(checker, lib.Mod.Facts?.Stamp ?? string.Empty, options),
            Kind  = kind,
            From  = from?.Label ?? string.Empty,
        };
        var ask = FitAskOf(part, folder, options);
        job.Task   = Task.Run(() => checker.Change(ask, kind, from, job.Stop.Token), job.Stop.Token);
        _fitChange = job;

        // the copy is planned meanwhile, so "Save as a new mod" can go at once
        if (OwnModsOn)
            OwnModOfCore(part, Hands.Both);
        _version++;
    }

    /// <summary> Forgets the change of a piece (nothing was written). </summary>
    public void DropFitChange(PartKey part)
    {
        if (_fitChange is not { } job || job.Key != part || job.Saving)
            return;
        job.Stop.Cancel();
        _fitChange = null;
        _version++;
    }

    private void PickUpFitChange()
    {
        if (_fitChange is not { Result: null, Task: { IsCompleted: true } task } job)
            return;
        job.Result = task.IsCompletedSuccessfully ? task.Result : FitChange.Refused("The change failed.");
        if (job.Result.Detail.Length > 0)
            _log?.Invoke($"fit change of {job.Key}: {job.Result.Problem} {job.Result.Detail}");
        _version++;
    }

    /// <summary>
    /// Saves the changed piece as a new mod: a copy of the piece (as "Make it its own mod" makes it) with the changed
    /// model. The mod it comes from stays as it is, and the copy is a piece of its own beside it (it does not stand in
    /// for the original anywhere): wearing it in a look is what puts it in that look.
    /// </summary>
    public void SaveFitChange(PartKey part)
    {
        if (_fitChange is not { Result: { Done: true } result } job || job.Key != part || job.Saving)
            return;
        var what = result.Kind == FitChangeKind.Port
            ? Loc.F("ported from {0}", job.From)
            : Loc.T("fit fixed");
        var changed = result.Kind == FitChangeKind.Port
            ? Loc.F("Mod Closet ported this piece from {0} to the body it was saved on, and pushed it out where the body showed through.", job.From)
            : Loc.T("Mod Closet pushed this piece out where the body showed through and pulled its seams onto the body.");
        if (StartOwnWrite(part, what, new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase) { [result.Local] = result.Bytes }, changed))
            job.Saving = true;
        _version++;
    }

    /// <summary> The new mod of a fit change was written (or not): the change is done with when it was. </summary>
    private void FitSaved(bool ok)
    {
        if (_fitChange is not { Saving: true } job)
            return;
        job.Saving = false;
        if (ok)
        {
            job.Stop.Cancel();
            _fitChange = null;
        }

        _version++;
    }

    private void StopFit()
    {
        _fitChange?.Stop.Cancel();
        _fitChange = null;
        _fitRunning?.Stop.Cancel();
        _fitRunning = null;
    }
}
