using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FigmaUiImporter;
using UnityEditor;
using UnityEngine;
using UnityEngine.UI;
using Object = UnityEngine.Object;

namespace FigmaUiImporter.Editor
{
    /// <summary>三方比较生成基线、当前 Prefab 和新设计。预检只产生属性清单，正式执行时重新验证。</summary>
    internal sealed class FigmaPrefabMerge
    {
        private readonly Figma2UnityImportPackageResult item;
        private readonly string prefabHash, recordHash;
        private readonly Dictionary<string, string> expected, incoming;
        private readonly Dictionary<string, long> ids;
        private readonly string[] order;
        private readonly HashSet<string> added;
        private readonly bool reorder;
        private readonly FigmaStructurePlan structure;
        private readonly FigmaAnimationAudit animation;
        private readonly Dictionary<string, string[]> legacy;

        private static FigmaLayerSnapshot Read(GameObject root, Figma2UnityImportPackageResult item,
            Dictionary<string, string[]> paths = null)
        {
            try { return new FigmaLayerSnapshot(root, null, paths); }
            catch (Exception ex)
            {
                item.mergeConflicts.Add("hierarchy: " + ex.Message);
                item.structureReview.Add(new FigmaStructureReview { kind = "hierarchy", source = "local", detail = ex.Message });
                throw new InvalidDataException("Invalid generated hierarchy: " + ex.Message, ex);
            }
        }

        private static Dictionary<string, string> Hashes(FigmaLayerSnapshot snapshot) =>
            snapshot.Fields.ToDictionary(p => p.Key, p => p.Value.Hash);

        // 仅比较共同节点的相对次序，避免把插入导致的整体偏移判为重排。
        private static void ReviewOrder(Figma2UnityImportPackageResult item, string[] prior, string[] next, bool local)
        {
            if (prior.SequenceEqual(next)) return;
            var oldIndex = prior.Select((id, i) => (id, i)).ToDictionary(x => x.id, x => x.i);
            var newIndex = next.Select((id, i) => (id, i)).ToDictionary(x => x.id, x => x.i);
            var existing = prior.Where(newIndex.ContainsKey).ToArray();
            var current = next.Where(oldIndex.ContainsKey).ToArray();
            if (!local && existing.SequenceEqual(current) && existing.Length == prior.Length) return;
            item.mergeConflicts.Add("@root/order");
            foreach (var id in prior.Except(next))
                item.structureReview.Add(new FigmaStructureReview { kind = local ? "missingLocal" : "removed",
                    node = id, source = local ? "local" : "design", before = oldIndex[id] });
            if (local)
                foreach (var id in next.Except(prior))
                    item.structureReview.Add(new FigmaStructureReview { kind = "extraLocal", node = id,
                        source = "local", after = newIndex[id] });
            for (int i = 0; i < existing.Length; i++)
            {
                var id = existing[i];
                if (current[i] != id)
                    item.structureReview.Add(new FigmaStructureReview { kind = "reordered", node = id,
                        source = local ? "local" : "design", before = oldIndex[id], after = newIndex[id] });
            }
        }

        private static void ReviewField(Figma2UnityImportPackageResult item, string key, string source)
        {
            var parts = key.Split('/');
            if (parts.Length != 2) return;
            // 缺失或多出的整层已单独报告，无需重复列出该层每个控件属性。
            if (item.structureReview.Any(c => c.node == parts[0] &&
                (c.kind == "missingLocal" || c.kind == "extraLocal" || c.kind == "removed"))) return;
            var kind = parts[1];
            if (kind != "parent" && kind != "bindings" && kind != "type" && kind != "shared" && kind != "group")
                kind = "component";
            item.structureReview.Add(new FigmaStructureReview { kind = kind, node = parts[0], source = source, detail = parts[1] });
        }

        private static void CompareLocal(Figma2UnityImportPackageResult item, FigmaLayerSnapshot local,
            Dictionary<string, string> baseline, string[] order)
        {
            // 旧 v2 未记录锚点，生成器当时固定居中。用旧默认值作基线，保留已经手改的锚点。
            if (!baseline.ContainsKey("@root/anchorMin"))
            {
                var center = FigmaSharedAssets.Key(JsonUtility.ToJson(Vector2.one * .5f));
                foreach (var key in local.Fields.Keys.Where(k => k.EndsWith("/anchorMin") || k.EndsWith("/anchorMax")))
                    if (baseline.ContainsKey(key.Substring(0, key.LastIndexOf('/')) + "/x")) baseline[key] = center;
            }
            ReviewOrder(item, order, local.Order(), true);
            foreach (var key in baseline.Keys.Union(local.Fields.Keys))
            {
                if (!baseline.TryGetValue(key, out var old) || !local.Fields.TryGetValue(key, out var field) ||
                    field.Hash != old && field.Write == null)
                {
                    item.mergeConflicts.Add(key);
                    ReviewField(item, key, "local");
                }
                else if (field.Hash != old)
                    item.preservedProperties.Add(key);
            }
            Check(item);
        }

