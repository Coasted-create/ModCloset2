using System.Text.Json;
using ModCloset2.Core;
using ModCloset2.Detect;
using ModCloset2.Library;
using ModCloset2.Looks;

namespace ModCloset2.Closet;

// More of "New look" (src/Core/NewLook.cs, NewLookSession.cs): the looks saved before and the drafts (start from one,
// put one on, share one as a look pack, wear one by itself for a job or a season), what does not go together while
// picking, the character as it was before for a moment, and clothes proposed for the empty slots.

public sealed partial class ClosetSession
{
    /// <summary> The game's jobs and the job now (a look worn by itself); null where the game is not there. </summary>
    public ILooksGame? GameJobs { get; set; }

    /// <summary>
    /// Ports a piece of clothing to the body the character has (the fit check's work); null where that is not built in.
    /// True when it took the piece on.
    /// </summary>
    public Func<PartKey, bool>? PortPiece { get; set; }

    /// <summary> Where look packs are written; null: only the clipboard. </summary>
    public string? PacksFolder { get; set; }

    /// <summary> The text on the clipboard (a look pack to read); null where there is no clipboard. </summary>
    public Func<string?>? ClipboardText { get; set; }

    // ---- a saved look put on through its design, by a click or by itself ----

    private sealed record WearAsk(string Name, string Why, DateTime Since);

    private WearAsk? _wearDue;
    private string _wearJob = string.Empty;
    private int _wearSeason = -1;

    /// <summary> The look last put on by itself: not put on again while it is still the one that fits. </summary>
    private string _wearLast = string.Empty;

    /// <summary> 0 spring (March to May), 1 summer, 2 autumn, 3 winter. </summary>
    internal static int SeasonOf(DateTime day)
        => day.Month switch { >= 3 and <= 5 => 0, >= 6 and <= 8 => 1, >= 9 and <= 11 => 2, _ => 3 };

    private static readonly string[] SeasonNames = { "Spring", "Summer", "Autumn", "Winter" };

    /// <summary>
    /// The saved look to wear for a job in a season: one that names both wins over one that names the job only, and that
    /// over one that names the season only; among equals the one saved last. Null: none fits.
    /// </summary>
    private SavedNewLook? LookFor(string job, int season)
    {
        SavedNewLook? best = null;
        var bestScore = 0;
        foreach (var look in _data.NewLooks)
        {
            if (look.DesignId == Guid.Empty || look.Jobs.Count == 0 && look.Seasons.Count == 0)
                continue;
            var jobFits    = look.Jobs.Contains(job, StringComparer.OrdinalIgnoreCase);
            var seasonFits = look.Seasons.Contains(season);
            if (look.Jobs.Count > 0 && !jobFits || look.Seasons.Count > 0 && !seasonFits)
                continue;
            var score = jobFits && seasonFits ? 3 : jobFits ? 2 : 1;
            if (score > bestScore || score == bestScore && best is not null && look.SavedUtc > best.SavedUtc)
            {
                best      = look;
                bestScore = score;
            }
        }

        return best;
    }

    /// <summary>
    /// Once per frame: a look asked for is put on through its design once nothing is tried and the game is done; and when
    /// the job or the season changed, the saved look that names it is asked for.
    /// </summary>
    private void TendWear()
    {
        if (_wearDue is null && _data.NewLooks.Any(l => l.Jobs.Count > 0 || l.Seasons.Count > 0) && GameJobs is { } game)
        {
            var job = string.Empty;
            try
            {
                job = game.CurrentJob;
            }
            catch
            {
                // not known this frame
            }

            // logged out: the next character's job is a change again
            if (job.Length == 0)
            {
                _wearJob  = string.Empty;
                _wearLast = string.Empty;
            }
            else
            {
                var season = SeasonOf(_now().ToLocalTime());
                if (job != _wearJob || season != _wearSeason)
                {
                    _wearJob    = job;
                    _wearSeason = season;
                    if (LookFor(job, season) is { } look && look.Name != _wearLast)
                        _wearDue = new WearAsk(look.Name, look.Jobs.Contains(job, StringComparer.OrdinalIgnoreCase) ? job : Loc.T(SeasonNames[season]), _now());
                }
            }
        }

        if (_wearDue is not { } due)
            return;
        // never over a try or a new look being made: it waits (and is forgotten after a while)
        if (_tries.Count > 0 || _colourTrying || _basicsPut is not null || _wardrobe.Previewing || _wardrobe.Busy || _newLookWalk is { Active: true })
        {
            if (_now() - due.Since > TimeSpan.FromMinutes(2))
                _wearDue = null;
            return;
        }

        _wearDue = null;
        var saved = _data.NewLooks.FirstOrDefault(l => l.Name == due.Name);
        if (saved is null || saved.DesignId == Guid.Empty)
            return;
        var ok = false;
        try
        {
            ok = Designs is { Problem.Length: 0 } designs && designs.Wear(saved.DesignId);
        }
        catch (Exception ex)
        {
            _log?.Invoke($"a saved look could not be put on: {ex}");
        }

        if (ok)
            _wearLast = saved.Name;
        SetStatus(!ok ? Loc.F("Glamourer did not put “{0}” on.", saved.Name)
            : due.Why.Length > 0 ? Loc.F("Put on “{0}” for {1}.", saved.Name, due.Why) : Loc.F("Put on “{0}”.", saved.Name), !ok);
        Changed();
    }

