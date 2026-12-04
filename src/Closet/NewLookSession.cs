using ModCloset2.Core;
using ModCloset2.Library;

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
            if (!Active)
                return;
            s.Sync();
            var any = s._tries.Count > 0;
            End();
            if (any)
                s.KeepNamed(Loc.T("New look"));
            else
                s.SetStatus(Loc.T("Nothing was changed."), false);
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

            var shelf = _shown.TryGetValue(plan.Id, out var last) && HasMods(last) ? last : plan.Shelves.FirstOrDefault(HasMods) ?? plan.Shelves[0];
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
                if (t.Nothing || !s._byKey.TryGetValue(t.Key, out var part) || s.LayerOf(t.Key) != shelf)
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
            => s._tries.Any(t => s.LayerOf(t.Key) == shelf && (t.Nothing || !s._on.Contains(t.Key)));

        public IReadOnlyList<NewLookStep> Steps
        {
            get
            {
                s.Sync();
                var steps = new List<NewLookStep>(Plan.Length);
                for (var i = 0; i < Plan.Length; ++i)
                {
                    var plan = Plan[i];
                    var has  = plan.Shelves.SelectMany(Has).Where(h => !h.ComingOff).ToList();
                    steps.Add(new NewLookStep
                    {
                        Id      = plan.Id,
                        Name    = Loc.T(plan.Name),
                        Hint    = Loc.T(plan.Hint),
                        Icon    = plan.Icon,
                        Shelves = plan.Shelves.Where(HasMods).Select(id => new PieceDef(id, s.ShelfName(id), PieceGroup.Body, s.ShelfIcon(id))).ToList(),
                        Stacks  = plan.Shelves.Any(Stacking),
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
                        foreach (var (part, kept, off) in Has(shelf))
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
