using Ck3MapGen.Core;

namespace Ck3MapGen.AppGUI;

/// <summary>
/// A men-at-arms regiment of an opened mod: its name, flavour line, stats, costs and picture, with
/// how it stands against vanilla (see <see cref="LoadedWorld.Standing"/>). Only opened worlds have
/// these as things to inspect; a world still in the generator shows its roster in the showcase.
/// </summary>
public sealed class RegimentInspector : InspectorForm
{
    private readonly Button _culture = Theme.MakeButton("Culture…", 80);

    public RegimentInspector(WorldEdits edits) : base(edits, "Regiment", new Size(420, 560))
    {
        _culture.Click += (_, _) => ShowCultures();
        AddAction(_culture);
    }

    /// <summary>
    /// The culture that recruits it, or a menu of them: a heritage regiment is open to every
    /// culture of its heritage.
    /// </summary>
    private void ShowCultures()
    {
        if (Loaded is not { } view || LoadedOne is not { } regiment) return;
        var cultures = view.World.RegimentCultures(regiment.Key)
            .Select(k => view.World.Entries.FirstOrDefault(e => e.Kind == "Culture" && e.Key == k)).OfType<WorldEntry>().ToList();
        if (cultures.Count == 1) { GoTo(cultures[0]); return; }
        var menu = new ContextMenuStrip();
        foreach (var culture in cultures.OrderBy(c => c.Name, StringComparer.CurrentCulture))
            menu.Items.Add(culture.Name, null, (_, _) => GoTo(culture));
        menu.Show(_culture, new Point(0, _culture.Height));
    }

    protected override IEnumerable<object> Wrap(IReadOnlyList<object> targets) => [];

    protected override string Describe(IReadOnlyList<object> targets) => $"{targets.Count} regiments selected";

    protected override string Title(object target) => target is WorldEntry e ? e.Name : "Regiment";

    protected override void Refreshed()
        => _culture.Enabled = Loaded is { } view && LoadedOne is { } one && view.World.RegimentCultures(one.Key).Count > 0;
}
