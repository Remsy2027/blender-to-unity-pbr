"""
material_extractor.py - Extracts Principled BSDF material properties and connected textures.

Traverses Blender's shader node trees to extract:
- All Principled BSDF scalar/color properties
- Connected Image Texture nodes (with node-chain traversal)
- Normal Map node indirection handling
- Blend mode and backface culling
- UV map detection per texture channel

Usage:
    Called from convert.py; not run standalone.
"""

import bpy
import os


# Mapping from Principled BSDF input names to our JSON property keys
INPUT_TO_PROPERTY = {
    "Base Color": "base_color",
    "Metallic": "metallic",
    "Roughness": "roughness",
    "Specular IOR Level": "specular",   # Blender 4.x name
    "Specular": "specular",              # Blender 3.x fallback
    "IOR": "ior",
    "Transmission Weight": "transmission",  # Blender 4.x name
    "Transmission": "transmission",          # Blender 3.x fallback
    "Alpha": "alpha",
    "Normal": "normal",
    "Emission Color": "emission_color",   # Blender 4.x name
    "Emission": "emission_color",          # Blender 3.x fallback
    "Emission Strength": "emission_strength",
    "Coat Weight": "coat_weight",
    "Sheen Weight": "sheen_weight",
    "Subsurface Weight": "subsurface_weight",
    "Subsurface": "subsurface_weight",     # Blender 3.x fallback
}

# Mapping from property keys to texture map keys in JSON output
PROPERTY_TO_TEXTURE_KEY = {
    "base_color": "base_color_map",
    "metallic": "metallic_map",
    "roughness": "roughness_map",
    "specular": "specular_map",
    "normal": "normal_map",
    "emission_color": "emission_map",
    "alpha": "alpha_map",
    "transmission": "transmission_map",
    "coat_weight": "coat_weight_map",
    "sheen_weight": "sheen_weight_map",
    "subsurface_weight": "subsurface_weight_map",
}

# Inputs that are color values (vec4) rather than scalars
COLOR_INPUTS = {"base_color", "emission_color"}

# Inputs where we should record Normal Map strength instead of socket default
NORMAL_INPUTS = {"normal"}


def find_image_texture_node(socket, max_depth=20):
    """
    Traverse links from a socket backwards through the node tree to find
    the ultimate Image Texture node.

    Handles common intermediate nodes:
    - Normal Map node (uses the Color input)
    - Separate/Combine RGB/XYZ nodes
    - Math nodes
    - Mix nodes
    - Color Ramp, etc.

    Args:
        socket: The input socket to trace backwards from.
        max_depth: Maximum traversal depth to prevent infinite loops.

    Returns:
        tuple: (image_texture_node, uv_map_name) or (None, None)
    """
    if max_depth <= 0:
        return None, None

    if not socket.is_linked:
        return None, None

    # Follow the first link
    link = socket.links[0]
    node = link.from_node

    # Found an Image Texture node
    if node.type == 'TEX_IMAGE':
        uv_map = _get_uv_map_from_image_node(node)
        return node, uv_map

    # Normal Map node - traverse its Color input
    if node.type == 'NORMAL_MAP':
        color_input = node.inputs.get("Color")
        if color_input:
            return find_image_texture_node(color_input, max_depth - 1)
        return None, None

    # Bump node - traverse its Height input
    if node.type == 'BUMP':
        height_input = node.inputs.get("Height")
        if height_input:
            return find_image_texture_node(height_input, max_depth - 1)
        return None, None

    # For other nodes, try to traverse their first linked input
    # This handles Mix, Math, ColorRamp, Separate/Combine, Mapping, etc.
    for inp in node.inputs:
        if inp.is_linked:
            result, uv_map = find_image_texture_node(inp, max_depth - 1)
            if result is not None:
                return result, uv_map

    return None, None


