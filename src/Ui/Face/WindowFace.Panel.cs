using System.Numerics;
using ModCloset2.Core;
using ModCloset2.Ui.Canvas;
using ModCloset2.Ui.Widgets;

namespace ModCloset2.Ui.Face;

/// <summary>
/// The options panel: a window of its own beside the closet with the shown thing's picture and whole name, its colour
/// bar, and every option group laid out openly (choices as a list, toggles as checkboxes, "Automatic" for the groups the
/// closet fits to the body, the versions, the slots it can be worn on). It opens on a click on a mod and on the
/// "Wearing" strip, follows the strip (and its "1 of 3" pager), and closes with its × or with the closet. The host
/// places it (<see cref="WindowGeometry.PanelPos"/>) and draws it with <see cref="DrawPanel"/> after the closet.
/// </summary>
public sealed partial class WindowFace
{
    private bool _panelOpen;

    /// <summary> Width of the panel in pixels at this scale. </summary>
    public static float PanelWidth(float u)
        => 340 * u;

    /// <summary> The gap between the closet and the panel in pixels at this scale. </summary>
    public static float PanelGap(float u)
        => 8 * u;

    /// <summary>
    /// The panel is to be drawn this frame: it was opened and the closet shows a shelf (not To sort, a search, the
    /// colours or the looks; it comes back with the shelf).
    /// </summary>
    public bool PanelShown
        => _panelOpen && _s is not null && (_sheetLook is not null ? CurrentSheet is not null : _view == View.Shelf && !Searching && _s.Selected != Pieces.ToSort);

    /// <summary> The panel's own controls (for tests). </summary>
    public Gui PanelGui
        => _panelUi;

    public void ClosePanel()
    {
        _panelOpen     = false;
        _sheetLook     = null;
        _sheetOpenSlot = null;
        _sheetRename   = null;
        _panelUi.ClosePopup();
    }

    /// <summary> Opens the panel on this thing (the strip and the panel turn to it once the session lists it). </summary>
    private void OpenPanelOn(PartKey? key)
    {
        _panelOpen = true;
        _sheetLook = null; // a piece: the panel shows its options (not a look's sheet)
        if (key is { } k)
            _shownWant = k;
    }

    /// <summary> Draws the panel into the canvas's bounds (its own window), after <see cref="Draw"/> in the same frame. </summary>
    public void DrawPanel(ICanvas canvas, IClosetSession session)
    {
        _c  = canvas;
        _s  = session;
        _u  = canvas.U;
        _ui = _panelUi;
        try
        {
            _ui.Begin(canvas);
            var b = canvas.Bounds;
            Stats.Places["panel"] = b;
            canvas.FillRect(b, Theme.Window, P(14));
            canvas.StrokeRect(b, Theme.Line, P(14), Math.Max(1, _u));
            if (_sheetLook is not null && SheetApi is { } api && CurrentSheet is { } sheet)
                SheetContent(b, api, sheet);
            else
                PanelContent(b);
            DrawPopups();
            if (_panelUi.PopupId.Length > 0 && _panelUi.PopupOpenedFrame == _panelUi.Frame)
                _mainUi.ClosePopup();
            FinishLostDrag();
            PointingDone();
            _ui.End();
        }
        finally
        {
            _ui = _mainUi;
        }
    }

    private void PanelContent(Rect b)
    {
        // the head: what this is, the × and (moved away) the button that puts it back; the rest of it moves the panel
        var head  = new Rect(b.X, b.Y, b.W, P(48));
        var close = new Rect(head.Right - P(12) - P(28), head.Center.Y - P(14), P(28), P(28));
        var dock  = _panelDetached ? new Rect(close.X - P(4) - P(28), close.Y, P(28), P(28)) : default;
        if (_panelDetached)
        {
            Stats.Places["panel-attach"] = dock;
            var ar = _ui.Interact("panel-attach", dock);
            if (ar.Hovered)
                _c.FillRect(dock, Theme.Picked, P(8));
            Painter.Icon(_c, Icons.Attach, dock.Center, P(15), ar.Hovered ? Theme.Text : Theme.Muted, 1.8f);
            _ui.Tip("panel-attach", dock, Loc.T("Put it back beside the closet"));
            if (ar.Clicked)
                AttachPanel();
        }

        var grab = new Rect(head.X, head.Y, (_panelDetached ? dock.X : close.X) - P(6) - head.X, head.H);
        PanelMove(grab);
        var grip = new Rect(b.Right - P(18), b.Bottom - P(18), P(18), P(18));
        PanelSize(grip);
        Painter.TextIn(_c, new Rect(head.X + P(18), head.Y, grab.W - P(18), head.H), Loc.T("Options & colours"), Theme.Label, Theme.Muted);
        Stats.Places["panel-close"] = close;
        var cr = _ui.Interact("panel-close", close);
        if (cr.Hovered)
            _c.FillRect(close, Theme.Picked, P(8));
        Painter.Icon(_c, Icons.Close, close.Center, P(14), cr.Hovered ? Theme.Text : Theme.Muted, 2);
        _ui.Tip("panel-close", close, Loc.T("Close"));
        _c.FillRect(new Rect(b.X + P(14), head.Bottom - 1, b.W - P(28), 1), Theme.Line);
        if (cr.Clicked)
        {
            ClosePanel();
            return;
        }

        var (wearing, index, count) = ShownWearing();
        var view = new Rect(b.X, head.Bottom, b.W, b.Bottom - head.Bottom - P(14));
        GripMarks(grip);
        if (wearing is null)
        {
            Painter.TextIn(_c, new Rect(view.X + P(18), view.Y + P(12), view.W - P(36), P(24)), Loc.T("Nothing on here right now."), Theme.Caption, Theme.Muted);
            return;
        }

        var content = PanelBody(view, 0, wearing, index, count, false);
        var scroll  = _ui.Scroll("panel", view, content, P(60));
        _ui.PushClip(view);
        PanelBody(view, scroll, wearing, index, count, true);
        _ui.PopClip();
        _ui.ScrollBar("panel", view, content, 5);
    }

