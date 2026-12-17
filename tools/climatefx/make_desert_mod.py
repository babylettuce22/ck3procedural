"""Desert test: a dev-only experiment in changing the ground's texture while the game runs.

This is the "conditional texture" half of the climate idea. Script puts a province into a situation
phase whose `map_province_effect` is flood. The shaders patched here read that channel as "desert"
instead of drawing vanilla's flood. Vanilla's flood paint is switched off, so the channel carries
only our meaning. The amount is the phase's intensity, faded across borders by the world's soft
province-effects patch.

- **Ground** (pdxterrain.shader, pixel stage): the detail texture blends toward a sand material
  from the terrain's own texture array, sampled with the same tiling as the painted ground. The
  blend is height-aware: sand fills the hollows of the existing texture first, so a half-strength
  phase gives patchy sand rather than a wash. The colour map tints toward sand as well.
- **Trees** (tree.shader, pixel stage): whole trees are dropped by a per-tree hash, a share of
  them equal to the desert amount, shadows included.

This writes a small add-on mod. Load it AFTER a generated world. Nothing in the generator writes or
reads it. It replaces pdxterrain.shader, so it can't be loaded together with tools/heightlift.

In game, with the console open (-debug_mode):

  effect proctool_desert_world_effect = { TYPE = proctool_desert }          the whole world, full
  effect proctool_desert_world_effect = { TYPE = proctool_desert_patchy }   the whole world, half
  effect proctool_desert_county_effect = { TYPE = proctool_desert COUNTY = title:c_xxx }
  effect proctool_desert_clear_effect = yes

A start shows at once; a clear shows on the next day tick.

Usage:
  python make_desert_mod.py OUT_DIR [--game GAME_DIR] [--world WORLD_MOD] [--sand desert_wavy_01]
"""

from __future__ import annotations

import argparse
import re
import sys
from pathlib import Path

DEFAULT_GAME = Path(r"C:\Program Files (x86)\Steam\steamapps\common\Crusader Kings III\game")

# Sand colour for the colour-map tint, linear RGB. Read off vanilla's colormap over the Sahara
# (about sRGB 200, 170, 120).
SAND_TINT = (0.58, 0.40, 0.19)


def material_order(game: Path, world: Path | None) -> list[str]:
    """The terrain texture array in index order: the `name = "..."` lines of materials.settings,
    the world's own copy if it ships one. TerrainMaskWriter reads it the same way."""
    for root in ([world] if world else []) + [game]:
        path = root / "gfx" / "map" / "terrain" / "materials.settings"
        if path.is_file():
            names = []
            for line in path.read_text(encoding="utf-8-sig").splitlines():
                m = re.match(r'\s*name\s*=\s*"([^"]+)"', line)
                if m and m.group(1) not in names:
                    names.append(m.group(1))
            return names
    sys.exit("No materials.settings found.")


def replace_once(text: str, old: str, new: str, what: str) -> str:
    n = text.count(old)
    if n != 1:
        sys.exit(f"{what}: expected one '{old.strip()[:60]}', found {n}; the file has changed shape.")
    return text.replace(old, new)


TERRAIN_FUNCTIONS = """
		// Procedural map desert test: blend the painted ground toward sand. Amount 0..1 comes from
		// the flood channel of the province effects (vanilla's flood is switched off below).
		static const int PROCTOOL_SAND_INDEX = {sand};
		static const float3 PROCTOOL_SAND_TINT = float3( {tint} );

		void ProctoolDesertify( float2 WorldSpacePosXZ, float Amount, inout float4 DetailDiffuse, inout float3 DetailNormal, inout float4 DetailMaterial )
		{{
			float2 BaseUV = CalcDetailUV( WorldSpacePosXZ );
			float2 DDX = ApplyUpscaleLodBiasMultiplier( ddx( BaseUV ) );
			float2 DDY = ApplyUpscaleLodBiasMultiplier( ddy( BaseUV ) );
			float3 ArrayUV = float3( CalcDetailUVForDetailMaterial( WorldSpacePosXZ, PROCTOOL_SAND_INDEX ), PROCTOOL_SAND_INDEX );

			float4 Sand = PdxTex2DGrad( DetailTextures, ArrayUV, DDX, DDY );
			float3 SandNormal = UnpackRRxGNormal( PdxTex2DGrad( NormalTextures, ArrayUV, DDX, DDY ) ).xyz;
			float4 SandMaterial = PdxTex2DGrad( MaterialTextures, ArrayUV, DDX, DDY );

			// Height-aware: sand fills the hollows of the existing ground first (alpha is height).
			float Blend = saturate( Amount * 1.4f - 0.2f + ( Sand.a - DetailDiffuse.a ) * 0.6f );
			DetailDiffuse = lerp( DetailDiffuse, Sand, Blend );
			DetailNormal = normalize( lerp( DetailNormal, SandNormal, Blend ) );
			DetailMaterial = lerp( DetailMaterial, SandMaterial, Blend );
		}}
"""


