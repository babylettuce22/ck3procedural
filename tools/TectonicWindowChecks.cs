using Ck3MapGen.AppGUI;

namespace Ck3MapGen.Tools;

/// <summary>
/// <c>--verify-tectonic-window [capture.png]</c>: opens the Tectonic window off-screen on a fresh
/// Quick page and drives it as a user would: the opening run, a land dial (live), a story dial
/// (pending, then Run the plates), Reroll and Back to defaults. Checks that each reaches the page's
/// choices and that nothing throws, and saves a capture of the window after each step when a
/// path is given. Never shows anything on the desktop and never writes the app's settings.
/// </summary>
internal static class TectonicWindowChecks
{
    private static IEnumerable<Control> Descendants(Control root)
    {
        foreach (Control child in root.Controls)
        {
            yield return child;
            foreach (var grand in Descendants(child)) yield return grand;
        }
    }

    public static int Run(string? capture)
    {
        int failures = 0;
        void Check(bool ok, string what)
        {
            Console.WriteLine((ok ? "  ok    " : "  FAIL  ") + what);
            if (!ok) failures++;
        }

        Application.EnableVisualStyles();
        Exception? crash = null;
        Application.ThreadException += (_, e) => crash ??= e.Exception;
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);

        var page = new QuickPage();

        // The map step's strip: Import heightmap first, Tectonic second.
        var strip = Descendants(page).OfType<TileStrip>().FirstOrDefault();
        var order = strip?.Controls.OfType<LaunchUi.MapTile>().Select(t => t.Name).ToList() ?? [];
        Check(order.Count > 2 && order[0] == "quickImportHeightmap" && order[1] == "quickType-" + QuickTectonics.MapTypeKey,
            $"the map strip starts Import heightmap, Tectonic ({string.Join(", ", order.Take(3))})");
        var window = new TectonicWindow(page)
        {
            StartPosition = FormStartPosition.Manual,
            Location = new Point(-20000, -20000),
            Opacity = 0,
        };

        // Pumps messages until the window settles (no run going) or the time runs out.
        bool Settle(int maxMs)
        {
            var until = DateTime.UtcNow.AddMilliseconds(maxMs);
            Thread.Sleep(200);
            while (DateTime.UtcNow < until)
            {
                Application.DoEvents();
                Thread.Sleep(30);
                if (!window.Busy) { for (int i = 0; i < 40; i++) { Application.DoEvents(); Thread.Sleep(25); } return true; }
            }
            return false;
        }

