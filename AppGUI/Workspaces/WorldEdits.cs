using Ck3MapGen.Core;
using Ck3MapGen.Emit;
using Ck3MapGen.MapGen;

namespace Ck3MapGen.AppGUI;

/// <summary>
/// Every pending change to a written mod, and what it would take to publish them.
///
/// Owned by the window and shared by every surface that touches it — the tree, the map, and each
/// inspector. They are all views of one edit session, and giving each its own state was the
/// alternative worth avoiding: a title renamed in one place and a culture recoloured in another
/// have to end up in the same overwrite.
///
/// The edits themselves live on the generated objects. This does not model them a second time; it
/// records what each one *was* so a revert has somewhere to go, and tracks which files have fallen
/// behind the objects.
///
/// Adding an editable type is a snapshot record and a mutate call. Everything else — reverting,
/// counting, dirty tracking, telling the views to refresh — is already type-agnostic.
/// </summary>
public sealed class WorldEdits
{
    /// <summary>
    /// What an object looked like before it was first touched.
    ///
    /// Typed per kind rather than a bag of reflected values: reverting has to put real fields back,
    /// and comparing has to know which fields count. Implementations are records, so the comparison
    /// is the compiler's.
    /// </summary>
    private interface ISnapshot
    {
        bool Differs();
        void Restore();

        /// <summary>Records the fields that differ from the snapshot into the overlay, keyed for re-application.</summary>
        void Capture(EditOverlay into);
    }

    private sealed record TitleSnapshot(Title Target, string Name, (byte R, byte G, byte B) Color,
        string? Form, string? Holder, string? HolderFemale, Title? Seat, Title? Liege, int Slot) : ISnapshot
    {
        public bool Differs()
            => !string.Equals(Target.Name, Name, StringComparison.Ordinal)
            || Target.Color != Color
            || Target.Form != Form
            || Target.Holder != Holder
            || Target.HolderFemale != HolderFemale
            || !ReferenceEquals(Target.Seat, Seat)
            || !ReferenceEquals(Target.Parent, Liege);

        public void Restore()
        {
            Target.Name = Name;
            Target.Color = Color;
            Target.Form = Form;
            Target.Holder = Holder;
            Target.HolderFemale = HolderFemale;
            Target.Seat = Seat;

            // Back under the liege it was generated under, in the place it had among its children.
            if (!ReferenceEquals(Target.Parent, Liege) && Liege is not null)
            {
                Target.Parent?.Children.Remove(Target);
                Liege.Children.Insert(Math.Min(Slot, Liege.Children.Count), Target);
                Target.Parent = Liege;
            }
        }

        public void Capture(EditOverlay into)
        {
            var t = Target;
            var edit = into.Titles.TryGetValue(t.Key, out var existing) ? existing : into.Titles[t.Key] = new TitleEdit();
            edit.Name = !string.Equals(t.Name, Name, StringComparison.Ordinal) ? t.Name : null;
            edit.Color = t.Color != Color ? [t.Color.R, t.Color.G, t.Color.B] : null;
            edit.Words = t.Form != Form || t.Holder != Holder || t.HolderFemale != HolderFemale
                ? new TitleWords(t.Form, t.Holder, t.HolderFemale)
                : null;
            edit.Capital = !ReferenceEquals(t.Seat, Seat) ? t.Capital?.Key : null;
            edit.Liege = !ReferenceEquals(t.Parent, Liege) ? t.Parent?.Key : null;
        }
    }

    /// <summary>
    /// A county's start-date development, held in <see cref="WrittenContent.Development"/> rather
    /// than on the title, so it is its own entry beside the county's <see cref="TitleSnapshot"/>
    /// the way a realm's government is.
    /// </summary>
    private sealed record DevelopmentSnapshot(Dictionary<Title, int> Map, Title County, int Level) : ISnapshot
    {
        public bool Differs() => Map.GetValueOrDefault(County) != Level;
        public void Restore() => Map[County] = Level;
        public void Capture(EditOverlay into)
        {
            var edit = into.Titles.TryGetValue(County.Key, out var existing) ? existing : into.Titles[County.Key] = new TitleEdit();
            edit.Development = Map.GetValueOrDefault(County);
        }
    }
    private sealed record DevelopmentKey(Title County);

    private sealed record NameSnapshot(object Target, string Generated, Func<string> Get, Action<string> Set, bool House) : ISnapshot
    {
        public bool Differs() => !string.Equals(Get(), Generated, StringComparison.Ordinal);
        public void Restore() => Set(Generated);
        public void Capture(EditOverlay into)
        {
            string key = Target is DynastyDef d ? d.Id : ((DynastyHouseDef)Target).Key;
            (House ? into.Houses : into.Dynasties)[key] = new NameEdit { Generated = Generated, Name = Get() };
        }
    }

    /// <summary>A barony's special building slot and building, one row of the captured province history.</summary>
    /// <remarks>
    /// Also the barony's people and holding when a loaded-world edit was replayed onto it
    /// (<see cref="SetProvinceIdentity"/>). The holding lives in <see cref="WrittenContent.Holdings"/>,
    /// not on the row, so the table and its first value are held too; <paramref name="Carried"/> is
    /// the edit as it arrived, kept for the guards it has to be saved with again.
    /// </remarks>
    private sealed record ProvinceSnapshot(List<ContentWriter.ProvinceRow> Rows, int Index, ContentWriter.ProvinceRow Original,
        Dictionary<int, string>? Holdings = null, string? OriginalHolding = null, ProvinceEdit? Carried = null) : ISnapshot
    {
        private string? Holding => Holdings?.GetValueOrDefault(Original.ProvinceId);

        public bool Differs() => Rows[Index] != Original || Holding != OriginalHolding;

        public void Restore()
        {
            Rows[Index] = Original;
            if (Holdings is not null && OriginalHolding is not null) Holdings[Original.ProvinceId] = OriginalHolding;
        }

        public void Capture(EditOverlay into)
        {
            var row = Rows[Index];

            // Only when it moved. Recorded regardless, an untouched special slot would be saved as
            // "clear this line" and take a wonder off the barony the next world puts one on.
            bool special = row.SpecialSlot != Original.SpecialSlot || row.SpecialBuilding != Original.SpecialBuilding;
            var edit = new ProvinceEdit(special ? row.SpecialSlot ?? "" : null, special ? row.SpecialBuilding ?? "" : null);

            if (Carried is { } carried)
            {
                bool culture = row.Culture != Original.Culture, faith = row.Faith != Original.Faith;
                edit = edit with
                {
                    Barony = carried.Barony,
                    Culture = culture ? row.Culture : null,
                    CultureName = culture ? carried.CultureName : null,
                    Faith = faith ? row.Faith : null,
                    FaithName = faith ? carried.FaithName : null,
                    Holding = Holding != OriginalHolding ? Holding : null,
                };
            }

            into.Provinces[Original.ProvinceId] = edit;
        }
    }
    private sealed record ProvinceKey(int ProvinceId);

    /// <summary>Arms on a dynasty or house: the rolled coat beside whatever now overrides it.</summary>
    private sealed record CoatSnapshot(Dictionary<string, CoatOfArmsWriter.Coat> Overrides, string Key, CoatOfArmsWriter.Coat Rolled) : ISnapshot
    {
        public bool Differs() => Overrides.TryGetValue(Key, out var coat) && coat != Rolled;
        public void Restore() => Overrides.Remove(Key);
        public void Capture(EditOverlay into) { if (Overrides.TryGetValue(Key, out var coat)) into.Coats[Key] = coat; }
    }
    private sealed record CoatKey(string Key);

    private sealed record CultureSnapshot(Culture Target, string Name, (byte R, byte G, byte B) Color,
            string Ethos, string MartialCustom, string HeadDetermination, List<string> Traditions,
            string CoaGfx, string BuildingGfx, string ClothingGfx, string UnitGfx,
            Dictionary<string, TitleVocabulary> RealmWords)
            : ISnapshot
    {
        public bool Differs()
            => !string.Equals(Target.Name, Name, StringComparison.Ordinal)
            || Target.Color != Color
            || Target.Ethos != Ethos
            || Target.MartialCustom != MartialCustom
            || Target.HeadDetermination != HeadDetermination
            || !Target.Traditions.SequenceEqual(Traditions)
            || Target.CoaGfx != CoaGfx
            || Target.BuildingGfx != BuildingGfx
            || Target.ClothingGfx != ClothingGfx
            || Target.UnitGfx != UnitGfx
            || !SameWords(Target.RealmWords, RealmWords);

        public void Restore()
        {
            Target.Name = Name;
            Target.Color = Color;
            Target.Ethos = Ethos;
            Target.MartialCustom = MartialCustom;
            Target.HeadDetermination = HeadDetermination;
            Target.Traditions = [.. Traditions];
            Target.CoaGfx = CoaGfx;
            Target.BuildingGfx = BuildingGfx;
            Target.ClothingGfx = ClothingGfx;
            Target.UnitGfx = UnitGfx;
            Target.RealmWords = new(RealmWords);
        }

        public void Capture(EditOverlay into)
        {
            var c = Target;

            // Carried across the replacement below. The look is a separate snapshot on the same
            // culture (see EthnicitySnapshot) and may already have written its field here.
            string? ethnicity = into.Cultures.TryGetValue(c.Key, out var existing) ? existing.Ethnicity : null;

            into.Cultures[c.Key] = new CultureEdit
            {
                Generated = Name,
                Ethnicity = ethnicity,
                Name = !string.Equals(c.Name, Name, StringComparison.Ordinal) ? c.Name : null,
                Color = c.Color != Color ? [c.Color.R, c.Color.G, c.Color.B] : null,
                Ethos = c.Ethos != Ethos ? c.Ethos : null,
                MartialCustom = c.MartialCustom != MartialCustom ? c.MartialCustom : null,
                HeadDetermination = c.HeadDetermination != HeadDetermination ? c.HeadDetermination : null,
                Traditions = !c.Traditions.SequenceEqual(Traditions) ? [.. c.Traditions] : null,
                CoaGfx = c.CoaGfx != CoaGfx ? c.CoaGfx : null,
                BuildingGfx = c.BuildingGfx != BuildingGfx ? c.BuildingGfx : null,
                ClothingGfx = c.ClothingGfx != ClothingGfx ? c.ClothingGfx : null,
                UnitGfx = c.UnitGfx != UnitGfx ? c.UnitGfx : null,
                RealmWords = !SameWords(c.RealmWords, RealmWords) ? new(c.RealmWords) : null,
            };
        }

        /// <summary>Same governments carrying the same words; the vocabulary is a record, so equal by value.</summary>
        private static bool SameWords(Dictionary<string, TitleVocabulary> a, Dictionary<string, TitleVocabulary> b)
            => a.Count == b.Count
            && a.All(kv => b.TryGetValue(kv.Key, out var words) && words == kv.Value);
    }

