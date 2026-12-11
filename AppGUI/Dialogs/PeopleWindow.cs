using System.Drawing.Drawing2D;
using Ck3MapGen.Core;

namespace Ck3MapGen.AppGUI;

/// <summary>
/// The people of an opened world: everyone in its character history in a searchable list, and
/// for whoever is picked, their family drawn as a tree — grandparents, parents, spouses and
/// children — with the actions that change it. Clicking anyone in the tree moves to them, so a
/// dynasty is walked by clicking through it.
///
/// Every action here is a structural edit (<see cref="WorldSurgery"/>): a person added or
/// removed, a parent, a marriage, a trait, a date, a title granted. Each reopens the world over
/// the changed text, so the window is handed a new view after each one (<see cref="Retarget"/>)
/// and keeps its place by character id. The values an inspector already edits in place — name,
/// skills, culture, faith, gold — stay there, behind Edit.
/// </summary>
internal sealed class PeopleWindow : ChromeForm
{
    private readonly MainForm _host;
    private LoadedWorldView? _view;
    private List<WorldEntry> _shown = [];
    private Dictionary<string, List<string>> _holds = [];
    private string? _focus;
    private bool _selecting;

    private readonly TextBox _search = new()
    {
        Dock = DockStyle.Top, BorderStyle = BorderStyle.FixedSingle, BackColor = Theme.Surface, ForeColor = Theme.Text, Font = Theme.Ui,
        PlaceholderText = "Search by name, house, title or id",
    };

    private readonly ListView _list = new()
    {
        Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true, MultiSelect = false, HideSelection = false, VirtualMode = true,
        BorderStyle = BorderStyle.None, BackColor = Theme.Surface, ForeColor = Theme.Text, Font = Theme.Ui, HeaderStyle = ColumnHeaderStyle.Nonclickable,
    };

    private readonly FamilyTree _tree = new() { Dock = DockStyle.Fill };

    private readonly Label _facts = new()
    {
        Dock = DockStyle.Bottom, AutoSize = false, Height = Dpi.S(58), ForeColor = Theme.TextDim, Font = Theme.Ui,
        Padding = Dpi.Pad(10, 6, 10, 4), BackColor = Theme.Surface,
    };

    private readonly FlowLayoutPanel _actions = new()
    {
        Dock = DockStyle.Bottom, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Padding = Dpi.Pad(6, 4, 6, 6), BackColor = Theme.Surface,
    };

    private readonly List<Button> _personActions = [];

