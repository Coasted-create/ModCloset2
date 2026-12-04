using System.Numerics;
using ModCloset2.Core;
using ModCloset2.Ui.Canvas;
using ModCloset2.Ui.Widgets;

namespace ModCloset2.Ui.Face;

/// <summary>
/// "New look" (<see cref="INewLook"/>): while one is being made, the window shows its steps where the shelves are. The
/// rail lists the steps with what the look has in each; the right side is the step's shelf (the closet's own cards,
/// filters and "Wearing" strip), on Skin and Makeup with the list of layers in their order, and on Finish the whole look
/// line by line. The bar at the bottom goes back and on; Cancel sits in the top bar. Every command is the session's.
/// </summary>
public sealed partial class WindowFace
{
    /// <summary> A new look is being made: the window shows its steps. </summary>
    private INewLook? Walk
        => _s.NewLook is { Active: true } walk ? walk : null;

    /// <summary> The top bar's button that starts a new look. </summary>
    private void NewLookButton(Rect r)
    {
        Stats.Places["new-look"] = r;
        if (_s.NewLook is not { } walk)
            return;
        var ready = _s.Scan.Ready && _s.Scan.Problem.Length == 0;
        if (Painter.IconButton(_ui, "new-look", r, Icons.Plus, Loc.T("New look: build a character step by step, or open one you saved"), ready).Clicked)
        {
            ClosePanel();
            _view = View.Shelf;
            walk.Start();
            _ui.SetScroll("grid", 0);
        }
    }

    private void DrawNewLook(Rect b, INewLook walk)
    {
        // the steps are shelves of the closet: no colours board or looks under them
        _view = View.Shelf;
        var steps = walk.Steps;
        var step  = Math.Clamp(walk.Step, 0, Math.Max(0, steps.Count - 1));
        var top   = new Rect(b.X, b.Y, b.W, P(56));
        NewLookTop(top, walk);
        var body = new Rect(b.X, top.Bottom, b.W, b.H - top.H);
        if (steps.Count == 0)
            return;

        if (IsSlim)
        {
            // too narrow for the steps beside the cards: say so, with the two ways out
            var lh  = _c.LineHeight(Theme.Body);
            var box = new Rect(body.X + P(16), body.Y + P(24), body.W - P(32), lh * 3);
            var y   = box.Y;
            foreach (var line in Painter.Wrap(_c, Loc.T("A new look needs the wide window."), box.W, Theme.Body, 3))
            {
                _c.Text(new Vector2(box.X, y), line, Theme.Body, Theme.Text);
                y += lh;
            }

            var wide = new Rect(box.X, y + P(12), Painter.ButtonWidth(_c, Loc.T("Make it wide"), Theme.BodyBold, P(18)), P(38));
            Stats.Places["new-look-wide"] = wide;
            if (Painter.Button(_ui, "new-look-wide", wide, Loc.T("Make it wide"), ButtonKind.Primary).Clicked)
                SwitchTo(false);
            return;
        }

        var rail  = new Rect(body.X, body.Y, P(284), body.H);
        var right = new Rect(rail.Right, body.Y, body.W - rail.W, body.H);
        var comparing = walk.Comparing;
        NewLookRail(rail, walk, steps, step, !comparing);

        var x      = right.X + P(24);
        var w      = right.W - P(48);
        var bar    = new Rect(x, right.Bottom - P(18) - P(60), w, P(60));
        var header = new Rect(x, right.Y + P(16), w, P(40));
        var here   = steps[step];
        var shelf  = walk.Shelf;
        if (comparing)
        {
            // the character shows as it was: nothing to pick until the new look is on again
            if (_panelOpen)
                ClosePanel();
            NewLookBefore(new Rect(x, right.Y + P(16), w, right.H - P(32)), walk);
            Toast(new Rect(x, right.Y, w, right.H), right.Bottom - P(18));
            return;
        }

        HeaderText(header, here.Name, shelf.Length > 0 ? _s.Cards.Count : null, false);
        NewLookHeaderSide(new Rect(x + w * 0.4f, header.Y, w * 0.6f, header.H), walk, here);
        var y2 = header.Bottom + P(2);
        Painter.TextIn(_c, new Rect(x, y2, w, P(22)), Painter.Fit(_c, here.Hint, w, Theme.Body), Theme.Body, Theme.Muted);
        y2 += P(22) + P(12);

        // what does not go together: about this step (on Finish: about all of them), above the bar
        var all    = walk.Warnings;
        var warns  = here.Id == NewLookSteps.Finish ? all : all.Where(wn => wn.Step == step).ToList();
        var warnH  = warns.Count == 0 ? 0 : Math.Min(warns.Count, WarningsShown) * P(30) + P(8);
        var bottom = bar.Y - P(14) - warnH;

        if (shelf.Length == 0)
        {
            // the panel beside the closet is about a shelf: none here
            if (_panelOpen)
                ClosePanel();
            var page = new Rect(x, y2, w, bottom - y2);
            if (here.Id == NewLookSteps.Looks)
                NewLookLooks(page, walk);
            else if (here.Id == NewLookSteps.Basics)
                NewLookBasics(page, walk);
            else
                NewLookSummary(page, walk);
        }
        else
        {
            if (here.Shelves.Count > 1)
            {
                y2 += NewLookShelves(new Rect(x, y2, w, P(30)), walk, here, shelf) + P(10);
            }

            if (ShownFilters().Count > 0)
                y2 += FilterRow(x, y2, w, P(30)) + P(10);

            if (here.Stacks)
            {
                var layers = walk.Layers;
                var h      = LayersHeight(layers.Count);
                NewLookLayers(new Rect(x, y2, w, h), walk, layers);
                y2 += h;
            }
            else
            {
                WearingWide(new Rect(x, y2, w, P(72)));
                y2 += P(72);
            }

            Grid(new Rect(x, y2, w, bottom - y2), false);
        }

        if (warnH > 0)
            NewLookWarnings(new Rect(x, bottom + P(6), w, warnH - P(6)), walk, warns);
        NewLookBar(bar, walk, steps, step);
        // the status line sits over the warnings, not on them
        Toast(new Rect(x, right.Y, w, right.H), warnH > 0 ? bottom + P(6) : bar.Y);
    }

