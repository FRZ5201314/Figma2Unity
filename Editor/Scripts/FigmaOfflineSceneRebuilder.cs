using System;
using System.Collections.Generic;
using UnityEngine;
using static FigmaUiImporter.Editor.FigmaLocalization;

namespace FigmaUiImporter.Editor
{
    internal sealed class FigmaOfflineSceneRebuilder
    {
        private readonly FigmaImportManifestService _manifestService = new FigmaImportManifestService();
        private readonly UnitySpriteAssetImporter _spriteImporter = new UnitySpriteAssetImporter();
        private readonly FigmaGeneratedAssetService _generatedAssetService = new FigmaGeneratedAssetService();
        private readonly FigmaSceneBuilder _sceneBuilder = new FigmaSceneBuilder();
        private readonly FigmaImportDiagnosticService _diagnosticService = new FigmaImportDiagnosticService();
        private readonly FigmaPrefabSaver _prefabSaver = new FigmaPrefabSaver();

        public FigmaImportResult Rebuild(
            FigmaImportSettings settings,
            string manifestPath,
            IProgress<FigmaImportProgress> progress, FigmaPrefabMerge merge = null)
        {
            if (settings == null)
            {
                throw new ArgumentNullException("settings");
            }

            progress.Report(new FigmaImportProgress(L("读取 manifest...", "Reading manifest..."), 0.12f));
            FigmaManifestRebuildData data = _manifestService.LoadForRebuild(manifestPath);
            if (data.RootNode == null || !data.RootNode.HasUsableBounds)
            {
                throw new InvalidOperationException(L("manifest 中的根节点尺寸无效，无法重建场景。", "The root size in the manifest is invalid; the scene cannot be rebuilt."));
            }

            // 清单重建也会重写诊断文件，需在更新字体映射和导入贴图前检查。
            if (merge == null)
                FigmaImportProtection.CheckTargets(settings, data.OutputFolder, data.RootNode.Name, data.RootNode.Id, false);
            settings.FileKey = data.FileKey;
            settings.ImageScale = data.ImageScale;
            settings.OutputFolder = data.OutputFolder;
            // 从已校验的清单解析实际库，离线重建不会因后来新建了同名目录而改用其他资源。
            var sharedSprite = FigmaSharedAssets.IsSprite(data.ReferenceAssetPath) ? data.ReferenceAssetPath
                : data.Layers.Find(l => FigmaSharedAssets.IsSprite(l.AssetPath))?.AssetPath;
            if (!string.IsNullOrEmpty(sharedSprite))
                settings.SharedFolder = sharedSprite.Substring(0, sharedSprite.LastIndexOf("/Sprites/", StringComparison.Ordinal));

            var fontMappingResult = new FontMappingUpdateResult();
            if (settings.PrefabOnly)
            {
                // 试导入可以使用现有映射，但不能创建映射或追加字体条目。
                settings.FontMapping = UnityEditor.AssetDatabase.LoadAssetAtPath<FigmaFontMappingAsset>(
                    FigmaFontMappingService.GlobalMappingAssetPath);
            }
            else
            {
                progress.Report(new FigmaImportProgress(L("更新全局字体映射...", "Updating global font mapping..."), 0.24f));
                FigmaFontMappingAsset fontMapping = FigmaFontMappingService.EnsureSettingsUseGlobalMapping(settings);
                fontMappingResult = FigmaFontMappingService.UpdateFromLayers(fontMapping, data.Layers);
            }

            progress.Report(new FigmaImportProgress(L("导入 Sprite 资源...", "Importing Sprite assets..."), 0.38f));
            string referenceAssetPath = settings.CreateReference ? data.ReferenceAssetPath : string.Empty;
            List<string> spritePaths = new List<string>();
            if (!string.IsNullOrEmpty(data.ReferenceAssetPath) && (settings.CreateReference || !string.IsNullOrEmpty(settings.SharedFolder)))
            {
                spritePaths.Add(data.ReferenceAssetPath);
            }

            for (int i = 0; i < data.Layers.Count; i++)
            {
                if (!string.IsNullOrEmpty(data.Layers[i].StateAssetPath))
                    spritePaths.Add(data.Layers[i].StateAssetPath);
                if (!string.IsNullOrEmpty(data.Layers[i].AssetPath))
                {
                    spritePaths.Add(data.Layers[i].AssetPath);
                }
            }

            _spriteImporter.ImportSprites(spritePaths, settings.CompressionMode);

            progress.Report(new FigmaImportProgress(
                L("生成背景模糊资源...", "Generating background blur assets..."),
                0.72f));
            System.Collections.Generic.Dictionary<string, FigmaGeneratedBlurAssets> blurAssets = null;
            // 实时采样直接读取当前画面，透明弹窗即使没有根背景切图也能工作。
            if (settings.BackgroundBlurMode != FigmaBackgroundBlurMode.None &&
                !FigmaLayerComposition.UseLive(settings))
            {
                blurAssets = _generatedAssetService.Generate(settings, data, data.Layers);
            }

            progress.Report(new FigmaImportProgress(L("生成场景对象...", "Building scene objects..."), 0.78f));
            GameObject rootObject = _sceneBuilder.BuildSceneObjects(
                settings,
                data.RootNode,
                referenceAssetPath,
                data.Layers,
                data.ReferenceGeometry,
                blurAssets);

            string prefabPath = string.Empty;
            if (settings.SavePrefab)
            {
                progress.Report(new FigmaImportProgress(L("保存 Prefab...", "Saving Prefab..."), 0.88f));
                // 更新时把预览树当成取值来源，原 Prefab 的业务组件和事件不参与复制。
                prefabPath = merge != null ? merge.Apply(rootObject, data.Layers) : _prefabSaver.SavePrefab(settings, data.RootNode, rootObject);
            }

            progress.Report(new FigmaImportProgress(L("保存导入诊断报告...", "Saving diagnostics..."), 0.92f));
            string diagnosticReportPath = _diagnosticService.SaveOfflineReport(settings, data);

            progress.Report(new FigmaImportProgress(L("离线重建完成。", "Offline rebuild complete."), 1f));
            return new FigmaImportResult
            {
                OutputFolder = data.OutputFolder,
                ManifestPath = data.ManifestPath,
                DiagnosticReportPath = diagnosticReportPath,
                PrefabPath = prefabPath,
                FontMappingPath = fontMappingResult.MappingAssetPath,
                FontMappingTextStyleCount = fontMappingResult.TextStyleCount,
                FontMappingAddedEntries = fontMappingResult.AddedEntries,
                FontMappingUpdatedEntries = fontMappingResult.UpdatedEntries,
                RootObject = rootObject,
                LayerCount = data.Layers.Count
            };
        }
    }
}
