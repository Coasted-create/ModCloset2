using ModCloset2.Core;
using ModCloset2.Library;
using ModCloset2.Looks;

namespace ModCloset2.Closet;

// "New look" (src/Core/NewLook.cs): a guided walk over the body shelves, made of what the session already does. The new
// look IS the session's try: every pick is a tried part, Finish is Keep (one undo step) and Cancel is Put back. What the
// walk adds:
// - the steps, each showing one shelf (the session's selected shelf, so cards, filters and the options panel are the
//   closet's own);
// - stacking: on Skin and Makeup a tried part does not take the place of the one tried before it. The order of the tries
//   is the order of the layers: a later try goes on later, so higher in Penumbra (temporary priorities while trying, the
//   collection's at Keep, each kept just above the one before it);
// - a kept layer can be moved (it joins the try, so it is put on again in its new place) or taken off (a "nothing" try
//   of its own: the body step never offers that).

public sealed partial class ClosetSession
{
    private NewLookWalk? _newLookWalk;

    /// <summary> The new look (src/Core/NewLook.cs). </summary>
    public INewLook NewLook
        => _newLookWalk ??= new NewLookWalk(this);

    INewLook? IClosetSession.NewLook
        => NewLook;

    /// <summary> A new look is being made and this shelf stacks: a part tried there is added to the ones tried before. </summary>
    private bool StacksNow(PartKey part)
        => _newLookWalk is { Active: true } && Stacking(LayerOf(part));

    /// <summary> The shelves whose things lie over each other, several at once (skin textures, makeup). </summary>
    private static bool Stacking(string shelf)
        => shelf is Pieces.Skin or Pieces.Makeup;

    // ---- a new look as a Glamourer design ----
    //
    // A look made step by step is saved as a Glamourer design that turns its own mods on and every other body, skin, face
    // and makeup mod off: switching between two such designs swaps the whole body, and the collection stays as it is. The
    // design also holds the numbers the look's hair, face or tail show with, and the Basics the user changed. What each
    // design turns on is remembered (ClosetData.NewLooks), so its "off" list is made again when mods come or go.

    /// <summary> Glamourer's designs (the looks' own seam); null where there are none (the tests' sessions without it). </summary>
    public ILooksDesigns? Designs { get; set; }

    /// <summary> The name of the game's own item in a gear slot (Glamourer's order), null for an empty slot; unset: every slot counts as empty. </summary>
    public Func<int, string?>? GameItem { get; set; }

    /// <summary> The character's own numbers; null where Glamourer is not reached. </summary>
    public ICharacterBasics? Basics { get; set; }

    /// <summary> The shelves of which a look has its own: a design turns every other mod of them off. </summary>
    private static bool Exclusive(string shelf)
        => shelf is Pieces.Bodies or Pieces.Skin or Pieces.Face or Pieces.Makeup;

    /// <summary> What a Finish saves as a design once its Keep has run. </summary>
    private sealed record DesignPlan(string Name, IReadOnlyList<PartKey> Parts, IReadOnlyDictionary<string, int> Numbers,
        IReadOnlyDictionary<string, uint> Colours, Guid? Step = null);

    private DesignPlan? _designDue;

    /// <summary> The design the next Keep takes along (set around a Finish's Keep only). </summary>
    private DesignPlan? _designNext;

    private static string DesignNameOf(string name)
        => Loc.F("Closet · {0}", name);

    private string DesignProblem()
    {
        if (Designs is null)
            return Loc.T("Glamourer designs are not available here.");
        try
        {
            return Designs.Problem;
        }
        catch
        {
            return Loc.T("Glamourer did not answer.");
        }
    }

    /// <summary>
    /// The mods a design turns off beside what it turns on: every mod that is only body, skin, face or makeup (a mod that
    /// is also clothes stays), fits the character and is not hidden. Folder and name, sorted by folder.
    /// </summary>
    private List<(string Mod, string Name)> OthersOff(IReadOnlyCollection<string> on)
    {
        var off = new List<(string, string)>();
        foreach (var (mod, parts) in _byMod)
        {
            if (parts.Count == 0 || on.Contains(mod))
                continue;
            if (!parts.All(p => Exclusive(LayerOf(p.Key))) || !parts.Any(p => p.FitsMe))
                continue;
            off.Add((mod, parts[0].Name));
        }

        off.Sort((a, b) => string.Compare(a.Item1, b.Item1, StringComparison.OrdinalIgnoreCase));
        return off;
    }

