"""
convert.py - Main entry point for .blend to FBX conversion.

Orchestrates the full conversion pipeline:
1. Parse command-line arguments
2. Extract material data from all Principled BSDF materials
3. Bake procedural textures to images (if needed)
4. Export the scene as a Unity-compatible FBX
5. Write a .matdata.json sidecar with material metadata

Run via Blender's headless mode:
    blender --background file.blend --python convert.py -- output.fbx [--resolution 2048]

Progress output to stdout:
    PROGRESS:percentage:message
    ERROR:message
    DONE:output_path

Usage:
    blender --background scene.blend --python /path/to/blender_scripts/convert.py -- output.fbx
    blender --background scene.blend --python /path/to/blender_scripts/convert.py -- output.fbx --resolution 1024
    blender --background scene.blend --python /path/to/blender_scripts/convert.py -- output.fbx --no-embed
"""

import sys
import os
import traceback
import argparse
import time

# ---------------------------------------------------------------------------
# Setup import path so sibling modules can be imported.
# When Blender runs this via --python, __file__ is an absolute path to this
# script, but the package directory isn't on sys.path.
# ---------------------------------------------------------------------------
SCRIPT_DIR = os.path.dirname(os.path.abspath(__file__))
PACKAGE_DIR = os.path.dirname(SCRIPT_DIR)  # Parent of blender_scripts/

# Add both the script directory and its parent so we can import as a package
if SCRIPT_DIR not in sys.path:
    sys.path.insert(0, SCRIPT_DIR)
if PACKAGE_DIR not in sys.path:
    sys.path.insert(0, PACKAGE_DIR)

# Now import sibling modules directly (not as package - Blender runs this
# script standalone, not as part of a package)
import material_extractor
import texture_baker
import fbx_exporter
import gltf_exporter
import json_writer

import bpy


# ---------------------------------------------------------------------------
# Progress reporting
# ---------------------------------------------------------------------------
def progress(percentage, message):
    """Print a progress message in the expected format."""
    print(f"PROGRESS:{percentage}:{message}", flush=True)


def error(message):
    """Print an error message in the expected format."""
    print(f"ERROR:{message}", flush=True)


def done(output_path):
    """Print the done message with the output path."""
    print(f"DONE:{output_path}", flush=True)


# ---------------------------------------------------------------------------
# Argument parsing
# ---------------------------------------------------------------------------
def parse_args():
    """
    Parse command-line arguments passed after '--' in the Blender command line.

    Expected usage:
        blender --background file.blend --python convert.py -- output.fbx [options]

    Returns:
        argparse.Namespace with:
            - output: Output FBX file path
            - resolution: Texture bake resolution (default 2048)
            - embed: Whether to embed textures (default True)
            - bake: Whether to bake procedural textures (default True)
    """
    # Find arguments after '--'
    argv = sys.argv
    if "--" in argv:
        script_args = argv[argv.index("--") + 1:]
    else:
        script_args = []

    parser = argparse.ArgumentParser(
        description="Convert .blend to Unity-compatible FBX",
        prog="convert.py",
    )
    parser.add_argument(
        "output",
        help="Output FBX file path",
    )
    parser.add_argument(
        "--resolution", "-r",
        type=int,
        default=2048,
        help="Texture bake resolution (default: 2048)",
    )
    parser.add_argument(
        "--no-embed",
        action="store_true",
        default=False,
        help="Don't embed textures in the FBX",
    )
    parser.add_argument(
        "--no-bake",
        action="store_true",
        default=False,
        help="Skip procedural texture baking",
    )
    parser.add_argument(
        "--format", "-f",
        choices=["fbx", "glb"],
        default="glb",
        help="Output format: 'fbx' or 'glb' (default: glb)",
    )

    if not script_args:
        parser.print_help()
        print("\nERROR:No output file specified. "
              "Usage: blender --background file.blend --python convert.py -- output.fbx")
        sys.exit(1)

    args = parser.parse_args(script_args)
    return args


