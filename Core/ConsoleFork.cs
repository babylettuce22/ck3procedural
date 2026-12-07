using System.Text;

namespace Ck3MapGen.Core;

/// <summary>
/// Console capture for two phases that run at the same time.
///
/// The run log is a diagnostic people read top to bottom, and several phases print counts that
/// only make sense next to the line above them — the province report, the tier tallies, the
/// forge's inventory. Two concurrent phases writing to <see cref="Console"/> interleave those
/// into something nobody can read and, worse, something that cannot be diffed against a previous
/// run. Since <see cref="RunLog"/> tees the same stream into proctool.txt, an interleaved console
/// is an interleaved permanent record too.
///
/// So neither branch prints while it runs. Each one's output is collected, and the caller replays
/// them in the order the phases used to run in, which leaves both the terminal and proctool.txt
/// byte-identical to a sequential run. That matters more than it sounds: the log is one of the two
/// regression checks this project actually has.
///
/// Routing is by <see cref="AsyncLocal{T}"/> rather than by passing a writer down, because the
/// Console.WriteLine calls are scattered through several hundred sites in the writers and none of
/// them are going to grow a parameter for this. AsyncLocal flows into the task and does not flow
/// back out, which is exactly the scoping wanted.
/// </summary>
public static class ConsoleFork
{
    private static readonly AsyncLocal<StringWriter?> Diverted = new();

    /// <summary><see cref="Console.Out"/> as <see cref="Install"/> left it — the router, as Console wrapped it.</summary>
    private static TextWriter? _installed;

    /// <summary>The writer the installed router forwards to.</summary>
    private static TextWriter? _routed;

    /// <summary>
    /// Puts the router in front of whatever <see cref="Console.Out"/> currently is. Call after
    /// <see cref="RunLog.Begin"/>, so the router sits outside the tee and a replayed buffer still
    /// reaches the run log — in replay order, not in the order the threads produced it.
    ///
    /// Called once per run by the GUI, so it has to be a no-op when the router is already in
    /// front — and to put a fresh one in front when something has replaced Console.Out since,
    /// which a flag remembering the first install could not tell apart.
    /// </summary>
    public static void Install()
    {
        if (_installed is not null && ReferenceEquals(Console.Out, _installed)) return;

        var inner = Console.Out;
        Console.SetOut(new Router(inner));
        _routed = inner;
        _installed = Console.Out;
    }

    /// <summary>
    /// Whether the router is what Console.Out is, and it forwards to <paramref name="writer"/>.
    ///
    /// For <see cref="RunLog.Begin"/>, whose tee this router sits in front of: from the second run
    /// in a session Console.Out is the router rather than the tee, and a tee that took that to mean
    /// it had been replaced would wrap a second one outside the router. Both then kept a copy —
    /// every line twice in proctool.txt, and a branch's lines three times, one of them in whatever
    /// order the threads happened to write them.
    /// </summary>
    public static bool RoutesTo(TextWriter writer)
        => _installed is not null && ReferenceEquals(Console.Out, _installed) && ReferenceEquals(_routed, writer);

    /// <summary>A branch that is running, and the output it has collected so far.</summary>
    public sealed class Branch(Task work, StringWriter buffer)
    {
        private bool _done;

        /// <summary>
        /// Waits for the branch and replays its output. Faults are rethrown after the replay, so a
        /// branch that died still says what it managed to do first — which is the only way to tell
        /// where it died.
        ///
        /// Idempotent, and the flag is set before the wait rather than after, so a branch that
        /// faulted counts as joined too. Callers pair a join at the point they need the result with
        /// an unconditional one in a finally, and neither the output nor the exception should be
        /// delivered twice: a second replay would duplicate the log, and a second throw from inside
        /// a finally would replace whatever exception was already on its way out.
        /// </summary>
        public void JoinAndReplay()
        {
            if (_done) return;
            _done = true;

            try { work.GetAwaiter().GetResult(); }
            finally { Console.Write(buffer.ToString()); }
        }
    }