def _get_uv_map_from_image_node(tex_node):
    """
    Check if the Image Texture node has a UV Map node connected to its Vector input.

    Args:
        tex_node: The TEX_IMAGE node.

    Returns:
        str: UV map name, or "UVMap" as default.
    """
    vector_input = tex_node.inputs.get("Vector")
    if vector_input and vector_input.is_linked:
        link = vector_input.links[0]
        from_node = link.from_node
        # Direct UV Map node
        if from_node.type == 'UVMAP':
            return from_node.uv_map or "UVMap"
        # Mapping node -> check its Vector input for UV Map
        if from_node.type == 'MAPPING':
            mapping_vec = from_node.inputs.get("Vector")
            if mapping_vec and mapping_vec.is_linked:
                mapping_link = mapping_vec.links[0]
                if mapping_link.from_node.type == 'UVMAP':
                    return mapping_link.from_node.uv_map or "UVMap"
                # Also handle Texture Coordinate node
                if mapping_link.from_node.type == 'TEX_COORD':
                    return "UVMap"
        # Texture Coordinate node
        if from_node.type == 'TEX_COORD':
            return "UVMap"
    return "UVMap"


def get_normal_strength(principled_node):
    """
    Get the Normal Map strength if a Normal Map node is connected.

    Args:
        principled_node: The Principled BSDF node.

    Returns:
        float: Normal map strength, or 1.0 if none found.
    """
    normal_input = principled_node.inputs.get("Normal")
    if normal_input and normal_input.is_linked:
        link = normal_input.links[0]
        node = link.from_node
        if node.type == 'NORMAL_MAP':
            strength_input = node.inputs.get("Strength")
            if strength_input:
                return strength_input.default_value
        if node.type == 'BUMP':
            strength_input = node.inputs.get("Strength")
            if strength_input:
                return strength_input.default_value
    return 1.0


def _get_socket_default_value(socket, prop_key):
    """
    Extract the default value from a socket.

    Args:
        socket: The Principled BSDF input socket.
        prop_key: The property key name.

    Returns:
        The default value as a list (for colors) or float.
    """
    try:
        val = socket.default_value
        # Color sockets return a Color object (RGBA)
        if prop_key in COLOR_INPUTS:
            if hasattr(val, '__len__'):
                return list(val[:4]) if len(val) >= 4 else list(val[:3]) + [1.0]
            return [val, val, val, 1.0]
        # Scalar sockets
        if hasattr(val, '__len__'):
            # Some sockets like Normal return a vector; just return default
            return None
        return float(val)
    except Exception:
        return None


def _get_blend_mode(material):
    """
    Determine the blend mode of a material.

    Blender 4.x removed blend_method; uses material.surface_render_method
    and material.use_transparency instead. We try multiple approaches.

    Args:
        material: The Blender material.

    Returns:
        str: "OPAQUE", "CLIP", or "BLEND"
    """
    # Try Blender 3.x approach
    if hasattr(material, 'blend_method'):
        method = material.blend_method
        if method == 'CLIP':
            return "CLIP"
        elif method in ('BLEND', 'HASHED'):
            return "BLEND"
        else:
            return "OPAQUE"

    # Blender 4.x approach: check if alpha is connected or < 1.0
    # and if the material uses backface culling or transparency
    if hasattr(material, 'surface_render_method'):
        # In EEVEE Next, transparency is handled differently
        if material.use_backface_culling:
            pass  # Not directly related to blend mode

    # Fallback: check alpha value on Principled BSDF
    if material.use_nodes and material.node_tree:
        for node in material.node_tree.nodes:
            if node.type == 'BSDF_PRINCIPLED':
                alpha_input = node.inputs.get("Alpha")
                if alpha_input:
                    if alpha_input.is_linked:
                        return "BLEND"
                    try:
                        if alpha_input.default_value < 1.0:
                            return "BLEND"
                    except Exception:
                        pass
                break

    return "OPAQUE"


def _get_image_filename(image_node):
    """
    Get the filename for an image texture node.

    Handles packed images and external file paths.

    Args:
        image_node: The TEX_IMAGE node.

    Returns:
        str or None: The image filename.
    """
    if image_node is None or image_node.image is None:
        return None

    image = image_node.image
    filepath = image.filepath

    if filepath:
        # Use the basename of the file path
        filename = os.path.basename(bpy.path.abspath(filepath))
        if filename:
            return filename

    # Packed images or generated: use the image name
    if image.packed_file or image.source == 'GENERATED':
        name = image.name
        # Ensure it has an extension
        if '.' not in name:
            name += '.png'
        return name

    return image.name if image.name else None