    /// <summary>
    /// A culture's look, which is a second independent edit on the same object.
    ///
    /// It cannot be folded into <see cref="CultureSnapshot"/>, because what changes is not a field
    /// on the culture — it is which <see cref="EthnicityDef"/> the map points at, and the culture
    /// itself is untouched. It therefore needs its own entry in <c>_originals</c>, and it cannot be
    /// keyed on the culture: that key is already the culture snapshot's, and the second write would
    /// silently evict the first, taking every pending rename and recolour with it. Hence
    /// <see cref="EthnicityKey"/>.
    /// </summary>
    private sealed record EthnicitySnapshot(
        Culture Target, EthnicityMap Map, EthnicityDef Def, List<(string Key, int Weight)> Variants)
        : ISnapshot
    {
        // By reference, not by template name: a retemplate always mints a fresh definition, and two
        // definitions naming the same vanilla template are still different looks once their hair
        // and eye variants have been redrawn.
        public bool Differs() => !ReferenceEquals(Map.For(Target), Def);

        public void Restore() => MapGen.Ethnicities.Assign(Map, Target, Def, Variants);

        /// <summary>
        /// Merges into the culture's overlay entry rather than replacing it, so this and
        /// <see cref="CultureSnapshot.Capture"/> can both run in either order without one
        /// discarding the other's fields. <c>Generated</c> is left alone when an entry already
        /// exists — the culture snapshot is the only one that knows the pre-rename name.
        /// </summary>
        public void Capture(EditOverlay into)
        {
            if (!into.Cultures.TryGetValue(Target.Key, out var edit))
                into.Cultures[Target.Key] = edit = new CultureEdit { Generated = Target.Name };

            // The chosen template, never the resulting gene blocks: the variants are redrawn from
            // an Rng, so a captured output would not replay. Replaying the choice regenerates them.
            edit.Ethnicity = Map.For(Target).BaseTemplate;
        }
    }

    /// <summary>
    /// The <c>_originals</c> key for a culture's look, distinct from the culture itself so the two
    /// snapshots coexist. A record, so a fresh instance looks up the one already stored.
    /// </summary>
    private sealed record EthnicityKey(Culture Culture);

    /// <summary>
    /// <see cref="RiteTenets"/> is each regional rite's tenets, in <see cref="Faith.Rites"/> order:
    /// a tenet edit re-bases them (<see cref="EditFaith"/>), so reverting the faith puts them back too.
    /// </summary>
    private sealed record FaithSnapshot(Faith Target, string Name, (double R, double G, double B) Color,
        string Icon, List<string> Tenets, List<(string Key, Title County)> HolySites,
        List<List<string>> RiteTenets) : ISnapshot
    {
        public bool Differs()
            => !string.Equals(Target.Name, Name, StringComparison.Ordinal)
            || Target.Color != Color
            || Target.Icon != Icon
            || !Target.Tenets.SequenceEqual(Tenets)
            || !Target.HolySites.SequenceEqual(HolySites);

        public void Restore()
        {
            Target.Name = Name;
            Target.Color = Color;
            Target.Icon = Icon;
            Target.Tenets = [.. Tenets];
            // In place: the list is get-only and shared with every writer that read it.
            Target.HolySites.Clear();
            Target.HolySites.AddRange(HolySites);
            for (int i = 0; i < RiteTenets.Count && i < Target.Rites.Count; i++)
            {
                Target.Rites[i].Tenets.Clear();
                Target.Rites[i].Tenets.AddRange(RiteTenets[i]);
            }
        }

        public void Capture(EditOverlay into)
        {
            var f = Target;
            into.Faiths[f.Key] = new FaithEdit
            {
                Generated = Name,
                Name = !string.Equals(f.Name, Name, StringComparison.Ordinal) ? f.Name : null,
                Color = f.Color != Color ? [f.Color.R, f.Color.G, f.Color.B] : null,
                Icon = f.Icon != Icon ? f.Icon : null,
                Tenets = !f.Tenets.SequenceEqual(Tenets) ? [.. f.Tenets] : null,
                HolySites = !f.HolySites.SequenceEqual(HolySites) ? f.HolySites.Select(s => s.County.Key).ToList() : null,
            };
        }
    }

    /// <summary>
    /// Virtues and sins are held as copies and put back by mutating in place, because
    /// <see cref="Religion.Virtues"/> is init-only — the religion hands out the same list object
    /// for its whole life, and every reader holds that reference.
    /// </summary>
    private sealed record ReligionSnapshot(
        Religion Target, string Name, List<string> Virtues, List<string> Sins) : ISnapshot
    {
        public bool Differs()
            => !string.Equals(Target.Name, Name, StringComparison.Ordinal)
               || !Target.Virtues.SequenceEqual(Virtues)
               || !Target.Sins.SequenceEqual(Sins);

        public void Restore()
        {
            Target.Name = Name;
            Target.Virtues.Clear(); Target.Virtues.AddRange(Virtues);
            Target.Sins.Clear(); Target.Sins.AddRange(Sins);
        }

        public void Capture(EditOverlay into)
            => into.Religions[Target.Key] = new ReligionEdit
            {
                Generated = Name,
                Name = !string.Equals(Target.Name, Name, StringComparison.Ordinal) ? Target.Name : null,
                Virtues = !Target.Virtues.SequenceEqual(Virtues) ? [.. Target.Virtues] : null,
                Sins = !Target.Sins.SequenceEqual(Sins) ? [.. Target.Sins] : null,
            };
    }

