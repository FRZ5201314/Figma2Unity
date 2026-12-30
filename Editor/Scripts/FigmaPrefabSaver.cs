using System;
using UnityEditor;
using UnityEngine;
using static FigmaUiImporter.Editor.FigmaLocalization;

namespace FigmaUiImporter.Editor
{
    internal sealed class FigmaPrefabSaver
    {
        public string SavePrefab(FigmaImportSettings settings, FigmaNodeInfo selectedRoot, GameObject rootObject)
        {
            if (settings == null)
            {
                throw new ArgumentNullException("settings");
            }

            if (!settings.SavePrefab)
            {
                return string.Empty;
            }

            if (selectedRoot == null)
            {
                throw new ArgumentNullException("selectedRoot");
            }

            if (rootObject == null)
            {
                throw new ArgumentNullException("rootObject");
            }

            string prefabFolder = string.IsNullOrWhiteSpace(settings.PrefabFolder)
                ? "Assets/FigmaImports/Prefabs"
                : FigmaPathUtility.NormalizeAssetFolder(settings.PrefabFolder);
            FigmaPathUtility.EnsureAssetFolder(prefabFolder);

            string prefabPath = FigmaPathUtility.BuildPrefabAssetPath(
                prefabFolder,
                selectedRoot.Name,
                selectedRoot.Id,
                settings.PrefabOnly);
            if (!settings.OverwriteExisting)
            {
                prefabPath = AssetDatabase.GenerateUniqueAssetPath(prefabPath);
            }
            else
            {
                // 保存前再次确认目标，防止导入期间同名资源发生变化。
                FigmaImportProtection.CheckPrefab(prefabPath);
            }

            GameObject prefab = settings.PrefabOnly
                ? PrefabUtility.SaveAsPrefabAsset(rootObject, prefabPath)
                : PrefabUtility.SaveAsPrefabAssetAndConnect(rootObject, prefabPath, InteractionMode.UserAction);
            if (prefab == null)
            {
                throw new InvalidOperationException(F("保存 Prefab 失败：{0}", "Failed to save Prefab: {0}", prefabPath));
            }

            AssetDatabase.Refresh();
            return prefabPath;
        }
    }
}
