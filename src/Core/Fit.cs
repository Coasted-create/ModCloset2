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

    /// <summary>
    /// Your body pokes through cloth that hangs from the game's physics bones (a skirt, a coat tail): as you move, the
    /// game's physics usually pushes it off, so this is a warning, not a fault.
    /// </summary>
    LooseShowsThrough,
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

    /// <summary>
    /// The bodies the piece could be ported from (plan phase 3): each size of each body mod installed for the piece's race
    /// ("Rue M"), as the body mods' options make them. Empty when there are none.
    /// </summary>
    public IReadOnlyList<FitBodySource> Sources { get; init; } = Array.Empty<FitBodySource>();

    /// <summary> The source the piece is most likely made for, as its names say (an index into <see cref="Sources"/>), or -1. </summary>
    public int Guess { get; init; } = -1;

    /// <summary> Checked in the pose the character stood in (not the standing pose the model is made in). </summary>
    public bool Posed { get; init; }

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

    /// <summary>
    /// The pose to check in (plan phase 5): a skin matrix per bone name, from the pose as made to the pose now (row
    /// vectors). Null: the standing pose the model is made in.
    /// </summary>
    public IReadOnlyDictionary<string, Matrix4x4>? Pose { get; init; }

    /// <summary> How strict the check is: below 0 relaxed, 0 normal, above 0 strict. </summary>
    public int Strictness { get; init; }

    /// <summary> Installed body mods (name, full folder path) the piece could be ported from. Empty: none offered. </summary>
    public IReadOnlyList<(string Name, string Folder)> BodyMods { get; init; } = Array.Empty<(string, string)>();

    /// <summary>
    /// Installed clothing mods that may offer a piece for two body sizes (options naming sizes): hand-made ports a port
    /// learns from. Empty: none.
    /// </summary>
    public IReadOnlyList<(string Name, string Folder)> PortExamples { get; init; } = Array.Empty<(string, string)>();
}

/// <summary> One body a piece can be ported from: a body mod with the options that make one of its sizes. </summary>
/// <param name="Label"> For the user ("Rue M", "TBSE"). </param>
public sealed record FitBodySource(string Label, string ModFolder, IReadOnlyDictionary<string, List<string>> Options);

/// <summary> What the fit check can change in a piece's model. </summary>
public enum FitChangeKind : byte
{
    /// <summary> Push the piece out where the body shows through and pull seams that stand off onto the body (phase 2). </summary>
    Fix,

    /// <summary> Move the piece from the body it was made for to the body you wear, then fix what is left (phase 3). </summary>
    Port,

    /// <summary> The piece as it came back from Blender (phase 4). </summary>
    Blender,

    /// <summary> Small holes over gaps closed with new triangles (phase 6). </summary>
    Fill,

    /// <summary> All that can be done at once: ported (when a body to port from is given), fixed, holes filled. </summary>
    Auto,
}

/// <summary> A changed model of a piece, not yet written anywhere, and how it fits after the change. </summary>
public sealed class FitChange
{
    /// <summary> Why there is none: one translated-later sentence ("" when there is one). </summary>
    public string Problem { get; init; } = string.Empty;
    public string Detail { get; init; } = string.Empty;

    public FitChangeKind Kind { get; init; }

    /// <summary> <see cref="FitChangeKind.Port"/>: the body it was ported from ("Rue M"). </summary>
    public string From { get; init; } = string.Empty;

    /// <summary> The model's path in the mod's folder, and the changed file. </summary>
    public string Local { get; init; } = string.Empty;
    public byte[] Bytes { get; init; } = Array.Empty<byte>();

    /// <summary> How far the piece moved at most (millimetres), and how many of its points moved more than half a millimetre. </summary>
    public float MostMm { get; init; }
    public int Moved { get; init; }

    /// <summary> <see cref="FitChangeKind.Blender"/>: faces deleted there (taken out), and new faces made there (not brought back). </summary>
    public int Dropped { get; init; }
    public int Added { get; init; }

    /// <summary> <see cref="FitChangeKind.Fill"/>: holes closed, and the triangles that close them. </summary>
    public int Holes { get; init; }

    /// <summary> A port: the mods whose hand-made ports between the same two sizes it learned from. </summary>
    public IReadOnlyList<string> LearnedFrom { get; init; } = Array.Empty<string>();
    public int Filled { get; init; }

    /// <summary> The check of the changed model on the body you wear. </summary>
    public FitReport After { get; init; } = new();

    public bool Done
        => Problem.Length == 0;

    public static FitChange Refused(string problem, string detail = "")
        => new() { Problem = problem, Detail = detail };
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