    /// <summary>Starts <paramref name="work"/> on the thread pool with its output collected.</summary>
    public static Branch Start(Action work)
    {
        var buffer = new StringWriter();
        var task = Task.Run(() =>
        {
            Diverted.Value = buffer;
            try { work(); }
            finally { Diverted.Value = null; }
        });
        return new Branch(task, buffer);
    }

    /// <summary>
    /// Work running in the background whose output belongs *here* in the log, with everything the
    /// starting thread prints afterwards held back until it has been joined.
    ///
    /// For a step that is slow, that nothing downstream waits on, and that used to print in the
    /// middle of the run — the thumbnail. A <see cref="Branch"/> alone cannot keep its place: by
    /// the time it is joined the main thread has printed past it. So the main thread's own output
    /// is collected from the moment the work starts, and <see cref="Join"/> writes the work's
    /// lines first and the held ones after, which is the order a sequential run printed them in.
    /// </summary>
    public sealed class Aside : IDisposable
    {
        private readonly Task _work;
        private readonly StringWriter _own;
        private readonly StringWriter _held = new();
        private readonly StringWriter? _previous;
        private bool _done;

        internal Aside(Action work)
        {
            _own = new StringWriter();
            var own = _own;
            _work = Task.Run(() =>
            {
                Diverted.Value = own;
                try { work(); }
                finally { Diverted.Value = null; }
            });

            // After the task is started, so the task does not inherit the hold; it sets its own
            // buffer anyway. Set from a synchronous method, so the caller's context keeps it.
            _previous = Diverted.Value;
            Diverted.Value = _held;
        }

        /// <summary>
        /// Waits for the work, then releases its output and everything held behind it. Call on the
        /// thread that started it. Faults are rethrown after both have been written.
        /// </summary>
        public void Join()
        {
            if (_done) return;
            _done = true;

            Diverted.Value = _previous;
            try { _work.GetAwaiter().GetResult(); }
            finally
            {
                Console.Write(_own.ToString());
                Console.Write(_held.ToString());
            }
        }

        /// <summary>
        /// The join for the way out of a failed run: a no-op after <see cref="Join"/>, and otherwise
        /// waits without throwing, because an exception is already in flight and a second one from
        /// here would replace it.
        /// </summary>
        public void Dispose()
        {
            try { Join(); }
            catch { /* the run is already failing with the exception that matters */ }
        }
    }

    /// <summary>Starts <paramref name="work"/> in the background, holding this thread's output
    /// behind it until <see cref="Aside.Join"/>.</summary>
    public static Aside StartAside(Action work) => new(work);

    /// <summary>
    /// Runs <paramref name="work"/> here and now with its output collected into
    /// <paramref name="buffer"/>. The caller decides when that reaches the console — which is the
    /// whole point, since the branch running on this thread is usually not the one whose lines came
    /// first.
    ///
    /// The buffer is the caller's rather than a return value so that a branch which throws still
    /// leaves behind what it printed before it died. A return value would be lost with the stack,
    /// and the last few lines before a failure are most of the diagnosis.
    /// </summary>
    public static void CaptureInto(StringWriter buffer, Action work)
    {
        var previous = Diverted.Value;
        Diverted.Value = buffer;
        try { work(); }
        finally { Diverted.Value = previous; }
    }

    private sealed class Router(TextWriter inner) : TextWriter
    {
        public override Encoding Encoding => inner.Encoding;

        private TextWriter Target => Diverted.Value ?? inner;

        public override void Write(char value) => Target.Write(value);
        public override void Write(string? value) => Target.Write(value);
        public override void Write(char[] buffer, int index, int count) => Target.Write(buffer, index, count);
        public override void WriteLine() => Target.WriteLine();
        public override void WriteLine(string? value) => Target.WriteLine(value);
        public override void Flush() => inner.Flush();
    }
}