    // ---- look packs: a saved look as a small text that names its mods ----

    private const string PackMark = "ModClosetLook";
    private const int PackMaxText = 200_000;
    private const int PackMaxMods = 200;

    private sealed class LookPack
    {
        public int ModClosetLook { get; set; } = 1;
        public string Name { get; set; } = string.Empty;
        public List<SavedLookMod> Mods { get; set; } = new();
        public Dictionary<string, int> Numbers { get; set; } = new();
        public List<string> Apply { get; set; } = new();
        public Dictionary<string, uint> Colours { get; set; } = new();
    }

    private static string SafeFileName(string name)
    {
        var bad  = Path.GetInvalidFileNameChars();
        var safe = new string(name.Select(c => bad.Contains(c) || c is '.' or '/' or '\\' ? '_' : c).ToArray()).Trim();
        return safe.Length == 0 ? "look" : safe.Length > 60 ? safe[..60] : safe;
    }

    private void SharePack(SavedNewLook look)
    {
        var pack = new LookPack { Name = look.Name, Mods = look.Mods, Numbers = look.Numbers, Apply = look.Apply, Colours = look.Colours };
        var text = JsonSerializer.Serialize(pack);
        var copied = false;
        try
        {
            copied = Designs?.Copy(text) ?? false;
        }
        catch
        {
            // no clipboard: the file is the pack
        }

        string? file = null;
        if (PacksFolder is { Length: > 0 } folder)
        {
            try
            {
                Directory.CreateDirectory(folder);
                file = Path.Combine(folder, SafeFileName(look.Name) + ".mclook.json");
                File.WriteAllText(file, text);
            }
            catch (Exception ex)
            {
                _log?.Invoke($"a look pack could not be written: {ex.GetType().Name}");
                file = null;
            }
        }

        var needs = Loc.T("It names the look's mods and does not hold them: whoever opens it needs the same mods.");
        SetStatus(file is not null && copied ? Loc.F("The look pack is on the clipboard and in {0}.", file) + " " + needs
            : file is not null ? Loc.F("The look pack is in {0}.", file) + " " + needs
            : copied ? Loc.T("The look pack is on the clipboard.") + " " + needs
            : Loc.T("The look pack could not be written."), file is null && !copied);
    }