    private void NewLookTop(Rect bar, INewLook walk)
    {
        _c.FillRect(new Rect(bar.X, bar.Bottom - 1, bar.W, 1), Theme.Line);
        var text   = Loc.T("Cancel");
        var w      = Painter.ButtonWidth(_c, text, Theme.Body, P(16));
        var cancel = new Rect(bar.Right - P(16) - w, bar.Center.Y - P(18), w, P(36));
        Stats.Places["new-look-cancel"] = cancel;
        var resp = Painter.Button(_ui, "new-look-cancel", cancel, text, ButtonKind.Outline);
        _ui.Tip("new-look-cancel", cancel, Loc.T("Stop making this look: your character is as before"));
        var draftText = Loc.T("Save draft");
        var draftW    = Painter.ButtonWidth(_c, draftText, Theme.Body, P(16));
        var draft     = new Rect(cancel.X - P(10) - draftW, cancel.Y, draftW, cancel.H);
        var canDraft  = walk.CanSaveDraft && !IsSlim;
        if (!IsSlim)
        {
            Stats.Places["new-look-draft"] = draft;
            if (Painter.Button(_ui, "new-look-draft", draft, draftText, ButtonKind.Outline, canDraft).Clicked && canDraft)
            {
                ClosePanel();
                walk.SaveDraft();
                return;
            }

            _ui.Tip("new-look-draft", draft, Loc.T("Keep what you picked so far for later: your character is as before until you pick it up again"));
            cancel = draft;
        }

        var left  = bar.X + P(20);
        var title = Loc.T("New look");
        var style = IsSlim ? Theme.Title.Sized(22) : Theme.Title;
        var tw    = Painter.TextIn(_c, new Rect(left, bar.Y, cancel.X - P(12) - left, bar.H), title, style, Theme.Accent);
        var who   = walk.Who;
        if (who.Length > 0 && !IsSlim)
            Painter.TextIn(_c, new Rect(left + tw + P(16), bar.Y + P(4), cancel.X - P(12) - left - tw - P(16), bar.H), Loc.F("for {0}", who), Theme.Body, Theme.Muted);
        if (resp.Clicked)
        {
            ClosePanel();
            walk.Cancel();
        }
    }


    /// <summary> The steps, where the shelves are: a number (or a picture of what the look has there), the name, and what is picked. </summary>
    private void NewLookRail(Rect r, INewLook walk, IReadOnlyList<NewLookStep> steps, int at, bool enabled = true)
    {
        _c.FillRect(r, Theme.Rail, BottomRounding, Corners.BottomLeft);
        _c.FillRect(new Rect(r.Right - 1, r.Y, 1, r.H), Theme.Line);
        Stats.Rail = r;
        var inner = new Rect(r.X + P(10), r.Y + P(12), r.W - P(20) - 1, r.H - P(24));
        var y     = inner.Y;
        for (var i = 0; i < steps.Count; ++i)
        {
            var s   = steps[i];
            var row = new Rect(inner.X, y, inner.W, P(48));
            y += P(52);
            var id = "new-look-step/" + s.Id;
            Stats.Places[id] = row;
            var resp = _ui.Interact(id, row, !s.Empty && enabled);
            if (i == at)
                _c.FillRect(row, Theme.Picked, P(8));
            else if (resp.Hovered && !s.Empty)
                _c.FillRect(row, Theme.HoverWash, P(8));

            var fade  = s.Empty ? 0.45f : 1f;
            var thumb = new Rect(row.X + P(8), row.Center.Y - P(16), P(32), P(32));
            if (s.Chosen.Length > 0 && !string.IsNullOrEmpty(s.Picture) && _c.Picture(s.Picture, thumb, P(8)))
            {
                // its picture says it
            }
            else if (s.Chosen.Length > 0)
            {
                _c.FillRect(thumb, Theme.Tint(s.Chosen), P(8));
                Painter.Icon(_c, s.Icon, thumb.Center, P(16), Theme.Text, 1.8f);
            }
            else
            {
                _c.StrokeRect(thumb, Theme.EdgeStrong.Fade(fade), P(8), Math.Max(1, _u), Corners.All, P(3), P(2));
                Painter.TextIn(_c, thumb, (i + 1).ToString(), Theme.BodyBold, (i == at ? Theme.Accent : Theme.Muted).Fade(fade), 0.5f);
            }

            var tx = thumb.Right + P(10);
            var tw = row.Right - P(8) - tx - (s.Changed ? P(14) : 0);
            var chosen = s.Empty ? s.Id == NewLookSteps.Basics ? Loc.T("Needs Glamourer") : Loc.T("No mods for this yet") : s.Chosen.Length > 0 ? s.Chosen : s.Shelves.Count > 0 ? Loc.T("As it is") : string.Empty;
            if (chosen.Length > 0)
            {
                var nameH = _c.LineHeight(Theme.BodyMedium);
                var subH  = _c.LineHeight(Theme.Small);
                var ty    = row.Center.Y - (nameH + subH) / 2;
                Painter.TextIn(_c, new Rect(tx, ty, tw, nameH), s.Name, Theme.BodyMedium, (i == at ? Theme.Accent : Theme.Text).Fade(fade));
                Painter.TextIn(_c, new Rect(tx, ty + nameH, tw, subH), Painter.Fit(_c, chosen, tw, Theme.Small), Theme.Small, Theme.Muted.Fade(fade));
            }
            else
            {
                Painter.TextIn(_c, new Rect(tx, row.Y, tw, row.H), s.Name, Theme.BodyMedium, i == at ? Theme.Accent : Theme.Text);
            }

            // a dot for a step the user picked something in
            if (s.Changed)
                _c.FillCircle(new Vector2(row.Right - P(12), row.Center.Y), P(3.5f), Theme.Accent);
            if (s.Empty)
                _ui.Tip(id, row, s.Id == NewLookSteps.Basics ? walk.BasicsProblem : Loc.T("None of your mods belongs here yet."));
            else if (s.Chosen.Length > 0)
                _ui.Tip(id, row, Loc.F("{0}: {1}", s.Name, s.Chosen));
            if (resp.Clicked && i != at)
                GoStep(walk, i);
        }
    }

