// ============================================================================
// BlendFBXImporter.cs — Unity AssetPostprocessor for Blender FBX + Material Data
// ============================================================================
//
// INSTALLATION:
//   1. Copy this file into your Unity project's "Assets/Editor/" folder.
//      (Create the "Editor" folder if it doesn't exist.)
//   2. Unity will automatically compile it. No other setup is needed.
//
// USAGE:
//   • Export your .blend file as .fbx using the BlendToFBX converter.
//     The converter produces a .matdata.json sidecar file alongside the FBX.
//   • Drop both the .fbx and the .matdata.json into your Unity project's
//     Assets folder (they must be in the same directory).
//   • On import, this script automatically reads the JSON, detects your
//     render pipeline (Built-in / URP / HDRP), and creates materials with
//     the correct shader and all PBR properties mapped.
//
// MANUAL REIMPORT:
//   Select one or more FBX assets in the Project window, then go to:
//     Tools > BlendFBX > Reimport Selected
//
// SUPPORTED RENDER PIPELINES:
//   • Built-in (Standard shader)
//   • Universal Render Pipeline (URP)
//   • High Definition Render Pipeline (HDRP)
//
// REQUIREMENTS:
//   • Unity 2019.4 or later
//   • No external dependencies — includes an inline JSON parser
//
// ============================================================================

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

/// <summary>
/// AssetPostprocessor that intercepts FBX imports and applies PBR material data
/// from a companion .matdata.json sidecar file. Supports Built-in, URP, and HDRP
/// render pipelines with automatic detection.
/// </summary>
public class BlendFBXImporter : AssetPostprocessor
{
    // ========================================================================
    // CONSTANTS
    // ========================================================================

    private const string LOG_PREFIX = "[BlendFBX] ";
    private const string MATDATA_EXTENSION = ".matdata.json";
    private const string GENERATED_MAT_FOLDER = "BlendFBX_Materials";

    // ========================================================================
    // RENDER PIPELINE DETECTION
    // ========================================================================

    /// <summary>
    /// Enumeration of supported render pipelines.
    /// </summary>
    private enum RenderPipelineType
    {
        BuiltIn,
        URP,
        HDRP
    }

    /// <summary>
    /// Detects the currently active render pipeline by inspecting
    /// <see cref="GraphicsSettings.currentRenderPipeline"/>.
    /// </summary>
    /// <returns>The detected <see cref="RenderPipelineType"/>.</returns>
    private static RenderPipelineType DetectRenderPipeline()
    {
        // In Unity 2019.3+, currentRenderPipeline returns the active SRP asset.
        // If null, we're using the Built-in pipeline.
        var srpAsset = GraphicsSettings.currentRenderPipeline;

        // Also check defaultRenderPipeline as a fallback
        if (srpAsset == null)
            srpAsset = GraphicsSettings.defaultRenderPipeline;

        if (srpAsset == null)
        {
            Debug.Log(LOG_PREFIX + "Detected render pipeline: Built-in (Standard)");
            return RenderPipelineType.BuiltIn;
        }

        string srpTypeName = srpAsset.GetType().FullName ?? "";
        string srpName = srpAsset.GetType().Name ?? "";

        // URP: UnityEngine.Rendering.Universal.UniversalRenderPipelineAsset
        if (srpTypeName.Contains("Universal") || srpName.Contains("Universal") ||
            srpTypeName.Contains("Lightweight") || srpName.Contains("Lightweight"))
        {
            Debug.Log(LOG_PREFIX + "Detected render pipeline: URP (Universal)");
            return RenderPipelineType.URP;
        }

        // HDRP: UnityEngine.Rendering.HighDefinition.HDRenderPipelineAsset
        if (srpTypeName.Contains("HD") || srpName.Contains("HD") ||
            srpTypeName.Contains("HighDefinition"))
        {
            Debug.Log(LOG_PREFIX + "Detected render pipeline: HDRP (High Definition)");
            return RenderPipelineType.HDRP;
        }

        // Unknown SRP — fall back to Built-in behavior
        Debug.LogWarning(LOG_PREFIX + "Unknown SRP type '" + srpTypeName +
                         "'. Falling back to Built-in pipeline material setup.");
        return RenderPipelineType.BuiltIn;
    }

    // ========================================================================
    // SHADER NAME LOOKUP
    // ========================================================================

    /// <summary>
    /// Returns the correct shader name for the detected render pipeline.
    /// </summary>
    private static string GetShaderName(RenderPipelineType pipeline)
    {
        switch (pipeline)
        {
            case RenderPipelineType.URP:  return "Universal Render Pipeline/Lit";
            case RenderPipelineType.HDRP: return "HDRP/Lit";
            default:                       return "Standard";
        }
    }

    // ========================================================================
    // ASSET POSTPROCESSOR CALLBACKS
    // ========================================================================

