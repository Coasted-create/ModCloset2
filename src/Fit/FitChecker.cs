using System.Diagnostics;
using System.Numerics;
using ModCloset2.Core;
using ModCloset2.Detect;
using ModCloset2.Photo;

namespace ModCloset2.Fit;

// Pure code (no game, no Dalamud): the game hands it the body (FitAsk.Body). Linked into tests/FitTests.

/// <summary>
/// The fit check of one piece (see <see cref="FitScan"/>): which model of the mod is worn for the player's race with
/// the options the piece is worn with, the body the player wears for that race, and the scan.
/// </summary>
public sealed class FitChecker : IFitChecker
{
    /// <summary> Bigger models than this are not read (the game's own largest gear models are a few megabytes). </summary>
    public const long MaxModelBytes = 64L << 20;

    public int Version
        => 3;

    /// <summary> The slots of the bare body, as their file names say, and the socket each is. </summary>
    public static readonly (string Suffix, Socket Socket)[] BodySlots =
    {
        ("top", Socket.Body), ("glv", Socket.Hands), ("dwn", Socket.Legs), ("sho", Socket.Feet),
    };

    /// <summary> The bare body's model of a slot for a race ("chara/equipment/e0000/model/c0201e0000_top.mdl"). </summary>
    public static string BodyPath(int race, string suffix)
        => $"chara/equipment/e0000/model/c{race:D4}e0000_{suffix}.mdl";

    public FitReport Check(FitAsk ask, CancellationToken stop)
    {
        var watch = Stopwatch.StartNew();
        try
        {
            return CheckUnsafe(ask, stop, watch);
        }
        catch (OperationCanceledException)
        {
            return FitReport.Refused("The check was stopped.");
        }
        catch (Exception ex)
        {
            return FitReport.Refused("The check failed.", ex.ToString());
        }
    }

    /// <summary> What the check and the changes read: the piece's model and the body the player wears beside it. </summary>
    private sealed class Loaded : IDisposable
    {
        public ModSource Source = null!;
        public ModDefinition Def = null!;
        public string Suffix = string.Empty;
        public string GamePath = string.Empty;
        public string Local = string.Empty;
        public byte[] Bytes = Array.Empty<byte>();
        public ModelData Model = null!;
        public int Race;
        public List<ModelData> Own = new();
        public List<ModelData> Others = new();
        public string BodyMod = string.Empty;
        public IReadOnlyDictionary<string, Matrix4x4>? Pose;
        public FitTuning Tuning = FitTuning.Default;

        public void Dispose()
            => Source.Dispose();
    }