    private void GoStep(INewLook walk, int step)
    {
        walk.Go(step);
        _ui.SetScroll("grid", 0);
        _ui.SetScroll("new-look-summary", 0);
        _nav = -1;
    }

    /// <summary> A step with several shelves (Extras): one chip each, the shown one picked. </summary>
    /// <returns> The height it took (the chips go on a second row when one is too short for them). </returns>
    private float NewLookShelves(Rect r, INewLook walk, NewLookStep step, string shown)
    {
        var x    = r.X;
        var top  = r.Y;
        foreach (var shelf in step.Shelves)
        {
            // a slot with nothing on yet has a dot: these are the ones to fill
            var empty = step.EmptyShelves.Contains(shelf.Id);
            var w   = P(12) + P(14) + P(6) + _c.Measure(shelf.Name, Theme.Caption).X + P(14) + (empty ? P(10) : 0);
            if (x > r.X && x + w > r.Right)
            {
                x = r.X;
                r = r with { Y = r.Y + r.H + P(8) };
            }

            var box = new Rect(x, r.Y, w, r.H);
            var id  = "new-look-shelf/" + shelf.Id;
            Stats.Places[id] = box;
            var picked = shelf.Id == shown;
            var resp   = _ui.Interact(id, box, !picked);
            _c.FillRect(box, picked ? Theme.Picked : resp.Hovered ? Theme.HoverWash : Colr.Transparent, box.H / 2);
            if (!picked)
                _c.StrokeRect(box, Theme.Edge, box.H / 2, Math.Max(1, _u));
            Painter.Icon(_c, shelf.Icon, new Vector2(box.X + P(12) + P(7), box.Center.Y), P(14), picked ? Theme.Accent : Theme.Muted, 1.8f);
            Painter.TextIn(_c, new Rect(box.X + P(12) + P(14) + P(6), box.Y, w, box.H), shelf.Name, Theme.Caption, picked ? Theme.Accent : Theme.Text);
            if (empty)
            {
                _c.FillCircle(new Vector2(box.Right - P(13), box.Center.Y), P(3), Theme.Gold);
                _ui.Tip(id, box, Loc.F("{0}: nothing on here yet", shelf.Name));
            }

            if (resp.Clicked)
            {
                walk.Show(shelf.Id);
                _ui.SetScroll("grid", 0);
            }

            x += w + P(8);
        }

        return r.Bottom - top;
    }

    // ---- the layers of a stacking step ----

    private const int LayersShown = 4;

    private float LayersHeight(int count)
        => P(34) + Math.Max(1, Math.Min(count, LayersShown)) * P(40) + P(8);

    /// <summary>
    /// The layers of Skin or Makeup, the top one first: each with its picture and name, arrows to move it up or down, and
    /// a × that takes it out (one that was on comes off with Finish, and says so until then). A click on a layer opens
    /// the options panel on it.
    /// </summary>
    private void NewLookLayers(Rect r, INewLook walk, IReadOnlyList<NewLookLayer> layers)
    {
        Stats.Places["new-look-layers"] = r;
        _c.FillRect(r, Theme.Rail, P(12));
        var live  = layers.Count(l => !l.ComingOff);
        var label = live == 0 ? Loc.T("Layers") : live == 1 ? Loc.T("1 layer") : Loc.F("{0} layers · the top one wins", live);
        Painter.TextIn(_c, new Rect(r.X + P(16), r.Y + P(8), r.W - P(32), P(22)), label, Theme.Label, Theme.Muted);
        var view = new Rect(r.X, r.Y + P(34), r.W, r.H - P(34) - P(8));
        if (layers.Count == 0)
        {
            Painter.TextIn(_c, new Rect(view.X + P(16), view.Y, view.W - P(32), P(40)), Loc.T("Nothing on here yet. Click a mod below to add it."), Theme.Body, Theme.Muted);
            return;
        }

        var content = layers.Count * P(40);
        var scroll  = _ui.Scroll("new-look-layers", view, content, P(40));
        _ui.PushClip(view);
        for (var i = 0; i < layers.Count; ++i)
        {
            var row = new Rect(view.X + P(8), view.Y + i * P(40) - scroll, view.W - P(16), P(38));
            if (row.Bottom < view.Y || row.Y > view.Bottom)
                continue;
            LayerRow(row, walk, layers[i], i);
        }

        _ui.PopClip();
        _ui.ScrollBar("new-look-layers", view, content, 4);
    }