    public PeopleWindow(MainForm host)
    {
        _host = host;
        Text = "People";
        StartPosition = FormStartPosition.Manual;
        Size = Dpi.S(1180, 640);
        MinimumSize = Dpi.S(860, 460);
        BackColor = Theme.Background;
        ForeColor = Theme.Text;
        Font = Theme.Ui;
        ShowInTaskbar = false;
        ShowIcon = false;
        MinimizeBox = false;
        KeyPreview = true;

        _list.Columns.Add("Name", Dpi.S(130));
        _list.Columns.Add("House", Dpi.S(100));
        _list.Columns.Add("Lived", Dpi.S(70));
        _list.Columns.Add("Holds", Dpi.S(160));
        _list.RetrieveVirtualItem += (_, e) => e.Item = Row(_shown[e.ItemIndex]);
        _list.SelectedIndexChanged += (_, _) =>
        {
            if (_selecting || _list.SelectedIndices.Count == 0) return;
            Show(_shown[_list.SelectedIndices[0]].Key, fromList: true);
        };
        _list.DoubleClick += (_, _) => { if (Person is { } p) _host.InspectLoadedEntry(p); };
        _search.TextChanged += (_, _) => Fill();

        _tree.Picked += id => Show(id);
        _tree.EmptyParent += mother => SetParent(mother);
        _tree.Opened += id => { if (World?.Characters.GetValueOrDefault(id) is { } entry) _host.InspectLoadedEntry(entry); };

        Add("New person…", 96, false, NewPerson, "Add someone to the world's history, unrelated to anyone until you say so.");
        Add("New dynasty…", 100, false, NewDynasty, "A new dynasty with its founding house, to put people in.");
        Add("Edit…", 60, true, () => { if (Person is { } p) _host.InspectLoadedEntry(p); }, "Name, skills, culture, faith and starting gold, in the inspector. Double-clicking someone does the same.");
        Add("New child…", 88, true, NewChild, "A child of this person, and of their spouse if they have one.");
        Add("Marry…", 66, true, Marry, "Marry this person to someone on a date.");
        Add("Unmarry…", 76, true, Unmarry, "Remove one of this person's marriages.");
        Add("Trait…", 60, true, AddTrait, "Give this person a trait.");
        Add("Remove trait…", 100, true, RemoveTrait, "Take one of this person's traits away.");
        Add("Born…", 60, true, () => SetDate(death: false), "Change the birth date.");
        Add("Died…", 60, true, () => SetDate(death: true), "Set the death date, or clear it for someone alive at the start.");
        Add("House…", 64, true, SetHouse, "Move this person to another house, or make them lowborn.");
        Add("Grant title…", 92, true, Grant, "Make this person the holder of a title at the start date.");
        Add("Take title…", 86, true, Take, "Leave one of this person's titles with no holder.");
        Add("Liege…", 62, true, SetLiege, "Choose which title one of this person's titles answers to, or make it independent.");
        Add("Delete", 62, true, Delete, "Remove this person from the history, with the family links that name them.");

        var left = new Panel { Dock = DockStyle.Left, Width = Dpi.S(500), BackColor = Theme.Surface, Padding = Dpi.Pad(8, 8, 8, 0) };
        left.Controls.Add(_list);
        left.Controls.Add(new Panel { Dock = DockStyle.Top, Height = Dpi.S(6), BackColor = Theme.Surface });
        left.Controls.Add(_search);

        Controls.Add(_tree);
        Controls.Add(_facts);
        Controls.Add(new Panel { Dock = DockStyle.Bottom, Height = 1, BackColor = Theme.Border });
        Controls.Add(_actions);
        Controls.Add(new Panel { Dock = DockStyle.Left, Width = 1, BackColor = Theme.Border });
        Controls.Add(left);
        Controls.Add(new Panel { Dock = DockStyle.Top, Height = 1, BackColor = Theme.Border });
        Controls.Add(CaptionBar = new TitleBar(this));
        WheelFollowsMouse.Install();
    }

    private void Add(string text, int width, bool person, Action action, string tip)
    {
        var button = Theme.MakeButton(text, width);
        button.Click += (_, _) => action();
        _host.Tips.SetToolTip(button, tip);
        _actions.Controls.Add(button);
        if (person) _personActions.Add(button);
    }

    protected override void OnLoad(EventArgs e)
    {
        base.OnLoad(e);
        Theme.ApplyTitleBar(this);
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (e.CloseReason == CloseReason.UserClosing) { e.Cancel = true; Hide(); return; }
        base.OnFormClosing(e);
    }

    protected override bool ProcessCmdKey(ref Message message, Keys key)
    {
        if (!_search.Focused && _host.HandleLoadedKey(key)) return true;
        return base.ProcessCmdKey(ref message, key);
    }

    private LoadedWorld? World => _view?.World;
    private WorldEntry? Person => _focus is not null ? World?.Characters.GetValueOrDefault(_focus) : null;

    // --- The world it shows -----------------------------------------------------------------------

    /// <summary>Points the window at a view of the world: the first time, and again after every restructure, undo or revert.</summary>
    public void Retarget(LoadedWorldView? view)
    {
        _view = view;
        _holds = [];
        if (view is not null)
            foreach (var (title, holder) in view.World.Holders)
                (_holds.TryGetValue(holder, out var list) ? list : _holds[holder] = []).Add(title);
        _tree.SetWorld(view?.World);
        Fill();
        Show(_focus is not null && view?.World.Characters.ContainsKey(_focus) == true ? _focus : _shown.FirstOrDefault()?.Key);
    }