    /// <summary> Reads what a check needs, or says why it cannot (the loaded part is null then). </summary>
    private static (Loaded? Loaded, FitReport? Refusal) Load(FitAsk ask, CancellationToken stop)
    {
        var suffix = BodySlots.FirstOrDefault(s => s.Socket == ask.Socket).Suffix;
        if (suffix is null)
            return (null, FitReport.Refused("Only tops, gloves, legs and shoes can be checked."));
        if (ask.Body is null)
            return (null, FitReport.Refused("Your body could not be read."));

        var source = ModSource.Open(ask.ModFolder);
        if (source is null)
            return (null, FitReport.Refused("The mod could not be opened.", ask.ModFolder));
        var loaded = new Loaded { Source = source, Suffix = suffix };
        try
        {
            var def = ModDefinition.Read(source);
            if (ask.Options is { Count: > 0 })
                def = def.WithSettings(ask.Options);
            loaded.Def = def;
            var files  = new ModFiles(def);
            var choice = ModelChoice.Choose(files, ask.Socket, ask.Race);
            if (choice is null)
                return Refuse(FitReport.Refused("The piece has no model of its own to check."));
            if (!choice.Value.GamePath.EndsWith($"_{suffix}.mdl", StringComparison.Ordinal))
                return Refuse(FitReport.Refused("The piece is worn through another slot; only its own slot can be checked.", choice.Value.GamePath));

            var local = files.Local(choice.Value.GamePath);
            var bytes = local is null ? null : source.Read(local, MaxModelBytes);
            if (bytes is null)
                return Refuse(FitReport.Refused("The piece's model could not be read.", choice.Value.GamePath));
            var model = MdlReader.TryRead(bytes, out var why);
            if (model is null)
                return Refuse(FitReport.Refused("The piece's model is damaged.", why));
            stop.ThrowIfCancellationRequested();

            var race = choice.Value.Race > 0 ? choice.Value.Race : ask.Race;
            if (race <= 0)
                return Refuse(FitReport.Refused("The piece is not made for a race the check knows."));

            // the body the player wears for the piece's race: the piece's own slot says where it must cover, the slots
            // beside it are what is drawn next to it
            var mods = new List<string>();
            foreach (var (s, _) in BodySlots)
            {
                if (ask.Body(BodyPath(race, s)) is not { } body)
                    continue;
                if (MdlReader.TryRead(body.Bytes, out _) is not { } bm)
                    continue;
                (s == suffix ? loaded.Own : loaded.Others).Add(bm);
                mods.Add(body.Mod);
            }

            if (loaded.Own.Count == 0)
                return Refuse(FitReport.Refused("Your body has no model for this slot to check against.", BodyPath(race, suffix)));
            stop.ThrowIfCancellationRequested();

            loaded.GamePath = choice.Value.GamePath;
            loaded.Local    = local!;
            loaded.Bytes    = bytes;
            loaded.Model    = model;
            loaded.Race     = race;
            loaded.Tuning   = FitTuning.For(ask.Strictness);
            loaded.Pose     = ask.Pose is { Count: > 0 } ? ask.Pose : null;
            loaded.BodyMod  = mods.Where(m => m.Length > 0).GroupBy(m => m).OrderByDescending(g => g.Count()).Select(g => g.Key).FirstOrDefault() ?? string.Empty;
            return (loaded, null);
        }
        catch
        {
            loaded.Dispose();
            throw;
        }

        (Loaded?, FitReport?) Refuse(FitReport r)
        {
            loaded.Dispose();
            return (null, r);
        }
    }

    private FitReport CheckUnsafe(FitAsk ask, CancellationToken stop, Stopwatch watch)
    {
        var (loaded, refusal) = Load(ask, stop);
        if (loaded is null)
            return refusal!;
        using var l = loaded;
        var report  = Scan(l, l.Model, watch, stop);
        if (l.Pose is not null)
            return report;
        var sources = Sources(ask, l.Race, l.Suffix, stop);
        return new FitReport
        {
            ModelGamePath = report.ModelGamePath,
            Race          = report.Race,
            GameBody      = report.GameBody,
            BodyMod       = report.BodyMod,
            MadeFor       = report.MadeFor,
            Problems      = report.Problems,
            PiecePoints   = report.PiecePoints,
            BodyPoints    = report.BodyPoints,
            Milliseconds  = watch.Elapsed.TotalMilliseconds,
            Sources       = sources,
            Guess         = GuessSource(sources, l.Def),
        };
    }

    private static FitReport Scan(Loaded l, ModelData model, Stopwatch watch, CancellationToken stop)
    {
        // in a pose: the piece and the body skinned by it, as the game draws them
        List<ModelData> Posed(IEnumerable<ModelData> list)
            => l.Pose is { } pose ? list.Select(m => Posing.Apply(m, pose)).ToList() : list.ToList();
        var piece     = FitMesh.From(Posed(new[] { model }), l.Race);
        var ownBody   = FitMesh.From(Posed(l.Own), l.Race);
        var otherBody = FitMesh.From(Posed(l.Others), l.Race);
        var problems  = FitScan.Run(piece, ownBody, otherBody, l.Tuning, stop);
        return new FitReport
        {
            ModelGamePath = l.GamePath,
            Race          = l.Race,
            GameBody      = l.BodyMod.Length == 0,
            BodyMod       = l.BodyMod,
            MadeFor       = BodyMods.InAll(ModelChoice.TextsOf(l.Def)),
            Problems      = problems,
            PiecePoints   = piece.Positions.Length,
            BodyPoints    = ownBody.Positions.Length + otherBody.Positions.Length,
            Milliseconds  = watch.Elapsed.TotalMilliseconds,
            Posed         = l.Pose is not null,
        };
    }

