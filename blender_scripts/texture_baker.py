"""
texture_baker.py - Bakes procedural textures to images for FBX embedding.

When a Principled BSDF input is connected to procedural nodes (Noise, Voronoi,
Mix, Math, etc.) instead of a direct Image Texture, this module:
1. Creates a bake target image
2. Bakes the channel to that image
3. Saves the baked image to disk
4. Replaces the procedural node chain with the baked Image Texture node

Usage:
    Called from convert.py; not run standalone.
"""

import bpy
import os
import tempfile

import material_extractor


# Channels that use sRGB color space (color data)
SRGB_CHANNELS = {"base_color", "emission_color"}

# Channels that use Non-Color (linear data)
NON_COLOR_CHANNELS = {
    "metallic", "roughness", "specular", "alpha", "normal",
    "transmission", "coat_weight", "sheen_weight", "subsurface_weight",
}

# Bake type mapping: which bake type to use for each channel
# Most channels use EMIT bake via a temporary emission shader trick
CHANNEL_BAKE_CONFIG = {
    "base_color": {"bake_type": "DIFFUSE", "pass_filter": {'COLOR'}},
    "emission_color": {"bake_type": "EMIT", "pass_filter": set()},
    "metallic": {"bake_type": "EMIT", "pass_filter": set()},
    "roughness": {"bake_type": "EMIT", "pass_filter": set()},
    "specular": {"bake_type": "EMIT", "pass_filter": set()},
    "alpha": {"bake_type": "EMIT", "pass_filter": set()},
    "normal": {"bake_type": "NORMAL", "pass_filter": set()},
    "transmission": {"bake_type": "EMIT", "pass_filter": set()},
    "coat_weight": {"bake_type": "EMIT", "pass_filter": set()},
    "sheen_weight": {"bake_type": "EMIT", "pass_filter": set()},
    "subsurface_weight": {"bake_type": "EMIT", "pass_filter": set()},
}


def _ensure_uv_map(obj):
    """
    Ensure the object has at least one UV map for baking.

    Args:
        obj: The Blender mesh object.

    Returns:
        bool: True if a UV map exists or was created, False otherwise.
    """
    if obj.type != 'MESH':
        return False
    if not obj.data.uv_layers:
        try:
            obj.data.uv_layers.new(name="UVMap")
            print(f"  Created UV map for object '{obj.name}'")
        except Exception as e:
            print(f"  WARNING: Could not create UV map for '{obj.name}': {e}")
            return False
    return True


def _create_bake_image(name, resolution, is_color=True):
    """
    Create a new image for baking.

    Args:
        name: Image name.
        resolution: Image resolution (width and height).
        is_color: If True, use sRGB; otherwise Non-Color.

    Returns:
        bpy.types.Image: The created image.
    """
    image = bpy.data.images.new(
        name=name,
        width=resolution,
        height=resolution,
        alpha=True,
        float_buffer=False,
    )
    image.colorspace_settings.name = 'sRGB' if is_color else 'Non-Color'
    return image


def _setup_bake_node(material, image):
    """
    Add an Image Texture node to the material for baking and select it.

    The bake operation writes to the selected Image Texture node.

    Args:
        material: The Blender material.
        image: The bake target image.

    Returns:
        bpy.types.ShaderNodeTexImage: The created node.
    """
    node_tree = material.node_tree
    bake_node = node_tree.nodes.new(type='ShaderNodeTexImage')
    bake_node.name = "__BAKE_TARGET__"
    bake_node.label = "Bake Target"
    bake_node.image = image
    bake_node.location = (-600, -400)

    # Deselect all nodes, then select only the bake node
    for node in node_tree.nodes:
        node.select = False
    bake_node.select = True
    node_tree.nodes.active = bake_node

    return bake_node


def _cleanup_bake_node(material):
    """
    Remove the temporary bake target node from a material.

    Args:
        material: The Blender material.
    """
    node_tree = material.node_tree
    bake_node = node_tree.nodes.get("__BAKE_TARGET__")
    if bake_node:
        node_tree.nodes.remove(bake_node)


