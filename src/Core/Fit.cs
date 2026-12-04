using System.Numerics;

namespace ModCloset2.Core;

// The fit check (docs/plans: "Clothes porting, clipping and hole fixing plan", phase 1): how a piece of clothing sits on
// the body the player wears, read from the files alone. Nothing is put on the character and no file is written.

/// <summary> What kind of problem a place has. </summary>
public enum FitProblemKind : byte
{
    /// <summary> Your body pokes out through the piece where the piece should cover it (the body of a slot beside it). </summary>
    BodyShowsThrough,

    /// <summary> Neither the piece nor its own skin covers part of the body it should: you see through to nothing there. </summary>
    Gap,

    /// <summary> The piece's edge stands off your body where it meets another slot (neck, wrists, waist, ankles). </summary>
    SeamGap,
}

/// <summary> One problem in one region of the body. </summary>
/// <param name="Points"> How many points of the surface have it (a rough size). </param>
/// <param name="SizeMm"> How deep it pokes out, or how wide the gap is, at its worst (millimetres). </param>
/// <param name="Where"> Some of the places (game model space, metres), for marks on a picture or in Blender. </param>
public sealed record FitProblem(FitProblemKind Kind, BodyRegions Region, int Points, float SizeMm, IReadOnlyList<Vector3> Where);

/// <summary> The fit check's answer for one piece. </summary>
public sealed class FitReport
{
    /// <summary> Why there is no answer: one translated-later sentence from a fixed set ("" when there is one). </summary>
    public string Problem { get; init; } = string.Empty;

    /// <summary> More about it, for the log: may name files. Never shown. </summary>
    public string Detail { get; init; } = string.Empty;

    /// <summary> The model that was checked, and its race code. </summary>
    public string ModelGamePath { get; init; } = string.Empty;
    public int Race { get; init; }

    /// <summary> The body checked against was the game's own (no body mod was found for the race), not a mod's. </summary>
    public bool GameBody { get; init; }

    /// <summary> The body mod the checked body came from ("" when unknown or the game's). </summary>
    public string BodyMod { get; init; } = string.Empty;

    /// <summary> The body mods the piece is made for, as its names say (empty: none named). </summary>
    public IReadOnlyList<string> MadeFor { get; init; } = Array.Empty<string>();

    public IReadOnlyList<FitProblem> Problems { get; init; } = Array.Empty<FitProblem>();

    /// <summary> Points of the piece and of the body that were looked at. </summary>
    public int PiecePoints { get; init; }
    public int BodyPoints { get; init; }

    public double Milliseconds { get; init; }

    public bool Checked
        => Problem.Length == 0;

    public static FitReport Refused(string problem, string detail = "")
        => new() { Problem = problem, Detail = detail };
}

/// <summary> One piece to check. </summary>
public sealed class FitAsk
{
    /// <summary> Full path of the mod's folder. </summary>
    public string ModFolder { get; init; } = string.Empty;
    public Socket Socket { get; init; }

    /// <summary> The player's model race code (201 for a Midlander woman); 0 when unknown. </summary>
    public int Race { get; init; }

    /// <summary> The options the piece is worn with (group → options); null: the mod's defaults. </summary>
    public IReadOnlyDictionary<string, List<string>>? Options { get; init; }

    /// <summary>
    /// The body the player wears: the file the player's collection uses for a game path (the bare body's models,
    /// "chara/equipment/e0000/model/c0201e0000_top.mdl"), read whole, with the name of the mod it comes from ("" for the
    /// game's own). Null when nothing can be read. Called on the checker's thread; must be safe there.
    /// </summary>
    public Func<string, (byte[] Bytes, string Mod)?>? Body { get; init; }
}

/// <summary>
/// Checks how pieces fit. Pure: it only reads the mod's files and the body it is handed. A call takes up to a second
/// on a large model: never on the frame. One call at a time. Never throws.
/// </summary>
public interface IFitChecker
{
    /// <summary> Goes up whenever answers would come out different; answers under another number are made again. </summary>
    int Version { get; }

    /// <summary> Whether pieces of this socket can be checked at all. </summary>
    bool Takes(Socket socket)
        => socket is Socket.Body or Socket.Hands or Socket.Legs or Socket.Feet;

    FitReport Check(FitAsk ask, CancellationToken stop);
}

/// <summary> Where the fit check of a piece stands. </summary>
public enum FitState : byte
{
    /// <summary> This piece cannot be checked (not clothing of the four body slots, or no checker). </summary>
    None,
    Checking,
    Done,
}

/// <summary> What a face shows about how a piece fits: the state and, when done, the answer. </summary>
public readonly record struct FitView(FitState State, FitReport? Report)
{
    public static readonly FitView None = new(FitState.None, null);
}