    /// <summary>Values changed in place (a rename in the inspector): the rows and the tree redraw.</summary>
    public void RefreshValues()
    {
        if (_view is null) return;
        _list.Invalidate();
        Show(_focus);
    }

    private void Fill()
    {
        var world = World;
        string query = _search.Text.Trim();
        IEnumerable<WorldEntry> people = world is null ? [] : world.Characters.Values;
        if (query.Length > 0)
            people = people.Where(c => c.Name.Contains(query, StringComparison.OrdinalIgnoreCase) || c.Key.Contains(query, StringComparison.OrdinalIgnoreCase)
                                       || HouseName(c).Contains(query, StringComparison.OrdinalIgnoreCase)
                                       || Held(c).Any(t => t.Contains(query, StringComparison.OrdinalIgnoreCase)));
        // Rulers first, the grandest at the top; everyone else by name.
        _shown = [.. people.OrderByDescending(c => _holds.GetValueOrDefault(c.Key)?.Max(Rank) ?? -1).ThenBy(c => c.Name, StringComparer.OrdinalIgnoreCase)];
        _selecting = true;
        _list.VirtualListSize = _shown.Count;
        _list.SelectedIndices.Clear();
        _list.Invalidate();
        _selecting = false;
        SelectInList();
        Text = world is null ? "People" : $"People — {_shown.Count:N0} of {world.Characters.Count:N0}";
    }

    private static int Rank(string title) => "bcdkeh".IndexOf(title[0]);

    private ListViewItem Row(WorldEntry c)
    {
        var item = new ListViewItem(c.Name);
        item.SubItems.Add(HouseName(c));
        item.SubItems.Add(Years(c));
        item.SubItems.Add(string.Join(", ", Held(c)));
        if (c.Value("Death date").Length > 0) item.ForeColor = Theme.TextDim;
        return item;
    }

    private string HouseName(WorldEntry c) => World?.Houses.GetValueOrDefault(c.Value("dynasty_house"))?.Name ?? "";

    private IEnumerable<string> Held(WorldEntry c)
        => (_holds.GetValueOrDefault(c.Key) ?? []).OrderByDescending(Rank).Select(t => World!.Titles.GetValueOrDefault(t)?.Name ?? t);

    internal static string Years(WorldEntry c)
    {
        static string Year(string date) => date.Split('.')[0];
        string born = Year(c.Value("Birth date")), died = Year(c.Value("Death date"));
        return born.Length == 0 && died.Length == 0 ? "" : $"{born}–{died}";
    }

    private void SelectInList()
    {
        int at = _focus is null ? -1 : _shown.FindIndex(c => c.Key == _focus);
        _selecting = true;
        _list.SelectedIndices.Clear();
        if (at >= 0)
        {
            _list.SelectedIndices.Add(at);
            _list.EnsureVisible(at);
        }
        _selecting = false;
    }

    /// <summary>Moves the window to one person.</summary>
    public void Show(string? id, bool fromList = false)
    {
        _focus = id;
        _tree.SetPerson(id);
        if (!fromList) SelectInList();
        var person = Person;
        foreach (var button in _personActions) button.Enabled = person is not null;
        if (person is null || World is not { } world) { _facts.Text = ""; return; }

        string Named(string kind, string key) => world.Entries.FirstOrDefault(e => e.Kind == kind && e.Key == key)?.Name ?? key;
        var traits = Traits(person).Select(world.TraitName).ToList();
        string held = string.Join("; ", (_holds.GetValueOrDefault(person.Key) ?? []).OrderByDescending(Rank)
            .Select(t => (world.Titles.GetValueOrDefault(t)?.Name ?? t) + (world.Lieges.GetValueOrDefault(t) is { } liege ? $" (under {world.Titles.GetValueOrDefault(liege)?.Name ?? liege})" : "")));
        _facts.Text = $"{person.Name} {HouseName(person)}  ·  {(person.Value("female") == "yes" ? "woman" : "man")}  ·  {Named("Culture", person.Value("culture"))}  ·  {Named("Faith", person.Value("religion"))}  ·  {person.Key}\n"
                      + $"Traits: {(traits.Count == 0 ? "none" : string.Join(", ", traits))}\n"
                      + "Holds: " + (held.Length > 0 ? held : "nothing");
    }

