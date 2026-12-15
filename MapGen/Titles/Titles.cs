using System.Globalization;
using System.Text.RegularExpressions;
using Ck3MapGen.Config;
using Ck3MapGen.Core;

namespace Ck3MapGen.MapGen;

public sealed class Title
{
    public required string Tier;      // b, c, d, k, e, h
    public required int Index;        // ordinal within its tier
    public string Key = "";
    public string Name = "";

    public int ProvinceId = -1;

    public List<Title> Children = [];
    public Title? Parent;

    /// <summary>Title tiers as a number, so a hierarchy can be walked biggest-first. Baronies and
    /// anything unrecognised rank 0.</summary>
    public static int TierRank(string tier) => tier switch
    {
        "h" => 5, "e" => 4, "k" => 3, "d" => 2, "c" => 1, _ => 0,
    };

    /// <summary>
    /// The child that is this title's capital: a county's seat barony, a duchy's capital county,
    /// and so on up. Null means the first child, which is CK3's own default.
    ///
    /// A property rather than a reorder of <see cref="Children"/>, and that is load-bearing. Half
    /// a dozen stages sum terrain costs and seed positions over a county's baronies in list
    /// order, and reordering the list changed the floating-point rounding in the last bit — which
    /// flipped ties in the culture, faith and wilderness partitions and rewrote most of the map.
    /// Measured on 2026-09-02: 795 provinces changed culture from a reorder that touched nothing
    /// else. So the order every stage iterates never changes; the writers put the seat first at
    /// write time through <see cref="SeatFirst"/>. Set by <see cref="Capitals"/>.
    /// </summary>
    public Title? Seat;

    /// <summary>The capital child — <see cref="Seat"/>, or the first child when none was chosen.</summary>
    public Title? Capital => Seat ?? (Children.Count > 0 ? Children[0] : null);

    /// <summary>The children with the capital first and the rest in their own order.</summary>
    public IEnumerable<Title> SeatFirst()
    {
        var seat = Capital;
        if (seat is null) yield break;
        yield return seat;
        foreach (var child in Children)
            if (!ReferenceEquals(child, seat)) yield return child;
    }

    public (byte R, byte G, byte B) Color;

    /// <summary>
    /// This one title's own word for itself — "Sultanate", "United Provinces" — in place of
    /// whatever its holder's people would call a realm of its rank, with the style of its holder
    /// in each gender beside it. Null for a title that takes its culture's word, which is nearly
    /// all of them; an import sets it for the titles its countries named. Empires, kingdoms and
    /// duchies only. See <see cref="Emit.TitleTierWriter"/>.
    /// </summary>
    public string? Form;

    /// <inheritdoc cref="Form"/>
    public string? Holder;

    /// <inheritdoc cref="Form"/>
    public string? HolderFemale;

    /// <summary>
    /// A vanilla title laid onto this one: <see cref="Key"/> is vanilla's, its name, adjective and
    /// arms are vanilla's localisation and heraldry, and <see cref="InheritedFields"/> carries the
    /// rest of vanilla's declaration. The de jure children, capital and province are still this
    /// map's. Set by <see cref="VanillaTitles"/> on a world of vanilla titles.
    /// </summary>
    public bool Inherited;

    /// <summary>Vanilla's fields for an <see cref="Inherited"/> title, one per line; see
    /// <see cref="VanillaCatalog.TitleDef.Fields"/>.</summary>
    public IReadOnlyList<string> InheritedFields = [];

    /// <summary>What the base game calls an <see cref="Inherited"/> title.</summary>
    public string? VanillaName;

    /// <summary>
    /// A vanilla title the user has renamed. Its name is then written over the game's, and its
    /// <c>cultural_names</c> are left out, since those outrank the name for holders of the
    /// cultures they list.
    /// </summary>
    public bool Renamed => Inherited && !string.Equals(Name, VanillaName, StringComparison.Ordinal);
}

public static class Titles
{
    public const int MinBaroniesPerCounty = 3;
    public const int MaxBaroniesPerCounty = 7;

    public const int MinCountiesPerDuchy = 4;
    public const int MaxCountiesPerDuchy = 6;

    public const int MinDuchiesPerKingdom = 5;
    public const int MaxDuchiesPerKingdom = 7;

    public const int MinKingdomsPerEmpire = 3;
    public const int MaxKingdomsPerEmpire = 5;

    /// <summary>
    /// The province-to-province land adjacency graph: provinces 1..<paramref name="baronyCount"/>
    /// that share a pixel edge. Pass the passable barony count for baronies only, or the land count
    /// to take impassable provinces in too.
    ///
    /// Built once per map and shared by every stage that asks — see
    /// <see cref="ProvinceMap.AdjacencyCache"/>. It is therefore read-only: a caller that wants to
    /// prune or extend it copies what it needs first (AzgaarHierarchy's Restrict does).
    /// Thread-safe, because ContentWriter's branches ask for it concurrently.
    /// </summary>
    public static IReadOnlyDictionary<int, HashSet<int>> LandAdjacency(ProvinceMap map, int baronyCount, int[] order)
    {
        lock (map.AdjacencyCache)
        {
            if (!map.AdjacencyCache.TryGetValue((order, baronyCount), out var graph))
                map.AdjacencyCache[(order, baronyCount)] = graph = BuildAdjacency(map, baronyCount, order);
            return graph;
        }
    }

    private static Dictionary<int, HashSet<int>> BuildAdjacency(ProvinceMap map, int baronyCount, int[] order)
    {
        var adjacency = new Dictionary<int, HashSet<int>>();
        for (int i = 1; i <= baronyCount; i++) adjacency[i] = [];

        int w = map.Width, h = map.Height;
        var label = map.Label;

        for (int y = 0; y < h; y++)
        {
            int row = y * w;
            int nextRow = (y + 1) * w;

            for (int x = 0; x < w; x++)
            {
                int a = order[label[row + x]];
                if (a < 1 || a > baronyCount) continue;

                if (x + 1 < w) Link(a, order[label[row + x + 1]]);
                if (y + 1 < h) Link(a, order[label[nextRow + x]]);
            }
        }

        return adjacency;

        void Link(int a, int b)
        {
            if (a == b || b < 1 || b > baronyCount) return;
            if (!adjacency.TryGetValue(a, out var sa)) adjacency[a] = sa = [];
            if (!adjacency.TryGetValue(b, out var sb)) adjacency[b] = sb = [];
            sa.Add(b);
            sb.Add(a);
        }
    }

    /// <summary>
    /// Province pairs that face each other across a short stretch of OPEN SEA water.
    /// Major rivers are explicitly excluded so realms do not treat river channels as overseas straits.
    /// </summary>
    private static readonly (int Dx, int Dy)[] Neighbourhood =
        [(-1, 0), (1, 0), (0, -1), (0, 1), (-1, -1), (1, -1), (-1, 1), (1, 1)];

