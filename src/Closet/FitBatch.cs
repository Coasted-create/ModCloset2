using ModCloset2.Core;

namespace ModCloset2.Closet;

// The fit check of many pieces: a whole shelf or everything worn checked in the background with a badge per card, and
// "Make this look work": every piece worn that does not fit ported, fixed and filled, saved as new mods and put on.

public sealed partial class ClosetSession
{
    /// <summary> Pieces waiting for their check (one runs at a time; a piece's panel goes first). </summary>
    private readonly List<PartKey> _fitQueue = new();
    private readonly HashSet<PartKey> _fitQueued = new();
    private int _fitQueueTotal;

    /// <summary> The badge of each piece checked (kept until the body or the strictness changes). </summary>
    private readonly Dictionary<PartKey, FitBadge> _badges = new();
    private string _badgeStamp = string.Empty;

    public FitBadge FitBadgeOf(PartKey part)
        => _badges.GetValueOrDefault(part);

    /// <summary> How a checked piece fits, in one word. </summary>
    public static FitBadge BadgeOf(FitReport r)
    {
        if (!r.Checked)
            return FitBadge.None;
        var otherBody = r.MadeFor.Count > 0 && r.BodyMod.Length > 0 && !r.MadeFor.Any(b => r.BodyMod.Contains(b, StringComparison.OrdinalIgnoreCase));
        if (otherBody || r.Problems.Any(p => p.Kind == FitProblemKind.Gap
                                           || p.Kind == FitProblemKind.BodyShowsThrough && p.SizeMm >= 5
                                           || p.Kind == FitProblemKind.SeamGap && p.SizeMm >= 10))
            return FitBadge.Broken;
        return r.Problems.Count > 0 ? FitBadge.Minor : FitBadge.Fits;
    }

    /// <summary> Checks every piece of a shelf (<paramref name="piece"/>), or everything worn now ("" ), in the background. </summary>
    public void CheckFitOfAll(string piece)
    {
        if (FitChecker is not { } checker)
            return;
        var keys = piece.Length == 0
            ? WornFitKeys()
            : CardsOf(piece).Select(c => c.Key).Where(k => checker.Takes(k.Socket)).ToList();
        foreach (var k in keys)
            if (_fitQueued.Add(k))
                _fitQueue.Add(k);
        _fitQueueTotal = _fitQueued.Count;
        _version++;
    }

    /// <summary> How far checking many pieces is: (done, of), or null when nothing is queued. </summary>
    public (int Done, int Of)? FitQueueProgress
        => _fitQueued.Count == 0 ? null : (_fitQueueTotal - _fitQueued.Count, _fitQueueTotal);

    private List<PartKey> WornFitKeys()
        => FitChecker is not { } checker
            ? new List<PartKey>()
            : _on.Concat(_tries.Where(t => !t.Nothing).Select(t => t.Key)).Where(k => checker.Takes(k.Socket)).Distinct().ToList();

    /// <summary> Every frame: the badges are dropped when the body or the strictness changes; the queue goes on. </summary>
    private void UpdateFit()
    {
        var stamp = $"{FitChecker?.Version}|{FitBodyStamp?.Invoke() ?? 0}|{Strictness()}|{PlayerRace()}";
        if (stamp != _badgeStamp)
        {
            _badgeStamp = stamp;
            if (_badges.Count > 0)
            {
                _badges.Clear();
                _version++;
            }
        }

        PickUpFit();
        PickUpFitChange();
        if (_fitRunning is null && _fitQueue.Count > 0 && FitChecker is { } checker && FitBody is not null)
        {
            var key = _fitQueue[0];
            _fitQueue.RemoveAt(0);
            if (_library.PartsOf(key.Mod).FirstOrDefault(p => p.Key == key) is { } lib && lib.Mod.Facts?.Folder is { Length: > 0 } folder)
            {
                var options = _wardrobe.CurrentOptions(key.Mod);
                var s       = FitStamp(checker, lib.Mod.Facts?.Stamp ?? string.Empty, options);
                if (_fits.TryGetValue(key, out var known) && known.Stamp == s)
                {
                    _badges[key] = BadgeOf(known.Report);
                    _fitQueued.Remove(key);
                }
                else
                {
                    StartCheck(checker, key, folder, options, s);
                }
            }
            else
            {
                _fitQueued.Remove(key);
            }

            _version++;
        }

        UpdateLookJob();
    }

    // ======== make this look work ========

    private sealed class LookJob
    {
        public bool PortOnly;
        public List<PartKey> Pieces = new();
        public int At;
        public string Step = "check";
        public List<FitLookLine> Lines = new();
        public DateTime Waiting;
        public string? Folder;
    }

    private LookJob? _lookJob;

    /// <summary>
    /// Every piece worn now that does not fit the body worn: ported from the body its names point to (when it names
    /// another), pushed out where the body shows through, holes over gaps filled; each saved as a new mod beside its
    /// original and put on instead. <paramref name="portOnly"/>: only port (a batch port), nothing else.
    /// </summary>
    public void MakeLookWork(bool portOnly)
    {
        if (_lookJob is { Step: not "done" } || FitChecker is null || !OwnModsOn)
            return;
        var pieces = WornFitKeys();
        if (pieces.Count == 0)
        {
            SetStatus(Loc.T("Nothing you wear now can be checked: put on tops, gloves, legs or shoes first."), false);
            return;
        }

        _lookJob = new LookJob { PortOnly = portOnly, Pieces = pieces };
        _version++;
    }