    /// <summary> Reads a look pack (text from someone else: every value is checked, nothing in it is run or followed). </summary>
    private void ImportPack()
    {
        string? text = null;
        try
        {
            text = ClipboardText?.Invoke();
        }
        catch
        {
            // nothing to read
        }

        if (string.IsNullOrWhiteSpace(text) || text.Length > PackMaxText || !text.Contains(PackMark, StringComparison.Ordinal))
        {
            SetStatus(Loc.T("There is no look pack on the clipboard. Copy a pack's text first."), true);
            return;
        }

        LookPack? pack;
        try
        {
            pack = JsonSerializer.Deserialize<LookPack>(text.Trim());
        }
        catch
        {
            pack = null;
        }

        if (pack is null || pack.ModClosetLook != 1 || pack.Mods is null || pack.Mods.Count is 0 or > PackMaxMods)
        {
            SetStatus(Loc.T("The look pack on the clipboard could not be read."), true);
            return;
        }

        Sync();
        var name = new string((pack.Name ?? string.Empty).Where(c => !char.IsControl(c)).ToArray()).Trim();
        if (name.Length == 0)
            name = Loc.T("New look");
        if (name.Length > 60)
            name = name[..60];
        var given = name;
        for (var i = 2; _data.NewLooks.Any(l => l.Name.Equals(name, StringComparison.CurrentCultureIgnoreCase)) && i < 1000; ++i)
            name = Loc.F("{0} {1}", given, i);

        var saved   = new SavedNewLook { Name = name, SavedUtc = _now() };
        foreach (var mod in pack.Mods)
        {
            if (mod is null)
                continue;
            var folder = mod.Mod ?? string.Empty;
            var title  = new string((mod.Name ?? string.Empty).Where(c => !char.IsControl(c)).ToArray());
            if (title.Length > 120)
                title = title[..120];
            // the same folder, or else the same name
            var have = _byMod.TryGetValue(folder, out var parts) && parts.Count > 0 ? parts
                : title.Length > 0 ? _byMod.Values.FirstOrDefault(p => p.Count > 0 && p[0].Name.Equals(title, StringComparison.OrdinalIgnoreCase)) : null;
            if (have is null)
            {
                saved.Missing.Add(title.Length > 0 ? title : folder);
                continue;
            }

            if (saved.Mods.Any(m => m.Mod.Equals(have[0].Key.Mod, StringComparison.OrdinalIgnoreCase)))
                continue;
            saved.Mods.Add(new SavedLookMod
            {
                Mod      = have[0].Key.Mod,
                Name     = have[0].Name,
                Priority = mod.Priority is >= -10000 and <= 10000 ? mod.Priority : null,
                Options  = (mod.Options ?? new Dictionary<string, List<string>>()).Where(kv => kv.Value is not null).Take(64)
                    .ToDictionary(kv => kv.Key, kv => kv.Value.Take(64).ToList()),
                Socket   = mod.Socket >= 0 && Enum.IsDefined(typeof(Socket), (byte)Math.Min(mod.Socket, 255)) ? mod.Socket : -1,
                Item     = mod.Item,
            });
        }

        if (saved.Mods.Count == 0)
        {
            SetStatus(Loc.F("None of the {0} mods “{1}” names are in your library.", pack.Mods.Count, given), true);
            return;
        }

        // the numbers go on only for the clan and gender they were made for; the design is written for this character
        var now  = Basics?.Now()?.Numbers;
        var same = now is not null && pack.Numbers is not null && new[] { "Clan", "Gender" }.All(k => now.TryGetValue(k, out var mine) && pack.Numbers.TryGetValue(k, out var theirs) && mine == theirs);
        if (now is not null)
            foreach (var key in new[] { "Race", "Gender", "Clan", "BodyType" })
                if (now.TryGetValue(key, out var value))
                    saved.Numbers[key] = value;
        if (same && pack.Numbers is not null && pack.Apply is not null)
            foreach (var key in pack.Apply.Where(k => k is not null && now!.ContainsKey(k) && pack.Numbers.ContainsKey(k)).Distinct().Take(64))
            {
                saved.Numbers[key] = Math.Clamp(pack.Numbers[key], 0, 255);
                saved.Apply.Add(key);
            }

        foreach (var (key, rgb) in (pack.Colours ?? new Dictionary<string, uint>()).Take(16))
            if (key is "skin" or "hair" or "highlights" or "eyeLeft" or "eyeRight" or "lips")
                saved.Colours[key] = rgb & 0xFFFFFF;

        var written = false;
        try
        {
            written = DesignProblem().Length == 0 && WriteDesign(saved, OthersOff(saved.Mods.Select(m => m.Mod).ToHashSet(StringComparer.OrdinalIgnoreCase)));
        }
        catch (Exception ex)
        {
            _log?.Invoke($"a look pack's design could not be made: {ex}");
        }

        _data.NewLooks.Add(saved);
        _save();
        var said = saved.Missing.Count == 0 ? Loc.F("“{0}” is one of your looks now.", name)
            : Loc.F("“{0}” is one of your looks now, without {1} mods you do not have: {2}.", name, saved.Missing.Count, string.Join(", ", saved.Missing.Take(4)) + (saved.Missing.Count > 4 ? " …" : string.Empty));
        if (!same && pack.Apply is { Count: > 0 })
            said += " " + Loc.T("Its face and body numbers were left out: it was made for another clan or gender.");
        if (!written)
            said += " " + Loc.T("Glamourer made no design for it yet: open it and press Finish.");
        SetStatus(said, false);
        Changed();
    }

    private sealed partial class NewLookWalk
    {
        // ---- what the character had before, step by step ----

        private readonly Dictionary<string, (string Text, string? Picture)> _beforeOf = new(StringComparer.Ordinal);

        private void ReadBefore()
        {
            _beforeOf.Clear();
            foreach (var plan in Plan)
            {
                if (plan.Shelves.Length == 0 || plan.Id == NewLookSteps.Clothes)
                    continue;
                var on = plan.Shelves.SelectMany(sh => s.OnIn(sh)).ToList();
                if (on.Count == 0)
                    continue;
                _beforeOf[plan.Id] = (on.Count == 1 ? on[0].Name : plan.Shelves.Any(Stacking) ? Loc.F("{0} layers", on.Count) : Loc.F("{0} things", on.Count), s.PictureOf(on[0]));
            }
        }

        // ---- the character as before, for a moment ----

        private List<TryEntry>? _compare;

        public bool Comparing
            => _compare is not null;

        public bool CanCompare
            => Active && (Comparing || HasChanges) && (Comparing || !BasicsBusy);

        public void Compare(bool before)
        {
            if (!Active || before == Comparing || before && (BasicsBusy || !HasChanges))
                return;
            s.Sync();
            if (before)
            {
                // everything picked comes off and the Basics go back; the picks are held until the new look shows again
                _compare = s._tries.ToList();
                var numbers = ChangedNumbers().ToDictionary(k => k, k => _numWas[k]);
                var colours = ChangedColours().ToDictionary(k => k, k => _colWas[k]);
                s.EndColourTry(false);
                s._lookTry = null;
                s._tries.Clear();
                s._wardrobe.PutBack();
                if (numbers.Count > 0 || colours.Count > 0)
                    s.QueueBasics(numbers, colours, TriesThen.Leave);
                s.Changed();
                return;
            }

            var held = _compare!;
            _compare = null;
            s._tries.Clear();
            s._tries.AddRange(held.Where(t => s._byKey.ContainsKey(t.Key)));
            PutOn(ChangedNumbers().ToDictionary(k => k, k => _numNow[k]), ChangedColours().ToDictionary(k => k, k => _colNow[k]));
        }