def _redirect_for_emit_bake(material, channel_prop_key):
    """
    For non-diffuse/non-normal channels, temporarily redirect the channel's
    source to the Emission output so we can bake it via EMIT bake type.

    This works by:
    1. Finding the Principled BSDF node
    2. Finding what's connected to the target channel
    3. Temporarily connecting it to an Emission shader -> Material Output

    Args:
        material: The Blender material.
        channel_prop_key: The property key (e.g., "metallic").

    Returns:
        dict: Restore info to undo the redirect, or None if redirect failed.
    """
    node_tree = material.node_tree

    # Find the Principled BSDF
    principled = None
    for node in node_tree.nodes:
        if node.type == 'BSDF_PRINCIPLED':
            principled = node
            break
    if principled is None:
        return None

    # Find the input socket for this channel
    input_name = None
    for iname, pkey in material_extractor.INPUT_TO_PROPERTY.items():
        if pkey == channel_prop_key:
            socket = principled.inputs.get(iname)
            if socket is not None and socket.is_linked:
                input_name = iname
                break

    if input_name is None:
        return None

    source_socket = principled.inputs[input_name]
    if not source_socket.is_linked:
        return None

    source_link = source_socket.links[0]
    from_socket = source_link.from_socket

    # Find the Material Output node
    mat_output = None
    for node in node_tree.nodes:
        if node.type == 'OUTPUT_MATERIAL' and node.is_active_output:
            mat_output = node
            break
    if mat_output is None:
        return None

    # Store original connection to Material Output
    original_surface_link = None
    surface_input = mat_output.inputs.get("Surface")
    if surface_input and surface_input.is_linked:
        original_surface_link = surface_input.links[0].from_socket

    # Create a temporary Emission shader
    emit_node = node_tree.nodes.new(type='ShaderNodeEmission')
    emit_node.name = "__BAKE_EMIT_TEMP__"
    emit_node.location = (principled.location.x + 200, principled.location.y - 300)

    # Connect the source to Emission Color
    node_tree.links.new(from_socket, emit_node.inputs["Color"])
    # Connect Emission to Material Output
    node_tree.links.new(emit_node.outputs["Emission"], surface_input)

    return {
        "emit_node": emit_node,
        "mat_output": mat_output,
        "original_surface_socket": original_surface_link,
        "surface_input": surface_input,
    }


def _restore_from_emit_bake(material, restore_info):
    """
    Undo the temporary redirect done for EMIT baking.

    Args:
        material: The Blender material.
        restore_info: Dict returned by _redirect_for_emit_bake.
    """
    if restore_info is None:
        return

    node_tree = material.node_tree

    # Remove temp emission node
    emit_node = restore_info.get("emit_node")
    if emit_node:
        node_tree.nodes.remove(emit_node)

    # Restore original surface connection
    original_socket = restore_info.get("original_surface_socket")
    surface_input = restore_info.get("surface_input")
    if original_socket and surface_input:
        node_tree.links.new(original_socket, surface_input)