    public static Dictionary<int, HashSet<int>> BuildSeaAdjacency(ProvinceMap map, int baronyCount,
        int[] order, int maxDistance)
    {
        var links = new Dictionary<int, HashSet<int>>();
        if (maxDistance <= 0) return links;

        int width = map.Width, height = map.Height;
        var owner = new int[width * height];
        var dist = new int[width * height];
        var frontier = new Queue<int>();

        // Only open sea/ocean zones count for overseas links — NOT inland major rivers!
        bool IsSeaWater(int cell)
        {
            var seed = map.Seeds[map.Label[cell]];
            return !seed.IsLand && !seed.IsMajorRiver;
        }

        int BaroniedLand(int cell)
        {
            int id = order[map.Label[cell]];
            return map.Seeds[map.Label[cell]].IsLand && id >= 1 && id <= baronyCount ? id : 0;
        }

        // Every sea pixel touching a coast starts the flood, carrying the province behind it.
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                int cell = y * width + x;
                if (!IsSeaWater(cell)) continue;

                foreach (var (dx, dy) in Neighbourhood)
                {
                    int nx = x + dx, ny = y + dy;
                    if (nx < 0 || ny < 0 || nx >= width || ny >= height) continue;

                    int id = BaroniedLand(ny * width + nx);
                    if (id == 0) continue;

                    owner[cell] = id;
                    dist[cell] = 1;
                    frontier.Enqueue(cell);
                    break;
                }
            }
        }

        while (frontier.Count > 0)
        {
            int cell = frontier.Dequeue();
            if (dist[cell] >= maxDistance) continue;

            int x = cell % width, y = cell / width;
            foreach (var (dx, dy) in Neighbourhood)
            {
                int nx = x + dx, ny = y + dy;
                if (nx < 0 || ny < 0 || nx >= width || ny >= height) continue;

                int next = ny * width + nx;
                if (owner[next] != 0 || !IsSeaWater(next)) continue;

                owner[next] = owner[cell];
                dist[next] = dist[cell] + 1;
                frontier.Enqueue(next);
            }
        }

        // Where two fronts meet, the water between their coasts is as wide as the two distances added together.
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                int cell = y * width + x;
                int a = owner[cell];
                if (a == 0) continue;

                if (x + 1 < width) Meet(cell, cell + 1);
                if (y + 1 < height) Meet(cell, cell + width);
            }
        }

        return links;

        void Meet(int cell, int other)
        {
            int a = owner[cell], b = owner[other];
            if (b == 0 || a == b) return;
            if (dist[cell] + dist[other] > maxDistance) return;

            if (!links.TryGetValue(a, out var sa)) links[a] = sa = [];
            if (!links.TryGetValue(b, out var sb)) links[b] = sb = [];
            sa.Add(b);
            sb.Add(a);
        }
    }

    private static int Overseas(List<List<int>> clusters, IReadOnlyDictionary<int, HashSet<int>> landAdjacency)
    {
        int split = 0;

        foreach (var cluster in clusters)
        {
            if (cluster.Count <= 1) continue;

            var members = cluster.ToHashSet();
            var seen = new HashSet<int> { cluster[0] };
            var stack = new Stack<int>([cluster[0]]);

            while (stack.Count > 0)
            {
                if (!landAdjacency.TryGetValue(stack.Pop(), out var neighbours)) continue;
                foreach (int next in neighbours)
                    if (members.Contains(next) && seen.Add(next)) stack.Push(next);
            }

            if (seen.Count < cluster.Count) split++;
        }

        return split;
    }

    internal static Dictionary<int, HashSet<int>> Union(
        IReadOnlyDictionary<int, HashSet<int>> land, IReadOnlyDictionary<int, HashSet<int>> sea)
    {
        var merged = new Dictionary<int, HashSet<int>>(land.Count);
        foreach (var (key, values) in land) merged[key] = [.. values];

        foreach (var (key, values) in sea)
        {
            if (!merged.TryGetValue(key, out var set)) merged[key] = set = [];
            set.UnionWith(values);
        }

        return merged;
    }

    private const int SettlePasses = 12;

    internal static List<List<int>> Cluster(
        IReadOnlyList<int> members,
        IReadOnlyDictionary<int, HashSet<int>> adjacency,
        int minSize,
        int maxSize,
        Rng rng,
        (double X, double Y)[] positions)
    {
        var assigned = new HashSet<int>();
        var clusters = new List<List<int>>();

        var seeds = members.ToList();
        Shuffle(seeds, rng);

        var candidates = new List<int>();

        foreach (int start in seeds)
        {
            if (!assigned.Add(start)) continue;

            int targetSize = rng.Int(minSize, maxSize);

            var cluster = new List<int> { start };
            var (cx, cy) = At(positions, start);

            candidates.Clear();
            Offer(start);

            while (cluster.Count < targetSize && candidates.Count > 0)
            {
                int bestAt = -1;
                double best = double.PositiveInfinity;

                for (int i = 0; i < candidates.Count; i++)
                {
                    if (assigned.Contains(candidates[i])) continue;

                    double cost = DistanceSquared((cx, cy), At(positions, candidates[i]));
                    if (cost >= best) continue;

                    best = cost;
                    bestAt = i;
                }

                if (bestAt < 0) break;

                int chosen = candidates[bestAt];
                candidates.RemoveAt(bestAt);
                assigned.Add(chosen);
                cluster.Add(chosen);

                var (px, py) = At(positions, chosen);
                cx += (px - cx) / cluster.Count;
                cy += (py - cy) / cluster.Count;

                Offer(chosen);
            }

            clusters.Add(cluster);

            void Offer(int member)
            {
                if (!adjacency.TryGetValue(member, out var links)) return;
                foreach (int n in links)
                    if (!assigned.Contains(n)) candidates.Add(n);
            }
        }

        Settle(clusters, adjacency, positions, minSize, maxSize);
        return clusters;
    }

    private static void Settle(List<List<int>> clusters, IReadOnlyDictionary<int, HashSet<int>> adjacency,
        (double X, double Y)[] positions, int minSize, int maxSize)
    {
        var owner = new Dictionary<int, int>();
        for (int i = 0; i < clusters.Count; i++)
            foreach (int member in clusters[i]) owner[member] = i;

        var centre = new (double X, double Y)[clusters.Count];
        for (int i = 0; i < clusters.Count; i++) centre[i] = Centre(clusters[i], positions);

        var order = owner.Keys.ToList();

        for (int pass = 0; pass < SettlePasses; pass++)
        {
            int moved = 0;

            foreach (int member in order)
            {
                int from = owner[member];
                if (clusters[from].Count <= minSize) continue;
                if (!adjacency.TryGetValue(member, out var links)) continue;

                var here = At(positions, member);
                double bestCost = DistanceSquared(centre[from], here);
                int best = -1;

                foreach (int link in links)
                {
                    if (!owner.TryGetValue(link, out int to) || to == from) continue;
                    if (clusters[to].Count >= maxSize) continue;

                    double cost = DistanceSquared(centre[to], here);
                    if (cost >= bestCost) continue;

                    bestCost = cost;
                    best = to;
                }

                if (best < 0) continue;
                if (!StaysConnected(clusters[from], member, adjacency)) continue;

                clusters[from].Remove(member);
                clusters[best].Add(member);
                owner[member] = best;
                centre[from] = Centre(clusters[from], positions);
                centre[best] = Centre(clusters[best], positions);
                moved++;
            }

            if (moved == 0) break;
        }
    }

    private static bool StaysConnected(List<int> cluster, int dropped,
        IReadOnlyDictionary<int, HashSet<int>> adjacency)
    {
        var remaining = new HashSet<int>(cluster);
        remaining.Remove(dropped);
        if (remaining.Count <= 1) return true;

        var seen = new HashSet<int>();
        var queue = new Queue<int>();

        int start = remaining.First();
        seen.Add(start);
        queue.Enqueue(start);

        while (queue.Count > 0)
        {
            if (!adjacency.TryGetValue(queue.Dequeue(), out var links)) continue;
            foreach (int n in links)
                if (remaining.Contains(n) && seen.Add(n)) queue.Enqueue(n);
        }

        return seen.Count == remaining.Count;
    }

    private static double DistanceSquared((double X, double Y) a, (double X, double Y) b)
    {
        double dx = a.X - b.X, dy = a.Y - b.Y;
        return dx * dx + dy * dy;
    }

    private static (double X, double Y) At((double X, double Y)[] positions, int member)
        => member >= 0 && member < positions.Length ? positions[member] : (0, 0);

    internal static List<List<int>> AbsorbUndersized(List<List<int>> clusters,
        IReadOnlyDictionary<int, HashSet<int>> adjacency, int minSize, int maxSize,
        (double X, double Y)[]? positions = null)
    {
        var owner = new Dictionary<int, int>();
        for (int i = 0; i < clusters.Count; i++)
            foreach (int member in clusters[i]) owner[member] = i;

        var stranded = new HashSet<int>();

        while (true)
        {
            int source = -1;
            for (int i = 0; i < clusters.Count; i++)
            {
                if (clusters[i].Count == 0 || clusters[i].Count >= minSize || stranded.Contains(i))
                    continue;
                if (source < 0 || clusters[i].Count < clusters[source].Count) source = i;
            }

            if (source < 0) break;

            var neighbours = new HashSet<int>();
            foreach (int member in clusters[source])
            {
                if (!adjacency.TryGetValue(member, out var links)) continue;
                foreach (int link in links)
                    if (owner.TryGetValue(link, out int other) && other != source) neighbours.Add(other);
            }

            if (neighbours.Count == 0)
            {
                int nearest = positions is null ? -1 : Nearest(clusters, positions, source);
                if (nearest < 0) { stranded.Add(source); continue; }
                neighbours.Add(nearest);
            }

            int target = -1;
            foreach (int candidate in neighbours.OrderBy(n => n))
            {
                if (clusters[candidate].Count == 0) continue;
                bool roomy = clusters[candidate].Count + clusters[source].Count <= maxSize;
                bool targetRoomy = target >= 0
                    && clusters[target].Count + clusters[source].Count <= maxSize;

                if (target < 0
                    || (roomy && !targetRoomy)
                    || (roomy == targetRoomy && clusters[candidate].Count < clusters[target].Count))
                    target = candidate;
            }

            if (target < 0) { stranded.Add(source); continue; }

            foreach (int member in clusters[source])
            {
                clusters[target].Add(member);
                owner[member] = target;
            }

            clusters[source].Clear();
        }

        return [.. clusters.Where(c => c.Count > 0)];
    }

    /// <summary>
    /// A small world runs out of children before a tier reaches a world's worth of titles: eight
    /// kingdoms under a floor of four per empire can only ever make two empires, and two empires
    /// cannot carry a hegemony that is not the whole map. When <paramref name="current"/> has fewer
    /// than <paramref name="want"/> groups, this re-groups the same members at smaller sizes — the
    /// largest size first, down to pairs — and keeps the first grouping that reaches the count, or
    /// else whichever grouping came closest. Maps that already reach it never get here, so their
    /// titles are unchanged.
    ///
    /// Several tries per size, because the greedy clusterer strands single members that the absorb
    /// pass then folds back into a neighbour, and whether it does so depends on the seed order.
    /// </summary>
    private static List<List<int>> Regroup(string tier, List<List<int>> current, int members,
        IReadOnlyDictionary<int, HashSet<int>> adjacency, (double X, double Y)[] positions,
        int want, int ordinaryFloor, Rng rng)
    {
        if (current.Count >= want || members < 4) return current;

        var best = current;
        int top = Math.Clamp(members / want, 2, Math.Max(2, ordinaryFloor - 1));
        var range = Enumerable.Range(0, members).ToList();

        for (int size = top; size >= 2 && best.Count < want; size--)
            foreach (int hi in (int[])[size + 1, size])
                for (int attempt = 0; attempt < RegroupAttempts && best.Count < want; attempt++)
                {
                    var tried = AbsorbUndersized(Cluster(range, adjacency, size, hi, rng, positions),
                                                 adjacency, size, hi, positions);
                    if (tried.Count > best.Count) best = tried;
                }

        Console.WriteLine($"  small world: {members} children made {current.Count} {tier}; " +
                          $"re-grouped smaller into {best.Count} (wanted {want})");
        return best;
    }

    private const int RegroupAttempts = 4;

    private static int Nearest(List<List<int>> clusters, (double X, double Y)[] positions, int source)
    {
        var (x, y) = Centre(clusters[source], positions);

        int best = -1;
        double bestDistance = double.PositiveInfinity;

        for (int i = 0; i < clusters.Count; i++)
        {
            if (i == source || clusters[i].Count == 0) continue;

            var (ox, oy) = Centre(clusters[i], positions);
            double dx = ox - x, dy = oy - y;
            double distance = dx * dx + dy * dy;

            if (distance >= bestDistance) continue;
            bestDistance = distance;
            best = i;
        }

        return best;
    }

    internal static (double X, double Y) Centre(List<int> cluster, (double X, double Y)[] positions)
    {
        double x = 0, y = 0;
        int counted = 0;

        foreach (int member in cluster)
        {
            if (member < 0 || member >= positions.Length) continue;
            x += positions[member].X;
            y += positions[member].Y;
            counted++;
        }

        return counted == 0 ? (0, 0) : (x / counted, y / counted);
    }

    internal static (double X, double Y)[] Roll(List<List<int>> clusters,
        (double X, double Y)[] positions)
        => [.. clusters.Select(c => Centre(c, positions))];

    internal static void Shuffle<T>(List<T> list, Rng rng)
    {
        for (int i = list.Count - 1; i > 0; i--)
        {
            int j = Math.Clamp(rng.Int(0, i), 0, i);
            (list[i], list[j]) = (list[j], list[i]);
        }
    }

    internal static Dictionary<int, HashSet<int>> LiftAdjacency(
        List<List<int>> clusters, IReadOnlyDictionary<int, HashSet<int>> below)
    {
        var owner = new Dictionary<int, int>();
        for (int i = 0; i < clusters.Count; i++)
            foreach (int m in clusters[i]) owner[m] = i;

        var lifted = new Dictionary<int, HashSet<int>>();
        for (int i = 0; i < clusters.Count; i++) lifted[i] = [];

        foreach (var (member, neighbors) in below)
        {
            if (!owner.TryGetValue(member, out int a)) continue;
            foreach (int n in neighbors)
            {
                if (!owner.TryGetValue(n, out int b) || a == b) continue;
                lifted[a].Add(b);
                lifted[b].Add(a);
            }
        }

        return lifted;
    }

    public static List<Title> Build(ProvinceMap map, int baronyCount, int[] order, MapConfig cfg, Rng rng)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();

        // 1. Strict land-to-land adjacency for baronies (no crossing major rivers)
        var adjacency = LandAdjacency(map, baronyCount, order);

        // 2. Sea-only bridges (strait crossings) for higher tiers
        int bridge = (int)Math.Round(cfg.Scaled(cfg.SeaBridgePixelsAtVanilla));
        var seaAdjacency = BuildSeaAdjacency(map, baronyCount, order, bridge);

        var provinceIds = Enumerable.Range(1, baronyCount).ToList();
        var baronies = new List<Title>(baronyCount);
        for (int i = 0; i < baronyCount; i++)
            baronies.Add(new Title { Tier = "b", Index = i, ProvinceId = provinceIds[i] });

        var byProvince = baronies.ToDictionary(b => b.ProvinceId);

        var provincePosition = new (double X, double Y)[baronyCount + 1];
        for (int label = 0; label < order.Length; label++)
        {
            int id = order[label];
            if (id >= 1 && id <= baronyCount)
                provincePosition[id] = (map.Seeds[label].X, map.Seeds[label].Y);
        }

        // Counties: strictly clustered along land banks
        // The consts above are the defaults; the settings are what a map actually runs with, so a
        // county can be retuned without a rebuild. Clamped rather than trusted: a ceiling below the
        // floor would make Cluster grow counties it then immediately rejects.
        int minBaronies = Math.Max(1, cfg.MinBaroniesPerCounty);
        int maxBaronies = Math.Max(minBaronies, cfg.MaxBaroniesPerCounty);

        var countyClusters = Cluster(provinceIds, adjacency, minBaronies,
            maxBaronies, rng, provincePosition);
        var counties = Wrap("c", countyClusters, c => c.Select(p => byProvince[p]));

        var countyPosition = Roll(countyClusters, provincePosition);

        // Duchies: clustered with land adjacency and absorbed across straits if needed
        var duchyAdjacency = LiftAdjacency(countyClusters, adjacency);
        var duchySea = LiftAdjacency(countyClusters, seaAdjacency);
        var duchyClusters = AbsorbUndersized(
            Cluster(Enumerable.Range(0, counties.Count).ToList(), duchyAdjacency,
                MinCountiesPerDuchy, MaxCountiesPerDuchy, rng, countyPosition),
            Union(duchyAdjacency, duchySea), cfg.MinChildrenPerTitle, MaxCountiesPerDuchy);
        var duchies = Wrap("d", duchyClusters, c => c.Select(i => counties[i]));
        var duchyPosition = Roll(duchyClusters, countyPosition);

        // Kingdoms: can span across maritime sea links
        var kingdomAdjacency = LiftAdjacency(duchyClusters, duchyAdjacency);
        var kingdomSea = LiftAdjacency(duchyClusters, duchySea);
        var kingdomClusters = AbsorbUndersized(
            Cluster(Enumerable.Range(0, duchies.Count).ToList(), Union(kingdomAdjacency, kingdomSea),
                MinDuchiesPerKingdom, MaxDuchiesPerKingdom, rng, duchyPosition),
            Union(kingdomAdjacency, kingdomSea), cfg.MinChildrenPerTitle, MaxDuchiesPerKingdom,
            duchyPosition);
        kingdomClusters = Regroup("kingdoms", kingdomClusters, duchies.Count,
            Union(kingdomAdjacency, kingdomSea), duchyPosition, 2 * MinEmpiresPerWorld,
            Math.Max(MinDuchiesPerKingdom, cfg.MinChildrenPerTitle), rng);
        var kingdoms = Wrap("k", kingdomClusters, c => c.Select(i => duchies[i]));
        var kingdomPosition = Roll(kingdomClusters, duchyPosition);

        // Empires: grand realms across landmasses
        var empireAdjacency = LiftAdjacency(kingdomClusters, kingdomAdjacency);
        var empireSea = LiftAdjacency(kingdomClusters, kingdomSea);
        var empireClusters = AbsorbUndersized(
            Cluster(Enumerable.Range(0, kingdoms.Count).ToList(), Union(empireAdjacency, empireSea),
                MinKingdomsPerEmpire, MaxKingdomsPerEmpire, rng, kingdomPosition),
            Union(empireAdjacency, empireSea), cfg.MinChildrenPerTitle, MaxKingdomsPerEmpire,
            kingdomPosition);
        empireClusters = Regroup("empires", empireClusters, kingdoms.Count,
            Union(empireAdjacency, empireSea), kingdomPosition, MinEmpiresPerWorld,
            Math.Max(MinKingdomsPerEmpire, cfg.MinChildrenPerTitle), rng);

        var empires = Wrap("e", empireClusters, c => c.Select(i => kingdoms[i]));

        AssignColors(empires, rng, cfg.DeJureColorCoding);

        // Lifted one more rung than the clustering needed, purely so the hegemony can be given a
        // heartland: `empireAdjacency` is a graph of kingdoms, and the crown reasons about empires.
        Crown(empires, rng,
              ByTitle(empires, LiftAdjacency(empireClusters, empireAdjacency)),
              ByTitle(empires, LiftAdjacency(empireClusters, empireSea)),
              provincePosition);

        int seaLinked = seaAdjacency.Values.Sum(s => s.Count) / 2;
        Console.WriteLine($"  titles: {empires.Count} empires, {kingdoms.Count} kingdoms, " +
                          $"{duchies.Count} duchies, {counties.Count} counties, {baronies.Count} baronies " +
                          $"({sw.ElapsedMilliseconds} ms)");
        Console.WriteLine($"  sea links: {seaLinked} province pairs within {bridge} px of water — " +
                          $"{Overseas(kingdomClusters, duchyAdjacency)} of {kingdoms.Count} kingdoms and " +
                          $"{Overseas(empireClusters, kingdomAdjacency)} of {empires.Count} empires " +
                          $"span more than one landmass");

        Console.WriteLine($"  singleton titles left stranded: " +
                          $"{duchyClusters.Count(c => c.Count == 1)} duchies, " +
                          $"{kingdomClusters.Count(c => c.Count == 1)} kingdoms, " +
                          $"{empireClusters.Count(c => c.Count == 1)} empires");
        return empires;

    }

    /// <summary>
    /// Turns clusters of child indices into titles of one tier, parenting as it goes.
    ///
    /// Lifted out of <see cref="Build"/> so the Azgaar-constrained builder can wrap its own clusters
    /// the same way rather than growing a second, subtly different version of this.
    /// </summary>
    internal static List<Title> Wrap(string tier, List<List<int>> clusters,
        Func<List<int>, IEnumerable<Title>> resolve)
    {
        var result = new List<Title>(clusters.Count);
        for (int i = 0; i < clusters.Count; i++)
        {
            var title = new Title { Tier = tier, Index = i };
            foreach (var child in resolve(clusters[i]))
            {
                child.Parent = title;
                title.Children.Add(child);
            }
            result.Add(title);
        }
        return result;
    }

    /// <summary>
    /// Colours a finished hierarchy. The Azgaar-constrained builder assembles its own roots and so
    /// never reaches the colouring at the end of <see cref="Build"/>; this is that step, exposed.
    /// </summary>
    internal static void AssignColorsTo(List<Title> empires, Rng rng, bool deJure = true)
        => AssignColors(empires, rng, deJure);

    /// <summary>
    /// Below this many empires there is no world for a hegemony to be the hegemony *of*.
    ///
    /// One empire is the degenerate case the tier cannot survive: a hegemony over it is the same
    /// realm drawn twice, and the formation decision would ask a claimant to hold the empire he
    /// already holds.
    /// </summary>
    private const int MinEmpiresPerHegemony = 2;

    /// <summary>
    /// Fewest empires a world should have. Four is the smallest count where two neighbouring
    /// empires can outweigh the largest one and still leave half the map outside the crown; below
    /// it, <see cref="Build"/> re-groups the kingdoms into smaller empires.
    /// </summary>
    private const int MinEmpiresPerWorld = 4;

    /// <summary>
    /// The key the generated hegemony is written under: vanilla's, on purpose.
    ///
    /// All Under Heaven hardcodes <c>title:h_china</c> some 220 times across the Dynastic Cycle
    /// situation, the celestial government's ministry, the Mandate casus belli and the tribute
    /// missions, and a hundred more times in localisation datafunctions. Under a key of its own the
    /// hegemony was a border and a name; under this one every one of those references resolves to
    /// it, and the Dynastic Cycle can be started on it (Emit/Gameplay/DynasticCycleWriter.cs). The price is
    /// that vanilla's rules about that key apply too — <c>is_alliance_valid</c> forbids alliances
    /// with its holder — and that vanilla's "China" strings have to be re-worded, which
    /// BaseFilesToCopy/Core/localization/english/zz_gen_dynastic_cycle_l_english.yml does.
    ///
    /// Only the KEY is vanilla's. The name, adjective and colour are generated, and
    /// CompatibilityWriter skips the shim it would otherwise write for this key whenever a
    /// hegemony exists. On a map too small for one, h_china stays a shim and nothing starts.
    /// </summary>
    public const string HegemonyKey = "h_china";

    /// <summary>
    /// The most of the world's counties a hegemony should ever claim de jure.
    ///
    /// A preference rather than a rule — a three-empire world cannot put two empires under a crown
    /// and stay under any share worth naming, and the fallbacks below ignore it rather than refuse
    /// to build one. But wherever the map allows a choice, this is what keeps the hegemony a power
    /// on the map instead of a second drawing of it: under half the world, so the ground it does not
    /// claim is still most of the ground there is.
    /// </summary>
    private const double HegemonyMaxShare = 0.45;

    /// <summary>
    /// The share past which no hegemony is built at all.
    ///
    /// The soft cap above is a preference the search concedes when the land will not meet it; this
    /// is not conceded, and the map goes without a hegemony instead. A three-empire world measured
    /// 2026-09-07 is why it exists: with every empire on a landmass of its own the search fell
    /// through to the sea-linked fallback and crowned 73 % of the world, which is the whole-map
    /// hegemony this rework exists to kill, wearing a smaller number. Over half the world under one
    /// de jure title is not a hegemony, it is the map — and a map too small or too scattered to
    /// support one is better off with none: <c>h_china</c> stays a shim, nothing starts, and every
    /// path for that case already exists because maps under two empires have always taken it.
    /// </summary>
    private const double HegemonyHardMaxShare = 0.55;

    /// <summary>
    /// The hard cap a small world gets instead, and the county counts it scales between. A small
    /// map has few empires, so the lightest pair that outweighs the largest is a bigger slice of it;
    /// and a hegemony on a small map should be a bigger slice, because the map is the region. At
    /// <see cref="SmallWorldCounties"/> or fewer the cap is this; at <see cref="LargeWorldCounties"/>
    /// or more it is <see cref="HegemonyHardMaxShare"/>; linear between.
    /// </summary>
    private const double SmallWorldHardMaxShare = 0.72;
    private const int SmallWorldCounties = 250;
    private const int LargeWorldCounties = 700;

    private static double HardMaxShare(int counties)
    {
        double t = Math.Clamp((double)(counties - SmallWorldCounties) / (LargeWorldCounties - SmallWorldCounties), 0, 1);
        return SmallWorldHardMaxShare + (HegemonyHardMaxShare - SmallWorldHardMaxShare) * t;
    }

    /// <summary>
    /// Puts one title above a contiguous group of empires — the world's hegemony — and returns it,
    /// or null when the map is too small to warrant one.
    ///
    /// <para><b>It is a region, not the map.</b> The first version parented every empire on the
    /// planet, which made the hegemony's de jure border the coastline and nothing else: a title
    /// that claimed everything said nothing, the Dynastic Cycle's "share of your de jure land"
    /// tests measured against the whole world (see <c>Emit/Gameplay/DynasticCycleWriter.cs</c>), and no
    /// starting hegemon could ever look like one. What is built now is the shape a real hegemony
    /// has — a heartland of neighbouring empires, one landmass wherever the land offers one,
    /// large enough that no single empire outweighs it and small enough that the rest of the world
    /// is still the rest of the world.</para>
    ///
    /// <para>The extent is the <em>smallest</em> contiguous group of empires that outweighs the
    /// largest empire on the map, searched on the biggest landmass first (see
    /// <see cref="ChooseExtent"/>). Smallest, because a hegemony only has to stand above the crowns
    /// beneath it: taking more ground than that is how the old one ended up being the world.</para>
    ///
    /// De jure is not vassalage — CK3 makes an empire's holder a vassal only where history says
    /// <c>liege =</c>, which is why vanilla still writes that line for titles already nested inside
    /// <c>h_china</c>. So a hegemony nobody holds costs the starting map nothing at all: it paints
    /// a border, answers the hardcoded references, and waits for someone to earn it.
    /// </summary>
    /// <param name="land">
    /// Which empires border which by land, when the caller knows. Without it there is no way to
    /// tell a heartland from a scatter, and the extent falls back to the two largest empires.
    /// </param>
    /// <param name="sea">Empire borders across the short crossings the map counts as adjacency.</param>
    /// <param name="provincePosition">
    /// Where each barony's province sits, indexed by province id, when the caller knows. It lets
    /// the search bridge open water wider than <paramref name="sea"/> reaches when nothing else
    /// joins two empires (see <see cref="ChooseExtent"/>); without it such a map gets no hegemony.
    /// </param>
    internal static Title? Crown(List<Title> empires, Rng rng,
        IReadOnlyDictionary<Title, HashSet<Title>>? land = null,
        IReadOnlyDictionary<Title, HashSet<Title>>? sea = null,
        (double X, double Y)[]? provincePosition = null)
    {
        if (empires.Count < MinEmpiresPerHegemony) return null;

        var extent = ChooseExtent(empires, land, sea, provincePosition);

        if (extent is not { Count: >= MinEmpiresPerHegemony })
        {
            Console.WriteLine($"  hegemony: none — no group of {empires.Count} empires is both "
                            + "contiguous and small enough to be a hegemony rather than the map");
            return null;
        }

        var hegemony = new Title { Tier = "h", Index = 0 };

        // In map order, never in the order the search happened to reach them: a Title's child order
        // decides its capital and is load-bearing everywhere downstream.
        foreach (var empire in empires)
        {
            if (!extent.Contains(empire)) continue;
            empire.Parent = hegemony;
            hegemony.Children.Add(empire);
        }

        // A hue of its own, and deliberately *not* one the empires are shaded from. Running these
        // empires through DistributeChildren would pull the whole map into a single colour family
        // and erase the de jure borders the empire palette exists to draw.
        hegemony.Color = new Hsl(rng.Float(0f, 360f), rng.Float(0.55f, 0.85f),
                                 rng.Float(0.42f, 0.58f)).ToRgb();

        int claimed = Flatten([hegemony]).Count(t => t.Tier == "c");
        int world = empires.Sum(e => Flatten([e]).Count(t => t.Tier == "c"));
        int biggest = empires.Max(e => Flatten([e]).Count(t => t.Tier == "c"));

        Console.WriteLine($"  hegemony: {hegemony.Children.Count} of {empires.Count} empires under one crown, "
                        + $"{claimed} of {world} counties ({(double)claimed / Math.Max(1, world):P0}) — "
                        + $"{(double)claimed / Math.Max(1, biggest):0.0}x the largest empire");

        return hegemony;
    }

    /// <summary>
    /// The ground the hegemony should cover: the smallest contiguous group of empires that
    /// outweighs the largest single empire on the map, preferring one landmass and under
    /// <see cref="HegemonyMaxShare"/> of the world.
    ///
    /// Weighed in counties rather than in empires, because empires vary by a factor of two and a
    /// count of them says nothing about how much of the map a border encloses. The floor is the
    /// largest empire anywhere, not the largest inside the group: a hegemony that some emperor
    /// outweighs is not one, however contiguous.
    ///
    /// Searched greedily from every empire in turn — grow from a seed by whichever neighbour adds
    /// the least, stop as soon as the floor is passed, keep the lightest finished group — which on
    /// graphs this small (a world is five to a dozen empires) lands on the true minimum or within
    /// one empire of it, without an exponential enumeration.
    ///
    /// The four attempts below are in order of how much they concede. A group inside one landmass
    /// and under the cap is the shape being aimed at; then the same without the cap, for a world of
    /// three empires where any pair is most of it; then the same allowing the short sea crossings
    /// the rest of the hierarchy already treats as adjacency, for an archipelago; and last, when no
    /// two empires meet even across those, the narrowest stretches of open water between them (see
    /// <see cref="Crossings"/>) — an archipelago whose empires each sit on their own island group.
    /// </summary>
    private static HashSet<Title>? ChooseExtent(List<Title> empires,
        IReadOnlyDictionary<Title, HashSet<Title>>? land,
        IReadOnlyDictionary<Title, HashSet<Title>>? sea,
        (double X, double Y)[]? provincePosition = null)
    {
        var weight = empires.ToDictionary(e => e, e => Flatten([e]).Count(t => t.Tier == "c"));

        int total = weight.Values.Sum();
        int floor = weight.Values.Max();
        int ceiling = (int)(HardMaxShare(total) * total);

        // A map with no adjacency at hand — no provinces, so no notion of what touches what. The
        // two largest empires are the only defensible guess: contiguity cannot be checked, so the
        // smallest group that clears the floor cannot be preferred over a scattered one.
        if (land is null)
        {
            var guess = empires.OrderByDescending(e => weight[e]).ThenBy(e => e.Index)
                               .Take(MinEmpiresPerHegemony).ToHashSet();
            return guess.Sum(e => weight[e]) <= ceiling ? guess : null;
        }

        var union = sea is null ? land : Merge(land, sea);
        var continents = Components(empires, land)
            .Where(c => c.Count >= MinEmpiresPerHegemony)
            .OrderByDescending(c => c.Sum(e => weight[e]))
            .ThenBy(c => c.Min(e => e.Index))
            .ToList();

        // Three strategies, each tried at the preferred cap before any of them is tried at the
        // ceiling. Nothing is tried past the ceiling at all: a map that cannot put a hegemony on
        // less than that much of itself gets no hegemony (see HegemonyHardMaxShare).
        int[] limits = [(int)(HegemonyMaxShare * total), ceiling];
        foreach (int limit in limits)
        {
            // A whole landmass, when one of them happens to be the right size to be a hegemony.
            // The best answer the map can give — the border is a coastline rather than a line drawn
            // between two empires for arithmetic's sake — so it is tried before any group is grown,
            // and the largest such landmass wins.
            if (continents.FirstOrDefault(c => c.Sum(e => weight[e]) > floor
                                            && c.Sum(e => weight[e]) <= limit) is { } continent)
                return [.. continent];

            // Failing that, the lightest group a single landmass can offer, across all of them
            // rather than the first the biggest one yields: a map lumpy enough to reach this stage
            // is better served by restraint than by a heartland story.
            if (continents.Select(c => Grow(c, land, weight, floor, limit)).OfType<HashSet<Title>>()
                          .OrderBy(p => p.Sum(e => weight[e])).ThenBy(p => p.Min(e => e.Index))
                          .FirstOrDefault() is { } pick)
                return pick;

            // Last, across the short crossings. An archipelago world has no landmass with two
            // empires on it, and a hegemony reaching over a strait is a real shape — but it is the
            // shape that is hardest for a realm to actually hold, so it goes behind the others.
            if (Grow(empires, union, weight, floor, limit) is { } overseas) return overseas;
        }

        // Open water, when nothing above joined any two empires. The clusterer that builds kingdoms
        // and empires falls back to the nearest title when a stranded one has no neighbour at all
        // (AbsorbUndersized), so on an archipelago every empire can span several island groups
        // while no two of them come within a sea link of each other. Measured 2026-09-28 on a Forge
        // archipelago (seed 478829, Highlands): four empires, the nearest pair 104 px of water
        // apart against a 98 px link, weights that allowed four different crowns — and no
        // hegemony, because the graph the groups grow over had no edges.
        //
        // So the gaps are opened one at a time, narrowest first, and the search re-run after each:
        // the first crossing that makes a hegemony possible is the one it reaches over. The
        // preferred cap is tried across every crossing before the ceiling is tried across any —
        // the same order as above, because a wider strait costs the crown less than half the world.
        if (provincePosition is not null)
        {
            var crossings = Crossings(empires, union, provincePosition);

            foreach (int limit in limits)
            {
                var reach = empires.ToDictionary(e => e,
                    e => union.TryGetValue(e, out var n) ? new HashSet<Title>(n) : []);

                foreach (var (a, b, gap) in crossings)
                {
                    reach[a].Add(b);
                    reach[b].Add(a);

                    if (Grow(empires, reach, weight, floor, limit) is not { } bridged) continue;

                    Console.WriteLine($"  hegemony: no two empires meet by land or sea link — reaching " +
                                      $"over open water, {gap:0} px between the nearest baronies");
                    return bridged;
                }
            }
        }

        return null;
    }

    /// <summary>
    /// Every pair of empires the adjacency graph does not already join, with the gap between them —
    /// the distance between their two nearest baronies — narrowest first. Ties by index, so the
    /// same world always bridges the same water.
    /// </summary>
    private static List<(Title A, Title B, double Gap)> Crossings(List<Title> empires,
        IReadOnlyDictionary<Title, HashSet<Title>> adjacency, (double X, double Y)[] provincePosition)
    {
        var points = empires.ToDictionary(e => e, e => Flatten([e])
            .Where(t => t.Tier == "b" && t.ProvinceId >= 0 && t.ProvinceId < provincePosition.Length)
            .Select(t => provincePosition[t.ProvinceId])
            .ToArray());

        var result = new List<(Title A, Title B, double Gap)>();

        for (int i = 0; i < empires.Count; i++)
            for (int j = i + 1; j < empires.Count; j++)
            {
                var (a, b) = (empires[i], empires[j]);
                if (adjacency.TryGetValue(a, out var joined) && joined.Contains(b)) continue;
                if (points[a].Length == 0 || points[b].Length == 0) continue;

                double nearest = double.PositiveInfinity;
                foreach (var p in points[a])
                    foreach (var q in points[b])
                        nearest = Math.Min(nearest, DistanceSquared(p, q));

                result.Add((a, b, Math.Sqrt(nearest)));
            }

        return [.. result.OrderBy(c => c.Gap)
                         .ThenBy(c => Math.Min(c.A.Index, c.B.Index))
                         .ThenBy(c => Math.Max(c.A.Index, c.B.Index))];
    }

    /// <summary>
    /// The lightest connected group of at least <see cref="MinEmpiresPerHegemony"/> empires that
    /// weighs more than <paramref name="floor"/> and no more than <paramref name="limit"/>, or null
    /// when the pool holds none.
    /// </summary>
    private static HashSet<Title>? Grow(IReadOnlyCollection<Title> pool,
        IReadOnlyDictionary<Title, HashSet<Title>> adjacency,
        Dictionary<Title, int> weight, int floor, int limit)
    {
        var inside = new HashSet<Title>(pool);
        HashSet<Title>? best = null;
        int bestWeight = int.MaxValue;

        foreach (var seed in pool.OrderBy(e => e.Index))
        {
            var group = new HashSet<Title> { seed };
            int sum = weight[seed];

            while (group.Count < inside.Count && (sum <= floor || group.Count < MinEmpiresPerHegemony))
            {
                // The neighbour that adds the least, so the finished group overshoots the floor by
                // as little as the map allows. Ties by index, so the same world always grows the
                // same hegemony.
                var next = group
                    .SelectMany(m => adjacency.TryGetValue(m, out var n) ? (IEnumerable<Title>)n : [])
                    .Where(n => inside.Contains(n) && !group.Contains(n))
                    .Distinct()
                    .OrderBy(n => weight[n]).ThenBy(n => n.Index)
                    .FirstOrDefault();

                if (next is null) break;
                group.Add(next);
                sum += weight[next];
            }

            if (sum <= floor || group.Count < MinEmpiresPerHegemony || sum > limit) continue;

            if (sum < bestWeight
                || (sum == bestWeight && best is not null
                    && (group.Count < best.Count
                        || (group.Count == best.Count && group.Min(e => e.Index) < best.Min(e => e.Index)))))
            {
                best = group;
                bestWeight = sum;
            }
        }

        return best;
    }

    /// <summary>Connected components of the given titles under one adjacency graph.</summary>
    private static List<List<Title>> Components(List<Title> titles,
        IReadOnlyDictionary<Title, HashSet<Title>> adjacency)
    {
        var pool = new HashSet<Title>(titles);
        var seen = new HashSet<Title>();
        var result = new List<List<Title>>();

        foreach (var start in titles)
        {
            if (!seen.Add(start)) continue;

            var component = new List<Title> { start };
            var stack = new Stack<Title>([start]);

            while (stack.Count > 0)
            {
                if (!adjacency.TryGetValue(stack.Pop(), out var next)) continue;
                foreach (var other in next)
                    if (pool.Contains(other) && seen.Add(other)) { component.Add(other); stack.Push(other); }
            }

            result.Add(component);
        }

        return result;
    }

    private static Dictionary<Title, HashSet<Title>> Merge(
        IReadOnlyDictionary<Title, HashSet<Title>> land, IReadOnlyDictionary<Title, HashSet<Title>> sea)
    {
        var merged = new Dictionary<Title, HashSet<Title>>(land.Count);
        foreach (var (key, values) in land) merged[key] = [.. values];

        foreach (var (key, values) in sea)
        {
            if (!merged.TryGetValue(key, out var set)) merged[key] = set = [];
            set.UnionWith(values);
        }

        return merged;
    }

    /// <summary>
    /// Lifts an index-keyed adjacency graph onto the titles those indices belong to — the bridge
    /// between <see cref="LiftAdjacency"/>, which speaks in cluster indices, and
    /// <see cref="Crown"/>, which has only titles to work with.
    /// </summary>
    internal static Dictionary<Title, HashSet<Title>> ByTitle(
        IReadOnlyList<Title> titles, IReadOnlyDictionary<int, HashSet<int>> graph)
    {
        var result = new Dictionary<Title, HashSet<Title>>(titles.Count);
        foreach (var title in titles) result[title] = [];

        foreach (var (index, neighbours) in graph)
        {
            if (index < 0 || index >= titles.Count) continue;
            foreach (int other in neighbours)
                if (other >= 0 && other < titles.Count && other != index)
                    result[titles[index]].Add(titles[other]);
        }

        return result;
    }

    /// <summary>
    /// The hegemony over a set of empires, or null when the world has none.
    ///
    /// Derived from the tree rather than carried alongside it, which keeps the hegemony off every
    /// signature that already takes the empire list and makes it impossible for a caller to hold a
    /// hegemony that is not the one the map was built with. Every empire is asked, not just the
    /// first: since the crown covers a region rather than the map (see <see cref="Crown"/>), the
    /// empires outside it have no parent at all, and one of those is routinely first in the list.
    /// </summary>
    public static Title? HegemonyOf(IEnumerable<Title> empires)
        => empires.Select(e => e.Parent).FirstOrDefault(p => p is { Tier: "h" });

    /// <summary>
    /// The emit roots of a finished hierarchy: the hegemony when there is one, followed by every
    /// empire it does not cover.
    ///
    /// Anything that walks the de jure tree from the top needs this rather than the empire list,
    /// and needed it the moment the hegemony stopped covering every empire — writing the hegemony
    /// alone would have dropped the empires outside it out of the mod entirely.
    /// </summary>
    public static List<Title> Roots(List<Title> empires)
    {
        if (HegemonyOf(empires) is not { } hegemony) return [.. empires];

        var roots = new List<Title> { hegemony };
        roots.AddRange(empires.Where(e => e.Parent != hegemony));
        return roots;
    }

    public static void RecolorChildren(Title parent, Rng rng)
        => DistributeChildren(parent, Hsl.FromRgb(parent.Color), rng);

    /// <summary>
    /// The same hue-to-pixel conversion the title palette is built with, for a caller that needs a
    /// colour of its own rather than a title's. Shared rather than reimplemented so a palette drawn
    /// beside these ones lands in the same saturation and lightness range instead of near it —
    /// <see cref="Hsl"/> clamps both, and a second converter would clamp differently or not at all.
    /// </summary>
    internal static (byte R, byte G, byte B) FromHsl(float hue, float saturation, float lightness)
        => new Hsl(hue, saturation, lightness).ToRgb();

    internal const float GoldenAngle = 137.507764f;

    private static void AssignColors(List<Title> empires, Rng rng, bool deJure = true)
    {
        if (empires.Count == 0) return;

        float baseHue = rng.Float(0f, 360f);

        if (!deJure) { AssignIndependent(empires, baseHue, rng); return; }

        for (int i = 0; i < empires.Count; i++)
        {
            float hue = (baseHue + i * GoldenAngle + rng.Float(-15f, 15f)) % 360f;
            float sat = rng.Float(0.55f, 0.85f);
            float lit = rng.Float(0.42f, 0.58f);

            var empireHsl = new Hsl(hue, sat, lit);
            empires[i].Color = empireHsl.ToRgb();

            DistributeChildren(empires[i], empireHsl, rng);
        }
    }

    /// <summary>
    /// Gives every title in the tree its own place in the golden-angle sequence rather than a shade
    /// of its parent's colour.
    ///
    /// Walking the tree depth-first is what makes this useful: consecutive indices land far apart in
    /// hue, and a title's neighbours are mostly its siblings and its parent's neighbours, so the
    /// titles that share a border are the ones the sequence separates hardest. The cost is that the
    /// colour no longer says anything about who a title's liege is, which is the whole point of the
    /// option.
    /// </summary>
    private static void AssignIndependent(List<Title> roots, float baseHue, Rng rng)
    {
        int n = 0;

        void Paint(Title title)
        {
            float hue = (baseHue + n++ * GoldenAngle + rng.Float(-6f, 6f)) % 360f;
            title.Color = new Hsl(hue, rng.Float(0.50f, 0.85f), rng.Float(0.38f, 0.62f)).ToRgb();
            foreach (var child in title.Children) Paint(child);
        }

        foreach (var root in roots) Paint(root);
    }

    private static void DistributeChildren(Title parent, Hsl parentHsl, Rng rng)
    {
        int count = parent.Children.Count;
        if (count == 0) return;

        var (maxHueShift, maxLitShift, maxSatShift) = parent.Tier switch
        {
            "e" => (28f, 0.14f, 0.12f),
            "k" => (16f, 0.11f, 0.10f),
            "d" => (8f, 0.07f, 0.06f),
            _ => (2f, 0.03f, 0.03f),
        };

        for (int i = 0; i < count; i++)
        {
            var child = parent.Children[i];

            float t = count == 1 ? 0f : (float)i / (count - 1) * 2f - 1f;
            float hueDelta = t * maxHueShift + rng.Float(-3f, 3f);

            float litDirection = (i % 2 == 0) ? 1f : -1f;
            float litDelta = litDirection * rng.Float(0.04f, maxLitShift);
            float satDelta = (i % 3 == 0 ? 1f : -1f) * rng.Float(0.02f, maxSatShift);

            var childHsl = new Hsl(
                parentHsl.H + hueDelta,
                parentHsl.S + satDelta,
                parentHsl.L + litDelta
            );

            child.Color = childHsl.ToRgb();
            DistributeChildren(child, childHsl, rng);
        }
    }

    private readonly struct Hsl
    {
        public readonly float H;
        public readonly float S;
        public readonly float L;

        public Hsl(float h, float s, float l)
        {
            H = ((h % 360f) + 360f) % 360f;
            S = Math.Clamp(s, 0.25f, 0.90f);
            L = Math.Clamp(l, 0.22f, 0.78f);
        }

        public static Hsl FromRgb((byte R, byte G, byte B) rgb)
        {
            float r = rgb.R / 255f, g = rgb.G / 255f, b = rgb.B / 255f;
            float max = Math.Max(r, Math.Max(g, b));
            float min = Math.Min(r, Math.Min(g, b));
            float l = (max + min) / 2f;

            if (Math.Abs(max - min) < 1e-6f) return new Hsl(0f, 0f, l);

            float d = max - min;
            float s = l > 0.5f ? d / (2f - max - min) : d / (max + min);

            float h = max == r ? (g - b) / d + (g < b ? 6f : 0f)
                    : max == g ? (b - r) / d + 2f
                    : (r - g) / d + 4f;

            return new Hsl(h * 60f, s, l);
        }

        public (byte R, byte G, byte B) ToRgb()
        {
            if (S < 1e-4f)
            {
                byte grey = (byte)Math.Round(L * 255f);
                return (grey, grey, grey);
            }

            float q = L < 0.5f ? L * (1f + S) : L + S - L * S;
            float p = 2f * L - q;
            float hk = H / 360f;

            float r = HueToRgb(p, q, hk + 1f / 3f);
            float g = HueToRgb(p, q, hk);
            float b = HueToRgb(p, q, hk - 1f / 3f);

            return (
                (byte)Math.Clamp((int)Math.Round(r * 255f), 15, 240),
                (byte)Math.Clamp((int)Math.Round(g * 255f), 15, 240),
                (byte)Math.Clamp((int)Math.Round(b * 255f), 15, 240)
            );

            static float HueToRgb(float p, float q, float t)
            {
                if (t < 0f) t += 1f;
                if (t > 1f) t -= 1f;
                if (t < 1f / 6f) return p + (q - p) * 6f * t;
                if (t < 1f / 2f) return q;
                if (t < 2f / 3f) return p + (q - p) * (2f / 3f - t) * 6f;
                return p;
            }
        }
    }

    public static string GenerateName(Title title, CultureMap cultures, Rng rng)
    {
        var culture = cultures.For(title);
        var language = culture.Tongue;

        switch (title.Tier)
        {
            // A realm is named after its people where the language can manage it — Francia from
            // the Franks — and a hegemony is named like an empire: one title standing for a whole
            // world, in the one form that reads as a realm rather than as a place.
            case "e" or "h":
                return language.RealmName(rng, culture.Name, 'e');
            case "k":
                return language.RealmName(rng, culture.Name, 'k');

            // The seat usually carries its county's name, as York does. Named after the county
            // rather than before it because parents are named first, and the echo is the point.
            case "b":
                if (title.Parent is { Name.Length: > 0 } county && county.Children.Count > 0
                    && ReferenceEquals(county.Capital, title) && rng.Chance(0.55))
                    return county.Name;
                return language.PlaceName(rng, 'b');

            default:
                return language.PlaceName(rng, title.Tier[0]);
        }
    }

    /// <param name="preferred">
    /// Names borrowed from an import, by title. A title listed here takes its name from the export
    /// instead of the generator; everything absent is named as usual. Null on a generated map.
    /// </param>
    /// <param name="crown">
    /// The hegemony standing above the roots, named after them rather than before. Naming it first
    /// would push every other title's draw one place along the stream and rename the whole world for
    /// the sake of a title that is only being added; taking its name last leaves every existing name
    /// exactly where it was, so a world gains a hegemony and nothing else about it moves.
    /// </param>
    public static void AssignNames(List<Title> roots, CultureMap cultures, Rng rng,
        Dictionary<Title, string>? preferred = null, Title? crown = null)
    {
        var usedKeys = new HashSet<string>(StringComparer.Ordinal);
        var usedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var root in roots) Visit(root);
        if (crown is not null) Name(crown);

        void Visit(Title title)
        {
            Name(title);

            // A county's seat is named first so that its one extra draw — the chance of taking
            // the county's name — comes off the stream at the same point it always did, before
            // any sibling's. Baronies have no children, so the draws a county consumes are the
            // same whichever barony is its seat, and no name outside the county moves. Higher
            // tiers keep list order: their children carry subtrees of unequal size, and naming
            // the capital first would shift every draw after it.
            var children = title.Tier == "c" ? title.SeatFirst() : title.Children;
            foreach (var child in children) Visit(child);
        }

        void Name(Title title)
        {
            string GenerateName() => Titles.GenerateName(title, cultures, rng);

            // A seat may carry its county's name; nothing else on the map shares a name with
            // anything, whatever the tier. A kingdom and an empire called the same thing read as
            // one title listed twice.
            bool Taken(string n) => usedNames.Contains(n)
                && !(title.Tier == "b" && title.Parent is { } county
                     && string.Equals(county.Name, n, StringComparison.OrdinalIgnoreCase));

            bool borrowed = preferred?.GetValueOrDefault(title) is { Length: > 0 };
            string name = borrowed ? preferred![title] : GenerateName();

            string key = $"{title.Tier}_gen_{CleanKey(name)}_{title.Index}";

            for (int attempt = 0; attempt < 24 && (name.Length < 3 || usedKeys.Contains(key) || (!borrowed && Taken(name))); attempt++)
            {
                name = GenerateName();
                key = $"{title.Tier}_gen_{CleanKey(name)}";
            }

            for (int suffix = 2; usedKeys.Contains(key); suffix++)
                key = $"{title.Tier}_gen_{CleanKey(name)}_{suffix}";

            // The hegemony keeps its generated NAME and takes vanilla's KEY. See HegemonyKey.
            if (title.Tier == "h") key = HegemonyKey;

            usedKeys.Add(key);
            usedNames.Add(name);
            title.Name = name;
            title.Key = key;
        }
    }

    private static string CleanKey(string input) => Core.Ascii.Fold(input, keepSeparators: true);

    public static IEnumerable<Title> Flatten(IEnumerable<Title> roots)
    {
        foreach (var root in roots)
        {
            yield return root;
            foreach (var descendant in Flatten(root.Children)) yield return descendant;
        }
    }
}