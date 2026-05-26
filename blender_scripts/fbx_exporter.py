"""
fbx_exporter.py - Exports the Blender scene as a Unity-compatible FBX file.

Configuration:
- Embeds textures into the FBX (path_mode='COPY', embed_textures=True)
- Unity coordinate system (axis_forward='-Z', axis_up='Y')
- FBX_SCALE_ALL for proper Unity scale handling
- Full animation export with NLA strips and all actions
- Mesh modifiers applied, no leaf bones

Usage:
    Called from convert.py; not run standalone.
"""

import bpy
import os


def _has_animations():
    """
    Check if the scene contains any animations.

    Returns:
        bool: True if animations are present.
    """
    # Check for actions
    if bpy.data.actions:
        return True

    # Check for NLA tracks on any object
    for obj in bpy.data.objects:
        if obj.animation_data:
            if obj.animation_data.action:
                return True
            if obj.animation_data.nla_tracks:
                for track in obj.animation_data.nla_tracks:
                    if track.strips:
                        return True

    return False


def _prepare_scene_for_export():
    """
    Prepare the scene for FBX export.

    - Ensures all objects are visible
    - Selects all relevant objects
    - Applies any pending transforms if needed
    """
    # Make sure we're in object mode
    if bpy.context.active_object and bpy.context.active_object.mode != 'OBJECT':
        try:
            bpy.ops.object.mode_set(mode='OBJECT')
        except Exception:
            pass

    # Ensure all objects in the view layer are visible and selectable
    for obj in bpy.data.objects:
        try:
            obj.hide_set(False)
            obj.hide_viewport = False
        except Exception:
            pass


def export_fbx(output_path, embed_textures=True):
    """
    Export the current Blender scene as an FBX file with Unity-compatible settings.

    Args:
        output_path: Full path for the output .fbx file.
        embed_textures: If True, embed textures into the FBX (default True).

    Returns:
        str: The output file path on success.

    Raises:
        RuntimeError: If the export fails.
    """
    # Ensure output directory exists
    output_dir = os.path.dirname(output_path)
    if output_dir and not os.path.exists(output_dir):
        os.makedirs(output_dir, exist_ok=True)

    # Prepare scene
    _prepare_scene_for_export()

    # Determine if we should bake animations
    has_anim = _has_animations()

    print(f"  Exporting FBX to: {output_path}")
    print(f"  Embed textures: {embed_textures}")
    print(f"  Animations found: {has_anim}")

    try:
        export_kwargs = {
            # File settings
            "filepath": output_path,
            "check_existing": False,

            # Include settings
            "use_selection": False,       # Export all objects
            "use_visible": False,         # Include hidden objects too
            "use_active_collection": False,
            "object_types": {'ARMATURE', 'CAMERA', 'EMPTY', 'LIGHT', 'MESH', 'OTHER'},

            # Transform settings - Unity coordinate system
            "global_scale": 1.0,
            "apply_scale_options": 'FBX_SCALE_ALL',
            "apply_unit_scale": True,
            "axis_forward": '-Z',
            "axis_up": 'Y',

            # Geometry settings
            "mesh_smooth_type": 'FACE',
            "use_mesh_modifiers": True,
            "use_mesh_modifiers_render": True,
            "use_mesh_edges": False,
            "use_triangles": False,
            "use_tspace": True,           # Export tangent space for normal maps

            # Texture settings
            "path_mode": 'COPY' if embed_textures else 'AUTO',
            "embed_textures": embed_textures,
            "batch_mode": 'OFF',

            # Armature settings
            "primary_bone_axis": 'Y',
            "secondary_bone_axis": 'X',
            "armature_nodetype": 'NULL',
            "use_armature_deform_only": False,
            "add_leaf_bones": False,      # Unity doesn't need leaf bones

            # Animation settings
            "bake_anim": has_anim,
            "bake_anim_use_all_bones": True,
            "bake_anim_use_nla_strips": True,
            "bake_anim_use_all_actions": True,
            "bake_anim_force_startend_keying": True,
            "bake_anim_step": 1.0,
            "bake_anim_simplify_factor": 1.0,
        }

        # Some parameters may not be available in all Blender versions
        # Remove unsupported kwargs gracefully
        try:
            bpy.ops.export_scene.fbx(**export_kwargs)
        except TypeError as e:
            # If a parameter is not supported, try removing it
            error_msg = str(e)
            print(f"  WARNING: FBX export parameter issue: {error_msg}")
            print("  Retrying with minimal parameters...")

            # Minimal export with core parameters only
            minimal_kwargs = {
                "filepath": output_path,
                "check_existing": False,
                "use_selection": False,
                "global_scale": 1.0,
                "apply_scale_options": 'FBX_SCALE_ALL',
                "apply_unit_scale": True,
                "axis_forward": '-Z',
                "axis_up": 'Y',
                "mesh_smooth_type": 'FACE',
                "use_mesh_modifiers": True,
                "path_mode": 'COPY' if embed_textures else 'AUTO',
                "embed_textures": embed_textures,
                "add_leaf_bones": False,
                "bake_anim": has_anim,
                "bake_anim_use_all_bones": True,
                "bake_anim_use_nla_strips": True,
                "bake_anim_use_all_actions": True,
            }
            bpy.ops.export_scene.fbx(**minimal_kwargs)

    except Exception as e:
        raise RuntimeError(f"FBX export failed: {e}") from e

    # Verify the file was created
    if not os.path.exists(output_path):
        raise RuntimeError(f"FBX file was not created at: {output_path}")

    file_size = os.path.getsize(output_path)
    print(f"  FBX export successful: {output_path} ({file_size:,} bytes)")

    return output_path