    /// <summary>
    /// A regiment's editable leaves, and its elite innovation's name and description, which
    /// follow the regiment's while they still say the same (see <see cref="EditRegiment"/>).
    /// </summary>
    private sealed record RegimentSnapshot(Regiment Target, string Name, string Flavor,
        int Damage, int Toughness, int Pursuit, int Screen, double SiegeValue, int Stack,
        int BuyCost, double LowMaintenance, double HighMaintenance, int ProvisionCost,
        string? Illustration, string? Icon, string? UnlockName, string? UnlockDescription,
        Dictionary<string, Dictionary<string, int>> Terrain, Dictionary<string, int> WinterNormal, Dictionary<string, int> WinterHarsh,
        Dictionary<string, double> Counters) : ISnapshot
    {
        public static RegimentSnapshot Of(Regiment r) => new(r, r.Name, r.Flavor, r.Damage, r.Toughness, r.Pursuit, r.Screen,
            r.SiegeValue, r.Stack, r.BuyCost, r.LowMaintenance, r.HighMaintenance, r.ProvisionCost, r.Illustration, r.Icon,
            r.Unlock?.Name, r.Unlock?.Description,
            r.TerrainBonus.ToDictionary(p => p.Key, p => new Dictionary<string, int>(p.Value, StringComparer.Ordinal), StringComparer.Ordinal),
            new(r.WinterNormal, StringComparer.Ordinal), new(r.WinterHarsh, StringComparer.Ordinal), new(r.Counters, StringComparer.Ordinal));

        // The tables by content: a record compares dictionaries by reference.
        private static bool Same<T>(Dictionary<string, T> a, Dictionary<string, T> b, Func<T, T, bool> equal)
            => a.Count == b.Count && a.All(p => b.TryGetValue(p.Key, out var v) && equal(p.Value, v));
        private static bool SameStats(Dictionary<string, int> a, Dictionary<string, int> b) => Same(a, b, (x, y) => x == y);
        private bool TerrainChanged => !Same(Target.TerrainBonus, Terrain, SameStats);
        private bool WinterChanged => !SameStats(Target.WinterNormal, WinterNormal) || !SameStats(Target.WinterHarsh, WinterHarsh);
        private bool CountersChanged => !Same(Target.Counters, Counters, (x, y) => x == y);

        public bool Differs()
        {
            var now = Of(Target);
            return now.Name != Name || now.Flavor != Flavor || now.Damage != Damage || now.Toughness != Toughness
                || now.Pursuit != Pursuit || now.Screen != Screen || now.SiegeValue != SiegeValue || now.Stack != Stack
                || now.BuyCost != BuyCost || now.LowMaintenance != LowMaintenance || now.HighMaintenance != HighMaintenance
                || now.ProvisionCost != ProvisionCost || now.Illustration != Illustration || now.Icon != Icon
                || now.UnlockName != UnlockName || now.UnlockDescription != UnlockDescription
                || TerrainChanged || WinterChanged || CountersChanged;
        }

        public void Restore()
        {
            Target.Name = Name; Target.Flavor = Flavor;
            Target.Damage = Damage; Target.Toughness = Toughness; Target.Pursuit = Pursuit; Target.Screen = Screen;
            Target.SiegeValue = SiegeValue; Target.Stack = Stack;
            Target.BuyCost = BuyCost; Target.LowMaintenance = LowMaintenance; Target.HighMaintenance = HighMaintenance;
            Target.ProvisionCost = ProvisionCost; Target.Illustration = Illustration; Target.Icon = Icon;
            if (Target.Unlock is { } unlock) { unlock.Name = UnlockName!; unlock.Description = UnlockDescription!; }
            Target.TerrainBonus.Clear();
            foreach (var (k, v) in Terrain) Target.TerrainBonus[k] = new(v, StringComparer.Ordinal);
            Refill(Target.WinterNormal, WinterNormal);
            Refill(Target.WinterHarsh, WinterHarsh);
            Refill(Target.Counters, Counters);
        }

        private static void Refill<T>(Dictionary<string, T> into, Dictionary<string, T> from)
        {
            into.Clear();
            foreach (var (k, v) in from) into[k] = v;
        }

        public void Capture(EditOverlay into)
        {
            var r = Target;
            into.Regiments[r.Key] = new RegimentEdit
            {
                Generated = Name,
                Name = r.Name != Name ? r.Name : null,
                Flavor = r.Flavor != Flavor ? Core.LoadedWorld.StripFlavour(r.Flavor) : null,
                Damage = r.Damage != Damage ? r.Damage : null,
                Toughness = r.Toughness != Toughness ? r.Toughness : null,
                Pursuit = r.Pursuit != Pursuit ? r.Pursuit : null,
                Screen = r.Screen != Screen ? r.Screen : null,
                SiegeValue = r.SiegeValue != SiegeValue ? r.SiegeValue : null,
                Stack = r.Stack != Stack ? r.Stack : null,
                BuyCost = r.BuyCost != BuyCost ? r.BuyCost : null,
                LowMaintenance = r.LowMaintenance != LowMaintenance ? r.LowMaintenance : null,
                HighMaintenance = r.HighMaintenance != HighMaintenance ? r.HighMaintenance : null,
                ProvisionCost = r.ProvisionCost != ProvisionCost ? r.ProvisionCost : null,
                Illustration = r.Illustration != Illustration ? r.Illustration : null,
                Icon = r.Icon != Icon ? r.Icon : null,
                TerrainBonus = TerrainChanged ? r.TerrainBonus.ToDictionary(p => p.Key, p => new Dictionary<string, int>(p.Value), StringComparer.Ordinal) : null,
                WinterBonus = WinterChanged ? WinterTable(r) : null,
                Counters = CountersChanged ? new(r.Counters, StringComparer.Ordinal) : null,
            };
        }

        /// <summary>A regiment's two winters as one table, keyed the way the file writes them.</summary>
        public static Dictionary<string, Dictionary<string, int>> WinterTable(Regiment r)
        {
            var table = new Dictionary<string, Dictionary<string, int>>(StringComparer.Ordinal);
            if (r.WinterNormal.Count > 0) table["normal_winter"] = new(r.WinterNormal);
            if (r.WinterHarsh.Count > 0) table["harsh_winter"] = new(r.WinterHarsh);
            return table;
        }
    }

    /// <summary>
    /// The profile is held whole rather than field by field: it is an immutable record, so every
    /// edit to it is a <c>with</c> that leaves the generated one untouched, and restoring is handing
    /// it back.
    /// </summary>
    private sealed record RulerSnapshot(Ruler Target, string Name, bool Female,
        int BirthYear, int BirthMonth, int BirthDay, RulerProfile Profile,
        int Gold, int Prestige, int Renown) : ISnapshot
    {
        public bool Differs()
            => !string.Equals(Target.Name, Name, StringComparison.Ordinal)
            || Target.Female != Female
            || Target.BirthYear != BirthYear
            || Target.BirthMonth != BirthMonth
            || Target.BirthDay != BirthDay
            || !ReferenceEquals(Target.Profile, Profile)
            || Target.Gold != Gold
            || Target.Prestige != Prestige
            || Target.Renown != Renown;

        public void Restore()
        {
            Target.Name = Name;
            Target.Female = Female;
            Target.BirthYear = BirthYear;
            Target.BirthMonth = BirthMonth;
            Target.BirthDay = BirthDay;
            Target.Profile = Profile;
            Target.Gold = Gold;
            Target.Prestige = Prestige;
            Target.Renown = Renown;
        }

        public void Capture(EditOverlay into)
        {
            var r = Target;
            into.Rulers[r.Id] = new RulerEdit
            {
                Generated = Name,
                Name = !string.Equals(r.Name, Name, StringComparison.Ordinal) ? r.Name : null,
                Female = r.Female != Female ? r.Female : null,
                BirthYear = r.BirthYear != BirthYear ? r.BirthYear : null,
                Profile = !ReferenceEquals(r.Profile, Profile) ? r.Profile : null,
                Gold = r.Gold != Gold ? r.Gold : null,
                Prestige = r.Prestige != Prestige ? r.Prestige : null,
                Renown = r.Renown != Renown ? r.Renown : null,
            };
        }
    }

    /// <summary>
    /// A realm's government: which government each of its counties is on, and the holdings that
    /// seat their rulers.
    ///
    /// Both halves, because they are one change. Each government names exactly one
    /// <c>primary_holding</c>, so moving a realm onto another one moves every capital holding with
    /// it, and putting the government back without putting the holdings back would leave a world
    /// the edit had quietly rearranged.
    ///
    /// The counties are held individually rather than as one word for the realm because they were
    /// never uniform: a coastal city and a steppe march are decided county by county on top of
    /// whatever their sovereign got, and restoring them all to the realm's word would erase that.
    /// </summary>
    private sealed record GovernmentSnapshot(
        GovernmentMap Map, Title Seat, Title Primary,
        Dictionary<Title, string> Counties,
        Dictionary<int, string> Holdings, Dictionary<int, string> Live,
        bool WasAdministrative, bool WasNomad) : ISnapshot
    {
        public bool Differs()
            => Counties.Any(kv => !string.Equals(Map.For(kv.Key), kv.Value, StringComparison.Ordinal));

        public void Restore()
        {
            foreach (var (county, government) in Counties) Map.Set(county, government);
            foreach (var (province, holding) in Holdings) Live[province] = holding;
            Map.MarkRealm(Primary, WasAdministrative, WasNomad);
        }

        // The seat's government stands for the realm's: SetGovernment writes one word across the
        // whole realm, and where a vassal has since been moved off it, the vassal's own entry is
        // what carries that.
        public void Capture(EditOverlay into) => into.Governments[Seat.Key] = Map.For(Seat);
    }

    /// <summary>
    /// The <c>_originals</c> key for a realm's government, distinct from the seat county itself so
    /// that it and the county's own <see cref="TitleSnapshot"/> coexist — the same arrangement, and
    /// for the same reason, as <see cref="EthnicityKey"/>.
    /// </summary>
    private sealed record GovernmentKey(Title Seat);

    /// <summary>
    /// Keyed by the object itself. Every generated type here is a class with reference equality,
    /// which is exactly the identity wanted — two cultures with the same name are still two
    /// cultures.
    /// </summary>
    private readonly Dictionary<object, ISnapshot> _originals = [];

    private GenerationResult? _result;
    private WrittenContent? _written;
    private string? _modDir;

    /// <summary>
    /// Which files are behind the objects, rather than which objects differ from their generated
    /// values.
    ///
    /// The two are different questions and only this one decides what an overwrite has to do.
    /// Reverting an already-published rename takes the changed count back to zero while leaving the
    /// file on disk still holding the edit, so gating on the count would strand that revert.
    /// </summary>
    private WorldAspect _pending;

    /// <summary>
    /// Raised on anything that changes what the views should be showing, carrying what was touched.
    ///
    /// The argument is what lets the window redraw a map only when something it paints has moved.
    /// Every map view is a full-map pass, and re-rendering on each keystroke of a rename would make
    /// typing feel like the tool had hung.
    /// </summary>
    public event Action<WorldAspect>? Changed;

    public bool IsLoaded => _result is not null && _written is not null && _modDir is not null;

    public (GenerationResult Result, WrittenContent Written, string ModDir)? Target
        => _result is not null && _written is not null && _modDir is not null
            ? (_result, _written, _modDir)
            : null;

    public WorldAspect Pending => IsLoaded ? _pending : WorldAspect.None;
    public bool HasPending => Pending != WorldAspect.None;

    public int EditedCount => _originals.Values.Count(s => s.Differs());

    /// <summary>Whether there is anything to keep beside the mod: an edit to this world, or one waiting for another.</summary>
    public bool HasEditsToKeep => EditedCount > 0 || _unmatched.Count > 0;

    // A culture carries two independent snapshots — its own fields, and the look the map points at
    // — so both of these have to ask about the second one as well, or a culture whose only change
    // is its ethnicity reads as unedited and offers no revert. A title does the same for the
    // government of the realm it belongs to.
    public bool WasEdited(object target)
        => (_originals.TryGetValue(target, out var snapshot) && snapshot.Differs())
        || (target is Culture c && _originals.TryGetValue(new EthnicityKey(c), out var eth) && eth.Differs())
        || (GovernmentKeyOf(target) is { } gov && _originals.TryGetValue(gov, out var rule) && rule.Differs())
        || SideKeys(target).Any(k => _originals.TryGetValue(k, out var side) && side.Differs());

