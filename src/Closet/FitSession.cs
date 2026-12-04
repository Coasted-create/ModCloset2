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
        var change  = FitChangeOf(part, stamp);
        var blender = BlenderOf(part, stamp);
        var posed   = PosedOf(part, stamp);
        var poses   = PosesOf(part, stamp);
        var view3d  = PreviewOf(part, stamp);
        if (_fits.TryGetValue(part, out var known) && known.Stamp == stamp)
        {
            PortWanted(part, known.Report);
            return new FitView(FitState.Done, known.Report)
            {
                Change     = change, Blender = blender, InPose = posed?.Report, PoseChecking = posed is { Report: null },
                Strictness = Strictness(), History = HistoryOf(part),
                InPoses    = poses?.Results?.Select(r => new FitPoseResult(r.Name, r.Report)).ToList(), PosesChecking = poses is { Results: null },
                Preview    = view3d is null ? null : view3d.File ?? string.Empty, PreviewYaw = view3d?.Yaw ?? 0,
                PreviewDrawing = view3d is { Task: not null }, PreviewFailed = view3d is { Failed: true },
            };
        }
        if (_fitRunning is { } run && run.Key == part && run.Stamp == stamp)
            return new FitView(FitState.Checking, null);

        // a new ask: the one running for another piece (or other options) is no longer wanted (a queued one waits again)
        if (_fitRunning is { } other && _fitQueued.Contains(other.Key))
            _fitQueue.Insert(0, other.Key);
        _fitRunning?.Stop.Cancel();
        StartCheck(checker, part, folder, options, stamp);
        return new FitView(FitState.Checking, null);
    }

    private void StartCheck(IFitChecker checker, PartKey part, string folder, IReadOnlyDictionary<string, List<string>> options, string stamp)
    {
        var stop = new CancellationTokenSource();
        var ask  = FitAskOf(part, folder, options);
        var task = Task.Run(() => checker.Check(ask, stop.Token), stop.Token);
        _fitRunning = (part, stamp, task, stop);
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

    /// <summary>
    /// Mods that offer a piece of the socket in two or more sizes in one group (hand-made ports a port learns from), the
    /// piece's own mod first. At most 16.
    /// </summary>
    private IReadOnlyList<(string Name, string Folder)> PortExamplesFor(PartKey part)
    {
        var list = new List<(string, string)>();
        foreach (var mod in _library.Parts.Select(p => p.Mod).DistinctBy(m => m.Directory, StringComparer.OrdinalIgnoreCase)
                     .OrderBy(m => string.Equals(m.Directory, part.Mod, StringComparison.OrdinalIgnoreCase) ? 0 : 1))
        {
            if (list.Count >= 16)
                break;
            if (mod.Facts is not { Folder.Length: > 0 } facts)
                continue;
            var sized = facts.Groups.Any(g => g.Options.Where(o => o.Sockets.Contains(part.Socket))
                .Select(o => ModCloset2.Fit.FitChecker.SizeOf(o.Name)).Where(z => z.Length > 0).Distinct().Count() >= 2);
            if (sized)
                list.Add((mod.Name, facts.Folder));
        }

        return list;
    }

    private FitAsk FitAskOf(PartKey part, string folder, IReadOnlyDictionary<string, List<string>> options, bool examples = false)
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
            Strictness = Strictness(),
            PortExamples = examples ? PortExamplesFor(part) : Array.Empty<(string, string)>(),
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
            if (report.Checked)
                _fitBodyName = report.BodyMod;
            _badges[run.Key] = BadgeOf(report);
            _fitQueued.Remove(run.Key);
            if (report.Detail.Length > 0)
                _log?.Invoke($"fit check of {run.Key}: {report.Problem} {report.Detail}");
            if (_fits.Count > 200)
                _fits.Remove(_fits.Keys.First());
            _version++;
        }

        run.Stop.Dispose();
    }

    private string FitStamp(IFitChecker checker, string modStamp, IReadOnlyDictionary<string, List<string>> options)
        => $"{checker.Version}|{modStamp}|{FitBodyStamp?.Invoke() ?? 0}|{PlayerRace()}|{Strictness()}|"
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

    /// <summary> Works out the piece with its small holes over gaps closed. </summary>
    public void FillFitHoles(PartKey part)
        => StartFitChange(part, FitChangeKind.Fill, null);

    /// <summary> Works out the piece ported from one of the bodies its check offers (<see cref="FitReport.Sources"/>). </summary>
    public void PortFit(PartKey part, int source)
    {
        if (_fits.TryGetValue(part, out var known) && source >= 0 && source < known.Report.Sources.Count)
            StartFitChange(part, FitChangeKind.Port, known.Report.Sources[source]);
    }

    private void StartFitChange(PartKey part, FitChangeKind kind, FitBodySource? from)
        => StartFitChange(part, kind, from?.Label ?? string.Empty, (checker, ask, stop) => checker.Change(ask, kind, from, stop));

    private void StartFitChange(PartKey part, FitChangeKind kind, string fromLabel, Func<IFitChecker, FitAsk, CancellationToken, FitChange> work)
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
            From  = fromLabel,
        };
        var ask = FitAskOf(part, folder, options, examples: kind is FitChangeKind.Port or FitChangeKind.Auto);
        job.Task   = Task.Run(() => work(checker, ask, job.Stop.Token), job.Stop.Token);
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
        var what = result.Kind switch
        {
            FitChangeKind.Port    => Loc.F("ported from {0}", job.From),
            FitChangeKind.Blender => Loc.T("edited in Blender"),
            FitChangeKind.Fill    => Loc.T("holes filled"),
            _                     => Loc.T("fit fixed"),
        };
        var changed = result.Kind switch
        {
            FitChangeKind.Port    => Loc.F("Mod Closet ported this piece from {0} to the body it was saved on, and pushed it out where the body showed through.", job.From),
            FitChangeKind.Blender => Loc.T("This piece was changed in Blender through Mod Closet."),
            FitChangeKind.Fill    => Loc.T("Mod Closet closed small holes in this piece where the body showed through them."),
            _                     => Loc.T("Mod Closet pushed this piece out where the body showed through and pulled its seams onto the body."),
        };
        if (StartOwnWrite(part, what, new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase) { [result.Local] = result.Bytes }, changed,
                folder => FitSaved(job, folder)))
            job.Saving = true;
        _version++;
    }

    /// <summary> The new mod of a fit change was written (or not): the change is done with when it was, and noted. </summary>
    /// <summary> How each piece saved last fits after its change (for the report of "Make this look work"). </summary>
    private readonly Dictionary<PartKey, FitReport> _fitChangeAfter = new();

    private void FitSaved(FitChangeJob job, string? folder)
    {
        job.Saving = false;
        if (folder is not null)
        {
            if (job.Result?.After is { } after)
                _fitChangeAfter[job.Key] = after;
            NoteFitSave(job.Key, folder, job.Result?.Kind.ToString() ?? string.Empty, job.From);
            if (ReferenceEquals(_fitChange, job))
            {
                job.Stop.Cancel();
                _fitChange = null;
            }
        }

        _version++;
    }

    /// <summary> Notes a saved copy of a piece in its history. </summary>
    private void NoteFitSave(PartKey original, string folder, string kind, string from)
    {
        var key = original.ToString();
        if (!_data.FitHistory.TryGetValue(key, out var list))
            _data.FitHistory[key] = list = new List<FitSaved>();
        list.Add(new FitSaved { Folder = folder, Name = folder, Kind = kind, From = from, MadeUtc = _now() });
        _save();
    }

    // ======== Blender (plan phase 4) ========

    /// <summary> Starts Blender with the opener script of a work folder; returns "" or why it could not (a sentence for the user). </summary>
    public Func<string, string>? LaunchBlender { get; set; }

    /// <summary> Where work folders for Blender go (one per piece opened; "" turns the button off). </summary>
    public string BlenderRoot { get; set; } = string.Empty;

    private sealed class BlenderJob
    {
        public PartKey Key;
        public string Stamp = string.Empty;
        public string Folder = string.Empty;
        public Task<string>? Opening;
        public string Problem = string.Empty;
        public DateTime Seen;
        public DateTime NextLook;
    }

    /// <summary> The piece open in Blender (one at a time). </summary>
    private BlenderJob? _blender;

    public void OpenInBlender(PartKey part)
    {
        if (FitChecker is not { } checker || FitBody is null || LaunchBlender is not { } launch || BlenderRoot.Length == 0)
            return;
        if (_library.PartsOf(part.Mod).FirstOrDefault(p => p.Key == part) is not { } lib || lib.Mod.Facts?.Folder is not { Length: > 0 } folder)
            return;
        if (_blender is { Opening.IsCompleted: false })
            return;

        var options = _wardrobe.CurrentOptions(part.Mod);
        var safe    = new string(lib.Mod.Name.Select(c => char.IsLetterOrDigit(c) ? c : '_').Take(40).ToArray());
        var work    = Path.Combine(BlenderRoot, $"{safe}-{part.Socket}-{_now():yyyyMMdd-HHmmss}");
        var title   = $"{lib.Mod.Name} · {part.Socket}";
        var ask     = FitAskOf(part, folder, options);
        var job = new BlenderJob
        {
            Key    = part,
            Stamp  = FitStamp(checker, lib.Mod.Facts?.Stamp ?? string.Empty, options),
            Folder = work,
        };
        job.Opening = Task.Run(() =>
        {
            Directory.CreateDirectory(work);
            var why = checker.ToBlender(ask, work, title, CancellationToken.None);
            return why.Length > 0 ? Loc.T(why) : launch(Path.Combine(work, "open.py"));
        });
        _blender = job;
        _version++;
    }

    public void CloseBlender(PartKey part)
    {
        if (_blender is { } job && job.Key == part)
        {
            _blender = null;
            _version++;
        }
    }

    private FitBlenderView? BlenderOf(PartKey part, string stamp)
    {
        if (_blender is not { } job || job.Key != part)
            return null;
        if (job.Stamp != stamp)
        {
            _blender = null;
            return null;
        }

        if (job.Opening is { IsCompleted: false })
            return new FitBlenderView(true, string.Empty);
        if (job.Opening is { } done)
        {
            job.Opening = null;
            job.Problem = done.IsCompletedSuccessfully ? done.Result : Loc.T("The files for Blender could not be written.");
            _version++;
        }

        // what Blender sent back: looked for once a second
        if (job.Problem.Length == 0 && _now() >= job.NextLook)
        {
            job.NextLook = _now() + TimeSpan.FromSeconds(1);
            var back = Path.Combine(job.Folder, "back.mcx");
            var at   = File.Exists(back) ? File.GetLastWriteTimeUtc(back) : DateTime.MinValue;
            if (at > job.Seen && _fitChange is not { Saving: true })
            {
                job.Seen = at;
                var work = job.Folder;
                StartFitChange(part, FitChangeKind.Blender, string.Empty, (checker, ask, stop) => checker.FromBlender(ask, work, stop));
            }
        }

        return new FitBlenderView(false, job.Problem);
    }

    // ======== in your current pose (plan phase 5) ========

    /// <summary> The pose the player stands in now: a skin matrix per bone. Framework thread; null or empty when unknown. </summary>
    public Func<IReadOnlyDictionary<string, System.Numerics.Matrix4x4>?>? FitPose { get; set; }

    private sealed class PosedJob
    {
        public PartKey Key;
        public string Stamp = string.Empty;
        public Task<FitReport>? Task;
        public CancellationTokenSource Stop = new();
        public FitReport? Report;
    }

    /// <summary> The check of one piece in the pose the player stood in when it was asked for. </summary>
    private PosedJob? _posed;

    public void CheckFitInPose(PartKey part)
    {
        if (FitChecker is not { } checker || FitBody is null || FitPose is null)
            return;
        if (_library.PartsOf(part.Mod).FirstOrDefault(p => p.Key == part) is not { } lib || lib.Mod.Facts?.Folder is not { Length: > 0 } folder)
            return;
        IReadOnlyDictionary<string, System.Numerics.Matrix4x4>? pose = null;
        try
        {
            pose = FitPose();
        }
        catch (Exception ex)
        {
            _log?.Invoke($"reading the pose failed: {ex.Message}");
        }

        _posed?.Stop.Cancel();
        var options = _wardrobe.CurrentOptions(part.Mod);
        var job = new PosedJob { Key = part, Stamp = FitStamp(checker, lib.Mod.Facts?.Stamp ?? string.Empty, options) };
        if (pose is not { Count: > 0 })
        {
            job.Report = FitReport.Refused("Your pose could not be read. Stand where the game draws you and try again.");
        }
        else
        {
            var ask = WithPose(FitAskOf(part, folder, options), pose);
            job.Task = Task.Run(() => checker.Check(ask, job.Stop.Token), job.Stop.Token);
        }

        _posed = job;
        _version++;
    }

    private static FitAsk WithPose(FitAsk ask, IReadOnlyDictionary<string, System.Numerics.Matrix4x4> pose)
        => new()
        {
            ModFolder = ask.ModFolder, Socket = ask.Socket, Race = ask.Race, Options = ask.Options, Body = ask.Body, Pose = pose,
            Strictness = ask.Strictness,
        };

    // ======== in the standard poses ========

    /// <summary> The player's skeleton as made, for the standard poses. Framework thread; null when unknown. </summary>
    public Func<ModCloset2.Fit.StandardPoses.Skeleton?>? FitSkeleton { get; set; }

    private sealed class PosesJob
    {
        public PartKey Key;
        public string Stamp = string.Empty;
        public Task<List<(string, FitReport)>>? Task;
        public CancellationTokenSource Stop = new();
        public List<(string Name, FitReport Report)>? Results;
    }

    private PosesJob? _poses;

    /// <summary> Checks the piece sitting, running, with arms up and bending forward (shown in <see cref="FitView.InPoses"/>). </summary>
    public void CheckFitInStandardPoses(PartKey part)
    {
        if (FitChecker is not { } checker || FitBody is null || FitSkeleton is null)
            return;
        if (_library.PartsOf(part.Mod).FirstOrDefault(p => p.Key == part) is not { } lib || lib.Mod.Facts?.Folder is not { Length: > 0 } folder)
            return;
        ModCloset2.Fit.StandardPoses.Skeleton? skeleton = null;
        try
        {
            skeleton = FitSkeleton();
        }
        catch (Exception ex)
        {
            _log?.Invoke($"reading the skeleton failed: {ex.Message}");
        }

        _poses?.Stop.Cancel();
        var options = _wardrobe.CurrentOptions(part.Mod);
        var job = new PosesJob { Key = part, Stamp = FitStamp(checker, lib.Mod.Facts?.Stamp ?? string.Empty, options) };
        if (skeleton is null)
        {
            job.Results = new List<(string, FitReport)> { (string.Empty, FitReport.Refused("Your pose could not be read. Stand where the game draws you and try again.")) };
        }
        else
        {
            var ask = FitAskOf(part, folder, options);
            job.Task = Task.Run(() =>
            {
                var list = new List<(string, FitReport)>();
                foreach (var (name, turns) in ModCloset2.Fit.StandardPoses.All)
                {
                    job.Stop.Token.ThrowIfCancellationRequested();
                    list.Add((name, checker.Check(WithPose(ask, ModCloset2.Fit.StandardPoses.Make(skeleton, turns)), job.Stop.Token)));
                }

                return list;
            }, job.Stop.Token);
        }

        _poses = job;
        _version++;
    }

    public void DropFitInStandardPoses(PartKey part)
    {
        if (_poses is { } job && job.Key == part)
        {
            job.Stop.Cancel();
            _poses = null;
            _version++;
        }
    }

    private PosesJob? PosesOf(PartKey part, string stamp)
    {
        if (_poses is not { } job || job.Key != part)
            return null;
        if (job.Stamp != stamp)
        {
            DropFitInStandardPoses(part);
            return null;
        }

        if (job.Results is null && job.Task is { IsCompleted: true } task)
        {
            job.Results = task.IsCompletedSuccessfully ? task.Result : new List<(string, FitReport)> { (string.Empty, FitReport.Refused("The check failed.")) };
            _version++;
        }

        return job;
    }

    /// <summary> Forgets the check in a pose. </summary>
    public void DropFitInPose(PartKey part)
    {
        if (_posed is { } job && job.Key == part)
        {
            job.Stop.Cancel();
            _posed = null;
            _version++;
        }
    }

    private PosedJob? PosedOf(PartKey part, string stamp)
    {
        if (_posed is not { } job || job.Key != part)
            return null;
        if (job.Stamp != stamp)
        {
            DropFitInPose(part);
            return null;
        }

        if (job.Report is null && job.Task is { IsCompleted: true } task)
        {
            job.Report = task.IsCompletedSuccessfully ? task.Result : FitReport.Refused("The check failed.");
            if (job.Report.Detail.Length > 0)
                _log?.Invoke($"fit check in a pose of {job.Key}: {job.Report.Problem} {job.Report.Detail}");
            _version++;
        }

        return job;
    }

    // ======== strictness, porting to the body you wear, history ========

    /// <summary> The body the player wears, as the last check found it (its mod's name; "" for the game's). </summary>
    private string _fitBodyName = string.Empty;

    private int Strictness()
        => _data.FitStrictness.GetValueOrDefault(_fitBodyName);

    /// <summary> Sets how strict the check is for the body you wear (-1 relaxed, 0 normal, 1 strict); pieces are checked again. </summary>
    public void SetFitStrictness(int strictness)
    {
        strictness = Math.Clamp(strictness, -1, 1);
        if (Strictness() == strictness)
            return;
        if (strictness == 0)
            _data.FitStrictness.Remove(_fitBodyName);
        else
            _data.FitStrictness[_fitBodyName] = strictness;
        _save();
        _version++;
    }

    /// <summary> A piece to port to the body you wear as soon as its check says where from (the new look's clothes step). </summary>
    private PartKey? _portWanted;

    /// <summary>
    /// Ports the piece to the body you wear (or are trying on) from the body its names point to, or the first body mod
    /// installed: the change shows in <see cref="FitView.Change"/> as any port. Checks the piece first when needed.
    /// </summary>
    public void PortToMyBody(PartKey part)
    {
        _portWanted = part;
        var view = Fit(part);
        if (view.State == FitState.None)
            _portWanted = null;
        _version++;
    }

    private void PortWanted(PartKey part, FitReport report)
    {
        if (_portWanted != part)
            return;
        _portWanted = null;
        if (!report.Checked)
            return;
        var source = report.Guess >= 0 ? report.Guess : report.Sources.Count > 0 ? 0 : -1;
        if (source >= 0)
            PortFit(part, source);
        else
            SetStatus(Loc.T("No body mod to port from is installed for this piece's race."), true);
    }

    /// <summary> The copies saved of a piece, newest first, with whether each is still in the library. </summary>
    private IReadOnlyList<FitHistoryEntry> HistoryOf(PartKey part)
    {
        if (!_data.FitHistory.TryGetValue(part.ToString(), out var list) || list.Count == 0)
            return Array.Empty<FitHistoryEntry>();
        return list.AsEnumerable().Reverse().Select(h =>
        {
            var mod = _library.Mod(h.Folder);
            var key = mod is null ? (PartKey?)null : _library.PartsOf(h.Folder).FirstOrDefault(p => p.Key.Socket == part.Socket)?.Key;
            return new FitHistoryEntry(mod?.Name ?? h.Name, (FitChangeKind)Enum.Parse(typeof(FitChangeKind), h.Kind.Length > 0 ? h.Kind : nameof(FitChangeKind.Fix)), h.From,
                h.MadeUtc, key);
        }).ToList();
    }

    // ======== the 3D view ========

    /// <summary> Where the pictures of the 3D view are kept (emptied at start). </summary>
    public string PreviewRoot { get; set; } = string.Empty;

    private sealed class PreviewJob
    {
        public PartKey Key;
        public string Stamp = string.Empty;
        public float Yaw;
        public Task<byte[]?>? Task;
        public CancellationTokenSource Stop = new();
        public string? File;
        public bool Failed;
    }

    private PreviewJob? _preview;

    public void ShowFitIn3D(PartKey part, float yawDegrees)
    {
        if (FitChecker is not { } checker || FitBody is null || PreviewRoot.Length == 0)
            return;
        if (_library.PartsOf(part.Mod).FirstOrDefault(p => p.Key == part) is not { } lib || lib.Mod.Facts?.Folder is not { Length: > 0 } folder)
            return;
        yawDegrees = ((yawDegrees % 360) + 360) % 360;
        var options = _wardrobe.CurrentOptions(part.Mod);
        var ask     = FitAskOf(part, folder, options);
        var job     = new PreviewJob { Key = part, Stamp = FitStamp(checker, lib.Mod.Facts?.Stamp ?? string.Empty, options), Yaw = yawDegrees };
        // the picture shown so far stays until the turned one is drawn
        if (_preview is { } old)
        {
            old.Stop.Cancel();
            if (old.Key == part)
                job.File = old.File;
        }

        job.Task = Task.Run(() => checker.Preview(ask, yawDegrees, 480, 600, job.Stop.Token), job.Stop.Token);
        _preview = job;
        _version++;
    }

    public void DropFitIn3D(PartKey part)
    {
        if (_preview is { } job && job.Key == part)
        {
            job.Stop.Cancel();
            _preview = null;
            _version++;
        }
    }

    private PreviewJob? PreviewOf(PartKey part, string stamp)
    {
        if (_preview is not { } job || job.Key != part)
            return null;
        if (job.Stamp != stamp)
        {
            DropFitIn3D(part);
            return null;
        }

        if (job.Task is { IsCompleted: true } task)
        {
            job.Task = null;
            if (task.IsCompletedSuccessfully && task.Result is { } png)
            {
                try
                {
                    Directory.CreateDirectory(PreviewRoot);
                    // a new name each time: the picture cache goes by path
                    var file = Path.Combine(PreviewRoot, $"{Guid.NewGuid():N}.png");
                    File.WriteAllBytes(file, png);
                    if (job.File is { } before)
                        TryDelete(before);
                    job.File = file;
                }
                catch (Exception ex)
                {
                    _log?.Invoke($"writing the 3D view failed: {ex.Message}");
                    job.Failed = true;
                }
            }
            else
            {
                job.Failed = true;
            }

            _version++;
        }

        return job;
    }

    private static void TryDelete(string file)
    {
        try
        {
            File.Delete(file);
        }
        catch (Exception)
        {
            // still drawn this frame: cleared at the next start
        }
    }

    /// <summary> Throws away the pictures of earlier 3D views. </summary>
    public void ClearPreviews()
    {
        try
        {
            if (Directory.Exists(PreviewRoot))
                foreach (var f in Directory.EnumerateFiles(PreviewRoot, "*.png"))
                    File.Delete(f);
        }
        catch (Exception)
        {
            // in use or gone: left for next time
        }
    }

    private void StopFit()
    {
        _preview?.Stop.Cancel();
        _preview = null;
        _poses?.Stop.Cancel();
        _poses = null;
        _posed?.Stop.Cancel();
        _posed = null;
        _blender = null;
        _fitChange?.Stop.Cancel();
        _fitChange = null;
        _fitRunning?.Stop.Cancel();
        _fitRunning = null;
    }
}
