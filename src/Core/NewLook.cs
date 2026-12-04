namespace ModCloset2.Core;

// "New look": the closet walks the user through a character from the skin out, step by step: hair, body, skin, face,
// makeup, ears, tail and nails, then the clothes for the slots that are still empty. It is one long try: every pick shows on the character at once, nothing is kept until
// Finish, and Cancel puts everything back. Each step shows one shelf of the closet (the session selects it), so the
// cards, the filters and the options panel are the closet's own. Skin and makeup stack: several can be on at once, in
// an order the user sets (the top one wins where two change the same thing). Threading and texts as in Session.cs.

/// <summary> Ids of the steps. </summary>
public static class NewLookSteps
{
    public const string Looks  = "looks";
    public const string Basics = "basics";
    public const string Hair   = "hair";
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

    /// <summary> What the character had here when the walk began ("" for nothing), and its picture: shown beside what it has now. </summary>
    public string Before { get; init; } = string.Empty;
    public string? BeforePicture { get; init; }
}

/// <summary> Something about the look that will not come out as hoped (a skin made for another body), said while picking. </summary>
public sealed class NewLookWarning
{
    /// <summary> One sentence. </summary>
    public string Text { get; init; } = string.Empty;

    /// <summary> The step it is about (index into <see cref="INewLook.Steps"/>). </summary>
    public int Step { get; init; }

    /// <summary> The thing it is about. </summary>
    public PartKey Part { get; init; }

    /// <summary> The body the thing can be ported to ("Rue"), "" when the closet cannot do that. </summary>
    public string PortTo { get; init; } = string.Empty;
}

/// <summary> A look saved before, or a draft of one, as the "My looks" step shows it. </summary>
public sealed class NewLookSaved
{
    /// <summary> Names it for the commands ("look:Name", "draft:Name"). </summary>
    public string Id { get; init; } = string.Empty;
    public string Name { get; init; } = string.Empty;

    /// <summary> A draft: a look that was not finished. </summary>
    public bool Draft { get; init; }

    /// <summary> What it has, short: "Rue Body · 2 skins · Doll Sculpt · 3 makeups". </summary>
    public string Text { get; init; } = string.Empty;
    public string? Picture { get; init; }

    /// <summary> Mods it names that the library does not have (a look that came from someone else). </summary>
    public IReadOnlyList<string> Missing { get; init; } = Array.Empty<string>();

    /// <summary> It has a Glamourer design, so it can be put on with one click. </summary>
    public bool CanWear { get; init; }

    /// <summary> The jobs (abbreviations) and seasons (0 spring … 3 winter) it is put on by itself for. </summary>
    public IReadOnlyList<string> Jobs { get; init; } = Array.Empty<string>();
    public IReadOnlyList<int> Seasons { get; init; } = Array.Empty<int>();

    /// <summary> "Worn by itself as WHM, in winter", "" when never. </summary>
    public string When { get; init; } = string.Empty;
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

/// <summary> How a row of the Basics is set. </summary>
public enum BasicsKind : byte
{
    /// <summary> One of a few named choices, all shown (gender, clan). </summary>
    Chips,

    /// <summary> One of the values the game offers, stepped through (face, eyebrows, nose …). </summary>
    Steps,

    /// <summary> From 0 to 100 (height, bust …). </summary>
    Percent,

    /// <summary> Several things, each on or off by itself (facial features); every option names its own key. </summary>
    Ticks,
}

/// <summary> One choice of a chips row. </summary>
public sealed class BasicsOption
{
    public int Value { get; init; }
    public string Name { get; init; } = string.Empty;

    /// <summary> Ticks: the key this one sets, and whether it is on. </summary>
    public string Key { get; init; } = string.Empty;
    public bool On { get; init; }
}

/// <summary> One of the character's own numbers, as the Basics step shows it. </summary>
public sealed class BasicsRow
{
    /// <summary> Glamourer's customize key ("Gender", "Clan", "Face", "Height" …). </summary>
    public string Key { get; init; } = string.Empty;
    public string Name { get; init; } = string.Empty;
    public BasicsKind Kind { get; init; }
    public int Value { get; init; }

    /// <summary> Steps: "3 of 6"; Percent: "50 %". </summary>
    public string Text { get; init; } = string.Empty;

    /// <summary> Chips: the choices. </summary>
    public IReadOnlyList<BasicsOption> Options { get; init; } = Array.Empty<BasicsOption>();