    public bool CanRevert(object target)
        => _originals.ContainsKey(target)
        || (target is Culture c && _originals.ContainsKey(new EthnicityKey(c)))
        || (GovernmentKeyOf(target) is { } gov && _originals.ContainsKey(gov))
        || SideKeys(target).Any(_originals.ContainsKey);

    /// <summary>The entries filed beside a title rather than under it: a county's development, a barony's special building.</summary>
    private static IEnumerable<object> SideKeys(object target)
    {
        if (target is not Title title) yield break;
        if (title.Tier == "c") yield return new DevelopmentKey(title);
        if (title.Tier == "b") yield return new ProvinceKey(title.ProvinceId);
    }

    /// <summary>
    /// Where a title's government edit is filed: under the seat of whoever holds it, so that every
    /// title of one realm — the empire, the duchy inside it, the county the man actually sits in —
    /// reaches the same entry, whichever of them was inspected when the change was made.
    ///
    /// Null for a title nobody holds, which is what a de-jure-only duchy is, and before a write.
    /// </summary>
    private GovernmentKey? GovernmentKeyOf(object target)
    {
        if (target is not Title title || _written?.Realms is not { } realms) return null;

        return realms.HolderCounty.TryGetValue(title, out var seat) ? new GovernmentKey(seat)
            : title.Tier == "c" ? new GovernmentKey(title)
            : null;
    }

    // What the last Import could not place: the list says why, the overlay holds the edits
    // themselves so that saving this world's edits does not throw them away. A world generated
    // later, under other settings or another build, may have their objects again.
    private readonly List<EditMiss> _missed = [];
    private EditOverlay _unmatched = new();

    /// <summary>The saved edits the last <see cref="Import"/> found nothing to land on, and why.</summary>
    public IReadOnlyList<EditMiss> Unmatched => _missed;

    /// <summary>
    /// <see cref="Unmatched"/> as lines for the log, at most <paramref name="most"/> of them, or
    /// none when everything landed.
    /// </summary>
    public IEnumerable<string> UnmatchedReport(int most = 20)
    {
        if (_missed.Count == 0) yield break;
        foreach (var miss in _missed.Take(most)) yield return $"    not carried: {miss}";
        if (_missed.Count > most) yield return $"    not carried: and {_missed.Count - most} more";
        yield return $"    These stay in {EditOverlay.FileName} and are tried again on the next write; Revert all drops them.";
    }

    private void ForgetUnmatched()
    {
        _missed.Clear();
        _unmatched = new EditOverlay();
    }

    public void Attach(GenerationResult result, WrittenContent written, string modDir)
    {
        _result = result;
        _written = written;
        _modDir = modDir;

        _originals.Clear();
        ForgetUnmatched();

        // The write that just finished used exactly these values, so disk and memory agree.
        _pending = WorldAspect.None;
        Changed?.Invoke(WorldAspect.None);
    }

    public void Detach()
    {
        _result = null;
        _written = null;
        _modDir = null;

        _originals.Clear();
        ForgetUnmatched();
        _pending = WorldAspect.None;
        Changed?.Invoke(WorldAspect.None);
    }

    public void MarkWritten()
    {
        _pending = WorldAspect.None;
        Changed?.Invoke(WorldAspect.None);
    }

    // --- Names --------------------------------------------------------------------------------

    /// <summary>
    /// Characters that would break a localisation file.
    ///
    /// <see cref="Io.ParadoxText.Loc"/> escapes quotes and folds line breaks on the way out, so
    /// none of these can actually corrupt it. They are refused anyway because a name silently
    /// rewritten between typing it and reading it in game is worse than one that was not accepted —
    /// and a backslash reaches the file untouched, so a trailing one would escape the closing quote.
    /// </summary>
    private static readonly char[] Forbidden = ['"', '\\', '\r', '\n'];

    /// <summary>The reason a name cannot be used, or null if it can.</summary>
    public static string? Validate(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return "This needs a name.";
        if (name.Trim().IndexOfAny(Forbidden) >= 0)
            return "A name cannot contain a quote or a backslash.";
        return null;
    }

    private static string Checked(string name)
    {
        name = name.Trim();
        return Validate(name) is { } problem ? throw new ArgumentException(problem, nameof(name)) : name;
    }

    // --- Editing ------------------------------------------------------------------------------
    //
    // Each of these snapshots the object on first touch, mutates it, and marks the files that have
    // fallen behind. Snapshotting once rather than per edit is what makes a revert go back to the
    // generated value rather than to the previous edit.

    public void Edit(Title title, Action<Title> change)
        => Apply(title, () => Snapshot(title), () => change(title),
            WorldAspect.TitleNames | WorldAspect.TitleColors);

    public void Rename(Title title, string name)
    {
        string checkedName = Checked(name);
        Apply(title, () => Snapshot(title),
            () => title.Name = checkedName,
            // A vanilla title's cultural names are in landed_titles, and go when it is renamed.
            title.Inherited ? WorldAspect.TitleNames | WorldAspect.TitleColors : WorldAspect.TitleNames);
    }

    public void Recolor(Title title, (byte R, byte G, byte B) color)
        => Apply(title, () => Snapshot(title),
            () => title.Color = color, WorldAspect.TitleColors);

    public void EditCulture(Culture culture, Action<Culture> change)
        => Apply(culture, () => Snapshot(culture), () => change(culture), WorldAspect.Cultures);

    public void RenameCulture(Culture culture, string name)
    {
        string checkedName = Checked(name);
        Apply(culture, () => Snapshot(culture), () => culture.Name = checkedName, WorldAspect.Cultures);
    }

    /// <summary>The generated looks, for the inspector's dropdown. Null before a world is attached.</summary>
    public EthnicityMap? Ethnicities => _written?.Ethnicities;

    /// <summary>
    /// Moves one culture onto a different vanilla look.
    ///
    /// Only this culture: <see cref="MapGen.Ethnicities.Retemplate"/> forks a fresh definition
    /// rather than editing the shared one, so the heritage siblings that pointed at the same object
    /// keep the look they were generated with.
    ///
    /// A fresh seed each time, like <see cref="RecolorChildren"/> — the hair and eye variants are
    /// drawn inside the template's own palette, so reusing one seed would hand back the same
    /// distribution and make a second pick on the same template look like it had done nothing.
    ///
    /// Silently does nothing for a non-human culture or a template CK3 lacks; the inspector does
    /// not offer either, and this is the backstop for the overlay replay, which can carry a
    /// template into a world whose cultures came out differently.
    /// </summary>
    public void EditCultureEthnicity(Culture culture, string template)
    {
        if (Ethnicities is not { } map) return;
        if (map.For(culture).Archetype != RaceArchetype.Human) return;

        // Snapshotted before the change and only if it lands, so a refused retemplate leaves no
        // revert entry claiming an edit that never happened.
        var before = map.For(culture);
        var beforeVariants = new List<(string Key, int Weight)>(map.VariantsFor(culture));

        var rng = new Rng(Random.Shared.Next(1, int.MaxValue));
        var mode = _result?.Config.RaceMode ?? Config.MapConfig.FantasyRaceMode.HumanOnly;
        if (!MapGen.Ethnicities.Retemplate(map, culture, template, mode, rng)) return;

        var key = new EthnicityKey(culture);
        if (!_originals.ContainsKey(key))
            _originals[key] = new EthnicitySnapshot(culture, map, before, beforeVariants);

        _pending |= WorldAspect.Ethnicities;
        Changed?.Invoke(WorldAspect.Ethnicities);
    }

    /// <summary>
    /// Any change to a faith. A tenet change is carried on to its regional rites
    /// (<see cref="MapGen.Sees.FollowFaithTenets"/>), here rather than in the inspector so a saved
    /// edit replayed onto a reopened world lands on the rites the same way.
    /// </summary>
    public void EditFaith(Faith faith, Action<Faith> change)
        => Apply(faith, () => Snapshot(faith), () =>
        {
            var before = faith.Tenets.ToList();
            change(faith);
            if (!faith.Tenets.SequenceEqual(before)) MapGen.Sees.FollowFaithTenets(faith, before);
        }, WorldAspect.Faiths);

    public void RenameFaith(Faith faith, string name)
    {
        string checkedName = Checked(name);
        Apply(faith, () => Snapshot(faith), () => faith.Name = checkedName, WorldAspect.Faiths);
    }

    /// <summary>
    /// A religion's virtues and sins, edited from the faith window because that is the only place a
    /// religion is reachable. It is shared, so this lands on every faith under it — the same as
    /// renaming one.
    /// </summary>
    public void EditReligion(Religion religion, Action<Religion> change)
        => Apply(religion, () => Snapshot(religion), () => change(religion), WorldAspect.Faiths);

    public void RenameReligion(Religion religion, string name)
    {
        string checkedName = Checked(name);
        Apply(religion, () => Snapshot(religion),
            () => religion.Name = checkedName, WorldAspect.Faiths);
    }

    /// <summary>
    /// The governments the written world is on. Null before a write and for a mod written with
    /// history skipped, which is when there is no realm to have one.
    /// </summary>
    public GovernmentMap? Governments => _written?.Governments;