        /// <summary> The tries in the list go on, over these Basics when there are any to put on first. </summary>
        private void PutOn(Dictionary<string, int> numbers, Dictionary<string, uint> colours)
        {
            if (numbers.Count > 0 || colours.Count > 0 || s._basicsPut is not null)
            {
                // tries held for a change before this one are not these
                if (s._basicsPut is { } waiting)
                    waiting.Held = null;
                s.QueueBasics(numbers, colours, TriesThen.PutOnAgain);
                s.Changed();
            }
            else
            {
                s.PreviewTries();
            }
        }

        // ---- looks saved before, and drafts ----

        private const string DraftId = "draft:", LookId = "look:";

        private NewLookDraft? DraftOf(string id)
            => id.StartsWith(DraftId, StringComparison.Ordinal) ? s._data.NewLookDrafts.FirstOrDefault(d => d.Name == id[DraftId.Length..]) : null;

        private SavedNewLook? LookOf(string id)
            => id.StartsWith(LookId, StringComparison.Ordinal) ? s._data.NewLooks.FirstOrDefault(l => l.Name == id[LookId.Length..]) : null;

        private (int Version, int Count, IReadOnlyList<NewLookSaved> List)? _saved;

        public IReadOnlyList<NewLookSaved> Saved
        {
            get
            {
                var count = s._data.NewLooks.Count * 1000 + s._data.NewLookDrafts.Count;
                if (_saved is { } known && known.Version == s._version && known.Count == count)
                    return known.List;
                s.Sync();
                var list = new List<NewLookSaved>();
                foreach (var draft in s._data.NewLookDrafts.OrderByDescending(d => d.SavedUtc))
                {
                    var parts = draft.Picks.Where(p => !p.Nothing).Select(p => PartKey.TryParse(p.Part, out var key) && s._byKey.TryGetValue(key, out var part) ? part : null)
                        .Where(p => p is not null).Select(p => p!).ToList();
                    var basics = draft.Numbers.Count + draft.Colours.Count;
                    var text   = string.Join(" · ", parts.Select(p => p.Name).Distinct().Take(6));
                    if (basics > 0)
                        text = text.Length > 0 ? text + " · " + Loc.T("new basics") : Loc.T("new basics");
                    list.Add(new NewLookSaved { Id = DraftId + draft.Name, Name = draft.Name, Draft = true, Text = text, Picture = parts.Select(p => s.PictureOf(p)).FirstOrDefault(p => p is not null) });
                }

                foreach (var look in s._data.NewLooks.OrderByDescending(l => l.SavedUtc))
                {
                    var parts = look.Mods.Select(m => s._byMod.TryGetValue(m.Mod, out var have) && have.Count > 0 ? have[0] : null).Where(p => p is not null).Select(p => p!).ToList();
                    var when  = new List<string>();
                    if (look.Jobs.Count > 0)
                        when.Add(string.Join(", ", look.Jobs));
                    if (look.Seasons.Count > 0)
                        when.Add(string.Join(", ", look.Seasons.Where(x => x is >= 0 and < 4).Select(x => Loc.T(SeasonNames[x]))));
                    list.Add(new NewLookSaved
                    {
                        Id      = LookId + look.Name,
                        Name    = look.Name,
                        Text    = string.Join(" · ", look.Mods.Select(m => m.Name).Take(6)) + (look.Mods.Count > 6 ? " …" : string.Empty),
                        Picture = parts.Select(p => s.PictureOf(p)).FirstOrDefault(p => p is not null),
                        Missing = look.Missing.Concat(look.Mods.Where(m => !s._byMod.ContainsKey(m.Mod)).Select(m => m.Name)).Distinct().ToList(),
                        CanWear = look.DesignId != Guid.Empty,
                        Jobs    = look.Jobs.ToList(),
                        Seasons = look.Seasons.ToList(),
                        When    = when.Count == 0 ? string.Empty : Loc.F("Put on by itself: {0}", string.Join(" · ", when)),
                    });
                }

                _saved = (s._version, count, list);
                return list;
            }
        }

        public bool CanSaveDraft
            => Active && HasChanges;

        /// <summary> Writes what is picked now as a draft under the look's name (one draft per name). False when nothing is picked. </summary>
        private bool KeepDraft()
        {
            var tries = _compare ?? (s._basicsPut is { Held.Count: > 0 } put ? put.Held : s._tries);
            var draft = new NewLookDraft
            {
                Name     = Name.Trim().Length > 0 ? Name.Trim() : ProposedName(),
                Step     = _step >= 0 ? Plan[_step].Id : string.Empty,
                Picks    = tries.Select(t => new DraftPick { Part = t.Key.ToString(), Nothing = t.Nothing, Version = t.Version, Hand = (int)t.Hand, Options = t.Options }).ToList(),
                NoDesign = _noDesign,
                SavedUtc = s._now(),
            };
            if (_basicsKnown)
            {
                draft.Numbers = ChangedNumbers().ToDictionary(k => k, k => _numNow[k]);
                draft.Colours = ChangedColours().ToDictionary(k => k, k => _colNow[k]);
            }

            if (draft.Picks.Count == 0 && draft.Numbers.Count == 0 && draft.Colours.Count == 0)
                return false;
            s._data.NewLookDrafts.RemoveAll(d => d.Name.Equals(draft.Name, StringComparison.CurrentCultureIgnoreCase));
            s._data.NewLookDrafts.Add(draft);
            s._save();
            return true;
        }

