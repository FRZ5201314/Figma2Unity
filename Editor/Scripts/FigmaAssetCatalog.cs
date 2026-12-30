using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEngine;

namespace FigmaUiImporter.Editor
{
    /// <summary>保留设计端组件标识与轴值，不从控件名称猜测变体。</summary>
    [Serializable]
    internal sealed class FigmaComponentOrigin
    {
        [Serializable] internal sealed class Axis { public string name = "", value = ""; }
        public string componentId = "", componentKey = "", componentName = "";
        public string setId = "", setKey = "", setName = "";
        public Axis[] properties = null;
        public bool unresolved = false;

        internal string Family(string document)
        {
            if (unresolved || string.IsNullOrEmpty(componentId)) return "";
            if (!string.IsNullOrEmpty(setKey)) return "set:" + setKey;
            if (!string.IsNullOrEmpty(setId)) return document + "/set:" + setId;
            return !string.IsNullOrEmpty(componentKey) ? "main:" + componentKey : document + "/main:" + componentId;
        }
    }

    /// <summary>按导入目录聚合真实使用位置。设计组件族与 Unity 物理资产独立分组。</summary>
    internal static class FigmaAssetCatalog
    {
        [Serializable] private sealed class Request
        {
            public string outputFolder = "", kind = "all", query = "";
            public int offset = 0, limit = 25;
        }
        [Serializable] private sealed class Manifest
        {
            public FigmaComponentOrigin origin = null;
            public Source[] layers = null;
        }
        [Serializable] private sealed class Source
        {
            public string nodeId = "";
            public FigmaComponentOrigin origin = null;
        }
        [Serializable] internal sealed class Usage
        {
            public string prefabPath, screenId, screenName, nodeId, nodeName, role, slot;
            public float width, height;
            public FigmaComponentOrigin origin;
        }
        [Serializable] internal sealed class Entry
        {
            public string kind, path, family, name;
            public int count;
            public List<Usage> uses = new List<Usage>();
        }
        [Serializable] internal sealed class Result
        {
            public int pages, total, nextOffset;
            public bool hasMore;
            public List<string> unreadable, skipped = new List<string>();
            public Entry[] items;
        }

        internal static string Execute(string payload)
        {
            var q = JsonUtility.FromJson<Request>(payload);
            if (q == null || string.IsNullOrWhiteSpace(q.outputFolder) || q.offset < 0 || q.limit < 1 || q.limit > 100)
                throw new ArgumentException("Expected import root and a valid range.");
            var list = FigmaBridgeBatchImporter.ListImported(q.outputFolder.TrimEnd('/'));
            var result = new Result { unreadable = list.unreadable };
            var index = new SortedDictionary<string, Entry>(StringComparer.Ordinal);
            foreach (var page in list.items)
            {
                if (string.IsNullOrEmpty(page.prefabPath)) { result.skipped.Add(page.manifestPath); continue; }
                try
                {
                    var manifest = JsonUtility.FromJson<Manifest>(File.ReadAllText(page.manifestPath));
                    var origins = manifest.layers.ToDictionary(s => s.nodeId, s => s.origin);
                    var root = FigmaPrefabInspection.LoadDesign(page.prefabPath, out var bindings);
                    // 手动删层、复制层或混入另一页面时，禁止整页的变体和计数进入目录。
                    if (bindings.Any(b => b.ManifestPath != page.manifestPath) || bindings.Length != origins.Count ||
                        !new HashSet<string>(bindings.Select(b => b.NodeId)).SetEquals(origins.Keys))
                        throw new InvalidDataException("Mismatched design page.");
                    var rows = bindings.Select(FigmaReusableAssets.Describe).ToArray();
                    void Add(string kind, string id, string slot, FigmaReusableAssets.Layer layer, FigmaComponentOrigin origin)
                    {
                        if (string.IsNullOrEmpty(id) || q.kind != "all" && q.kind != kind) return;
                        var key = kind + "/" + id;
                        if (!string.IsNullOrEmpty(q.query) && (key + " " + page.selectedNodeName + " " +
                            layer.nodeName + " " + layer.role + " " + slot + " " + (origin == null ? "" : JsonUtility.ToJson(origin)))
                            .IndexOf(q.query, StringComparison.OrdinalIgnoreCase) < 0) return;
                        if (!index.TryGetValue(key, out var entry))
                            index.Add(key, entry = new Entry { kind = kind, name = layer.nodeName, path = kind == "family" ? "" : id, family = kind == "family" ? id : "" });
                        // 热门图片可能被数百处引用，保留总次数和有限样例。
                        entry.count++;
                        if (entry.uses.Count < 20) entry.uses.Add(new Usage { prefabPath = page.prefabPath,
                            screenId = page.selectedNodeId, screenName = page.selectedNodeName, nodeId = layer.nodeId,
                            nodeName = layer.nodeName, role = layer.role, width = layer.width, height = layer.height,
                            slot = slot, origin = origin });
                    }
                    var rect = (RectTransform)root.transform;
                    Add("family", manifest.origin?.Family(page.fileKey), "root", new FigmaReusableAssets.Layer
                    {
                        nodeId = page.selectedNodeId, nodeName = page.selectedNodeName, role = "Root",
                        width = rect.rect.width, height = rect.rect.height
                    }, manifest.origin);
                    foreach (var layer in rows)
                    {
                        var origin = origins[layer.nodeId];
                        Add("family", origin?.Family(page.fileKey), "layer", layer, origin);
                        Add("component", layer.componentPath, "instance", layer, origin);
                        Add("font", layer.fontPath, "text", layer, origin);
                        foreach (var sprite in layer.sprites) Add("sprite", sprite.path, sprite.slot, layer, origin);
                        foreach (var sprite in layer.componentSprites)
                            if (!layer.sprites.Any(s => s.slot == sprite.slot && s.path == sprite.path))
                                Add("sprite", sprite.path, "source." + sprite.slot, layer, origin);
                    }
                    result.pages++;
                }
                catch (Exception) { result.unreadable.Add(page.manifestPath); }
            }
            // 独立提取的复合控件未必已在设计页中实例化，按实际产物补充目录。
            string folder = q.outputFolder.TrimEnd('/') + "/Shared/Prefabs";
            if ((q.kind == "all" || q.kind == "component") && Directory.Exists(folder))
            foreach (var file in Directory.GetFiles(folder, "Composite_*.prefab"))
            {
                var path = file.Replace('\\','/');
                try
                {
                    FigmaSharedAssets.VerifyStamp(path);
                    var part = UnityEditor.AssetDatabase.LoadAssetAtPath<GameObject>(path);
                    var binding = part.GetComponent<FigmaLayerBinding>();
                    var row = FigmaReusableAssets.Describe(binding);
                    if (!string.IsNullOrEmpty(q.query) && (path + " " + row.nodeName + " " + row.role)
                        .IndexOf(q.query, StringComparison.OrdinalIgnoreCase) < 0) continue;
                    if (!index.ContainsKey("component/" + path))
                        index.Add("component/" + path, new Entry { kind = "component", path = path, name = row.nodeName });
                }
                catch (Exception) { result.unreadable.Add(path); }
            }
            result.total = index.Count;
            result.items = index.Values.Skip(q.offset).Take(q.limit).ToArray();
            result.nextOffset = Math.Min(result.total, q.offset) + result.items.Length;
            result.hasMore = result.nextOffset < result.total;
            return JsonUtility.ToJson(result);
        }
    }
}
