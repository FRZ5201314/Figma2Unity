using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.UI;
using Object = UnityEngine.Object;

namespace FigmaUiImporter.Editor
{
    /// <summary>为可核实对象身份与引用的图片树规划删除、换组和蒙版边界变更。</summary>
    internal sealed class FigmaStructurePlan
    {
        private readonly HashSet<string> removed = new HashSet<string>();
        private readonly HashSet<string> fields = new HashSet<string>();
        private readonly string[] prior, order;
        private readonly string path, guid;
        private FigmaReferenceAudit audit;
        private string referenceHash;

        internal bool Required => removed.Count + fields.Count > 0;
        internal bool Drops(string key) => removed.Count != 0 && removed.Contains(key.Substring(0, key.IndexOf('/')));
        internal bool Handles(string key) => fields.Contains(key);

        internal FigmaStructurePlan(Figma2UnityImportPackageResult item, FigmaLayerSnapshot local,
            FigmaLayerSnapshot design, string[] prior, string[] order)
        {
            this.prior = prior;
            this.order = order;
            path = item.prefabPath;
            guid = AssetDatabase.AssetPathToGUID(path);
            removed.UnionWith(prior.Except(order));
            var before = MaskScopes(local, prior);
            var after = MaskScopes(design, order);
            // 单独更换已有蒙版的通道沿用属性合并。出现、消失或跨越蒙版时复核作用域。
            for (int i = 0; i < order.Length; i++)
            {
                string id = order[i];
                string parent = id + "/parent", mask = id + "/maskType";
                var next = (string)design.Fields[parent].Value;
                if (local.Fields.TryGetValue(parent, out var old) && (string)old.Value != next)
                    Record(id, i, "parent", parent, old.Value + " -> " + next);
                if (old != null && before[id] != after[id])
                    Record(id, i, "maskedBy", "@layers/maskScope", before[id] + " -> " + after[id]);
                bool was = local.Fields.TryGetValue(mask, out var oldMask);
                bool now = design.Fields.TryGetValue(mask, out var newMask);
                if (was != now && (old != null || local.Members.ContainsKey(next) || next == "@layers"))
                    Record(id, i, "maskScope", mask, (oldMask?.Value ?? "None") + " -> " + (newMask?.Value ?? "None"));
            }

            void Record(string node, int index, string kind, string key, string detail)
            {
                fields.Add(key);
                item.structureReview.Add(new FigmaStructureReview { node = node, kind = kind, detail = detail,
                    before = Array.IndexOf(prior, node), after = index, source = "design" });
            }
        }

        // 每个父级的蒙版只影响其后续同级，直到遇到下一张蒙版。
        private static Dictionary<string, string> MaskScopes(FigmaLayerSnapshot tree, string[] keys)
        {
            var active = new Dictionary<string, string>();
            var scope = new Dictionary<string, string>();
            foreach (var id in keys)
            {
                var parent = (string)tree.Fields[id + "/parent"].Value;
                if (tree.Fields.ContainsKey(id + "/maskType"))
                {
                    active[parent] = id;
                    scope[id] = "None";
                }
                else scope[id] = active.TryGetValue(parent, out var mask) ? mask : "None";
            }
            return scope;
        }

        private bool Plain(FigmaLayerSnapshot tree, bool local)
        {
            // 字段关系由不可写的 @root/bindings 校验；保留原生按钮时还会检查其回调目标。
            var existing = new HashSet<string>(prior);
            var generated = new HashSet<Transform>(tree.Members.Values);
            foreach (var pair in tree.Members)
            {
                var t = pair.Value;
                if (PrefabUtility.IsPartOfPrefabInstance(t)) return false;
                if (tree.Layers.ContainsKey(pair.Key) &&
                    (!t.GetComponent<Image>() || (bool)tree.Fields[pair.Key + "/shared"].Value)) return false;
                // 保留节点可携带业务组件和子物体，目标 ID 及序列化引用由审查器跟踪。
                if (local && !removed.Contains(pair.Key)) continue;
                if (t.Cast<Transform>().Any(c => !generated.Contains(c))) return false;
                foreach (var c in t.GetComponents<Component>())
                    if (!(c is RectTransform || c is CanvasRenderer || c is CanvasGroup || c is Image ||
                        c is FigmaOpacityGroup || c is FigmaLayerBinding || c is FigmaLayerEffect || c is FigmaOpacitySource ||
                        c is Button && !local && existing.Contains(pair.Key)))
                        return false;
            }
            return true;
        }