    private string DesignText(SavedNewLook look, IReadOnlyList<(string Mod, string Name)> off)
    {
        var pieces = look.Mods.Where(m => m.Socket >= 0)
            .Select(m => new LookDesign.Piece((Socket)m.Socket, m.Item, m.Mod, m.Name, m.Options)).ToList();
        var mods = look.Mods.Select(m => new LookDesign.ModSetting(m.Mod, m.Name, true, m.Priority, m.Options))
            .Concat(off.Select(o => new LookDesign.ModSetting(o.Mod, o.Name, false, null, new Dictionary<string, List<string>>()))).ToList();
        return LookDesign.Json(DesignNameOf(look.Name), pieces, look.Colours, new Dictionary<string, bool>(), mods,
            look.Numbers.Count > 0 ? new LookDesign.Numbers(look.Numbers, look.Apply) : null);
    }

    /// <summary> Writes a saved look's design: in place when Glamourer can, else anew (the old one is taken away). False when not written. </summary>
    private bool WriteDesign(SavedNewLook look, IReadOnlyList<(string Mod, string Name)> off)
    {
        if (Designs is null)
            return false;
        var text = DesignText(look, off);
        if (look.DesignId != Guid.Empty && Designs.Update(look.DesignId, text) == true)
        {
            look.Off = off.Select(o => o.Mod).ToList();
            return true;
        }

        if (Designs.Put(DesignNameOf(look.Name), text, look.DesignId == Guid.Empty ? null : look.DesignId) is not { } id)
            return false;
        look.DesignId = id;
        look.Off      = off.Select(o => o.Mod).ToList();
        return true;
    }

    /// <summary> A finished look's Keep has run (or there was nothing to keep): its design is made from what is on now. </summary>
    private void MakeDesign(DesignPlan plan)
    {
        try
        {
            if (DesignProblem() is { Length: > 0 } problem)
            {
                SetStatus(problem, true);
                return;
            }

            var saved = new SavedNewLook { Name = plan.Name, Colours = new Dictionary<string, uint>(plan.Colours) };
            var now   = Basics?.Now();
            // who the design is for: Glamourer reads a face or a hairstyle against the clan written beside it
            if (now is not null)
                foreach (var key in new[] { "Race", "Gender", "Clan", "BodyType" })
                    if (now.TryGetValue(key, out var value))
                        saved.Numbers[key] = value;
            foreach (var (key, value) in plan.Numbers)
            {
                saved.Numbers[key] = now is not null && now.TryGetValue(key, out var have) ? have : value;
                saved.Apply.Add(key);
            }

            foreach (var key in plan.Parts)
            {
                if (!_byKey.TryGetValue(key, out var part) || saved.Mods.Any(m => m.Mod.Equals(key.Mod, StringComparison.OrdinalIgnoreCase)))
                    continue;
                var mod = new SavedLookMod
                {
                    Mod      = key.Mod,
                    Name     = part.Name,
                    Priority = _wardrobe.PriorityOf(key.Mod),
                    Options  = CurrentOptions(key.Mod).ToDictionary(kv => kv.Key, kv => kv.Value.ToList()),
                };
                if (!Pieces.IsBodyPiece(LayerOf(key)) && LookDesign.SlotOf(key.Socket) is not null && part.Versions.Count > 0)
                {
                    var version = _wardrobe.VersionShowing(key);
                    mod.Socket = (int)key.Socket;
                    mod.Item   = part.Versions[Math.Clamp(version, 0, part.Versions.Count - 1)].Id;
                }

                // the number its hair, face or tail shows with goes on with the design
                foreach (var (number, value) in part.Customize)
                {
                    saved.Numbers[number] = now is not null && now.TryGetValue(number, out var have) ? have : value;
                    if (!saved.Apply.Contains(number))
                        saved.Apply.Add(number);
                }

                saved.Mods.Add(mod);
            }

            // a look saved again under its name takes its design over
            var old = _data.NewLooks.FirstOrDefault(l => l.Name.Equals(plan.Name, StringComparison.CurrentCultureIgnoreCase));
            if (old is not null)
                saved.DesignId = old.DesignId;
            var off = OthersOff(saved.Mods.Select(m => m.Mod).ToHashSet(StringComparer.OrdinalIgnoreCase));
            if (!WriteDesign(saved, off))
            {
                SetStatus(DesignProblem() is { Length: > 0 } why ? why : Loc.T("Glamourer did not take the design."), true);
                return;
            }

            if (old is not null)
                _data.NewLooks.Remove(old);
            _data.NewLooks.Add(saved);
            _save();
            SetStatus(off.Count == 0 ? Loc.F("Saved as the Glamourer design “{0}”.", DesignNameOf(plan.Name))
                : Loc.F("Saved as the Glamourer design “{0}”. It turns {1} other body, skin, face and makeup mods off.", DesignNameOf(plan.Name), off.Count), false);
        }
        catch (Exception ex)
        {
            _log?.Invoke($"the new look's design could not be made: {ex}");
            SetStatus(Loc.T("Glamourer did not take the design."), true);
        }
    }