def patch_terrain(src: str, sand: int) -> str:
    what = "pdxterrain.shader"
    # Only the main pixel shader: the low-spec and flat-map ones are left as vanilla draws them.
    start = src.index("\tMainCode PixelShader\n")
    end = src.index("\tMainCode PixelShaderLowSpec")
    head, main, tail = src[:start], src[start:end], src[end:]

    tint = ", ".join(f"{v:.3f}f" for v in SAND_TINT)
    head = replace_once(head, "\t\tstatic const float TERRAIN_SKIRT_CLIP_OFFSET = 0.01f;\n",
                        "\t\tstatic const float TERRAIN_SKIRT_CLIP_OFFSET = 0.01f;\n"
                        + TERRAIN_FUNCTIONS.format(sand=sand, tint=tint), what)

    main = replace_once(main, "\t\t\t#ifndef UNDERWATER\n\t\t\t\t// Skip terrain",
                        "\t\t\t\tfloat ProctoolDesert = 0.0f;\n\t\t\t#ifndef UNDERWATER\n\t\t\t\t// Skip terrain", what)
    main = replace_once(main, "BilinearSampleProvinceEffectsMask( ColorMapCoords, ConditionData );",
                        "BilinearSampleProvinceEffectsMask( ColorMapCoords, ConditionData );\n"
                        "\t\t\t\tProctoolDesert = ConditionData._Flood;\n"
                        "\t\t\t\tConditionData._Flood = 0.0f;", what)
    main = replace_once(main, "CalculateDetails( Input.WorldSpacePos.xz, DetailDiffuse, DetailNormal, DetailMaterial );",
                        "CalculateDetails( Input.WorldSpacePos.xz, DetailDiffuse, DetailNormal, DetailMaterial );\n"
                        "\t\t\t\t\tif ( ProctoolDesert > 0.001f )\n"
                        "\t\t\t\t\t\tProctoolDesertify( Input.WorldSpacePos.xz, ProctoolDesert, DetailDiffuse, DetailNormal, DetailMaterial );", what)
    main = replace_once(main, "\t\t\t\tfloat SnowHighlight = 0.0f;\n",
                        "\t\t\t\tColorMap = lerp( ColorMap, PROCTOOL_SAND_TINT, ProctoolDesert * 0.8f );\n"
                        "\t\t\t\tfloat SnowHighlight = 0.0f;\n", what)
    return head + main + tail


# A per-tree number in 0..1 from the instance index, so whole trees drop out, not pixels.
TREE_HASH = "frac( sin( (float)Input.InstanceIndex * 12.9898f ) * 43758.5453f )"


def patch_trees(src: str) -> str:
    what = "tree.shader"
    src = replace_once(src, "SampleProvinceEffectsMask( ColorMapCoords, ConditionData );\n",
                       "SampleProvinceEffectsMask( ColorMapCoords, ConditionData );\n"
                       "\t\t\t\t// Procedural map desert test: the flood channel means desert; drop that share of trees.\n"
                       f"\t\t\t\tclip( {TREE_HASH} - ConditionData._Flood * 1.05f );\n"
                       "\t\t\t\tConditionData._Flood = 0.0f;\n", what)
    # The shadow pass draws the same trees; without this the vanished trees still cast shadows.
    src = replace_once(src, "\t\t\t\tclip( Color.a - 0.5f );\n\n\t\t\t\treturn vec4(1);",
                       "\t\t\t\tclip( Color.a - 0.5f );\n"
                       "\t\t\t\tEffectIntensities ConditionData;\n"
                       "\t\t\t\tSampleProvinceEffectsMask( Input.WorldSpacePos.xz * WorldSpaceToTerrain0To1, ConditionData );\n"
                       f"\t\t\t\tclip( {TREE_HASH} - ConditionData._Flood * 1.05f );\n\n"
                       "\t\t\t\treturn vec4(1);", what)
    return src


