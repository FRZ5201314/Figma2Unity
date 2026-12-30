using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace FigmaUiImporter.Editor
{
    /// <summary>把 Prefab 内部的对象引用和已保存外部引用定位到具体文件 ID，不打开业务场景。</summary>
    internal sealed class FigmaReferenceAudit
    {
        private readonly string path, guid;
        private readonly HashSet<string> removed;
        private readonly Dictionary<long, string> nodes = new Dictionary<long, string>();
        private readonly Dictionary<long, string> kept = new Dictionary<long, string>();
        private readonly Dictionary<string, long> links = new Dictionary<string, long>();
        private readonly HashSet<string> reported = new HashSet<string>();
        private readonly Dictionary<string, FigmaHostIndex> hosts = new Dictionary<string, FigmaHostIndex>();
        private readonly List<FigmaStructureReview> review;
        private bool blocked;

        private static readonly Regex Reference = new Regex(
            @"\{fileID:\s*(-?\d+),\s*guid:\s*([0-9a-fA-F]{32}),\s*type:\s*\d+\s*\}",
            RegexOptions.CultureInvariant);

        internal FigmaReferenceAudit(string path, HashSet<string> removed, FigmaLayerSnapshot local,
            List<FigmaStructureReview> review)
        {
            this.path = path;
            this.removed = removed;
            this.review = review;
            guid = AssetDatabase.AssetPathToGUID(path);
            if (string.IsNullOrEmpty(guid)) throw new InvalidDataException("Missing Prefab GUID.");
            Index(local);
        }

        private long Id(Object obj)
        {
            if (!obj || !AssetDatabase.TryGetGUIDAndLocalFileIdentifier(obj, out string owner, out long id) ||
                owner != guid || id == 0) throw new InvalidDataException("Unresolved Prefab object ID.");
            return id;
        }

        private void Report(string source, string node, string detail, bool protect)
        {
            blocked |= protect;
            if (review == null || !reported.Add(source + "|" + node + "|" + detail)) return;
            review.Add(new FigmaStructureReview { source = source, node = node, detail = detail,
                kind = protect ? "referenceBlocked" : "referenceKept" });
        }

        private void Index(FigmaLayerSnapshot local)
        {
            var root = local.Root;
            var keys = local.Members.ToDictionary(p => p.Value, p => p.Key);
            var targets = new Dictionary<Object, long>();
            var components = root.GetComponentsInChildren<Component>(true);
            foreach (var t in root.GetComponentsInChildren<Transform>(true))
            {
                if (PrefabUtility.IsPartOfPrefabInstance(t))
                    throw new InvalidDataException("Nested source instances require separate review.");
                var key = keys.TryGetValue(t, out var name) ? name : t == root ? "@root" : "@local";
                long owner = Id(t.gameObject);
                void Record(Object obj)
                {
                    var id = Id(obj);
                    targets.Add(obj, id);
                    nodes.Add(id, key);
                    if (!removed.Contains(key)) kept.Add(id, key + "|" + owner + "|" + obj.GetType().FullName);
                }
                Record(t.gameObject);
                foreach (var component in t.GetComponents<Component>()) Record(component);
            }
            foreach (var c in components)
            {
                if (c is Transform || removed.Contains(nodes[targets[c]])) continue;
                // Next 包含隐藏字段，例如持久化 UnityEvent。层级本身由结构计划独立校验。
                using (var serialized = new SerializedObject(c))
                {
                    var property = serialized.GetIterator();
                    while (property.Next(true))
                    {
#if UNITY_2019_3_OR_NEWER
                        if (property.propertyType == SerializedPropertyType.ManagedReference)
                            throw new InvalidDataException("Managed references require separate review.");
#endif
                        if (property.propertyType != SerializedPropertyType.ObjectReference ||
                            property.propertyPath == "m_GameObject" || property.propertyPath == "m_Script") continue;
                        var target = property.objectReferenceValue;
                        if (!target || !targets.TryGetValue(target, out var targetId)) continue;
                        string node = nodes[targetId];
                        links.Add(targets[c] + "/" + property.propertyPath, targetId);
                        if (node != "@local")
                            Report("local", node, c.GetType().Name + "." + property.propertyPath + " #" + targets[c],
                                removed.Contains(node));
                    }
                }
            }
        }

        // Unity 文本中的直接 PPtr 与实例覆盖均携带源 GUID 和文件 ID。未知格式或缺失 ID 不能放行。
        private void Inspect(string asset, string source)
        {
            string targetGuid = source == path ? guid : hosts[source].Guid;
            var targetNodes = source == path ? nodes : hosts[source].Nodes;
            if (!File.Exists(asset)) throw new InvalidDataException("Unreadable reference: " + asset);
            int found = 0;
            using (var reader = File.OpenText(asset))
            {
                if (reader.Peek() != '%' || reader.ReadLine() != "%YAML 1.1") throw new InvalidDataException("Non-text reference: " + asset);
                string line;
                while ((line = reader.ReadLine()) != null)
                {
                    if (line.StartsWith("--- !u!74 ", StringComparison.Ordinal))
                        throw new InvalidDataException("Embedded animation requires review: " + asset);
                    int offset = line.IndexOf(targetGuid, StringComparison.OrdinalIgnoreCase);
                    if (offset < 0) continue;
                    foreach (Match match in Reference.Matches(line))
                    {
                        if (match.Groups[2].Index != offset) continue;
                        long id = long.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture);
                        string node;
                        if (id == 100100000 && line.Contains("m_SourcePrefab:"))
                        {
                            node = "@root";
                            if (asset.EndsWith(".prefab", StringComparison.OrdinalIgnoreCase) && !hosts.ContainsKey(asset))
                                hosts.Add(asset, new FigmaHostIndex(asset, path, nodes));
                        }
                        else if (!targetNodes.TryGetValue(id, out node)) node = "@unknown";
                        if (node != "@host")
                        {
                            string via = source == path ? "" : " via " + source;
                            Report("external", node, asset + " #" + id + via, node == "@unknown" || removed.Contains(node));
                        }
                        found++;
                        offset = line.IndexOf(targetGuid, offset + targetGuid.Length, StringComparison.OrdinalIgnoreCase);
                        if (offset < 0) break;
                    }
                    if (offset >= 0) throw new InvalidDataException("Unresolved serialized reference: " + asset);
                }
            }
            if (found == 0) throw new InvalidDataException("No verifiable target IDs: " + asset);
        }

        internal string Scan(bool describe, Dictionary<string, List<string>> users)
        {
            if (AssetDatabase.AssetPathToGUID(path) != guid) throw new InvalidDataException("Prefab GUID changed.");
            var editor = new FigmaImportCleanup.Result();
            FigmaImportCleanup.CheckEditor(editor);
            if (editor.blockers.Count > 0) throw new InvalidDataException(editor.blockers[0]);
            var stamps = new List<string>();
            var pending = new Queue<string>();
            var visited = new HashSet<string>();
            var stamped = new HashSet<string>();
            pending.Enqueue(path);
            while (pending.Count > 0)
            {
                string source = pending.Dequeue();
                if (!visited.Add(source) || !users.TryGetValue(source, out var assets)) continue;
                foreach (string asset in assets)
                {
                    if (asset == path) throw new InvalidDataException("Circular Prefab dependency.");
                    if (describe)
                    {
                        Inspect(asset, source);
                        var target = source == path ? guid : hosts[source].Guid;
                        if (File.Exists(asset + ".meta") &&
                            File.ReadAllText(asset + ".meta").IndexOf(target, StringComparison.OrdinalIgnoreCase) >= 0)
                            throw new InvalidDataException("Importer reference requires review: " + asset);
                    }
                    if (hosts.ContainsKey(asset)) pending.Enqueue(asset);
                    if (stamped.Add(asset))
                        stamps.Add(asset + "|" + AssetDatabase.AssetPathToGUID(asset) + "|" + FigmaSharedAssets.Digest(asset) +
                            "|" + FigmaSharedAssets.Digest(asset + ".meta"));
                }
            }
            if (blocked) throw new InvalidDataException("Reference to a removed or unresolved object.");
            return FigmaSharedAssets.Key(string.Join("\n", stamps.OrderBy(x => x, StringComparer.Ordinal)));
        }

        internal void VerifySaved(FigmaLayerSnapshot saved)
        {
            var after = new FigmaReferenceAudit(path, new HashSet<string>(), saved, null);
            if (after.guid != guid) throw new InvalidDataException("Saved Prefab GUID changed.");
            foreach (var host in hosts)
                host.Value.Verify(host.Key, new FigmaHostIndex(host.Key, path, after.nodes), removed);
            foreach (var pair in kept)
                if (!after.kept.TryGetValue(pair.Key, out var actual) || actual != pair.Value)
                    throw new InvalidDataException("Retained object ID or owner changed: " + pair.Key);
            foreach (var pair in links)
                if (!after.links.TryGetValue(pair.Key, out var target) || target != pair.Value)
                    throw new InvalidDataException("Local object reference changed: " + pair.Key);
        }
    }
}