        public void SaveDraft()
        {
            if (!Active)
                return;
            s.Sync();
            if (!KeepDraft())
                return;
            var name = Name.Trim().Length > 0 ? Name.Trim() : ProposedName();
            End(restore: true);
            s.PutBack();
            s.SetStatus(Loc.F("“{0}” waits as a draft: New look, My looks. Your character is as before.", name), false);
        }

        /// <summary> Everything picked so far goes, and the walk's Basics are the character's again (what is on the character is left to the caller). </summary>
        private (Dictionary<string, int> Numbers, Dictionary<string, uint> Colours) Reset()
        {
            _compare = null;
            _suggested.Clear();
            s.EndColourTry(false);
            s._lookTry = null;
            s._tries.Clear();
            var onNumbers = new Dictionary<string, int>(_numNow);
            var onColours = new Dictionary<string, uint>(_colNow);
            _numNow = new Dictionary<string, int>(_numWas);
            _colNow = new Dictionary<string, uint>(_colWas);
            return (onNumbers, onColours);
        }

        /// <summary> The Basics of the walk become these (only what the character has a number or colour for), and what differs from what is on is put on. </summary>
        private void Become((Dictionary<string, int> Numbers, Dictionary<string, uint> Colours) on, IReadOnlyDictionary<string, int> numbers, IReadOnlyDictionary<string, uint> colours)
        {
            if (_basicsKnown)
            {
                foreach (var (key, value) in numbers)
                    if (_numNow.ContainsKey(key) && key is not ("Race" or "Gender" or "Clan" or "BodyType"))
                        _numNow[key] = value;
                foreach (var (key, value) in colours)
                    if (_colNow.ContainsKey(key))
                        _colNow[key] = value & 0xFFFFFF;
            }

            PutOn(_numNow.Where(kv => on.Numbers.TryGetValue(kv.Key, out var have) && have != kv.Value).ToDictionary(kv => kv.Key, kv => kv.Value),
                _colNow.Where(kv => on.Colours.TryGetValue(kv.Key, out var have) && have != kv.Value).ToDictionary(kv => kv.Key, kv => kv.Value));
        }

        private bool WalkShelf(string shelf)
            => Plan.Any(p => p.Shelves.Contains(shelf));

        public void Open(string id, bool asCopy)
        {
            if (!Active)
                return;
            // the Basics are read or changed just now: what the look sets would be lost
            if (BasicsBusy || _readDue is not null)
            {
                s.SetStatus(Loc.T("One moment: what you were trying on comes off first."), false);
                return;
            }

            s.Sync();
            if (DraftOf(id) is { } draft)
            {
                var on = Reset();
                foreach (var pick in draft.Picks)
                {
                    if (!PartKey.TryParse(pick.Part, out var key) || !s._byKey.ContainsKey(key))
                        continue;
                    if (pick.Nothing)
                    {
                        if (s._on.Contains(key) && !s._tries.Any(t => t.Key == key))
                            s._tries.Add(new TryEntry { Key = key, Nothing = true, Hand = Hands.Both });
                        continue;
                    }

                    s.Replace(key);
                    var entry = s._tries[^1];
                    entry.Options = pick.Options;
                    entry.Version = pick.Version;
                    if (key.Socket == Socket.Rings && Enum.IsDefined(typeof(Hands), (Hands)pick.Hand))
                        entry.Hand = (Hands)pick.Hand;
                }

                _name     = draft.Name;
                _named    = true;
                _noDesign = draft.NoDesign;
                var at = Array.FindIndex(Plan, p => p.Id == draft.Step);
                Become(on, draft.Numbers, draft.Colours);
                Go(at > 0 ? at : FirstOpen(1, 1));
                s.SetStatus(Loc.F("“{0}” is on again, as far as you had it.", draft.Name), false);
                return;
            }

            if (LookOf(id) is not { } look)
                return;
            var was    = Reset();
            var wanted = look.Mods.Select(m => m.Mod).ToHashSet(StringComparer.OrdinalIgnoreCase);
            // of skin, face and makeup the look has its own: what is on of them and not the look's comes off
            foreach (var shelf in new[] { Pieces.Skin, Pieces.Face, Pieces.Makeup })
                foreach (var part in s.OnIn(shelf))
                    if (!wanted.Contains(part.Key.Mod) && s.WornWith(part.Key) is null && !s._tries.Any(t => t.Key == part.Key))
                        s._tries.Add(new TryEntry { Key = part.Key, Nothing = true, Hand = Hands.Both });
            var missing = 0;
            foreach (var mod in look.Mods)
            {
                if (!s._byMod.TryGetValue(mod.Mod, out var parts) || parts.Count == 0)
                {
                    missing++;
                    continue;
                }

                foreach (var part in parts)
                {
                    var shelf = s.LayerOf(part.Key);
                    if (!WalkShelf(shelf) && !(shelf == Pieces.Rings && WalkShelf(Pieces.RingsLeft)))
                        continue;
                    // clothes: the slot the look wears the mod in; body things: everything the mod has for the walk
                    if (mod.Socket >= 0 ? (int)part.Key.Socket != mod.Socket : !Pieces.IsBodyPiece(shelf))
                        continue;
                    if (s._on.Contains(part.Key))
                        continue;
                    s.Replace(part.Key);
                    var entry = s._tries[^1];
                    if (mod.Options.Count > 0)
                        entry.Options = mod.Options.ToDictionary(kv => kv.Key, kv => kv.Value.ToList());
                    if (mod.Socket >= 0 && part.VersionOf(mod.Item) is >= 0 and var version)
                        entry.Version = version;
                }
            }

            _named = true;
            _name  = look.Name;
            if (asCopy)
            {
                for (var i = 2; s._data.NewLooks.Any(l => l.Name.Equals(_name, StringComparison.CurrentCultureIgnoreCase)) && i < 1000; ++i)
                    _name = Loc.F("{0} {1}", look.Name, i);
            }

            var numbers = look.Apply.Where(look.Numbers.ContainsKey).ToDictionary(k => k, k => look.Numbers[k]);
            // made for another clan or gender: its numbers are not this character's
            if (_basicsKnown && new[] { "Clan", "Gender" }.Any(k => look.Numbers.TryGetValue(k, out var theirs) && theirs != Num(k)))
                numbers.Clear();
            Become(was, numbers, look.Colours);
            Go(FirstOpen(1, 1));
            s.SetStatus((asCopy ? Loc.F("“{0}” starts as “{1}”. Change what you like, then Finish.", _name, look.Name)
                : Loc.F("“{0}” is on. Change what you like: Finish saves it under the same name.", look.Name))
                + (missing > 0 ? " " + Loc.F("{0} of its mods are not in your library.", missing) : string.Empty), false);
        }