    /// <summary>
    /// Called for each material Unity wants to assign to a model during import.
    /// We intercept this to provide our own material configured from the JSON data.
    /// Returning a Material here tells Unity to use it instead of creating a default one.
    /// </summary>
    /// <param name="sourceMaterial">The material extracted from the FBX file.</param>
    /// <param name="renderer">The Renderer component that will use this material.</param>
    /// <returns>A configured Material if JSON data exists; null to let Unity handle it.</returns>
    public Material OnAssignMaterialModel(Material sourceMaterial, Renderer renderer)
    {
        // --- Locate the .matdata.json sidecar file ---
        string fbxAssetPath = assetPath; // e.g., "Assets/Models/MyModel.fbx"
        string fbxFullPath = Path.GetFullPath(fbxAssetPath);
        string jsonPath = Path.ChangeExtension(fbxFullPath, null) + MATDATA_EXTENSION;

        if (!File.Exists(jsonPath))
        {
            // No sidecar file — let Unity handle material assignment normally
            return null;
        }

        Debug.Log(LOG_PREFIX + "Processing material '" + sourceMaterial.name +
                  "' for FBX: " + fbxAssetPath);

        // --- Parse the JSON ---
        string jsonContent;
        try
        {
            jsonContent = File.ReadAllText(jsonPath, Encoding.UTF8);
        }
        catch (Exception ex)
        {
            Debug.LogError(LOG_PREFIX + "Failed to read JSON file: " + jsonPath +
                           "\n" + ex.Message);
            return null;
        }

        Dictionary<string, object> rootJson;
        try
        {
            rootJson = MiniJSON.Deserialize(jsonContent) as Dictionary<string, object>;
        }
        catch (Exception ex)
        {
            Debug.LogError(LOG_PREFIX + "Failed to parse JSON: " + ex.Message);
            return null;
        }

        if (rootJson == null)
        {
            Debug.LogError(LOG_PREFIX + "JSON root is not an object: " + jsonPath);
            return null;
        }

        // --- Find material data in the JSON ---
        var materials = GetDictValue<Dictionary<string, object>>(rootJson, "materials");
        if (materials == null)
        {
            Debug.LogWarning(LOG_PREFIX + "No 'materials' section found in JSON.");
            return null;
        }

        // Try to find a matching material entry by name
        // The source material name from FBX may have suffixes or slight differences
        Dictionary<string, object> matData = FindMaterialData(materials, sourceMaterial.name);
        if (matData == null)
        {
            Debug.LogWarning(LOG_PREFIX + "No matching material data found for '" +
                             sourceMaterial.name + "' in JSON. Available: " +
                             string.Join(", ", materials.Keys));
            return null;
        }

        // --- Detect pipeline and create material ---
        RenderPipelineType pipeline = DetectRenderPipeline();
        string shaderName = GetShaderName(pipeline);
        Shader shader = Shader.Find(shaderName);

        if (shader == null)
        {
            Debug.LogError(LOG_PREFIX + "Could not find shader: " + shaderName +
                           ". Make sure the correct render pipeline package is installed.");
            return null;
        }

        // --- Create or find the material asset ---
        // We save materials to a subfolder next to the FBX for persistence
        string matFolderRelative = Path.GetDirectoryName(fbxAssetPath) + "/" + GENERATED_MAT_FOLDER;
        string matFolderFull = Path.GetFullPath(matFolderRelative);

        if (!Directory.Exists(matFolderFull))
        {
            Directory.CreateDirectory(matFolderFull);
            AssetDatabase.Refresh();
        }

        string safeName = SanitizeFileName(sourceMaterial.name);
        string matAssetPath = matFolderRelative + "/" + safeName + ".mat";
        matAssetPath = matAssetPath.Replace("\\", "/");

        Material mat = AssetDatabase.LoadAssetAtPath<Material>(matAssetPath);
        if (mat == null)
        {
            mat = new Material(shader);
            AssetDatabase.CreateAsset(mat, matAssetPath);
        }
        else
        {
            mat.shader = shader;
        }

        // --- Apply properties from JSON ---
        var properties = GetDictValue<Dictionary<string, object>>(matData, "properties");
        var textures = GetDictValue<Dictionary<string, object>>(matData, "textures");
        string blendMode = GetDictValue<string>(matData, "blend_mode") ?? "OPAQUE";

        if (properties == null) properties = new Dictionary<string, object>();
        if (textures == null) textures = new Dictionary<string, object>();

        // Get the directory of the FBX to resolve texture paths
        string fbxDirectory = Path.GetDirectoryName(fbxAssetPath);

        switch (pipeline)
        {
            case RenderPipelineType.BuiltIn:
                ApplyBuiltInProperties(mat, properties, textures, blendMode, fbxDirectory);
                break;
            case RenderPipelineType.URP:
                ApplyURPProperties(mat, properties, textures, blendMode, fbxDirectory);
                break;
            case RenderPipelineType.HDRP:
                ApplyHDRPProperties(mat, properties, textures, blendMode, fbxDirectory);
                break;
        }

        // Save the material
        EditorUtility.SetDirty(mat);
        AssetDatabase.SaveAssets();

        Debug.Log(LOG_PREFIX + "Successfully configured material '" + sourceMaterial.name +
                  "' → " + matAssetPath + " (Pipeline: " + pipeline + ")");

        return mat;
    }

    // ========================================================================
    // MATERIAL NAME MATCHING
    // ========================================================================

    /// <summary>
    /// Finds the material data dictionary from the JSON that best matches the
    /// FBX material name. Handles cases where Unity appends suffixes or modifies
    /// the name slightly during import.
    /// </summary>
    private static Dictionary<string, object> FindMaterialData(
        Dictionary<string, object> materials, string fbxMaterialName)
    {
        // 1. Exact match
        if (materials.ContainsKey(fbxMaterialName))
            return materials[fbxMaterialName] as Dictionary<string, object>;

        // 2. Case-insensitive match
        foreach (var kvp in materials)
        {
            if (string.Equals(kvp.Key, fbxMaterialName, StringComparison.OrdinalIgnoreCase))
                return kvp.Value as Dictionary<string, object>;
        }

        // 3. Unity often imports FBX materials with names like "MaterialName (Instance)"
        //    or prefixed/suffixed variations. Try substring matching.
        string cleanName = fbxMaterialName.Replace(" (Instance)", "").Trim();
        foreach (var kvp in materials)
        {
            if (string.Equals(kvp.Key, cleanName, StringComparison.OrdinalIgnoreCase))
                return kvp.Value as Dictionary<string, object>;
        }

        // 4. Check if the FBX name starts with or contains any JSON material name
        foreach (var kvp in materials)
        {
            if (cleanName.Contains(kvp.Key) || kvp.Key.Contains(cleanName))
                return kvp.Value as Dictionary<string, object>;
        }

        // 5. If there's only one material in the JSON, use it as a fallback
        if (materials.Count == 1)
        {
            var single = materials.Values.First();
            Debug.Log(LOG_PREFIX + "Only one material in JSON; using '" +
                      materials.Keys.First() + "' for FBX material '" + fbxMaterialName + "'.");
            return single as Dictionary<string, object>;
        }

        return null;
    }

    // ========================================================================
    // BUILT-IN (STANDARD) PIPELINE — MATERIAL SETUP
    // ========================================================================