    private int _designsLibrary = -1;

    /// <summary>
    /// Once per frame: a finished look's design is made when its Keep has run, and when mods came or went, every saved
    /// look's design gets its "off" list anew (one design a frame; a design the user deleted in Glamourer is forgotten).
    /// </summary>
    private void TendDesigns()
    {
        if (_designDue is { } due)
        {
            // its Keep first: made when that has run and the game is done with it, dropped when it failed (the try is
            // back then, and Finish can be pressed again)
            var state = due.Step is { } step ? _wardrobe.Step(step) : StepState.Done;
            if (state == StepState.Pending || state == StepState.Done && _wardrobe.Busy)
                return;
            _designDue = null;
            if (state == StepState.Done)
                MakeDesign(due);
            return;
        }

        // as the session has placed the mods (while a face is open): never from a list of mods that is behind the library
        if (_data.NewLooks.Count == 0 || _libraryVersion == _designsLibrary || Designs is null)
            return;
        if (_libraryVersion != _library.Version || _membershipDirty || _libraryDirtyMods.Count > 0)
            return;
        var progress = _library.Progress;
        if (!progress.Ready || progress.Detecting || _wardrobe.Busy || _newLookWalk is { Active: true })
            return;
        try
        {
            if (Designs.Problem.Length > 0)
                return;
            foreach (var look in _data.NewLooks)
            {
                var off = OthersOff(look.Mods.Select(m => m.Mod).ToHashSet(StringComparer.OrdinalIgnoreCase));
                if (off.Select(o => o.Mod).SequenceEqual(look.Off, StringComparer.OrdinalIgnoreCase))
                    continue;
                if (look.DesignId != Guid.Empty && Designs.Update(look.DesignId, DesignText(look, off)) is { } done)
                {
                    if (done)
                        look.Off = off.Select(o => o.Mod).ToList();
                    else
                        _data.NewLooks.Remove(look);
                }
                else if (!WriteDesign(look, off))
                {
                    // Glamourer takes none now: asked again with the next change of the mods
                    _designsLibrary = _libraryVersion;
                    return;
                }

                _save();
                return; // the next one in the next frame
            }

            _designsLibrary = _libraryVersion;
        }
        catch (Exception ex)
        {
            _log?.Invoke($"the new looks' designs could not be refreshed: {ex}");
            _designsLibrary = _libraryVersion;
        }
    }

