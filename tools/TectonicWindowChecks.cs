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

        window.Show();
        Check(Settle(30000), "the opening run finishes");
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
        Capture("5-plates");
        window.SetView("Relief");
        Settle(5000);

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

        window.Reroll();
        Check(Settle(30000), "Reroll runs a new world");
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