    // --- Choices ----------------------------------------------------------------------------------

    private IReadOnlyList<(string Key, string Label)> People(Func<WorldEntry, bool> which)
        => [.. World!.Characters.Values.Where(which).OrderBy(c => c.Name, StringComparer.OrdinalIgnoreCase)
            .Select(c => (c.Key, $"{c.Name} {HouseName(c)} ({Years(c)})  [{c.Key}]"))];

    private IReadOnlyList<(string Key, string Label)> Kind(string kind, IEnumerable<string> inherited)
        => [.. World!.Entries.Where(e => e.Kind == kind).Select(e => (e.Key, $"{e.Name}  [{e.Key}]")), .. inherited.Select(k => (k, k + " (vanilla)"))];

    private IReadOnlyList<(string Key, string Label)> Cultures => Kind("Culture", World!.InheritedCultures);
    private IReadOnlyList<(string Key, string Label)> Faiths => Kind("Faith", World!.InheritedFaiths);

    private IReadOnlyList<(string Key, string Label)> Houses
        => [.. World!.Houses.Values.OrderBy(h => h.Name, StringComparer.OrdinalIgnoreCase).Select(h => (h.Key, $"{h.Name}  [{h.Key}]"))];

    private IReadOnlyList<(string Key, string Label)> Titles(Func<string, bool> which)
        => [.. World!.Titles.Values.Where(t => which(t.Key)).OrderByDescending(t => Rank(t.Key)).ThenBy(t => t.Name, StringComparer.OrdinalIgnoreCase)
            .Select(t => (t.Key, $"{t.Name}  [{t.Key}]"))];

    private string DefaultBirth(int age)
        => int.TryParse(World!.StartDate.Split('.')[0], out int year) && World.StartDate != LoadedWorld.NoStartDate ? $"{Math.Max(1, year - age)}.1.1" : "1.1.1";

    private bool Run(string label, Action<WorldSurgery> change, string? thenShow = null)
    {
        if (!_host.RunSurgery(label, change)) return false;
        if (thenShow is not null) Show(thenShow);
        return true;
    }

    // --- Actions ----------------------------------------------------------------------------------

    private void NewPerson()
    {
        if (World is null) return;
        var like = Person;
        var a = AskDialog.Ask(this, "New person", null, "Add",
            new AskField("Name:"), new AskField("A woman:", Tick: true),
            new AskField("Culture:", like?.Value("culture") ?? "", Cultures), new AskField("Faith:", like?.Value("religion") ?? "", Faiths),
            new AskField("House:", "", Houses, Optional: true),
            new AskField("Born:", DefaultBirth(30)), new AskField("Died:", "", Optional: true));
        if (a is null) return;
        string id = "";
        if (Run($"Add {a[0]}", s => id = s.AddCharacter(new(a[0], a[1] == "yes", a[2], a[3], a[5]) { House = Nullable(a[4]), Death = Nullable(a[6]) })))
            Show(id);
    }