    private sealed class NewLookWalk(ClosetSession s) : INewLook
    {
        private static readonly (string Id, string Name, string Hint, string Icon, string[] Shelves)[] Plan =
        {
            (NewLookSteps.Basics, "Basics", "Pick the hair. Gender, clan and face are the ones your character has now.", Pieces.Hair, new[] { Pieces.Hair }),
            (NewLookSteps.Body, "Body", "Pick the body everything else is made for.", Pieces.Bodies, new[] { Pieces.Bodies }),
            (NewLookSteps.Skin, "Skin", "Pick one skin or several. The top one wins where two change the same place.", Pieces.Skin, new[] { Pieces.Skin }),
            (NewLookSteps.Sculpt, "Sculpt", "Pick the face.", Pieces.Face, new[] { Pieces.Face }),
            (NewLookSteps.Makeup, "Makeup", "Pick one makeup or several. The top one wins where two change the same place.", Pieces.Makeup, new[] { Pieces.Makeup }),
            (NewLookSteps.Extras, "Extras", "Ears, tail and nails, if you like.", Pieces.Tail, new[] { Pieces.Ears, Pieces.Tail, Pieces.Nails }),
            (NewLookSteps.Clothes, "Clothes", "Fill the slots that are still empty, from all your clothes and jewellery.", Pieces.Top,
                new[] { Pieces.Head, Pieces.Top, Pieces.Gloves, Pieces.Bottoms, Pieces.Legwear, Pieces.Shoes, Pieces.Earrings, Pieces.Necklace, Pieces.Bracelets, Pieces.Rings, Pieces.RingsLeft }),
            (NewLookSteps.Finish, "Finish", "This is your new look. Finish keeps it, Cancel puts everything back.", "ui.check", Array.Empty<string>()),
        };

        private int _step;
        private readonly Dictionary<string, string> _shown = new(StringComparer.Ordinal);
        private (string Selected, string Search, string Body, string Race)? _before;

        public bool Active { get; private set; }

        public int Step
            => _step;

        public void Start()
        {
            if (Active)
                return;
            s.Sync();
            // a try that is on is not part of the new look: the character as it was kept is where it starts
            if (s._tries.Count > 0 || s._colourTrying)
                s.PutBack();
            _before = (s._selected, s._search, s._bodyChip, s._raceChip);
            _name     = string.Empty;
            _named    = false;
            _noDesign = false;
            _shown.Clear();
            Active = true;
            _step  = -1;
            if (s._search.Length > 0)
                s.Search = string.Empty;
            Go(FirstOpen(0, 1));
        }

        public void Cancel()
        {
            if (!Active)
                return;
            End();
            s.PutBack();
            s.SetStatus(Loc.T("The new look was put back. Your character is as before."), false);
        }

        public void Finish()
        {
            if (!Active || !CanFinish)
                return;
            s.Sync();
            var any  = s._tries.Count > 0;
            var name = Name.Trim();
            var plan = AsDesign ? new DesignPlan(name, DesignParts(), new Dictionary<string, int>(), new Dictionary<string, uint>()) : null;
            End();
            if (any)
            {
                // the design is made from what is on once the Keep has run (not at all when it failed)
                s._designNext = plan;
                s.KeepNamed(name.Length > 0 ? name : Loc.T("New look"));
                s._designNext = null;
            }
            else if (plan is not null)
            {
                s._designDue = plan;
            }
            else
            {
                s.SetStatus(Loc.T("Nothing was changed."), false);
            }
        }

        // ---- the look's name, and its Glamourer design ----

        private string _name = string.Empty;
        private bool _named;
        private bool _noDesign;

        public string Name
        {
            get => _named ? _name : ProposedName();
            set
            {
                var name = value.Length > 60 ? value[..60] : value;
                if (_named && name == _name)
                    return;
                _name  = name;
                _named = true;
                s.Changed();
            }
        }

        /// <summary> "New look", "New look 2" …: the first one no saved look has. </summary>
        private string ProposedName()
        {
            var name = Loc.T("New look");
            for (var i = 2; s._data.NewLooks.Any(l => l.Name.Equals(name, StringComparison.CurrentCultureIgnoreCase)) && i < 1000; ++i)
                name = Loc.F("New look {0}", i);
            return name;
        }

        public bool AsDesign
        {
            get => !_noDesign && DesignProblem.Length == 0;
            set
            {
                if (_noDesign == !value)
                    return;
                _noDesign = !value;
                s.Changed();
            }
        }

        private (string Text, long Frame)? _problem;