    public FitLookView? FitLook
        => _lookJob is null ? null : new FitLookView(_lookJob.Step == "done", _lookJob.PortOnly, Math.Min(_lookJob.At, _lookJob.Pieces.Count), _lookJob.Pieces.Count, _lookJob.Lines.ToList());

    public void CloseFitLook()
    {
        if (_lookJob is { Step: "done" })
        {
            _lookJob = null;
            _version++;
        }
    }

    public void StopFitLook()
    {
        if (_lookJob is { } job && job.Step != "done")
        {
            job.Step = "done";
            job.Lines.Add(new FitLookLine(string.Empty, Loc.T("Stopped. What was saved stays."), false));
            _version++;
        }
    }

    private string PieceLabel(PartKey key)
        => _library.PartsOf(key.Mod).FirstOrDefault(p => p.Key == key) is { } p ? $"{p.Mod.Name}" : key.Mod;

    private void Line(LookJob job, PartKey key, string text, bool handWork)
    {
        job.Lines.Add(new FitLookLine(PieceLabel(key), text, handWork));
        job.At++;
        job.Step = "check";
        _version++;
    }

    private void UpdateLookJob()
    {
        if (_lookJob is not { } job || job.Step == "done" || FitChecker is not { } checker)
            return;
        if (job.At >= job.Pieces.Count)
        {
            job.Step = "done";
            _version++;
            return;
        }

        var key = job.Pieces[job.At];
        switch (job.Step)
        {
            case "check":
            {
                var view = Fit(key);
                if (view.State == FitState.None)
                {
                    Line(job, key, Loc.T("Cannot be checked."), false);
                    return;
                }

                if (view.State != FitState.Done || view.Report is not { } r)
                    return;
                if (!r.Checked)
                {
                    Line(job, key, Loc.T(r.Problem), true);
                    return;
                }

                var badge     = BadgeOf(r);
                var otherBody = r.MadeFor.Count > 0 && r.BodyMod.Length > 0 && !r.MadeFor.Any(b => r.BodyMod.Contains(b, StringComparison.OrdinalIgnoreCase));
                var from      = otherBody && r.Guess >= 0 ? r.Sources[r.Guess] : null;
                if (badge == FitBadge.Fits || job.PortOnly && from is null)
                {
                    Line(job, key, badge == FitBadge.Fits ? Loc.T("Fits already.") : Loc.T("Nothing to port from: no body it names is installed."), false);
                    return;
                }

                if (_fitChange is { Saving: true })
                    return;
                var kind = job.PortOnly ? FitChangeKind.Port : FitChangeKind.Auto;
                StartFitChange(key, kind, from?.Label ?? string.Empty, (c, ask, stop) => c.Change(ask, kind, from, stop));
                job.Step = "change";
                return;
            }

            case "change":
            {
                if (_fitChange is not { } change || change.Key != key)
                {
                    Line(job, key, Loc.T("The change was stopped."), true);
                    return;
                }

                if (change.Result is not { } result)
                    return;
                if (!result.Done)
                {
                    DropFitChange(key);
                    Line(job, key, Loc.T(result.Problem), result.Problem != "Nothing to change here.");
                    return;
                }

                if (_ownWrite is not null)
                    return;
                SaveFitChange(key);
                if (_fitChange is not { Saving: true })
                {
                    DropFitChange(key);
                    Line(job, key, Loc.T("It could not be saved as a new mod."), true);
                    return;
                }

                job.Step = "save";
                return;
            }

            case "save":
            {
                if (_fitChange is { Saving: true } c && c.Key == key)
                    return;
                // saved (the change is gone) or not (it is still there)
                if (_fitChange is { } still && still.Key == key)
                {
                    var r = still.Result;
                    DropFitChange(key);
                    Line(job, key, Loc.T("It could not be saved as a new mod."), true);
                    return;
                }

                var saved = _data.FitHistory.TryGetValue(key.ToString(), out var list) ? list[^1] : null;
                job.Folder  = saved?.Folder;
                job.Waiting = _now() + TimeSpan.FromSeconds(10);
                job.Step    = "wear";
                return;
            }

            case "wear":
            {
                // the new mod is put on once the library has read it (or the line says where it is)
                var part = job.Folder is null ? null : _library.PartsOf(job.Folder).FirstOrDefault(p => p.Key.Socket == key.Socket);
                if (part is null && _now() < job.Waiting)
                    return;
                var after = _fitChangeAfter.GetValueOrDefault(key);
                var left  = after is { Checked: true } a ? a.Problems.Count : 0;
                var text  = left == 0 ? Loc.T("Saved as a new mod; it fits now.") : Loc.F("Saved as a new mod; {0} places left to fix by hand.", left);
                if (part is not null)
                    Try(part.Key);
                else
                    text += " " + Loc.T("Put it on when it shows in the closet.");
                Line(job, key, text, left > 0);
                return;
            }
        }
    }
}