    private void LayerRow(Rect row, INewLook walk, NewLookLayer layer, int index)
    {
        var id = "new-look-layer/" + layer.Key;
        Stats.Places[id] = row;
        // the buttons at the right end first, so the row's own click is what is left
        var x     = row.Right - P(6) - P(28);
        var close = new Rect(x, row.Center.Y - P(14), P(28), P(28));
        var down  = new Rect(close.X - P(4) - P(28), close.Y, P(28), P(28));
        var up    = new Rect(down.X - P(4) - P(28), close.Y, P(28), P(28));
        var busy  = _s.Trying.Busy;
        var cr    = _ui.Interact(id + "/x", close, !busy);
        var dr    = layer.ComingOff ? default : _ui.Interact(id + "/down", down, layer.CanLower && !busy);
        var ur    = layer.ComingOff ? default : _ui.Interact(id + "/up", up, layer.CanRaise && !busy);
        var resp  = _ui.Interact(id, row with { W = (layer.ComingOff ? close.X : up.X) - P(6) - row.X }, !layer.ComingOff);
        if (resp.Hovered && !layer.ComingOff)
            _c.FillRect(row, Theme.HoverWash, P(8));

        var fade  = layer.ComingOff ? 0.45f : 1f;
        var place = new Rect(row.X + P(8), row.Y, P(18), row.H);
        Painter.TextIn(_c, place, (index + 1).ToString(), Theme.SmallBold, Theme.Muted.Fade(fade), 0.5f);
        var thumb = new Rect(place.Right + P(8), row.Center.Y - P(14), P(28), P(28));
        PictureTile(id, layer.Key, thumb, layer.Picture, layer.Icon, layer.Name, P(6), Corners.All, P(14), 1.6f);
        if (layer.ComingOff)
            _c.FillRect(thumb, Theme.Rail.Fade(0.55f), P(6));

        var note  = layer.ComingOff ? Loc.T("comes off") : layer.Kept ? Loc.T("on") : string.Empty;
        var noteW = note.Length > 0 ? _c.Measure(note, Theme.Small).X + P(12) : 0;
        var right = (layer.ComingOff ? close.X : up.X) - P(10);
        var tx    = thumb.Right + P(10);
        var name  = Painter.Fit(_c, layer.Name, right - tx - noteW, Theme.BodyMedium);
        var nw    = Painter.TextIn(_c, new Rect(tx, row.Y, right - tx - noteW, row.H), name, Theme.BodyMedium, Theme.Text.Fade(fade));
        if (layer.ComingOff)
            _c.FillRect(new Rect(tx, row.Center.Y, nw, Math.Max(1, _u)), Theme.Muted);
        if (note.Length > 0)
            Painter.TextIn(_c, new Rect(tx + nw + P(12), row.Y, noteW, row.H), note, Theme.Small, layer.ComingOff ? Theme.Gold : Theme.Good);
        if (name != layer.Name)
            _ui.Tip(id, row, layer.Name);

        if (layer.ComingOff)
        {
            // one way back: it stays after all
            if (cr.Hovered)
                _c.FillRect(close, Theme.Picked, P(8));
            Painter.Icon(_c, Icons.Undo, close.Center, P(14), cr.Hovered ? Theme.Text : Theme.Muted, 1.8f);
            _ui.Tip(id + "/x", close, Loc.T("Keep it on after all"));
            if (cr.Clicked)
                walk.Restore(layer.Key);
            return;
        }

        LayerArrow(id + "/up", up, ur, layer.CanRaise, true);
        LayerArrow(id + "/down", down, dr, layer.CanLower, false);
        if (cr.Hovered)
            _c.FillRect(close, Theme.Picked, P(8));
        Painter.Icon(_c, Icons.Close, close.Center, P(13), cr.Hovered ? Theme.Text : Theme.Muted, 2);
        _ui.Tip(id + "/x", close, layer.Kept ? Loc.T("Take it off") : Loc.T("Take it out of the look"));
        if (ur.Clicked && layer.CanRaise)
            walk.Raise(layer.Key);
        else if (dr.Clicked && layer.CanLower)
            walk.Lower(layer.Key);
        else if (cr.Clicked)
            walk.Remove(layer.Key);
        else if (resp.Clicked)
            OpenPanelOn(layer.Key);
    }