    // ---- moving and sizing: once moved (or sized) the panel is detached, stays where it was put and is remembered ----

    /// <summary> Where a moved panel is ("x,y,w,h" in screen pixels; nothing remembered: beside the closet). </summary>
    public const string KeyPanel = "panel.place";

    private bool _panelDetached;
    private bool _panelLoaded;
    private Rect _panelPlace;   // the detached panel's place as last put (screen)
    private Rect _panelShownAt; // where the host was told to put it this frame (screen)
    private int _panelMoving;   // 0 none, 1 the head held, 2 the corner held
    private Vector2 _moveFrom;
    private Rect _moveStart;

    /// <summary> The smallest a detached panel can be made, in pixels at this scale. </summary>
    public static Vector2 PanelMinimum(float u)
        => new(260 * u, 240 * u);

    /// <summary> Is the panel moved away from the closet (it then stays where the user put it)? </summary>
    public bool PanelDetached
    {
        get
        {
            LoadPanelPlace();
            return _panelDetached;
        }
    }

    /// <summary>
    /// Where the host puts the panel this frame, in the coordinates of <paramref name="closet"/> and
    /// <paramref name="screen"/> (screen pixels in the game): beside the closet, or where the user moved it (no smaller
    /// than the minimum, no larger than the screen, and on the screen: a place remembered at another resolution comes
    /// back onto it).
    /// </summary>
    public Rect PanelRect(Rect closet, Rect screen)
    {
        LoadPanelPlace();
        Rect r;
        if (_panelDetached)
        {
            var min  = PanelMinimum(_u);
            var size = new Vector2(Math.Min(Math.Max(_panelPlace.W, min.X), screen.W), Math.Min(Math.Max(_panelPlace.H, min.Y), screen.H));
            var (pos, sz) = WindowGeometry.KeepOnScreen(new Vector2(_panelPlace.X, _panelPlace.Y), size, new Vector2(screen.X, screen.Y), new Vector2(screen.W, screen.H));
            r = new Rect(pos.X, pos.Y, sz.X, sz.Y);
        }
        else
        {
            var size = new Vector2(_sheetLook is not null ? SheetWidth(_u) : PanelWidth(_u), closet.H);
            var pos  = WindowGeometry.PanelPos(closet, size, screen, PanelGap(_u));
            r = new Rect(pos.X, pos.Y, size.X, size.Y);
        }

        _panelShownAt = r;
        return r;
    }

    private void LoadPanelPlace()
    {
        if (_panelLoaded || _s is null)
            return;
        _panelLoaded = true;
        if (ParsePlace(_s.Remembered(KeyPanel)) is { } place)
        {
            _panelDetached = true;
            _panelPlace    = new Rect(place.Pos.X, place.Pos.Y, place.Size.X, place.Size.Y);
        }
    }

    /// <summary> Back beside the closet, as before it was moved (also remembered). </summary>
    private void AttachPanel()
    {
        _panelDetached = false;
        _panelMoving   = 0;
        if (_s.Remembered(KeyPanel).Length > 0)
            _s.Remember(KeyPanel, string.Empty);
    }

    private void RememberPanel()
    {
        var r    = _panelShownAt;
        var text = string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{r.X:0},{r.Y:0},{r.W:0},{r.H:0}");
        _panelPlace = r;
        if (_s.Remembered(KeyPanel) != text)
            _s.Remember(KeyPanel, text);
    }

    /// <summary> The head: dragged, it moves the panel (detaching it); a double click puts it back beside the closet. </summary>
    private void PanelMove(Rect grab)
    {
        Stats.Places["panel-head"] = grab;
        var resp = _ui.Interact("panel-head", grab, false);
        if (resp.Hovered)
            _c.SetCursor(CursorShape.Move);
        if (resp.DoubleClicked && _panelDetached)
        {
            AttachPanel();
            return;
        }

        if (resp.Pressed)
        {
            _panelMoving = 1;
            _moveFrom    = _ui.Mouse;
            _moveStart   = _panelShownAt;
        }

        if (_panelMoving == 1 && resp.Held)
        {
            var d = _ui.Mouse - _moveFrom;
            if (_panelDetached || d.Length() >= P(4))
            {
                _panelDetached = true;
                _panelPlace    = _moveStart with { X = _moveStart.X + d.X, Y = _moveStart.Y + d.Y };
            }
        }

        PanelLetGo();
    }

    /// <summary> The corner: dragged, it sizes the panel (detaching it too); its contents reflow, the body scrolls. </summary>
    private void PanelSize(Rect grip)
    {
        Stats.Places["panel-grip"] = grip;
        var resp = _ui.Interact("panel-grip", grip, false);
        if (resp.Hovered || _panelMoving == 2)
            _c.SetCursor(CursorShape.ResizeCorner);
        if (resp.Pressed)
        {
            _panelMoving = 2;
            _moveFrom    = _ui.Mouse;
            _moveStart   = _panelShownAt;
        }

        if (_panelMoving == 2 && resp.Held)
        {
            var d   = _ui.Mouse - _moveFrom;
            var min = PanelMinimum(_u);
            _panelDetached = true;
            _panelPlace    = _moveStart with { W = Math.Max(min.X, _moveStart.W + d.X), H = Math.Max(min.Y, _moveStart.H + d.Y) };
        }

        PanelLetGo();
    }

    /// <summary> A move or size ends when the button is let go: the place (as shown, on the screen) is remembered. </summary>
    private void PanelLetGo()
    {
        if (_panelMoving == 0 || _ui.In.Down[0])
            return;
        _panelMoving = 0;
        if (_panelDetached)
            RememberPanel();
    }

    /// <summary> Three short lines in the bottom-right corner: it can be sized there. </summary>
    private void GripMarks(Rect grip)
    {
        var col = _panelMoving == 2 || _ui.MouseOver(grip) ? Theme.Text.Fade(0.7f) : Theme.Faint.Fade(0.6f);
        for (var i = 1; i <= 3; ++i)
        {
            var o = P(4) * i;
            _c.Line(new Vector2(grip.Right - P(4) - o, grip.Bottom - P(4)), new Vector2(grip.Right - P(4), grip.Bottom - P(4) - o), col, Math.Max(1, P(1.2f)));
        }
    }