    private void NewChild()
    {
        if (Person is not { } parent || World is not { } world) return;
        bool mother = parent.Value("female") == "yes";
        string? other = world.SpousesOf(parent.Key).FirstOrDefault(world.Characters.ContainsKey);
        string? father = mother ? other : parent.Key, mum = mother ? parent.Key : other;
        string house = (father is not null ? world.Characters[father].Value("dynasty_house") : "") is { Length: > 0 } h ? h : parent.Value("dynasty_house");
        var a = AskDialog.Ask(this, $"New child of {parent.Name}", null, "Add",
            new AskField("Name:"), new AskField("A daughter:", Tick: true),
            new AskField("Father:", father ?? "", People(c => c.Value("female") != "yes"), Optional: true),
            new AskField("Mother:", mum ?? "", People(c => c.Value("female") == "yes"), Optional: true),
            new AskField("House:", house, Houses, Optional: true),
            new AskField("Born:", DefaultBirth(10)));
        if (a is null) return;
        string id = "";
        if (Run($"Add {a[0]}, child of {parent.Name}", s => id = s.AddCharacter(
                new(a[0], a[1] == "yes", parent.Value("culture"), parent.Value("religion"), a[5]) { Father = Nullable(a[2]), Mother = Nullable(a[3]), House = Nullable(a[4]) })))
            Show(id);
    }

    private void NewDynasty()
    {
        if (World is null) return;
        var a = AskDialog.Ask(this, "New dynasty", "A dynasty and its founding house share the name. Put people in it with House… or as you add them.", "Add",
            new AskField("Name:"), new AskField("Culture:", Person?.Value("culture") ?? "", Cultures));
        if (a is not null) Run($"Add the dynasty {a[0]}", s => s.AddDynasty(a[0], a[1]));
    }

    private void SetParent(bool mother)
    {
        if (Person is not { } person) return;
        string key = mother ? "mother" : "father";
        var a = AskDialog.Ask(this, $"{(mother ? "Mother" : "Father")} of {person.Name}", "Leave it empty for none.", "Set",
            new AskField(mother ? "Mother:" : "Father:", person.Value(key), People(c => c.Key != person.Key && (c.Value("female") == "yes") == mother), Optional: true));
        if (a is not null) Run($"{person.Name}: {key}", s => s.SetCharacterLine(person.Key, key, Nullable(a[0])));
    }

    private void Marry()
    {
        if (Person is not { } person) return;
        var a = AskDialog.Ask(this, $"Marry {person.Name}", null, "Marry",
            new AskField("To:", "", People(c => c.Key != person.Key)), new AskField("On:", DefaultBirth(5)));
        if (a is not null) Run($"{person.Name} marries {World!.Characters[a[0]].Name}", s => s.Marry(person.Key, a[0], a[1]));
    }

    private void Unmarry()
    {
        if (Person is not { } person || World is not { } world) return;
        var spouses = world.SpousesOf(person.Key);
        if (spouses.Count == 0) { Tell($"{person.Name} is not married."); return; }
        string? spouse = spouses[0];
        if (spouses.Count > 1)
            spouse = AskDialog.Ask(this, $"Unmarry {person.Name}", null, "Unmarry",
                new AskField("From:", spouses[0], People(c => spouses.Contains(c.Key))))?[0];
        if (spouse is not null) Run($"{person.Name}: marriage removed", s => s.Unmarry(person.Key, spouse));
    }

    private void AddTrait()
    {
        if (Person is not { } person || World is not { } world) return;
        var has = Traits(person).ToHashSet(StringComparer.Ordinal);
        // Grouped by category, then by the name the game shows, so a dropped-down list reads as the game's own.
        var choices = world.Traits.Where(t => !has.Contains(t.Key))
            .Select(t => (t.Key, Label: $"{world.TraitName(t.Key)} · {(t.Category.Length > 0 ? t.Category : "other")}  [{t.Key}]"))
            .ToList();
        var a = AskDialog.Ask(this, $"Trait for {person.Name}",
            choices.Count > 0
                ? "Pick from the list or start typing a name. A key the list does not have (a trait from another mod) is taken as typed."
                : "A CK3 trait key: brave, just, education_martial_3, beauty_good_2. The game's trait list could not be read for this world.",
            "Give", new AskField("Trait:", "", choices, Open: true));
        if (a is not null) Run($"{person.Name}: trait {world.TraitName(a[0])}", s => s.SetTrait(person.Key, a[0], true));
    }

    private static IEnumerable<string> Traits(WorldEntry person)
        => person.Fields.Where(f => f.Name == "trait" || f.Name.StartsWith("trait ")).Select(f => f.Read()).Distinct();