        public string DesignProblem
        {
            get
            {
                // asked once a frame at most (the page asks several times while it draws)
                if (_problem is { } p && p.Frame == s._frame)
                    return p.Text;
                var text = s.DesignProblem();
                _problem = (text, s._frame);
                return text;
            }
        }

        public string DesignNote
        {
            get
            {
                if (DesignProblem is { Length: > 0 } problem)
                    return problem;
                if (!AsDesign)
                    return Loc.T("The look is only kept on your character, as Keep does in the closet.");
                s.Sync();
                var on  = DesignParts().Select(k => k.Mod).ToHashSet(StringComparer.OrdinalIgnoreCase);
                var off = s.OthersOff(on).Count;
                var replaces = s._data.NewLooks.Any(l => l.Name.Equals(Name.Trim(), StringComparison.CurrentCultureIgnoreCase));
                var text = off == 0
                    ? Loc.F("The design “{0}” turns this look's {1} mods on.", DesignNameOf(Name.Trim()), on.Count)
                    : Loc.F("The design “{0}” turns this look's {1} mods on and your {2} other body, skin, face and makeup mods off, so two looks never mix.",
                        DesignNameOf(Name.Trim()), on.Count, off);
                if (replaces)
                    text += " " + Loc.T("It takes the place of the design saved under this name before.");
                return text + " " + Loc.T("For Glamourer to switch the mods with a design, turn on “Always Apply Associated Mods” in Glamourer's settings.");
            }
        }

        public bool CanFinish
            => Active && Name.Trim().Length > 0 && (HasChanges || AsDesign && DesignParts().Count > 0);

        /// <summary>
        /// The parts the design turns on, the lowest layer first: everything the look has on the body shelves (what was on
        /// and stays, and what was picked), and of the clothes only what was picked in the walk.
        /// </summary>
        private List<PartKey> DesignParts()
        {
            var parts = new List<PartKey>();
            foreach (var plan in Plan)
                foreach (var shelf in plan.Shelves)
                {
                    var has = Has(shelf).Where(h => !h.ComingOff && (Pieces.IsBodyPiece(shelf) || !h.Kept)).Select(h => h.Part.Key).ToList();
                    has.Reverse();
                    parts.AddRange(has);
                }

            return parts;
        }

        /// <summary> Everything was put back from elsewhere (the window closed): the new look is over. </summary>
        public void Stopped()
        {
            if (Active)
                End();
        }

        /// <summary> The shelves show again, on the shelf and with the filters from before. </summary>
        private void End()
        {
            Active = false;
            if (_before is { } b)
            {
                s._bodyChip = b.Body;
                s._raceChip = b.Race;
                if (b.Selected.Length > 0 && b.Selected != s._selected)
                    s.Select(b.Selected);
            }

            _before = null;
            s.Changed();
        }

        // ---- steps ----

        private bool HasMods(string shelf)
            => s.ShelfParts(shelf).Count > 0;

        private bool IsEmpty(int step)
            => Plan[step].Shelves.Length > 0 && !Plan[step].Shelves.Any(HasMods);

        /// <summary> The first step from here (in this direction) that has something to pick; the last one is Finish. </summary>
        private int FirstOpen(int from, int direction)
        {
            for (var i = Math.Clamp(from, 0, Plan.Length - 1); i >= 0 && i < Plan.Length; i += direction)
                if (!IsEmpty(i))
                    return i;
            return direction > 0 ? Plan.Length - 1 : Math.Clamp(from, 0, Plan.Length - 1);
        }

        public void Go(int step)
        {
            if (!Active)
                return;
            step = Math.Clamp(step, 0, Plan.Length - 1);
            // a step with nothing to pick is passed over, onwards when going on and backwards when going back
            if (IsEmpty(step))
                step = FirstOpen(step, step >= _step ? 1 : -1);
            _step = step;
            var plan = Plan[step];
            if (plan.Shelves.Length == 0)
            {
                s.Changed();
                return;
            }

            // Clothes opens on the first slot that is still empty
            var empty = plan.Id == NewLookSteps.Clothes ? EmptyShelves() : null;
            var shelf = _shown.TryGetValue(plan.Id, out var last) && HasMods(last) ? last
                : empty is not null && plan.Shelves.FirstOrDefault(sh => empty.Contains(sh) && HasMods(sh)) is { } open ? open
                : plan.Shelves.FirstOrDefault(HasMods) ?? plan.Shelves[0];
            ShowShelf(plan.Id, shelf);
        }