    // ======== the 3D view ========

    public byte[]? Preview(FitAsk ask, float yawDegrees, int width, int height, CancellationToken stop)
    {
        try
        {
            var (loaded, _) = Load(ask, stop);
            if (loaded is null)
                return null;
            using var l = loaded;
            List<ModelData> Posed(IEnumerable<ModelData> list)
                => l.Pose is { } pose ? list.Select(m => Posing.Apply(m, pose)).ToList() : list.ToList();
            var piece = FitMesh.From(Posed(new[] { l.Model }), l.Race);
            // the body of the piece's own slot is not drawn under it in the game (the piece brings its own skin)
            var body  = FitMesh.From(Posed(l.Others), l.Race);
            stop.ThrowIfCancellationRequested();
            var rgba = HeatView.Render(piece, body, yawDegrees, width, height, l.Tuning);
            return ModCloset2.Photo.PngWriter.Encode(rgba, width, height);
        }
        catch (Exception)
        {
            return null;
        }
    }

    // ======== changes (plan phases 2 and 3) ========

    public FitChange Change(FitAsk ask, FitChangeKind kind, FitBodySource? from, CancellationToken stop)
    {
        try
        {
            return ChangeUnsafe(ask, kind, from, stop);
        }
        catch (OperationCanceledException)
        {
            return FitChange.Refused("The change was stopped.");
        }
        catch (InvalidDataException ex)
        {
            return FitChange.Refused("The piece's model cannot be changed.", ex.Message);
        }
        catch (Exception ex)
        {
            return FitChange.Refused("The change failed.", ex.ToString());
        }
    }