    private void RemoveTrait()
    {
        if (Person is not { } person) return;
        var traits = Traits(person).ToList();
        if (traits.Count == 0) { Tell($"{person.Name} has no traits."); return; }
        var world = World!;
        var a = AskDialog.Ask(this, $"Remove a trait from {person.Name}", null, "Remove",
            new AskField("Trait:", traits[0], [.. traits.Select(t => (t, $"{world.TraitName(t)}  [{t}]"))]));
        if (a is not null) Run($"{person.Name}: trait {world.TraitName(a[0])} removed", s => s.SetTrait(person.Key, a[0], false));
    }

    private void SetDate(bool death)
    {
        if (Person is not { } person) return;
        string field = death ? "Death date" : "Birth date";
        var a = AskDialog.Ask(this, $"{(death ? "Death" : "Birth")} of {person.Name}", death ? "Year.month.day. Leave it empty for someone alive at the start." : "Year.month.day.", "Set",
            new AskField(death ? "Died:" : "Born:", person.Value(field), Optional: death));
        if (a is not null) Run($"{person.Name}: {(death ? "died" : "born")} {(a[0].Length == 0 ? "(cleared)" : a[0])}", s => s.SetLifeDate(person.Key, death, Nullable(a[0])));
    }

    private void SetHouse()
    {
        if (Person is not { } person) return;
        var a = AskDialog.Ask(this, $"House of {person.Name}", "Leave it empty for a lowborn.", "Set", new AskField("House:", person.Value("dynasty_house"), Houses, Optional: true));
        if (a is not null) Run($"{person.Name}: house", s => s.SetCharacterLine(person.Key, "dynasty_house", Nullable(a[0])));
    }

    private void Grant()
    {
        if (Person is not { } person || World is not { } world) return;
        var a = AskDialog.Ask(this, $"Grant a title to {person.Name}",
            "They hold it from the start date. Whoever held it no longer does; a county's baronies stay as they are.", "Grant",
            new AskField("Title:", "", Titles(k => k[0] != 'b')));
        if (a is null) return;
        string was = world.Holders.GetValueOrDefault(a[0]) is { } holder ? $" (was {world.Characters.GetValueOrDefault(holder)?.Name ?? holder})" : "";
        Run($"{world.Titles[a[0]].Name} to {person.Name}{was}", s => s.SetHolder(a[0], person.Key));
    }

    private void Take()
    {
        if (Person is not { } person || World is not { } world) return;
        var held = _holds.GetValueOrDefault(person.Key) ?? [];
        if (held.Count == 0) { Tell($"{person.Name} holds nothing."); return; }
        var a = AskDialog.Ask(this, $"Take a title from {person.Name}", "It is left with no holder. Grant it to someone else to hand it on.", "Take",
            new AskField("Title:", held.OrderByDescending(Rank).First(), Titles(held.Contains)));
        if (a is not null) Run($"{world.Titles[a[0]].Name}: no holder", s => s.SetHolder(a[0], null));
    }

    private void SetLiege()
    {
        if (Person is not { } person || World is not { } world) return;
        var held = _holds.GetValueOrDefault(person.Key) ?? [];
        if (held.Count == 0) { Tell($"{person.Name} holds nothing."); return; }
        string first = held.OrderByDescending(Rank).First();
        var a = AskDialog.Ask(this, $"Liege of {person.Name}", "The title their title answers to at the start date. Leave it empty for an independent ruler.", "Set",
            new AskField("Their title:", first, Titles(held.Contains)),
            new AskField("Answers to:", world.Lieges.GetValueOrDefault(first) ?? "", Titles(k => k[0] is 'd' or 'k' or 'e' or 'h'), Optional: true));
        if (a is not null) Run($"{world.Titles[a[0]].Name}: liege", s => s.SetLiege(a[0], Nullable(a[1])));
    }

