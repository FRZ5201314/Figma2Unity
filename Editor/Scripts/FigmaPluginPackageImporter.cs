using System;
using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEngine;
using static FigmaUiImporter.Editor.FigmaLocalization;

namespace FigmaUiImporter.Editor
{
    internal sealed partial class FigmaPluginPackageImporter
    {
        private const int MinimumSupportedSchemaVersion = 1;
        private const int SupportedSchemaVersion = 2;

        /// <summary>批量预检时额外解码图片，避免到写盘阶段才发现 Base64 损坏。</summary>
        public FigmaPluginPackageInfo ReadPackageInfo(string packagePath, bool checkImages = false, bool verifyFonts = false,
            FigmaImportSettings settings = null, Dictionary<string, string> reservedNames = null)
        {
            FigmaPluginPackageDto package = LoadPackage(packagePath, out var packageHash);
            ValidatePackage(package);
            ValidateAssetReferences(package);
            CheckComposition(package.manifest, settings);
            var info = BuildPackageInfo(packagePath, package);
            info.PackageHash = packageHash;
            if (checkImages)
            {
                if (settings != null)
                    settings.SharedFolder = FigmaSharedAssets.ImportFolder(
                        FigmaPathUtility.NormalizeAssetFolder(settings.OutputFolder), info.FileKey, info.SelectedNodeId);
                var opaque = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (FigmaPluginAssetDto asset in package.assets)
                {
                    if (asset == null)
                    {
                        continue;
                    }

                    CheckPng(asset, info, opaque);
                }
                InspectLayers(package.manifest, info, opaque, verifyFonts);
                Fingerprint(package, info, settings, reservedNames);
            }
            return info;
        }

        // 未被清单引用的附件不写入共享库，避免产生无人使用且未经导入配置的纹理。
        private static HashSet<string> Referenced(ManifestDto manifest)
        {
            var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (!string.IsNullOrEmpty(manifest.referenceImage)) paths.Add(NormalizePackageRelativePath(manifest.referenceImage));
            if (manifest.layers != null)
                foreach (var layer in manifest.layers)
                {
                    if (layer == null) continue;
                    paths.Add(NormalizePackageRelativePath(layer.image));
                    if (!string.IsNullOrEmpty(layer.ui?.stateImage)) paths.Add(NormalizePackageRelativePath(layer.ui.stateImage));
                }
            return paths;
        }