        public string Shelf
            => Active && _step >= 0 && Plan[_step].Shelves.Length > 0 ? s._selected : string.Empty;

        public void Show(string shelf)
        {
            if (!Active || _step < 0 || !Plan[_step].Shelves.Contains(shelf))
                return;
            ShowShelf(Plan[_step].Id, shelf);
        }

        private void ShowShelf(string step, string shelf)
        {
            _shown[step] = shelf;
            if (s._search.Length > 0)
                s.Search = string.Empty;
            // skins made for the body the look has come first: the body filter is set to it (it lets go by itself when no
            // skin names that body, and the user can clear it like any filter)
            s._bodyChip = shelf == Pieces.Skin ? BodyName() : string.Empty;
            if (shelf != s._selected)
                s.Select(shelf);
            else
                s.Changed();
        }

        /// <summary> The body mod the look has now ("Rue"), as the body filter names it; "" when not known. </summary>
        private string BodyName()
        {
            var body = Has(Pieces.Bodies).FirstOrDefault(h => !h.ComingOff).Part;
            if (body is null)
                return string.Empty;
            return body.Info.Bodies.FirstOrDefault(b => b.Length > 0) ?? Detect.BodyMods.In(body.Name).FirstOrDefault() ?? string.Empty;
        }

        public string Who
        {
            get
            {
                var code = s.PhotoRace?.Invoke() ?? 0;
                var race = RaceIndexOf(code);
                if (race < 0)
                    return string.Empty;
                return Loc.F("{0}, {1}", RaceName(race), code / 100 % 2 == 0 ? Loc.T("female") : Loc.T("male"));
            }
        }

        /// <summary>
        /// The clothes and jewellery shelves whose gear slot shows nothing now: no mod of the closet (kept or tried), and
        /// no item of the game's own.
        /// </summary>
        private HashSet<string> EmptyShelves()
        {
            var filled = s.ShowingNow(slot => s.GameItem?.Invoke(slot)).Select(g => g.Slot).ToHashSet();
            var empty  = new HashSet<string>(StringComparer.Ordinal);
            for (var slot = 0; slot < Game.GearSlots.Worn.Length; ++slot)
            {
                if (filled.Contains(slot))
                    continue;
                var gear = Game.GearSlots.Worn[slot];
                empty.Add(gear.Id == Wear.WearRules.LeftRingId ? Pieces.RingsLeft : PartBuilder.ShelfOf(gear.Socket));
            }

            return empty;
        }

        /// <summary> A try is on this shelf (a ring on the finger its shelf stands for). </summary>
        private bool TriedOn(TryEntry t, string shelf)
        {
            var on = s.LayerOf(t.Key);
            if (on == Pieces.Rings && t.Key.Socket == Socket.Rings)
                return shelf == (t.Hand == Hands.Left ? Pieces.RingsLeft : Pieces.Rings);
            return on == shelf;
        }

        // ---- what the look has on a shelf ----

        /// <summary>
        /// What the look has on a shelf, the top one first: the tried parts (the newest on top), then the kept ones that
        /// are not tried again, each marked when a "nothing" try takes it off.
        /// </summary>
        private List<(LibPart Part, bool Kept, bool ComingOff)> Has(string shelf)
        {
            var list  = new List<(LibPart, bool, bool)>();
            var tried = new HashSet<PartKey>();
            for (var i = s._tries.Count - 1; i >= 0; --i)
            {
                var t = s._tries[i];
                if (t.Nothing || !s._byKey.TryGetValue(t.Key, out var part) || !TriedOn(t, shelf))
                    continue;
                list.Add((part, false, false));
                tried.Add(t.Key);
            }

            // a shelf that does not stack shows one thing per socket: a tried part stands in for the kept one there
            var stacks = Stacking(shelf);
            foreach (var part in s.OnIn(shelf))
            {
                if (tried.Contains(part.Key))
                    continue;
                if (!stacks && s._tries.Any(t => !t.Nothing && s.SameLayer(t.Key, part.Key)))
                    continue;
                list.Add((part, true, s._tries.Any(t => t.Nothing && t.Key == part.Key)));
            }

            return list;
        }