    /// <summary>
    /// Moves a realm onto a different government.
    ///
    /// The whole realm — the ruler's own counties and every vassal's beneath them — because that is
    /// the unit <see cref="MapGen.Governments.Build"/> decides in: a government is chosen once per
    /// independent top liege and laid over everything inside it. A liege whose vassals kept the old
    /// one is a shape the generator never produces, and under a horde it is one the engine comes
    /// apart on: a nomad holding declares <c>required_heir_government_types</c>, so settled counts
    /// under a khan misinherit at the first succession. Changing one vassal alone is still
    /// possible — drill into them and change their realm, which is a smaller span of the same
    /// edit.
    ///
    /// The capital holding of every county follows, for the reason
    /// <see cref="GovernmentSnapshot"/> gives. A county's second holding is left as it was — a city
    /// under a new liege is still a city — except under a horde, whose counties are the camp and
    /// nothing else, the way the generator writes the steppe.
    ///
    /// Snapshotted once per realm, first touch wins, so a revert goes back to what was generated
    /// rather than to the previous edit. Two overlapping edits — an empire, then a duke inside it —
    /// are two entries, and reverting the empire's takes the duke's counties back with it.
    /// </summary>
    public void SetGovernment(Title seat, Title primary, IReadOnlyList<Title> realmCounties,
        string government)
    {
        if (_written is not { } written || written.Governments is not { } map) return;

        // The wilderness is held by its own immortal placeholder under a government of its own, and
        // it is not part of anybody's realm; this only guards against a caller that thinks it is.
        var counties = realmCounties.Where(c => !written.Wilderness.Contains(c)).ToList();
        if (counties.Count == 0) return;

        var key = new GovernmentKey(seat);
        if (!_originals.ContainsKey(key))
        {
            _originals[key] = new GovernmentSnapshot(map, seat, primary,
                counties.ToDictionary(c => c, map.For),
                Baronies(counties).ToDictionary(id => id, id => written.Holdings[id]),
                written.Holdings,
                map.IsAdminEmpire(primary), map.IsNomadRealm(primary));
        }

        string capital = GovernmentMap.CapitalHolding(government);

        // Baronies carrying a wonder or a Silk Road bazaar. A horde's counties are otherwise
        // emptied of their second holding, the way the generator writes the steppe — but never
        // these: the province history writer upgrades a bazaar's barony to a city precisely so a
        // special building is never left standing on ground with no holding under it, and the rest
        // of the mod points at both kinds from elsewhere. Measured, not assumed: without this a
        // realm turned nomadic stranded a changan_market on a holding-less barony.
        var special = written.ProvinceHistory
            .Where(r => r.SpecialSlot is not null)
            .Select(r => r.ProvinceId)
            .ToHashSet();

        foreach (var county in counties)
        {
            map.Set(county, government);

            // Seat first, matching the province history: index zero is the capital.
            var baronies = county.SeatFirst().ToList();
            for (int i = 0; i < baronies.Count; i++)
            {
                int province = baronies[i].ProvinceId;
                if (!written.Holdings.ContainsKey(province)) continue;

                if (i == 0) written.Holdings[province] = capital;
                else if (government == GovernmentMap.Nomad && !special.Contains(province))
                    written.Holdings[province] = "none";
            }
        }

        // The whole admin family, not administrative_government alone. Generation already puts a
        // celestial or steppe-admin realm in the admin list, so testing the one key here made any
        // edit that touched such a realm — including one that set it back to the government it
        // already had — quietly drop it out of that list.
        map.MarkRealm(primary,
            GovernmentMap.IsAdminFamily(government), government == GovernmentMap.Nomad);

        _pending |= WorldAspect.Governments;
        Changed?.Invoke(WorldAspect.Governments);

        // Only the baronies this map actually wrote a holding for; a barony absent from the table
        // is one no province history line covers, and inventing one for it would put a holding on
        // ground the mod says nothing about.
        IEnumerable<int> Baronies(IEnumerable<Title> of)
            => of.SelectMany(c => c.Children)
                 .Select(b => b.ProvinceId)
                 .Where(written.Holdings.ContainsKey);
    }

    // --- Values that live beside the objects rather than on them ------------------------------

    /// <summary>A county's development at the start date; the title history and province history follow it.</summary>
    public void SetDevelopment(Title county, int level)
    {
        if (county.Tier != "c" || _written?.Development is not { } map) return;
        int clamped = Math.Clamp(level, 0, 100);
        Apply(new DevelopmentKey(county), () => new DevelopmentSnapshot(map, county, map.GetValueOrDefault(county)),
            () => map[county] = clamped, WorldAspect.Governments);
    }

    public int Development(Title county) => _written?.Development.GetValueOrDefault(county) ?? 0;

    /// <summary>
    /// The de jure capital of a duchy or above: one of the counties beneath it. Written as the
    /// first child in landed_titles, which is the engine's own default, so the file is rewritten
    /// whole the way a recolour rewrites it.
    /// </summary>
    public void SetCapital(Title title, Title county)
    {
        if (title.Tier is not ("d" or "k" or "e" or "h") || county.Tier != "c") return;
        bool inside = false;
        for (var p = county.Parent; p is not null; p = p.Parent) if (ReferenceEquals(p, title)) { inside = true; break; }
        if (!inside) throw new ArgumentException($"The capital has to be a county inside {title.Name}.");
        var seat = county;
        // The seat is a direct child at every rung: a kingdom's is the duchy holding the county.
        while (seat.Parent is { } up && !ReferenceEquals(up, title)) seat = up;
        Apply(title, () => Snapshot(title), () => title.Seat = seat, WorldAspect.TitleColors);
    }

    /// <summary>
    /// Puts a county, duchy or kingdom under another de jure liege of the tier above, last among
    /// its children. Landed titles is rewritten whole, as for a recolour. This is for a world
    /// already generated and written: the stages that sum over a title's children have run, so
    /// the order they depend on is no longer anyone's to disturb. Title history, and so every
    /// realm, is left as it is.
    /// </summary>
    public void SetDeJureLiege(Title title, Title liege)
    {
        const string tiers = "bcdkeh";
        if (title.Tier is not ("c" or "d" or "k") || title.Parent is not { } was || ReferenceEquals(was, liege)) return;
        if (tiers.IndexOf(liege.Tier, StringComparison.Ordinal) != tiers.IndexOf(title.Tier, StringComparison.Ordinal) + 1)
            throw new ArgumentException($"{title.Name} cannot sit directly under {liege.Name}.");

        // The old liege's snapshot too: it may lose its seat, and reverting has to give that back.
        if (!_originals.ContainsKey(was)) _originals[was] = Snapshot(was);
        Apply(title, () => Snapshot(title), () =>
        {
            if (ReferenceEquals(was.Seat, title)) was.Seat = null;
            was.Children.Remove(title);
            liege.Children.Add(title);
            title.Parent = liege;
        }, WorldAspect.TitleColors);
    }

    public void RenameDynasty(DynastyDef dynasty, string name)
    {
        string checkedName = Checked(name);
        Apply(dynasty, () => new NameSnapshot(dynasty, dynasty.LocalizedName, () => dynasty.LocalizedName, v => dynasty.LocalizedName = v, false),
            () => dynasty.LocalizedName = checkedName, WorldAspect.Dynasties);
    }

    public void RenameHouse(DynastyHouseDef house, string name)
    {
        string checkedName = Checked(name);
        Apply(house, () => new NameSnapshot(house, house.LocalizedName, () => house.LocalizedName, v => house.LocalizedName = v, true),
            () => house.LocalizedName = checkedName, WorldAspect.Dynasties);
    }

    /// <summary>Moves one of a faith's holy sites to another county. The site keeps its key, so every reference to it holds.</summary>
    public void SetHolySite(Faith faith, int index, Title county)
    {
        if (index < 0 || index >= faith.HolySites.Count || county.Tier != "c") return;
        Apply(faith, () => Snapshot(faith), () => faith.HolySites[index] = (faith.HolySites[index].Key, county), WorldAspect.Faiths);
    }

    /// <summary>A barony's special building slot and the building already standing in it; empty clears the line.</summary>
    public void SetSpecialBuilding(Title barony, string? slot, string? building)
    {
        if (_written is null) return;
        int index = _written.ProvinceHistory.FindIndex(r => r.ProvinceId == barony.ProvinceId);
        if (index < 0) return;
        var rows = _written.ProvinceHistory;
        var current = rows[index];
        string? Clean(string? v) => string.IsNullOrWhiteSpace(v) ? null : v.Trim();
        var next = current with { SpecialSlot = slot is null ? current.SpecialSlot : Clean(slot), SpecialBuilding = building is null ? current.SpecialBuilding : Clean(building) };
        Apply(new ProvinceKey(barony.ProvinceId), () => new ProvinceSnapshot(rows, index, current), () => rows[index] = next, WorldAspect.Governments);
    }

    /// <summary>
    /// Lays a loaded-world edit to a barony's culture, faith or holding over the written world:
    /// the province history's own lines, which is all that edit ever changed. Each part lands only
    /// where its guard holds — the culture or faith is generated here under the name it had, the
    /// holding is one a province can carry — and false means none did.
    ///
    /// A barony seated in a regional rite is moved to the new faith's main rite, which has the
    /// faith's key: the rite outranks the faith in province history, so left alone it would keep
    /// the barony in the old one.
    /// </summary>
    private bool SetProvinceIdentity(Title barony, ProvinceEdit edit)
    {
        if (_written is not { } written) return false;
        int id = barony.ProvinceId;
        var rows = written.ProvinceHistory;
        int index = rows.FindIndex(r => r.ProvinceId == id);
        if (index < 0) return false;

        var current = rows[index];
        var next = current;

        if (edit.Culture is { } culture
            && written.Cultures.Cultures.FirstOrDefault(c => c.Key == culture) is { } target
            && (edit.CultureName is null || target.Name == edit.CultureName))
            next = next with { Culture = culture };

        if (edit.Faith is { } faith
            && written.Faiths.Faiths.FirstOrDefault(f => f.Key == faith) is { } creed
            && (edit.FaithName is null || creed.Name == edit.FaithName))
            next = next with { Faith = faith, Rite = current.Rite is null ? null : faith };

        string? was = written.Holdings.GetValueOrDefault(id);
        string? holding = edit.Holding is { } h && was is not null && h != was && LoadedWorld.Holdings.Contains(h) ? h : null;

        if (next == current && holding is null) return false;

        Apply(new ProvinceKey(id),
            () => new ProvinceSnapshot(rows, index, current, written.Holdings, was, edit),
            () =>
            {
                rows[index] = next;
                if (holding is not null) written.Holdings[id] = holding;
            },
            WorldAspect.Governments);
        return true;
    }