    /// <summary> Lays out (and with <paramref name="draw"/> draws) the panel's body; returns its height. </summary>
    private float PanelBody(Rect view, float scroll, WearingInfo wearing, int index, int count, bool draw)
    {
        var x   = view.X + P(18);
        var w   = view.W - P(36);
        var top = view.Y + P(14) - scroll;
        var y   = top;

        // the picture, and the whole name (wrapped, never cut)
        var pic = new Rect(x, y, P(64), P(64));
        var tx  = pic.Right + P(14);
        var tw  = x + w - tx;
        var lh  = _c.LineHeight(Theme.Label);
        var sh  = _c.LineHeight(Theme.Strong);
        var lines = Painter.Wrap(_c, wearing.Name, tw, Theme.Strong);
        if (draw)
        {
            Stats.Places["panel-pic/" + wearing.Key] = pic;
            PictureTile("panel-pic/" + wearing.Key, wearing.Key, pic, wearing.Picture, wearing.Icon, wearing.Name, P(10), Corners.All, P(32), 1.4f, Colr.Hex(0xF4ECF2, 0.45f));
            Painter.TextIn(_c, new Rect(tx, y + P(2), tw, lh), WearingLabel(wearing, count, false), Theme.Label, Theme.Muted);
            var ny = y + P(2) + lh + P(4);
            foreach (var line in lines)
            {
                _c.Text(new Vector2(tx, ny), line, Theme.Strong, Theme.Text);
                ny += sh;
            }

            Stats.Places["panel-name"] = new Rect(tx, y, tw, ny - y);
        }

        y = Math.Max(pic.Bottom, y + P(2) + lh + P(4) + lines.Count * sh) + P(20);

        // the colour bar, with the palette button for the whole piece, as the strip had it
        if (ShownColours(wearing, index) is { } live)
        {
            if (draw)
            {
                Painter.TextIn(_c, new Rect(x, y, w, lh), Loc.T("Colours"), Theme.Label, Theme.Muted);
                LiveBar(live, new Rect(x, y + lh + P(8), w, P(18)), P(8), Theme.Window, wholeButton: true);
            }

            y += lh + P(8) + P(24) + P(18);
        }

        // how it fits the body you wear (tops, gloves, legs and shoes): checked in the background when the panel shows it
        if (_s.Fit(wearing.Key) is { State: not FitState.None } fit)
            y = FitBlock(x, y, w, wearing.Key, fit, draw);

        // nothing to choose in this mod: one quiet line says so (the colours above still work)
        if (wearing.Options.Count == 0 && wearing.Versions <= 1 && _s.SlotsOf(wearing.Key).Count == 0)
        {
            if (draw)
                Painter.TextIn(_c, new Rect(x, y, w, P(20)), Loc.T("This mod has no options to choose."), Theme.Caption, Theme.Muted);
            y += P(20) + P(16);
        }

        // every group openly: the mod's own first, then those the closet fits to the body
        // (a list of its own: a click below may change the session's lists while this goes through them)
        foreach (var o in wearing.Options.Where(o => !o.Fits).Concat(wearing.Options.Where(o => o.Fits)).ToList())
            y = OptionBlock(x, y, w, wearing.Key, o, draw);

        if (wearing.Versions > 1)
        {
            y = BlockHead(x, y, w, "panel-versions", Loc.T("Version"), string.Empty, false, draw);
            for (var i = 0; i < wearing.Versions; ++i)
            {
                var v = i;
                if (ChoiceRow(new Rect(x, y, w, P(30)), "ver/" + i, Loc.F("Version {0}", i + 1), i == wearing.Version, false, string.Empty, draw) && i != wearing.Version)
                    _s.SetVersion(wearing.Key, v);
                y += P(30);
            }

            y += P(16);
        }

        var slots = _s.SlotsOf(wearing.Key);
        if (slots.Count > 0)
        {
            y = BlockHead(x, y, w, "panel-slots", Loc.T("Wear on"), string.Empty, false, draw);
            foreach (var slot in slots)
            {
                var hint = slot.Replaces.Length > 0 ? Loc.F("takes off {0}", slot.Replaces) : string.Empty;
                if (ChoiceRow(new Rect(x, y, w, P(30)), "wear-on/" + (int)slot.Slot, slot.Name, slot.On, false, hint, draw) && !slot.On)
                    _s.WearOn(wearing.Key, slot.Slot);
                y += P(30);
            }

            y += P(16);
        }

        return y - top + P(14);
    }