        // 只对预检的内存副本归一化。时间戳、包路径和资源枚举顺序不参与比较。
        private static void Fingerprint(FigmaPluginPackageDto package, FigmaPluginPackageInfo info, FigmaImportSettings settings,
            Dictionary<string, string> reservedNames)
        {
            var images = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var names = new Dictionary<string, string>();
            reservedNames = reservedNames ?? new Dictionary<string, string>();
            var used = Referenced(package.manifest);
            foreach (var asset in package.assets)
            {
                if (asset == null || !used.Contains(NormalizePackageRelativePath(asset.path))) continue;
                var bytes = DecodeImage(asset, asset.path);
                var hash = FigmaSharedAssets.Hash(bytes);
                images.Add(NormalizePackageRelativePath(asset.path), hash);
                if (settings == null || names.ContainsKey(hash)) continue;
                // 同批尚未落盘的图片也要占位，保证预览和正式构建选择同一文件名。
                string key = FigmaSharedAssets.SpriteName(settings.SharedFolder, settings.CompressionMode, hash, reservedNames);
                reservedNames[settings.SharedFolder + "/" + key] = hash;
                names.Add(hash, key);
                info.Sprites.Add(key);
                string path = settings.SharedFolder + "/Sprites/" + key;
                if (File.Exists(path)) FigmaSharedAssets.VerifyStamp(path + ".meta");
                if (settings.PrefabOnly) info.PreviewImages[path] = bytes;
            }
            if (settings != null)
            {
                foreach (string fontPath in info.FontSources)
                {
                    var font = AssetDatabase.LoadAssetAtPath<TMPro.TMP_FontAsset>(fontPath);
                    if (font && font.atlasPopulationMode == TMPro.AtlasPopulationMode.Dynamic)
                    {
                        FigmaVerifiedFonts.CopyPath(settings.SharedFolder + "/Fonts", fontPath, out _);
                    }
                }
            }
            var manifest = package.manifest;
            manifest.importedAt = "";
            manifest.fileKey = info.FileKey;
            manifest.imageScale = info.ImageScale;
            if (!string.IsNullOrEmpty(manifest.referenceImage))
                manifest.referenceImage = images[NormalizePackageRelativePath(manifest.referenceImage)];
            var ids = new HashSet<string>();
            if (manifest.layers != null)
            {
                foreach (var layer in manifest.layers)
                {
                    if (layer == null) continue;
                    if (string.IsNullOrWhiteSpace(layer.nodeId) || !ids.Add(layer.nodeId))
                        throw new InvalidDataException("Missing or duplicate layer id: " + layer.nodeId);
                    layer.image = images[NormalizePackageRelativePath(layer.image)];
                    if (!string.IsNullOrEmpty(layer.ui?.stateImage))
                        layer.ui.stateImage = images[NormalizePackageRelativePath(layer.ui.stateImage)];
                    if (settings != null && settings.SavePrefab && layer.ui != null && layer.ui.shared)
                    {
                        info.SharedLayers.Add(layer.nodeId);
                        string Sprite(string hash) => string.IsNullOrEmpty(hash) ? "" : names[hash];
                        FigmaControlBuilder.ComponentPath(settings, info.FileKey, layer.ui,
                            Sprite(layer.image), Sprite(layer.ui.stateImage), out _);
                    }
                    info.HasGroups |= !string.IsNullOrEmpty(layer.maskType) || layer.compositeGroups != null && layer.compositeGroups.Length > 0;
                    info.Fingerprints.Add(new FigmaSyncEntry(layer.nodeId, DesignFingerprint(layer)));
                }
            }
            info.SourceHash = DesignFingerprint(manifest);
            // 复用已校验的包内容构建预检清单，保持原有输入摘要与 v1 兼容。
            if (settings != null && settings.PrefabOnly)
            {
                string Token(string hash) => string.IsNullOrEmpty(hash) ? "" :
                    FigmaSharedAssets.Prefix + names[hash];
                manifest.referenceImage = Token(manifest.referenceImage);
                if (manifest.layers != null)
                    foreach (var layer in manifest.layers)
                    {
                        if (layer == null) continue;
                        layer.image = Token(layer.image);
                        if (layer.ui != null) layer.ui.stateImage = Token(layer.ui.stateImage);
                    }
                info.PreviewManifest = JsonUtility.ToJson(manifest);
            }
        }

        // 逐张解码，预检不写临时 Asset。透明容器和全屏底图只告警，保留原始状态。
        private static void CheckPng(FigmaPluginAssetDto asset, FigmaPluginPackageInfo info, HashSet<string> opaque)
        {
            byte[] data = DecodeImage(asset, asset.path);
            if (data.Length < 33 || data[0] != 0x89 || data[1] != 0x50 || data[2] != 0x4e || data[3] != 0x47
                || data[4] != 13 || data[5] != 10 || data[6] != 26 || data[7] != 10)
            {
                throw new InvalidOperationException(F("PNG 文件头无效：{0}", "Invalid PNG header: {0}", asset.path));
            }
            var texture = new Texture2D(2, 2, TextureFormat.RGBA32, false);
            try
            {
                if (!ImageConversion.LoadImage(texture, data, false))
                {
                    throw new InvalidOperationException(F("PNG 解码失败：{0}", "PNG decoding failed: {0}", asset.path));
                }
                info.DecodedImageCount++;
                bool clear = true, solid = true;
                foreach (Color32 pixel in texture.GetPixels32())
                {
                    clear &= pixel.a == 0;
                    solid &= pixel.a == 255;
                    if (!clear && !solid) break;
                }
                if (clear) info.TransparentImages.Add(asset.path);
                if (solid) opaque.Add(NormalizePackageRelativePath(asset.path));
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(texture);
            }
        }