    public ContentWriter.ProvinceRow? ProvinceRow(Title barony)
        => _written?.ProvinceHistory.FirstOrDefault(r => r.ProvinceId == barony.ProvinceId);

    private Dictionary<string, CoatOfArmsWriter.Coat>? _rolledCoats;

    /// <summary>A dynasty's or house's arms as they stand: the edit if there is one, else as the write rolled them.</summary>
    public CoatOfArmsWriter.Coat? CoatOf(string key)
    {
        if (_written?.Prehistory is not { } prehistory) return null;
        if (_written.Coats.TryGetValue(key, out var edited)) return edited;
        _rolledCoats ??= CoatOfArmsWriter.Compose(prehistory, _result!.Config.Seed, _written.Cultures, _written.Faiths);
        return _rolledCoats.GetValueOrDefault(key);
    }

    public void EditCoat(string key, Func<CoatOfArmsWriter.Coat, CoatOfArmsWriter.Coat> change)
    {
        if (_written?.Prehistory is not { } prehistory) return;
        _rolledCoats ??= CoatOfArmsWriter.Compose(prehistory, _result!.Config.Seed, _written.Cultures, _written.Faiths);
        if (!_rolledCoats.TryGetValue(key, out var rolled)) return;
        var overrides = _written.Coats;
        Apply(new CoatKey(key), () => new CoatSnapshot(overrides, key, rolled),
            () => overrides[key] = change(CoatOf(key)!), WorldAspect.Coats);
    }

    public void EditRuler(Ruler ruler, Action<Ruler> change)
        => Apply(ruler, () => Snapshot(ruler), () => change(ruler), WorldAspect.Rulers);

    public void RenameRuler(Ruler ruler, string name)
    {
        string checkedName = Checked(name);
        Apply(ruler, () => Snapshot(ruler), () => ruler.Name = checkedName, WorldAspect.Rulers);
    }

    /// <summary>
    /// Moves a ruler's birth year, held inside <see cref="RulerBirthYearBounds"/>. The month and
    /// day are left alone — they were never anything but noise.
    /// </summary>
    public void SetRulerBirthYear(Ruler ruler, int year)
    {
        var (min, max) = RulerBirthYearBounds(ruler);
        int clamped = Math.Clamp(year, min, max);
        Apply(ruler, () => Snapshot(ruler), () => ruler.BirthYear = clamped, WorldAspect.Rulers);
    }

    /// <summary>
    /// The years a ruler can have been born in without contradicting the family prehistory built
    /// around the generated year: at least sixteen years after the father, at least sixteen before
    /// the wedding and before every child, and an adult at the start date. The engine would load a
    /// man younger than his son, but it would log it and the court would read as nonsense, so the
    /// editor refuses it rather than leaving the error for the game to find.
    /// </summary>
    public (int Min, int Max) RulerBirthYearBounds(Ruler ruler)
    {
        int start = _result?.Config.StartYear ?? ruler.BirthYear + 16;
        int min = start - 90;
        int max = start - 16;

        if (_written?.Prehistory is { } prehistory)
        {
            if (prehistory.DeceasedParents.TryGetValue(ruler.Seat, out var father))
                min = Math.Max(min, YearOf(father.BirthDate) + 16);

            if (prehistory.Spouses.TryGetValue(ruler.Seat, out var spouse) && spouse.MarriageDate is { } wedding)
                max = Math.Min(max, YearOf(wedding) - 16);

            if (prehistory.Children.TryGetValue(ruler.Seat, out var children))
                foreach (var child in children) max = Math.Min(max, YearOf(child.BirthDate) - 16);
        }

        // The generated year always satisfies all of these, so the range cannot actually be empty;
        // this only guards against a prehistory the rules above were not written for.
        if (min > max) min = max;
        return (min, max);

        static int YearOf(string date) => int.Parse(date.Split('.')[0]);
    }

    private static RulerSnapshot Snapshot(Ruler r)
        => new(r, r.Name, r.Female, r.BirthYear, r.BirthMonth, r.BirthDay, r.Profile,
               r.Gold, r.Prestige, r.Renown);

    /// <summary>
    /// A title's own word for itself and its holder's style. Its own aspect: only the
    /// flavorization files carry it, and a recolour should not drag them along.
    /// </summary>
    public void EditTitleWords(Title title, Action<Title> change)
        => Apply(title, () => Snapshot(title), () => change(title), WorldAspect.TitleWords);

    /// <summary>A culture's words for its realms, per government. See <see cref="EditTitleWords"/>.</summary>
    public void EditCultureWords(Culture culture, Action<Culture> change)
        => Apply(culture, () => Snapshot(culture), () => change(culture), WorldAspect.TitleWords);

    /// <summary>
    /// A generated regiment's name, flavour, stats, costs or picture. An elite's innovation was
    /// named and described after it, and follows while it still says what the regiment said.
    /// </summary>
    public void EditRegiment(Regiment regiment, Action<Regiment> change)
        => Apply(regiment, () => RegimentSnapshot.Of(regiment), () =>
        {
            string name = regiment.Name, flavor = regiment.Flavor;
            change(regiment);
            if (regiment.Unlock is { } unlock)
            {
                if (unlock.Name == name) unlock.Name = regiment.Name;
                if (unlock.Description == flavor) unlock.Description = regiment.Flavor;
            }
        }, WorldAspect.Regiments);

    private static TitleSnapshot Snapshot(Title t)
        => new(t, t.Name, t.Color, t.Form, t.Holder, t.HolderFemale, t.Seat, t.Parent, t.Parent?.Children.IndexOf(t) ?? 0);

    private static CultureSnapshot Snapshot(Culture c)
        => new(c, c.Name, c.Color, c.Ethos, c.MartialCustom, c.HeadDetermination, [.. c.Traditions],
               c.CoaGfx, c.BuildingGfx, c.ClothingGfx, c.UnitGfx, new(c.RealmWords));
    private static FaithSnapshot Snapshot(Faith f) => new(f, f.Name, f.Color, f.Icon, [.. f.Tenets], [.. f.HolySites],
        [.. f.Rites.Select(r => r.Tenets.ToList())]);

    private static ReligionSnapshot Snapshot(Religion r)
        => new(r, r.Name, [.. r.Virtues], [.. r.Sins]);

    /// <summary>
    /// Re-derives every descendant title's colour from this one's current colour.
    ///
    /// Snapshots each of them first, so this stays as revertable as a single edit — it can touch
    /// thousands of titles at once and being unable to undo it would make it unusable.
    /// </summary>
    public void RecolorChildren(Title title)
    {
        var descendants = Titles.Flatten([title]).Where(t => t != title).ToList();
        if (descendants.Count == 0) return;

        foreach (var child in descendants)
            _originals.TryAdd(child, Snapshot(child));

        // A fresh seed each time: the spread is random within its tolerances, so reusing one would
        // hand back the same shades and the button would look like it had done nothing.
        Titles.RecolorChildren(title, new Rng(Random.Shared.Next(1, int.MaxValue)));

        _pending |= WorldAspect.TitleColors;
        Changed?.Invoke(WorldAspect.TitleColors);
    }

    private void Apply(object target, Func<ISnapshot> snapshot, Action change, WorldAspect aspects)
    {
        if (!_originals.ContainsKey(target)) _originals[target] = snapshot();

        change();

        _pending |= aspects;
        Changed?.Invoke(aspects);
    }

    // --- Carrying edits across worlds --------------------------------------------------------

    /// <summary>
    /// Every edit that currently differs from its generated value, as an overlay keyed for
    /// re-application — see <see cref="EditOverlay"/> for why only touched fields and why the
    /// generated name rides along.
    /// </summary>
    public EditOverlay Export(string? heightmap)
    {
        var overlay = new EditOverlay { Heightmap = heightmap };
        foreach (var snapshot in _originals.Values)
            if (snapshot.Differs()) snapshot.Capture(overlay);
        overlay.Fill(_unmatched);
        return overlay;
    }