    /// <summary>
    /// Applies PBR properties to a material using the Built-in Standard shader.
    /// </summary>
    private void ApplyBuiltInProperties(Material mat, Dictionary<string, object> props,
        Dictionary<string, object> textures, string blendMode, string fbxDir)
    {
        // --- Base Color ---
        Color baseColor = GetColorProperty(props, "base_color", Color.white);
        float alpha = GetFloatProperty(props, "alpha", 1f);
        baseColor.a = alpha;
        mat.SetColor("_Color", baseColor);

        // Base color texture
        Texture2D baseMap = ResolveTexture(textures, "base_color_map", fbxDir);
        if (baseMap != null)
            mat.SetTexture("_MainTex", baseMap);

        // --- Metallic ---
        float metallic = GetFloatProperty(props, "metallic", 0f);
        mat.SetFloat("_Metallic", metallic);

        Texture2D metallicMap = ResolveTexture(textures, "metallic_map", fbxDir);
        if (metallicMap != null)
            mat.SetTexture("_MetallicGlossMap", metallicMap);

        // --- Roughness → Smoothness (INVERTED) ---
        // Standard shader uses _Glossiness (smoothness) = 1 - roughness
        float roughness = GetFloatProperty(props, "roughness", 0.5f);
        float smoothness = 1f - roughness;
        mat.SetFloat("_Glossiness", smoothness);
        mat.SetFloat("_GlossMapScale", smoothness);

        // --- Normal Map ---
        Texture2D normalMap = ResolveTexture(textures, "normal_map", fbxDir, isNormalMap: true);
        if (normalMap != null)
        {
            mat.SetTexture("_BumpMap", normalMap);
            mat.EnableKeyword("_NORMALMAP");
        }

        float normalStrength = GetFloatProperty(props, "normal_strength", 1f);
        mat.SetFloat("_BumpScale", normalStrength);

        // --- Emission ---
        Color emissionColor = GetColorProperty(props, "emission_color", Color.black);
        float emissionStrength = GetFloatProperty(props, "emission_strength", 0f);
        Color finalEmission = emissionColor * emissionStrength;

        bool hasEmission = (emissionStrength > 0.001f) &&
                           (emissionColor.r > 0.001f || emissionColor.g > 0.001f || emissionColor.b > 0.001f);

        mat.SetColor("_EmissionColor", finalEmission);

        Texture2D emissionMap = ResolveTexture(textures, "emission_map", fbxDir);
        if (emissionMap != null)
        {
            mat.SetTexture("_EmissionMap", emissionMap);
            hasEmission = true;
        }

        if (hasEmission)
        {
            mat.EnableKeyword("_EMISSION");
            mat.globalIlluminationFlags = MaterialGlobalIlluminationFlags.BakedEmissive;
        }
        else
        {
            mat.DisableKeyword("_EMISSION");
            mat.globalIlluminationFlags = MaterialGlobalIlluminationFlags.EmissiveIsBlack;
        }

        // --- Ambient Occlusion ---
        Texture2D aoMap = ResolveTexture(textures, "ao_map", fbxDir);
        if (aoMap != null)
            mat.SetTexture("_OcclusionMap", aoMap);

        // --- Blend Mode / Rendering Mode ---
        ApplyBuiltInBlendMode(mat, blendMode, alpha);
    }

    /// <summary>
    /// Configures the Standard shader rendering mode based on blend_mode from Blender.
    /// Standard shader modes: 0=Opaque, 1=Cutout, 2=Fade, 3=Transparent.
    /// </summary>
    private static void ApplyBuiltInBlendMode(Material mat, string blendMode, float alpha)
    {
        switch (blendMode.ToUpperInvariant())
        {
            case "OPAQUE":
                mat.SetFloat("_Mode", 0f);
                mat.SetOverrideTag("RenderType", "");
                mat.SetInt("_SrcBlend", (int)BlendMode.One);
                mat.SetInt("_DstBlend", (int)BlendMode.Zero);
                mat.SetInt("_ZWrite", 1);
                mat.DisableKeyword("_ALPHATEST_ON");
                mat.DisableKeyword("_ALPHABLEND_ON");
                mat.DisableKeyword("_ALPHAPREMULTIPLY_ON");
                mat.renderQueue = -1; // Default
                break;

            case "CLIP":
            case "ALPHA_CLIP":
            case "MASK":
                mat.SetFloat("_Mode", 1f);
                mat.SetOverrideTag("RenderType", "TransparentCutout");
                mat.SetInt("_SrcBlend", (int)BlendMode.One);
                mat.SetInt("_DstBlend", (int)BlendMode.Zero);
                mat.SetInt("_ZWrite", 1);
                mat.EnableKeyword("_ALPHATEST_ON");
                mat.DisableKeyword("_ALPHABLEND_ON");
                mat.DisableKeyword("_ALPHAPREMULTIPLY_ON");
                mat.SetFloat("_Cutoff", 0.5f);
                mat.renderQueue = (int)UnityEngine.Rendering.RenderQueue.AlphaTest;
                break;

            case "BLEND":
            case "ALPHA_BLEND":
                // Use "Transparent" mode (3) which premultiplies alpha — best for glass/etc.
                mat.SetFloat("_Mode", 3f);
                mat.SetOverrideTag("RenderType", "Transparent");
                mat.SetInt("_SrcBlend", (int)BlendMode.One);
                mat.SetInt("_DstBlend", (int)BlendMode.OneMinusSrcAlpha);
                mat.SetInt("_ZWrite", 0);
                mat.DisableKeyword("_ALPHATEST_ON");
                mat.DisableKeyword("_ALPHABLEND_ON");
                mat.EnableKeyword("_ALPHAPREMULTIPLY_ON");
                mat.renderQueue = (int)UnityEngine.Rendering.RenderQueue.Transparent;
                break;

            default:
                Debug.LogWarning(LOG_PREFIX + "Unknown blend mode '" + blendMode +
                                 "'. Defaulting to Opaque.");
                goto case "OPAQUE";
        }
    }

    // ========================================================================
    // URP (UNIVERSAL RENDER PIPELINE) — MATERIAL SETUP
    // ========================================================================

    /// <summary>
    /// Applies PBR properties to a material using the URP Lit shader.
    /// </summary>
    private void ApplyURPProperties(Material mat, Dictionary<string, object> props,
        Dictionary<string, object> textures, string blendMode, string fbxDir)
    {
        // --- Base Color ---
        Color baseColor = GetColorProperty(props, "base_color", Color.white);
        float alpha = GetFloatProperty(props, "alpha", 1f);
        baseColor.a = alpha;
        mat.SetColor("_BaseColor", baseColor);

        Texture2D baseMap = ResolveTexture(textures, "base_color_map", fbxDir);
        if (baseMap != null)
            mat.SetTexture("_BaseMap", baseMap);

        // --- Metallic ---
        float metallic = GetFloatProperty(props, "metallic", 0f);
        mat.SetFloat("_Metallic", metallic);

        Texture2D metallicMap = ResolveTexture(textures, "metallic_map", fbxDir);
        if (metallicMap != null)
        {
            mat.SetTexture("_MetallicGlossMap", metallicMap);
            mat.EnableKeyword("_METALLICSPECGLOSSMAP");
        }

        // --- Roughness → Smoothness (INVERTED) ---
        float roughness = GetFloatProperty(props, "roughness", 0.5f);
        float smoothness = 1f - roughness;
        mat.SetFloat("_Smoothness", smoothness);

        // --- Normal Map ---
        Texture2D normalMap = ResolveTexture(textures, "normal_map", fbxDir, isNormalMap: true);
        if (normalMap != null)
        {
            mat.SetTexture("_BumpMap", normalMap);
            mat.EnableKeyword("_NORMALMAP");
        }

        float normalStrength = GetFloatProperty(props, "normal_strength", 1f);
        mat.SetFloat("_BumpScale", normalStrength);

        // --- Emission ---
        Color emissionColor = GetColorProperty(props, "emission_color", Color.black);
        float emissionStrength = GetFloatProperty(props, "emission_strength", 0f);
        Color finalEmission = emissionColor * emissionStrength;

        bool hasEmission = (emissionStrength > 0.001f) &&
                           (emissionColor.r > 0.001f || emissionColor.g > 0.001f || emissionColor.b > 0.001f);

        Texture2D emissionMap = ResolveTexture(textures, "emission_map", fbxDir);
        if (emissionMap != null)
        {
            mat.SetTexture("_EmissionMap", emissionMap);
            hasEmission = true;
        }

        mat.SetColor("_EmissionColor", finalEmission);

        if (hasEmission)
        {
            mat.EnableKeyword("_EMISSION");
            mat.globalIlluminationFlags = MaterialGlobalIlluminationFlags.BakedEmissive;
        }
        else
        {
            mat.DisableKeyword("_EMISSION");
            mat.globalIlluminationFlags = MaterialGlobalIlluminationFlags.EmissiveIsBlack;
        }

        // --- Ambient Occlusion ---
        Texture2D aoMap = ResolveTexture(textures, "ao_map", fbxDir);
        if (aoMap != null)
        {
            mat.SetTexture("_OcclusionMap", aoMap);
            mat.EnableKeyword("_OCCLUSIONMAP");
        }

        // --- Blend Mode / Surface Type ---
        ApplyURPBlendMode(mat, blendMode, alpha);
    }