def _needs_baking(socket):
    """
    Check whether a socket connection needs to be baked.
    
    A socket needs baking if it is driven by nodes that exporters (like GLTF or FBX)
    cannot natively represent. Exporters only support Image Textures directly
    connected to the Principled BSDF (with optional mapping nodes).
    
    If the socket has Mix nodes, ColorRamps, Math nodes, or Procedural textures,
    it MUST be baked to look identical to Blender.
    """
    if not socket.is_linked:
        return False

    link = socket.links[0]
    node = link.from_node

    # If it's directly an Image Texture, it doesn't need baking 
    # (the exporter handles the base image and its UV mapping)
    if node.type == 'TEX_IMAGE':
        return False

    # If it's a Normal Map node, check what's feeding its Color input
    if node.type == 'NORMAL_MAP':
        color_input = node.inputs.get("Color")
        if color_input and color_input.is_linked:
            return _needs_baking(color_input)
        return False

    # If it's a Bump node, check what's feeding its Height input
    if node.type == 'BUMP':
        height_input = node.inputs.get("Height")
        if height_input and height_input.is_linked:
            return _needs_baking(height_input)
        return False

    # Any other node (MixRGB, ColorRamp, Math, Noise, etc.) cannot be
    # exported perfectly by GLTF/FBX, so we must bake it!
    return True


def check_has_procedural_textures(material):
    """
    Check if a material has any truly procedural textures connected
    to the Principled BSDF that would need baking.

    Only flags channels where the source is a procedural texture node
    (Noise, Voronoi, etc.), NOT image textures behind intermediate nodes.

    Args:
        material: The Blender material.

    Returns:
        dict: Mapping of property_key -> True for channels that need baking.
    """
    needs_baking = {}

    if not material.use_nodes or not material.node_tree:
        return needs_baking

    principled = None
    for node in material.node_tree.nodes:
        if node.type == 'BSDF_PRINCIPLED':
            principled = node
            break

    if principled is None:
        return needs_baking

    seen = set()
    for input_name, prop_key in INPUT_TO_PROPERTY.items():
        if prop_key in NORMAL_INPUTS or prop_key in seen:
            continue
        seen.add(prop_key)

        socket = principled.inputs.get(input_name)
        if socket is None or not socket.is_linked:
            continue

        # Only flag if the source needs baking (Mix nodes, Procedurals, etc.)
        if _needs_baking(socket):
            needs_baking[prop_key] = True

    return needs_baking


def extract_materials():
    """
    Extract material data from all materials in the current Blender scene.

    Returns:
        dict: Material data dictionary keyed by material name, matching
              the JSON sidecar schema.
    """
    materials_data = {}
    processed_materials = set()

    # Iterate over all objects in the scene
    for obj in bpy.data.objects:
        if obj.type != 'MESH':
            continue

        if not obj.data or not obj.data.materials:
            continue

        for mat_slot in obj.material_slots:
            mat = mat_slot.material
            if mat is None:
                continue
            if mat.name in processed_materials:
                continue
            processed_materials.add(mat.name)

            mat_info = _extract_single_material(mat, obj)
            if mat_info is not None:
                materials_data[mat.name] = mat_info

    # Also check materials not assigned to any object (orphan materials)
    for mat in bpy.data.materials:
        if mat.name in processed_materials:
            continue
        processed_materials.add(mat.name)
        mat_info = _extract_single_material(mat)
        if mat_info is not None:
            materials_data[mat.name] = mat_info

    return materials_data