    /// <summary>
    /// Lays an overlay over the attached world. Every edit whose object is generated again under
    /// the same key and name is made again through the ordinary edit methods, so it is snapshotted,
    /// revertable and pending like one typed in — the caller decides whether to push it to disk.
    /// Returns how many edits landed and how many had nothing to land on.
    /// </summary>
    public (int Applied, int Missed) Import(EditOverlay overlay)
    {
        const string Gone = "nothing is generated under that key in this world";
        const string Refused = "this build refused the saved value";

        if (!IsLoaded) return (0, overlay.Count);

        int applied = 0, missed = 0;
        ForgetUnmatched();

        var titles = Titles.Flatten(_result!.Titles).GroupBy(t => t.Key).ToDictionary(g => g.Key, g => g.First());
        foreach (var (key, edit) in overlay.Titles)
        {
            void No(string why) => Miss("title", key, edit.Name is { } to ? $"renamed \"{to}\"" : "", why, o => o.Titles[key] = edit);
            if (!titles.TryGetValue(key, out var title)) { No(Gone); continue; }
            Title? liege = null;
            if (edit.Liege is { } under && !titles.TryGetValue(under, out liege))
            {
                No($"it was moved under {under}, which is not in this world");
                continue;
            }
            if (!Try(() =>
            {
                // First, so that a move this build refuses leaves the rest of the edit unmade too.
                if (liege is not null) SetDeJureLiege(title, liege);
                if (edit.Name is { } name) Rename(title, name);
                if (edit.Color is { Length: 3 } c) Recolor(title, ((byte)c[0], (byte)c[1], (byte)c[2]));
                if (edit.Words is { } w)
                    EditTitleWords(title, t => { t.Form = w.Form; t.Holder = w.Holder; t.HolderFemale = w.HolderFemale; });
                if (edit.Development is { } level) SetDevelopment(title, level);
                if (edit.Capital is { } capital && titles.TryGetValue(capital, out var county)) SetCapital(title, county);
            })) { No(Refused); continue; }
            applied++;
        }

        var prehistory = _written!.Prehistory;
        foreach (var (key, edit) in overlay.Dynasties)
        {
            void No(string why) => Miss("dynasty", key, $"\"{edit.Generated}\" renamed \"{edit.Name}\"", why, o => o.Dynasties[key] = edit);
            if (prehistory?.Dynasties.GetValueOrDefault(key) is not { } dynasty || dynasty.LocalizedName != edit.Generated)
            {
                No(Why(prehistory?.Dynasties.GetValueOrDefault(key)?.LocalizedName, edit.Generated));
                continue;
            }
            if (!Try(() => RenameDynasty(dynasty, edit.Name))) { No(Refused); continue; }
            applied++;
        }
        foreach (var (key, edit) in overlay.Houses)
        {
            void No(string why) => Miss("house", key, $"\"{edit.Generated}\" renamed \"{edit.Name}\"", why, o => o.Houses[key] = edit);
            if (prehistory?.Houses.GetValueOrDefault(key) is not { } house || house.LocalizedName != edit.Generated)
            {
                No(Why(prehistory?.Houses.GetValueOrDefault(key)?.LocalizedName, edit.Generated));
                continue;
            }
            if (!Try(() => RenameHouse(house, edit.Name))) { No(Refused); continue; }
            applied++;
        }
        foreach (var (id, edit) in overlay.Provinces)
        {
            var barony = titles.Values.FirstOrDefault(t => t.Tier == "b" && t.ProvinceId == id);
            void No(string why) => Miss("province", id.ToString(), edit.Barony ?? "", why, o => o.Provinces[id] = edit);
            if (barony is null || ProvinceRow(barony) is null) { No("this world has no settled barony on that province"); continue; }
            if (edit.Barony is { } was && was != barony.Key) { No($"that province is {barony.Key} in this world"); continue; }

            // Before the culture and faith edits further down, so the names the guards compare
            // are still the generated ones. Identity first: it is what makes the snapshot that
            // remembers the holding, and the special building then shares it.
            bool landed = false;
            if (edit.Culture is not null || edit.Faith is not null || edit.Holding is not null)
                landed = SetProvinceIdentity(barony, edit);
            if (edit.SpecialSlot is not null || edit.SpecialBuilding is not null)
            {
                SetSpecialBuilding(barony, edit.SpecialSlot, edit.SpecialBuilding);
                landed = true;
            }
            if (landed) applied++;
            else No("the culture, faith or holding it names is not the one this world generated under that key");
        }
        foreach (var (key, coat) in overlay.Coats)
        {
            if (CoatOf(key) is null) { Miss("coat of arms", key, "", Gone, o => o.Coats[key] = coat); continue; }
            EditCoat(key, _ => coat);
            applied++;
        }

        var cultures = _written!.Cultures.Cultures.ToDictionary(c => c.Key);
        foreach (var (key, edit) in overlay.Cultures)
        {
            void No(string why) => Miss("culture", key, $"\"{edit.Generated}\"", why, o => o.Cultures[key] = edit);
            if (!cultures.TryGetValue(key, out var culture) || culture.Name != edit.Generated)
            {
                No(Why(cultures.GetValueOrDefault(key)?.Name, edit.Generated));
                continue;
            }
            if (!Try(() =>
            {
                if (edit.Name is { } name) RenameCulture(culture, name);

                if (edit.Color is not null || edit.Ethos is not null || edit.MartialCustom is not null
                    || edit.HeadDetermination is not null || edit.Traditions is not null
                    || edit.CoaGfx is not null || edit.BuildingGfx is not null
                    || edit.ClothingGfx is not null || edit.UnitGfx is not null)
                {
                    EditCulture(culture, c =>
                    {
                        if (edit.Color is { Length: 3 } col) c.Color = ((byte)col[0], (byte)col[1], (byte)col[2]);
                        if (edit.Ethos is { } v1) c.Ethos = v1;
                        if (edit.MartialCustom is { } v2) c.MartialCustom = v2;
                        if (edit.HeadDetermination is { } v3) c.HeadDetermination = v3;
                        if (edit.Traditions is { } v4) c.Traditions = [.. v4];
                        if (edit.CoaGfx is { } v5) c.CoaGfx = v5;
                        if (edit.BuildingGfx is { } v6) c.BuildingGfx = v6;
                        if (edit.ClothingGfx is { } v7) c.ClothingGfx = v7;
                        if (edit.UnitGfx is { } v8) c.UnitGfx = v8;
                    });
                }

                if (edit.RealmWords is { } words) EditCultureWords(culture, c => c.RealmWords = new(words));

                // Last, and deliberately after the rename: EditCultureEthnicity names the new
                // definition after the culture's current name. It no-ops if this world made the
                // culture non-human, which is the right outcome — the race is the world's to
                // decide and an overlay may not override it.
                if (edit.Ethnicity is { } ethnicity) EditCultureEthnicity(culture, ethnicity);
            })) { No(Refused); continue; }
            applied++;
        }

        var faiths = _written.Faiths.Faiths.ToDictionary(f => f.Key);
        foreach (var (key, edit) in overlay.Faiths)
        {
            void No(string why) => Miss("faith", key, $"\"{edit.Generated}\"", why, o => o.Faiths[key] = edit);
            if (!faiths.TryGetValue(key, out var faith) || faith.Name != edit.Generated)
            {
                No(Why(faiths.GetValueOrDefault(key)?.Name, edit.Generated));
                continue;
            }
            if (!Try(() =>
            {
                if (edit.Name is { } name) RenameFaith(faith, name);
                if (edit.Color is not null || edit.Icon is not null || edit.Tenets is not null)
                {
                    EditFaith(faith, f =>
                    {
                        if (edit.Color is { Length: 3 } col) f.Color = (col[0], col[1], col[2]);
                        if (edit.Icon is { } icon) f.Icon = icon;
                        if (edit.Tenets is { } tenets) f.Tenets = [.. tenets];
                    });
                }
                if (edit.HolySites is { } sites)
                    for (int i = 0; i < sites.Count && i < faith.HolySites.Count; i++)
                        if (titles.TryGetValue(sites[i], out var county)) SetHolySite(faith, i, county);
            })) { No(Refused); continue; }
            applied++;
        }

        var religions = _written.Faiths.Religions.ToDictionary(r => r.Key);
        foreach (var (key, edit) in overlay.Religions)
        {
            void No(string why) => Miss("religion", key, $"\"{edit.Generated}\"", why, o => o.Religions[key] = edit);
            if (!religions.TryGetValue(key, out var religion) || religion.Name != edit.Generated)
            {
                No(Why(religions.GetValueOrDefault(key)?.Name, edit.Generated));
                continue;
            }
            if (edit.Name is { } name && !Try(() => RenameReligion(religion, name))) { No(Refused); continue; }

            if (edit.Virtues is not null || edit.Sins is not null)
            {
                if (!Try(() => EditReligion(religion, r =>
                {
                    if (edit.Virtues is { } virtues) { r.Virtues.Clear(); r.Virtues.AddRange(virtues); }
                    if (edit.Sins is { } sins) { r.Sins.Clear(); r.Sins.AddRange(sins); }
                }))) { No(Refused); continue; }
            }

            applied++;
        }

        var rulers = (_written.Rulers?.All ?? []).ToDictionary(r => r.Id);
        foreach (var (key, edit) in overlay.Rulers)
        {
            void No(string why) => Miss("ruler", key, $"\"{edit.Generated}\"", why, o => o.Rulers[key] = edit);
            if (!rulers.TryGetValue(key, out var ruler) || ruler.Name != edit.Generated)
            {
                No(Why(rulers.GetValueOrDefault(key)?.Name, edit.Generated));
                continue;
            }
            if (!Try(() =>
            {
                if (edit.Name is { } name) RenameRuler(ruler, name);
                if (edit.Female is not null || edit.Profile is not null || edit.Gold is not null
                    || edit.Prestige is not null || edit.Renown is not null)
                {
                    EditRuler(ruler, r =>
                    {
                        if (edit.Female is { } female) r.Female = female;
                        if (edit.Profile is { } profile) r.Profile = profile;
                        if (edit.Gold is { } gold) r.Gold = gold;
                        if (edit.Prestige is { } prestige) r.Prestige = prestige;
                        if (edit.Renown is { } renown) r.Renown = renown;
                    });
                }
                if (edit.BirthYear is { } year) SetRulerBirthYear(ruler, year);

                // The loaded-world editor's record: single values laid over whatever profile this
                // world gave the ruler, after any whole profile above.
                if (edit.Skills is not null || edit.TraitsAdded is not null || edit.TraitsRemoved is not null
                    || edit.Dread is not null || edit.Legitimacy is not null)
                    EditRuler(ruler, r => r.Profile = Overlaid(r.Profile, edit));
            })) { No(Refused); continue; }
            applied++;
        }

        // A holy site keeps its key when it moves, so the key finds it in whichever faith holds it.
        foreach (var (site, countyKey) in overlay.HolySites)
        {
            bool landed = false;
            if (titles.TryGetValue(countyKey, out var county) && county.Tier == "c")
                foreach (var faith in _written.Faiths.Faiths)
                    for (int i = 0; i < faith.HolySites.Count; i++)
                        if (faith.HolySites[i].Key == site) { SetHolySite(faith, i, county); landed = true; }
            if (landed) applied++;
            else Miss("holy site", site, $"moved to {countyKey}",
                titles.ContainsKey(countyKey) ? "no faith in this world has that holy site" : "the county it was moved to is not in this world",
                o => o.HolySites[site] = countyKey);
        }

        foreach (var (key, part) in overlay.CoatParts)
        {
            if (CoatOf(key) is null) { Miss("coat of arms", key, "", Gone, o => o.CoatParts[key] = part); continue; }
            EditCoat(key, coat =>
            {
                if (part.Pattern is { } pattern) coat = coat with { Pattern = pattern };
                if (part.Color1 is { } color1) coat = coat with { Color1 = color1 };
                if (part.Color2 is { } color2) coat = coat with { Color2 = color2 };
                if (part.Emblem is { } emblem) coat = coat with { Emblem = emblem };
                if (part.EmblemColor is { } emblemColor) coat = coat with { EmblemColor = emblemColor };
                return coat;
            });
            applied++;
        }

        // Last, because it reads the realm graph rather than one object, and the graph is built from
        // the world as attached — nothing above changes who holds what. A seat whose realm this
        // world did not grow, or a government this build does not offer, is a miss rather than a
        // half-applied change.
        if (overlay.Governments.Count > 0 && RealmGraph.Build(_written, _result) is { } graph)
        {
            foreach (var (key, government) in overlay.Governments)
            {
                void No(string why) => Miss("government", key, government, why, o => o.Governments[key] = government);
                if (!titles.TryGetValue(key, out var seat) || seat.Tier != "c"
                    || !GovernmentMap.Assignable.Contains(government))
                {
                    No(!titles.ContainsKey(key) ? Gone : "that government cannot be assigned by this build, or the title is not a county");
                    continue;
                }

                var counties = graph.RealmCounties(seat);
                if (counties.Count == 0) { No("no realm is seated in that county in this world"); continue; }

                SetGovernment(seat, graph.Primary(seat), counties, government);
                applied++;
            }
        }
        else
            foreach (var (key, government) in overlay.Governments)
                Miss("government", key, government, "this world's realms could not be read", o => o.Governments[key] = government);

        // A regiment's key is its place in the roster, so the generated name is the guard. An
        // illustration or icon edit only lands on a regiment that uses that kind of picture: the
        // game takes one or the other, never both.
        var regiments = _written.Retinues?.Regiments.ToDictionary(r => r.Key) ?? [];
        foreach (var (key, edit) in overlay.Regiments)
        {
            void No(string why) => Miss("regiment", key, $"\"{edit.Generated}\"", why, o => o.Regiments[key] = edit);
            if (!regiments.TryGetValue(key, out var regiment) || regiment.Name != edit.Generated)
            {
                No(_written.Retinues is null ? "this world has generated regiments turned off" : Why(regiments.GetValueOrDefault(key)?.Name, edit.Generated));
                continue;
            }
            if (!Try(() => EditRegiment(regiment, r =>
            {
                if (edit.Name is { } name) r.Name = name;
                if (edit.Flavor is { } flavor) r.Flavor = r.Flavor.StartsWith("#F ", StringComparison.Ordinal) ? $"#F {flavor}#!" : flavor;
                if (edit.Damage is { } damage) r.Damage = damage;
                if (edit.Toughness is { } toughness) r.Toughness = toughness;
                if (edit.Pursuit is { } pursuit) r.Pursuit = pursuit;
                if (edit.Screen is { } screen) r.Screen = screen;
                if (edit.SiegeValue is { } siege) r.SiegeValue = siege;
                if (edit.Stack is { } stack) r.Stack = stack;
                if (edit.BuyCost is { } buy) r.BuyCost = buy;
                if (edit.LowMaintenance is { } low) r.LowMaintenance = low;
                if (edit.HighMaintenance is { } high) r.HighMaintenance = high;
                if (edit.ProvisionCost is { } provision) r.ProvisionCost = provision;
                if (edit.Illustration is { } picture && r.Illustration is not null) r.Illustration = picture;
                if (edit.Icon is { } icon && r.Illustration is null) r.Icon = icon;
                if (edit.TerrainBonus is { } terrain)
                {
                    r.TerrainBonus.Clear();
                    foreach (var (ground, changes) in terrain) r.TerrainBonus[ground] = new(changes, StringComparer.Ordinal);
                }
                if (edit.WinterBonus is { } winters)
                {
                    r.WinterNormal.Clear();
                    r.WinterHarsh.Clear();
                    foreach (var (stat, change) in winters.GetValueOrDefault("normal_winter") ?? []) r.WinterNormal[stat] = change;
                    foreach (var (stat, change) in winters.GetValueOrDefault("harsh_winter") ?? []) r.WinterHarsh[stat] = change;
                }
                if (edit.Counters is { } counters)
                {
                    r.Counters.Clear();
                    foreach (var (type, weight) in counters) r.Counters[type] = weight;
                }
            }))) { No(Refused); continue; }
            applied++;
        }

        return (applied, missed);

        // Counted, listed with its reason, and kept: see Unmatched.
        void Miss(string kind, string key, string what, string why, Action<EditOverlay> keep)
        {
            missed++;
            _missed.Add(new EditMiss(kind, key, what, why));
            keep(_unmatched);
        }

        static string Why(string? now, string was)
            => now is null ? Gone : $"that key is \"{now}\" in this world, and the edit was made to \"{was}\"";

        // A name that fails validation is the only way an edit can refuse; it was valid when typed,
        // so this guards against a hand-edited overlay file rather than anything the tool wrote.
        static bool Try(Action apply)
        {
            try { apply(); return true; }
            catch (ArgumentException) { return false; }
        }
    }