        private static void InspectLayers(ManifestDto manifest, FigmaPluginPackageInfo info, HashSet<string> opaque, bool verifyFonts)
        {
            if (manifest.layers == null) return;
            var mapping = AssetDatabase.LoadAssetAtPath<FigmaFontMappingAsset>(FigmaFontMappingService.GlobalMappingAssetPath);
            var root = manifest.rootBounds;
            var verifier = verifyFonts ? new FigmaVerifiedFonts(mapping) : null;
            foreach (var layer in manifest.layers)
            {
                if (layer == null) continue;
                var b = layer.exportBoundsExact && layer.exportBounds != null ? layer.exportBounds : layer.bounds;
                if (b.x <= root.x && b.y <= root.y && b.x + b.width >= root.x + root.width
                    && b.y + b.height >= root.y + root.height && opaque.Contains(NormalizePackageRelativePath(layer.image)))
                {
                    info.OpaqueBackgrounds.Add(layer.image);
                }
                if (!string.Equals(layer.type, "TEXT", StringComparison.OrdinalIgnoreCase)) continue;
                info.TextLayerCount++;
                if (layer.text == null) continue;
                var style = new FigmaTextStyleInfo
                {
                    Characters = layer.text.characters, FontSize = layer.text.fontSize,
                    HasMixedStyles = layer.text.hasMixedStyles, HasUnsupportedVisuals = layer.text.hasUnsupportedVisuals,
                    FontFamily = layer.text.fontFamily, FontStyleName = layer.text.fontStyleName,
                    FontPostScriptName = layer.text.fontPostScriptName, FontWeight = layer.text.fontWeight
                };
                if (!string.IsNullOrEmpty(layer.ui?.bindingKey) && verifier == null)
                    throw new InvalidOperationException("Dynamic text requires Verified mode: " + layer.ui.bindingKey);
                if (verifier != null)
                {
                    var candidate = verifier.Resolve(style, null, out var decision, layer.ui);
                    if (candidate != null)
                    {
                        string fontPath = AssetDatabase.GetAssetPath(candidate);
                        if (!info.FontSources.Contains(fontPath)) info.FontSources.Add(fontPath);
                    }
                    info.FontChecks.Add(layer.nodeId + " " + decision);
                }
                // 项目默认字体不代表设计字体已映射。
                bool matched = false;
                if (mapping != null && mapping.Entries != null)
                    FigmaTmpFontUtility.ResolveFont(null, style, mapping, out _, out matched);
                string label = (style.FontFamily + " " + style.FontStyleName).Trim();
                if (string.IsNullOrEmpty(label)) label = string.IsNullOrEmpty(style.FontPostScriptName) ? "(unknown)" : style.FontPostScriptName;
                if (!matched && !info.UnmappedFonts.Contains(label)) info.UnmappedFonts.Add(label);
            }
        }

        public string ImportPackage(
            string packagePath,
            FigmaImportSettings settings,
            IProgress<FigmaImportProgress> progress, string expectedHash = null, FigmaPrefabMerge merge = null)
        {
            if (settings == null)
            {
                throw new ArgumentNullException("settings");
            }

            if (string.IsNullOrWhiteSpace(packagePath) || !File.Exists(packagePath))
            {
                throw new FileNotFoundException(F("未找到 Figma 插件导出包：{0}", "Figma plugin package not found: {0}", packagePath));
            }

            progress.Report(new FigmaImportProgress(L("读取 Figma 插件包...", "Reading Figma plugin package..."), 0.06f));
            FigmaPluginPackageDto package = LoadPackage(packagePath, out var packageHash);
            if (!string.IsNullOrEmpty(expectedHash) && expectedHash != packageHash)
                throw new InvalidDataException("Package changed after preflight. Run preflight again.");
            ValidatePackage(package);
            ValidateAssetReferences(package);
            CheckComposition(package.manifest, settings);

            string fileKey = ResolveFileKey(package);

            package.manifest.fileKey = fileKey;
            package.manifest.imageScale = ResolveImageScale(package);
            package.manifest.importedAt = DateTime.UtcNow.ToString("o");

            string outputFolder = FigmaPathUtility.BuildImportFolder(
                settings.OutputFolder,
                fileKey,
                package.manifest.selectedNodeId);
            // 仅放行已经通过三方预检的更新，普通覆盖勾选框不能跳过归属检查。
            if (merge == null)
                FigmaImportProtection.CheckTargets(settings, outputFolder, package.manifest.selectedNodeName, package.manifest.selectedNodeId);
            if (!settings.OverwriteExisting && FigmaPathUtility.AssetFolderHasContents(outputFolder))
            {
                throw new InvalidOperationException(F("输出目录已存在导入内容：{0}。请勾选“覆盖同名场景根节点 / Prefab”，或更换输出资源目录后再导入。", "The output folder already contains imported content: {0}. Enable \"Overwrite scene root / Prefab\" or choose another output folder.", outputFolder));
            }

            FigmaPathUtility.EnsureAssetFolder(outputFolder);

            progress.Report(new FigmaImportProgress(L("写入插件包图片资源...", "Writing package image assets..."), 0.22f));
            if (string.IsNullOrEmpty(settings.SharedFolder)) WriteAssets(package.assets, outputFolder);
            else WriteShared(package, settings);

            progress.Report(new FigmaImportProgress(L("写入 manifest...", "Writing manifest..."), 0.32f));
            string manifestPath = FigmaPathUtility.CombineAssetPath(outputFolder, "manifest.json");
            string manifestFullPath = FigmaPathUtility.ToFullPath(manifestPath);
            string manifestDirectory = Path.GetDirectoryName(manifestFullPath);
            if (!Directory.Exists(manifestDirectory))
            {
                Directory.CreateDirectory(manifestDirectory);
            }

            File.WriteAllText(manifestFullPath, JsonUtility.ToJson(package.manifest, true));
            AssetDatabase.Refresh();
            return manifestPath;
        }