        private static void Check(Figma2UnityImportPackageResult item)
        {
            if (item.mergeConflicts.Count > 0)
                throw new InvalidDataException("Layer merge requires review: " + string.Join(", ", item.mergeConflicts.Take(5)));
        }

        internal static void CheckLocal(Figma2UnityImportPackageResult item, FigmaSyncRecord previous)
        {
            var local = Read(AssetDatabase.LoadAssetAtPath<GameObject>(item.prefabPath), item);
            CompareLocal(item, local, previous.properties.ToDictionary(p => p.id, p => p.hash), previous.order);
        }

        internal FigmaPrefabMerge(Figma2UnityImportPackageResult item, FigmaSyncRecord previous,
            FigmaPluginPackageInfo info, FigmaImportSettings settings)
        {
            this.item = item;
            prefabHash = FigmaSharedAssets.Digest(item.prefabPath);
            recordHash = FigmaSharedAssets.Digest(item.outputFolder + "/sync.json");
            if (previous.nested && previous.version == 1)
                legacy = FigmaLayerSnapshot.ReadGroupPaths(item.manifestPath);
            var local = Read(AssetDatabase.LoadAssetAtPath<GameObject>(item.prefabPath), item, legacy);
            ids = LocalIds(local);
            expected = Hashes(local);
            // 旧版只有整文件散列。Verify 已确认整个页面完全没有手改，才可用落盘值初始化。
            var baseline = previous.version == 1 ? Hashes(local) : previous.properties.ToDictionary(p => p.id, p => p.hash);
            var priorOrder = previous.version == 1 ? local.Order() : previous.order;
            CompareLocal(item, local, baseline, priorOrder);
            using (var preview = new FigmaPreviewAssets(info, settings))
            {
                var candidate = preview.Build(item.manifestPath);
                var design = new FigmaLayerSnapshot(candidate, preview);
                incoming = Hashes(design);
                order = design.Order();
                added = new HashSet<string>(design.Members.Keys.Except(local.Members.Keys));
                if (item.localPrefabChanges)
                {
                    item.pending.trustedMembers = FigmaMemberBaseline.Unmodified(item.prefabPath, local, previous);
                    item.pending.trustedMembers.UnionWith(added);
                }
                ReviewOrder(item, priorOrder, order, false);
                structure = new FigmaStructurePlan(item, local, design, priorOrder, order);
                foreach (var id in added)
                {
                    var obj = design.Members[id];
                    var parent = obj.parent;
                    bool inGroup = info.HasGroups && parent.GetComponent<FigmaOpacityGroup>();
                    bool leaf = design.Layers.TryGetValue(id, out var b);
                    // 结构变更时另行检查整棵树，普通新增仍限于纯图片子树。
                    bool complex = leaf && (info.SharedLayers.Contains(b.NodeId) || obj.childCount != 0 ||
                        b.GetComponent<Toggle>() || b.GetComponent<Slider>() || b.GetComponent<ScrollRect>());
                    if (complex || !inGroup && parent != candidate.transform.Find("Layers"))
                    {
                        item.mergeConflicts.Add(id + "/addition");
                        item.structureReview.Add(new FigmaStructureReview { kind = "complexAddition", node = id,
                            source = "design", after = Array.IndexOf(order, id), detail = design.Fields[id + "/parent"].Value as string });
                    }
                }
                foreach (var key in baseline.Keys.Union(incoming.Keys))
                {
                    if (structure.Drops(key) || structure.Handles(key))
                    {
                        if (incoming.TryGetValue(key, out var value)) expected[key] = value;
                        else expected.Remove(key);
                        continue;
                    }
                    if (!baseline.TryGetValue(key, out var old))
                    {
                        if (!added.Contains(key.Substring(0, key.IndexOf('/'))))
                        {
                            item.mergeConflicts.Add(key);
                            ReviewField(item, key, "design");
                        }
                        else expected.Add(key, incoming[key]);
                        continue;
                    }
                    if (!incoming.TryGetValue(key, out var next))
                    {
                        item.mergeConflicts.Add(key);
                        ReviewField(item, key, "design");
                        continue;
                    }
                    if (next == old) continue;
                    if (local.Fields[key].Write == null || expected[key] != old && expected[key] != next)
                    {
                        item.mergeConflicts.Add(key);
                        if (local.Fields[key].Write == null) ReviewField(item, key, "design");
                        item.preservedProperties.Remove(key);
                        continue;
                    }
                    if (expected[key] != next) item.mergedProperties.Add(key);
                    item.preservedProperties.Remove(key);
                    expected[key] = next;
                }
                Dictionary<string, List<string>> users = null;
                // 改名和增量插入同样可能破坏路径，不能只在删除时检查。
                if (structure.Required || added.Count > 0 || item.mergeConflicts.Contains("@root/order") ||
                    item.mergedProperties.Any(k => k.EndsWith("/name", StringComparison.Ordinal)))
                {
                    try
                    {
                        animation = new FigmaAnimationAudit(item, local, design);
                        users = animation.Validate(true);
                    }
                    catch (Exception ex)
                    {
                        item.mergeConflicts.Add("@root/animation");
                        if (!item.structureReview.Any(c => c.kind == "animationBlocked" || c.kind == "timelineBlocked"))
                            item.structureReview.Add(new FigmaStructureReview {
                                kind = "animationBlocked", source = "animation", detail = ex.Message
                            });
                    }
                }
                if (structure.Required)
                    structure.Review(item, local, design, prefabHash, recordHash, settings.ApprovedStructure, users, animation?.Version);
                // 单独的顺序授权不能用于删除、换组或改变蒙版作用域。
                else if (added.Count == 0 && item.mergeConflicts.SequenceEqual(new[] { "@root/order" }) &&
                    item.structureReview.All(c => c.kind == "animationKept" || c.kind == "timelineKept" ||
                        c.kind == "reordered" && c.source == "design") &&
                    order.All(id => !PrefabUtility.IsPartOfPrefabInstance(local.Members[id].parent)))
                {
                    item.reorderVersion = FigmaSharedAssets.Key("order2|" + item.prefabPath + "|" + item.packageHash +
                        "|" + item.inputHash + "|" + prefabHash + "|" + recordHash + "|" + animation.Version);
                    if (settings.ApprovedReorder == item.reorderVersion)
                    {
                        reorder = true;
                        item.mergeConflicts.Remove("@root/order");
                    }
                }
                Check(item);
                item.pending.version = 2;
                item.pending.order = order;
                // 记录纯设计结果，避免下一版把保留的业务编辑误判成生成值。
                item.pending.properties = design.Record();
                item.pending.hasOverrides = item.localPrefabChanges;
            }
        }

