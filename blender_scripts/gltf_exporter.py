"""
gltf_exporter.py - Exports the scene as a GLB (binary glTF 2.0) file.

GLB is the ideal format for Blender → Unity because:
- Native PBR metallic-roughness material model (same as Blender's Principled BSDF)
- All textures embedded in a single binary file
- No material data loss — no conversion through legacy Phong/Lambert
- Animations, morph targets, and skinning supported
- Unity imports via glTFast package with correct material mapping

Usage:
    Called from convert.py; not run standalone.
"""

import bpy
import os


def export_gltf(output_path, embed_textures=True):
    """
    Export the current scene as a GLB file optimized for Unity.

    Args:
        output_path: Full path for the output .glb file.
        embed_textures: If True, embed all textures (always True for GLB).

    Returns:
        str: The output file path.
    """
    # Ensure output directory exists
    out_dir = os.path.dirname(output_path)
    if out_dir:
        os.makedirs(out_dir, exist_ok=True)

    # Ensure .glb extension
    if not output_path.lower().endswith('.glb'):
        output_path = os.path.splitext(output_path)[0] + '.glb'

    print(f"  Exporting GLB to: {output_path}")

    try:
        # Primary export with full parameters
        bpy.ops.export_scene.gltf(
            filepath=output_path,

            # Format: GLB = single binary file with embedded textures
            export_format='GLB',

            # Textures & Materials
            export_image_format='AUTO',         # Keep original format when possible
            export_materials='EXPORT',          # Export full PBR materials
            export_original_specular=False,     # Use metallic-roughness (Unity standard)

            # Geometry
            export_texcoords=True,              # UV coordinates
            export_normals=True,                # Normals
            export_tangents=True,               # Tangents (needed for normal maps in Unity)
            export_colors=True,                 # Vertex colors
            export_attributes=False,            # Custom attributes
            use_mesh_edges=False,
            use_mesh_vertices=False,

            # Modifiers
            export_apply=True,                  # Apply modifiers

            # Transform
            export_yup=True,                    # Y-up for Unity (Blender is Z-up)

            # Animation
            export_animations=True,
            export_frame_range=True,
            export_frame_step=1,
            export_force_sampling=True,
            export_nla_strips=True,
            export_current_frame=False,
            export_anim_single_armature=False,

            # Skinning
            export_skins=True,
            export_all_influences=False,        # Limit to 4 bone influences (Unity standard)

            # Shape Keys / Morph Targets
            export_morph=True,
            export_morph_normal=True,
            export_morph_tangent=False,

            # Scene
            export_cameras=False,               # Unity has its own cameras
            export_lights=False,                # Unity has its own lights
            use_selection=False,                 # Export all objects
            use_visible=True,                   # Only visible objects
            use_active_collection=False,
            use_active_scene=True,

            # Compression (Draco)
            export_draco_mesh_compression_enable=False,  # Disable for max compatibility

            # Extra
            will_save_settings=False,
        )

    except TypeError as e:
        # Some parameters may not exist in older Blender versions
        # Fall back to a minimal parameter set
        print(f"  WARNING: Full export failed ({e}), trying minimal parameters...")

        bpy.ops.export_scene.gltf(
            filepath=output_path,
            export_format='GLB',
            export_materials='EXPORT',
            export_texcoords=True,
            export_normals=True,
            export_animations=True,
            export_apply=True,
            export_yup=True,
            export_cameras=False,
            export_lights=False,
            use_selection=False,
        )

    # Verify output
    if os.path.exists(output_path):
        size_mb = os.path.getsize(output_path) / (1024 * 1024)
        print(f"  GLB exported successfully: {size_mb:.2f} MB")
    else:
        raise RuntimeError(f"GLB file was not created at {output_path}")

    return output_path