        private static FigmaPluginPackageDto LoadPackage(string packagePath, out string hash)
        {
            if (string.IsNullOrWhiteSpace(packagePath) || !File.Exists(packagePath))
            {
                throw new FileNotFoundException(F("未找到 Figma 插件导出包：{0}", "Figma plugin package not found: {0}", packagePath));
            }

            string json = File.ReadAllText(packagePath);
            hash = FigmaSharedAssets.Key(json);
            if (string.IsNullOrWhiteSpace(json))
            {
                throw new InvalidOperationException(L("Figma 插件包为空，无法导入。", "The Figma plugin package is empty and cannot be imported."));
            }

            try
            {
                return ParsePackage(json);
            }
            catch (InvalidDataException)
            {
                throw;
            }
            catch (Exception exception)
            {
                throw new InvalidOperationException(L("Figma 设计包 JSON 无法解析，请选择 .figdesign.json 或 .figma2unity.json 文件。", "The Figma plugin package JSON could not be parsed. Select a .figdesign.json or .figma2unity.json file."), exception);
            }
        }

        private static void CheckComposition(ManifestDto manifest, FigmaImportSettings settings)
        {
            if (settings == null || manifest.layers == null ||
                !manifest.layers.Exists(l => !string.IsNullOrEmpty(l?.maskType) || l?.compositeGroups != null && l.compositeGroups.Length > 0)) return;
            if (settings.BackgroundBlurMode != FigmaBackgroundBlurMode.None && !FigmaLayerComposition.UseLive(settings) &&
                manifest.layers.Exists(l => l?.backgroundBlur != null && l.backgroundBlur.radius > 0))
                throw new InvalidDataException("Nested glass requires Dynamic on a supported pipeline, or None.");
        }