    /// <summary> The fit block: a heading naming the body, then one line per problem found (or why there is no answer). </summary>
    private float FitBlock(float x, float y, float w, PartKey part, FitView fit, bool draw)
    {
        var report = fit.Report;
        var body   = report is null ? string.Empty : report.GameBody ? Loc.T("the game's body") : report.BodyMod;
        y = BlockHead(x, y, w, "panel-fit", Loc.T("Fit on your body"), body, false, draw);

        var lines = new List<(string Text, bool Problem)>();
        if (fit.State == FitState.Checking || report is null)
            lines.Add((Loc.T("Checking how it fits…"), false));
        else if (!report.Checked)
            lines.Add((Loc.T(report.Problem), false));
        else
        {
            if (report.MadeFor.Count > 0 && report.BodyMod.Length > 0 && !report.MadeFor.Any(b => report.BodyMod.Contains(b, StringComparison.OrdinalIgnoreCase)))
                lines.Add((Loc.F("Made for {0}.", string.Join(", ", report.MadeFor)), true));
            if (report.Problems.Count == 0)
                lines.Add((Loc.T("No clipping or gaps found."), false));
            foreach (var p in report.Problems.Take(6))
                lines.Add((FitLine(p), true));
            if (report.Problems.Count > 6)
                lines.Add((Loc.F("{0} more places.", report.Problems.Count - 6), true));
        }

        var lh = _c.LineHeight(Theme.Caption);
        foreach (var (text, problem) in lines)
            foreach (var line in Painter.Wrap(_c, text, w, Theme.Caption))
            {
                if (draw)
                    Painter.TextIn(_c, new Rect(x, y, w, lh), line, Theme.Caption, problem ? Theme.Text : Theme.Muted);
                y += lh + P(2);
            }

        if (report is { Checked: true })
        {
            var note = Loc.T("Standing pose, with your bare body beside it.");
            foreach (var line in Painter.Wrap(_c, note, w, Theme.Small))
            {
                if (draw)
                    Painter.TextIn(_c, new Rect(x, y + P(2), w, _c.LineHeight(Theme.Small)), line, Theme.Small, Theme.Muted);
                y += _c.LineHeight(Theme.Small) + P(2);
            }

            y = FitChangeBlock(x, y + P(8), w, part, report, fit, draw);
            y = FitPoseBlock(x, y, w, part, fit, draw);
            y = FitPosesBlock(x, y, w, part, fit, draw);
            y = Fit3DBlock(x, y, w, part, fit, draw);
            y = FitHistoryBlock(x, y, w, fit, draw);
            y = FitStrictnessRow(x, y + P(4), w, fit, draw);
            y = FitManyBlock(x, y + P(4), w, draw);
            y = FitBlenderBlock(x, y, w, part, fit, draw);
        }

        return y + P(16);
    }

    /// <summary>
    /// What can be changed about the fit (plan phases 2 and 3): the automatic fix and the ports from the bodies installed;
    /// while one is worked out, that it is; when it is, how the piece fits after it, saved as a new mod or dropped.
    /// </summary>
    private float FitChangeBlock(float x, float y, float w, PartKey part, FitReport report, FitView fit, bool draw)
    {
        var change = fit.Change;
        var lh = _c.LineHeight(Theme.Caption);
        float Text(float yy, string text, bool strong)
        {
            foreach (var line in Painter.Wrap(_c, text, w, Theme.Caption))
            {
                if (draw)
                    Painter.TextIn(_c, new Rect(x, yy, w, lh), line, Theme.Caption, strong ? Theme.Text : Theme.Muted);
                yy += lh + P(2);
            }

            return yy;
        }

        // buttons side by side, wrapping: the one clicked, or -1
        int Buttons(ref float yy, IReadOnlyList<(string Id, string Label, ButtonKind Kind, bool On)> list)
        {
            var clicked = -1;
            var bx      = x;
            var h       = P(30);
            for (var i = 0; i < list.Count; ++i)
            {
                var (id, label, kind, on) = list[i];
                var style = kind == ButtonKind.Primary ? Theme.BodyBold : Theme.Body;
                var bw    = MathF.Min(w, Painter.ButtonWidth(_c, label, style, P(12)));
                if (bx > x && bx + bw > x + w)
                {
                    bx =  x;
                    yy += h + P(6);
                }

                var box = new Rect(bx, yy, bw, h);
                Stats.Places[id] = box;
                if (draw && Painter.Button(_ui, id, box, label, kind, on, style).Clicked && on)
                    clicked = i;
                bx += bw + P(6);
            }

            yy += list.Count > 0 ? h + P(6) : 0;
            return clicked;
        }

        if (change is null)
        {
            var fixable = report.Problems.Any(p => p.Kind is FitProblemKind.BodyShowsThrough or FitProblemKind.SeamGap);
            var tools   = new List<(string, string, ButtonKind, bool)>();
            if (fixable)
                tools.Add(("fit-fix", Loc.T("Fix automatically"), ButtonKind.Outline, true));
            if (report.Problems.Any(p => p.Kind == FitProblemKind.Gap))
                tools.Add(("fit-fill", Loc.T("Fill holes"), ButtonKind.Outline, true));
            if (fit.InPose is null && !fit.PoseChecking)
                tools.Add(("fit-pose", Loc.T("Check in your pose"), ButtonKind.Outline, true));
            if (fit.InPoses is null && !fit.PosesChecking)
                tools.Add(("fit-poses", Loc.T("Check sitting, running, arms up"), ButtonKind.Outline, true));
            if (fit.Preview is null)
                tools.Add(("fit-3d", Loc.T("Show it in 3D"), ButtonKind.Outline, true));
            if (fit.Blender is null)
                tools.Add(("fit-blender", Loc.T("Open in Blender"), ButtonKind.Outline, true));
            var tool = Buttons(ref y, tools);
            switch (tool >= 0 ? tools[tool].Item1 : string.Empty)
            {
                case "fit-fix":     _s.FixFit(part); break;
                case "fit-fill":    _s.FillFitHoles(part); break;
                case "fit-pose":    _s.CheckFitInPose(part); break;
                case "fit-poses":   _s.CheckFitInStandardPoses(part); break;
                case "fit-blender": _s.OpenInBlender(part); break;
                case "fit-3d":      _s.ShowFitIn3D(part, 0); break;
            }

            if (report.Sources.Count > 0)
            {
                y = Text(y + P(2), Loc.T("Port it to your body from the body it is made for:"), false);
                var order = Enumerable.Range(0, report.Sources.Count).OrderBy(i => i == report.Guess ? 0 : 1).Take(8).ToList();
                var list  = order.Select(i => ("fit-port/" + i, report.Sources[i].Label, i == report.Guess ? ButtonKind.Primary : ButtonKind.Outline, true)).ToList();
                var hit   = Buttons(ref y, list);
                if (hit >= 0)
                    _s.PortFit(part, order[hit]);
            }

            return y;
        }

        if (change.Working)
        {
            y = Text(y, change.Kind switch
        {
            FitChangeKind.Port    => Loc.F("Porting it from {0}…", change.From),
            FitChangeKind.Blender => Loc.T("Reading what came back from Blender…"),
            FitChangeKind.Fill    => Loc.T("Looking for holes to close…"),
            _                     => Loc.T("Working out the fix…"),
        }, false);
            if (Buttons(ref y, new[] { ("fit-change-stop", Loc.T("Stop"), ButtonKind.Quiet, true) }) == 0)
                _s.DropFitChange(part);
            return y;
        }

        if (change.Result is not { } result)
            return y;
        if (!result.Done)
        {
            y = Text(y, Loc.T(result.Problem), true);
            if (Buttons(ref y, new[] { ("fit-change-ok", Loc.T("OK"), ButtonKind.Quiet, true) }) == 0)
                _s.DropFitChange(part);
            return y;
        }

        var head = result.Kind switch
        {
            FitChangeKind.Port    => Loc.F("Ported from {0}.", change.From),
            FitChangeKind.Blender => Loc.T("Back from Blender."),
            FitChangeKind.Fill    => Loc.F("{0} holes closed with {1} triangles.", result.Holes, result.Filled),
            _                     => Loc.T("Fixed automatically."),
        };
        y = Text(y, result.Kind == FitChangeKind.Fill ? head : head + " " + Loc.F("{0} points moved, at most {1} mm.", result.Moved, MathF.Round(result.MostMm, 1)), true);
        if (result.LearnedFrom.Count > 0)
            y = Text(y, Loc.F("Learned from how {0} made the same sizes by hand.", string.Join(", ", result.LearnedFrom.Take(3))), false);
        if (result.Dropped > 0)
            y = Text(y, Loc.F("{0} faces deleted.", result.Dropped), false);
        if (result.Added > 0)
            y = Text(y, Loc.F("{0} new faces made in Blender came in; their new points take the colours and weights of the points next to them.", result.Added), false);
        var after = result.After;
        if (!after.Checked)
            y = Text(y, Loc.T(after.Problem), false);
        else if (after.Problems.Count == 0)
            y = Text(y, Loc.T("After the change: no clipping or gaps found."), false);
        else
        {
            y = Text(y, Loc.F("After the change: {0} places left (before: {1}).", after.Problems.Count, report.Problems.Count), false);
            foreach (var p in after.Problems.Take(4))
                y = Text(y, FitLine(p), false);
        }

        y = Text(y + P(2), Loc.T("Nothing is written until you save it. The original mod stays as it is."), false);
        var buttons = new[]
        {
            ("fit-change-save", change.Saving ? Loc.T("Saving…") : Loc.T("Save as a new mod"), ButtonKind.Primary, !change.Saving),
            ("fit-change-drop", Loc.T("Undo"), ButtonKind.Quiet, !change.Saving),
        };
        switch (Buttons(ref y, buttons))
        {
            case 0: _s.SaveFitChange(part); break;
            case 1: _s.DropFitChange(part); break;
        }

        return y;
    }