def _replace_procedural_with_image(material, channel_prop_key, image):
    """
    Replace the procedural node chain for a channel with the baked Image Texture.

    Args:
        material: The Blender material.
        channel_prop_key: The property key (e.g., "metallic").
        image: The baked image.

    Returns:
        bool: True if replacement was successful.
    """
    node_tree = material.node_tree

    principled = None
    for node in node_tree.nodes:
        if node.type == 'BSDF_PRINCIPLED':
            principled = node
            break
    if principled is None:
        return False

    # Find the correct input
    target_socket = None
    for iname, pkey in material_extractor.INPUT_TO_PROPERTY.items():
        if pkey == channel_prop_key:
            socket = principled.inputs.get(iname)
            if socket is not None:
                target_socket = socket
                break

    if target_socket is None:
        return False

    # Create new Image Texture node
    tex_node = node_tree.nodes.new(type='ShaderNodeTexImage')
    tex_node.image = image
    tex_node.name = f"Baked_{channel_prop_key}"
    tex_node.label = f"Baked {channel_prop_key}"
    tex_node.location = (principled.location.x - 400, target_socket.node.location.y)

    # Set color space
    is_color = channel_prop_key in SRGB_CHANNELS
    tex_node.image.colorspace_settings.name = 'sRGB' if is_color else 'Non-Color'

    # Remove existing links to the target socket
    for link in list(target_socket.links):
        node_tree.links.remove(link)

    # Connect the baked texture
    if channel_prop_key == "normal":
        # For normal maps, insert a Normal Map node
        normal_map_node = node_tree.nodes.new(type='ShaderNodeNormalMap')
        normal_map_node.location = (principled.location.x - 200, target_socket.node.location.y)
        node_tree.links.new(tex_node.outputs["Color"], normal_map_node.inputs["Color"])
        node_tree.links.new(normal_map_node.outputs["Normal"], target_socket)
    else:
        # Direct connection
        output_name = "Color" if channel_prop_key in SRGB_CHANNELS else "Color"
        node_tree.links.new(tex_node.outputs[output_name], target_socket)

    return True


