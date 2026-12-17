"""Heightlift: a dev-only experiment in changing the terrain's height while the game runs.

CK3 loads the heightmap once and has no script effect that changes it. Height is only drawn,
though: gameplay reads terrain types, never height. So this bends the surface in the terrain's
vertex shader instead of in the file. The input is the per-province effect data that situation
phases set from script (`map_province_effect`), the same buffer the pixel shader reads to paint
drought, flood and so on. A province with the flood effect at intensity I is raised by
LIFT_HEIGHT * I world units, faded across its border over a disc of LIFT_RADIUS.

This writes a small add-on mod. Load it AFTER a generated world (or vanilla). Nothing in the
generator writes or reads it. It holds:

  gfx/FX/pdxterrain.shader      vanilla's, patched from the installed game (vertex stage only)
  common/situation/situations   `proctool_heightlift`: one sub-region, one phase, flood at 1.0
  common/scripted_effects       start/clear effects for the console
  localization                  names, so the situation list doesn't show raw keys

In game, with the console open (-debug_mode):

  effect proctool_heightlift_county_effect = { COUNTY = title:c_xxx }
  effect proctool_heightlift_clear_effect = yes

The county also gets vanilla's flood paint, which marks where the lift should be.

What it does not do: trees, holdings, units, borders, rivers and map names are placed by the CPU
on the original surface and will sit under or float over the lifted ground. The lighting normal
also comes from the heightmap texture, so the lifted slopes are lit as flat. This is a test of
whether the vertex stage can see the province effect data at all.

Usage:
  python make_heightlift_mod.py OUT_DIR [--game GAME_DIR] [--height 10] [--radius 24]
"""

from __future__ import annotations

import argparse
import re
import sys
from pathlib import Path

DEFAULT_GAME = Path(r"C:\Program Files (x86)\Steam\steamapps\common\Crusader Kings III\game")
MOD_NAME = "proctool_heightlift"

# Same index the pixel shader compares against (FLOOD_INDEX in province_effects_variables.fxh);
# that constant lives in a pixel-stage file, so the vertex stage spells it out.
FLOOD_INDEX = 2

VS_DECLARATIONS = """
	TextureSampler ProctoolLiftIndirection
	{
		Ref = JominiProvinceColorIndirection
		MagFilter = "Point"
		MinFilter = "Point"
		MipFilter = "Point"
		SampleModeU = "Wrap"
		SampleModeV = "Border"
		Border_Color = { 0 0 0 0 }
	}
	BufferTexture ProctoolLiftEffectData
	{
		Ref = ProvinceEffectData
		type = float4
	}
"""

VS_CODE = """
		// Procedural map heightlift test. The share of a disc around this vertex whose province
		// carries the flood effect, weighted by its intensity: 1 deep inside, 0.5 on the border.
		static const float PROCTOOL_LIFT_HEIGHT = {height}f;
		static const float PROCTOOL_LIFT_RADIUS = {radius}f;
		static const int PROCTOOL_LIFT_TAPS = 12;

		float ProctoolLiftShare( float2 WorldXZ )
		{{
			float Share = 0.0f;
			for ( int i = 0; i < PROCTOOL_LIFT_TAPS; ++i )
			{{
				// Golden-angle spiral: even cover of the disc at any tap count.
				float Angle = i * 2.3999632f;
				float Distance = sqrt( ( i + 0.5f ) / PROCTOOL_LIFT_TAPS ) * PROCTOOL_LIFT_RADIUS;
				float2 MapCoords = ( WorldXZ + float2( cos( Angle ), sin( Angle ) ) * Distance ) * WorldSpaceToTerrain0To1;
				float2 ColorIndex = PdxTex2DLod0( ProctoolLiftIndirection, MapCoords ).rg;
				int Index = ColorIndex.x * 255.0f + ColorIndex.y * 255.0f * 256.0f;
				float4 Effect = PdxReadBuffer4( ProctoolLiftEffectData, Index );
				Share += ( Effect.r == {flood}.0f ) * Effect.g;
			}}
			return Share / PROCTOOL_LIFT_TAPS;
		}}

"""

CALC_VERTEX = "STerrainVertex Vertex = CalcTerrainVertex( WithinNodePos, NodeOffset, NodeScale, LodDirection, LodLerpFactor );"
LIFT_LINE = "\n\t\t\tVertex.WorldSpacePos.y += PROCTOOL_LIFT_HEIGHT * ProctoolLiftShare( Vertex.WorldSpacePos.xz );"