    /// <summary>
    /// Many pieces at once: check the whole shelf or what you wear (cards get marks), and "Make this look work" or a port
    /// of everything you wear, with its report.
    /// </summary>
    private float FitManyBlock(float x, float y, float w, bool draw)
    {
        var lh = _c.LineHeight(Theme.Caption);
        float Text(float yy, string text, Colr colour)
        {
            foreach (var line in Painter.Wrap(_c, text, w, Theme.Caption))
            {
                if (draw)
                    Painter.TextIn(_c, new Rect(x, yy, w, lh), line, Theme.Caption, colour);
                yy += lh + P(2);
            }

            return yy;
        }

        if (_s.FitQueueProgress is { } q)
            y = Text(y, Loc.F("Checking {0} of {1} pieces…", q.Done + 1, q.Of), Theme.Muted);

        if (_s.FitLook is { } look)
        {
            y = Text(y + P(4), look.Done
                ? look.PortOnly ? Loc.T("Ported what you wear:") : Loc.T("Made the look work:")
                : Loc.F("Working on piece {0} of {1}…", Math.Min(look.At + 1, look.Of), look.Of), Theme.Text);
            foreach (var l in look.Lines)
                y = Text(y, l.Piece.Length > 0 ? Loc.F("{0}: {1}", l.Piece, l.Text) : l.Text, l.HandWork ? Theme.Gold : Theme.Muted);
            var label = look.Done ? Loc.T("Close the report") : Loc.T("Stop");
            var bw    = Painter.ButtonWidth(_c, label, Theme.Body, P(12));
            var box   = new Rect(x, y + P(4), bw, P(30));
            Stats.Places["fit-look-close"] = box;
            if (draw && Painter.Button(_ui, "fit-look-close", box, label, ButtonKind.Quiet).Clicked)
            {
                if (look.Done)
                    _s.CloseFitLook();
                else
                    _s.StopFitLook();
            }

            return y + P(40);
        }

        var buttons = new[]
        {
            ("fit-all-shelf", Loc.T("Check this shelf"), (Action)(() => _s.CheckFitOfAll(_s.Selected))),
            ("fit-all-worn", Loc.T("Check what you wear"), () => _s.CheckFitOfAll(string.Empty)),
            ("fit-look-work", Loc.T("Make this look work"), () => _s.MakeLookWork(false)),
            ("fit-look-port", Loc.T("Port what you wear"), () => _s.MakeLookWork(true)),
        };
        var bx = x;
        foreach (var (id, label, act) in buttons)
        {
            var bw = MathF.Min(w, Painter.ButtonWidth(_c, label, Theme.Small, P(8)));
            if (bx > x && bx + bw > x + w)
            {
                bx =  x;
                y  += P(32);
            }

            var box = new Rect(bx, y, bw, P(26));
            Stats.Places[id] = box;
            if (draw && Painter.Button(_ui, id, box, label, ButtonKind.Quiet, true, Theme.Small).Clicked)
                act();
            bx += bw + P(4);
        }

        return y + P(32);
    }

