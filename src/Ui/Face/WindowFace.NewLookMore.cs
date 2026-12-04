using System.Numerics;
using ModCloset2.Core;
using ModCloset2.Ui.Canvas;
using ModCloset2.Ui.Widgets;

namespace ModCloset2.Ui.Face;

/// <summary>
/// More of "New look": the looks saved before and the drafts ("My looks": start from one, put one on, share one, say when
/// it is worn by itself), what does not go together (a line or two above the bar), what the step had before beside what it
/// has now, and the page that shows while the character is as it was before.
/// </summary>
public sealed partial class WindowFace
{
    private const int WarningsShown = 2;

    // ---- beside the step's name: before and now, or (Clothes) the proposal ----

    private void NewLookHeaderSide(Rect r, INewLook walk, NewLookStep here)
    {
        if (here.Id == NewLookSteps.Clothes)
        {
            var text = Loc.T("Propose clothes");
            var w    = Painter.ButtonWidth(_c, text, Theme.Body, P(16));
            var box  = new Rect(r.Right - w, r.Center.Y - P(18), w, P(36));
            var can  = walk.CanSuggest && !_s.Trying.Busy;
            Stats.Places["new-look-suggest"] = box;
            if (Painter.Button(_ui, "new-look-suggest", box, text, ButtonKind.Outline, can).Clicked && can)
                walk.Suggest();
            _ui.Tip("new-look-suggest", box, Loc.T("Fills every empty slot with the clothes of yours that go best with what you wear. Press again for other ones."));
            return;
        }

        if (!here.Changed || here.Shelves.Count == 0)
            return;
        // from the right: now, an arrow, before
        var x = r.Right;
        x = SideThumb(new Rect(r.X, r.Y, x - r.X, r.H), Loc.T("Now"), here.Chosen.Length > 0 ? here.Chosen : Loc.T("Nothing"), here.Chosen.Length > 0 ? here.Picture : null, here.Icon, true);
        var arrow = new Vector2(x - P(14), r.Center.Y);
        _c.PushRotation(-90, arrow);
        Painter.Icon(_c, Icons.ChevronD, arrow, P(14), Theme.Muted, 2);
        _c.PopRotation();
        x -= P(28);
        if (x - r.X > P(120))
            SideThumb(new Rect(r.X, r.Y, x - r.X, r.H), Loc.T("Before"), here.Before.Length > 0 ? here.Before : Loc.T("Nothing"), here.BeforePicture, here.Icon, false);
    }

    /// <summary> A small picture with a label and a name, right-aligned in <paramref name="r"/>. </summary>
    /// <returns> Its left edge. </returns>
    private float SideThumb(Rect r, string label, string name, string? picture, string icon, bool now)
    {
        var maxName = Math.Min(P(150), r.W - P(28) - P(8) - P(8));
        var fit     = Painter.Fit(_c, name, maxName, Theme.Caption);
        var textW   = Math.Max(_c.Measure(fit, Theme.Caption).X, _c.Measure(label, Theme.Small).X);
        var left    = r.Right - textW - P(8) - P(28);
        var thumb   = new Rect(left, r.Center.Y - P(14), P(28), P(28));
        if (string.IsNullOrEmpty(picture) || !_c.Picture(picture, thumb, P(6)))
        {
            _c.FillRect(thumb, Theme.Tint(name), P(6));
            Painter.Icon(_c, icon, thumb.Center, P(14), Theme.Text, 1.6f);
        }

        var lh = _c.LineHeight(Theme.Small);
        var nh = _c.LineHeight(Theme.Caption);
        var ty = r.Center.Y - (lh + nh) / 2;
        Painter.TextIn(_c, new Rect(thumb.Right + P(8), ty, textW, lh), label, Theme.Small, Theme.Muted);
        Painter.TextIn(_c, new Rect(thumb.Right + P(8), ty + lh, textW, nh), fit, Theme.Caption, now ? Theme.Text : Theme.Muted);
        return left - P(8);
    }

    // ---- what does not go together ----