        internal void VerifyUnchanged(bool forceScan = false)
        {
            if (prefabHash != FigmaSharedAssets.Digest(item.prefabPath) ||
                recordHash != FigmaSharedAssets.Digest(item.outputFolder + "/sync.json"))
                throw new InvalidDataException("Prefab or baseline changed after preflight.");
            var users = animation?.Validate(false, forceScan);
            if (structure.Required) structure.VerifyReferences(users);
        }

        private static Dictionary<string, long> LocalIds(FigmaLayerSnapshot tree)
        {
            var result = new Dictionary<string, long>();
            foreach (var layer in tree.Members)
            {
                void Remember(string name, Object target)
                {
                    if (AssetDatabase.TryGetGUIDAndLocalFileIdentifier(target, out _, out long id))
                        result.Add(layer.Key + "/" + name, id);
                }
                Remember("object", layer.Value.gameObject);
                if (tree.Layers.TryGetValue(layer.Key, out var binding)) Remember("binding", binding);
                Remember("rect", layer.Value.transform);
                foreach (var c in layer.Value.GetComponents<Component>())
                    if (c is Graphic || c is Selectable || c is ScrollRect || c is CanvasGroup || c is FigmaOpacitySource || c is FigmaLayerEffect) Remember(c.GetType().FullName, c);
            }
            return result;
        }

        private static void VerifyValues(Dictionary<string, string> values, FigmaLayerSnapshot actual, string[] order)
        {
            if (values.Count != actual.Fields.Count || !order.SequenceEqual(actual.Order()))
                throw new InvalidDataException("Layer structure changed during import.");
            foreach (var pair in values)
                if (!actual.Fields.TryGetValue(pair.Key, out var field) || field.Hash != pair.Value)
                    throw new InvalidDataException("Different result from preflight: " + pair.Key);
        }

