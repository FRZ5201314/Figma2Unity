using System;
using System.IO;
using UnityEditor;
using UnityEngine;
using UnityEngine.UI;
using static FigmaUiImporter.Editor.FigmaLocalization;

namespace FigmaUiImporter.Editor
{
    /// <summary>普通导入不能代替受保护的增量同步。写文件前核对目录，也要核对独立的场景和 Prefab 目标。</summary>
    internal static class FigmaImportProtection
    {
        private static void Block(string target)
        {
            throw new InvalidOperationException(F(
                "目标由 AI Bridge 管理，不能直接覆盖：{0}。请使用受保护的同步，或更换输出目录、Prefab 目录和场景目标。",
                "AI Bridge manages this target: {0}. Use protected sync or separate output, Prefab and scene targets.", target));
        }

        private static bool HasBaseline(string folder) =>
            File.Exists(folder + "/sync.json") || File.Exists(folder + "/sync.json.meta");

        // 目录可以不同，旧场景根和 Prefab 仍可能通过绑定或纯参考图指向原库。
        private static void CheckObject(GameObject root, string target)
        {
            foreach (var binding in root.GetComponentsInChildren<FigmaLayerBinding>(true))
            {
                if (FigmaSharedAssets.IsSprite(binding.AssetPath) ||
                    !string.IsNullOrEmpty(binding.ManifestPath) && HasBaseline(Path.GetDirectoryName(binding.ManifestPath)))
                    Block(target);
            }
            var reference = root.transform.Find("Reference/DesignReference");
            var graphic = reference ? reference.GetComponent<Graphic>() : null;
            if (graphic && graphic.mainTexture && FigmaSharedAssets.IsSprite(AssetDatabase.GetAssetPath(graphic.mainTexture)))
                Block(target);
        }

        internal static void CheckScene(Canvas canvas, string name)
        {
            if (!canvas) return;
            foreach (Transform child in canvas.transform)
                if (child.name == name) CheckObject(child.gameObject, name);
        }

        internal static void CheckPrefab(string path)
        {
            if (!File.Exists(path)) return;
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(path);
            if (!prefab) throw new InvalidOperationException(F("无法核对已有 Prefab：{0}", "Cannot inspect existing Prefab: {0}", path));
            CheckObject(prefab, path);
            // 即使用户已经移除了所有生成图层，基线记录的目标也不能被同名页面接管。
            foreach (var folder in FigmaPrefabSync.FindFolders(path)) Block(folder);
        }

        internal static void CheckTargets(FigmaImportSettings settings, string folder, string name, string id,
            bool replacingManifest = true)
        {
            if (HasBaseline(folder)) Block(folder);
            if (!settings.OverwriteExisting) return;
            // 无 Prefab 的桥接导入也可能只有共享清单，没有同步基线。
            string manifest = folder + "/manifest.json";
            if (replacingManifest && File.Exists(manifest) && FigmaImportManifestService.UsesSharedImages(File.ReadAllText(manifest)))
                Block(manifest);
            if (!settings.PrefabOnly)
                CheckScene(FigmaSceneBuilder.FindCanvas(settings.TargetCanvas), FigmaPathUtility.BuildSceneRootName(name, id));
            if (settings.SavePrefab)
                CheckPrefab(FigmaPathUtility.BuildPrefabAssetPath(settings.PrefabFolder, name, id, settings.PrefabOnly));
        }
    }
}