        /// <summary> Something on this shelf is new or comes off (a kept layer only put on again in its place does not count). </summary>
        private bool ChangedOn(string shelf)
            => s._tries.Any(t => TriedOn(t, shelf) && (t.Nothing || !s._on.Contains(t.Key)));

        public IReadOnlyList<NewLookStep> Steps
        {
            get
            {
                s.Sync();
                var steps = new List<NewLookStep>(Plan.Length);
                for (var i = 0; i < Plan.Length; ++i)
                {
                    var plan = Plan[i];
                    // of the clothes, the step names what was picked here (what was on before is not the walk's)
                    var has  = plan.Shelves.SelectMany(sh => Has(sh).Where(h => Pieces.IsBodyPiece(sh) || !h.Kept)).Where(h => !h.ComingOff).ToList();
                    var empty = plan.Id == NewLookSteps.Clothes ? EmptyShelves() : null;
                    steps.Add(new NewLookStep
                    {
                        Id      = plan.Id,
                        Name    = Loc.T(plan.Name),
                        Hint    = Loc.T(plan.Hint),
                        Icon    = plan.Icon,
                        Shelves = plan.Shelves.Where(HasMods).Select(id => new PieceDef(id, s.ShelfName(id), PieceGroup.Body, s.ShelfIcon(id))).ToList(),
                        Stacks  = plan.Shelves.Any(Stacking),
                        EmptyShelves = empty is null ? Array.Empty<string>() : plan.Shelves.Where(sh => empty.Contains(sh) && HasMods(sh)).ToList(),
                        Empty   = IsEmpty(i),
                        Chosen  = has.Count == 0 ? string.Empty
                            : has.Count == 1 ? has[0].Part.Name
                            : plan.Shelves.Any(Stacking) ? Loc.F("{0} layers", has.Count) : Loc.F("{0} things", has.Count),
                        Picture = has.Count > 0 ? s.PictureOf(has[0].Part) : null,
                        Changed = plan.Shelves.Any(ChangedOn),
                    });
                }

                return steps;
            }
        }

        public IReadOnlyList<NewLookLayer> Layers
        {
            get
            {
                s.Sync();
                var shelf = Shelf;
                if (shelf.Length == 0 || !Stacking(shelf))
                    return Array.Empty<NewLookLayer>();
                var has   = Has(shelf);
                var live  = has.Count(h => !h.ComingOff);
                var seen  = 0;
                var list  = new List<NewLookLayer>(has.Count);
                foreach (var (part, kept, off) in has)
                {
                    list.Add(new NewLookLayer
                    {
                        Key       = part.Key,
                        Name      = part.Name,
                        Picture   = s.PictureOf(part),
                        Icon      = s.ShelfIcon(shelf),
                        Kept      = kept,
                        ComingOff = off,
                        CanRaise  = !off && seen > 0,
                        CanLower  = !off && seen < live - 1,
                    });
                    if (!off)
                        seen++;
                }

                return list;
            }
        }

        public IReadOnlyList<NewLookLine> Summary
        {
            get
            {
                s.Sync();
                var lines = new List<NewLookLine>();
                for (var i = 0; i < Plan.Length; ++i)
                    foreach (var shelf in Plan[i].Shelves)
                        foreach (var (part, kept, off) in Has(shelf).Where(h => Pieces.IsBodyPiece(shelf) || !h.Kept || h.ComingOff))
                            lines.Add(new NewLookLine
                            {
                                Step    = i,
                                Place   = s.ShelfName(shelf),
                                Name    = part.Name,
                                Picture = s.PictureOf(part),
                                Icon    = s.ShelfIcon(shelf),
                                Note    = off ? Loc.T("comes off") : s._on.Contains(part.Key) ? string.Empty : Loc.T("new"),
                                Changed = off || !s._on.Contains(part.Key),
                                ComingOff = off,
                            });
                return lines;
            }
        }