def bake_procedural_textures(materials_data, resolution=2048, output_dir=None):
    """
    Scan all materials for procedural textures and bake them to images.

    Args:
        materials_data: The material data dict from material_extractor.
        resolution: Bake resolution in pixels (default 2048).
        output_dir: Directory to save baked textures. If None, uses a temp dir.

    Returns:
        tuple: (updated_materials_data, baked_texture_dir, list_of_baked_files)
    """
    if output_dir is None:
        output_dir = tempfile.mkdtemp(prefix="blend_bake_")

    baked_files = []
    materials_needing_bake = {}

    # Determine which materials/channels need baking
    for mat in bpy.data.materials:
        if mat.name not in materials_data:
            continue
        needs = material_extractor.check_has_procedural_textures(mat)
        if needs:
            materials_needing_bake[mat.name] = needs

    if not materials_needing_bake:
        print("  No procedural textures found - skipping baking.")
        return materials_data, output_dir, baked_files

    total_bakes = sum(len(v) for v in materials_needing_bake.values())
    print(f"  Found {total_bakes} procedural channel(s) across "
          f"{len(materials_needing_bake)} material(s) to bake.")

    # Pre-flight check: handle missing image files that could cause
    # Cycles to hang or error during baking
    missing_images = []
    for image in bpy.data.images:
        if image.source == 'FILE' and not image.packed_file:
            filepath = bpy.path.abspath(image.filepath)
            if filepath and not os.path.exists(filepath):
                missing_images.append(image)

    if missing_images:
        print(f"  WARNING: {len(missing_images)} image file(s) are missing from disk.")
        print(f"  Replacing missing images with black placeholders to prevent baking hang.")
        for img in missing_images[:5]:
            print(f"    - {img.name}")
        if len(missing_images) > 5:
            print(f"    ... and {len(missing_images) - 5} more")
            
        for img in missing_images:
            img.source = 'GENERATED'
            img.generated_type = 'BLANK'
            img.generated_width = 8
            img.generated_height = 8
            img.generated_color = (0.0, 0.0, 0.0, 1.0)
            img.pack()  # Pack it so the FBX exporter embeds the dummy image

    # We need Cycles for baking
    original_engine = bpy.context.scene.render.engine
    bpy.context.scene.render.engine = 'CYCLES'
    bpy.context.scene.cycles.device = 'CPU'
    bpy.context.scene.cycles.samples = 4  # Minimal samples for baking
    bpy.context.scene.cycles.use_denoising = False

    bake_count = 0

    for mat_name, channels in materials_needing_bake.items():
        mat = bpy.data.materials.get(mat_name)
        if mat is None:
            continue

        # Find objects using this material
        target_objects = []
        for obj in bpy.data.objects:
            if obj.type != 'MESH':
                continue
            for slot in obj.material_slots:
                if slot.material and slot.material.name == mat_name:
                    target_objects.append(obj)
                    break

        if not target_objects:
            print(f"  WARNING: No mesh objects found using material '{mat_name}', "
                  f"skipping bake.")
            continue

        # Use the first object for baking
        target_obj = target_objects[0]

        # Ensure UV map exists
        if not _ensure_uv_map(target_obj):
            print(f"  WARNING: Cannot bake '{mat_name}' - no UV map available.")
            continue

        for channel_key in channels:
            bake_count += 1
            safe_name = f"{mat_name}_{channel_key}".replace(" ", "_")
            image_name = f"baked_{safe_name}"
            filename = f"{image_name}.png"
            filepath = os.path.join(output_dir, filename)

            print(f"  Baking [{bake_count}/{total_bakes}]: "
                  f"{mat_name} -> {channel_key} ({resolution}x{resolution})")

            is_color = channel_key in SRGB_CHANNELS
            bake_image = _create_bake_image(image_name, resolution, is_color)

            try:
                # Setup bake target node
                bake_node = _setup_bake_node(mat, bake_image)

                # Deselect all, select and activate the target object
                bpy.ops.object.select_all(action='DESELECT')
                target_obj.select_set(True)
                bpy.context.view_layer.objects.active = target_obj

                # Determine bake approach
                config = CHANNEL_BAKE_CONFIG.get(channel_key, {
                    "bake_type": "EMIT",
                    "pass_filter": set(),
                })

                restore_info = None

                if config["bake_type"] == "EMIT" and channel_key not in ("emission_color",):
                    # Redirect the channel to emission for baking
                    restore_info = _redirect_for_emit_bake(mat, channel_key)
                    if restore_info is None:
                        print(f"    WARNING: Could not redirect '{channel_key}' for baking.")
                        _cleanup_bake_node(mat)
                        continue

                # Perform the bake
                try:
                    if config["bake_type"] == "DIFFUSE":
                        bpy.ops.object.bake(
                            type='DIFFUSE',
                            pass_filter={'COLOR'},
                            use_clear=True,
                            margin=4,
                        )
                    elif config["bake_type"] == "NORMAL":
                        bpy.ops.object.bake(
                            type='NORMAL',
                            use_clear=True,
                            margin=4,
                        )
                    else:
                        bpy.ops.object.bake(
                            type='EMIT',
                            use_clear=True,
                            margin=4,
                        )
                except Exception as e:
                    print(f"    ERROR: Bake failed for {mat_name}/{channel_key}: {e}")
                    if restore_info:
                        _restore_from_emit_bake(mat, restore_info)
                    _cleanup_bake_node(mat)
                    continue

                # Restore from emit redirect
                if restore_info:
                    _restore_from_emit_bake(mat, restore_info)

                # Save the baked image
                bake_image.filepath_raw = filepath
                bake_image.file_format = 'PNG'
                bake_image.save()
                bake_image.pack()  # MUST pack so FBX exporter embeds it!
                baked_files.append(filepath)

                print(f"    Saved: {filepath}")

                # Clean up bake node
                _cleanup_bake_node(mat)

                # Replace procedural with baked image
                _replace_procedural_with_image(mat, channel_key, bake_image)

                # Update materials_data with the baked texture filename
                tex_key = material_extractor.PROPERTY_TO_TEXTURE_KEY.get(channel_key)
                if tex_key and mat_name in materials_data:
                    materials_data[mat_name]["textures"][tex_key] = filename

            except Exception as e:
                print(f"    ERROR: Unexpected error baking {mat_name}/{channel_key}: {e}")
                _cleanup_bake_node(mat)
                continue

    # Restore original render engine
    bpy.context.scene.render.engine = original_engine

    print(f"  Baking complete. {len(baked_files)} texture(s) baked.")
    return materials_data, output_dir, baked_files