    private void Delete()
    {
        if (Person is not { } person) return;
        if (MessageBox.Show(this, $"Remove {person.Name} from the world's history?\n\nThe lines naming them as a parent or spouse go with them. Undo brings them back.",
                "Delete", MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK) return;
        Run($"Remove {person.Name}", s => s.DeleteCharacter(person.Key));
    }

    private void Tell(string what) => MessageBox.Show(this, what, Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
    private static string? Nullable(string value) => value.Length == 0 ? null : value;

    // --- The tree ---------------------------------------------------------------------------------

    /// <summary>
    /// One person's family, drawn: grandparents and parents above, spouses beside, children below.
    /// A box is a click away from being the person in the middle; an empty parent's box is the
    /// way to name one.
    /// </summary>
    private sealed class FamilyTree : Control
    {
        public event Action<string>? Picked;
        public event Action<string>? Opened;
        public event Action<bool>? EmptyParent;

        private LoadedWorld? _world;
        private string? _focus;
        private readonly List<(Rectangle Box, string? Id, bool Mother)> _hits = [];

        public void SetWorld(LoadedWorld? world) { _world = world; Invalidate(); }
        public void SetPerson(string? id) { _focus = id; Invalidate(); }

        public FamilyTree()
        {
            DoubleBuffered = true;
            ResizeRedraw = true;
            BackColor = Theme.Background;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            _hits.Clear();
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            if (_world is not { } world || _focus is null || !world.Characters.TryGetValue(_focus, out var person))
            {
                TextRenderer.DrawText(g, "Pick someone from the list", Theme.Ui, ClientRectangle, Theme.TextDim, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
                return;
            }

            // Four boxes across is the widest row with a fixed shape (the grandparents), so the boxes
            // narrow to keep that in view.
            int bh = Dpi.S(42), gap = Dpi.S(14), rowGap = Dpi.S(30), pad = Dpi.S(14);
            int bw = Math.Clamp((ClientSize.Width - 2 * pad - 3 * gap) / 4, Dpi.S(96), Dpi.S(170));
            int cx = ClientSize.Width / 2, pitch = bw + gap;
            int y0 = pad, y1 = y0 + bh + rowGap, y2 = y1 + bh + rowGap, y3 = y2 + bh + rowGap;
            using var line = new Pen(Theme.BorderStrong, Dpi.S(1));

            WorldEntry? Of(WorldEntry? c, string key) => c is null ? null : world.Characters.GetValueOrDefault(c.Value(key));
            Rectangle At(int centre, int y) => new(centre - bw / 2, y, bw, bh);
            void Elbow(Rectangle from, Rectangle to)
            {
                int mid = (from.Bottom + to.Top) / 2, a = from.Left + from.Width / 2, b = to.Left + to.Width / 2;
                g.DrawLines(line, [new Point(a, from.Bottom), new Point(a, mid), new Point(b, mid), new Point(b, to.Top)]);
            }

            var me = At(cx, y2);
            var father = Of(person, "father");
            var mother = Of(person, "mother");
            var fatherBox = At(cx - pitch, y1);
            var motherBox = At(cx + pitch, y1);

            // Grandparents, only where there is a parent to have them.
            for (int i = 0; i < 4; i++)
            {
                var parent = i < 2 ? father : mother;
                if (Of(parent, i % 2 == 0 ? "father" : "mother") is not { } grand) continue;
                var box = At(cx + (2 * i - 3) * pitch / 2, y0);
                Elbow(box, i < 2 ? fatherBox : motherBox);
                Box(g, box, grand, false);
            }

            Elbow(fatherBox, me);
            Elbow(motherBox, me);
            if (father is not null) Box(g, fatherBox, father, false); else Empty(g, fatherBox, false);
            if (mother is not null) Box(g, motherBox, mother, false); else Empty(g, motherBox, true);

            // Spouses to either side, the first on the right.
            var marriages = world.MarriagesOf(person.Key).Where(m => world.Characters.ContainsKey(m.Spouse)).DistinctBy(m => m.Spouse).ToList();
            for (int i = 0; i < marriages.Count; i++)
            {
                int side = i % 2 == 0 ? 1 : -1, step = i / 2 + 1;
                var box = At(cx + side * step * pitch, y2);
                if (box.Left < pad / 2) continue;
                int near = side > 0 ? box.Left : box.Right, self = side > 0 ? box.Left - gap : box.Right + gap;
                g.DrawLine(line, self, y2 + bh / 2, near, y2 + bh / 2);
                TextRenderer.DrawText(g, "m. " + marriages[i].Date.Split('.')[0], Theme.Ui, new Rectangle(box.Left, y2 + bh, bw, Dpi.S(16)), Theme.TextDim, TextFormatFlags.HorizontalCenter | TextFormatFlags.NoPrefix);
                Box(g, box, world.Characters[marriages[i].Spouse], false);
            }

            // Children in rows, as many across as fit.
            var children = world.ChildrenOf(person.Key);
            int across = Math.Max(1, (ClientSize.Width - 2 * pad + gap) / pitch);
            for (int i = 0; i < children.Count; i++)
            {
                int row = i / across, inRow = Math.Min(across, children.Count - row * across);
                var box = At(cx + (2 * (i % across) - (inRow - 1)) * pitch / 2, y3 + row * (bh + Dpi.S(8)));
                if (row == 0) Elbow(me, box);
                Box(g, box, children[i], false);
            }
            Box(g, me, person, true);
        }

        private void Box(Graphics g, Rectangle box, WorldEntry person, bool focus)
        {
            bool dead = person.Value("Death date").Length > 0;
            using (var back = new SolidBrush(focus ? Theme.AccentSoft : Theme.Surface)) g.FillRectangle(back, box);
            using (var border = new Pen(focus ? Theme.Accent : Theme.Border, focus ? Dpi.S(2) : 1)) g.DrawRectangle(border, box);
            string house = _world!.Houses.GetValueOrDefault(person.Value("dynasty_house"))?.Name ?? "";
            const TextFormatFlags flags = TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.HorizontalCenter;
            TextRenderer.DrawText(g, $"{person.Name} {house}".Trim(), Theme.UiBold, new Rectangle(box.Left + 3, box.Top + Dpi.S(4), box.Width - 6, Dpi.S(17)), dead ? Theme.TextDim : Theme.Text, flags);
            TextRenderer.DrawText(g, $"{(person.Value("female") == "yes" ? "F" : "M")} · {Years(person)}", Theme.Ui, new Rectangle(box.Left + 3, box.Top + Dpi.S(21), box.Width - 6, Dpi.S(17)), Theme.TextDim, flags);
            _hits.Add((box, person.Key, false));
        }

        private void Empty(Graphics g, Rectangle box, bool mother)
        {
            using var border = new Pen(Theme.Border) { DashStyle = DashStyle.Dash };
            g.DrawRectangle(border, box);
            TextRenderer.DrawText(g, mother ? "Set mother…" : "Set father…", Theme.Ui, box, Theme.TextDim, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
            _hits.Add((box, null, mother));
        }

        private (Rectangle Box, string? Id, bool Mother)? Hit(Point at)
        {
            for (int i = _hits.Count - 1; i >= 0; i--)
                if (_hits[i].Box.Contains(at)) return _hits[i];
            return null;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            Cursor = Hit(e.Location) is not null ? Cursors.Hand : Cursors.Default;
        }

        protected override void OnMouseClick(MouseEventArgs e)
        {
            base.OnMouseClick(e);
            if (e.Button != MouseButtons.Left || Hit(e.Location) is not { } hit) return;
            if (hit.Id is null) EmptyParent?.Invoke(hit.Mother);
            else if (hit.Id != _focus) Picked?.Invoke(hit.Id);
        }

        protected override void OnMouseDoubleClick(MouseEventArgs e)
        {
            base.OnMouseDoubleClick(e);
            if (e.Button == MouseButtons.Left && Hit(e.Location) is { Id: { } id }) Opened?.Invoke(id);
        }
    }
}