    private void NewLookWarnings(Rect r, INewLook walk, IReadOnlyList<NewLookWarning> warnings)
    {
        Stats.Places["new-look-warnings"] = r;
        var shown = Math.Min(warnings.Count, WarningsShown);
        for (var i = 0; i < shown; ++i)
        {
            var warning = warnings[i];
            var row     = new Rect(r.X, r.Y + i * P(30), r.W, P(28));
            var id      = "new-look-warning/" + i;
            _c.FillRect(row, Theme.Gold.Fade(0.10f), P(8));
            Painter.Icon(_c, Icons.Info, new Vector2(row.X + P(16), row.Center.Y), P(14), Theme.Gold, 1.8f);
            var right = row.Right - P(10);
            if (warning.PortTo.Length > 0)
            {
                var text = Loc.F("Port to {0}", warning.PortTo);
                var bw   = Painter.ButtonWidth(_c, text, Theme.Caption, P(10));
                var box  = new Rect(right - bw, row.Center.Y - P(11), bw, P(22));
                Stats.Places[id + "/port"] = box;
                if (Painter.Button(_ui, id + "/port", box, text, ButtonKind.Outline, true, Theme.Caption, 7).Clicked)
                    walk.Port(warning);
                right = box.X - P(10);
            }

            // the last line shown says how many more there are
            var more  = i == shown - 1 && warnings.Count > shown ? Loc.F("and {0} more", warnings.Count - shown) : string.Empty;
            var moreW = more.Length > 0 ? _c.Measure(more, Theme.Small).X + P(10) : 0;
            var tx    = row.X + P(30);
            var fit   = Painter.Fit(_c, warning.Text, right - moreW - tx, Theme.Caption);
            Painter.TextIn(_c, new Rect(tx, row.Y, right - moreW - tx, row.H), fit, Theme.Caption, Theme.Text);
            if (more.Length > 0)
                Painter.TextIn(_c, new Rect(right - moreW, row.Y, moreW, row.H), more, Theme.Small, Theme.Muted, 1);
            var hit = new Rect(row.X, row.Y, right - row.X, row.H);
            _ui.Interact(id, hit);
            _ui.Tip(id, hit, more.Length > 0 ? string.Join("\n", warnings.Skip(i).Select(wn => wn.Text)) : warning.Text);
        }
    }

    // ---- the character as before ----

    private void NewLookBefore(Rect r, INewLook walk)
    {
        Stats.Places["new-look-before-page"] = r;
        var top = new Rect(r.X, r.Y, r.W, r.H * 0.42f);
        Message(top, Loc.T("This is your character as it was before."), Loc.T("Everything you picked is held and goes on again when you switch back."), Icons.Info, Theme.Muted);
        var text = Loc.T("Show the new look");
        var w    = Painter.ButtonWidth(_c, text, Theme.BodyBold, P(24));
        var box  = new Rect(r.Center.X - w / 2, top.Bottom - P(36), w, P(40));
        Stats.Places["new-look-after"] = box;
        var busy = _s.Trying.Busy;
        if (Painter.Button(_ui, "new-look-after", box, text, ButtonKind.Primary, !busy).Clicked && !busy)
            walk.Compare(false);
        if (busy)
            BusyMark(new Rect(box.Right + P(8), box.Y, P(34), box.H));
    }

    // ---- My looks: the looks saved before, and the drafts ----

    private float _looksHeight;

    /// <summary> The look whose "worn by itself" rules are open, and the one asked to be forgotten (a second click does it). </summary>
    private string _lookWhen = string.Empty, _lookForget = string.Empty;

    private void NewLookLooks(Rect r, INewLook walk)
    {
        Stats.Places["new-look-looks"] = r;
        var saved = walk.Saved;
        var busy  = _s.Trying.Busy || walk.BasicsBusy;

        // a look pack someone gave you
        var importText = Loc.T("Open a look pack from the clipboard");
        var importW    = Painter.ButtonWidth(_c, importText, Theme.Body, P(14));
        var import     = new Rect(r.Right - importW, r.Y, importW, P(34));
        Stats.Places["new-look-import"] = import;
        if (Painter.Button(_ui, "new-look-import", import, importText, ButtonKind.Outline).Clicked)
            walk.Import();
        _ui.Tip("new-look-import", import, Loc.T("A look pack is a small text someone shared from their closet. Copy it, then press this. It names mods; you need the same ones."));
        Painter.TextIn(_c, new Rect(r.X, r.Y, r.W - importW - P(12), P(34)),
            saved.Count == 0 ? Loc.T("Nothing saved yet") : saved.Count == 1 ? Loc.T("1 look") : Loc.F("{0} looks and drafts", saved.Count), Theme.Label, Theme.Muted);
        var view = new Rect(r.X, import.Bottom + P(10), r.W, r.H - P(34) - P(10));
        if (saved.Count == 0)
        {
            Message(view, Loc.T("No looks yet."), Loc.T("Press Next to build your first one. Looks you finish and drafts you save show here."), Icons.Looks, Theme.Muted);
            return;
        }

        if (_lookForget.Length > 0 && saved.All(l => l.Id != _lookForget))
            _lookForget = string.Empty;
        var scroll = _ui.Scroll("new-look-looks", view, _looksHeight, P(96));
        var y      = view.Y - scroll;
        _ui.PushClip(view);
        foreach (var look in saved)
        {
            var open = _lookWhen == look.Id && !look.Draft;
            var whenH = open ? LookWhen(new Rect(view.X + P(14), 0, view.W - P(28), 0), walk, look, false) : 0;
            var card  = new Rect(view.X, y, view.W, P(76) + whenH);
            y += card.H + P(8);
            if (card.Bottom < view.Y || card.Y > view.Bottom)
                continue;
            LookCard(card, walk, look, busy, open, whenH);
        }

        _ui.PopClip();
        _looksHeight = y + scroll - view.Y;
        _ui.ScrollBar("new-look-looks", new Rect(view.X, view.Y, view.W + P(18), view.H), _looksHeight, 6);
    }