    private FitChange ChangeUnsafe(FitAsk ask, FitChangeKind kind, FitBodySource? from, CancellationToken stop)
    {
        var watch = Stopwatch.StartNew();
        var (loaded, refusal) = Load(ask, stop);
        if (loaded is null)
            return FitChange.Refused(refusal!.Problem, refusal.Detail);
        using var l = loaded;

        if (kind == FitChangeKind.Fill)
            return Fill(l, watch, stop);

        var piece  = FitMesh.From(l.Model, l.Race);
        var others = FitMesh.From(l.Others, l.Race);
        var moves  = new Vector3[piece.Positions.Length];
        IReadOnlyList<string> learnedFrom = Array.Empty<string>();
        if (kind == FitChangeKind.Port || kind == FitChangeKind.Auto && from is not null)
        {
            if (from is null)
                return FitChange.Refused("Pick the body the piece is made for.");
            var old = ReadSource(from, l.Race, stop);
            if (old.Count == 0)
                return FitChange.Refused("The body to port from could not be read.", from.ModFolder);
            var to      = FitMesh.From(l.Own.Concat(l.Others).ToList(), l.Race);
            var oldBody = FitMesh.From(old, l.Race);
            moves = FitFix.Port(piece, oldBody, to, stop);

            // what hand-made ports between the same two sizes did beyond following the body
            var examples = Examples(ask, l, from, oldBody, to, out learnedFrom, stop);
            if (examples.Count > 0)
            {
                var extra = PortLearning.Apply(piece, examples, stop);
                for (var i = 0; i < moves.Length; ++i)
                    moves[i] += extra[i];
            }
        }

        // then (or only) the fix, on the moved piece
        var field = new DisplacementField(piece, moves);
        var bytes = moves.Any(m => m != Vector3.Zero) ? MdlPatch.Move(l.Bytes, field.Move) : l.Bytes;
        var moved = MdlReader.TryRead(bytes, out var why);
        if (moved is null)
            return FitChange.Refused("The piece's model cannot be changed.", why);
        stop.ThrowIfCancellationRequested();

        var movedPiece = FitMesh.From(moved, l.Race);
        var fix        = FitFix.Fix(movedPiece, others, l.Tuning, stop);
        if (fix.Any(m => m != Vector3.Zero))
        {
            var second = new DisplacementField(movedPiece, fix);
            bytes = MdlPatch.Move(bytes, second.Move);
            moved = MdlReader.TryRead(bytes, out why);
            if (moved is null)
                return FitChange.Refused("The piece's model cannot be changed.", why);
        }

        // how far each point went, all in all
        var after = FitMesh.From(moved, l.Race);
        var most  = 0f;
        var count = 0;
        if (after.Positions.Length == piece.Positions.Length)
            for (var i = 0; i < piece.Positions.Length; ++i)
            {
                var d = Vector3.Distance(piece.Positions[i], after.Positions[i]);
                most = MathF.Max(most, d);
                if (d > 0.0005f)
                    ++count;
            }

        // all of it: the holes over gaps closed too, on the moved piece
        int holes = 0, filled = 0;
        if (kind == FitChangeKind.Auto)
        {
            var gaps = Scan(l, moved, watch, stop).Problems.Where(p => p.Kind == FitProblemKind.Gap).SelectMany(p => p.Where).ToList();
            if (gaps.Count > 0)
            {
                var body  = FitMesh.From(l.Own.Concat(l.Others).ToList(), l.Race).Positions;
                var fills = HoleFill.Find(moved, gaps, body, out holes);
                if (fills.Count > 0)
                {
                    bytes  = MdlPatch.AddTriangles(bytes, fills);
                    filled = fills.Sum(f => f.Value.Length / 3);
                    moved  = MdlReader.TryRead(bytes, out why);
                    if (moved is null)
                        return FitChange.Refused("The piece's model cannot be changed.", why);
                }
            }
        }

        if (count == 0 && filled == 0)
            return FitChange.Refused(kind switch
            {
                FitChangeKind.Fix  => "Nothing to fix automatically here.",
                FitChangeKind.Auto => "Nothing to change here.",
                _                  => "Porting changes nothing here.",
            });

        return new FitChange
        {
            Holes  = holes,
            Filled = filled,
            Kind   = kind,
            From   = from?.Label ?? string.Empty,
            Local  = l.Local,
            Bytes  = bytes,
            MostMm = most * 1000,
            Moved  = count,
            After  = Scan(l, moved, watch, stop),
            LearnedFrom = learnedFrom,
        };
    }

    // ======== ports that learn ========