    /// <summary> An arrow of a layer's row: the chevron turned up or down, faint when the layer cannot go that way. </summary>
    private void LayerArrow(string id, Rect box, Response resp, bool enabled, bool up)
    {
        if (resp.Hovered && enabled)
            _c.FillRect(box, Theme.Picked, P(8));
        var fg = !enabled ? Theme.Muted.Fade(0.3f) : resp.Hovered ? Theme.Text : Theme.Muted;
        _c.PushRotation(up ? 180 : 0, box.Center);
        Painter.Icon(_c, Icons.ChevronD, box.Center, P(14), fg, 2);
        _c.PopRotation();
        if (enabled)
            _ui.Tip(id, box, up ? Loc.T("Move up: it then wins over the one it passes") : Loc.T("Move down"));
    }

    // ---- Basics: the character's own numbers and colours ----

    private float _basicsHeight;

    /// <summary>
    /// The Basics: gender and clan as chips, the face and the body as rows to step through (the values the game's own
    /// character maker offers) or to set from 0 to 100, and the colours of skin, hair, eyes and lips as swatches with the
    /// closet's picker. Every change shows on the character at once.
    /// </summary>
    private void NewLookBasics(Rect r, INewLook walk)
    {
        Stats.Places["new-look-basics"] = r;
        var groups = walk.Basics;
        if (groups.Count == 0)
        {
            Message(r, Loc.T("The basics cannot be changed right now."), walk.BasicsProblem, Icons.Nothing, Theme.Muted);
            return;
        }

        var busy    = walk.BasicsBusy || _s.Trying.Busy;
        var scroll  = _ui.Scroll("new-look-basics", r, _basicsHeight, P(96));
        var nameW   = P(96);
        var y       = r.Y - scroll;
        _ui.PushClip(r);
        foreach (var group in groups)
        {
            Painter.TextIn(_c, new Rect(r.X, y, r.W, P(20)), group.Name, Theme.Label, Theme.Muted);
            y += P(20) + P(6);
            // chips rows take the whole width; the others go two to a line
            foreach (var row in group.Rows.Where(g => g.Kind == BasicsKind.Chips))
                y = BasicsChips(new Rect(r.X, y, r.W, P(30)), walk, row, nameW, busy) + P(8);
            var rest = group.Rows.Where(g => g.Kind is not (BasicsKind.Chips or BasicsKind.Ticks)).ToList();
            var colW = (r.W - P(24)) / 2;
            for (var i = 0; i < rest.Count; ++i)
            {
                var cell = new Rect(r.X + (i % 2) * (colW + P(24)), y + (i / 2) * P(42), colW, P(36));
                if (rest[i].Kind == BasicsKind.Percent)
                    BasicsPercent(cell, walk, rest[i], nameW, busy);
                else
                    BasicsSteps(cell, walk, rest[i], nameW, busy);
            }

            y += (rest.Count + 1) / 2 * P(42);
            // things that are on or off, each by itself, under the rows
            foreach (var row in group.Rows.Where(g => g.Kind == BasicsKind.Ticks))
                y = BasicsChips(new Rect(r.X, y, r.W, P(30)), walk, row, nameW, busy) + P(8);
            y += P(10);
        }

        var colours = walk.BasicsColours;
        if (colours.Count > 0)
        {
            Painter.TextIn(_c, new Rect(r.X, y, r.W, P(20)), Loc.T("Colours"), Theme.Label, Theme.Muted);
            y += P(20) + P(6);
            var x = r.X;
            foreach (var c in colours)
            {
                var w = P(8) + P(22) + P(8) + _c.Measure(c.Name, Theme.Caption).X + P(14);
                if (x > r.X && x + w > r.Right)
                {
                    x  = r.X;
                    y += P(40);
                }

                BasicsSwatch(new Rect(x, y, w, P(34)), c, busy);
                x += w + P(8);
            }

            y += P(40);
        }

        _ui.PopClip();
        _basicsHeight = y + scroll - r.Y;
        _ui.ScrollBar("new-look-basics", new Rect(r.X, r.Y, r.W + P(18), r.H), _basicsHeight, 6);
    }

    /// <summary> A dot beside a row's name: it is not what the character had. </summary>
    private void BasicsName(Rect r, BasicsRow row, float nameW)
    {
        var name = Painter.Fit(_c, row.Name, nameW - (row.Changed ? P(12) : 0), Theme.Caption);
        var w    = Painter.TextIn(_c, new Rect(r.X, r.Y, nameW, r.H), name, Theme.Caption, Theme.Text);
        if (row.Changed)
            _c.FillCircle(new Vector2(r.X + w + P(7), r.Center.Y), P(3), Theme.Accent);
    }

