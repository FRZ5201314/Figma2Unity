using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace FigmaUiImporter.Editor
{
    /// <summary>对照最终会写入的名称和父级，验证动画曲线仍能从播放组件找到同一对象。</summary>
    internal sealed partial class FigmaAnimationAudit
    {
        private readonly Figma2UnityImportPackageResult item;
        private readonly Transform page;
        private readonly Dictionary<Transform, string> ids;
        private readonly HashSet<Transform> removed = new HashSet<Transform>();
        private readonly HashSet<Transform> changed = new HashSet<Transform>();
        private readonly Dictionary<Transform, HashSet<string>> incoming = new Dictionary<Transform, HashSet<string>>();
        private readonly HashSet<string> stamps = new HashSet<string>();
        private readonly HashSet<string> files = new HashSet<string>();
        private readonly HashSet<string> descriptions = new HashSet<string>();
        private bool describe;
        internal string Version { get; private set; }

        internal FigmaAnimationAudit(Figma2UnityImportPackageResult item, FigmaLayerSnapshot local, FigmaLayerSnapshot design)
        {
            this.item = item;
            page = local.Root;
            ids = local.Members.ToDictionary(p => p.Value, p => p.Key);
            var writes = new HashSet<string>(item.mergedProperties);
            foreach (var pair in local.Members)
                if (!design.Members.ContainsKey(pair.Key)) removed.Add(pair.Value);
            changed.UnionWith(removed);
            foreach (var pair in design.Members)
            {
                string key = pair.Key, parent = key + "/parent";
                bool existed = local.Members.TryGetValue(key, out var current);
                bool renamed = writes.Contains(key + "/name");
                string next = (string)design.Fields[parent].Value;
                if (existed && !renamed && (string)local.Fields[parent].Value == next) continue;
                if (existed) changed.Add(current);
                // 新父级本身不存在于旧路径时，冲突只可能在它的上层入口出现。
                Transform owner;
                if (next == "@layers") owner = page.Find("Layers");
                else if (!local.Members.TryGetValue(next, out owner)) continue;
                if (!incoming.TryGetValue(owner, out var names))
                    incoming.Add(owner, names = new HashSet<string>(StringComparer.Ordinal));
                names.Add(existed && !renamed ? current.name : pair.Value.name);
            }
        }

        private Transform Source(Transform t)
        {
            if (t == page || t.IsChildOf(page)) return t;
            return PrefabUtility.IsPartOfPrefabInstance(t)
                ? PrefabUtility.GetCorrespondingObjectFromSourceAtPath(t, item.prefabPath) : null;
        }

        private void Stamp(Object obj)
        {
            string path = AssetDatabase.GetAssetPath(obj);
            if (string.IsNullOrEmpty(path) || EditorUtility.IsDirty(obj))
                throw new InvalidDataException("Unsaved animation: " + obj.name);
            if (files.Add(path)) stamps.Add(path + "|" + AssetDatabase.GetAssetDependencyHash(path));
        }

        private void Curve(Transform player, string binding, string label, string origin = "animation")
        {
            Transform target = player;
            Transform source = Source(player);
            string key = source && ids.TryGetValue(source, out var start) ? start : "@root";
            string problem = source && removed.Contains(source) ? "removed player or binding target" : null;
            foreach (var segment in binding.Length == 0 ? Array.Empty<string>() : binding.Split('/'))
            {
                Transform child = null;
                foreach (Transform candidate in target)
                {
                    if (candidate.name != segment) continue;
                    if (child) { problem = "ambiguous"; break; }
                    child = candidate;
                }
                if (problem != null) break;
                if (!child) { problem = "unresolved"; break; }
                if (source && incoming.TryGetValue(source, out var names) && names.Contains(segment))
                {
                    problem = "duplicate after update";
                    break;
                }
                target = child;
                source = Source(target);
                if (source && ids.TryGetValue(source, out var node)) key = node;
                if (source && changed.Contains(source)) { problem = "renamed, removed or moved"; break; }
            }
            string detail = label + " / " + (binding.Length == 0 ? "(self)" : binding);
            if (problem != null) detail += " (" + problem + ")";
            stamps.Add(key + "|" + detail);
            if (describe && descriptions.Add(key + "|" + detail))
                item.structureReview.Add(new FigmaStructureReview {
                    kind = origin + (problem == null ? "Kept" : "Blocked"),
                    node = key, source = origin, detail = detail
                });
            if (problem != null) throw new InvalidDataException("Animation binding requires review: " + detail);
        }

        // Timeline 的播放器可以位于另一棵树，判断关联性时检查实际轨道目标。
        private bool Related(Transform target) =>
            Source(target) || target.GetComponentsInChildren<Transform>(true).Any(t => Source(t) == page);

        private static void CheckSaved(Component player, string asset)
        {
            // 场景实例在保存后仍可能有组件脏标记，场景统一以 Scene.isDirty 为准。
            if (EditorUtility.IsPersistent(player) ? EditorUtility.IsDirty(player) : player.gameObject.scene.isDirty)
                throw new InvalidDataException("Unsaved animation player: " + asset);
        }

        private void CheckClip(Transform target, AnimationClip clip, string asset, string origin)
        {
            if (!clip) throw new InvalidDataException("Missing clip: " + asset);
            Stamp(clip);
            string label = asset + " / " + clip.name;
            var bindings = AnimationUtility.GetCurveBindings(clip)
                .Concat(AnimationUtility.GetObjectReferenceCurveBindings(clip));
            foreach (var binding in bindings.Select(b => b.path).Distinct())
                Curve(target, binding, label, origin);
        }

        private void CheckPlayer(Component player, string asset)
        {
            if (!Related(player.transform)) return;
            CheckSaved(player, asset);
            var clips = new HashSet<AnimationClip>();
            if (player is Animator animator)
            {
                var controller = animator.runtimeAnimatorController;
                if (!controller) return;
                Stamp(controller);
                clips.UnionWith(controller.animationClips);
            }
            else clips.UnionWith(AnimationUtility.GetAnimationClips(player.gameObject));

            foreach (var clip in clips) CheckClip(player.transform, clip, asset, "animation");
        }

        private void Inspect(GameObject root, string asset)
        {
            InspectDirectors(root, asset);
            foreach (var player in root.GetComponentsInChildren<Animator>(true)) CheckPlayer(player, asset);
            foreach (var player in root.GetComponentsInChildren<Animation>(true)) CheckPlayer(player, asset);
        }

        private void InspectScene(string asset)
        {
            var scene = SceneManager.GetSceneByPath(asset);
            if (scene.isLoaded)
            {
                if (scene.isDirty) throw new InvalidDataException("Unsaved scene: " + asset);
                foreach (var root in scene.GetRootGameObjects()) Inspect(root, asset);
                return;
            }
            // 不主动打开用户场景。继承的控制器已在源 Prefab 查过，场景自带播放器或覆盖需加载后才能核对。
            using (var reader = File.OpenText(asset))
            {
                if (reader.ReadLine() != "%YAML 1.1") throw new InvalidDataException("Non-text scene: " + asset);
                string line;
                while ((line = reader.ReadLine()) != null)
                    if (line.StartsWith("--- !u!95 ", StringComparison.Ordinal) ||
                        line.StartsWith("--- !u!111 ", StringComparison.Ordinal) ||
                        line.StartsWith("--- !u!320 ", StringComparison.Ordinal) ||
                        line.Contains("propertyPath: m_ExposedReferences") ||
                        line.Contains("propertyPath: m_SceneBindings") || line.Contains("propertyPath: m_PlayableAsset") ||
                        line.Contains("propertyPath: m_Controller") || line.Contains("propertyPath: m_Animation"))
                        throw new InvalidDataException("Load scene to verify animation paths: " + asset);
            }
        }

        // 与对象引用检查共用本轮的反向索引。写入前重新读取播放器与依赖，旧审批不能覆盖新动画。
        internal Dictionary<string, List<string>> Validate(bool initial, bool forceScan = false)
        {
            describe = initial;
            files.Clear();
            stamps.Clear();
            Inspect(page.gameObject, item.prefabPath);
            var users = forceScan ? FigmaHostIndex.Rebuild() : FigmaHostIndex.Dependents();
            var pending = new Queue<string>();
            var visited = new HashSet<string> { item.prefabPath };
            pending.Enqueue(item.prefabPath);
            while (pending.Count > 0)
            {
                if (!users.TryGetValue(pending.Dequeue(), out var assets)) continue;
                foreach (var asset in assets)
                {
                    if (!visited.Add(asset)) continue;
                    if (asset.EndsWith(".unity", StringComparison.OrdinalIgnoreCase)) InspectScene(asset);
                    if (!asset.EndsWith(".prefab", StringComparison.OrdinalIgnoreCase)) continue;
                    var host = AssetDatabase.LoadAssetAtPath<GameObject>(asset);
                    if (!host) throw new InvalidDataException("Unreadable Prefab: " + asset);
                    if (!host.GetComponentsInChildren<Transform>(true).Any(t => Source(t) == page)) continue;
                    Inspect(host, asset);
                    pending.Enqueue(asset);
                }
            }
            // 新放入场景的实例可能尚未出现在磁盘依赖中，普通改名也要覆盖这种情况。
            for (int i = 0; i < SceneManager.sceneCount; i++)
            {
                var scene = SceneManager.GetSceneAt(i);
                if (!scene.isLoaded || visited.Contains(scene.path)) continue;
                foreach (var root in scene.GetRootGameObjects()) Inspect(root, scene.path);
            }
            var version = FigmaSharedAssets.Key(string.Join("\n", stamps.OrderBy(s => s, StringComparer.Ordinal)));
            if (initial) Version = version;
            else if (version != Version) throw new InvalidDataException("Animation bindings changed after preflight.");
            return users;
        }
    }
}