    /// <summary>
    /// Configures URP Lit shader surface type and blending.
    /// URP uses _Surface: 0=Opaque, 1=Transparent.
    /// </summary>
    private static void ApplyURPBlendMode(Material mat, string blendMode, float alpha)
    {
        switch (blendMode.ToUpperInvariant())
        {
            case "OPAQUE":
                mat.SetFloat("_Surface", 0f);
                mat.SetFloat("_Blend", 0f);
                mat.SetOverrideTag("RenderType", "Opaque");
                mat.SetInt("_SrcBlend", (int)BlendMode.One);
                mat.SetInt("_DstBlend", (int)BlendMode.Zero);
                mat.SetInt("_ZWrite", 1);
                mat.DisableKeyword("_SURFACE_TYPE_TRANSPARENT");
                mat.DisableKeyword("_ALPHATEST_ON");
                mat.renderQueue = (int)UnityEngine.Rendering.RenderQueue.Geometry;
                break;

            case "CLIP":
            case "ALPHA_CLIP":
            case "MASK":
                mat.SetFloat("_Surface", 0f); // Still opaque surface
                mat.SetFloat("_AlphaClip", 1f);
                mat.SetFloat("_Cutoff", 0.5f);
                mat.SetOverrideTag("RenderType", "TransparentCutout");
                mat.SetInt("_SrcBlend", (int)BlendMode.One);
                mat.SetInt("_DstBlend", (int)BlendMode.Zero);
                mat.SetInt("_ZWrite", 1);
                mat.EnableKeyword("_ALPHATEST_ON");
                mat.DisableKeyword("_SURFACE_TYPE_TRANSPARENT");
                mat.renderQueue = (int)UnityEngine.Rendering.RenderQueue.AlphaTest;
                break;

            case "BLEND":
            case "ALPHA_BLEND":
                mat.SetFloat("_Surface", 1f);
                mat.SetFloat("_Blend", 0f); // 0=Alpha, 1=Premultiply, 2=Additive, 3=Multiply
                mat.SetOverrideTag("RenderType", "Transparent");
                mat.SetInt("_SrcBlend", (int)BlendMode.SrcAlpha);
                mat.SetInt("_DstBlend", (int)BlendMode.OneMinusSrcAlpha);
                mat.SetInt("_ZWrite", 0);
                mat.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
                mat.DisableKeyword("_ALPHATEST_ON");
                mat.renderQueue = (int)UnityEngine.Rendering.RenderQueue.Transparent;
                break;

            default:
                Debug.LogWarning(LOG_PREFIX + "Unknown blend mode '" + blendMode +
                                 "'. Defaulting to Opaque.");
                goto case "OPAQUE";
        }
    }

    // ========================================================================
    // HDRP (HIGH DEFINITION RENDER PIPELINE) — MATERIAL SETUP
    // ========================================================================

    /// <summary>
    /// Applies PBR properties to a material using the HDRP Lit shader.
    /// </summary>
    private void ApplyHDRPProperties(Material mat, Dictionary<string, object> props,
        Dictionary<string, object> textures, string blendMode, string fbxDir)
    {
        // --- Base Color ---
        Color baseColor = GetColorProperty(props, "base_color", Color.white);
        float alpha = GetFloatProperty(props, "alpha", 1f);
        baseColor.a = alpha;
        mat.SetColor("_BaseColor", baseColor);

        Texture2D baseMap = ResolveTexture(textures, "base_color_map", fbxDir);
        if (baseMap != null)
            mat.SetTexture("_BaseColorMap", baseMap);

        // --- Metallic ---
        float metallic = GetFloatProperty(props, "metallic", 0f);
        mat.SetFloat("_Metallic", metallic);

        // --- HDRP MaskMap (channel-packed: R=Metallic, G=AO, B=DetailMask, A=Smoothness) ---
        // If we have a metallic map, use it as MaskMap (HDRP expects channel-packed)
        Texture2D metallicMap = ResolveTexture(textures, "metallic_map", fbxDir);
        if (metallicMap != null)
        {
            mat.SetTexture("_MaskMap", metallicMap);
            mat.EnableKeyword("_MASKMAP");
        }

        // --- Roughness → Smoothness (INVERTED) ---
        float roughness = GetFloatProperty(props, "roughness", 0.5f);
        float smoothness = 1f - roughness;
        mat.SetFloat("_Smoothness", smoothness);

        // HDRP also has a remapping range for smoothness
        mat.SetFloat("_SmoothnessRemapMin", 0f);
        mat.SetFloat("_SmoothnessRemapMax", smoothness);

        // --- Normal Map ---
        // HDRP uses _NormalMap and _NormalScale instead of _BumpMap/_BumpScale
        Texture2D normalMap = ResolveTexture(textures, "normal_map", fbxDir, isNormalMap: true);
        if (normalMap != null)
        {
            mat.SetTexture("_NormalMap", normalMap);
            mat.EnableKeyword("_NORMALMAP");
            mat.EnableKeyword("_NORMALMAP_TANGENT_SPACE");
        }

        float normalStrength = GetFloatProperty(props, "normal_strength", 1f);
        mat.SetFloat("_NormalScale", normalStrength);

        // --- Emission ---
        // HDRP uses _EmissiveColor and _EmissiveColorMap
        Color emissionColor = GetColorProperty(props, "emission_color", Color.black);
        float emissionStrength = GetFloatProperty(props, "emission_strength", 0f);
        Color finalEmission = emissionColor * emissionStrength;

        bool hasEmission = (emissionStrength > 0.001f) &&
                           (emissionColor.r > 0.001f || emissionColor.g > 0.001f || emissionColor.b > 0.001f);

        Texture2D emissionMap = ResolveTexture(textures, "emission_map", fbxDir);
        if (emissionMap != null)
        {
            mat.SetTexture("_EmissiveColorMap", emissionMap);
            hasEmission = true;
        }

        mat.SetColor("_EmissiveColor", finalEmission);

        if (hasEmission)
        {
            mat.EnableKeyword("_EMISSIVE_COLOR_MAP");
            // HDRP: enable emission with the UseEmissiveIntensity flag
            mat.SetFloat("_UseEmissiveIntensity", 0f); // 0 = use color directly
            mat.globalIlluminationFlags = MaterialGlobalIlluminationFlags.BakedEmissive;
        }
        else
        {
            mat.globalIlluminationFlags = MaterialGlobalIlluminationFlags.EmissiveIsBlack;
        }

        // --- Ambient Occlusion ---
        // HDRP: AO is typically packed into MaskMap green channel.
        // If we have a separate AO map and no MaskMap, we can try to set it,
        // but ideally this should be channel-packed.
        // For standalone AO, we at least log a note.
        Texture2D aoMap = ResolveTexture(textures, "ao_map", fbxDir);
        if (aoMap != null && metallicMap == null)
        {
            // Use the AO map as a MaskMap stand-in (won't be perfect but better than nothing)
            mat.SetTexture("_MaskMap", aoMap);
            mat.EnableKeyword("_MASKMAP");
            Debug.Log(LOG_PREFIX + "HDRP: Using AO map as MaskMap. For best results, " +
                      "provide a channel-packed MaskMap (R=Metallic, G=AO, B=Detail, A=Smoothness).");
        }

        // --- Blend Mode / Surface Type ---
        ApplyHDRPBlendMode(mat, blendMode, alpha);
    }