    /// <summary>A profile with the single values a loaded-world edit recorded laid over it.</summary>
    private static RulerProfile Overlaid(RulerProfile profile, RulerEdit edit)
    {
        if (edit.Skills is { } skills)
            foreach (var (skill, value) in skills)
                profile = skill switch
                {
                    "martial" => profile with { Martial = value },
                    "prowess" => profile with { Prowess = value },
                    "diplomacy" => profile with { Diplomacy = value },
                    "intrigue" => profile with { Intrigue = value },
                    "stewardship" => profile with { Stewardship = value },
                    "learning" => profile with { Learning = value },
                    _ => profile,
                };

        if (edit.TraitsAdded is not null || edit.TraitsRemoved is not null)
            profile = profile.WithTraits(edit.TraitsRemoved ?? [], edit.TraitsAdded ?? []);

        if (edit.Dread is { } dread) profile = profile with { Dread = dread };
        if (edit.Legitimacy is { } legitimacy) profile = profile with { Legitimacy = legitimacy };
        return profile;
    }

    // --- Reverting ----------------------------------------------------------------------------

    public void Revert(object target)
    {
        // Reverting a culture takes its look with it. The two are separate entries so that neither
        // evicts the other, but to the person clicking Revert on a culture they are one edit. A
        // title and its realm's government are the same arrangement.
        if (target is Culture culture) RevertOne(new EthnicityKey(culture));
        if (GovernmentKeyOf(target) is { } government) RevertOne(government);
        foreach (var side in SideKeys(target)) RevertOne(side);

        RevertOne(target);
    }

    private void RevertOne(object target)
    {
        if (!_originals.TryGetValue(target, out var snapshot)) return;

        var aspects = AspectsOf(target);
        if (snapshot.Differs()) _pending |= aspects;

        snapshot.Restore();
        _originals.Remove(target);
        Changed?.Invoke(aspects);
    }

    public void RevertAll()
    {
        var touched = WorldAspect.None;

        foreach (var (target, snapshot) in _originals)
        {
            if (!snapshot.Differs()) continue;
            touched |= AspectsOf(target);
            snapshot.Restore();
        }

        _pending |= touched;
        _originals.Clear();
        ForgetUnmatched();
        Changed?.Invoke(touched);
    }

    /// <summary>Which files an object of this kind can dirty.</summary>
    private static WorldAspect AspectsOf(object target) => target switch
    {
        Title => WorldAspect.TitleNames | WorldAspect.TitleColors | WorldAspect.TitleWords,
        Culture => WorldAspect.Cultures | WorldAspect.TitleWords,
        EthnicityKey => WorldAspect.Ethnicities,
        GovernmentKey => WorldAspect.Governments,
        Faith or Religion => WorldAspect.Faiths,
        Ruler => WorldAspect.Rulers,
        DevelopmentKey or ProvinceKey => WorldAspect.Governments,
        DynastyDef or DynastyHouseDef => WorldAspect.Dynasties,
        CoatKey => WorldAspect.Coats,
        Regiment => WorldAspect.Regiments,
        _ => WorldAspect.None,
    };
}