        public void Wear(string id)
        {
            if (!Active || LookOf(id) is not { } look)
                return;
            if (look.DesignId == Guid.Empty || s.DesignProblem() is { Length: > 0 })
            {
                s.SetStatus(look.DesignId == Guid.Empty ? Loc.T("This look has no Glamourer design yet: open it and press Finish.") : s.DesignProblem(), true);
                return;
            }

            // what was picked here is put back first (kept as a draft when there was something); the design goes on after it
            var kept = HasChanges && KeepDraft();
            End(restore: true);
            s.PutBack();
            s._wearDue = new WearAsk(look.Name, string.Empty, s._now());
            if (kept)
                s.SetStatus(Loc.T("What you had picked waits as a draft."), false);
        }

        public void Forget(string id)
        {
            if (DraftOf(id) is { } draft)
            {
                s._data.NewLookDrafts.Remove(draft);
                s._save();
                s.SetStatus(Loc.F("The draft “{0}” is gone.", draft.Name), false);
                s.Changed();
                return;
            }

            if (LookOf(id) is not { } look)
                return;
            s._data.NewLooks.Remove(look);
            s._save();
            try
            {
                if (look.DesignId != Guid.Empty)
                    s.Designs?.Delete(look.DesignId);
            }
            catch (Exception ex)
            {
                s._log?.Invoke($"a look's design could not be taken away: {ex.GetType().Name}");
            }

            s.SetStatus(Loc.F("“{0}” and its Glamourer design are gone. What you wear stays as it is.", look.Name), false);
            s.Changed();
        }

        public void Share(string id)
        {
            if (LookOf(id) is { } look)
                s.SharePack(look);
        }

        public void Import()
            => s.ImportPack();

        public IReadOnlyList<(string Abbreviation, string Name)> Jobs
        {
            get
            {
                try
                {
                    return s.GameJobs?.Jobs ?? Array.Empty<(string, string)>();
                }
                catch
                {
                    return Array.Empty<(string, string)>();
                }
            }
        }

        public void SetJob(string id, string job, bool on)
        {
            if (LookOf(id) is not { } look || job.Length == 0)
                return;
            look.Jobs.RemoveAll(j => j.Equals(job, StringComparison.OrdinalIgnoreCase));
            if (on)
                look.Jobs.Add(job);
            Ruled();
        }

        public void SetSeason(string id, int season, bool on)
        {
            if (LookOf(id) is not { } look || season is < 0 or > 3)
                return;
            look.Seasons.Remove(season);
            if (on)
                look.Seasons.Add(season);
            look.Seasons.Sort();
            Ruled();
        }

        /// <summary> A rule changed: saved, and nothing is put on because of it until the job or the season changes next. </summary>
        private void Ruled()
        {
            s._wearLast = string.Empty;
            s._save();
            s.Changed();
        }

        // ---- what does not go together ----

        /// <summary> Bodies whose skin textures lie the same way: a skin for one shows right on the others. </summary>
        private static readonly string[][] SkinFamilies =
        {
            new[] { "Bibo+", "Rue", "YAB", "LaRue", "Lavabod", "Yanilla" },
        };

        private static bool SameSkin(string a, string b)
            => a.Equals(b, StringComparison.OrdinalIgnoreCase)
             || SkinFamilies.Any(f => f.Contains(a, StringComparer.OrdinalIgnoreCase) && f.Contains(b, StringComparer.OrdinalIgnoreCase));

        /// <summary> The bodies a part says it is made for (the detection's, else what its name says). </summary>
        private static List<string> MadeFor(LibPart part)
            => part.Info.Bodies.Where(b => b.Length > 0).ToList() is { Count: > 0 } known ? known : BodyMods.In(part.Name).ToList();