    private void LookCard(Rect card, INewLook walk, NewLookSaved look, bool busy, bool open, float whenH)
    {
        var id = "new-look-saved/" + look.Id;
        Stats.Places[id] = card;
        _c.FillRect(card, Theme.Card, P(12));
        var top   = new Rect(card.X, card.Y, card.W, P(76));
        var thumb = new Rect(top.X + P(12), top.Center.Y - P(26), P(52), P(52));
        if (string.IsNullOrEmpty(look.Picture) || !_c.Picture(look.Picture, thumb, P(10)))
        {
            _c.FillRect(thumb, Theme.Tint(look.Name), P(10));
            Painter.Icon(_c, Icons.Looks, thumb.Center, P(22), Theme.Text, 1.6f);
        }

        // the buttons from the right; the text takes what is left
        var x = top.Right - P(12);
        Rect Next(string text, float pad = 12)
        {
            var w   = Painter.ButtonWidth(_c, text, Theme.Caption, P(pad));
            var box = new Rect(x - w, top.Center.Y - P(15), w, P(30));
            x = box.X - P(6);
            return box;
        }

        var asking = _lookForget == look.Id;
        var forget = Next(asking ? Loc.T("Really forget?") : Loc.T("Forget"));
        Stats.Places[id + "/forget"] = forget;
        if (Painter.Button(_ui, id + "/forget", forget, asking ? Loc.T("Really forget?") : Loc.T("Forget"), asking ? ButtonKind.Outline : ButtonKind.Quiet, true, Theme.Caption).Clicked)
        {
            if (asking)
            {
                _lookForget = string.Empty;
                walk.Forget(look.Id);
                return;
            }

            _lookForget = look.Id;
        }

        _ui.Tip(id + "/forget", forget, look.Draft ? Loc.T("Throws the draft away") : Loc.T("Forgets the look and takes its Glamourer design away. What you wear stays as it is."));

        if (look.Draft)
        {
            var go = Next(Loc.T("Continue"), 16);
            Stats.Places[id + "/open"] = go;
            if (Painter.Button(_ui, id + "/open", go, Loc.T("Continue"), ButtonKind.Primary, !busy, Theme.Caption).Clicked && !busy)
                OpenLook(walk, look.Id, false);
        }
        else
        {
            var when = Next(Loc.T("When"));
            Stats.Places[id + "/when"] = when;
            if (Painter.Button(_ui, id + "/when", when, Loc.T("When"), open ? ButtonKind.Outline : ButtonKind.Quiet, true, Theme.Caption).Clicked)
                _lookWhen = open ? string.Empty : look.Id;
            _ui.Tip(id + "/when", when, Loc.T("Pick jobs or seasons: the look is then put on by itself when you take up the job, or log in in that season."));

            var share = Next(Loc.T("Share"));
            Stats.Places[id + "/share"] = share;
            if (Painter.Button(_ui, id + "/share", share, Loc.T("Share"), ButtonKind.Quiet, true, Theme.Caption).Clicked)
                walk.Share(look.Id);
            _ui.Tip(id + "/share", share, Loc.T("Makes a look pack: a small text that names this look's mods, options and colours, for someone who has the same mods."));

            var copy = Next(Loc.T("Copy"));
            Stats.Places[id + "/copy"] = copy;
            if (Painter.Button(_ui, id + "/copy", copy, Loc.T("Copy"), ButtonKind.Quiet, !busy, Theme.Caption).Clicked && !busy)
                OpenLook(walk, look.Id, true);
            _ui.Tip(id + "/copy", copy, Loc.T("Starts a second look from this one, under a new name"));

            var change = Next(Loc.T("Change"));
            Stats.Places[id + "/open"] = change;
            if (Painter.Button(_ui, id + "/open", change, Loc.T("Change"), ButtonKind.Outline, !busy, Theme.Caption).Clicked && !busy)
                OpenLook(walk, look.Id, false);
            _ui.Tip(id + "/open", change, Loc.T("Puts the look on to change it step by step; Finish saves it under the same name"));

            var wear = Next(Loc.T("Wear"), 16);
            Stats.Places[id + "/wear"] = wear;
            var can = look.CanWear && !busy;
            if (Painter.Button(_ui, id + "/wear", wear, Loc.T("Wear"), ButtonKind.Primary, can, Theme.Caption).Clicked && can)
            {
                ClosePanel();
                walk.Wear(look.Id);
                return;
            }

            _ui.Tip(id + "/wear", wear, look.CanWear ? Loc.T("Puts the look on now, through its Glamourer design") : Loc.T("It has no Glamourer design yet: Change, then Finish"));
        }

        var tx    = thumb.Right + P(12);
        var tw    = x - P(6) - tx;
        var nameH = _c.LineHeight(Theme.BodyMedium);
        var subH  = _c.LineHeight(Theme.Small);
        var third = look.Missing.Count > 0 ? Loc.F("Missing: {0}", string.Join(", ", look.Missing)) : look.When;
        var lines = third.Length > 0 ? 3 : 2;
        var ty    = top.Center.Y - (nameH + subH * (lines - 1)) / 2;
        var mark  = look.Draft ? Loc.T("Draft") : string.Empty;
        var markW = mark.Length > 0 ? Painter.MarkWidth(_c, mark, _u) + P(8) : 0;
        var nw    = Painter.TextIn(_c, new Rect(tx, ty, tw - markW, nameH), Painter.Fit(_c, look.Name, tw - markW, Theme.BodyMedium), Theme.BodyMedium, Theme.Text);
        if (mark.Length > 0)
            Painter.Mark(_c, new Vector2(tx + nw + P(8), ty + nameH / 2 - P(10)), mark, Theme.Gold, _u);
        Painter.TextIn(_c, new Rect(tx, ty + nameH, tw, subH), Painter.Fit(_c, look.Text.Length > 0 ? look.Text : Loc.T("Nothing picked"), tw, Theme.Small), Theme.Small, Theme.Muted);
        if (third.Length > 0)
            Painter.TextIn(_c, new Rect(tx, ty + nameH + subH, tw, subH), Painter.Fit(_c, third, tw, Theme.Small), Theme.Small, look.Missing.Count > 0 ? Theme.Gold : Theme.Accent);
        if (open)
            LookWhen(new Rect(card.X + P(14), top.Bottom, card.W - P(28), whenH), walk, look, true);
    }

