using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.UI;

namespace FigmaUiImporter.Editor
{
    /// <summary>从独立加载的页面提取自包含子树，原页及其共享源保持不变。</summary>
    internal static class FigmaComposite
    {
        [Serializable] private sealed class Request
        {
            public string prefabPath = "", nodeId = "", version = "";
            public bool apply = false;
        }
        [Serializable] internal sealed class Result
        {
            public string path, version;
            public bool exists, created;
            public string[] nodes;
            public List<string> keys = new List<string>();
        }

        // 跨子树的组、事件和项目引用不能随 Prefab 保存。资源引用仍指向原图和字体。
        private static void CheckReferences(Transform root)
        {
            foreach (var component in root.GetComponentsInChildren<Component>(true))
            {
                if (!component) throw new InvalidDataException("Missing component.");
                if (component is Transform) continue;
                var property = new SerializedObject(component).GetIterator();
                while (property.Next(true))
                {
                    if (property.propertyType != SerializedPropertyType.ObjectReference) continue;
                    var obj = property.objectReferenceValue;
                    if (!obj && property.objectReferenceInstanceIDValue != 0)
                        throw new InvalidDataException("Missing reference: " + property.propertyPath);
                    if (!obj || EditorUtility.IsPersistent(obj)) continue;
                    var target = obj is GameObject go ? go.transform : (obj as Component)?.transform;
                    if (target && !target.IsChildOf(root))
                        throw new InvalidDataException("External reference: " + component.name + "/" + property.propertyPath);
                }
            }
        }

        private static void CopyKeys(GameObject page, GameObject part, Result result)
        {
            var fields = page.GetComponent<FigmaScreenBindings>();
            if (!fields) return;
            var entries = new SerializedObject(fields).FindProperty("entries");
            FigmaScreenBindings local = null;
            for (int i = 0; i < entries.arraySize; i++)
            {
                var entry = entries.GetArrayElementAtIndex(i);
                var target = entry.FindPropertyRelative("target").objectReferenceValue as GameObject;
                if (!target || !target.transform.IsChildOf(part.transform)) continue;
                var slider = entry.FindPropertyRelative("percentSource").objectReferenceValue as Slider;
                if (slider && !slider.transform.IsChildOf(part.transform))
                    throw new InvalidDataException("Percentage source outside selection.");
                if (!local) local = part.AddComponent<FigmaScreenBindings>();
                var key = entry.FindPropertyRelative("key").stringValue;
                local.Register(key, target, slider);
                result.keys.Add(key);
            }
        }

        internal static string Execute(string payload)
        {
            var q = JsonUtility.FromJson<Request>(payload);
            if (string.IsNullOrEmpty(q?.nodeId)) throw new ArgumentException("Expected node ID.");
            FigmaPrefabInspection.LoadDesign(q.prefabPath, out var bindings);
            var selection = bindings.Single(b => b.NodeId == q.nodeId);
            var manifest = selection.ManifestPath;
            if (string.IsNullOrEmpty(manifest) || !manifest.EndsWith("/manifest.json", StringComparison.Ordinal))
                throw new InvalidDataException("Expected imported design manifest.");
            var folder = manifest.Substring(0, manifest.Length - "/manifest.json".Length);
            FigmaBridgeBatchImporter.ValidateFolder(folder);
            if (FigmaPrefabSync.Read(folder)?.prefabPath != q.prefabPath)
                throw new InvalidDataException("Expected original saved design page.");
            var version = FigmaSharedAssets.Key("composite1|" + q.prefabPath + "|" + q.nodeId + "|" +
                FigmaSharedAssets.Digest(q.prefabPath) + "|" + AssetDatabase.GetAssetDependencyHash(q.prefabPath));
            if (q.apply && q.version != version) throw new InvalidDataException("Preview extraction again.");
            // 提取的复合组件包含页面绑定，保留在所属模块内。
            var path = FigmaSharedAssets.GeneratedPath(FigmaSharedAssets.Folder(folder) + "/Prefabs",
                "Composite", version, "Composite_" + version + ".prefab");
            var result = new Result { path = path, version = version, exists = File.Exists(path) };
            var page = PrefabUtility.LoadPrefabContents(q.prefabPath);
            try
            {
                var part = page.transform.Find("Layers").GetComponentsInChildren<FigmaLayerBinding>(true)
                    .Single(b => b.NodeId == q.nodeId).gameObject;
                var rect = (RectTransform)part.transform;
                result.nodes = part.GetComponentsInChildren<FigmaLayerBinding>(true).Select(b => b.NodeId).ToArray();
                if (result.nodes.Length < 2 || PrefabUtility.IsPartOfPrefabInstance(part))
                    throw new InvalidDataException("Choose a non-shared parent with extracted children.");
                if (part.GetComponentsInChildren<FigmaLayerBinding>(true).Any(b => b.ManifestPath != manifest))
                    throw new InvalidDataException("Mixed design sources.");
                CheckReferences(rect);
                CopyKeys(page, part, result);
                if (q.apply && !result.exists)
                {
                    // 根锚点改为居中，保留布局大小及所有子级锚点。
                    var size = rect.rect.size;
                    rect.SetParent(null, false);
                    rect.anchorMin = rect.anchorMax = Vector2.one * .5f;
                    rect.anchoredPosition = Vector2.zero;
                    rect.sizeDelta = size;
                    FigmaPathUtility.EnsureAssetFolder(Path.GetDirectoryName(path).Replace('\\', '/'));
                    if (File.Exists(path) || !PrefabUtility.SaveAsPrefabAsset(part, path))
                        throw new IOException("Cannot create component.");
                    FigmaSharedAssets.Stamp(path, version);
                    result.created = true;
                }
                return JsonUtility.ToJson(result);
            }
            finally { PrefabUtility.UnloadPrefabContents(page); }
        }
    }
}
