using System.Diagnostics;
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
        => 1;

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

    private FitReport CheckUnsafe(FitAsk ask, CancellationToken stop, Stopwatch watch)
    {
        var suffix = BodySlots.FirstOrDefault(s => s.Socket == ask.Socket).Suffix;
        if (suffix is null)
            return FitReport.Refused("Only tops, gloves, legs and shoes can be checked.");
        if (ask.Body is null)
            return FitReport.Refused("Your body could not be read.");

        using var source = ModSource.Open(ask.ModFolder);
        if (source is null)
            return FitReport.Refused("The mod could not be opened.", ask.ModFolder);

        var def = ModDefinition.Read(source);
        if (ask.Options is { Count: > 0 })
            def = def.WithSettings(ask.Options);
        var files  = new ModFiles(def);
        var choice = ModelChoice.Choose(files, ask.Socket, ask.Race);
        if (choice is null)
            return FitReport.Refused("The piece has no model of its own to check.");
        if (!choice.Value.GamePath.EndsWith($"_{suffix}.mdl", StringComparison.Ordinal))
            return FitReport.Refused("The piece is worn through another slot; only its own slot can be checked.", choice.Value.GamePath);

        var local = files.Local(choice.Value.GamePath);
        var bytes = local is null ? null : source.Read(local, MaxModelBytes);
        if (bytes is null)
            return FitReport.Refused("The piece's model could not be read.", choice.Value.GamePath);
        var model = MdlReader.TryRead(bytes, out var why);
        if (model is null)
            return FitReport.Refused("The piece's model is damaged.", why);
        stop.ThrowIfCancellationRequested();

        var race = choice.Value.Race > 0 ? choice.Value.Race : ask.Race;
        if (race <= 0)
            return FitReport.Refused("The piece is not made for a race the check knows.");

        // the body the player wears for the piece's race: the piece's own slot says where it must cover, the slots
        // beside it are what is drawn next to it
        var own     = new List<ModelData>();
        var others  = new List<ModelData>();
        var mods    = new List<string>();
        foreach (var (s, _) in BodySlots)
        {
            if (ask.Body(BodyPath(race, s)) is not { } body)
                continue;
            if (MdlReader.TryRead(body.Bytes, out _) is not { } bm)
                continue;
            (s == suffix ? own : others).Add(bm);
            mods.Add(body.Mod);
        }

        if (own.Count == 0)
            return FitReport.Refused("Your body has no model for this slot to check against.", BodyPath(race, suffix));
        stop.ThrowIfCancellationRequested();

        var piece     = FitMesh.From(model, race);
        var ownBody   = FitMesh.From(own, race);
        var otherBody = FitMesh.From(others, race);
        var problems  = FitScan.Run(piece, ownBody, otherBody, FitTuning.Default, stop);
        var bodyMod   = mods.Where(m => m.Length > 0).GroupBy(m => m).OrderByDescending(g => g.Count()).Select(g => g.Key).FirstOrDefault() ?? string.Empty;

        return new FitReport
        {
            ModelGamePath = choice.Value.GamePath,
            Race          = race,
            GameBody      = bodyMod.Length == 0,
            BodyMod       = bodyMod,
            MadeFor       = BodyMods.InAll(ModelChoice.TextsOf(def)),
            Problems      = problems,
            PiecePoints   = piece.Positions.Length,
            BodyPoints    = ownBody.Positions.Length + otherBody.Positions.Length,
            Milliseconds  = watch.Elapsed.TotalMilliseconds,
        };
    }
}