    /// <returns> The bottom of the row (the chips go on more lines when one is too short). </returns>
    private float BasicsChips(Rect r, INewLook walk, BasicsRow row, float nameW, bool busy)
    {
        BasicsName(r, row, nameW);
        var left = r.X + nameW + P(8);
        var x    = left;
        var y    = r.Y;
        foreach (var option in row.Options)
        {
            var w = P(14) + _c.Measure(option.Name, Theme.Caption).X + P(14);
            if (x > left && x + w > r.Right)
            {
                x  = left;
                y += r.H + P(6);
            }

            var box    = new Rect(x, y, w, r.H);
            var ticks  = row.Kind == BasicsKind.Ticks;
            var id     = ticks ? "new-look-basic/" + option.Key : "new-look-basic/" + row.Key + "/" + option.Value;
            Stats.Places[id] = box;
            var picked = ticks ? option.On : option.Value == row.Value;
            // a tick goes on and off; a choice only to another one
            if (ticks)
            {
                var tr = _ui.Interact(id, box, !busy);
                _c.FillRect(box, picked ? Theme.Picked : tr.Hovered && !busy ? Theme.HoverWash : Colr.Transparent, box.H / 2);
                if (!picked)
                    _c.StrokeRect(box, Theme.Edge, box.H / 2, Math.Max(1, _u));
                Painter.TextIn(_c, box, option.Name, Theme.Caption, picked ? Theme.Accent : busy ? Theme.Muted : Theme.Text, 0.5f);
                if (tr.Clicked && !busy)
                    walk.SetBasic(option.Key, picked ? 0 : 255);
                x += w + P(6);
                continue;
            }

            var resp   = _ui.Interact(id, box, !picked && !busy);
            _c.FillRect(box, picked ? Theme.Picked : resp.Hovered && !busy ? Theme.HoverWash : Colr.Transparent, box.H / 2);
            if (!picked)
                _c.StrokeRect(box, Theme.Edge, box.H / 2, Math.Max(1, _u));
            Painter.TextIn(_c, box, option.Name, Theme.Caption, picked ? Theme.Accent : busy ? Theme.Muted : Theme.Text, 0.5f);
            if (resp.Clicked && !picked && !busy)
                walk.SetBasic(row.Key, option.Value);
            x += w + P(6);
        }

        return y + r.H;
    }

    private void BasicsSteps(Rect r, INewLook walk, BasicsRow row, float nameW, bool busy)
    {
        var id = "new-look-basic/" + row.Key;
        Stats.Places[id] = r;
        BasicsName(r, row, nameW);
        var box  = new Rect(r.X + nameW + P(8), r.Y, r.W - nameW - P(8), r.H);
        _c.FillRect(box, Theme.Rail, P(9));
        var less = new Rect(box.X + P(4), box.Center.Y - P(14), P(28), P(28));
        var more = new Rect(box.Right - P(4) - P(28), less.Y, P(28), P(28));
        var lr   = _ui.Interact(id + "/less", less, !busy);
        var mr   = _ui.Interact(id + "/more", more, !busy);
        foreach (var (rect, resp, turn) in new[] { (less, lr, 90f), (more, mr, -90f) })
        {
            if (resp.Hovered && !busy)
                _c.FillRect(rect, Theme.Picked, P(8));
            _c.PushRotation(turn, rect.Center);
            Painter.Icon(_c, Icons.ChevronD, rect.Center, P(14), busy ? Theme.Muted.Fade(0.4f) : resp.Hovered ? Theme.Text : Theme.Muted, 2);
            _c.PopRotation();
        }

        Painter.TextIn(_c, new Rect(less.Right, box.Y, more.X - less.Right, box.H), row.Text, Theme.BodyMedium, Theme.Text, 0.5f);
        if (lr.Clicked && !busy)
            walk.StepBasic(row.Key, -1);
        else if (mr.Clicked && !busy)
            walk.StepBasic(row.Key, 1);
    }

    private void BasicsPercent(Rect r, INewLook walk, BasicsRow row, float nameW, bool busy)
    {
        var id = "new-look-basic/" + row.Key;
        Stats.Places[id] = r;
        BasicsName(r, row, nameW);
        var textW = P(52);
        var track = new Rect(r.X + nameW + P(8), r.Center.Y - P(4), r.W - nameW - P(8) - textW, P(8));
        var hit   = new Rect(track.X, r.Y, track.W, r.H);
        var resp  = _ui.Interact(id + "/track", hit, !busy);
        var part  = Math.Clamp(row.Value / 100f, 0, 1);
        _c.FillRect(track, Theme.Rail, P(4));
        if (part > 0)
            _c.FillRect(track with { W = Math.Max(P(8), track.W * part) }, busy ? Theme.Muted : Theme.Accent, P(4));
        var knob = new Vector2(track.X + track.W * part, track.Center.Y);
        _c.FillCircle(knob, resp.Hovered && !busy ? P(8) : P(7), Theme.Text);
        Painter.TextIn(_c, new Rect(track.Right + P(8), r.Y, textW - P(8), r.H), row.Text, Theme.Caption, Theme.Muted, 1);
        _ui.Tip(id + "/track", hit, Loc.F("{0}: click where it should be", row.Name));
        // a click sets it (one change on the character per click, not one per pixel of a drag)
        if (resp.Clicked && !busy)
            walk.SetBasic(row.Key, (int)MathF.Round(Math.Clamp((_ui.Mouse.X - track.X) / track.W, 0, 1) * 100));
    }

