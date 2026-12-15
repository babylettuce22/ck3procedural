using System.Text;
using Ck3MapGen.GameGui;

namespace Ck3MapGen.Io;

/// <summary>
/// An existing file, edited by source ranges rather than re-emitted by a generator. The original
/// UTF-8 BOM, whitespace, comments and unknown fields survive. Ranges always address the original
/// text; saving advances the disk baseline without invalidating the editor's bindings.
/// </summary>
public sealed class EditableWorldFile
{
    private static readonly UTF8Encoding Utf8 = new(false, true);
    private readonly Dictionary<(int Start, int Length), string> _edits = [];
    private Dictionary<(int Start, int Length), string> _savedEdits = [];
    private readonly Dictionary<GuiNode, (int Start, int End, int Body)> _ranges = [];
    public string Path { get; }
    public string Original { get; }
    public byte[] SavedBytes { get; private set; }
    public GuiDocument? Script { get; }

    /// <summary>
    /// Whether the text the ranges address is already not what is on disk: a file opened over
    /// pending text (see the constructor), until a save writes it.
    /// </summary>
    public bool Restructured { get; private set; }

    /// <summary>A file the mod does not have yet: nothing on disk to check against or back up.</summary>
    public bool IsNew { get; private set; }

    /// <summary>
    /// Where the text came from. The same as <see cref="Path"/> for a file of the mod being
    /// edited; a lower layer's file (see <see cref="Core.WorldLayers"/>) for one the mod
    /// inherits, which a save copies whole into <see cref="Path"/>, where it takes that one's place.
    /// </summary>
    public string SourcePath { get; }