def _extract_single_material(material, obj=None):
    """
    Extract data from a single material.

    Args:
        material: The Blender material.
        obj: Optional object that uses this material (for UV map detection).

    Returns:
        dict: Material data dictionary, or None if no useful data.
    """
    mat_data = {
        "shader": "Unknown",
        "properties": {},
        "textures": {},
        "blend_mode": _get_blend_mode(material),
        "backface_culling": getattr(material, 'use_backface_culling', False),
        "uv_map": "UVMap",
    }

    # Initialize all texture slots to None
    for tex_key in PROPERTY_TO_TEXTURE_KEY.values():
        mat_data["textures"][tex_key] = None

    # If no node tree, just record basic properties
    if not material.use_nodes or not material.node_tree:
        mat_data["shader"] = "NoNodes"
        # Try to get diffuse color from material properties
        if hasattr(material, 'diffuse_color'):
            mat_data["properties"]["base_color"] = list(material.diffuse_color[:4])
        mat_data["properties"]["metallic"] = getattr(material, 'metallic', 0.0)
        mat_data["properties"]["roughness"] = getattr(material, 'roughness', 0.5)
        return mat_data

    # Find the Principled BSDF node
    principled = None
    for node in material.node_tree.nodes:
        if node.type == 'BSDF_PRINCIPLED':
            principled = node
            break

    if principled is None:
        # No Principled BSDF found - try to extract basic info anyway
        mat_data["shader"] = "Other"
        # Look for any Diffuse/Glossy/Emission BSDF
        for node in material.node_tree.nodes:
            if node.type in ('BSDF_DIFFUSE', 'BSDF_GLOSSY', 'EMISSION'):
                color_input = node.inputs.get("Color")
                if color_input:
                    try:
                        val = color_input.default_value
                        mat_data["properties"]["base_color"] = list(val[:4])
                    except Exception:
                        pass
                break
        return mat_data

    mat_data["shader"] = "PrincipledBSDF"

    # Track the primary UV map found
    primary_uv_map = "UVMap"
    found_uv = False

    # Extract properties and textures from each input
    seen_properties = set()  # Track which property keys we've already set

    for input_name, prop_key in INPUT_TO_PROPERTY.items():
        # Skip if we've already processed this property (handles 3.x/4.x name aliases)
        if prop_key in seen_properties:
            continue

        socket = principled.inputs.get(input_name)
        if socket is None:
            continue

        seen_properties.add(prop_key)

        # Handle Normal input specially
        if prop_key == "normal":
            mat_data["properties"]["normal_strength"] = get_normal_strength(principled)
            # Check for connected texture
            img_node, uv_map = find_image_texture_node(socket)
            tex_key = PROPERTY_TO_TEXTURE_KEY.get(prop_key)
            if tex_key:
                mat_data["textures"][tex_key] = _get_image_filename(img_node)
            if uv_map and not found_uv:
                primary_uv_map = uv_map
                found_uv = True
            continue

        # Get default value
        default_val = _get_socket_default_value(socket, prop_key)
        if default_val is not None:
            mat_data["properties"][prop_key] = default_val

        # Check for connected texture
        tex_key = PROPERTY_TO_TEXTURE_KEY.get(prop_key)
        if tex_key:
            img_node, uv_map = find_image_texture_node(socket)
            mat_data["textures"][tex_key] = _get_image_filename(img_node)
            if uv_map and not found_uv:
                primary_uv_map = uv_map
                found_uv = True

    # Set defaults for any missing properties
    defaults = {
        "base_color": [0.8, 0.8, 0.8, 1.0],
        "metallic": 0.0,
        "roughness": 0.5,
        "specular": 0.5,
        "ior": 1.45,
        "transmission": 0.0,
        "emission_color": [0.0, 0.0, 0.0, 1.0],
        "emission_strength": 0.0,
        "alpha": 1.0,
        "normal_strength": 1.0,
        "coat_weight": 0.0,
        "sheen_weight": 0.0,
        "subsurface_weight": 0.0,
    }
    for key, default in defaults.items():
        if key not in mat_data["properties"]:
            mat_data["properties"][key] = default

    # If we have an object, try to get the UV map name from its mesh data
    if obj and obj.data and hasattr(obj.data, 'uv_layers') and obj.data.uv_layers:
        if not found_uv:
            # Use the active UV layer or the first one
            active_uv = obj.data.uv_layers.active
            primary_uv_map = active_uv.name if active_uv else obj.data.uv_layers[0].name

    mat_data["uv_map"] = primary_uv_map

    return mat_data