    private void BasicsSwatch(Rect box, BasicsColour c, bool busy)
    {
        var id = "new-look-colour/" + c.Key;
        Stats.Places[id] = box;
        var open = _ui.IsOpen(PopPicker) && _ui.PopupContext is PickTarget { Bar: { } bar } && bar == "basics:" + c.Key;
        var resp = _ui.Interact(id, box, !busy);
        _c.FillRect(box, open ? Theme.Picked : resp.Hovered && !busy ? Theme.HoverWash : Colr.Transparent, box.H / 2);
        _c.StrokeRect(box, Theme.Edge, box.H / 2, Math.Max(1, _u));
        var dot = new Vector2(box.X + P(8) + P(11), box.Center.Y);
        Dot(dot, P(10), c.Rgb);
        if (c.Changed)
            _c.FillCircle(new Vector2(dot.X + P(9), dot.Y - P(9)), P(3), Theme.Accent);
        Painter.TextIn(_c, new Rect(box.X + P(8) + P(22) + P(8), box.Y, box.W, box.H), c.Name, Theme.Caption, busy ? Theme.Muted : Theme.Text);
        _ui.Tip(id, box, Loc.F("{0} · click to change it", c.Name));
        if (resp.Clicked && !busy)
        {
            FinishColourDrag();
            (_pickH, _pickS, _pickV) = ColourMath.ToHsv(c.Rgb);
            _pickDrag = 0;
            _pickSent = c.Rgb;
            _ui.OpenPopup(PopPicker, new Vector2(dot.X, box.Bottom), new PickTarget("basics:" + c.Key, SheetColourArea, ColourRole.Own, box));
        }
    }

    // ---- Finish: the whole look, line by line ----

    private void NewLookSummary(Rect r, INewLook walk)
    {
        Stats.Places["new-look-summary"] = r;
        var lines = walk.Summary;

        // the look's name, and whether it becomes a Glamourer design
        var problem = walk.DesignProblem;
        var tick    = Loc.T("Save as a Glamourer design");
        var tickW   = P(6) + P(18) + P(10) + _c.Measure(tick, Theme.Caption).X + P(10);
        var fbox    = new Rect(r.X, r.Y, Math.Min(P(320), r.W - tickW - P(16)), P(36));
        Stats.Places["new-look-name"] = fbox;
        _c.FillRect(fbox, Theme.Rail, P(9));
        var lookName = walk.Name;
        var changed  = _c.TextField("new-look-name", fbox.Inset(P(12), 0), ref lookName, Loc.T("Name of the look"), Theme.Body, Theme.Text, Theme.Muted, false, true, out var active);
        if (active)
            _c.StrokeRect(fbox, Theme.Accent.Fade(0.55f), P(9), Math.Max(1, _u));
        if (changed)
            walk.Name = lookName;
        var trow = new Rect(fbox.Right + P(16), fbox.Y, tickW, fbox.H);
        Stats.Places["new-look-design"] = trow;
        var on    = walk.AsDesign;
        var can   = problem.Length == 0;
        var tresp = _ui.Interact("new-look-design", trow, can);
        if (tresp.Hovered && can)
            _c.FillRect(trow, Theme.HoverWash, P(7));
        var check = new Rect(trow.X + P(6), trow.Center.Y - P(9), P(18), P(18));
        _c.FillRect(check, on ? Theme.Accent : Theme.Rail, P(5));
        if (!on)
            _c.StrokeRect(check, Theme.EdgeStrong.Fade(can ? 1f : 0.5f), P(5), Math.Max(1, _u));
        else
            Painter.Icon(_c, Icons.Check, check.Center, P(13), Theme.OnAccent, 2.4f);
        Painter.TextIn(_c, new Rect(check.Right + P(10), trow.Y, trow.Right - check.Right - P(10), trow.H), tick, Theme.Caption, can ? Theme.Text : Theme.Muted);
        if (!can)
            _ui.Tip("new-look-design", trow, problem);
        if (tresp.Clicked && can)
            walk.AsDesign = !on;
        r = new Rect(r.X, fbox.Bottom + P(12), r.W, r.H - fbox.H - P(12));

        var note  = Loc.T("Finish keeps this look on your character, as Keep does in the closet. One Undo takes all of it back.") + " " + walk.DesignNote;
        var noteLines = Painter.Wrap(_c, note, r.W - P(32), Theme.Caption, 5);
        var noteH = P(20) + noteLines.Count * _c.LineHeight(Theme.Caption);
        var view  = new Rect(r.X, r.Y, r.W, r.H - noteH - P(10));
        if (lines.Count == 0)
        {
            Message(view, Loc.T("Nothing picked yet."), Loc.T("Go back to a step and click a mod to put it on."), Icons.Nothing, Theme.Muted);
        }
        else
        {
            var content = lines.Count * P(48);
            var scroll  = _ui.Scroll("new-look-summary", view, content, P(96));
            _ui.PushClip(view);
            var placeW = P(110);
            for (var i = 0; i < lines.Count; ++i)
            {
                var line = lines[i];
                var row  = new Rect(view.X, view.Y + i * P(48) - scroll, view.W, P(44));
                if (row.Bottom < view.Y || row.Y > view.Bottom)
                    continue;
                var id   = "new-look-line/" + i;
                var resp = _ui.Interact(id, row);
                _c.FillRect(row, resp.Hovered ? Theme.Picked : Theme.Card, P(10));
                var off = line.ComingOff;
                Painter.TextIn(_c, new Rect(row.X + P(14), row.Y, placeW, row.H), line.Place, Theme.Label, Theme.Muted);
                var thumb = new Rect(row.X + P(14) + placeW, row.Center.Y - P(16), P(32), P(32));
                PictureTile(id, null, thumb, line.Picture, line.Icon, line.Name, P(8), Corners.All, P(16), 1.6f);
                var tx    = thumb.Right + P(12);
                var markW = line.Note.Length > 0 ? Painter.MarkWidth(_c, line.Note, _u) + P(14) : 0;
                var name  = Painter.Fit(_c, line.Name, row.Right - P(14) - markW - tx, Theme.BodyMedium);
                Painter.TextIn(_c, new Rect(tx, row.Y, row.Right - P(14) - markW - tx, row.H), name, Theme.BodyMedium, off ? Theme.Muted : Theme.Text);
                if (line.Note.Length > 0)
                    Painter.Mark(_c, new Vector2(row.Right - P(14) - Painter.MarkWidth(_c, line.Note, _u), row.Center.Y - P(10)), line.Note, off ? Theme.Gold : Theme.Accent, _u);
                _ui.Tip(id, row, Loc.F("{0}: go to this step", line.Place));
                if (resp.Clicked)
                    GoStep(walk, line.Step);
            }

            _ui.PopClip();
            _ui.ScrollBar("new-look-summary", new Rect(view.X, view.Y, view.W + P(18), view.H), content, 6);
        }

        var box = new Rect(r.X, r.Bottom - noteH, r.W, noteH);
        _c.StrokeRect(box, Theme.Edge, P(10), Math.Max(1, _u), Corners.All, P(5), P(4));
        var ty = box.Y + P(10);
        foreach (var l in noteLines)
        {
            _c.Text(new Vector2(box.X + P(16), ty), l, Theme.Caption, Theme.Muted);
            ty += _c.LineHeight(Theme.Caption);
        }
    }