        private static void ValidatePackage(FigmaPluginPackageDto package)
        {
            if (package == null)
            {
                throw new InvalidOperationException(L("Figma 插件包内容无效，无法解析 JSON。", "The Figma plugin package is invalid; JSON parsing failed."));
            }

            if (package.schemaVersion < MinimumSupportedSchemaVersion
                || package.schemaVersion > SupportedSchemaVersion)
            {
                throw new InvalidOperationException(
                    F("不支持的 Figma 插件包版本：{0}。当前支持版本：{1}-{2}。", "Unsupported Figma plugin package version: {0}. Supported versions: {1}-{2}.", package.schemaVersion, MinimumSupportedSchemaVersion, SupportedSchemaVersion));
            }

            if (package.manifest == null)
            {
                throw new InvalidOperationException(L("Figma 插件包缺少 manifest。", "The Figma plugin package is missing its manifest."));
            }

            if (string.IsNullOrWhiteSpace(package.manifest.selectedNodeId))
            {
                throw new InvalidOperationException(L("Figma 插件包 manifest 缺少 selectedNodeId。", "The Figma plugin package manifest is missing selectedNodeId."));
            }

            if (package.manifest.rootBounds == null
                || package.manifest.rootBounds.width <= 0.01f
                || package.manifest.rootBounds.height <= 0.01f)
            {
                throw new InvalidOperationException(L("Figma 插件包 manifest 中的根节点尺寸无效。", "The Figma plugin package manifest has an invalid root size."));
            }

            if (package.assets == null || package.assets.Count == 0)
            {
                throw new InvalidOperationException(L("Figma 插件包没有包含任何图片资源。", "The Figma plugin package contains no image assets."));
            }

            if (package.manifest.layers != null)
            {
                for (int i = 0; i < package.manifest.layers.Count; i++)
                {
                    LayerDto layer = package.manifest.layers[i];
                    if (layer == null)
                    {
                        continue;
                    }

                    if (string.IsNullOrWhiteSpace(layer.image))
                    {
                        throw new InvalidOperationException(F("Figma 插件包 manifest 中的图层缺少 image：{0}", "Figma plugin package layer is missing its image: {0}", GetLayerLabel(layer)));
                    }

                    if (layer.bounds == null || layer.bounds.width <= 0.01f || layer.bounds.height <= 0.01f)
                    {
                        throw new InvalidOperationException(F("Figma 插件包 manifest 中的图层尺寸无效：{0}", "Figma plugin package layer has an invalid size: {0}", GetLayerLabel(layer)));
                    }
                }
            }
        }

        private static void ValidateAssetReferences(FigmaPluginPackageDto package)
        {
            HashSet<string> assetPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < package.assets.Count; i++)
            {
                FigmaPluginAssetDto asset = package.assets[i];
                if (asset == null)
                {
                    continue;
                }

                string relativePath = NormalizePackageRelativePath(asset.path);
                if (string.IsNullOrWhiteSpace(asset.dataBase64))
                {
                    throw new InvalidOperationException(F("插件包图片缺少 base64 数据：{0}", "Package image is missing base64 data: {0}", relativePath));
                }

                if (!assetPaths.Add(relativePath))
                    throw new InvalidOperationException("Duplicate package asset " + relativePath);
            }

            if (!string.IsNullOrWhiteSpace(package.manifest.referenceImage))
            {
                string referencePath = NormalizePackageRelativePath(package.manifest.referenceImage);
                if (!assetPaths.Contains(referencePath))
                {
                    throw new InvalidOperationException(F("Figma 插件包 manifest 引用的参考图资源不存在：{0}", "The reference image referenced by the Figma plugin package manifest does not exist: {0}", referencePath));
                }
            }

            if (package.manifest.layers == null)
            {
                return;
            }