    /// <summary> How strict the check is for the body you wear: three small choices on one line. </summary>
    private float FitStrictnessRow(float x, float y, float w, FitView fit, bool draw)
    {
        var lh    = _c.LineHeight(Theme.Small);
        var label = Loc.T("How strict:");
        var lw    = _c.Measure(label, Theme.Small).X + P(8);
        if (draw)
            Painter.TextIn(_c, new Rect(x, y + P(6), lw, lh), label, Theme.Small, Theme.Muted);
        var bx = x + lw;
        foreach (var (level, text) in new[] { (-1, Loc.T("Relaxed")), (0, Loc.T("Normal")), (1, Loc.T("Strict")) })
        {
            var on  = fit.Strictness == level;
            var bw  = Painter.ButtonWidth(_c, text, Theme.Small, P(8));
            var box = new Rect(bx, y, bw, P(26));
            Stats.Places["fit-strict/" + level] = box;
            if (draw && Painter.Button(_ui, "fit-strict/" + level, box, text, on ? ButtonKind.Primary : ButtonKind.Quiet, true, Theme.Small).Clicked && !on)
                _s.SetFitStrictness(level);
            bx += bw + P(4);
        }

        return y + P(30);
    }

    /// <summary> The copies of the piece saved with a changed fit: each can be tried on (the original is the piece itself). </summary>
    private float FitHistoryBlock(float x, float y, float w, FitView fit, bool draw)
    {
        if (fit.History.Count == 0)
            return y;
        var lh = _c.LineHeight(Theme.Caption);
        if (draw)
            Painter.TextIn(_c, new Rect(x, y, w, lh), Loc.T("Saved copies (the original stays as it is):"), Theme.Caption, Theme.Muted);
        y += lh + P(4);
        var i = 0;
        foreach (var h in fit.History.Take(6))
        {
            var what = h.Kind switch
            {
                FitChangeKind.Port    => Loc.F("ported from {0}", h.From),
                FitChangeKind.Blender => Loc.T("edited in Blender"),
                FitChangeKind.Fill    => Loc.T("holes filled"),
                _                     => Loc.T("fit fixed"),
            };
            var tryText = Loc.T("Try on");
            var tw      = Painter.ButtonWidth(_c, tryText, Theme.Small, P(8));
            var text    = h.Part is null ? Loc.F("{0}, {1} (not in your mods any more)", what, h.MadeUtc.ToLocalTime().ToString("d")) : $"{what}, {h.MadeUtc.ToLocalTime():d}";
            if (draw)
                Painter.TextIn(_c, new Rect(x, y + P(4), w - tw - P(8), lh), Painter.Fit(_c, text, w - tw - P(8), Theme.Caption), Theme.Caption, Theme.Text);
            if (h.Part is { } key)
            {
                var box = new Rect(x + w - tw, y, tw, P(26));
                Stats.Places["fit-history/" + i] = box;
                if (draw && Painter.Button(_ui, "fit-history/" + i, box, tryText, ButtonKind.Outline, true, Theme.Small).Clicked)
                    _s.Try(key);
            }

            y += P(30);
            ++i;
        }

        return y + P(4);
    }

    /// <summary> The checks in the standard poses: a line per pose (with its worst places), and a button to close them. </summary>
    /// <summary>
    /// The 3D view: the piece on your body, coloured where your body shows through (yellow to red) and where it stands
    /// far off (blue), with buttons to turn it round.
    /// </summary>
    private float Fit3DBlock(float x, float y, float w, PartKey part, FitView fit, bool draw)
    {
        if (fit.Preview is not { } file)
            return y;
        var ph  = MathF.Min(w * 1.25f, P(420));
        var pw  = ph * 0.8f;
        var pic = new Rect(x + (w - pw) / 2, y, pw, ph);
        if (draw)
            Painter.Tile(_c, pic, file.Length > 0 ? file : null, Icons.Bodies, "fit-3d", P(10), Corners.All, P(32), 1.4f, Colr.Hex(0xF4ECF2, 0.45f));
        y += ph + P(6);

        var lh   = _c.LineHeight(Theme.Small);
        var note = fit.PreviewFailed ? Loc.T("The 3D view could not be drawn.")
            : fit.PreviewDrawing ? Loc.T("Drawing…")
            : Loc.T("Yellow to red: your body shows through. Blue: it stands far off your body.");
        foreach (var line in Painter.Wrap(_c, note, w, Theme.Small))
        {
            if (draw)
                Painter.TextIn(_c, new Rect(x, y, w, lh), line, Theme.Small, Theme.Muted);
            y += lh + P(2);
        }

        var buttons = new[] { ("fit-3d-left", Loc.T("Turn left")), ("fit-3d-right", Loc.T("Turn right")), ("fit-3d-done", Loc.T("Done")) };
        var bx      = x;
        foreach (var (id, label) in buttons)
        {
            var bw  = Painter.ButtonWidth(_c, label, Theme.Body, P(12));
            var box = new Rect(bx, y + P(4), bw, P(30));
            Stats.Places[id] = box;
            if (draw && Painter.Button(_ui, id, box, label, id == "fit-3d-done" ? ButtonKind.Quiet : ButtonKind.Outline).Clicked)
                switch (id)
                {
                    case "fit-3d-left":  _s.ShowFitIn3D(part, fit.PreviewYaw - 45); break;
                    case "fit-3d-right": _s.ShowFitIn3D(part, fit.PreviewYaw + 45); break;
                    default:             _s.DropFitIn3D(part); break;
                }
            bx += bw + P(6);
        }

        return y + P(42);
    }