    /// <summary>
    /// Configures HDRP Lit shader surface type.
    /// HDRP uses _SurfaceType: 0=Opaque, 1=Transparent.
    /// </summary>
    private static void ApplyHDRPBlendMode(Material mat, string blendMode, float alpha)
    {
        switch (blendMode.ToUpperInvariant())
        {
            case "OPAQUE":
                mat.SetFloat("_SurfaceType", 0f);
                mat.SetOverrideTag("RenderType", "Opaque");
                mat.SetInt("_ZWrite", 1);
                mat.DisableKeyword("_SURFACE_TYPE_TRANSPARENT");
                mat.DisableKeyword("_ENABLE_FOG_ON_TRANSPARENT");
                mat.DisableKeyword("_ALPHATEST_ON");
                mat.renderQueue = (int)UnityEngine.Rendering.RenderQueue.Geometry;
                break;

            case "CLIP":
            case "ALPHA_CLIP":
            case "MASK":
                mat.SetFloat("_SurfaceType", 0f); // Still opaque
                mat.SetFloat("_AlphaCutoffEnable", 1f);
                mat.SetFloat("_AlphaCutoff", 0.5f);
                mat.SetOverrideTag("RenderType", "TransparentCutout");
                mat.SetInt("_ZWrite", 1);
                mat.EnableKeyword("_ALPHATEST_ON");
                mat.DisableKeyword("_SURFACE_TYPE_TRANSPARENT");
                mat.renderQueue = (int)UnityEngine.Rendering.RenderQueue.AlphaTest;
                break;

            case "BLEND":
            case "ALPHA_BLEND":
                mat.SetFloat("_SurfaceType", 1f);
                mat.SetFloat("_BlendMode", 0f); // 0=Alpha
                mat.SetOverrideTag("RenderType", "Transparent");
                mat.SetInt("_ZWrite", 0);
                mat.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
                mat.EnableKeyword("_ENABLE_FOG_ON_TRANSPARENT");
                mat.DisableKeyword("_ALPHATEST_ON");
                mat.renderQueue = (int)UnityEngine.Rendering.RenderQueue.Transparent;
                break;

            default:
                Debug.LogWarning(LOG_PREFIX + "Unknown blend mode '" + blendMode +
                                 "'. Defaulting to Opaque.");
                goto case "OPAQUE";
        }
    }

    // ========================================================================
    // TEXTURE RESOLUTION
    // ========================================================================

    /// <summary>
    /// Resolves a texture reference from the JSON data. Textures may be specified
    /// as relative file paths alongside the FBX, or as names of embedded FBX sub-assets.
    /// </summary>
    /// <param name="textures">The textures dictionary from JSON.</param>
    /// <param name="key">The texture key (e.g., "base_color_map").</param>
    /// <param name="fbxDir">The directory containing the FBX asset (relative to Assets).</param>
    /// <param name="isNormalMap">If true, ensures the texture import type is set to NormalMap.</param>
    /// <returns>The resolved Texture2D, or null if not found.</returns>
    private Texture2D ResolveTexture(Dictionary<string, object> textures, string key,
        string fbxDir, bool isNormalMap = false)
    {
        if (!textures.ContainsKey(key))
            return null;

        string texValue = textures[key] as string;
        if (string.IsNullOrEmpty(texValue))
            return null;

        Texture2D tex = null;

        // Strategy 1: Try as a relative path from the FBX directory
        string texAssetPath = (fbxDir + "/" + texValue).Replace("\\", "/");
        tex = AssetDatabase.LoadAssetAtPath<Texture2D>(texAssetPath);

        // Strategy 2: Try with common image extensions if no extension provided
        if (tex == null && !Path.HasExtension(texValue))
        {
            string[] extensions = { ".png", ".jpg", ".jpeg", ".tga", ".tif", ".tiff", ".bmp", ".exr" };
            foreach (string ext in extensions)
            {
                string tryPath = (fbxDir + "/" + texValue + ext).Replace("\\", "/");
                tex = AssetDatabase.LoadAssetAtPath<Texture2D>(tryPath);
                if (tex != null)
                {
                    texAssetPath = tryPath;
                    break;
                }
            }
        }

        // Strategy 3: Try as a sub-asset of the FBX (embedded textures)
        if (tex == null)
        {
            var subAssets = AssetDatabase.LoadAllAssetsAtPath(assetPath);
            foreach (var subAsset in subAssets)
            {
                if (subAsset is Texture2D subTex)
                {
                    if (string.Equals(subTex.name, texValue, StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(subTex.name, Path.GetFileNameWithoutExtension(texValue),
                            StringComparison.OrdinalIgnoreCase))
                    {
                        tex = subTex;
                        texAssetPath = assetPath; // For import settings, use FBX path
                        break;
                    }
                }
            }
        }

        // Strategy 4: Search in the entire project by filename (last resort)
        if (tex == null)
        {
            string searchName = Path.GetFileNameWithoutExtension(texValue);
            string[] guids = AssetDatabase.FindAssets(searchName + " t:Texture2D");
            foreach (string guid in guids)
            {
                string foundPath = AssetDatabase.GUIDToAssetPath(guid);
                string foundName = Path.GetFileNameWithoutExtension(foundPath);
                if (string.Equals(foundName, searchName, StringComparison.OrdinalIgnoreCase))
                {
                    tex = AssetDatabase.LoadAssetAtPath<Texture2D>(foundPath);
                    texAssetPath = foundPath;
                    if (tex != null) break;
                }
            }
        }

        if (tex == null)
        {
            Debug.LogWarning(LOG_PREFIX + "Could not find texture for '" + key +
                             "' = '" + texValue + "'");
            return null;
        }

        // --- Ensure correct texture import settings ---
        if (isNormalMap)
        {
            EnsureNormalMapImportSettings(texAssetPath);
        }

        return tex;
    }

    /// <summary>
    /// Ensures the texture at the given asset path has its import type set to NormalMap.
    /// This is critical for normal maps to be interpreted correctly by Unity's shaders.
    /// </summary>
    private static void EnsureNormalMapImportSettings(string texAssetPath)
    {
        TextureImporter importer = AssetImporter.GetAtPath(texAssetPath) as TextureImporter;
        if (importer != null && importer.textureType != TextureImporterType.NormalMap)
        {
            Debug.Log(LOG_PREFIX + "Setting texture type to NormalMap: " + texAssetPath);
            importer.textureType = TextureImporterType.NormalMap;
            importer.SaveAndReimport();
        }
    }

    // ========================================================================
    // JSON PROPERTY HELPERS
    // ========================================================================

    /// <summary>
    /// Retrieves a float value from the properties dictionary.
    /// Handles both numeric JSON values and string representations.
    /// </summary>
    private static float GetFloatProperty(Dictionary<string, object> props, string key, float defaultValue)
    {
        if (!props.ContainsKey(key))
            return defaultValue;

        object val = props[key];

        if (val is double d) return (float)d;
        if (val is float f) return f;
        if (val is long l) return (float)l;
        if (val is int i) return (float)i;
        if (val is string s)
        {
            float result;
            if (float.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out result))
                return result;
        }

        return defaultValue;
    }

