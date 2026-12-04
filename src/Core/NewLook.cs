namespace ModCloset2.Core;

// "New look": the closet walks the user through a character from the skin out, step by step: hair, body, skin, face,
// makeup, ears, tail and nails, then the clothes for the slots that are still empty. It is one long try: every pick shows on the character at once, nothing is kept until
// Finish, and Cancel puts everything back. Each step shows one shelf of the closet (the session selects it), so the
// cards, the filters and the options panel are the closet's own. Skin and makeup stack: several can be on at once, in
// an order the user sets (the top one wins where two change the same thing). Threading and texts as in Session.cs.

/// <summary> Ids of the steps. </summary>
public static class NewLookSteps
{
    public const string Basics = "basics";
    public const string Body   = "body";
    public const string Skin   = "skin";
    public const string Sculpt = "sculpt";
    public const string Makeup = "makeup";
    public const string Extras = "extras";
    public const string Clothes = "clothes";
    public const string Finish = "finish";
}

/// <summary> One step of the new look, as the rail of steps shows it. </summary>
public sealed class NewLookStep
{
    public string Id { get; init; } = string.Empty;

    /// <summary> "Body", "Skin", "Finish". </summary>
    public string Name { get; init; } = string.Empty;

    /// <summary> One sentence under the step's heading: what to pick here. </summary>
    public string Hint { get; init; } = string.Empty;

    /// <summary> Icon key (a shelf's icon). </summary>
    public string Icon { get; init; } = string.Empty;

    /// <summary> The shelves this step picks from (one, or several with a switch above the cards); empty for Finish. </summary>
    public IReadOnlyList<PieceDef> Shelves { get; init; } = Array.Empty<PieceDef>();

    /// <summary> Of <see cref="Shelves"/>, those with nothing on yet (Clothes: the gear slots that are still empty). </summary>
    public IReadOnlyCollection<string> EmptyShelves { get; init; } = Array.Empty<string>();

    /// <summary> Several things can be on at once here, in an order (skin, makeup). </summary>
    public bool Stacks { get; init; }

    /// <summary> None of its shelves holds a mod: the step is shown, quiet, and skipped by Next. </summary>
    public bool Empty { get; init; }

    /// <summary> What the look has here now: a name, "3 layers", or "" for nothing. </summary>
    public string Chosen { get; init; } = string.Empty;

    /// <summary> Picture of what the look has here (null: none). </summary>
    public string? Picture { get; init; }

    /// <summary> The user picked something in this step (it differs from the character as it was). </summary>
    public bool Changed { get; init; }
}

/// <summary> One thing that is on (or picked) on a stacking shelf, for the list of layers. </summary>
public sealed class NewLookLayer
{
    public PartKey Key { get; init; }
    public string Name { get; init; } = string.Empty;
    public string? Picture { get; init; }
    public string Icon { get; init; } = string.Empty;

    /// <summary> It was on already and nothing about it was changed (not part of the try). </summary>
    public bool Kept { get; init; }

    /// <summary> It comes off with Finish (shown struck out, with a way back). </summary>
    public bool ComingOff { get; init; }

    public bool CanRaise { get; init; }
    public bool CanLower { get; init; }
}

/// <summary> One line of the Finish page: a step, and what the look has there. </summary>
public sealed class NewLookLine
{
    /// <summary> The step it belongs to (index into <see cref="INewLook.Steps"/>). </summary>
    public int Step { get; init; }

    /// <summary> "Skin", "Tails". </summary>
    public string Place { get; init; } = string.Empty;
    public string Name { get; init; } = string.Empty;
    public string? Picture { get; init; }
    public string Icon { get; init; } = string.Empty;

    /// <summary> "new", "comes off", "" for what stays as it is. </summary>
    public string Note { get; init; } = string.Empty;

    /// <summary> It comes off with Finish. </summary>
    public bool ComingOff { get; init; }

    /// <summary> It is part of what Finish changes. </summary>
    public bool Changed { get; init; }
}

public interface INewLook
{
    /// <summary> A new look is being made: the faces show the steps instead of the shelves. </summary>
    bool Active { get; }

    /// <summary> Starts a new look from the character as it is (what is being tried on is put back first). </summary>
    void Start();

    /// <summary> Ends it; the character is as before. </summary>
    void Cancel();

    /// <summary> Keeps everything picked, as one undo step, and ends it. </summary>
    void Finish();

    /// <summary> The steps in order. A new list whenever something about them changed. </summary>
    IReadOnlyList<NewLookStep> Steps { get; }

    /// <summary> The step shown (index into <see cref="Steps"/>). </summary>
    int Step { get; }
    void Go(int step);

    /// <summary> The shelf whose cards the step shows now (the session's selected shelf); "" on Finish. </summary>
    string Shelf { get; }

    /// <summary> Shows another shelf of the step (Extras: ears, tails, nails). </summary>
    void Show(string shelf);

    /// <summary> Who the look is for: "Miqo'te, female"; "" when not known. </summary>
    string Who { get; }

    /// <summary> What is on the shown shelf of a stacking step, the top one first; empty otherwise. </summary>
    IReadOnlyList<NewLookLayer> Layers { get; }

    /// <summary> Moves a layer one up (it then wins over the one it passes) or one down. </summary>
    void Raise(PartKey layer);
    void Lower(PartKey layer);

    /// <summary> Takes a layer out of the look (one that was on comes off with Finish). </summary>
    void Remove(PartKey layer);

    /// <summary> A layer that was to come off stays after all. </summary>
    void Restore(PartKey layer);

    /// <summary> Everything the look has, step by step, for the Finish page. </summary>
    IReadOnlyList<NewLookLine> Summary { get; }

    /// <summary> Something was picked: Finish has something to keep. </summary>
    bool HasChanges { get; }

    /// <summary> The look's name (its design's): the closet's proposal until the user types one. </summary>
    string Name { get; set; }

    /// <summary>
    /// Finish also saves the look as a Glamourer design that turns its own mods on and every other body, skin, face and
    /// makeup mod off. On unless the user turned it off; never on while <see cref="DesignProblem"/> says why not.
    /// </summary>
    bool AsDesign { get; set; }

    /// <summary> Why no design can be made (Glamourer is not running …), "" when one can. </summary>
    string DesignProblem { get; }

    /// <summary> One or two sentences for the Finish page: what Finish does with the design. </summary>
    string DesignNote { get; }

    /// <summary> Finish has something to do: a name, and something picked or a design to save. </summary>
    bool CanFinish { get; }
}