    /// <summary>
    /// What the hand-made ports among <see cref="FitAsk.PortExamples"/> teach for a port from <paramref name="from"/> to
    /// the body you wear: a group with an option for each of the two sizes, giving the same mesh in two shapes.
    /// </summary>
    private static List<PortLearning.Example> Examples(FitAsk ask, Loaded l, FitBodySource from, FitMesh oldBody, FitMesh to,
        out IReadOnlyList<string> names, CancellationToken stop)
    {
        var result = new List<PortLearning.Example>();
        var used   = new List<string>();
        names = used;
        if (ask.PortExamples.Count == 0)
            return result;
        var fromSize = SizeOf(from.Label);
        var toSize   = SizeOf(SizeYouWear(ask, l, to, stop));
        if (fromSize.Length == 0 || toSize.Length == 0 || fromSize == toSize)
            return result;
        var body = BodyMods.In(from.Label.ToLowerInvariant()).FirstOrDefault();

        foreach (var (name, folder) in ask.PortExamples.Take(16))
        {
            stop.ThrowIfCancellationRequested();
            try
            {
                using var source = ModSource.Open(folder);
                if (source is null)
                    continue;
                var def = ModDefinition.Read(source);
                // a mod for another body teaches nothing about this one
                var named = BodyMods.InAll(ModelChoice.TextsOf(def));
                if (body is not null && named.Count > 0 && !named.Contains(body))
                    continue;
                var learned = false;
                foreach (var g in def.Groups.Where(g => g.Type is "Single" or "Multi" or ""))
                {
                    var a = g.Options.FirstOrDefault(o => SizeOf(o.Name) == fromSize);
                    var b = g.Options.FirstOrDefault(o => SizeOf(o.Name) == toSize);
                    if (a is null || b is null)
                        continue;
                    var ma = ModelOf(source, def, g.Name, a.Name, ask.Socket, l.Race, l.Suffix);
                    var mb = ModelOf(source, def, g.Name, b.Name, ask.Socket, l.Race, l.Suffix);
                    if (ma is null || mb is null)
                        continue;
                    if (PortLearning.Learn(FitMesh.From(ma, l.Race), FitMesh.From(mb, l.Race), oldBody, to, stop) is { } example)
                    {
                        result.Add(example);
                        learned = true;
                    }
                }

                if (learned)
                    used.Add(name);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // a mod that cannot be read teaches nothing
            }
        }

        return result;
    }

    /// <summary> The piece's model of a mod with one option of one group picked (null: none of the slot's own, or not readable). </summary>
    private static ModelData? ModelOf(ModSource source, ModDefinition def, string group, string option, Socket socket, int race, string suffix)
    {
        var files  = new ModFiles(def.WithSettings(new Dictionary<string, List<string>> { [group] = new() { option } }));
        var choice = ModelChoice.Choose(files, socket, race);
        if (choice is null || !choice.Value.GamePath.EndsWith($"_{suffix}.mdl", StringComparison.Ordinal))
            return null;
        var local = files.Local(choice.Value.GamePath);
        var bytes = local is null ? null : source.Read(local, MaxModelBytes);
        return bytes is null ? null : MdlReader.TryRead(bytes, out _);
    }

    /// <summary> The label of the installed body size that is the body you wear ("" when none matches). </summary>
    private static string SizeYouWear(FitAsk ask, Loaded l, FitMesh wearing, CancellationToken stop)
    {
        foreach (var s in Sources(ask, l.Race, l.Suffix, stop))
        {
            var mesh = FitMesh.From(ReadSource(s, l.Race, stop), l.Race);
            if (SameShape(mesh, wearing))
                return s.Label;
        }

        return string.Empty;
    }

    /// <summary> Two bodies are the same when their points have the same count, middle and extent (to a millimetre). </summary>
    private static bool SameShape(FitMesh a, FitMesh b)
    {
        if (a.Positions.Length != b.Positions.Length || a.Positions.Length == 0)
            return false;
        static (Vector3 Mid, Vector3 Min, Vector3 Max) Of(FitMesh m)
            => (m.Positions.Aggregate(Vector3.Zero, (s, p) => s + p) / m.Positions.Length,
                m.Positions.Aggregate(new Vector3(float.MaxValue), Vector3.Min), m.Positions.Aggregate(new Vector3(float.MinValue), Vector3.Max));
        var (ma, la, ha) = Of(a);
        var (mb, lb, hb) = Of(b);
        return Vector3.Distance(ma, mb) < 0.001f && Vector3.Distance(la, lb) < 0.001f && Vector3.Distance(ha, hb) < 0.001f;
    }