    // ---- the bar: where you are, Back and Next (or Finish) ----

    private void NewLookBar(Rect r, INewLook walk, IReadOnlyList<NewLookStep> steps, int at)
    {
        Stats.Places["bar"] = r;
        _c.FillRect(r, Theme.Raised, P(12));
        _c.StrokeRect(r, Theme.EdgeStrong, P(12), Math.Max(1, _u));
        var last     = at >= steps.Count - 1;
        var busy     = _s.Trying.Busy;
        var nextText = last ? Loc.T("Finish") : Loc.T("Next");
        var backText = Loc.T("Back");
        var nextW    = Math.Max(P(96), Painter.ButtonWidth(_c, nextText, Theme.BodyBold, P(24)));
        var backW    = Painter.ButtonWidth(_c, backText, Theme.Body, P(16));
        var next     = new Rect(r.Right - P(10) - nextW, r.Center.Y - P(20), nextW, P(40));
        var back     = new Rect(next.X - P(10) - backW, next.Y, backW, P(40));
        Stats.Places["new-look-next"] = next;
        Stats.Places["new-look-back"] = back;

        // the first step that has something to pick has no way back
        var first = true;
        for (var i = 0; i < at; ++i)
            first &= steps[i].Empty;
        if (!first && Painter.Button(_ui, "new-look-back", back, backText, ButtonKind.Outline).Clicked)
            GoStep(walk, at - 1);

        // the character as it was, for a moment
        var beforeText = Loc.T("Show before");
        var beforeW    = Painter.ButtonWidth(_c, beforeText, Theme.Body, P(14));
        var before     = new Rect((first ? next.X : back.X) - P(10) - beforeW, next.Y, beforeW, P(40));
        var canBefore  = walk.CanCompare && !busy;
        Stats.Places["new-look-before"] = before;
        if (Painter.Button(_ui, "new-look-before", before, beforeText, ButtonKind.Quiet, canBefore).Clicked && canBefore)
        {
            ClosePanel();
            walk.Compare(true);
        }

        _ui.Tip("new-look-before", before, Loc.T("Shows your character as it was before this look, until you switch back. Nothing you picked is lost."));

        // Finish waits for the game (what is tried must be on the character before it is kept) and for a pick
        var canFinish = walk.CanFinish && !busy;
        var nextResp  = Painter.Button(_ui, "new-look-next", next, nextText, ButtonKind.Primary, !last || canFinish);
        if (last)
            _ui.Tip("new-look-next", next, walk.CanFinish ? walk.AsDesign ? Loc.T("Keep this look on your character and save it as a Glamourer design") : Loc.T("Keep this look on your character")
                : walk.Name.Trim().Length == 0 ? Loc.T("Give the look a name first") : Loc.T("Nothing picked yet"));
        if (nextResp.Clicked)
        {
            if (!last)
                GoStep(walk, at + 1);
            else if (canFinish)
            {
                ClosePanel();
                walk.Finish();
            }
        }

        var x     = r.X + P(16);
        var lead  = Loc.F("Step {0} of {1}", at + 1, steps.Count);
        var leadW = _c.Measure(lead, Theme.Small).X;
        Painter.TextIn(_c, new Rect(x, r.Y, leadW, r.H), lead, Theme.Small, Theme.Muted);
        x += leadW + P(12);
        var room = before.X - P(16) - x - (busy ? P(34) : 0);
        var text = at + 1 < steps.Count ? Loc.T("Everything shows on you at once. Nothing is kept until Finish.") : string.Empty;
        var tw   = text.Length > 0 && room > P(120) ? Painter.TextIn(_c, new Rect(x, r.Y, room, r.H), Painter.Fit(_c, text, room, Theme.Caption), Theme.Caption, Theme.Muted) : 0;
        if (busy)
            BusyMark(new Rect(x + tw + P(8), r.Y, P(34), r.H));
    }
}