        void Capture(string tag)
        {
            if (capture is null) return;
            string path = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(capture)) ?? ".",
                Path.GetFileNameWithoutExtension(capture) + "-" + tag + ".png");
            using var bitmap = new Bitmap(window.Width, window.Height);
            window.DrawToBitmap(bitmap, new Rectangle(0, 0, window.Width, window.Height));
            bitmap.Save(path);
            Console.WriteLine($"  capture {path}");
        }

        // The finished world must slide to where the last watched frame shows the same land: the
        // shift that lines the two up best must be the slide, or within a few cells of it. They
        // never agree fully, because the last frame drawn can be a few steps old and the sea that
        // closes the map's edges moves with them. In those steps the land drifts up to three cells, so
        // the test is where the best shift is, not how much better it scores: that gap follows the
        // length of the coast, and reached 4.6 points for a slide two cells out.
        int handovers = 0;
        window.HandedOver += (last, final, by) =>
        {
            const int W = 200, H = 100, Drift = 4;
            static bool[,] Seas(Bitmap b)
            {
                var sea = new bool[H, W];
                for (int y = 0; y < H; y++)
                    for (int x = 0; x < W; x++)
                    {
                        var c = b.GetPixel((int)((x + 0.5f) / W * b.Width), (int)((y + 0.5f) / H * b.Height));
                        sea[y, x] = c.B > c.R && c.B > c.G;
                    }
                return sea;
            }
            bool[,] before = Seas(last), after = Seas(final);
            double Agree(int dx, int dy)
            {
                int same = 0;
                for (int y = 0; y < H; y++)
                    for (int x = 0; x < W; x++)
                        if (after[y, x] == before[(y - dy + 2 * H) % H, (x - dx + 2 * W) % W]) same++;
                return 100.0 * same / (W * H);
            }
            int sx = (int)MathF.Round(by.X * W), sy = (int)MathF.Round(by.Y * H);
            double slid = Agree(sx, sy), best = 0;
            int offX = 0, offY = 0;
            for (int dy = 0; dy < H; dy++)
                for (int dx = 0; dx < W; dx++)
                {
                    double agree = Agree(dx, dy);
                    if (agree <= best) continue;
                    best = agree;
                    offX = ((dx - sx) % W + W + W / 2) % W - W / 2;
                    offY = ((dy - sy) % H + H + H / 2) % H - H / 2;
                }
            Check(slid > 70 && Math.Abs(offX) <= Drift && Math.Abs(offY) <= Drift,
                $"the finished world slides onto the last watched frame ({by.X:0.00}, {by.Y:0.00}): {slid:0.0}% agree, {best:0.0}% at best ({offX}, {offY} cells away), {Agree(0, 0):0.0}% unmoved");
            if (++handovers > 1) return;
            var half = new System.Windows.Forms.Timer { Interval = 500 };
            half.Tick += (_, _) => { half.Dispose(); Capture("0-sliding"); };
            half.Start();
        };

        window.Show();
        Check(Settle(30000), "the opening run finishes");
        Check(handovers > 0, "the opening run was watched to its end");
        Check(window.FrameCount > 5, $"the opening run kept frames for the replay ({window.FrameCount})");
        Check(window.HasPreview, "the preview has a picture");
        Settle(15000);   // the replay
        Capture("1-opened");

        // A land dial goes to the page at once and does not ask for a run.
        int seed = page.Choices.Seed;
        window.SetDial("Mountain height", 90);
        Application.DoEvents();
        Check(page.Choices.Tectonics?.Height == 90, "a land dial reaches the Quick page at once");
        Check(!window.PendingRun, "a land dial does not ask for a run");
        Settle(8000);
        Capture("2-land");

        // A story dial waits for Run the plates.
        window.SetDial("Plates", 18);
        Application.DoEvents();
        Check(window.PendingRun, "a story dial asks for a run");
        Check(page.Choices.Tectonics?.Plates != 18, "a story dial does not reach the page before the run");
        Capture("3-pending");
        window.RunNow();
        Check(Settle(30000), "Run the plates finishes");
        Check(page.Choices.Tectonics?.Plates == 18, "after the run the page has the new story");
        Check(!window.PendingRun, "nothing is pending after the run");
        Settle(15000);
        Capture("4-run");

        window.SetView("Plates");
        Settle(5000);
        Check(window.Showing == (-1, "Plates"), $"the Plates view shows the finished world ({window.Showing})");
        Capture("5-plates");
        window.SetView("Relief");
        Settle(5000);

        // The map always ends on the last thing asked for: quick scrubs, a view change and a land
        // dial while frames are still being drawn must not leave an older picture behind.
        var frameSteps = window.FrameSteps;
        if (frameSteps.Count > 4)
        {
            window.ScrubTo(1);
            window.ScrubTo(2);
            window.ScrubTo(3);
            window.SetView("Heightmap");
            Settle(8000);
            Check(window.Showing == (frameSteps[3], "Heightmap"),
                $"after quick scrubs and a view change the map shows step {frameSteps[3]} as a heightmap ({window.Showing})");
            Check(window.ScrubText.StartsWith($"Step {frameSteps[3]} "), $"the slider's label names that step ({window.ScrubText})");

            window.SetDial("Mountain height", 70);   // the finished world starts drawing...
            window.ScrubTo(2);                       // ...and an earlier frame is asked for at once
            Settle(8000);
            Check(window.Showing == (frameSteps[2], "Heightmap"), $"a scrub asked for during a redraw wins ({window.Showing})");

            window.ScrubTo(frameSteps.Count - 1);
            Settle(8000);
            Check(window.Showing == (-1, "Heightmap"), $"scrubbing back to the world's step shows the finished world ({window.Showing})");
            window.SetView("Relief");
            Settle(5000);
            Check(window.Showing == (-1, "Relief") && window.ScrubText == $"Step {window.WorldStep}",
                $"back on the finished relief at step {window.WorldStep} ({window.Showing}, {window.ScrubText})");
        }

        // Keep running past where the run stopped, then Pause: the world is taken from there.
        int before = window.WorldStep;
        window.KeepRunningNow();
        var until = DateTime.UtcNow.AddMilliseconds(2500);
        while (DateTime.UtcNow < until) { Application.DoEvents(); Thread.Sleep(30); }
        Capture("7-running");
        window.PauseNow();
        Check(Settle(30000), "Pause stops the run");
        int paused = window.WorldStep;
        Check(paused > before, $"Keep running went on past step {before} (paused at {paused})");
        Check(page.Choices.Tectonics?.StoppedAt == paused, $"the page takes the world from the paused step ({page.Choices.Tectonics?.StoppedAt})");
        Check(page.Choices.Tectonics?.Steps == paused, "the generator will run to the paused step");
        Check(window.MatchesStraightRun(), "the paused world equals a run made straight to that step");
        Settle(8000);
        Capture("8-paused");

        // Use this moment: an earlier step from the replay.
        var steps = window.FrameSteps;
        int earlier = steps.Where(s => s > 0 && s < before).DefaultIfEmpty(-1).Max();
        Check(earlier > 0, $"the replay kept earlier frames ({steps.Count} frames)");
        if (earlier > 0)
        {
            window.UseStep(earlier);
            Check(Settle(30000), "Use this moment finishes");
            Check(window.WorldStep == earlier, $"the world is taken from step {earlier} ({window.WorldStep})");
            Check(page.Choices.Tectonics?.Steps == earlier, "the page has that step");
            Check(window.MatchesStraightRun(), "that world equals a run made straight to it");
            Check(!window.PendingRun, "nothing is pending after Use this moment");
            Settle(8000);
            Capture("9-moment");
        }

        // Arrange the start: steer, split, merge, paint, then run from it.
        window.StartArrangingNow();
        Check(Settle(10000) && window.Arranging, "Arrange the start opens");
        Check(window.ForecastReady && window.ForecastBoundaries > 0, $"the start's boundaries are forecast ({window.ForecastBoundaries} cells)");
        Check(!window.PendingRun, "opening Arrange changes nothing until an edit");
        Capture("10-arrange");

        var seed0 = window.SeedAt(0);
        var tip0 = window.TipAt(0);
        window.DragWith("Steer", tip0, (seed0.X - (tip0.X - seed0.X), seed0.Y - (tip0.Y - seed0.Y)));
        Settle(5000);
        Check(window.PendingRun, "steering a plate asks for a run");
        Check(page.Choices.Tectonics?.Layout is null, "the page keeps the last run's start until the arranged one is run");

        int seedsBefore = window.LayoutSeeds, platesBefore = window.LayoutPlates;
        var s1 = window.SeedAt(1);
        window.DragWith("Split", (s1.X - 0.04f, s1.Y - 0.12f), (s1.X + 0.04f, s1.Y + 0.12f));
        Settle(5000);
        Check(window.LayoutSeeds == seedsBefore + 1 && window.LayoutPlates == platesBefore + 1, $"Split adds a plate ({platesBefore} -> {window.LayoutPlates})");

        var a = window.SeedAt(2);
        var b = window.SeedAt(3);
        window.ClickWith("Merge", a);
        window.ClickWith("Merge", b);
        Settle(5000);
        Check(window.LayoutPlates == platesBefore, $"Merge joins two plates ({window.LayoutPlates})");

        string? beforeStroke = window.EditLayout;
        // Painting shows as it goes: each mouse move is cheap, and the start redraws during the
        // stroke, not after the mouse comes up.
        {
            var watch = System.Diagnostics.Stopwatch.StartNew();
            int moves = 0, drawnDuring = 0, shownBefore = window.ForecastsShown;
            window.MouseOnMap("down", (0.25f, 0.3f), "Land");
            var strokeEnds = DateTime.UtcNow.AddMilliseconds(900);
            double slowest = 0;
            while (DateTime.UtcNow < strokeEnds)
            {
                float along = moves / 40f;
                var one = System.Diagnostics.Stopwatch.StartNew();
                window.MouseOnMap("move", (0.25f + 0.2f * (along % 1f), 0.3f + 0.05f * MathF.Sin(along * 6f)), "Land");
                slowest = Math.Max(slowest, one.Elapsed.TotalMilliseconds);
                moves++;
                // A mouse sends a move every ~8 ms; between them only what is already queued runs.
                Application.DoEvents();
                Thread.Sleep(8);
            }
            drawnDuring = window.ForecastsShown - shownBefore;
            window.MouseOnMap("up", (0.45f, 0.3f), "Land");
            Console.WriteLine($"  info  stroke: {moves} moves, slowest {slowest:0.0} ms, {drawnDuring} redraws during it, {watch.ElapsedMilliseconds} ms");
            // Off-screen nothing is painted, so a move costs little here whatever it invalidates.
            // What painting the whole window costs on screen, for scale:
            var whole = System.Diagnostics.Stopwatch.StartNew();
            using (var shot = new Bitmap(window.Width, window.Height)) window.DrawToBitmap(shot, new Rectangle(0, 0, window.Width, window.Height));
            Console.WriteLine($"  info  painting the whole window takes {whole.Elapsed.TotalMilliseconds:0} ms");
            Check(drawnDuring >= 3, $"the start redraws while the land is being painted ({drawnDuring} times in 0.9 s)");
            Check(slowest < 15, $"a paint move is quick ({slowest:0.0} ms at worst)");
        }
        Check(Settle(5000), "painting land redraws the forecast");
        Check(window.ForecastCurrent, "the start shown is the start as painted");
        window.DragWith("Land", (0.4f, 0.5f), (0.6f, 0.5f));
        Check(Settle(5000), "painting land redraws the forecast");
        Check(!window.PlatesDialEnabled, "the Plates dial is locked while the start is arranged by hand");
        Capture("11-arranged");

        // Undo takes back each stroke, then the merge; Redo puts them back.
        string? painted = window.EditLayout;
        window.UndoNow();
        Check(window.EditLayout != painted && window.LayoutPlates == platesBefore, "Undo takes back the land paint");
        window.UndoNow();
        Check(window.EditLayout == beforeStroke, "a second Undo takes back the whole paced stroke in one step");
        window.UndoNow();
        Check(window.LayoutPlates == platesBefore + 1, $"a third Undo takes back the merge ({window.LayoutPlates})");
        window.RedoNow();
        window.RedoNow();
        window.RedoNow();
        Check(window.EditLayout == painted, "Redo puts all three back");
        Settle(5000);

        // Escape leaves Arrange without closing the window or dropping the arrangement.
        window.PressKey(Keys.Escape);
        Check(!window.Arranging && window.Visible && window.EditLayout == painted, "Escape leaves Arrange and keeps the arrangement");
        Check(!window.PlatesDialEnabled, "the Plates dial stays locked for the arranged start");
        window.StartArrangingNow();
        Settle(5000);

        int arrangedSeeds = window.LayoutSeeds;
        window.RunNow();
        Check(Settle(30000), "Run the plates from the arranged start finishes");
        Check(!window.Arranging, "running leaves Arrange for the relief");
        Check(window.RunStartSeeds == arrangedSeeds, $"the run started from the arranged seeds ({window.RunStartSeeds} of {arrangedSeeds})");
        Check(page.Choices.Tectonics?.Layout is not null, "the page has the arranged start");
        Check(window.MatchesStraightRun(), "the arranged world equals a run made straight from that start");
        Settle(10000);
        Capture("12-ran-arranged");

        window.SetView("Plates");
        Settle(5000);
        Capture("13-ran-arranged-plates");
        window.SetView("Relief");
        Settle(5000);

        // Discard goes back to scattered plates (pending a run) and frees the dial; Undo brings the arrangement back.
        string? ran = window.EditLayout;
        window.DiscardNow();
        Check(window.EditLayout is null && window.PlatesDialEnabled && window.PendingRun, "Discard drops the arrangement and frees the Plates dial");
        window.UndoNow();
        Check(window.EditLayout == ran && !window.PendingRun, "Undo after Discard brings the arrangement back, up to date");
        Settle(8000);

        window.Reroll();
        Check(Settle(30000), "Reroll runs a new world");
        Check(page.Choices.Tectonics?.Layout is null, "Reroll drops the arranged start");
        Check(page.Choices.Seed != seed, "Reroll changes the page's seed");

        window.ResetToDefaults();
        Check(Settle(30000), "Back to defaults runs");
        Check(page.Choices.Tectonics is { } t && t.Plates == 10 && t.Height == 50, "Back to defaults puts the defaults on the page");
        Settle(15000);
        Capture("6-defaults");

        Check(crash is null, "no exception on the window's thread" + (crash is null ? "" : $": {crash}"));
        window.Close();
        window.Dispose();
        page.Dispose();
        Console.WriteLine(failures == 0 ? "Tectonic window: all checks passed" : $"Tectonic window: {failures} check(s) FAILED");
        return failures == 0 ? 0 : 1;
    }
}
