using System;
using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace FigmaUiImporter.Editor
{
    /// <summary>索引多级宿主中的实例对象。每个宿主有自己的本地 ID，同名或重复实例不能按路径推断。</summary>
    internal sealed class FigmaHostIndex
    {
        private readonly Dictionary<long, long> origins = new Dictionary<long, long>();
        internal readonly string Guid;
        internal readonly Dictionary<long, string> Nodes = new Dictionary<long, string>();

        internal FigmaHostIndex(string asset, string page, Dictionary<long, string> source)
        {
            Guid = AssetDatabase.AssetPathToGUID(asset);
            var root = AssetDatabase.LoadAssetAtPath<GameObject>(asset);
            if (!root || string.IsNullOrEmpty(Guid)) throw new InvalidDataException("Unreadable Prefab host: " + asset);
            var pageGuid = AssetDatabase.AssetPathToGUID(page);
            foreach (var t in root.GetComponentsInChildren<Transform>(true))
            {
                if (PrefabUtility.GetPrefabInstanceStatus(t) == PrefabInstanceStatus.MissingAsset)
                    throw new InvalidDataException("Missing nested Prefab: " + asset);
                Add(t.gameObject);
                foreach (var c in t.GetComponents<Component>()) Add(c);
            }
            if (origins.Count == 0) throw new InvalidDataException("No verifiable instance in " + asset);

            void Add(Object obj)
            {
                if (!obj || !AssetDatabase.TryGetGUIDAndLocalFileIdentifier(obj, out string owner, out long id) ||
                    owner != Guid || id == 0) throw new InvalidDataException("Unknown host object: " + asset);
                var original = PrefabUtility.GetCorrespondingObjectFromSourceAtPath(obj, page);
                if (!original)
                {
                    // 宿主自己的物体不在导入树里。源对象不可解析时不能将其当成独立物体。
                    if (AssetDatabase.GetAssetPath(PrefabUtility.GetCorrespondingObjectFromOriginalSource(obj)) == page)
                        throw new InvalidDataException("Missing source object: " + asset);
                    Nodes.Add(id, "@host");
                    return;
                }
                if (!AssetDatabase.TryGetGUIDAndLocalFileIdentifier(original, out string guid, out long key) ||
                    guid != pageGuid || !source.TryGetValue(key, out var node))
                    throw new InvalidDataException("Unknown nested source: " + asset);
                Nodes.Add(id, node);
                origins.Add(id, key);
            }
        }

        internal void Verify(string asset, FigmaHostIndex after, HashSet<string> removed)
        {
            if (Guid != after.Guid) throw new InvalidDataException("Host GUID changed: " + asset);
            foreach (var link in origins)
                if (!removed.Contains(Nodes[link.Key]) &&
                    (!after.origins.TryGetValue(link.Key, out var source) || source != link.Value))
                    throw new InvalidDataException("Host instance target changed: " + asset + " #" + link.Key);
        }

#if UNITY_2021_2_OR_NEWER
        private static Dictionary<string, List<string>> cached;
        private static ulong dependencyVersion, processedVersion;
#endif

        /// <summary>工程依赖与产物版本都没有变化时复用只读索引，旧版编辑器直接重建。</summary>
        internal static Dictionary<string, List<string>> Dependents()
        {
#if UNITY_2021_2_OR_NEWER
            if (cached != null && dependencyVersion == AssetDatabase.GlobalArtifactDependencyVersion &&
                processedVersion == AssetDatabase.GlobalArtifactProcessedVersion) return cached;
#endif
            return Scan(true);
        }

        /// <summary>保存 Prefab 前逐个查询全部资源，跳过内存索引与磁盘指纹。</summary>
        internal static Dictionary<string, List<string>> Rebuild() => Scan(false);

        private static Dictionary<string, List<string>> Scan(bool preview)
        {
#if UNITY_2021_2_OR_NEWER
            cached = null;
            dependencyVersion = AssetDatabase.GlobalArtifactDependencyVersion;
            processedVersion = AssetDatabase.GlobalArtifactProcessedVersion;
#endif
            var reverse = new Dictionary<string, List<string>>();
            var paths = AssetDatabase.GetAllAssetPaths();
#if UNITY_2021_2_OR_NEWER
            var hints = preview ? FigmaDependencyHints.Read(paths) : null;
#endif
            foreach (var asset in paths)
            {
                if (!(asset.StartsWith("Assets/", StringComparison.Ordinal) ||
                    asset.StartsWith("Packages/", StringComparison.Ordinal)) || AssetDatabase.IsValidFolder(asset)) continue;
#if UNITY_2021_2_OR_NEWER
                string token = null;
                if (hints != null && hints.TryReuse(asset, out token)) continue;
#endif
                var dependencies = AssetDatabase.GetDependencies(asset, false);
#if UNITY_2021_2_OR_NEWER
                // 只记录完全没有直接依赖的资源，已有任何引用的文件每轮都重新检查。
                if (dependencies.Length == 0) hints?.Record(token);
#endif
                foreach (var dep in dependencies)
                {
                    if (dep == asset || !dep.EndsWith(".prefab", StringComparison.OrdinalIgnoreCase)) continue;
                    if (!reverse.TryGetValue(dep, out var users)) reverse.Add(dep, users = new List<string>());
                    users.Add(asset);
                }
            }
#if UNITY_2021_2_OR_NEWER
            // 扫描期间如果触发资源导入，不把旧视图发布为可重用索引。
            if (dependencyVersion == AssetDatabase.GlobalArtifactDependencyVersion &&
                processedVersion == AssetDatabase.GlobalArtifactProcessedVersion)
            {
                hints?.Publish();
                cached = reverse;
            }
#endif
            return reverse;
        }
    }
}
