# 🔨 BlendForge — Blender to Unity PBR Converter

[![License: MIT](https://img.shields.io/badge/License-MIT-yellow.svg)](https://opensource.org/licenses/MIT)
[![Blender](https://img.shields.io/badge/Blender-3.0%2B-orange.svg)](https://blender.org)
[![Unity](https://img.shields.io/badge/Unity-2020.3%2B-black.svg)](https://unity.com)
[![Platform](https://img.shields.io/badge/Platform-Windows%20%7C%20Mac%20%7C%20Linux-lightgrey.svg)]()

A powerful desktop tool that bridges the gap between **Blender** and **Unity**. It converts `.blend` files to `.glb` or `.fbx` formats while **perfectly preserving PBR materials**, embedding textures, and **automatically baking complex node trees** (MixRGB, ColorRamps, Procedurals) into game-ready textures.

---

## 🌟 Features

* **Perfect PBR Translation:** No more lost metallic or roughness values.
* **Auto-Baking Node Trees:** Automatically detects and bakes MixRGB, Math, Mapping, and procedural nodes into lightweight image textures.
* **Smart Safety Checks:** Prevents hanging or crashing on missing files by dynamically generating black placeholders during the bake process.
* **GLB (glTF 2.0) Native Support:** Generates optimal single-file binary `.glb` assets that Unity (`glTFast`) can read with zero setup.
* **Legacy FBX Fallback:** Need standard Unity FBX workflows? The tool embeds textures and outputs a `.matdata.json` sidecar. Combined with the provided Unity editor script, it auto-configures Standard/URP/HDRP materials automatically.
* **Sleek UI:** Built with Electron, featuring drag-and-drop batch processing and a beautiful dark-mode interface.

## 🔥 Why This Tool?

Blender's default exporters have fundamental limitations for Unity:
- **Missing Textures** — Procedural textures and textures behind complex node setups are silently dropped.
- **FBX Limitations** — The FBX format strips PBR materials (Metallic/Roughness), forcing you to recreate materials manually in Unity.

**BlendForge** solves this by providing:
1. **GLB Export (Recommended)**: Flawless 1:1 PBR materials in Unity without needing sidecar files.
2. **FBX + JSON Export**: A legacy fallback that embeds textures and uses a JSON sidecar to bridge the PBR gap.

---

## 📋 Requirements

- **Blender** 3.0+ (4.x recommended) — [Download](https://www.blender.org/download/)
- **Node.js** 18+ — [Download](https://nodejs.org/)

## 🚀 Quick Start

### 1. Install & Run

```bash
cd blend-forge
npm install
npm start
```

### 2. Building the Standalone Executable (.exe)

You can build a single, portable `.exe` file that doesn't require Node.js to run:

```bash
npm run dist
```
The finished app will be saved in the `dist/` folder as `BlendForge-1.0.0.exe`. 
*(Note: on Windows, you may need to run this command as Administrator to allow for symlink creation).*

### 3. Usage & Unity Import

1. Launch the app (`npm start` or the `.exe`)
2. Drag & drop your `.blend` file(s)
3. Select **GLB** (Recommended) or **FBX**
4. Click **Convert**

**If using GLB (Recommended):**
- Drop the `.glb` file directly into Unity
- Make sure you have the [glTFast](https://github.com/atteneder/glTFast) package installed in Unity for flawless imports.

**If using FBX:**
- Copy the output `.fbx` + `.matdata.json` files into Unity.
- Copy `unity_script/BlendFBXImporter.cs` into your Unity project's `Assets/Editor/` folder. Materials will auto-setup.

## 🎯 How It Works

```text
.blend file  →  [Blender Headless]  →  GLB (Perfect PBR, Embedded textures)
                                    OR
                                    →  FBX + .matdata.json (Legacy path)
```

1. **Conversion Process**: Runs Blender in headless mode using a custom script that:
   - Evaluates node trees and materials.
   - Bakes procedural textures to images (if required).
   - Exports the chosen format.
2. **GLB Export**: Direct binary export matching Unity's PBR pipeline perfectly.
3. **FBX Export**: Uses our custom `BlendFBXImporter.cs` AssetPostprocessor in Unity to read the JSON sidecar.

## 📂 Project Structure

```text
blend-forge/
├── main.js                     # Electron main process
├── preload.js                  # Secure IPC bridge
├── index.html                  # App UI
├── styles.css                  # Premium dark theme
├── renderer.js                 # Frontend logic
├── package.json                # Node.js build config
├── blender_scripts/            # Blender Python scripts
│   ├── convert.py              # Main entry point (orchestrator)
│   ├── gltf_exporter.py        # GLB export
│   ├── fbx_exporter.py         # FBX export
│   ├── material_extractor.py   # Principled BSDF extraction
│   ├── texture_baker.py        # Procedural texture baking
│   └── json_writer.py          # .matdata.json sidecar writer
└── unity_script/
    └── BlendFBXImporter.cs     # Unity AssetPostprocessor (FBX only)
```

## ⚙️ Material Property Mapping

| Blender Node Property | Unity GLB | Unity FBX + Script |
|----------------------|-----------|--------------------|
| Base Color | ✅ Base Map | ✅ Base Map |
| Metallic | ✅ Metallic | ✅ Metallic |
| Roughness | ✅ Roughness | ✅ Smoothness (Inverted) |
| Normal | ✅ Normal Map | ✅ Normal Map |
| Emission | ✅ Emission | ✅ Emission |
| Alpha / Blend Mode | ✅ Opaque/Blend | ✅ Setup Automatically |
| Procedural Nodes | ✅ Auto-Baked | ✅ Auto-Baked |
| Complex UV Mapping | ✅ Auto-Baked | ✅ Auto-Baked |

## 🔧 Command-Line Usage (Advanced)

You can also run the Blender script directly without the GUI:

```bash
# Export to GLB (default)
blender --background model.blend --python blender_scripts/convert.py -- output.glb --format glb

# Export to FBX
blender --background model.blend --python blender_scripts/convert.py -- output.fbx --format fbx
```

## 🤝 Contributing

Contributions, issues, and feature requests are welcome! 

If you want to contribute:
1. Fork the repository.
2. Create your feature branch (`git checkout -b feature/AmazingFeature`).
3. Commit your changes (`git commit -m 'Add some AmazingFeature'`).
4. Push to the branch (`git push origin feature/AmazingFeature`).
5. Open a Pull Request.

## 📝 License

Distributed under the MIT License. See `LICENSE` for more information.