    /// <summary> Closes the small holes of the piece over the gaps the check finds (plan phase 6). </summary>
    private static FitChange Fill(Loaded l, Stopwatch watch, CancellationToken stop)
    {
        var before = Scan(l, l.Model, watch, stop);
        var gaps   = before.Problems.Where(p => p.Kind == FitProblemKind.Gap).SelectMany(p => p.Where).ToList();
        if (gaps.Count == 0)
            return FitChange.Refused("There are no gaps to fill.");
        var body  = FitMesh.From(l.Own.Concat(l.Others).ToList(), l.Race).Positions;
        var fills = HoleFill.Find(l.Model, gaps, body, out var holes);
        if (fills.Count == 0)
            return FitChange.Refused("The gaps are not holes in the piece that can be closed: the piece ends there.");
        var bytes = MdlPatch.AddTriangles(l.Bytes, fills);
        var after = MdlReader.TryRead(bytes, out var why);
        if (after is null)
            return FitChange.Refused("The piece's model cannot be changed.", why);
        return new FitChange
        {
            Kind   = FitChangeKind.Fill,
            Local  = l.Local,
            Bytes  = bytes,
            Holes  = holes,
            Filled = fills.Sum(f => f.Value.Length / 3),
            After  = Scan(l, after, watch, stop),
        };
    }

    // ======== Blender (plan phase 4) ========

    public string ToBlender(FitAsk ask, string folder, string title, CancellationToken stop)
    {
        try
        {
            var (loaded, refusal) = Load(ask, stop);
            if (loaded is null)
                return refusal!.Problem;
            using var l = loaded;
            BlenderSwap.Write(folder, l.Bytes, l.Own.Concat(l.Others).ToList(), title);
            return string.Empty;
        }
        catch (OperationCanceledException)
        {
            return "The change was stopped.";
        }
        catch (Exception)
        {
            return "The files for Blender could not be written.";
        }
    }

    public FitChange FromBlender(FitAsk ask, string folder, CancellationToken stop)
    {
        try
        {
            var watch = Stopwatch.StartNew();
            var (loaded, refusal) = Load(ask, stop);
            if (loaded is null)
                return FitChange.Refused(refusal!.Problem, refusal.Detail);
            using var l = loaded;
            var original = File.ReadAllBytes(Path.Combine(folder, BlenderSwap.Original));
            var back     = BlenderSwap.Decode(File.ReadAllBytes(Path.Combine(folder, BlenderSwap.Back)));
            var result   = BlenderSwap.Apply(original, back);
            if (result.Moved == 0 && result.Dropped == 0 && result.Added == 0)
                return FitChange.Refused("Nothing changed in Blender.");
            var moved = MdlReader.TryRead(result.Bytes, out var why);
            if (moved is null)
                return FitChange.Refused("The piece's model cannot be changed.", why);
            return new FitChange
            {
                Kind    = FitChangeKind.Blender,
                Local   = l.Local,
                Bytes   = result.Bytes,
                MostMm  = result.MostMm,
                Moved   = result.Moved,
                Dropped = result.Dropped,
                Added   = result.Added,
                After   = Scan(l, moved, watch, stop),
            };
        }
        catch (OperationCanceledException)
        {
            return FitChange.Refused("The change was stopped.");
        }
        catch (InvalidDataException ex)
        {
            return FitChange.Refused("What came back from Blender cannot be read.", ex.Message);
        }
        catch (Exception ex)
        {
            return FitChange.Refused("The change failed.", ex.ToString());
        }
    }

    // ======== bodies to port from ========