        /// <summary> The body mod the look has now ("Rue"), as mods name it; "" when not known. </summary>
        private string BodyName()
        {
            var body = Has(Pieces.Bodies).FirstOrDefault(h => !h.ComingOff).Part;
            return body is null ? string.Empty : MadeFor(body).FirstOrDefault() ?? string.Empty;
        }

        private static IReadOnlyList<string> FilesOf(LibPart part)
            => part.Mod.Facts?.Files.TryGetValue(part.Key.Socket, out var files) == true ? files : Array.Empty<string>();

        private (int Version, IReadOnlyList<NewLookWarning> List)? _warnings;

        public IReadOnlyList<NewLookWarning> Warnings
        {
            get
            {
                if (!Active || Comparing)
                    return Array.Empty<NewLookWarning>();
                if (_warnings is { } known && known.Version == s._version)
                    return known.List;
                s.Sync();
                var list = new List<NewLookWarning>();
                int StepOf(string shelf)
                    => Array.FindIndex(Plan, p => p.Shelves.Contains(shelf));

                var body = BodyName();
                if (body.Length > 0)
                {
                    foreach (var (part, _, off) in Has(Pieces.Skin))
                    {
                        if (off || MadeFor(part) is not { Count: > 0 } made || made.Any(m => SameSkin(m, body)))
                            continue;
                        list.Add(new NewLookWarning
                        {
                            Step = StepOf(Pieces.Skin), Part = part.Key,
                            Text = Loc.F("“{0}” says it is made for {1}, and your body is {2}: seams may show.", part.Name, string.Join(", ", made), body),
                        });
                    }

                    // clothes picked here that name other bodies only
                    var clothes = Array.FindIndex(Plan, p => p.Id == NewLookSteps.Clothes);
                    foreach (var shelf in Plan[clothes].Shelves)
                        foreach (var (part, kept, off) in Has(shelf))
                        {
                            if (kept || off || part.Info.Bodies.Where(b => b.Length > 0).ToList() is not { Count: > 0 } made
                             || made.Contains(body, StringComparer.OrdinalIgnoreCase))
                                continue;
                            var port = s.PortPiece is not null && part.Key.Socket is Socket.Body or Socket.Hands or Socket.Legs or Socket.Feet;
                            list.Add(new NewLookWarning
                            {
                                Step = clothes, Part = part.Key, PortTo = port ? body : string.Empty,
                                Text = Loc.F("“{0}” is made for {1}, and your body is {2}: it may clip or leave gaps.", part.Name, string.Join(", ", made), body),
                            });
                        }
                }

                // makeup made for other faces than the one the look has
                var face = _basicsKnown ? Num("Face") : s._wardrobe.CustomizeNow("Face") ?? 0;
                var race = s.PhotoRace?.Invoke() ?? 0;
                if (face > 0 && race > 0)
                    foreach (var (part, _, off) in Has(Pieces.Makeup))
                    {
                        if (off)
                            continue;
                        var faces = SculptMatch.FacesNamed(FilesOf(part)).Where(f => f.Race == race).Select(f => f.Face % 100).Distinct().OrderBy(f => f).ToList();
                        if (faces.Count == 0 || faces.Contains(face % 100))
                            continue;
                        list.Add(new NewLookWarning
                        {
                            Step = StepOf(Pieces.Makeup), Part = part.Key,
                            Text = Loc.F("“{0}” is made for face {1}, and your look has face {2}: it will not show.", part.Name, string.Join(", ", faces), face % 100),
                        });
                    }

                // a layer whose files are all changed by one above it never shows
                foreach (var shelf in new[] { Pieces.Skin, Pieces.Makeup })
                {
                    var layers = Has(shelf).Where(h => !h.ComingOff).Select(h => h.Part).ToList();
                    for (var low = 1; low < layers.Count; ++low)
                    {
                        var mine = FilesOf(layers[low]);
                        if (mine.Count == 0)
                            continue;
                        for (var high = 0; high < low; ++high)
                        {
                            var over = FilesOf(layers[high]);
                            if (over.Count == 0 || !mine.All(f => over.Contains(f)))
                                continue;
                            list.Add(new NewLookWarning
                            {
                                Step = StepOf(shelf), Part = layers[low].Key,
                                Text = Loc.F("“{0}” does not show: “{1}” above it changes every file it has. Move it up, or take one of them out.", layers[low].Name, layers[high].Name),
                            });
                            break;
                        }
                    }
                }

                _warnings = (s._version, list);
                return list;
            }
        }

        public void Port(NewLookWarning warning)
        {
            if (!Active || warning.PortTo.Length == 0 || s.PortPiece is not { } port)
                return;
            var ok = false;
            try
            {
                ok = port(warning.Part);
            }
            catch (Exception ex)
            {
                s._log?.Invoke($"a piece could not be ported: {ex}");
            }

            s.SetStatus(ok ? Loc.F("Porting {0} to {1}. Open its card to see how it went.", s.NameOf(warning.Part), warning.PortTo)
                : Loc.F("{0} cannot be ported here.", s.NameOf(warning.Part)), !ok);
        }

