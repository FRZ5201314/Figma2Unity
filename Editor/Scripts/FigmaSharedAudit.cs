using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace FigmaUiImporter.Editor
{
    /// <summary>按需查询落盘引用。Unity 依赖图不包含离线清单、同步基线或运行时拼接的路径。</summary>
    internal static class FigmaSharedAudit
    {
        [Serializable]
        private sealed class Manifest
        {
            public string fileKey = "";
            public string selectedNodeId = "";
            public string referenceImage = "";
            public Layer[] layers = null;
        }

        [Serializable]
        private sealed class Layer
        {
            public string image = "";
            public FigmaLayerUi ui = null;
        }

        [Serializable]
        internal sealed class Entry
        {
            public string path, integrity, status;
            public int directCount, indirectCount, recordCount;
            public string[] direct, indirect, records;
            public int identicalCount;
            public string[] identicalPaths;
            public long bytes;
            [NonSerialized] internal string digest;
        }

        [Serializable]
        internal sealed class Result
        {
            public int scannedAssets, total;
            public string commonFolder;
            public int duplicateGroups;
            public long duplicateBytes;
            public bool incomplete;
            public List<string> unreadable = new List<string>();
            public List<Entry> items = new List<Entry>();
            // 页面清理需要完整的反向依赖，不能只看返回给智能体的前十二项。
            [NonSerialized] internal Dictionary<string, HashSet<string>> dependencies;
        }

        private static void Link(Dictionary<string, HashSet<string>> links, string target, string owner)
        {
            if (!links.TryGetValue(target, out var owners))
                links[target] = owners = new HashSet<string>(StringComparer.Ordinal);
            owners.Add(owner);
        }

        // 图层中的来源路径是字符串。复制、解包的对象可能已不再引用原 Prefab，但仍依赖清单做离线转换。
        private static void BindingLinks(string path, Dictionary<string, HashSet<string>> reverse)
        {
            void Track(string target)
            {
                if (!string.IsNullOrEmpty(target)) Link(reverse, target, path);
            }
            if (path.EndsWith(".prefab", StringComparison.OrdinalIgnoreCase))
            {
                var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(path);
                if (!prefab) throw new InvalidDataException("Cannot inspect layer bindings.");
                foreach (var binding in prefab.GetComponentsInChildren<FigmaLayerBinding>(true))
                {
                    Track(binding.ManifestPath);
                    Track(binding.AssetPath);
                    Track(binding.BlurInfo?.backdropAssetPath);
                }
            }
            else if (path.EndsWith(".unity", StringComparison.OrdinalIgnoreCase))
            {
                // 不打开或切换场景。包含绑定的二进制场景无法可靠查证，按扫描不完整处理。
                using (var reader = File.OpenText(path))
                {
                    if (reader.ReadLine()?.StartsWith("%YAML", StringComparison.Ordinal) != true)
                        throw new InvalidDataException("Binary scene with layer bindings.");
                    string line;
                    while ((line = reader.ReadLine()) != null)
                    {
                        var field = line.TrimStart();
                        if (!field.StartsWith("manifestPath:", StringComparison.Ordinal) &&
                            !field.StartsWith("assetPath:", StringComparison.Ordinal) &&
                            !field.StartsWith("backdropAssetPath:", StringComparison.Ordinal)) continue;
                        var value = field.Substring(field.IndexOf(':') + 1).Trim();
                        if (value.StartsWith("\"", StringComparison.Ordinal))
                            value = System.Text.RegularExpressions.Regex.Unescape(value.Trim('"'));
                        else if (value.StartsWith("'", StringComparison.Ordinal))
                            value = value.Trim('\'').Replace("''", "'");
                        Track(value);
                    }
                }
            }
        }

        // 仅核对固定格式的共享产物。清单中的路径不能成为任意文件读取入口。
        private static string Integrity(string path, out string digest)
        {
            digest = null;
            if (!File.Exists(path) || !File.Exists(path + ".meta")) return "missing";
            try
            {
                if (FigmaSharedAssets.IsSprite(path))
                {
                    FigmaSharedAssets.VerifySprite(path, out digest);
                    FigmaSharedAssets.VerifyStamp(path + ".meta");
                }
                else
                {
                    FigmaSharedAssets.VerifyStamp(path, out digest);
                    if (File.Exists(path + ".meta.sha256~")) FigmaSharedAssets.VerifyStamp(path + ".meta");
                }
                return "verified";
            }
            catch (Exception) { return "modifiedOrUnverified"; }
        }

        // 复用校验时计算的完整摘要。字节相同不代表 GUID、导入设置或引用可互换。
        private static void FindDuplicates(Result result)
        {
            foreach (var group in result.items.Where(e => e.bytes > 0 && e.digest != null)
                .GroupBy(e => (e.bytes, Path.GetExtension(e.path), e.digest)).Where(g => g.Count() > 1))
            {
                result.duplicateGroups++;
                result.duplicateBytes += group.Key.bytes * (group.Count() - 1);
                foreach (var entry in group)
                {
                    entry.identicalCount = group.Count() - 1;
                    entry.identicalPaths = group.Where(other => other != entry).Take(12).Select(other => other.path).ToArray();
                }
            }
        }

        internal static Result Scan(string folder, bool forCleanup = false)
        {
            if (string.IsNullOrWhiteSpace(folder)) throw new ArgumentException("Missing import folder.");
            folder = folder.Replace('\\', '/').TrimEnd('/');
            FigmaBridgeBatchImporter.ValidateFolder(folder);
            string common = FigmaSharedAssets.CommonFolder(folder);
            if (!AssetDatabase.IsValidFolder(folder))
                throw new ArgumentException("Expected an existing import root with Shared assets.");
            var result = new Result { commonFolder = common };
            var shared = folder + "/Shared/";
            IEnumerable<string> Children(string parent)
            {
                foreach (var directory in Directory.GetDirectories(parent))
                {
                    string child = directory.Replace('\\', '/');
                    if ((File.GetAttributes(child) & FileAttributes.ReparsePoint) != 0)
                        result.unreadable.Add(child);
                    else yield return child;
                }
            }
            // 根目录只读审计同时列出旧模块库，清理则只处理用户明确指定的那一个库。
            var roots = new List<string> { folder };
            if (folder.EndsWith("/FigmaImports", StringComparison.Ordinal))
                roots.AddRange(Children(folder).Where(child => FigmaSharedAssets.CommonFolder(child) == folder + "/Shared"));
            var libraries = new HashSet<string>(StringComparer.Ordinal) { shared };
            if (!forCleanup)
                foreach (var output in roots) libraries.Add(output + "/Shared/");
            if (!libraries.Any(p => AssetDatabase.IsValidFolder(p.TrimEnd('/'))) &&
                (common == null || !AssetDatabase.IsValidFolder(common)))
                throw new ArgumentException("Expected an existing import root with Shared assets.");
            var reverse = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
            result.dependencies = reverse;
            var records = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
            var assets = new SortedSet<string>(StringComparer.Ordinal);
            bool Managed(string path, string library)
            {
                if (string.IsNullOrEmpty(path) || !path.StartsWith(library, StringComparison.Ordinal) ||
                    path.Contains("\\") || path.Contains(":") || path.Contains("..")) return false;
                var parts = path.Substring(library.Length).Split('/');
                return parts.Length == 2 && (parts[0] == "Sprites" && FigmaSharedAssets.IsSprite(path) ||
                    parts[0] == "Prefabs" && path.EndsWith(".prefab", StringComparison.Ordinal) ||
                    parts[0] == "Fonts" && path.EndsWith(".asset", StringComparison.Ordinal));
            }
            void Record(string path, string owner)
            {
                // 子模块查询可见本页用到的公共资源，清理候选严格限定在请求目录自己的 Shared 内。
                var index = path.LastIndexOf("/Shared/", StringComparison.Ordinal);
                if (index < 0) throw new InvalidDataException("Invalid shared path.");
                var library = path.Substring(0, index + "/Shared/".Length);
                if (!libraries.Contains(library) && (forCleanup || common == null || library != common + "/")) return;
                if (!Managed(path, library)) throw new InvalidDataException("Invalid shared path.");
                assets.Add(path);
                Link(records, path, owner);
            }
            void Sprite(string token, string owner)
            {
                token = token?.Trim().Replace('\\', '/');
                if (token != null && token.StartsWith(FigmaSharedAssets.Prefix, StringComparison.Ordinal))
                    Record(FigmaSharedAssets.SpritePath(owner.Substring(0, owner.LastIndexOf('/')), token), owner);
            }

            // 扫描一次直接依赖，再反向遍历到场景和业务容器，避免对每张图重复遍历工程。
            foreach (var path in AssetDatabase.GetAllAssetPaths())
            {
                if (!(path.StartsWith("Assets/", StringComparison.Ordinal) ||
                    forCleanup && path.StartsWith("Packages/", StringComparison.Ordinal)) || AssetDatabase.IsValidFolder(path)) continue;
                result.scannedAssets++;
                if (Managed(path, shared)) assets.Add(path);
                try
                {
                    var dependencies = AssetDatabase.GetDependencies(path, false);
                    foreach (var dep in dependencies)
                        if (dep != path && dep.StartsWith("Assets/", StringComparison.Ordinal)) Link(reverse, dep, path);
                    if (forCleanup && dependencies.Any(dep => dep.EndsWith("/FigmaLayerBinding.cs", StringComparison.Ordinal)))
                        BindingLinks(path, reverse);
                    // 其他导入根的基线也可能记录此处的 Prefab。仅解析本插件格式。
                    if (forCleanup && path.StartsWith("Assets/", StringComparison.Ordinal) &&
                        path.EndsWith("/sync.json", StringComparison.Ordinal) && File.Exists(path) &&
                        !(path.StartsWith(folder + "/", StringComparison.Ordinal) &&
                          path.Substring(folder.Length + 1).Split('/').Length == 3))
                    {
                        string json = File.ReadAllText(path);
                        if (json.Contains("\"prefabPath\"") && json.Contains("\"inputHash\""))
                        {
                            var other = FigmaPrefabSync.Read(Path.GetDirectoryName(path));
                            foreach (var file in other.files) Link(reverse, file.id, path);
                        }
                    }
                }
                catch (Exception) { result.unreadable.Add(path); }
            }

            // 文件枚举还可发现尚无 Unity 资源引用的 PNG、未导入的基线和缺失的共享产物。
            foreach (var library in libraries)
            foreach (var kind in new[] { "Sprites", "Prefabs", "Fonts" })
            {
                var dir = library + kind;
                if (!Directory.Exists(dir)) continue;
                if ((File.GetAttributes(library.TrimEnd('/')) & FileAttributes.ReparsePoint) != 0 ||
                    (File.GetAttributes(dir) & FileAttributes.ReparsePoint) != 0)
                {
                    result.unreadable.Add(dir);
                    continue;
                }
                foreach (var path in Directory.GetFiles(dir).Select(p => p.Replace('\\', '/')))
                    if (Managed(path, library)) assets.Add(path);
            }
            // 公共库还要保护各模块中只被清单引用的参考图、状态图和没有 Unity 依赖的切图。
            foreach (var output in roots)
            foreach (var document in Children(output))
            foreach (var page in Children(document))
            {
                var root = page + "/";
                var manifest = root + "manifest.json";
                var sync = root + "sync.json";
                if (File.Exists(manifest))
                {
                    try
                    {
                        var data = JsonUtility.FromJson<Manifest>(File.ReadAllText(manifest));
                        if (string.IsNullOrEmpty(data.selectedNodeId) || data.layers == null)
                            throw new InvalidDataException();
                        Sprite(data.referenceImage, manifest);
                        foreach (var layer in data.layers)
                        {
                            Sprite(layer.image, manifest);
                            Sprite(layer.ui?.stateImage, manifest);
                        }
                    }
                    catch (Exception) { result.unreadable.Add(manifest); }
                }
                if (!File.Exists(sync))
                {
                    if (forCleanup && (File.Exists(manifest) || File.Exists(root + "diagnostics.json")))
                        result.unreadable.Add(sync);
                    continue;
                }
                if (!File.Exists(manifest)) result.unreadable.Add(manifest);
                try
                {
                    var baseline = FigmaPrefabSync.Read(root.TrimEnd('/'));
                    if (forCleanup)
                    {
                        var data = JsonUtility.FromJson<Manifest>(File.ReadAllText(manifest));
                        if (data.fileKey != baseline.fileKey || data.selectedNodeId != baseline.nodeId ||
                            FigmaPathUtility.BuildImportFolder(output, data.fileKey, data.selectedNodeId) + "/" != root ||
                            baseline.files.Single(f => f.id == manifest).hash != FigmaSharedAssets.Digest(manifest))
                            throw new InvalidDataException("Changed manifest or mismatched baseline.");
                        foreach (var file in baseline.files) Link(reverse, file.id, sync);
                    }
                    var library = FigmaSharedAssets.Folder(page, baseline.commonLibrary) + "/";
                    foreach (var key in baseline.sprites)
                    {
                        if (!FigmaSharedAssets.IsSpriteName(key)) throw new InvalidDataException("Invalid sprite key.");
                        Record(library + "Sprites/" + key, sync);
                    }
                    foreach (var file in baseline.files)
                        if ((file.id.StartsWith(shared, StringComparison.Ordinal) || file.id.StartsWith(library, StringComparison.Ordinal))
                            && !file.id.EndsWith(".meta", StringComparison.Ordinal))
                            Record(file.id, sync);
                }
                catch (Exception) { result.unreadable.Add(sync); }
            }

            result.total = assets.Count;
            foreach (var path in assets)
            {
                if (!reverse.TryGetValue(path, out var direct)) direct = new HashSet<string>();
                if (!records.TryGetValue(path, out var owners)) owners = new HashSet<string>();
                var seen = new HashSet<string>(direct) { path };
                var queue = new Queue<string>(direct);
                while (queue.Count > 0)
                {
                    if (!reverse.TryGetValue(queue.Dequeue(), out var parents)) continue;
                    foreach (var parent in parents) if (seen.Add(parent)) queue.Enqueue(parent);
                }
                seen.ExceptWith(direct);
                seen.Remove(path);
                // 保留总数，限制单项引用样例，避免整份工程依赖树进入智能体上下文。
                string[] Sample(IEnumerable<string> values) => values.OrderBy(x => x, StringComparer.Ordinal).Take(12).ToArray();
                var integrity = Integrity(path, out string digest);
                long bytes = 0;
                if (!forCleanup && File.Exists(path))
                {
                    try { bytes = new FileInfo(path).Length; }
                    catch (IOException) { result.unreadable.Add(path); }
                    catch (UnauthorizedAccessException) { result.unreadable.Add(path); }
                }
                result.items.Add(new Entry
                {
                    path = path, bytes = bytes, digest = digest, integrity = integrity, directCount = direct.Count, direct = Sample(direct),
                    indirectCount = seen.Count, indirect = Sample(seen), recordCount = owners.Count, records = Sample(owners),
                    status = direct.Count + owners.Count > 0 ? "referenced" : integrity != "verified" ? "unknown" : "review"
                });
            }
            if (!forCleanup) FindDuplicates(result);
            result.unreadable.Sort(StringComparer.Ordinal);
            result.incomplete = result.unreadable.Count != 0;
            if (result.incomplete)
                foreach (var item in result.items.Where(i => i.status == "review")) item.status = "unknown";
            return result;
        }
    }
}