    /// <summary>
    /// Each size of each body mod given: the options of a group that change the body's model of the piece's slot make
    /// the sizes ("Rue S", "Rue M"); a mod with no such group is one body. At most 24 in all.
    /// </summary>
    public static List<FitBodySource> Sources(FitAsk ask, int race, string suffix, CancellationToken stop)
    {
        var list = new List<FitBodySource>();
        var path = BodyPath(race, suffix);
        foreach (var (name, folder) in ask.BodyMods)
        {
            stop.ThrowIfCancellationRequested();
            if (list.Count >= 24)
                break;
            try
            {
                using var source = ModSource.Open(folder);
                if (source is null)
                    continue;
                var def   = ModDefinition.Read(source);
                var files = new ModFiles(def);
                if (!files.GamePaths.Contains(path))
                    continue;

                var seen  = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                var added = 0;
                foreach (var g in def.Groups.Where(g => g.Type is "Single" or "Multi" or ""))
                    foreach (var o in g.Options)
                    {
                        if (!o.Files.Any(f => f.GamePath == path && f.LocalPath.Length > 0))
                            continue;
                        var options = new Dictionary<string, List<string>> { [g.Name] = new() { o.Name } };
                        var local   = new ModFiles(def.WithSettings(options)).Local(path);
                        if (local is null || !seen.Add(local))
                            continue;
                        list.Add(new FitBodySource(Label(name, o.Name), folder, options));
                        ++added;
                    }

                if (added == 0 && files.Local(path) is not null)
                    list.Add(new FitBodySource(name, folder, new Dictionary<string, List<string>>()));
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // a body mod that cannot be read is simply not offered
            }
        }

        return list;
    }

    /// <summary> "Rue" + "Rue L" → "Rue L"; "Rue" + "Large" → "Rue · Large". </summary>
    private static string Label(string mod, string option)
    {
        option = option.Trim();
        var body = BodyMods.NamedAfter(mod);
        if (option.Length == 0)
            return mod;
        if (body is not null && BodyMods.In(option).Contains(body))
            return option;
        return $"{body ?? mod} · {option}";
    }

    /// <summary> The source whose body and size the piece's names name ("Rue L" in an option or the mod's name), else -1. </summary>
    public static int GuessSource(IReadOnlyList<FitBodySource> sources, ModDefinition def)
    {
        if (sources.Count == 0)
            return -1;
        var texts = ModelChoice.TextsOf(def).Select(t => t.ToLowerInvariant()).ToList();
        var bodies = BodyMods.InAll(texts);
        var best = -1;
        var bestScore = 0;
        for (var i = 0; i < sources.Count; ++i)
        {
            var label = sources[i].Label.ToLowerInvariant();
            var score = 0;
            if (BodyMods.In(label).Any(bodies.Contains))
                score += 2;
            var size = SizeOf(label);
            if (size.Length > 0 && texts.Any(t => SizeOf(t) == size))
                score += 1;
            if (score > bestScore)
            {
                bestScore = score;
                best      = i;
            }
        }

        return best;
    }

    /// <summary> The size a text names ("rue l" → "l", "rueL" → "l", "medium" → "m"), else "". </summary>
    public static string SizeOf(string text)
    {
        foreach (var w in System.Text.RegularExpressions.Regex.Split(text.ToLowerInvariant(), "[^a-z0-9]+"))
        {
            switch (w)
            {
                case "s" or "small": return "s";
                case "m" or "medium": return "m";
                case "l" or "large": return "l";
                case "xl": return "xl";
            }

            if (BodyMods.Of(w) is not null)
                foreach (var s in new[] { "xl", "s", "m", "l" })
                    if (w.EndsWith(s, StringComparison.Ordinal) && BodyMods.Of(w[..^s.Length]) is not null)
                        return s;
        }

        return string.Empty;
    }

    /// <summary> The four slots of a body mod with a size's options, as models. </summary>
    private static List<ModelData> ReadSource(FitBodySource from, int race, CancellationToken stop)
    {
        var list = new List<ModelData>();
        using var source = ModSource.Open(from.ModFolder);
        if (source is null)
            return list;
        var def   = ModDefinition.Read(source);
        if (from.Options.Count > 0)
            def = def.WithSettings(from.Options);
        var files = new ModFiles(def);
        foreach (var (s, _) in BodySlots)
        {
            stop.ThrowIfCancellationRequested();
            if (files.Local(BodyPath(race, s)) is { } local && source.Read(local, MaxModelBytes) is { } bytes
             && MdlReader.TryRead(bytes, out _) is { } m)
                list.Add(m);
        }

        return list;
    }
}