            var controls = new Dictionary<string, FigmaLayerUi>();
            var selected = new HashSet<string>();
            var keys = new Dictionary<string, string>();
            foreach (LayerDto layer in package.manifest.layers)
            {
                if (layer == null) continue;
                if (package.manifest.responsive)
                {
                    FigmaResponsive.Validate(layer.anchorX);
                    FigmaResponsive.Validate(layer.anchorY);
                }
                if (!string.IsNullOrEmpty(layer.ui?.role))
                {
                    if (package.manifest.recipeVersion != 1) throw new InvalidOperationException("Unsupported UI recipe.");
                    layer.ui.Validate();
                    var ui = layer.ui;
                    if (string.IsNullOrEmpty(layer.nodeId) || controls.ContainsKey(layer.nodeId)
                        || !string.IsNullOrEmpty(ui.parentId) && (!controls.TryGetValue(ui.parentId, out var panel) ||
                            (panel.role != "Image" && panel.role != "Button") || panel.shared || !string.IsNullOrEmpty(panel.sourceId))
                        || !string.IsNullOrEmpty(ui.followSlider) && (!controls.TryGetValue(ui.followSlider, out var slider) ||
                            slider.role != "Slider" || !string.IsNullOrEmpty(ui.parentId))
                        || ui.selected && !string.IsNullOrEmpty(ui.group) && !selected.Add(ui.group)
                        || layer.type == "TEXT" && ui.role != "Image")
                        throw new InvalidOperationException("Invalid control hierarchy or selection: " + layer.nodeId);
                    if (!string.IsNullOrEmpty(ui.bindingKey))
                    {
                        if (keys.ContainsKey(ui.bindingKey) || (layer.type != "TEXT" || layer.text == null) &&
                            (!string.IsNullOrEmpty(ui.percentOf) || !string.IsNullOrEmpty(ui.fallbackFontGuid)))
                            throw new InvalidOperationException("Invalid or duplicate binding: " + ui.bindingKey);
                        keys.Add(ui.bindingKey, ui.role);
                    }
                    controls.Add(layer.nodeId, ui);
                    if (!string.IsNullOrEmpty(layer.ui.stateImage) && (!layer.ui.stateImage.StartsWith("states/", StringComparison.Ordinal)
                        || !assetPaths.Contains(NormalizePackageRelativePath(layer.ui.stateImage))))
                        throw new InvalidOperationException("Missing state image: " + layer.ui.stateImage);
                }
                string layerPath = NormalizePackageRelativePath(layer.image);
                if (!assetPaths.Contains(layerPath))
                {
                    throw new InvalidOperationException(F("Figma 插件包 manifest 引用的切图资源不存在：{0}（{1}）", "The slice asset referenced by the Figma plugin package manifest does not exist: {0} ({1})", layerPath, GetLayerLabel(layer)));
                }
            }
            foreach (var ui in controls.Values)
                if (!string.IsNullOrEmpty(ui.percentOf) && (!keys.TryGetValue(ui.percentOf, out var role) || role != "Slider"))
                    throw new InvalidOperationException("Missing Slider binding: " + ui.percentOf);
        }

        // 仅本地生成的清单可含共享键。先校验原始包内路径，再替换所有引用。
        private static void WriteShared(FigmaPluginPackageDto package, FigmaImportSettings settings)
        {
            var used = Referenced(package.manifest);
            var keys = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            bool common = settings.SharedFolder == FigmaSharedAssets.CommonFolder(FigmaPathUtility.NormalizeAssetFolder(settings.OutputFolder));
            FigmaPathUtility.EnsureAssetFolder(settings.SharedFolder + "/Sprites");
            foreach (var asset in package.assets)
            {
                if (asset == null) continue;
                string path = NormalizePackageRelativePath(asset.path);
                if (!used.Contains(path)) continue;
                keys.Add(path, FigmaSharedAssets.Store(settings.SharedFolder, settings.CompressionMode, DecodeImage(asset, path), common));
            }
            var manifest = package.manifest;
            if (!string.IsNullOrEmpty(manifest.referenceImage))
                manifest.referenceImage = keys[NormalizePackageRelativePath(manifest.referenceImage)];
            if (manifest.layers == null) return;
            foreach (var layer in manifest.layers)
            {
                if (layer == null) continue;
                layer.image = keys[NormalizePackageRelativePath(layer.image)];
                if (!string.IsNullOrEmpty(layer.ui?.stateImage))
                    layer.ui.stateImage = keys[NormalizePackageRelativePath(layer.ui.stateImage)];
            }
        }