        // ---- clothes for the empty slots, proposed ----

        private readonly HashSet<PartKey> _suggested = new();
        private int _suggestRound;

        private static readonly string[] ColourWords =
        {
            "black", "white", "red", "pink", "blue", "green", "purple", "violet", "gold", "golden", "silver", "brown", "beige", "grey", "gray",
            "yellow", "orange", "pastel", "dark", "navy", "cream", "ivory", "rose", "lilac", "teal", "mint", "wine", "crimson", "noir", "blanc",
            "schwarz", "weiss", "weiß", "rot", "blau", "grün", "lila", "braun", "gelb",
        };

        /// <summary> Words that say nothing about a style: every piece of clothing has them. </summary>
        private static readonly HashSet<string> PlainWords = new(StringComparer.Ordinal)
        {
            "the", "and", "for", "with", "of", "a", "an", "set", "outfit", "top", "bottom", "bottoms", "dress", "skirt", "pants", "shoes", "boots",
            "heels", "gloves", "hat", "ring", "rings", "earrings", "necklace", "bracelet", "bracelets", "mod", "version", "upscaled", "female",
            "male", "all", "races", "new", "body", "legs", "feet", "hands", "head", "neck", "ears", "wrists",
        };

        private static HashSet<string> StyleWords(LibPart part)
            => Words.Tokens(part.Name + " " + part.Mod.SortFolder + " " + string.Join(" ", part.Mod.Facts?.Tags ?? Array.Empty<string>()))
                .Where(w => w.Length > 2 && !PlainWords.Contains(w) && !BodyFit.IsBodyWord(w) && !w.All(char.IsDigit)).ToHashSet(StringComparer.Ordinal);

        private IEnumerable<string> ClothesShelves()
            => Plan.First(p => p.Id == NewLookSteps.Clothes).Shelves.Where(sh => sh != Pieces.RingsLeft);

        public bool CanSuggest
            => Active && !Comparing && _step >= 0 && Plan[_step].Id == NewLookSteps.Clothes
             && (_suggested.Count > 0 || EmptyShelves().Any(sh => sh != Pieces.RingsLeft && HasMods(sh)));

        public void Suggest()
        {
            if (!Active || Comparing)
                return;
            s.Sync();
            // proposed before: those make room, and the next best are proposed
            if (_suggested.Count > 0)
            {
                s._tries.RemoveAll(t => _suggested.Contains(t.Key));
                _suggested.Clear();
                _suggestRound++;
            }

            var empty = EmptyShelves();
            // what the look goes by: the clothes that are on or picked, and the body they must fit
            var worn = ClothesShelves().Where(sh => !empty.Contains(sh)).SelectMany(sh => Has(sh).Where(h => !h.ComingOff).Select(h => h.Part)).ToList();
            var body = BodyName();
            var authors = worn.Select(p => p.Mod.Author).Where(a => a.Length > 0).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var words   = worn.SelectMany(StyleWords).ToHashSet(StringComparer.Ordinal);
            var mods    = worn.Select(p => p.Key.Mod).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var now     = s._now();
            var picked  = 0;
            foreach (var shelf in ClothesShelves())
            {
                if (!empty.Contains(shelf))
                    continue;
                var ranked = s.ShelfParts(shelf).Where(p => p.FitsMe && !s._on.Contains(p.Key)).Select(p =>
                {
                    var mine  = StyleWords(p);
                    var score = 0.0;
                    // the same mod (a set's other pieces), then the same maker
                    if (mods.Contains(p.Key.Mod))
                        score += 6;
                    else if (p.Mod.Author.Length > 0 && authors.Contains(p.Mod.Author))
                        score += 3;
                    foreach (var word in mine.Where(words.Contains))
                        score += ColourWords.Contains(word) ? 2.5 : 1.5;
                    var made = p.Info.Bodies.Where(b => b.Length > 0).ToList();
                    if (body.Length > 0 && made.Count > 0)
                        score += made.Contains(body, StringComparer.OrdinalIgnoreCase) ? 2 : -4;
                    // what you keep often is what you like
                    score += Math.Min(1.5, Usage.Weight(s._data.Use.GetValueOrDefault(p.KeyText), now) * 0.5);
                    return (Part: p, Score: score);
                }).OrderByDescending(r => r.Score).ThenBy(r => r.Part.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
                if (ranked.Count == 0)
                    continue;
                var pick = ranked[_suggestRound % Math.Min(ranked.Count, 5)].Part;
                s.Replace(pick.Key);
                _suggested.Add(pick.Key);
                // the next slots go by this one too
                words.UnionWith(StyleWords(pick));
                mods.Add(pick.Key.Mod);
                if (pick.Mod.Author.Length > 0)
                    authors.Add(pick.Mod.Author);
                picked++;
            }

            if (picked == 0)
            {
                s.SetStatus(Loc.T("No slot is empty, or you have no clothes for the empty ones."), false);
                s.PreviewTries();
                return;
            }

            s.PreviewTries();
            s.SetStatus(Loc.F("Proposed {0} things for the empty slots, by what you wear (maker, names, body). Press again for others, or click any card to swap one.", picked), false);
        }
    }
}