    /// <summary>Whether the text is inherited from a lower layer rather than the mod's own.</summary>
    public bool Inherited => !string.Equals(SourcePath, Path, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// A file the editor shows but may not change: an inherited file, when the world is not
    /// opened to copy those into its mod. <see cref="Set"/> refuses.
    /// </summary>
    public bool ReadOnly { get; }

    /// <summary>
    /// UTF-8 when the bytes are UTF-8, else Latin-1, which maps every byte to one character and
    /// back, so a vanilla history file written in Windows-1252 still round-trips byte for byte.
    /// </summary>
    private readonly Encoding _encoding;

    private static bool Decodes(byte[] bytes)
    {
        try { Utf8.GetCharCount(bytes); return true; }
        catch (DecoderFallbackException) { return false; }
    }

    /// <summary>
    /// Opens the file at <paramref name="path"/>. With <paramref name="pending"/>, the text the
    /// editor works on is that and not the disk's: how a structural change (an entry added or
    /// removed, see <see cref="Core.WorldSurgery"/>) is carried into a reopened world without
    /// being written. The disk stays the baseline for saving, and a file that is not there at
    /// all is new.
    /// </summary>
    public EditableWorldFile(string path, bool script, string? pending = null, string? source = null, bool readOnly = false)
    {
        Path = System.IO.Path.GetFullPath(path);
        SourcePath = source is null ? Path : System.IO.Path.GetFullPath(source);
        ReadOnly = readOnly;
        IsNew = !File.Exists(Path);
        SavedBytes = IsNew ? [] : File.ReadAllBytes(Path);
        // A file read from a lower layer (the game, under a mod) is the text the editor starts
        // from, while the place it saves to does not have it yet: the first save copies it there.
        byte[] text = ReferenceEquals(SourcePath, Path) || SourcePath == Path ? SavedBytes
            : File.Exists(SourcePath) ? File.ReadAllBytes(SourcePath) : [];
        _encoding = Decodes(text) ? Utf8 : System.Text.Encoding.Latin1;
        Original = pending ?? _encoding.GetString(text);
        Restructured = pending is not null && (IsNew || !_encoding.GetBytes(pending).AsSpan().SequenceEqual(SavedBytes));
        if (!script) return;
        Script = GuiParser.Parse(Original, Path);
        if (Script.Print() != Original)
            throw new FormatException($"Cannot open losslessly: {Path}");
        int offset = 0;
        foreach (var root in Script.Roots) Index(root, ref offset);
    }

    private void Index(GuiNode node, ref int offset)
    {
        offset += node.LeadingTrivia?.Length ?? 0;
        int start = offset;
        offset += node.SourceHead.Length;
        int body = offset;
        if (node.IsBlock)
        {
            body = ++offset;
            foreach (var child in node.Children) Index(child, ref offset);
            offset += (node.TrailingTrivia?.Length ?? 0) + 1;
        }
        _ranges.Add(node, (start, offset, body));
    }

    public (int Start, int Length) ValueRange(GuiNode node)
    {
        var span = _ranges[node];
        if (node.IsBlock) return (span.Body, span.End - 1 - span.Body);
        if (node.Value is null) throw new ArgumentException("This node has no value.");
        return (span.End - node.Value.Length, node.Value.Length);
    }

    public (int Start, int Length) NodeRange(GuiNode node)
    {
        var span = _ranges[node];
        return (span.Start, span.End - span.Start);
    }

    public string Read((int Start, int Length) range)
        => _edits.GetValueOrDefault(range, Original.Substring(range.Start, range.Length));

    public void Set((int Start, int Length) range, string value)
    {
        if (ReadOnly && value != Read(range))
            throw new ArgumentException($"{System.IO.Path.GetFileName(SourcePath)} comes from a lower layer ({SourcePath}) and this world is not opened to copy it into the mod.");
        if (value == Original.Substring(range.Start, range.Length)) _edits.Remove(range);
        else
        {
            if (_edits.Keys.Any(r => r != range && r.Start < range.Start + range.Length
                    && range.Start < r.Start + r.Length))
                throw new InvalidOperationException("These edits overlap. Reopen the world before continuing.");
            _edits[range] = value;
        }
    }

    // --- Moving a node -----------------------------------------------------------------------
    //
    // A structural edit: a whole node (a county's block, say) lifted out of where it is and set
    // down as the last child of another block. Like a value edit it is recorded against the
    // original text and only happens in Render, so every range handed out before it stays good,
    // including those of fields inside the moved node. In order of making, because two nodes
    // moved into the same block land in that order.

    private readonly List<((int Start, int Length) Cut, int To)> _moves = [];
    private List<((int Start, int Length) Cut, int To)> _savedMoves = [];

    /// <summary>A node with the whitespace and comments leading up to it: what a move lifts out.</summary>
    public (int Start, int Length) CutRange(GuiNode node)
    {
        var span = _ranges[node];
        int start = span.Start - (node.LeadingTrivia?.Length ?? 0);
        return (start, span.End - start);
    }

    /// <summary>Where a new last child of <paramref name="block"/> goes: after its children, before its closing brace.</summary>
    public int AppendPoint(GuiNode block)
    {
        if (!block.IsBlock) throw new ArgumentException("Only a block has children.");
        return _ranges[block].End - 1 - (block.TrailingTrivia?.Length ?? 0);
    }

    /// <summary>
    /// Moves what <paramref name="cut"/> covers to <paramref name="to"/>, or back to where the
    /// file has it when <paramref name="to"/> is null. A later move of the same node replaces the
    /// earlier one.
    /// </summary>
    public void Move((int Start, int Length) cut, int? to)
    {
        if (ReadOnly && to is not null)
            throw new ArgumentException($"{System.IO.Path.GetFileName(SourcePath)} comes from a lower layer and this world is not opened to copy it into the mod.");
        _moves.RemoveAll(m => m.Cut == cut);
        if (to is not { } point) return;
        if (point >= cut.Start && point <= cut.Start + cut.Length)
            throw new InvalidOperationException("A block cannot be moved inside itself.");
        _moves.Add((cut, point));
    }

    // --- Added localisation lines ------------------------------------------------------------
    //
    // Text for a key the file does not have, kept by key since there is no range for it, and
    // written after everything else. Only for localisation files.

    private readonly SortedDictionary<string, string> _lines = new(StringComparer.Ordinal);
    private Dictionary<string, string> _savedLines = [];

    /// <summary>The text of a line added with <see cref="SetLine"/>, or null.</summary>
    public string? Line(string key) => _lines.GetValueOrDefault(key);

    /// <summary>Adds a localisation line for a key the file does not have, or takes it out again when <paramref name="value"/> is null.</summary>
    public void SetLine(string key, string? value)
    {
        if (ReadOnly) throw new ArgumentException($"{System.IO.Path.GetFileName(SourcePath)} comes from a lower layer and is not changed.");
        if (value is null) _lines.Remove(key);
        else _lines[key] = value;
    }

    /// <summary>Puts an added line back to what the last save had.</summary>
    public void RevertLine(string key) => SetLine(key, _savedLines.GetValueOrDefault(key));

    private static bool SameLines(IReadOnlyDictionary<string, string> a, IReadOnlyDictionary<string, string> b)
        => a.Count == b.Count && a.All(l => b.TryGetValue(l.Key, out string? value) && value == l.Value);

    private void SetLines(Dictionary<string, string> lines)
    {
        _lines.Clear();
        foreach (var (key, value) in lines) _lines.Add(key, value);
    }

    public string Render()
    {
        string body = RenderBody();
        if (_lines.Count == 0 && _savedLines.Count == 0) return body;
        var text = new StringBuilder(body.Length == 0 ? "﻿l_english:\n" : body);
        if (text[^1] != '\n') text.Append('\n');
        foreach (var (key, value) in _lines) text.Append($" {key}:0 \"{value}\"\n");
        return text.ToString();
    }

    private string RenderBody()
    {
        var text = new StringBuilder(Original.Length + 64);
        if (_moves.Count == 0)
        {
            text.Append(Original);
            foreach (var (range, value) in _edits.OrderByDescending(e => e.Key.Start))
                text.Remove(range.Start, range.Length).Insert(range.Start, value);
            return text.ToString();
        }

        var edits = _edits.OrderBy(e => e.Key.Start).ToList();
        Emit(0, Original.Length, null);
        return text.ToString();

        // The original text from a to b with everything done to it: values replaced, moved nodes
        // left out, and nodes moved to a point in here written at it — each of those rendered the
        // same way, since a moved duchy may itself have gained or lost a county.
        void Emit(int a, int b, (int Start, int Length)? self)
        {
            var events = new List<(int At, int Kind, int Index)>();
            for (int i = 0; i < _moves.Count; i++)
            {
                var (cut, to) = _moves[i];
                if (to >= a && to < b || to == b && self is null) events.Add((to, 0, i));
                if (cut != self && cut.Start >= a && cut.Start + cut.Length <= b) events.Add((cut.Start, 1, i));
            }
            for (int i = 0; i < edits.Count; i++)
                if (edits[i].Key.Start >= a && edits[i].Key.Start + edits[i].Key.Length <= b) events.Add((edits[i].Key.Start, 2, i));

            int pos = a;
            foreach (var (at, kind, index) in events.OrderBy(e => e.At).ThenBy(e => e.Kind).ThenBy(e => e.Index))
            {
                if (at < pos) continue;   // inside something already left out or replaced
                text.Append(Original, pos, at - pos);
                pos = at;
                if (kind == 0) Emit(_moves[index].Cut.Start, _moves[index].Cut.Start + _moves[index].Cut.Length, _moves[index].Cut);
                else if (kind == 1) pos = at + _moves[index].Cut.Length;
                else
                {
                    text.Append(edits[index].Value);
                    pos = at + edits[index].Key.Length;
                }
            }
            text.Append(Original, pos, b - pos);
        }
    }

    public byte[] Bytes() => _encoding.GetBytes(Render());
    // Compared by edit table rather than by re-rendering the file: this is asked after every
    // property change for every loaded file, and the character history alone is megabytes.
    public bool Changed => Restructured || _edits.Count != _savedEdits.Count
        || _edits.Any(e => !_savedEdits.TryGetValue(e.Key, out string? saved) || saved != e.Value)
        || !_moves.SequenceEqual(_savedMoves) || !SameLines(_lines, _savedLines);
    public void Revert()
    {
        SetLines(_savedLines);
        _edits.Clear();
        foreach (var edit in _savedEdits) _edits.Add(edit.Key, edit.Value);
        _moves.Clear();
        _moves.AddRange(_savedMoves);
    }
    public void RevertRange((int Start, int Length) range)
    {
        if (_savedEdits.TryGetValue(range, out string? value)) _edits[range] = value;
        else _edits.Remove(range);
    }
    /// <summary>Everything done to the file and not what it was done to: cheap to keep many of.</summary>
    public sealed record State(Dictionary<(int Start, int Length), string> Edits, List<((int Start, int Length) Cut, int To)> Moves,
        Dictionary<string, string> Lines)
    {
        public static readonly State None = new([], [], []);
    }

    /// <summary>The edits as they stand, for an undo step. A file nothing has been done to shares <see cref="State.None"/>.</summary>
    public State Capture() => _edits.Count == 0 && _moves.Count == 0 && _lines.Count == 0
        ? State.None : new(new(_edits), [.. _moves], new(_lines));

    public bool Is(State state) => _edits.Count == state.Edits.Count
        && _edits.All(e => state.Edits.TryGetValue(e.Key, out string? value) && value == e.Value)
        && _moves.SequenceEqual(state.Moves) && SameLines(_lines, state.Lines);

    public void Restore(State state)
    {
        _edits.Clear();
        foreach (var edit in state.Edits) _edits.Add(edit.Key, edit.Value);
        _moves.Clear();
        _moves.AddRange(state.Moves);
        SetLines(state.Lines);
    }

    public void Accept(byte[] bytes)
    {
        SavedBytes = bytes;
        Restructured = false;
        IsNew = false;
        _savedEdits = new(_edits);
        _savedMoves = [.. _moves];
        _savedLines = new(_lines);
    }
}