    /// <summary> It is not what the character had when the walk began. </summary>
    public bool Changed { get; init; }
}

/// <summary> Rows of the Basics that belong together ("Who", "Face", "Body"). </summary>
public sealed class BasicsGroup
{
    public string Name { get; init; } = string.Empty;
    public IReadOnlyList<BasicsRow> Rows { get; init; } = Array.Empty<BasicsRow>();
}

/// <summary> One of the character's own colours (skin, hair, eyes, lips), as the Basics step shows it. </summary>
public sealed class BasicsColour
{
    /// <summary> "skin", "hair", "highlights", "eyeLeft", "eyeRight", "lips". </summary>
    public string Key { get; init; } = string.Empty;
    public string Name { get; init; } = string.Empty;
    public uint Rgb { get; init; }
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

    // ---- the Basics: the character's own numbers and colours (through Glamourer) ----

    /// <summary> Why the Basics cannot be changed (Glamourer is not running …), "" when they can. </summary>
    string BasicsProblem { get; }

    /// <summary> The character's numbers in groups; empty when they are not known. A new list whenever something changed. </summary>
    IReadOnlyList<BasicsGroup> Basics { get; }

    IReadOnlyList<BasicsColour> BasicsColours { get; }

    /// <summary> A change is on its way to the character (what is tried on is taken off for a moment and put on again). </summary>
    bool BasicsBusy { get; }

    /// <summary>
    /// Sets one number. A new gender or clan takes off everything picked so far (mods are made for one of them) and moves
    /// what the new one does not offer (a face, a tail) to its first.
    /// </summary>
    void SetBasic(string key, int value);

    /// <summary> The next or the one before (Steps, around the ends), or 5 more or less (Percent). </summary>
    void StepBasic(string key, int direction);
    void SetBasicColour(string key, uint rgb);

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

    // ---- what will not come out as hoped ----

    /// <summary> What does not go together in the look as it is now (a skin for another body, a layer that is covered whole). </summary>
    IReadOnlyList<NewLookWarning> Warnings { get; }

    /// <summary> Ports the thing a warning is about to the look's body (only where its <see cref="NewLookWarning.PortTo"/> says so). </summary>
    void Port(NewLookWarning warning);

    // ---- before and after ----

    /// <summary> The character shows as it was before the walk (everything picked is off for the moment). </summary>
    bool Comparing { get; }

    /// <summary> Something was picked, so there is a "before" to show. </summary>
    bool CanCompare { get; }

    /// <summary> Shows the character as before (true) or with the new look again (false). </summary>
    void Compare(bool before);

    // ---- looks saved before, and drafts ----

    /// <summary> The drafts, then the saved looks (the newest first). A new list whenever something changed. </summary>
    IReadOnlyList<NewLookSaved> Saved { get; }

    /// <summary>
    /// Starts the walk from a draft or a saved look: everything it has is picked. A saved look keeps its name (Finish
    /// then changes it), or gets a new one (<paramref name="asCopy"/>: a second look made from the first).
    /// </summary>
    void Open(string id, bool asCopy);

    /// <summary> Puts a saved look on through its Glamourer design (the walk ends; what was picked is put back). </summary>
    void Wear(string id);

    /// <summary> Forgets a draft, or a saved look and its Glamourer design. </summary>
    void Forget(string id);

    /// <summary> Something was picked that a draft could keep. </summary>
    bool CanSaveDraft { get; }

    /// <summary> Keeps what was picked so far as a draft and ends the walk; the character is as before. </summary>
    void SaveDraft();

    /// <summary> Writes a saved look as a look pack (a small file that names its mods) and puts its text on the clipboard. </summary>
    void Share(string id);

    /// <summary> Reads a look pack from the clipboard and saves it as a look (the mods it names must be in the library). </summary>
    void Import();

    /// <summary> The jobs a look can be worn for by itself: abbreviation and name; empty when the game does not say. </summary>
    IReadOnlyList<(string Abbreviation, string Name)> Jobs { get; }

    /// <summary> A saved look is put on by itself when this job is taken up (or not any more). </summary>
    void SetJob(string id, string job, bool on);

    /// <summary> A saved look is put on by itself in this season (0 spring, 1 summer, 2 autumn, 3 winter), or not any more. </summary>
    void SetSeason(string id, int season, bool on);

    // ---- clothes for the empty slots, proposed ----

    /// <summary> The Clothes step has empty slots and clothes to fill them with. </summary>
    bool CanSuggest { get; }

    /// <summary> Fills every empty slot with the clothes that go best with what is on (again: the next best). </summary>
    void Suggest();
}
