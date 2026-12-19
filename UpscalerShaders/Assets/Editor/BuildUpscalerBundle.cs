// Builds UserData/BeatFramer/upscaler.bundle (SGSR1 Built-in RP shader) for Beat Saber 1.44.1 (Windows D3D11).
// Menu: BeatFramer > Build upscaler bundle (1.44.1). Output: <project>/Build/upscaler.bundle
// Batch: Unity -batchmode -quit -nographics -projectPath <dir> -executeMethod BuildUpscalerBundle.BuildBuiltIn -logFile build.log
//
// Configures D3D11-only graphics API, Built-in Render Pipeline (no SRP), and OpenXR Single-Pass Instanced
// so STEREO_INSTANCING_ON shader variants are compiled into the AssetBundle.
using System.IO;
using UnityEditor;
using UnityEditor.XR.Management;
using UnityEditor.XR.Management.Metadata;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.XR.Management;
using UnityEngine.XR.OpenXR;

public static class BuildUpscalerBundle
{
    private const string OpenXrLoader = "UnityEngine.XR.OpenXR.OpenXRLoader";

    [MenuItem("BeatFramer/Build upscaler bundle (1.44.1)")]
    public static void BuildBuiltIn()
    {
        ConfigurePlayer();

        var outDir = Path.Combine(Directory.GetParent(Application.dataPath).FullName, "Build");
        Directory.CreateDirectory(outDir);

        var build = new AssetBundleBuild
        {
            assetBundleName = "upscaler.bundle",
            assetNames = new[] { "Assets/BeatFramer/BeatFramerSGSR1BuiltIn.shader" },
        };

        var manifest = BuildPipeline.BuildAssetBundles(
            outDir,
            new[] { build },
            BuildAssetBundleOptions.ChunkBasedCompression | BuildAssetBundleOptions.StrictMode | BuildAssetBundleOptions.ForceRebuildAssetBundle,
            BuildTarget.StandaloneWindows64);

        if (manifest == null)
        {
            Debug.LogError("[BeatFramer] Built-in upscaler bundle build failed; see log for details.");
            if (Application.isBatchMode) EditorApplication.Exit(1);
            return;
        }
        Debug.Log($"[BeatFramer] Built {Path.Combine(outDir, "upscaler.bundle")}");
    }

    private static void ConfigurePlayer()
    {
        PlayerSettings.SetUseDefaultGraphicsAPIs(BuildTarget.StandaloneWindows64, false);
        PlayerSettings.SetGraphicsAPIs(BuildTarget.StandaloneWindows64, new[] { GraphicsDeviceType.Direct3D11 });

        GraphicsSettings.defaultRenderPipeline = null;
        for (int i = 0; i < QualitySettings.names.Length; i++)
        {
            QualitySettings.SetQualityLevel(i, false);
            QualitySettings.renderPipeline = null;
        }

        const BuildTargetGroup group = BuildTargetGroup.Standalone;
        EditorBuildSettings.TryGetConfigObject(XRGeneralSettings.k_SettingsKey, out XRGeneralSettingsPerBuildTarget perTarget);
        if (perTarget == null)
        {
            Directory.CreateDirectory("Assets/XR");
            perTarget = ScriptableObject.CreateInstance<XRGeneralSettingsPerBuildTarget>();
            AssetDatabase.CreateAsset(perTarget, "Assets/XR/XRGeneralSettingsPerBuildTarget.asset");
            EditorBuildSettings.AddConfigObject(XRGeneralSettings.k_SettingsKey, perTarget, true);
        }
        if (!perTarget.HasSettingsForBuildTarget(group)) perTarget.CreateDefaultSettingsForBuildTarget(group);
        if (!perTarget.HasManagerSettingsForBuildTarget(group)) perTarget.CreateDefaultManagerSettingsForBuildTarget(group);

        var manager = perTarget.SettingsForBuildTarget(group).Manager;
        if (!XRPackageMetadataStore.IsLoaderAssigned(OpenXrLoader, group))
            XRPackageMetadataStore.AssignLoader(manager, OpenXrLoader, group);

        var openXr = OpenXRSettings.GetSettingsForBuildTargetGroup(group);
        if (openXr == null)
        {
            Debug.LogError("[BeatFramer] No OpenXR settings for Standalone; stereo variants may be missing.");
        }
        else
        {
            openXr.renderMode = OpenXRSettings.RenderMode.SinglePassInstanced;
            EditorUtility.SetDirty(openXr);
        }
        EditorUtility.SetDirty(perTarget);
        AssetDatabase.SaveAssets();
    }
}