    /// <summary>
    /// Retrieves a Color value from the properties dictionary.
    /// Supports JSON arrays [r, g, b] or [r, g, b, a], and hex strings.
    /// </summary>
    private static Color GetColorProperty(Dictionary<string, object> props, string key, Color defaultValue)
    {
        if (!props.ContainsKey(key))
            return defaultValue;

        object val = props[key];

        // Array format: [r, g, b] or [r, g, b, a]
        if (val is List<object> list)
        {
            float r = list.Count > 0 ? ToFloat(list[0], 0f) : 0f;
            float g = list.Count > 1 ? ToFloat(list[1], 0f) : 0f;
            float b = list.Count > 2 ? ToFloat(list[2], 0f) : 0f;
            float a = list.Count > 3 ? ToFloat(list[3], 1f) : 1f;
            return new Color(r, g, b, a);
        }

        // Hex string: "#RRGGBB" or "#RRGGBBAA"
        if (val is string hex)
        {
            Color parsed;
            if (ColorUtility.TryParseHtmlString(hex, out parsed))
                return parsed;
        }

        return defaultValue;
    }

    /// <summary>
    /// Safely converts a JSON value to float.
    /// </summary>
    private static float ToFloat(object val, float defaultValue)
    {
        if (val is double d) return (float)d;
        if (val is float f) return f;
        if (val is long l) return (float)l;
        if (val is int i) return (float)i;
        return defaultValue;
    }

    /// <summary>
    /// Retrieves a typed value from a dictionary, returning default if not found or wrong type.
    /// </summary>
    private static T GetDictValue<T>(Dictionary<string, object> dict, string key) where T : class
    {
        if (dict == null || !dict.ContainsKey(key))
            return null;
        return dict[key] as T;
    }

    // ========================================================================
    // UTILITY METHODS
    // ========================================================================

    /// <summary>
    /// Removes characters that are invalid in file names.
    /// </summary>
    private static string SanitizeFileName(string name)
    {
        char[] invalid = Path.GetInvalidFileNameChars();
        StringBuilder sb = new StringBuilder(name.Length);
        foreach (char c in name)
        {
            if (Array.IndexOf(invalid, c) < 0)
                sb.Append(c);
            else
                sb.Append('_');
        }
        return sb.ToString();
    }

    // ========================================================================
    // MENU ITEM — MANUAL REIMPORT
    // ========================================================================

    /// <summary>
    /// Menu item to manually trigger reimport of selected FBX assets.
    /// This forces Unity to re-run the AssetPostprocessor pipeline, which will
    /// re-read the .matdata.json and reapply material settings.
    /// </summary>
    [MenuItem("Tools/BlendFBX/Reimport Selected", false, 100)]
    private static void ReimportSelected()
    {
        var selectedObjects = Selection.objects;
        int count = 0;

        foreach (var obj in selectedObjects)
        {
            string path = AssetDatabase.GetAssetPath(obj);
            if (string.IsNullOrEmpty(path))
                continue;

            string ext = Path.GetExtension(path).ToLowerInvariant();
            if (ext == ".fbx" || ext == ".blend")
            {
                string fullPath = Path.GetFullPath(path);
                string jsonPath = Path.ChangeExtension(fullPath, null) + MATDATA_EXTENSION;

                if (File.Exists(jsonPath))
                {
                    Debug.Log(LOG_PREFIX + "Reimporting: " + path);
                    AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceUpdate);
                    count++;
                }
                else
                {
                    Debug.LogWarning(LOG_PREFIX + "No .matdata.json found for: " + path +
                                     "\nExpected: " + jsonPath);
                }
            }
        }