# ---------------------------------------------------------------------------
# Main conversion pipeline
# ---------------------------------------------------------------------------
def main():
    """
    Main conversion pipeline.

    Steps:
        1. Parse arguments
        2. Validate the scene
        3. Extract materials
        4. Bake procedural textures (optional)
        5. Export FBX
        6. Write JSON sidecar
    """
    start_time = time.time()

    # ---- Step 0: Parse arguments ----
    try:
        args = parse_args()
    except SystemExit:
        error("Failed to parse command-line arguments")
        sys.exit(1)

    output_path = os.path.abspath(args.output)
    resolution = args.resolution
    embed_textures = not args.no_embed
    do_bake = not args.no_bake
    export_format = args.format.lower()

    # Fix extension based on format
    base_path = os.path.splitext(output_path)[0]
    if export_format == 'glb':
        output_path = base_path + '.glb'
    else:
        output_path = base_path + '.fbx'

    # Determine source file from the currently loaded blend
    source_file = bpy.data.filepath or "untitled.blend"

    progress(0, "Starting conversion...")
    print(f"  Source: {source_file}")
    print(f"  Output: {output_path}")
    print(f"  Format: {export_format.upper()}")
    print(f"  Resolution: {resolution}")
    print(f"  Embed textures: {embed_textures}")
    print(f"  Bake procedurals: {do_bake}")

    # ---- Step 1: Validate scene ----
    progress(5, "Validating scene...")

    mesh_count = sum(1 for obj in bpy.data.objects if obj.type == 'MESH')
    mat_count = len(bpy.data.materials)
    print(f"  Scene: {mesh_count} mesh(es), {mat_count} material(s), "
          f"{len(bpy.data.objects)} total object(s)")

    if mesh_count == 0:
        print("  WARNING: No mesh objects found in scene. "
              "The FBX may be empty or contain only armatures/empties.")

    # ---- Step 2: Extract materials ----
    progress(15, "Extracting materials...")

    try:
        materials_data = material_extractor.extract_materials()
        print(f"  Extracted {len(materials_data)} material(s)")

        # Log a summary of each material
        for mat_name, mat_info in materials_data.items():
            shader = mat_info.get("shader", "Unknown")
            tex_count = sum(
                1 for v in mat_info.get("textures", {}).values()
                if v is not None
            )
            blend_mode = mat_info.get("blend_mode", "OPAQUE")
            print(f"    {mat_name}: shader={shader}, textures={tex_count}, "
                  f"blend={blend_mode}")

    except Exception as e:
        error(f"Material extraction failed: {e}")
        traceback.print_exc()
        sys.exit(1)

    # ---- Step 3: Bake procedural textures (optional) ----
    baked_dir = None

    if do_bake and materials_data:
        progress(30, "Checking for procedural textures...")

        # Check if any materials need baking
        needs_baking = False
        for mat in bpy.data.materials:
            if mat.name in materials_data:
                procedurals = material_extractor.check_has_procedural_textures(mat)
                if procedurals:
                    needs_baking = True
                    break

        if needs_baking:
            progress(35, "Baking procedural textures...")
            try:
                # Create bake output directory alongside the FBX
                baked_dir = os.path.join(
                    os.path.dirname(output_path),
                    "_baked_textures"
                )
                os.makedirs(baked_dir, exist_ok=True)

                materials_data, baked_dir, baked_files = texture_baker.bake_procedural_textures(
                    materials_data,
                    resolution=resolution,
                    output_dir=baked_dir,
                )
                print(f"  Baked {len(baked_files)} procedural texture(s)")

            except Exception as e:
                # Baking failure is non-fatal - continue with what we have
                print(f"  WARNING: Texture baking failed: {e}")
                traceback.print_exc()
                print("  Continuing without baked textures...")
        else:
            print("  No procedural textures detected - skipping baking.")
    else:
        print("  Baking disabled or no materials found.")

    # ---- Step 4: Export ----
    progress(60, f"Exporting {export_format.upper()}...")

    try:
        if export_format == 'glb':
            result_path = gltf_exporter.export_gltf(
                output_path,
                embed_textures=True,  # GLB always embeds
            )
        else:
            result_path = fbx_exporter.export_fbx(
                output_path,
                embed_textures=embed_textures,
            )
    except Exception as e:
        error(f"{export_format.upper()} export failed: {e}")
        traceback.print_exc()
        sys.exit(1)

    # ---- Step 5: Write JSON sidecar (FBX only) ----
    # GLB doesn't need a sidecar — glTF natively stores PBR material data
    if export_format == 'fbx':
        progress(85, "Writing material data JSON...")
        try:
            json_path = json_writer.write_json(
                materials_data,
                output_path,
                source_file=source_file,
            )
            print(f"  JSON sidecar: {json_path}")
        except Exception as e:
            print(f"  WARNING: Failed to write JSON sidecar: {e}")
            traceback.print_exc()
    else:
        progress(85, "GLB format — no sidecar needed")
        print("  GLB natively stores PBR materials — no JSON sidecar needed.")

    # ---- Done ----
    elapsed = time.time() - start_time
    progress(100, f"Conversion complete in {elapsed:.1f}s")
    done(result_path)


# ---------------------------------------------------------------------------
# Entry point
# ---------------------------------------------------------------------------
if __name__ == "__main__":
    try:
        main()
    except SystemExit:
        raise
    except Exception as e:
        error(f"Unexpected error: {e}")
        traceback.print_exc()
        sys.exit(1)
