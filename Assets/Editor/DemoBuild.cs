// Builds the Windows demo (OpenXR). Menu: VisionCore > Build Windows demo, or from the command line:
//   Unity.exe -batchmode -quit -projectPath <project> -buildTarget Win64 -executeMethod DemoBuild.Build -demoOutput <folder>
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEditor.XR.Management;
using UnityEngine;

public static class DemoBuild
{
    const string MainScene = "Assets/Scenes/B2_Main.unity";
    const string DefaultOutput = @"D:\unity\VisionCore_Demo\Game";
    const string KeepFolder = "Assets/Resources/BuildKeep";      // exists only during the build

    [MenuItem("VisionCore/Build Windows demo")]
    public static void Build()
    {
        string[] args = Environment.GetCommandLineArgs();
        int at = Array.IndexOf(args, "-demoOutput");
        string folder = at >= 0 && at + 1 < args.Length ? args[at + 1] : DefaultOutput;

        if (!EditorBuildSettings.scenes.Any(s => s.enabled && s.path == MainScene))
            EditorBuildSettings.scenes = new[] { new EditorBuildSettingsScene(MainScene, true) }
                .Concat(EditorBuildSettings.scenes.Where(s => s.path != MainScene)).ToArray();

        var xr = XRGeneralSettingsPerBuildTarget.XRGeneralSettingsForBuildTarget(BuildTargetGroup.Standalone);
        if (xr == null || xr.Manager == null || !xr.InitManagerOnStart ||
            !xr.Manager.activeLoaders.Any(l => l != null && l.GetType().Name == "OpenXRLoader"))
            throw new Exception("OpenXR is not enabled for Windows (Project Settings > XR Plug-in Management).");

        // The project uses IL2CPP, which needs an extra Unity module and C++ tools. Mono is always installed and is enough for a demo.
        ScriptingImplementation backend = PlayerSettings.GetScriptingBackend(NamedBuildTarget.Standalone);
        try
        {
            PlayerSettings.SetScriptingBackend(NamedBuildTarget.Standalone, ScriptingImplementation.Mono2x);
            KeepShaders();
            BuildReport report = BuildPipeline.BuildPlayer(new BuildPlayerOptions
            {
                scenes = EditorBuildSettings.scenes.Where(s => s.enabled).Select(s => s.path).ToArray(),
                locationPathName = Path.Combine(folder, "VisionCore_B2.exe"),
                target = BuildTarget.StandaloneWindows64,
                targetGroup = BuildTargetGroup.Standalone,
            });
            Debug.Log($"DemoBuild: {report.summary.result}, {report.summary.totalErrors} errors, {report.summary.outputPath}");
            if (report.summary.result != BuildResult.Succeeded) throw new Exception("Build failed: " + report.summary.result);
        }
        finally
        {
            AssetDatabase.DeleteAsset(KeepFolder);
            PlayerSettings.SetScriptingBackend(NamedBuildTarget.Standalone, backend);
            AssetDatabase.SaveAssets();
        }
    }

    // The scripts make their materials while running, with Shader.Find. Unity cannot see that, and leaves out shaders
    // and variants that no asset uses. One material per variant in a Resources folder keeps them in the build.
    static void KeepShaders()
    {
        AssetDatabase.DeleteAsset(KeepFolder);
        AssetDatabase.CreateFolder("Assets/Resources", "BuildKeep");
        const string lit = "Universal Render Pipeline/Lit", unlit = "Universal Render Pipeline/Unlit";
        Keep("Sky", "Skybox/Panoramic");
        foreach (bool transparent in new[] { false, true })
        {
            string end = transparent ? "Transparent" : "Opaque";
            Keep("Unlit" + end, unlit, transparent);
            Keep("Lit" + end, lit, transparent);
            Keep("LitEmission" + end, lit, transparent, "_EMISSION");
        }
        Keep("LitNormal", lit, false, "_NORMALMAP");
        Keep("LitNormalGloss", lit, false, "_NORMALMAP", "_METALLICSPECGLOSSMAP");
        AssetDatabase.SaveAssets();
    }

    static void Keep(string name, string shaderName, bool transparent = false, params string[] keywords)
    {
        Shader shader = Shader.Find(shaderName);
        if (shader == null) throw new Exception("Shader not found: " + shaderName);
        var mat = new Material(shader);
        if (transparent) SetTransparent(mat);
        var on = new HashSet<string>(keywords);
        if (on.Contains("_EMISSION"))
        {
            mat.SetColor("_EmissionColor", Color.white);
            mat.globalIlluminationFlags = MaterialGlobalIlluminationFlags.RealtimeIndirectEmission;
        }
        if (on.Contains("_NORMALMAP")) mat.SetTexture("_BumpMap", Resources.Load<Texture2D>("Hands/Skin_normal"));
        if (on.Contains("_METALLICSPECGLOSSMAP")) mat.SetTexture("_MetallicGlossMap", Resources.Load<Texture2D>("Hands/Skin_gloss"));
        foreach (string k in keywords) mat.EnableKeyword(k);
        AssetDatabase.CreateAsset(mat, KeepFolder + "/" + name + ".mat");
    }

    // Same settings as HeldObjects.SetTransparent, which editor scripts cannot reach (internal).
    static void SetTransparent(Material mat)
    {
        mat.SetFloat("_Surface", 1f);
        mat.SetFloat("_ZWrite", 0f);
        mat.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
        mat.SetOverrideTag("RenderType", "Transparent");
        mat.renderQueue = (int)UnityEngine.Rendering.RenderQueue.Transparent;
    }
}