SITUATION = """\ufeff# Procedural map heightlift test (tools/heightlift). One county, one phase, flood at full.
proctool_heightlift = {
	is_unique = no

	sub_regions = {
		lift_area = {
			icon = "gfx/interface/icons/situation_types/natural_disaster_earthquake.dds"
			map_color = { 0.4 0.8 0.4 }
		}
	}

	participant_groups = {
		lifted_ruler = {
			icon = "gfx/interface/icons/flat_icons/prestige.dds"
			require_realm_in_sub_region = yes
			auto_add_rulers = no
			map_color = rgb{ 100 200 100 }
		}
	}

	start_phase = lifted

	phases = {
		lifted = {
			icon = "gfx/interface/icons/icon_event_effect.dds"
			illustration = "gfx/interface/illustrations/event_scenes/mountains.dds"
			map_province_effect = flood
			map_province_effect_intensity = 1.0
		}
	}
}
"""

EFFECTS = """\ufeff# Procedural map heightlift test (tools/heightlift).
# effect proctool_heightlift_county_effect = { COUNTY = title:c_xxx }
proctool_heightlift_county_effect = {
	start_situation = {
		type = proctool_heightlift
		save_scope_as = proctool_lift_situation
	}
	scope:proctool_lift_situation ?= {
		set_situation_center_province = $COUNTY$.title_province
		situation_sub_region:lift_area = { add_dejure_title_to_sub_region = $COUNTY$ }
		add_to_global_variable_list = { name = proctool_heightlifts target = this }
	}
}

# effect proctool_heightlift_clear_effect = yes
proctool_heightlift_clear_effect = {
	every_in_global_list = {
		variable = proctool_heightlifts
		end_situation = yes
	}
	clear_global_variable_list = proctool_heightlifts
}
"""

LOC = """\ufeffl_english:
 proctool_heightlift: "Heightlift Test"
 proctool_heightlift_desc: "A developer test of terrain raised from script."
 proctool_heightlift_sub_region_lift_area: "Lifted Land"
 proctool_heightlift_phase_lifted: "Lifted"
 proctool_heightlift_lifted_ruler: "Lifted Ruler"
"""


def patch_shader(src: str, height: float, radius: float) -> str:
    out, n = re.subn(r"^VertexShader =\s*\n\{\n", lambda m: m.group(0) + VS_DECLARATIONS, src, count=1, flags=re.M)
    if n != 1:
        sys.exit("pdxterrain.shader: no top-level 'VertexShader =' block; the file has changed shape.")

    anchor = "VS_OUTPUT_PDX_TERRAIN TerrainVertex("
    if out.count(anchor) != 1:
        sys.exit(f"pdxterrain.shader: expected one '{anchor}', found {out.count(anchor)}.")
    code = VS_CODE.format(height=f"{height:.2f}", radius=f"{radius:.2f}", flood=FLOOD_INDEX)
    out = out.replace("\t\t" + anchor, code.lstrip("\n") + "\t\t" + anchor, 1)

    # Both vertex paths (high and low spec) build the vertex the same way.
    if out.count(CALC_VERTEX) != 2:
        sys.exit(f"pdxterrain.shader: expected CalcTerrainVertex twice, found {out.count(CALC_VERTEX)}.")
    return out.replace(CALC_VERTEX, CALC_VERTEX + LIFT_LINE)


def write(path: Path, text: str, bom_ok: bool = True):
    path.parent.mkdir(parents=True, exist_ok=True)
    path.write_text(text if bom_ok else text.lstrip("\ufeff"), encoding="utf-8")


def main() -> int:
    ap = argparse.ArgumentParser(description=__doc__.split("\n\n")[0])
    ap.add_argument("out", type=Path, help="folder to write the mod into (its .mod file goes beside it)")
    ap.add_argument("--game", type=Path, default=DEFAULT_GAME)
    ap.add_argument("--height", type=float, default=10.0, help="lift at full intensity, world units (map relief is 0-50)")
    ap.add_argument("--radius", type=float, default=24.0, help="fade disc radius, world units")
    a = ap.parse_args()

    src = (a.game / "gfx" / "FX" / "pdxterrain.shader").read_text(encoding="utf-8-sig")
    mod = a.out.resolve()
    write(mod / "gfx" / "FX" / "pdxterrain.shader", patch_shader(src, a.height, a.radius), bom_ok=False)
    write(mod / "common" / "situation" / "situations" / "zz_proctool_heightlift.txt", SITUATION)
    write(mod / "common" / "scripted_effects" / "zz_proctool_heightlift_effects.txt", EFFECTS)
    write(mod / "localization" / "english" / "zz_proctool_heightlift_l_english.yml", LOC)

    descriptor = f'version="1.0"\nname="Heightlift test"\nsupported_version="1.21.*"\n'
    write(mod / "descriptor.mod", descriptor, bom_ok=False)
    write(mod.parent / f"{mod.name}.mod", descriptor + f'path="{mod.as_posix()}"\n', bom_ok=False)
    print(f"heightlift test mod: {mod} (lift {a.height:g} u, fade radius {a.radius:g} u)")
    return 0


if __name__ == "__main__":
    sys.exit(main())