        if (count > 0)
        {
            AssetDatabase.Refresh();
            Debug.Log(LOG_PREFIX + "Reimported " + count + " asset(s).");
        }
        else
        {
            Debug.LogWarning(LOG_PREFIX + "No FBX files with .matdata.json sidecar found in selection.");
            EditorUtility.DisplayDialog("BlendFBX Reimport",
                "No FBX files with .matdata.json sidecars were found in your selection.\n\n" +
                "Select one or more FBX files in the Project window, then try again.",
                "OK");
        }
    }

    /// <summary>
    /// Validates the menu item — only enabled when at least one asset is selected.
    /// </summary>
    [MenuItem("Tools/BlendFBX/Reimport Selected", true)]
    private static bool ReimportSelectedValidate()
    {
        return Selection.objects.Length > 0;
    }

    /// <summary>
    /// Menu item to reimport ALL FBX files in the project that have .matdata.json sidecars.
    /// </summary>
    [MenuItem("Tools/BlendFBX/Reimport All With Sidecar Data", false, 101)]
    private static void ReimportAll()
    {
        string[] allFbxGuids = AssetDatabase.FindAssets("t:Model");
        int count = 0;

        foreach (string guid in allFbxGuids)
        {
            string path = AssetDatabase.GUIDToAssetPath(guid);
            string ext = Path.GetExtension(path).ToLowerInvariant();

            if (ext != ".fbx") continue;

            string fullPath = Path.GetFullPath(path);
            string jsonPath = Path.ChangeExtension(fullPath, null) + MATDATA_EXTENSION;

            if (File.Exists(jsonPath))
            {
                Debug.Log(LOG_PREFIX + "Reimporting: " + path);
                AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceUpdate);
                count++;
            }
        }

        AssetDatabase.Refresh();
        Debug.Log(LOG_PREFIX + "Reimported " + count + " FBX file(s) with sidecar data.");

        EditorUtility.DisplayDialog("BlendFBX Reimport All",
            "Reimported " + count + " FBX file(s) with .matdata.json sidecars.",
            "OK");
    }

    /// <summary>
    /// Menu item to show diagnostic info about the current render pipeline.
    /// </summary>
    [MenuItem("Tools/BlendFBX/Show Pipeline Info", false, 200)]
    private static void ShowPipelineInfo()
    {
        RenderPipelineType pipeline = DetectRenderPipeline();
        string shaderName = GetShaderName(pipeline);
        Shader shader = Shader.Find(shaderName);

        string message = "Detected Pipeline: " + pipeline + "\n" +
                         "Target Shader: " + shaderName + "\n" +
                         "Shader Found: " + (shader != null ? "Yes" : "NO — shader not available!");

        if (GraphicsSettings.currentRenderPipeline != null)
        {
            message += "\nSRP Asset: " + GraphicsSettings.currentRenderPipeline.name +
                       " (" + GraphicsSettings.currentRenderPipeline.GetType().FullName + ")";
        }

        Debug.Log(LOG_PREFIX + message);
        EditorUtility.DisplayDialog("BlendFBX Pipeline Info", message, "OK");
    }
}

// ============================================================================
// MiniJSON — Minimal JSON Parser
// ============================================================================
// A self-contained JSON parser that handles nested objects, arrays, strings,
// numbers, booleans, and null. Required because Unity's JsonUtility does not
// support Dictionary<string, object> or arbitrarily nested structures.
//
// Based on the widely-used MiniJSON pattern. Placed in the global namespace
// to avoid dependency issues.
// ============================================================================

/// <summary>
/// Minimal JSON deserializer that parses JSON strings into nested
/// Dictionary&lt;string, object&gt; and List&lt;object&gt; structures.
/// Supports: objects, arrays, strings, numbers (as double), booleans, null.
/// </summary>
public static class MiniJSON
{
    /// <summary>
    /// Deserializes a JSON string into a nested object structure.
    /// Objects become Dictionary&lt;string, object&gt;.
    /// Arrays become List&lt;object&gt;.
    /// Numbers become double. Strings remain string. Bools remain bool. null remains null.
    /// </summary>
    /// <param name="json">The JSON string to parse.</param>
    /// <returns>The parsed object, or null on failure.</returns>
    public static object Deserialize(string json)
    {
        if (string.IsNullOrEmpty(json))
            return null;

        return new Parser(json).ParseValue();
    }

    /// <summary>
    /// Serializes an object structure back to a JSON string.
    /// Supports Dictionary&lt;string, object&gt;, List&lt;object&gt;, string, double, bool, null.
    /// </summary>
    public static string Serialize(object obj)
    {
        var sb = new StringBuilder();
        SerializeValue(obj, sb);
        return sb.ToString();
    }

    // ====================================================================
    // PARSER
    // ====================================================================

    private class Parser
    {
        private readonly string _json;
        private int _pos;

        public Parser(string json)
        {
            _json = json;
            _pos = 0;
        }

        /// <summary>
        /// Parses the next JSON value from the current position.
        /// </summary>
        public object ParseValue()
        {
            SkipWhitespace();

            if (_pos >= _json.Length)
                return null;

            char c = _json[_pos];

            switch (c)
            {
                case '{': return ParseObject();
                case '[': return ParseArray();
                case '"': return ParseString();
                case 't':
                case 'f': return ParseBool();
                case 'n': return ParseNull();
                default:
                    if (c == '-' || (c >= '0' && c <= '9'))
                        return ParseNumber();
                    throw new FormatException(
                        "MiniJSON: Unexpected character '" + c + "' at position " + _pos);
            }
        }

        /// <summary>
        /// Parses a JSON object: { "key": value, ... }
        /// </summary>
        private Dictionary<string, object> ParseObject()
        {
            var dict = new Dictionary<string, object>();

            // Skip opening '{'
            _pos++;
            SkipWhitespace();

            // Empty object
            if (_pos < _json.Length && _json[_pos] == '}')
            {
                _pos++;
                return dict;
            }

            while (_pos < _json.Length)
            {
                SkipWhitespace();

                // Parse key (must be a string)
                if (_json[_pos] != '"')
                    throw new FormatException(
                        "MiniJSON: Expected '\"' for object key at position " + _pos);

                string key = ParseString();

                // Skip ':'
                SkipWhitespace();
                if (_pos >= _json.Length || _json[_pos] != ':')
                    throw new FormatException(
                        "MiniJSON: Expected ':' after object key at position " + _pos);
                _pos++;

                // Parse value
                SkipWhitespace();
                object value = ParseValue();

                dict[key] = value;

                // Skip ',' or expect '}'
                SkipWhitespace();
                if (_pos < _json.Length && _json[_pos] == ',')
                {
                    _pos++;
                    continue;
                }
                else if (_pos < _json.Length && _json[_pos] == '}')
                {
                    _pos++;
                    break;
                }
                else
                {
                    throw new FormatException(
                        "MiniJSON: Expected ',' or '}' in object at position " + _pos);
                }
            }

            return dict;
        }

        /// <summary>
        /// Parses a JSON array: [ value, value, ... ]
        /// </summary>
        private List<object> ParseArray()
        {
            var list = new List<object>();

            // Skip opening '['
            _pos++;
            SkipWhitespace();

            // Empty array
            if (_pos < _json.Length && _json[_pos] == ']')
            {
                _pos++;
                return list;
            }

            while (_pos < _json.Length)
            {
                SkipWhitespace();
                object value = ParseValue();
                list.Add(value);

                SkipWhitespace();
                if (_pos < _json.Length && _json[_pos] == ',')
                {
                    _pos++;
                    continue;
                }
                else if (_pos < _json.Length && _json[_pos] == ']')
                {
                    _pos++;
                    break;
                }
                else
                {
                    throw new FormatException(
                        "MiniJSON: Expected ',' or ']' in array at position " + _pos);
                }
            }

            return list;
        }

