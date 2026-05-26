"""
json_writer.py - Writes the .matdata.json sidecar file alongside the FBX.

The sidecar JSON contains all extracted material properties, texture references,
and metadata for use by the Unity importer or other downstream tools.

Schema version: 1.0

Usage:
    Called from convert.py; not run standalone.
"""

import json
import os


VERSION = "1.0"
GENERATOR = "BlendToFBX"


def _sanitize_for_json(value):
    """
    Recursively sanitize a value for JSON serialization.

    Converts non-serializable types (like Blender Color objects) to
    plain Python types.

    Args:
        value: Any value to sanitize.

    Returns:
        A JSON-serializable version of the value.
    """
    if value is None:
        return None

    if isinstance(value, (bool,)):
        return value

    if isinstance(value, (int, float)):
        # Handle NaN and Infinity
        if value != value:  # NaN check
            return 0.0
        if value == float('inf') or value == float('-inf'):
            return 0.0
        # Round floats to reasonable precision
        if isinstance(value, float):
            return round(value, 6)
        return value

    if isinstance(value, str):
        return value

    if isinstance(value, dict):
        return {str(k): _sanitize_for_json(v) for k, v in value.items()}

    if isinstance(value, (list, tuple)):
        return [_sanitize_for_json(item) for item in value]

    # Try to convert iterables (like Blender Color/Vector)
    try:
        return [_sanitize_for_json(item) for item in value]
    except TypeError:
        pass

    # Fallback: convert to string
    return str(value)


def build_json_data(materials_data, source_file):
    """
    Build the complete JSON sidecar data structure.

    Args:
        materials_data: Dict of material data from material_extractor.
        source_file: Original .blend file path or name.

    Returns:
        dict: The complete JSON-serializable data structure.
    """
    json_data = {
        "version": VERSION,
        "generator": GENERATOR,
        "source_file": os.path.basename(source_file) if source_file else "unknown.blend",
        "materials": _sanitize_for_json(materials_data),
    }

    return json_data


def write_json(materials_data, fbx_output_path, source_file=None):
    """
    Write the .matdata.json sidecar file alongside the FBX output.

    The JSON file is named by replacing the FBX extension with .matdata.json.
    For example: model.fbx -> model.matdata.json

    Args:
        materials_data: Dict of material data from material_extractor.
        fbx_output_path: Path to the exported FBX file.
        source_file: Original .blend file path (optional).

    Returns:
        str: Path to the written JSON file.

    Raises:
        IOError: If the file cannot be written.
    """
    # Determine output path
    base_path = os.path.splitext(fbx_output_path)[0]
    json_path = base_path + ".matdata.json"

    # Determine source file name
    if source_file is None:
        source_file = "unknown.blend"

    # Build JSON structure
    json_data = build_json_data(materials_data, source_file)

    # Validate material count
    mat_count = len(json_data.get("materials", {}))
    print(f"  Writing material data for {mat_count} material(s)")

    # Ensure output directory exists
    output_dir = os.path.dirname(json_path)
    if output_dir and not os.path.exists(output_dir):
        os.makedirs(output_dir, exist_ok=True)

    # Write JSON file
    try:
        with open(json_path, 'w', encoding='utf-8') as f:
            json.dump(json_data, f, indent=2, ensure_ascii=False)
    except (IOError, OSError) as e:
        raise IOError(f"Failed to write JSON sidecar: {e}") from e

    file_size = os.path.getsize(json_path)
    print(f"  JSON sidecar written: {json_path} ({file_size:,} bytes)")

    return json_path
