using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace FigmaUiImporter.Editor
{
    [Serializable]
    internal sealed class FigmaSyncEntry
    {
        public string id, hash;
        internal FigmaSyncEntry(string id, string hash) { this.id = id; this.hash = hash; }
    }

    /// <summary>仅记录可复现的设计输入和上次实际落盘的产物，不携带本机包路径或凭据。</summary>
    [Serializable]
    internal sealed class FigmaSyncRecord
    {
        public int version;
        public bool nested;
        public string fileKey, nodeId, prefabPath, inputHash, settings;
        public List<FigmaSyncEntry> layers, files;
        public List<string> sprites;
        public List<FigmaSyncEntry> properties;
        // 可选扩展。旧 v2 没有逐节点证明时，仍可安全执行非删除操作。
        public List<FigmaSyncEntry> memberHashes;
        [NonSerialized] internal HashSet<string> trustedMembers;
        public string[] order;
        public bool hasOverrides;
        public bool commonLibrary;
        // 页面显示名可以反复变化，磁盘路径始终按首次生成时的名称验证。
        public string prefabSourceName;
    }

    /// <summary>按页面校验资源归属及版本。只有具备逐属性基线的页面允许保留本地修改。</summary>
    internal static class FigmaPrefabSync
    {
        private const string RecordName = "/sync.json";

        /// <summary>通过基线反查独立存放的 Prefab，兼容没有图层绑定的纯参考页。</summary>
        internal static IEnumerable<string> FindFolders(string prefabPath)
        {
            foreach (var guid in AssetDatabase.FindAssets("sync t:TextAsset", new[] { "Assets" }))
            {
                var path = AssetDatabase.GUIDToAssetPath(guid);
                if (!path.EndsWith(RecordName, StringComparison.OrdinalIgnoreCase)) continue;
                string json = File.ReadAllText(path);
                if (!json.Contains("\"prefabPath\"") || !json.Contains("\"inputHash\"")) continue;
                var summary = JsonUtility.FromJson<Figma2UnityManifestSummary>(json);
                if (string.Equals(summary?.prefabPath, prefabPath, StringComparison.OrdinalIgnoreCase))
                    yield return path.Substring(0, path.Length - RecordName.Length);
            }
        }

        /// <summary>仅同一来源的纯 Prefab 允许设计改名。路径从请求目录和原始名称重算，不直接采用基线里的路径。</summary>
        internal static string ResolvePrefabPath(Figma2UnityImportPackageResult item, FigmaImportSettings settings)
        {
            string PathFor(string name) => FigmaPathUtility.BuildPrefabAssetPath(settings.PrefabFolder, name, item.nodeId, settings.PrefabOnly);
            string proposed = PathFor(item.nodeName);
            item.prefabSourceName = item.nodeName;
            if (!settings.PrefabOnly || !item.existingOutput) return proposed;
            var previous = Read(item.outputFolder);
            if (previous == null || previous.fileKey != item.fileKey || previous.nodeId != item.nodeId) return proposed;
            // 旧基线没有原始名称，用随后 Verify 会核对摘要的上次清单补齐。
            string original = previous.prefabSourceName;
            if (string.IsNullOrEmpty(original))
                original = JsonUtility.FromJson<Figma2UnityManifestSummary>(File.ReadAllText(item.manifestPath))?.selectedNodeName;
            string stable = PathFor(original);
            if (previous.prefabPath != stable) throw new InvalidDataException("Changed Prefab target or inconsistent original name.");
            if (!string.Equals(proposed, stable, StringComparison.OrdinalIgnoreCase) &&
                (File.Exists(proposed) || File.Exists(proposed + ".meta")))
                throw new InvalidDataException("Renamed page conflicts with another Prefab: " + proposed);
            item.prefabSourceName = original;
            return stable;
        }

        internal static FigmaSyncRecord Read(string folder)
        {
            string path = folder + RecordName;
            if (!File.Exists(path)) return null;
            var record = JsonUtility.FromJson<FigmaSyncRecord>(File.ReadAllText(path));
            if (record == null || (record.version != 1 && record.version != 2) || record.layers == null || record.files == null ||
                record.version == 2 && (record.properties == null || record.properties.Count == 0 || record.order == null ||
                    record.order.Distinct().Count() != record.order.Length ||
                    record.order.Length != record.layers.Count + (record.nested
                        ? record.order.Count(k => k != null && k.StartsWith("group:", StringComparison.Ordinal)) : 0)) ||
                record.sprites == null || record.files.Count == 0 || string.IsNullOrEmpty(record.inputHash)) throw new InvalidDataException("Invalid sync baseline.");
            return record;
        }

        internal static void Prepare(Figma2UnityImportPackageResult item, FigmaPluginPackageInfo info, FigmaImportSettings settings)
        {
            var options = string.Join("|", settings.TextImportMode, settings.CreateReference,
                settings.ReferenceAlpha.ToString("R", System.Globalization.CultureInfo.InvariantCulture),
                settings.BackgroundBlurMode, settings.DisableRaycastTarget, settings.CompressionMode,
                settings.SliceMode, settings.ContainerSliceStrategy, settings.PrefabOnly);
            string fonts = string.Join("|", info.FontSources.Select(p => p + ":" + AssetDatabase.GetAssetDependencyHash(p)));
            item.inputHash = FigmaSharedAssets.Key("v2|" + info.SourceHash + "|" + options + "|" + fonts);
            item.pending = new FigmaSyncRecord
            {
                nested = info.HasGroups,
                version = settings.PrefabOnly && (settings.BackgroundBlurMode == FigmaBackgroundBlurMode.None ||
                    info.HasGroups && FigmaLayerComposition.UseLive(settings)) ? 2 : 1,
                fileKey = item.fileKey, nodeId = item.nodeId, prefabPath = item.prefabPath,
                prefabSourceName = item.prefabSourceName,
                commonLibrary = settings.SharedFolder != FigmaSharedAssets.Folder(item.outputFolder),
                settings = options, inputHash = item.inputHash, layers = info.Fingerprints, sprites = info.Sprites
            };
            item.diagnosticReportPath = item.outputFolder + "/diagnostics.json";
            if (!item.existingOutput && !item.existingPrefab && !item.existingRoot)
            {
                item.baselineVersion = item.pending.version;
                item.syncStatus = "new";
                item.addedLayers.AddRange(info.Fingerprints.Select(l => l.id));
                return;
            }

            item.syncStatus = "conflict";
            var previous = Read(item.outputFolder);
            if (previous == null || previous.fileKey != item.fileKey || previous.nodeId != item.nodeId ||
                previous.prefabPath != item.prefabPath || !item.existingPrefab ||
                (!settings.PrefabOnly && !item.existingRoot))
                throw new InvalidDataException("Missing baseline, changed target or different source. Import to a new folder.");
            var old = previous.layers.ToDictionary(l => l.id, l => l.hash);
            foreach (var layer in item.pending.layers)
            {
                if (!old.TryGetValue(layer.id, out var hash)) item.addedLayers.Add(layer.id);
                else if (hash != layer.hash) item.changedLayers.Add(layer.id);
                else item.unchangedLayers++;
                old.Remove(layer.id);
            }
            item.removedLayers.AddRange(old.Keys);
            item.retiredAssets.AddRange(previous.sprites.Except(info.Sprites));
            item.baselineVersion = previous.version;
            Verify(item, previous);
            // v2 的图片树由合并器生成结构差异。旧基线和其他导入模式继续拒绝删除。
            if (item.removedLayers.Count > 0 && !(previous.version == 2 && settings.PrefabOnly &&
                previous.nested == info.HasGroups && item.pending.version == 2))
            {
                item.mergeConflicts.AddRange(item.removedLayers.Select(id => id + "/removed"));
                foreach (var id in item.removedLayers)
                {
                    var node = FigmaLayerSnapshot.NodeKey(id);
                    item.structureReview.Add(new FigmaStructureReview { kind = "removed", node = node,
                        source = "design", before = Array.IndexOf(previous.order ?? Array.Empty<string>(), node) });
                }
                throw new InvalidOperationException("Layer removal requires review. Preview in a new folder.");
            }
            if (previous.inputHash == item.inputHash)
            {
                if (previous.version == 2 && item.localPrefabChanges)
                    FigmaPrefabMerge.CheckLocal(item, previous);
                item.syncStatus = "unchanged";
                return;
            }
            // 烘焙模糊会改写额外文件，现阶段不允许原地更新。
            if ((item.pending.version != 2 && settings.BackgroundBlurMode != FigmaBackgroundBlurMode.None) ||
                Directory.Exists(item.outputFolder + "/generated"))
                throw new InvalidOperationException("Rebuild generated blur assets in a new folder.");
            if (!settings.PrefabOnly)
                throw new InvalidOperationException("Scene changes require manual review. Use a separate prefab-only target.");
            // 平面与嵌套相互转换涉及整棵树重建，禁止用属性合并猜测节点关系。
            if (previous.nested != info.HasGroups)
                throw new InvalidOperationException("Changing the composition structure requires a new output folder.");
            if (previous.settings != options)
                throw new InvalidDataException("Import settings changed. Preview in a new folder.");
            item.merge = new FigmaPrefabMerge(item, previous, info, settings);
            item.syncStatus = "modified";
            if (!settings.OverwriteExisting) throw new InvalidOperationException("Update requires overwrite authorization.");
        }

        // 比较实际生成文件而非仅比较设计。嵌套组件、状态图和导入设置也在保护范围内。
        private static IEnumerable<string> Paths(Figma2UnityImportPackageResult item, FigmaSyncRecord record)
        {
            string shared = FigmaSharedAssets.Folder(item.outputFolder, record.commonLibrary) + "/";
            var paths = new HashSet<string> { item.prefabPath, item.manifestPath, item.diagnosticReportPath };
            foreach (var key in record.sprites)
            {
                if (!FigmaSharedAssets.IsSpriteName(key))
                    throw new InvalidDataException("Invalid sprite key.");
                paths.Add(shared + "Sprites/" + key);
            }
            foreach (string path in AssetDatabase.GetDependencies(item.prefabPath, true))
                if (path.StartsWith(shared, StringComparison.Ordinal) || path.StartsWith(item.outputFolder + "/", StringComparison.Ordinal))
                    paths.Add(path);
            foreach (string path in paths.OrderBy(x => x, StringComparer.Ordinal))
            {
                yield return path;
                yield return path + ".meta";
            }
        }

        private static string Snapshot(string path)
        {
            if (!File.Exists(path)) throw new IOException("Missing generated file: " + path);
            // 共享动态字库只追加字形，其完整性通过最新的字库印记单独校验。
            if (path.Contains("/Shared/Fonts/") && path.EndsWith(".asset", StringComparison.Ordinal))
            {
                FigmaSharedAssets.VerifyStamp(path);
                return AssetDatabase.AssetPathToGUID(path);
            }
            return FigmaSharedAssets.Digest(path);
        }

        internal static void Verify(Figma2UnityImportPackageResult item, FigmaSyncRecord previous)
        {
            var expected = previous.files.ToDictionary(f => f.id, f => f.hash);
            foreach (var path in Paths(item, previous))
            {
                if (!expected.TryGetValue(path, out var hash))
                    throw new InvalidOperationException("Unexpected generated dependency: " + path);
                var actual = Snapshot(path);
                if (path == item.prefabPath && previous.version == 2)
                    item.localPrefabChanges = previous.hasOverrides || hash != actual;
                else if (hash != actual)
                    throw new InvalidOperationException("Manual change or dependency conflict: " + path);
                expected.Remove(path);
                if (!path.EndsWith(".prefab", StringComparison.Ordinal)) continue;
                var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(path);
                if (!prefab || EditorUtility.IsDirty(prefab) ||
                    prefab.GetComponentsInChildren<Component>(true).Any(c => !c || EditorUtility.IsDirty(c) || EditorUtility.IsDirty(c.gameObject)))
                    throw new InvalidOperationException("Unsaved or missing Prefab components: " + path);
#if UNITY_2021_2_OR_NEWER
                if (UnityEditor.SceneManagement.PrefabStageUtility.GetCurrentPrefabStage()?.assetPath == path)
                    throw new InvalidOperationException("Close Prefab Mode before updating: " + path);
#endif
            }
            if (expected.Count != 0) throw new InvalidOperationException("Generated dependencies changed.");
        }

        internal static void Save(Figma2UnityImportPackageResult item)
        {
            var record = item.pending;
            if (record.version == 2)
            {
                var root = AssetDatabase.LoadAssetAtPath<GameObject>(item.prefabPath);
                var generated = new FigmaLayerSnapshot(root);
                if (item.merge == null)
                {
                    record.properties = generated.Record();
                    record.order = generated.Order();
                }
                // 被手改的对象不能因一次无关同步而重新取得可删除资格。
                record.memberHashes = FigmaMemberBaseline.Capture(item.prefabPath, generated, record.trustedMembers);
            }
            record.files = Paths(item, record).Select(p => new FigmaSyncEntry(p, Snapshot(p))).ToList();
            var path = item.outputFolder + RecordName;
            File.WriteAllText(path, JsonUtility.ToJson(record, true));
            AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceSynchronousImport);
        }

        // 路径只由预检通过的目标构造，恢复时不从备份读取外部写入路径。
        private static IEnumerable<string> ManagedFiles(Figma2UnityImportPackageResult item)
        {
            foreach (string path in new[] { item.prefabPath, item.manifestPath, item.diagnosticReportPath, item.outputFolder + RecordName })
            {
                yield return path;
                yield return path + ".meta";
            }
        }

        internal static void Backup(Figma2UnityImportPackageResult item)
        {
            item.merge.VerifyUnchanged();
            Verify(item, Read(item.outputFolder));
            string folder = "Library/Figma2Unity/Backups/" + Guid.NewGuid().ToString("N");
            foreach (var path in ManagedFiles(item))
            {
                string copy = folder + "/" + path;
                Directory.CreateDirectory(Path.GetDirectoryName(copy));
                File.Copy(path, copy);
            }
            item.backupPath = folder;
        }

        internal static void Restore(Figma2UnityImportPackageResult item)
        {
            foreach (var path in ManagedFiles(item))
                File.Copy(item.backupPath + "/" + path, path, true);
            AssetDatabase.Refresh(ImportAssetOptions.ForceSynchronousImport);
        }
    }
}
