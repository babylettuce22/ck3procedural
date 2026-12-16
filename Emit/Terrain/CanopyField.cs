using Ck3MapGen.Config;
using Ck3MapGen.Core;
using Ck3MapGen.MapGen;

namespace Ck3MapGen.Emit;

/// <summary>
/// The one field that decides where woodland is thick, read by both the ground texture and
/// <see cref="TreeStands"/> so that the two agree about where the trees are.
///
/// They did not used to. <see cref="TreeWriter"/> placed every instance on a bare per-pixel
/// Bernoulli draw with no spatial structure at all, while the <c>forest_*</c> materials that
/// represent that same canopy were weighted off the texture writer's own <c>nA</c> selector. Both
/// were calibrated to roughly the right totals — taiga runs about 62 tree instances per thousand
/// province pixels either way — but they were statistically independent, so the agreement was only
/// ever an average. On the ground it produced patches of tree-spot texture with no trees standing
/// on them and trees standing on bare ground, which reads as far too much forest texture even when
/// the totals are right. Raising or lowering the texture share cannot fix that; only correlating
/// the two can.
///
/// The <c>forest_*</c> materials are not ordinary ground. Each is authored as the litter and shade
/// under a stand of trees — vanilla's texture is a picture of tree-spots — so painting one is a
/// claim that trees are there, and the claim has to be true.
///
/// Sampled in <b>province space, top-down image order</b>, which is the one coordinate system both
/// writers can name the same pixel in: the texture writer works in heightmap space off a
/// bottom-up row index, and the tree writer in province space off a top-down one.
/// </summary>
public static class CanopyField
{
    /// <summary>
    /// Cycles across a reference-width map. 72 puts a woodland patch at about 128 province pixels
    /// across, a little coarser than the 102 of the texture writer's own <c>nA</c>, so a stand of
    /// trees is comfortably larger than the material rotation happening inside it.
    /// </summary>
    private const double Cycles = 72.0;

    /// <summary>
    /// Derived from the map seed rather than from a live <see cref="Rng"/>, because the two callers
    /// draw different amounts from theirs before reaching this point and would otherwise get two
    /// different fields. The constant is arbitrary and only serves to decorrelate this field from
    /// anything else seeded from the same number.
    /// </summary>
    public static SimplexNoise Create(MapConfig cfg)
        => new(new Rng((ulong)(uint)cfg.Seed * 0x9E3779B97F4A7C15UL + 0x632BE59BD9B4E019UL));

    /// <summary>How much canopy stands at a province pixel, 0 (clearing) to 1 (thick).</summary>
    public static double At(SimplexNoise field, double x, double y)
    {
        const double f = Cycles / MapConfig.ReferenceProvinceWidth;
        return Math.Clamp(Field.Fbm(field, x * f, y * f, 3) * 0.5 + 0.5, 0, 1);
    }
}