    private float FitPosesBlock(float x, float y, float w, PartKey part, FitView fit, bool draw)
    {
        if (fit.InPoses is null && !fit.PosesChecking)
            return y;
        var lh    = _c.LineHeight(Theme.Caption);
        var lines = new List<(string Text, bool Strong)>();
        if (fit.InPoses is not { } results)
            lines.Add((Loc.T("Checking it sitting, running, with arms up and bending forward…"), false));
        else
            foreach (var (pose, r) in results.Select(x => (x.Pose, x.Report)))
            {
                var name = pose switch
                {
                    "Sitting"         => Loc.T("Sitting"),
                    "Running"         => Loc.T("Running"),
                    "Arms up"         => Loc.T("Arms up"),
                    "Bending forward" => Loc.T("Bending forward"),
                    _                 => string.Empty,
                };
                if (!r.Checked)
                    lines.Add((name.Length > 0 ? Loc.F("{0}: {1}", name, Loc.T(r.Problem)) : Loc.T(r.Problem), true));
                else if (r.Problems.Count == 0)
                    lines.Add((Loc.F("{0}: no clipping or gaps found.", name), false));
                else
                    lines.Add((Loc.F("{0}: {1}", name, string.Join("; ", r.Problems.Take(3).Select(FitLine))), true));
            }

        foreach (var (text, strong) in lines)
            foreach (var line in Painter.Wrap(_c, text, w, Theme.Caption))
            {
                if (draw)
                    Painter.TextIn(_c, new Rect(x, y, w, lh), line, Theme.Caption, strong ? Theme.Text : Theme.Muted);
                y += lh + P(2);
            }

        if (fit.InPoses is null)
            return y;
        var close = Loc.T("Done");
        var cw    = Painter.ButtonWidth(_c, close, Theme.Body, P(12));
        var cbox  = new Rect(x, y + P(4), cw, P(30));
        Stats.Places["fit-poses-done"] = cbox;
        if (draw && Painter.Button(_ui, "fit-poses-done", cbox, close, ButtonKind.Quiet).Clicked)
            _s.DropFitInStandardPoses(part);
        return y + P(42);
    }

    /// <summary> The check in the pose you stood in when you asked: its lines, and a button to forget it or check again. </summary>
    private float FitPoseBlock(float x, float y, float w, PartKey part, FitView fit, bool draw)
    {
        if (fit.InPose is null && !fit.PoseChecking)
            return y;
        var lh    = _c.LineHeight(Theme.Caption);
        var lines = new List<(string Text, bool Strong)>();
        if (fit.InPose is not { } r)
            lines.Add((Loc.T("Checking it in your pose…"), false));
        else if (!r.Checked)
            lines.Add((Loc.T(r.Problem), true));
        else
        {
            lines.Add((r.Problems.Count == 0 ? Loc.T("In your pose: no clipping or gaps found.") : Loc.T("In your pose:"), true));
            foreach (var p in r.Problems.Take(5))
                lines.Add((FitLine(p), false));
            if (r.Problems.Count > 5)
                lines.Add((Loc.F("{0} more places.", r.Problems.Count - 5), false));
        }

        foreach (var (text, strong) in lines)
            foreach (var line in Painter.Wrap(_c, text, w, Theme.Caption))
            {
                if (draw)
                    Painter.TextIn(_c, new Rect(x, y, w, lh), line, Theme.Caption, strong ? Theme.Text : Theme.Muted);
                y += lh + P(2);
            }

        if (fit.InPose is null)
            return y;
        var again = Loc.T("Check again in your pose");
        var close = Loc.T("Done");
        var aw    = MathF.Min(w, Painter.ButtonWidth(_c, again, Theme.Body, P(12)));
        var cw    = Painter.ButtonWidth(_c, close, Theme.Body, P(12));
        var abox  = new Rect(x, y + P(4), aw, P(30));
        var cbox  = new Rect(x + aw + P(6), y + P(4), cw, P(30));
        Stats.Places["fit-pose-again"] = abox;
        Stats.Places["fit-pose-done"]  = cbox;
        if (draw && Painter.Button(_ui, "fit-pose-again", abox, again, ButtonKind.Outline).Clicked)
            _s.CheckFitInPose(part);
        if (draw && Painter.Button(_ui, "fit-pose-done", cbox, close, ButtonKind.Quiet).Clicked)
            _s.DropFitInPose(part);
        return y + P(42);
    }

    /// <summary> The piece open in Blender: being opened, waiting for it to come back, or why it could not be opened. </summary>
    private float FitBlenderBlock(float x, float y, float w, PartKey part, FitView fit, bool draw)
    {
        if (fit.Blender is not { } blender)
            return y;
        var lh = _c.LineHeight(Theme.Caption);
        var text = blender.Opening
            ? Loc.T("Opening Blender…")
            : blender.Problem.Length > 0
                ? blender.Problem
                : Loc.T("Open in Blender. Change the piece there, then press “Send back to Mod Closet” in the Mod Closet tab of Blender's sidebar (N). Your body is there to see, it is not sent back.");
        foreach (var line in Painter.Wrap(_c, text, w, Theme.Caption))
        {
            if (draw)
                Painter.TextIn(_c, new Rect(x, y, w, lh), line, Theme.Caption, blender.Problem.Length > 0 ? Theme.Text : Theme.Muted);
            y += lh + P(2);
        }

        if (blender.Opening)
            return y;
        var label = blender.Problem.Length > 0 ? Loc.T("OK") : Loc.T("Stop waiting for Blender");
        var bw    = MathF.Min(w, Painter.ButtonWidth(_c, label, Theme.Body, P(12)));
        var box   = new Rect(x, y + P(4), bw, P(30));
        Stats.Places["fit-blender-close"] = box;
        if (draw && Painter.Button(_ui, "fit-blender-close", box, label, ButtonKind.Quiet).Clicked)
            _s.CloseBlender(part);
        return y + P(40);
    }

    /// <summary> One problem as a line: what, where, how much. </summary>
    private static string FitLine(FitProblem p)
    {
        var where = RegionName(p.Region);
        return p.Kind switch
        {
            FitProblemKind.BodyShowsThrough => Loc.F("Body shows through: {0} ({1} mm)", where, MathF.Round(p.SizeMm)),
            FitProblemKind.SeamGap          => Loc.F("Gap at the seam: {0} ({1} mm)", where, MathF.Round(p.SizeMm)),
            FitProblemKind.LooseShowsThrough => Loc.F("Body shows through loose cloth: {0} ({1} mm); the game's physics usually pushes it off", where, MathF.Round(p.SizeMm)),
            _                               => Loc.F("Hole or gap: {0}", where),
        };
    }

