using System.IO;
using UnityEditor;

public static class BuildBundles
{
    [MenuItem("Assets/Build AssetBundles")]
    static void Build()
    {
        Directory.CreateDirectory("AssetBundles");
        BuildPipeline.BuildAssetBundles("AssetBundles",
            BuildAssetBundleOptions.None, BuildTarget.StandaloneWindows64);
    }
}