        private void Insert(FigmaLayerSnapshot design, FigmaLayerSnapshot local, Transform container)
        {
            // 每个父级单独定位下一个已生成兄弟。新增整组只克隆一次，禁止重复插入后代。
            var next = new Dictionary<Transform, Transform>();
            for (int i = order.Length - 1; i >= 0; i--)
            {
                var id = order[i];
                if (!added.Contains(id))
                {
                    var existing = local.Members[id];
                    next[existing.parent] = existing;
                    continue;
                }
                var parentKey = (string)design.Fields[id + "/parent"].Value;
                if (added.Contains(parentKey)) continue;
                var parent = parentKey == "@layers" ? container : local.Members[parentKey];
                var source = design.Members[id].gameObject;
                if (PrefabUtility.IsPartOfPrefabInstance(source))
                    throw new InvalidDataException("New nested instances require review.");
                var copy = Object.Instantiate(source, parent, false);
                copy.name = source.name;
                if (next.TryGetValue(parent, out var sibling)) copy.transform.SetSiblingIndex(sibling.GetSiblingIndex());
                next[parent] = copy.transform;
            }
        }

        // 仅互换生成节点占用的槽位。用户子对象保留原索引，既有对象及其事件不重建。
        private void Reorder(FigmaLayerSnapshot local)
        {
            foreach (var group in order.Select(id => local.Members[id]).GroupBy(t => t.parent))
            {
                var old = group.Key.Cast<Transform>().ToArray();
                var generated = new HashSet<Transform>(group);
                var queue = new Queue<Transform>(group);
                for (int i = 0; i < old.Length; i++)
                {
                    var target = generated.Contains(old[i]) ? queue.Dequeue() : old[i];
                    if (target.GetSiblingIndex() != i) target.SetSiblingIndex(i);
                }
            }
        }

        internal string Apply(GameObject candidate, IList<ImportedLayerInfo> layers)
        {
            VerifyUnchanged(true);
            var design = Read(candidate, item);
            VerifyValues(incoming, design, order);
            var root = PrefabUtility.LoadPrefabContents(item.prefabPath);
            try
            {
                var local = Read(root, item, legacy);
                foreach (var pair in local.MissingIds) pair.Key.SourceId = pair.Value;
                foreach (var key in item.mergedProperties)
                {
                    var field = local.Fields[key];
                    field.Write(design.Fields[key].Value);
                    // 嵌套控件只记录实例属性覆盖，保持原对象、事件和源 Prefab 不变。
                    if (PrefabUtility.IsPartOfPrefabInstance(field.Owner))
                    {
                        PrefabUtility.RecordPrefabInstancePropertyModifications(field.Owner);
                        PrefabUtility.RecordPrefabInstancePropertyModifications(field.Owner.gameObject);
                    }
                }
                if (structure.Required)
                {
                    structure.Apply(design, local, root.transform.Find("Layers"));
                    Reorder(Read(root, item));
                }
                else
                {
                    if (reorder) Reorder(local);
                    if (added.Count > 0) Insert(design, local, root.transform.Find("Layers"));
                }
                VerifyValues(expected, Read(root, item), order);
                if ((structure.Required || reorder || local.MissingIds.Count + added.Count + item.mergedProperties.Count > 0) && !PrefabUtility.SaveAsPrefabAsset(root, item.prefabPath))
                    throw new IOException("Unable to save merged Prefab.");
            }
            finally { PrefabUtility.UnloadPrefabContents(root); }
            var saved = Read(AssetDatabase.LoadAssetAtPath<GameObject>(item.prefabPath), item);
            VerifyValues(expected, saved, order);
            if (structure.Required) structure.VerifySaved(saved);
            var after = LocalIds(saved);
            foreach (var pair in ids)
                if (!structure.Drops(pair.Key) && (!after.TryGetValue(pair.Key, out var actual) || actual != pair.Value))
                    throw new InvalidDataException("Local file ID changed: " + pair.Key);
            // 共享控件换图后保留原实例，诊断报告需指向实际嵌套源。
            var byId = saved.Layers.Values.ToDictionary(b => b.NodeId);
            foreach (var layer in layers)
            {
                var binding = byId[layer.NodeId];
                layer.UnityObjectPath = FigmaSceneBuilder.GetHierarchyPath(binding.transform);
                if (layer.Ui?.shared == true)
                    layer.ComponentPath = PrefabUtility.GetPrefabAssetPathOfNearestInstanceRoot(binding.gameObject);
            }
            return item.prefabPath;
        }
    }
}