        internal void VerifyReferences(Dictionary<string, List<string>> users)
        {
            if (audit.Scan(false, users) != referenceHash)
                throw new InvalidDataException("References changed after preflight.");
        }

        internal void VerifySaved(FigmaLayerSnapshot saved) => audit.VerifySaved(saved);

        internal void Review(Figma2UnityImportPackageResult item, FigmaLayerSnapshot local, FigmaLayerSnapshot design,
            string prefabHash, string recordHash, string approval, Dictionary<string, List<string>> users, string animationVersion)
        {
            // 只接管由这份结构清单带来的顺序冲突，其他属性冲突不能用令牌绕过。
            item.mergeConflicts.Remove("@root/order");
            if (item.mergeConflicts.Count == 0)
            {
                try
                {
                    if (item.baselineVersion != 2 || !Plain(local, true) || !Plain(design, false))
                        throw new InvalidDataException("Requires a v2 image tree without user content on removed objects.");
                    audit = new FigmaReferenceAudit(path, removed, local, item.structureReview);
                    referenceHash = audit.Scan(true, users);
                    if (item.localPrefabChanges)
                        foreach (var key in removed)
                            if (!item.pending.trustedMembers.Contains(key))
                                throw new InvalidDataException("Modified or unverified removal: " + key);
                    item.structureVersion = FigmaSharedAssets.Key("structure4|" + Application.dataPath + "|" + guid +
                        "|" + path + "|" + item.packageHash + "|" + item.inputHash + "|" + prefabHash + "|" + recordHash +
                        "|" + referenceHash + "|" + animationVersion);
                    if (approval == item.structureVersion) return;
                }
                catch (Exception ex)
                {
                    item.structureReview.Add(new FigmaStructureReview { kind = "protected", source = "local", detail = ex.Message });
                    item.mergeConflicts.Add("@root/protected");
                }
            }
            item.mergeConflicts.AddRange(removed.Select(id => id + "/removed"));
            item.mergeConflicts.AddRange(fields);
        }

        internal void Apply(FigmaLayerSnapshot design, FigmaLayerSnapshot local, Transform container)
        {
            // 按新树父先子后的顺序迁移。先救出仍保留的后代，再逆序移除旧树的剩余节点。
            var members = new Dictionary<string, Transform>(local.Members);
            foreach (var id in order)
            {
                var key = (string)design.Fields[id + "/parent"].Value;
                var parent = key == "@layers" ? container : members[key];
                if (!members.TryGetValue(id, out var t))
                {
                    var source = design.Members[id];
                    // 新组可能接收旧成员。只新建组本身，避免复制整棵树后又丢弃所有子层。
                    if (design.Layers.ContainsKey(id)) t = Object.Instantiate(source, parent, false);
                    else
                    {
                        var original = source.GetComponent<FigmaOpacityGroup>();
                        var group = FigmaSceneBuilder.CreateRectObject(source.name, parent).AddComponent<FigmaOpacityGroup>();
                        group.raycastTarget = false;
                        group.SourceId = original.SourceId;
                        group.BlendMode = original.BlendMode;
                        group.PassThrough = original.PassThrough;
                        group.rectTransform.sizeDelta = original.rectTransform.sizeDelta;
                        group.rectTransform.anchoredPosition = original.rectTransform.anchoredPosition;
                        group.GetComponent<CanvasGroup>().alpha = original.GetComponent<CanvasGroup>().alpha;
                        t = group.transform;
                    }
                    t.name = source.name;
                    members.Add(id, t);
                }
                else if (t.parent != parent) t.SetParent(parent, false);
                if (fields.Contains(id + "/maskType"))
                    t.GetComponent<FigmaOpacitySource>().MaskMode = design.Members[id].GetComponent<FigmaOpacitySource>().MaskMode;
            }
            for (int i = prior.Length - 1; i >= 0; i--)
                if (removed.Contains(prior[i])) Object.DestroyImmediate(members[prior[i]].gameObject);
        }
    }
}