    private void OpenLook(INewLook walk, string id, bool asCopy)
    {
        ClosePanel();
        _lookForget = string.Empty;
        walk.Open(id, asCopy);
        _ui.SetScroll("grid", 0);
        _nav = -1;
    }

    private static readonly string[] SeasonChips = { "Spring", "Summer", "Autumn", "Winter" };

    /// <summary> The seasons and the jobs a look is put on by itself for, as chips to tick. </summary>
    /// <returns> The height it takes (<paramref name="draw"/> false: only measured). </returns>
    private float LookWhen(Rect r, INewLook walk, NewLookSaved look, bool draw)
    {
        var x = r.X;
        var y = r.Y;
        var h = P(26);
        void Chip(string id, string text, string tip, bool on, Action toggle)
        {
            var w = P(10) + _c.Measure(text, Theme.Small).X + P(10);
            if (x > r.X && x + w > r.Right)
            {
                x  = r.X;
                y += h + P(6);
            }

            if (draw)
            {
                var box  = new Rect(x, y, w, h);
                var resp = _ui.Interact(id, box);
                _c.FillRect(box, on ? Theme.Picked : resp.Hovered ? Theme.HoverWash : Colr.Transparent, h / 2);
                if (!on)
                    _c.StrokeRect(box, Theme.Edge, h / 2, Math.Max(1, _u));
                Painter.TextIn(_c, box, text, Theme.Small, on ? Theme.Accent : Theme.Text, 0.5f);
                if (tip.Length > 0)
                    _ui.Tip(id, box, tip);
                if (resp.Clicked)
                    toggle();
            }

            x += w + P(6);
        }

        void Label(string text)
        {
            if (x > r.X)
            {
                x  = r.X;
                y += h + P(8);
            }

            if (draw)
                Painter.TextIn(_c, new Rect(r.X, y, r.W, P(18)), text, Theme.Label, Theme.Muted);
            y += P(18) + P(4);
        }

        var pre = "new-look-when/" + look.Id + "/";
        Label(Loc.T("Put on by itself in"));
        for (var season = 0; season < SeasonChips.Length; ++season)
        {
            var which = season;
            var on    = look.Seasons.Contains(which);
            Chip(pre + "s" + which, Loc.T(SeasonChips[which]), string.Empty, on, () => walk.SetSeason(look.Id, which, !on));
        }

        var jobs = walk.Jobs;
        if (jobs.Count > 0)
        {
            Label(Loc.T("Put on by itself as"));
            foreach (var (abbreviation, name) in jobs)
            {
                var on = look.Jobs.Contains(abbreviation, StringComparer.OrdinalIgnoreCase);
                Chip(pre + "j" + abbreviation, abbreviation, name, on, () => walk.SetJob(look.Id, abbreviation, !on));
            }
        }

        return y + h + P(12) - r.Y;
    }
}