    /// <summary> Works out a changed model of the piece (nothing is written). <paramref name="from"/> for a port. Never throws. </summary>
    FitChange Change(FitAsk ask, FitChangeKind kind, FitBodySource? from, CancellationToken stop)
        => FitChange.Refused("This change is not available.");

    /// <summary>
    /// Writes the work folder for Blender (it must exist): the piece's model as worn now, it and the body beside it as
    /// meshes, and the add-on. Returns "" or why it cannot (one translated-later sentence). Never throws.
    /// </summary>
    string ToBlender(FitAsk ask, string folder, string title, CancellationToken stop)
        => "This change is not available.";

    /// <summary> The piece as it came back from Blender into the work folder, checked on the body you wear. Never throws. </summary>
    FitChange FromBlender(FitAsk ask, string folder, CancellationToken stop)
        => FitChange.Refused("This change is not available.");

    /// <summary>
    /// A PNG picture of the piece on the body you wear (in <see cref="FitAsk.Pose"/> if set), turned
    /// <paramref name="yawDegrees"/> about the up axis, coloured by clipping. Null when it cannot be drawn. Never throws.
    /// </summary>
    byte[]? Preview(FitAsk ask, float yawDegrees, int width, int height, CancellationToken stop)
        => null;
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
    /// <summary> A change being worked out or done for the piece (null: none asked for). </summary>
    public FitChangeView? Change { get; init; }

    /// <summary> The check in the pose you stood in when you asked for it (null: not asked, or still checking: see <see cref="PoseChecking"/>). </summary>
    public FitReport? InPose { get; init; }
    public bool PoseChecking { get; init; }

    /// <summary> How strict the check is for the body you wear: -1 relaxed, 0 normal, 1 strict. </summary>
    public int Strictness { get; init; }

    /// <summary> The checks in the standard poses (null: not asked, or still checking: see <see cref="PosesChecking"/>). </summary>
    public IReadOnlyList<FitPoseResult>? InPoses { get; init; }
    public bool PosesChecking { get; init; }

    /// <summary> The 3D view of the piece on your body: a PNG file, or "" before the first picture; null when not asked. </summary>
    public string? Preview { get; init; }
    /// <summary> A (new or turned) picture of the 3D view is being drawn. </summary>
    public bool PreviewDrawing { get; init; }
    /// <summary> The last picture of the 3D view could not be drawn. </summary>
    public bool PreviewFailed { get; init; }
    /// <summary> How far the 3D view is turned (degrees about the up axis). </summary>
    public float PreviewYaw { get; init; }

    /// <summary> Copies of the piece saved with a changed fit, newest first. </summary>
    public IReadOnlyList<FitHistoryEntry> History { get; init; } = Array.Empty<FitHistoryEntry>();

    /// <summary> The piece is open in Blender, or being opened (null: it is not). </summary>
    public FitBlenderView? Blender { get; init; }

    public static readonly FitView None = new(FitState.None, null);
}

/// <summary> A change of a piece's model the user asked for: working, or done (then it can be saved as a new mod). </summary>
public sealed record FitChangeView(FitChangeKind Kind, string From, bool Working, FitChange? Result, bool Saving);

/// <summary> A piece sent to Blender: being opened, open (waiting for it to come back), or why it could not be opened. </summary>
public sealed record FitBlenderView(bool Opening, string Problem);

/// <summary> A copy of a piece saved with a changed fit. <paramref name="Part"/>: its piece in the library (null when it is gone). </summary>
public sealed record FitHistoryEntry(string Name, FitChangeKind Kind, string From, DateTime MadeUtc, PartKey? Part);

/// <summary> How a checked piece fits, for a mark on its card. </summary>
public enum FitBadge : byte
{
    /// <summary> Not checked (or it cannot be). </summary>
    None,
    Fits,

    /// <summary> Small problems: a little clipping, a seam a little off. </summary>
    Minor,

    /// <summary> Made for another body, holes, or clearly clipping. </summary>
    Broken,
}

/// <summary> "Make this look work" (or a batch port): how far it is, and a line per piece. </summary>
public sealed record FitLookView(bool Done, bool PortOnly, int At, int Of, IReadOnlyList<FitLookLine> Lines);

/// <summary> What was done to one piece; <paramref name="HandWork"/>: it still needs fixing by hand. </summary>
public sealed record FitLookLine(string Piece, string Text, bool HandWork);

/// <summary> The check in one standard pose ("Sitting", English: translated when shown; "" when the pose could not be made). </summary>
public sealed record FitPoseResult(string Pose, FitReport Report);