        public bool HasChanges
        {
            get
            {
                s.Sync();
                return s._tries.Count > 0;
            }
        }

        // ---- the order of the layers ----

        /// <summary>
        /// Before the tries are shown: a tried mod that has a lower layer of its own (a body, a face's own textures) goes
        /// on above everything that is on (Penumbra orders whole mods), and would cover the kept layers over it (skin,
        /// makeup). Those join the try, so they are put on again over it, in their order.
        /// </summary>
        public void BeforePreview()
        {
            if (!Active)
                return;
            var need = new HashSet<string>();
            foreach (var t in s._tries)
            {
                if (t.Nothing || !s._byMod.TryGetValue(t.Key.Mod, out var parts))
                    continue;
                foreach (var p in parts)
                    if (Layered(p.Key.Socket) && !OverLayer(s.LayerOf(p.Key)))
                        need.Add(p.Key.Socket == Socket.BodyBase ? Pieces.Skin : Pieces.Makeup);
            }

            foreach (var shelf in need)
                Adopt(shelf);
        }

        /// <summary>
        /// The kept layers of a shelf join the try, under the tried ones and in the order they show in now, so the whole
        /// stack can be put in a new order (each is put on again, the lowest first).
        /// </summary>
        private void Adopt(string shelf)
        {
            var kept = Has(shelf).Where(h => h.Kept && !h.ComingOff).Select(h => h.Part).ToList();
            if (kept.Count == 0)
                return;
            var first = s._tries.FindIndex(t => !t.Nothing && s.LayerOf(t.Key) == shelf);
            if (first < 0)
                first = s._tries.Count;
            // the list has the top one first; the lowest goes on first
            kept.Reverse();
            s._tries.InsertRange(first, kept.Select(p => new TryEntry { Key = p.Key, Version = s._data.Versions.GetValueOrDefault(p.Key.ToString()), Hand = Hands.Both }));
        }

        private void Shift(PartKey layer, int up)
        {
            if (!Active)
                return;
            s.Sync();
            var shelf = s.LayerOf(layer);
            if (!Stacking(shelf))
                return;
            Adopt(shelf);
            // the tries of this shelf, the lowest first, as places in the try list
            var places = new List<int>();
            for (var i = 0; i < s._tries.Count; ++i)
                if (!s._tries[i].Nothing && s.LayerOf(s._tries[i].Key) == shelf)
                    places.Add(i);
            var at = places.FindIndex(i => s._tries[i].Key == layer);
            var to = at + up;
            if (at < 0 || to < 0 || to >= places.Count)
            {
                s.PreviewTries();
                return;
            }

            (s._tries[places[at]], s._tries[places[to]]) = (s._tries[places[to]], s._tries[places[at]]);
            s.PreviewTries();
        }

        public void Raise(PartKey layer)
            => Shift(layer, 1);

        public void Lower(PartKey layer)
            => Shift(layer, -1);

        public void Remove(PartKey layer)
        {
            if (!Active)
                return;
            s.Sync();
            var shelf = s.LayerOf(layer);
            if (!Stacking(shelf))
                return;
            var wasTried = s._tries.RemoveAll(t => !t.Nothing && t.Key == layer) > 0;
            if (s._on.Contains(layer) && !s._tries.Any(t => t.Nothing && t.Key == layer))
            {
                // Penumbra switches a mod on or off as a whole: a layer whose mod is worn elsewhere too stays
                if (s.WornWith(layer) is { } other)
                {
                    s.SetStatus(Loc.F("{0} stays on: its mod is also worn on {1}, and Penumbra turns a mod on or off only as a whole.", s.NameOf(layer),
                        s.ShelfName(other)), false);
                    if (!wasTried)
                        return;
                }
                else
                {
                    s._tries.Add(new TryEntry { Key = layer, Nothing = true, Hand = Hands.Both });
                }
            }

            s.PreviewTries();
        }

        public void Restore(PartKey layer)
        {
            if (!Active)
                return;
            s.Sync();
            if (s._tries.RemoveAll(t => t.Nothing && t.Key == layer) > 0)
                s.PreviewTries();
        }
    }
}