        /// <summary>
        /// Parses a JSON string (handling escape sequences).
        /// </summary>
        private string ParseString()
        {
            // Skip opening '"'
            _pos++;

            var sb = new StringBuilder();

            while (_pos < _json.Length)
            {
                char c = _json[_pos];

                if (c == '\\')
                {
                    // Escape sequence
                    _pos++;
                    if (_pos >= _json.Length)
                        throw new FormatException("MiniJSON: Unexpected end of string escape");

                    char escaped = _json[_pos];
                    switch (escaped)
                    {
                        case '"':  sb.Append('"');  break;
                        case '\\': sb.Append('\\'); break;
                        case '/':  sb.Append('/');  break;
                        case 'b':  sb.Append('\b'); break;
                        case 'f':  sb.Append('\f'); break;
                        case 'n':  sb.Append('\n'); break;
                        case 'r':  sb.Append('\r'); break;
                        case 't':  sb.Append('\t'); break;
                        case 'u':
                            // Unicode escape: \uXXXX
                            if (_pos + 4 >= _json.Length)
                                throw new FormatException("MiniJSON: Invalid unicode escape");
                            string hex = _json.Substring(_pos + 1, 4);
                            int codePoint;
                            if (int.TryParse(hex, NumberStyles.HexNumber,
                                CultureInfo.InvariantCulture, out codePoint))
                            {
                                sb.Append((char)codePoint);
                            }
                            _pos += 4;
                            break;
                        default:
                            sb.Append(escaped);
                            break;
                    }
                }
                else if (c == '"')
                {
                    // End of string
                    _pos++;
                    return sb.ToString();
                }
                else
                {
                    sb.Append(c);
                }

                _pos++;
            }

            throw new FormatException("MiniJSON: Unterminated string");
        }

        /// <summary>
        /// Parses a JSON number (integer or floating-point).
        /// All numbers are returned as double for simplicity.
        /// </summary>
        private double ParseNumber()
        {
            int start = _pos;

            // Optional minus
            if (_pos < _json.Length && _json[_pos] == '-')
                _pos++;

            // Integer part
            while (_pos < _json.Length && _json[_pos] >= '0' && _json[_pos] <= '9')
                _pos++;

            // Fractional part
            if (_pos < _json.Length && _json[_pos] == '.')
            {
                _pos++;
                while (_pos < _json.Length && _json[_pos] >= '0' && _json[_pos] <= '9')
                    _pos++;
            }

            // Exponent part
            if (_pos < _json.Length && (_json[_pos] == 'e' || _json[_pos] == 'E'))
            {
                _pos++;
                if (_pos < _json.Length && (_json[_pos] == '+' || _json[_pos] == '-'))
                    _pos++;
                while (_pos < _json.Length && _json[_pos] >= '0' && _json[_pos] <= '9')
                    _pos++;
            }

            string numStr = _json.Substring(start, _pos - start);
            double result;
            if (double.TryParse(numStr, NumberStyles.Float, CultureInfo.InvariantCulture, out result))
                return result;

            throw new FormatException("MiniJSON: Invalid number '" + numStr + "'");
        }

        /// <summary>
        /// Parses a JSON boolean (true or false).
        /// </summary>
        private bool ParseBool()
        {
            if (_json.Length - _pos >= 4 && _json.Substring(_pos, 4) == "true")
            {
                _pos += 4;
                return true;
            }
            if (_json.Length - _pos >= 5 && _json.Substring(_pos, 5) == "false")
            {
                _pos += 5;
                return false;
            }
            throw new FormatException("MiniJSON: Invalid boolean at position " + _pos);
        }

        /// <summary>
        /// Parses a JSON null literal.
        /// </summary>
        private object ParseNull()
        {
            if (_json.Length - _pos >= 4 && _json.Substring(_pos, 4) == "null")
            {
                _pos += 4;
                return null;
            }
            throw new FormatException("MiniJSON: Expected 'null' at position " + _pos);
        }

        /// <summary>
        /// Skips whitespace characters (space, tab, newline, carriage return).
        /// </summary>
        private void SkipWhitespace()
        {
            while (_pos < _json.Length)
            {
                char c = _json[_pos];
                if (c == ' ' || c == '\t' || c == '\n' || c == '\r')
                    _pos++;
                else
                    break;
            }
        }
    }

    // ====================================================================
    // SERIALIZER
    // ====================================================================

    private static void SerializeValue(object value, StringBuilder sb)
    {
        if (value == null)
        {
            sb.Append("null");
        }
        else if (value is Dictionary<string, object> dict)
        {
            SerializeObject(dict, sb);
        }
        else if (value is List<object> list)
        {
            SerializeArray(list, sb);
        }
        else if (value is string str)
        {
            SerializeString(str, sb);
        }
        else if (value is bool b)
        {
            sb.Append(b ? "true" : "false");
        }
        else if (value is double d)
        {
            sb.Append(d.ToString(CultureInfo.InvariantCulture));
        }
        else if (value is float f)
        {
            sb.Append(f.ToString(CultureInfo.InvariantCulture));
        }
        else if (value is int i)
        {
            sb.Append(i.ToString(CultureInfo.InvariantCulture));
        }
        else if (value is long l)
        {
            sb.Append(l.ToString(CultureInfo.InvariantCulture));
        }
        else
        {
            // Fallback: treat as string
            SerializeString(value.ToString(), sb);
        }
    }

    private static void SerializeObject(Dictionary<string, object> dict, StringBuilder sb)
    {
        sb.Append('{');
        bool first = true;
        foreach (var kvp in dict)
        {
            if (!first) sb.Append(',');
            SerializeString(kvp.Key, sb);
            sb.Append(':');
            SerializeValue(kvp.Value, sb);
            first = false;
        }
        sb.Append('}');
    }

    private static void SerializeArray(List<object> list, StringBuilder sb)
    {
        sb.Append('[');
        bool first = true;
        foreach (var item in list)
        {
            if (!first) sb.Append(',');
            SerializeValue(item, sb);
            first = false;
        }
        sb.Append(']');
    }

    private static void SerializeString(string str, StringBuilder sb)
    {
        sb.Append('"');
        foreach (char c in str)
        {
            switch (c)
            {
                case '"':  sb.Append("\\\""); break;
                case '\\': sb.Append("\\\\"); break;
                case '\b': sb.Append("\\b");  break;
                case '\f': sb.Append("\\f");  break;
                case '\n': sb.Append("\\n");  break;
                case '\r': sb.Append("\\r");  break;
                case '\t': sb.Append("\\t");  break;
                default:
                    if (c < ' ')
                        sb.AppendFormat("\\u{0:X4}", (int)c);
                    else
                        sb.Append(c);
                    break;
            }
        }
        sb.Append('"');
    }
}