def situation(key: str, intensity: float) -> str:
    return f"""{key} = {{
	is_unique = no

	sub_regions = {{
		desert_area = {{
			icon = "gfx/interface/icons/situation_types/natural_disaster_earthquake.dds"
			map_color = {{ 0.85 0.7 0.4 }}
		}}
	}}

	participant_groups = {{
		desert_ruler = {{
			icon = "gfx/interface/icons/flat_icons/prestige.dds"
			require_realm_in_sub_region = yes
			auto_add_rulers = no
			map_color = rgb{{ 220 180 100 }}
		}}
	}}

	start_phase = desert

	phases = {{
		desert = {{
			icon = "gfx/interface/icons/icon_event_effect.dds"
			illustration = "gfx/interface/illustrations/event_scenes/mountains.dds"
			map_province_effect = flood
			map_province_effect_intensity = {intensity:.2f}
		}}
	}}
}}
"""


EFFECTS = """\ufeff# Procedural map desert test (tools/climatefx).
proctool_desert_start_effect = {
	start_situation = {
		type = $TYPE$
		save_scope_as = proctool_desert_situation
	}
	scope:proctool_desert_situation ?= {
		add_to_global_variable_list = { name = proctool_deserts target = this }
	}
}

# effect proctool_desert_county_effect = { TYPE = proctool_desert COUNTY = title:c_xxx }
proctool_desert_county_effect = {
	proctool_desert_start_effect = { TYPE = $TYPE$ }
	scope:proctool_desert_situation ?= {
		set_situation_center_province = $COUNTY$.title_province
		situation_sub_region:desert_area = { add_dejure_title_to_sub_region = $COUNTY$ }
	}
}

# effect proctool_desert_world_effect = { TYPE = proctool_desert }
proctool_desert_world_effect = {
	proctool_desert_start_effect = { TYPE = $TYPE$ }
	every_county = {
		save_temporary_scope_as = proctool_desert_county
		scope:proctool_desert_situation ?= {
			situation_sub_region:desert_area = { add_dejure_title_to_sub_region = scope:proctool_desert_county }
		}
	}
}

# effect proctool_desert_clear_effect = yes
proctool_desert_clear_effect = {
	every_in_global_list = {
		variable = proctool_deserts
		end_situation = yes
	}
	clear_global_variable_list = proctool_deserts
}
"""

LOC = """\ufeffl_english:
 proctool_desert: "Desert Test"
 proctool_desert_desc: "A developer test of ground turned to desert from script."
 proctool_desert_patchy: "Desert Test (Patchy)"
 proctool_desert_patchy_desc: "A developer test of ground turned half to desert from script."
 proctool_desert_sub_region_desert_area: "Desert"
 proctool_desert_patchy_sub_region_desert_area: "Desert"
"""


def write(path: Path, text: str):
    path.parent.mkdir(parents=True, exist_ok=True)
    path.write_text(text, encoding="utf-8")


def main() -> int:
    ap = argparse.ArgumentParser(description=__doc__.split("\n\n")[0])
    ap.add_argument("out", type=Path, help="folder to write the mod into (its .mod file goes beside it)")
    ap.add_argument("--game", type=Path, default=DEFAULT_GAME)
    ap.add_argument("--world", type=Path, help="the world mod it will sit on, if it ships its own materials.settings")
    ap.add_argument("--sand", default="desert_wavy_01", help="terrain material the ground turns into")
    a = ap.parse_args()

    names = material_order(a.game, a.world)
    if a.sand not in names:
        sys.exit(f"No material '{a.sand}'. Have: {', '.join(names)}")
    sand = names.index(a.sand)

    fx = a.game / "gfx" / "FX"
    mod = a.out.resolve()
    write(mod / "gfx" / "FX" / "pdxterrain.shader", patch_terrain((fx / "pdxterrain.shader").read_text(encoding="utf-8-sig"), sand))
    write(mod / "gfx" / "FX" / "tree.shader", patch_trees((fx / "tree.shader").read_text(encoding="utf-8-sig")))
    write(mod / "common" / "situation" / "situations" / "zz_proctool_desert.txt",
          "\ufeff# Procedural map desert test (tools/climatefx).\n"
          + situation("proctool_desert", 1.0) + "\n" + situation("proctool_desert_patchy", 0.5))
    write(mod / "common" / "scripted_effects" / "zz_proctool_desert_effects.txt", EFFECTS)
    write(mod / "localization" / "english" / "zz_proctool_desert_l_english.yml", LOC)

    descriptor = 'version="1.0"\nname="Desert test"\nsupported_version="1.21.*"\n'
    write(mod / "descriptor.mod", descriptor)
    write(mod.parent / f"{mod.name}.mod", descriptor + f'path="{mod.as_posix()}"\n')
    print(f"desert test mod: {mod} (sand = {a.sand}, texture index {sand})")
    return 0


if __name__ == "__main__":
    sys.exit(main())