    private static string RegionName(BodyRegions r)
        => r switch
        {
            BodyRegions.HeadTop   => Loc.T("head"),
            BodyRegions.Face      => Loc.T("face"),
            BodyRegions.Ears      => Loc.T("ears"),
            BodyRegions.Neck      => Loc.T("neck"),
            BodyRegions.Chest     => Loc.T("chest"),
            BodyRegions.Back      => Loc.T("back"),
            BodyRegions.Waist     => Loc.T("waist"),
            BodyRegions.Hips      => Loc.T("hips"),
            BodyRegions.UpperArms => Loc.T("upper arms"),
            BodyRegions.Forearms  => Loc.T("forearms"),
            BodyRegions.Hands     => Loc.T("hands"),
            BodyRegions.Fingers   => Loc.T("fingers"),
            BodyRegions.Thighs    => Loc.T("thighs"),
            BodyRegions.Knees     => Loc.T("knees"),
            BodyRegions.Calves    => Loc.T("calves"),
            BodyRegions.Feet      => Loc.T("feet"),
            BodyRegions.Toes      => Loc.T("toes"),
            BodyRegions.Tail      => Loc.T("tail"),
            BodyRegions.Skirt     => Loc.T("skirt"),
            _                     => Loc.T("elsewhere"),
        };

    /// <summary> One option group: its heading, then every choice (checkboxes for a group with several on at once). </summary>
    private float OptionBlock(float x, float y, float w, PartKey key, OptionChip given, bool draw)
    {
        // what the session says now, every frame: the ticks, the count and each click start from this
        var o     = CurrentOption(key, given);
        var count = o.Multi ? Loc.F("{0} on", o.Automatic ? 0 : o.On.Count) : string.Empty;
        y = BlockHead(x, y, w, "opt-group/" + o.Group, o.Group, count, o.Fits, draw);
        if (o.Fits)
        {
            var auto = o.Automatic && o.On.Count > 0 ? Loc.F("Automatic ({0})", o.On[0]) : Loc.T("Automatic");
            if (ChoiceRow(new Rect(x, y, w, P(30)), $"opt/{o.Group}/auto", auto, o.Automatic, false, string.Empty, draw) && !o.Automatic)
                _s.SetOption(key, o.Group, null);
            y += P(30);
        }

        for (var i = 0; i < o.Choices.Count; ++i)
        {
            var on = !o.Automatic && o.On.Contains(o.Choices[i]);
            if (ChoiceRow(new Rect(x, y, w, P(30)), $"opt/{o.Group}/{i}", o.Choices[i], on, o.Multi, string.Empty, draw) && (o.Multi || !on))
                SetChoice(key, o, i);
            y += P(30);
        }

        return y + P(16);
    }

    /// <summary> A block's heading: the group's name (a small figure first for a group fitted to the body), a count on the right. </summary>
    private float BlockHead(float x, float y, float w, string id, string text, string right, bool fits, bool draw)
    {
        var lh = _c.LineHeight(Theme.Label);
        if (draw)
        {
            var box = new Rect(x, y, w, lh);
            Stats.Places[id] = box;
            var tx = x;
            if (fits)
            {
                Painter.Icon(_c, Icons.Bodies, new Vector2(x + P(6), y + lh / 2), P(12), Theme.Muted, 1.6f);
                tx += P(16);
                _ui.Interact(id, box, false);
                _ui.Tip(id, box, Loc.T("Picked to fit your body"));
            }

            var rw = right.Length > 0 ? _c.Measure(right, Theme.Small).X : 0;
            Painter.TextIn(_c, new Rect(tx, y, x + w - tx - (rw > 0 ? rw + P(10) : 0), lh), text, Theme.Label, Theme.Muted);
            if (rw > 0)
                Painter.TextIn(_c, new Rect(x + w - rw, y, rw, lh), right, Theme.Small, Theme.Muted);
        }

        return y + lh + P(6);
    }

    /// <summary> One choice: a round mark (one of the group) or a box (one of several), the text, a quiet hint. True when clicked. </summary>
    private bool ChoiceRow(Rect row, string id, string text, bool on, bool box, string hint, bool draw)
    {
        if (!draw)
            return false;
        var hit = new Rect(row.X - P(6), row.Y + P(1), row.W + P(12), row.H - P(2));
        Stats.Places[id] = hit;
        var resp = _ui.Interact(id, hit);
        if (resp.Hovered)
            _c.FillRect(hit, Theme.Picked, P(8));
        var mark = new Vector2(row.X + P(8), row.Center.Y);
        if (box)
        {
            var sq = new Rect(mark.X - P(8), mark.Y - P(8), P(16), P(16));
            if (on)
            {
                _c.FillRect(sq, Theme.Accent, P(4));
                Painter.Icon(_c, Icons.Check, sq.Center, P(12), Theme.OnAccent, 2.4f);
            }
            else
                _c.StrokeRect(sq, Theme.EdgeStrong, P(4), P(1.5f));
        }
        else if (on)
        {
            _c.StrokeCircle(mark, P(7.5f), Theme.Accent, P(1.5f));
            _c.FillCircle(mark, P(4), Theme.Accent);
        }
        else
            _c.StrokeCircle(mark, P(7.5f), Theme.EdgeStrong, P(1.5f));

        var tx     = row.X + P(26);
        var hw     = hint.Length > 0 ? Math.Min(_c.Measure(hint, Theme.Small).X, (row.Right - tx) / 2) : 0;
        var tw     = row.Right - tx - (hw > 0 ? hw + P(10) : 0);
        var fitted = Painter.Fit(_c, text, tw, Theme.Caption);
        Painter.TextIn(_c, new Rect(tx, row.Y, tw, row.H), fitted, Theme.Caption, on ? Theme.Text : Theme.Text.Fade(0.85f));
        if (hw > 0)
            Painter.TextIn(_c, new Rect(row.Right - hw, row.Y, hw, row.H), hint, Theme.Small, Theme.Muted);
        if (fitted != text)
            _ui.Tip(id, hit, text);
        return resp.Clicked;
    }
}