        private static void WriteAssets(IList<FigmaPluginAssetDto> assets, string outputFolder)
        {
            HashSet<string> writtenPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < assets.Count; i++)
            {
                FigmaPluginAssetDto asset = assets[i];
                if (asset == null)
                {
                    continue;
                }

                string relativePath = NormalizePackageRelativePath(asset.path);
                if (!writtenPaths.Add(relativePath))
                {
                    continue;
                }

                if (string.IsNullOrWhiteSpace(asset.dataBase64))
                {
                    throw new InvalidOperationException(F("插件包图片缺少 base64 数据：{0}", "Package image is missing base64 data: {0}", relativePath));
                }

                byte[] bytes = DecodeImage(asset, relativePath);

                string assetPath = FigmaPathUtility.CombineAssetPath(outputFolder, relativePath);
                string fullPath = FigmaPathUtility.ToFullPath(assetPath);
                string directory = Path.GetDirectoryName(fullPath);
                if (!Directory.Exists(directory))
                {
                    Directory.CreateDirectory(directory);
                }

                File.WriteAllBytes(fullPath, bytes);
            }
        }

        private static byte[] DecodeImage(FigmaPluginAssetDto asset, string relativePath)
        {
            try
            {
                return Convert.FromBase64String(StripDataUrlPrefix(asset.dataBase64));
            }
            catch (FormatException exception)
            {
                throw new InvalidOperationException(F("插件包图片 base64 数据损坏：{0}", "Package image has corrupted base64 data: {0}", relativePath), exception);
            }
        }

        private static string StripDataUrlPrefix(string base64)
        {
            string trimmed = base64.Trim();
            if (trimmed.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
            {
                int commaIndex = trimmed.IndexOf(",", StringComparison.Ordinal);
                if (commaIndex >= 0 && commaIndex < trimmed.Length - 1)
                {
                    return trimmed.Substring(commaIndex + 1);
                }
            }

            return trimmed;
        }

        private static FigmaPluginPackageInfo BuildPackageInfo(string packagePath, FigmaPluginPackageDto package)
        {
            FileInfo fileInfo = new FileInfo(packagePath);
            FigmaPluginPackageInfo info = new FigmaPluginPackageInfo();
            info.PackagePath = packagePath;
            info.PackageFileName = fileInfo.Name;
            info.PackageSizeBytes = fileInfo.Length;
            info.SchemaVersion = package.schemaVersion;
            info.ExportedAt = package.exportedAt;
            info.FileKey = ResolveFileKey(package);
            info.ImageScale = ResolveImageScale(package);
            info.SelectedNodeId = package.manifest.selectedNodeId;
            info.SelectedNodeName = package.manifest.selectedNodeName;
            info.SelectedNodeType = string.IsNullOrWhiteSpace(package.manifest.selectedNodeType)
                ? "FRAME"
                : package.manifest.selectedNodeType;
            info.ContainerSliceStrategy = package.manifest.containerSliceStrategy;
            info.TextImportMode = package.manifest.textImportMode;
            info.RootWidth = package.manifest.rootBounds.width;
            info.RootHeight = package.manifest.rootBounds.height;
            info.LayerCount = package.manifest.layers == null ? 0 : package.manifest.layers.Count;
            info.AssetCount = package.assets == null ? 0 : package.assets.Count;
            info.HasReferenceImage = !string.IsNullOrWhiteSpace(package.manifest.referenceImage);
            return info;
        }

        private static string ResolveFileKey(FigmaPluginPackageDto package)
        {
            string fileKey = string.IsNullOrWhiteSpace(package.manifest.fileKey)
                ? package.fileKey
                : package.manifest.fileKey;
            return string.IsNullOrWhiteSpace(fileKey) ? "figma-plugin" : fileKey;
        }

        private static float ResolveImageScale(FigmaPluginPackageDto package)
        {
            return package.manifest.imageScale > 0.01f
                ? package.manifest.imageScale
                : Mathf.Max(0.01f, package.imageScale);
        }

        private static string GetLayerLabel(LayerDto layer)
        {
            if (layer == null)
            {
                return L("(空图层)", "(empty layer)");
            }

            if (!string.IsNullOrEmpty(layer.nodeName) && !string.IsNullOrEmpty(layer.nodeId))
            {
                return layer.nodeName + " [" + layer.nodeId + "]";
            }

            if (!string.IsNullOrEmpty(layer.nodeName))
            {
                return layer.nodeName;
            }

            return string.IsNullOrEmpty(layer.nodeId) ? L("(未命名图层)", "(unnamed layer)") : layer.nodeId;
        }

        private static string NormalizePackageRelativePath(string path)
        {
            if (string.IsNullOrWhiteSpace(path))
            {
                throw new InvalidOperationException(L("插件包图片路径为空。", "The package image path is empty."));
            }

            string normalized = path.Trim().Replace('\\', '/').Trim('/');
            if (string.IsNullOrEmpty(normalized)
                || normalized.IndexOf(":", StringComparison.Ordinal) >= 0
                || normalized.StartsWith("/", StringComparison.Ordinal)
                || normalized.StartsWith("Assets/", StringComparison.OrdinalIgnoreCase)
                || normalized.IndexOf("../", StringComparison.Ordinal) >= 0
                || normalized.IndexOf("/..", StringComparison.Ordinal) >= 0
                || string.Equals(normalized, "..", StringComparison.Ordinal))
            {
                throw new InvalidOperationException(F("插件包图片路径无效：{0}", "Invalid package image path: {0}", path));
            }

            return normalized;
        }

        // Unity 会补全缺省字段。仅消除新字段的默认值，避免旧包重检时全部变成待更新。
        private static string DesignFingerprint(object value)
        {
            var json = JsonUtility.ToJson(value).Replace(",\"blendMode\":\"\"", "")
                .Replace(",\"maskType\":\"\"", "")
                .Replace(",\"compositePath\":[]", "").Replace(",\"compositeGroups\":[]", "")
                .Replace(",\"backdrop\":\"\"", "")
                .Replace(",\"coverageAlpha\":0.0,", ",").Replace(",\"coverageAlpha\":0,", ",");
            return FigmaSharedAssets.Key(json);
        }

        [Serializable]
        private sealed class FigmaPluginPackageDto
        {
            public int schemaVersion;
            public string exportedAt;
            public string fileKey;
            public float imageScale;
            public ManifestDto manifest;
            public List<FigmaPluginAssetDto> assets;
        }

        [Serializable]
        private sealed class FigmaPluginAssetDto
        {
            public string path;
            public string mimeType;
            public string dataBase64;
        }

        [Serializable]
        private class ManifestDto
        {
            public int recipeVersion;
            public string[] excludedNodeIds;
            public string bakedBackgroundThrough;
            public string fileKey;
            public float imageScale;
            public string selectedNodeId;
            public string sourcePageId;
            public string selectedNodeName;
            public string selectedNodeType;
            public bool responsive;
            public FigmaComponentOrigin origin;
            public bool clipsContent;
            public int clipsContentVersion;
            public string containerSliceStrategy;
            public string textImportMode;
            public string importedAt;
            public BoundsDto rootBounds;
            public BoundsDto rootExportBounds;
            public bool rootExportBoundsExact;
            public int referenceTextureWidth;
            public int referenceTextureHeight;
            public string referenceImage;
            public List<LayerDto> layers;
        }

        [Serializable]
        private sealed class LayerDto
        {
            public string nodeId;
            public string nodeName;
            public string type;
            public string kind;
            public string blendMode;
            public string maskType;
            public string[] compositePath;
            public FigmaCompositeGroup[] compositeGroups;
            public string backdrop;
            public string image;
            public FigmaLayerUi ui;
            public string anchorX, anchorY;
            public FigmaComponentOrigin origin;
            public TextDto text;
            public BoundsDto bounds;
            public BoundsDto layoutBounds;
            public BackgroundBlurDto backgroundBlur;
            public BoundsDto exportBounds;
            public bool exportBoundsExact;
            public int textureWidth;
            public int textureHeight;
            public UnityRectDto unity;
            public int siblingIndex;
            public string unityObjectPath;
        }

        [Serializable]
        private sealed class BackgroundBlurDto
        {
            public float radius;
            public float coverageAlpha;
            public CornerRadiusDto cornerRadius;
            public string backdropNodeId;
            public BoundsDto bounds;
        }

        [Serializable]
        private sealed class CornerRadiusDto
        {
            public float topLeft;
            public float topRight;
            public float bottomRight;
            public float bottomLeft;
        }

        [Serializable]
        private sealed class TextDto
        {
            public string characters;
            public string fontFamily;
            public string fontStyleName;
            public string fontPostScriptName;
            public int fontWeight;
            public float fontSize;
            public float lineHeightPx;
            public float letterSpacing;
            public ColorDto color;
            public string horizontalAlign;
            public string verticalAlign;
            public string autoResize;
            public bool hasMixedStyles;
            public bool hasUnsupportedVisuals;
        }

        [Serializable]
        private sealed class ColorDto
        {
            public float r;
            public float g;
            public float b;
            public float a;
        }

        [Serializable]
        private sealed class BoundsDto
        {
            public float x;
            public float y;
            public float width;
            public float height;
        }

        [Serializable]
        private sealed class UnityRectDto
        {
            public VectorDto anchoredPosition;
            public VectorDto sizeDelta;
        }

        [Serializable]
        private sealed class VectorDto
        {
            public float x;
            public float y;
        }
    }
}
