using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using UnityEditor;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace FigmaUiImporter.Editor
{
    /// <summary>按完整预检计划隔离受管导入产物。只移动验证过的文件，不递归删除目录。</summary>
    internal static class FigmaImportCleanup
    {
        [Serializable]
        internal sealed class Request
        {
            public string projectPath, outputFolder, version;
            public string[] assetNames, manifestPaths;
            public bool apply;
        }

        [Serializable]
        internal sealed class Candidate
        {
            public string target, path;
            public string[] files;
            public long bytes;
        }

        [Serializable]
        internal sealed class Result
        {
            public bool dryRun, applied;
            public string version, backupPath;
            public long bytes;
            public int scannedAssets, remaining, referenced;
            public List<string> blockers = new List<string>();
            public List<string> protectedItems = new List<string>();
            public List<Candidate> candidates = new List<Candidate>();
        }

        // 只接收生成器可能写出的名字。提取的 Composite 为用户主动保存的组件，始终保留。
        private static readonly Regex ComponentName = new Regex(@"^(Button|Image)_(?:[0-9a-f]{16}|[0-9a-f]{32})\.prefab\z");
        private static readonly Regex FontName = new Regex(@"^(?:Font_[0-9a-f]{16}|[0-9a-f]{32}_[0-9a-f]{64})\.asset\z");

        private static bool ManagedName(string name) => !string.IsNullOrEmpty(name) &&
            (FigmaSharedAssets.IsSpriteName(name) || ComponentName.IsMatch(name) || FontName.IsMatch(name));

        private static void CheckPath(string path)
        {
            if (string.IsNullOrEmpty(path) || !path.StartsWith("Assets/", StringComparison.Ordinal) ||
                path.Contains("\\") || path.EndsWith("/", StringComparison.Ordinal))
                throw new ArgumentException("Expected an explicit Assets subfolder or asset.");
            FigmaBridgeBatchImporter.ValidateFolder(path);
            // 同时拒绝软链接及 Windows 联接点，防止隔离操作越过工程边界。
            string current = "";
            foreach (var part in path.Split('/'))
            {
                current = current.Length == 0 ? part : current + "/" + part;
                if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                    throw new IOException("Linked path: " + current);
            }
        }

        // Unity 查询字形时会标记导入器生成的图集。它不能持有 Prefab 引用，也不是可保存的贴图资产。
        private static bool IsImportedGlyphTexture(UnityEngine.Object obj, string path)
        {
            return obj is Texture2D && AssetDatabase.IsSubAsset(obj) && !AssetDatabase.IsNativeAsset(obj) &&
                AssetDatabase.GetMainAssetTypeAtPath(path) == typeof(Font) &&
                AssetImporter.GetAtPath(path) is TrueTypeFontImporter importer && !EditorUtility.IsDirty(importer);
        }

        /// <summary>结构调整与清理之前核对场景和未保存资产，检查过程中不写盘或清除脏标记。</summary>
        internal static void CheckEditor(Result result)
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode || EditorApplication.isCompiling || EditorApplication.isUpdating)
                result.blockers.Add("Wait for an idle editor in Edit Mode.");
#if UNITY_2021_2_OR_NEWER
            if (UnityEditor.SceneManagement.PrefabStageUtility.GetCurrentPrefabStage() != null)
#else
            if (UnityEditor.Experimental.SceneManagement.PrefabStageUtility.GetCurrentPrefabStage() != null)
#endif
                result.blockers.Add("Close Prefab Mode.");
            for (int i = 0; i < SceneManager.sceneCount; i++)
            {
                var scene = SceneManager.GetSceneAt(i);
                if (scene.isDirty) result.blockers.Add("Unsaved scene: " + scene.name);
            }
            var dirty = new HashSet<string>();
            foreach (var obj in Resources.FindObjectsOfTypeAll<UnityEngine.Object>())
            {
                // TMP 等着色器在导入后会保持脏标记，Shader 源文件不保存场景或切图对象引用。
                if (!obj || obj is Shader || !EditorUtility.IsPersistent(obj) || !EditorUtility.IsDirty(obj)) continue;
                var path = AssetDatabase.GetAssetPath(obj);
                if (path.StartsWith("Assets/", StringComparison.Ordinal) && !IsImportedGlyphTexture(obj, path))
                    dirty.Add(path);
            }
            result.blockers.AddRange(dirty.OrderBy(p => p, StringComparer.Ordinal).Take(12).Select(p => "Unsaved asset: " + p));
        }

        private static Candidate Shared(FigmaSharedAudit.Entry entry)
        {
            string path = entry.path;
            if (entry.status != "review" || entry.integrity != "verified")
                throw new InvalidOperationException(entry.status + " / " + entry.integrity);
            CheckPath(path);
            FigmaSharedAssets.VerifyStamp(path + ".meta");
            var files = new List<string> {path, path + ".meta", path + ".meta.sha256~"};
            if (File.Exists(path + ".sha256~"))
            {
                FigmaSharedAssets.VerifyStamp(path);
                files.Add(path + ".sha256~");
            }
            return new Candidate { target = Path.GetFileName(path), path = path, files = files.ToArray() };
        }

        // 页面来源、输出路径、Prefab 内绑定和同步基线必须互相对应，不能直接采信 sync.json 中的文件列表。
        private static Candidate Page(string root, string manifest, FigmaSharedAudit.Result audit)
        {
            CheckPath(manifest);
            var folder = Path.GetDirectoryName(manifest).Replace('\\', '/');
            var id = JsonUtility.FromJson<Figma2UnityManifestSummary>(File.ReadAllText(manifest));
            var record = FigmaPrefabSync.Read(folder);
            if (record == null || record.version != 2 || record.hasOverrides ||
                record.nodeId != id.selectedNodeId || record.fileKey != id.fileKey ||
                folder != FigmaPathUtility.BuildImportFolder(root, id.fileKey, id.selectedNodeId))
                throw new InvalidDataException("Requires an unchanged prefab-only import with a v2 baseline.");
            string prefab = record.prefabPath;
            CheckPath(prefab);
            // 清理沿用同步的初始命名，设计改名不触发磁盘迁移。
            string sourceName = string.IsNullOrEmpty(record.prefabSourceName) ? id.selectedNodeName : record.prefabSourceName;
            if (prefab != FigmaPathUtility.BuildPrefabAssetPath(Path.GetDirectoryName(prefab), sourceName, id.selectedNodeId, true) ||
                prefab.StartsWith(root + "/Shared/", StringComparison.Ordinal))
                throw new InvalidDataException("Unexpected page Prefab path.");
            FigmaPrefabInspection.LoadDesign(prefab, out var bindings);
            if (bindings.Any(b => b.ManifestPath != manifest))
                throw new InvalidDataException("Different Prefab source.");
            var item = new Figma2UnityImportPackageResult
            {
                outputFolder = folder, manifestPath = manifest, prefabPath = prefab,
                diagnosticReportPath = folder + "/diagnostics.json"
            };
            FigmaPrefabSync.Verify(item, record);
            if (item.localPrefabChanges) throw new InvalidDataException("Local Prefab changes.");
            var sync = folder + "/sync.json";
            var files = new[] {prefab, manifest, item.diagnosticReportPath, sync}
                .SelectMany(p => new[] {p, p + ".meta"}).ToArray();
            if (Directory.GetFileSystemEntries(folder).Any(p => !files.Contains(p.Replace('\\', '/'))))
                throw new InvalidDataException("Unexpected page files.");
            foreach (var path in files)
                if (audit.dependencies.TryGetValue(path, out var owners))
                    foreach (var owner in owners)
                        if (!files.Contains(owner)) throw new InvalidDataException("Referenced by " + owner);
            return new Candidate { target = manifest, path = prefab, files = files };
        }

        private static string Snapshot(Candidate item)
        {
            var hashes = new List<string>();
            item.bytes = 0;
            foreach (var path in item.files)
            {
                CheckPath(path);
                if ((File.GetAttributes(path) & FileAttributes.ReadOnly) != 0)
                    throw new IOException("Read-only: " + path);
                if (!path.EndsWith(".meta", StringComparison.Ordinal) && !path.EndsWith("~", StringComparison.Ordinal))
                {
                    string guid = AssetDatabase.AssetPathToGUID(path);
                    if (string.IsNullOrEmpty(guid) || AssetDatabase.GUIDToAssetPath(guid) != path)
                        throw new InvalidDataException("Unrecognized Unity asset: " + path);
                }
                hashes.Add(path + "\n" + FigmaSharedAssets.Digest(path));
                item.bytes += new FileInfo(path).Length;
            }
            return FigmaSharedAssets.Key(string.Join("\n", hashes));
        }

        /// <summary>同一入口处理预检和执行。未显式携带 apply、版本和目标清单时不会移动任何文件。</summary>
        internal static string Execute(string payload)
        {
            var q = JsonUtility.FromJson<Request>(payload);
            string project = Directory.GetParent(Application.dataPath).FullName.Replace('\\', '/');
            if (q?.projectPath?.Replace('\\', '/') != project) throw new ArgumentException("Wrong Unity project.");
            var root = q.outputFolder;
            CheckPath(root);
            // 模块页面可能完全使用上一级资源。不能以模块名移走公共库中的文件。
            if (Directory.Exists(root + "/Shared")) CheckPath(root + "/Shared");
            else if (FigmaSharedAssets.CommonFolder(root) is string common) CheckPath(common);
            else throw new ArgumentException("Missing Shared folder.");
            foreach (var dir in Directory.GetDirectories(root))
            {
                CheckPath(dir.Replace('\\', '/'));
                foreach (var child in Directory.GetDirectories(dir))
                    CheckPath(child.Replace('\\', '/'));
            }
            bool pages = q.manifestPaths != null && q.manifestPaths.Length > 0;
            if (pages && q.assetNames != null && q.assetNames.Length > 0)
                throw new ArgumentException("Select either pages or shared assets.");
            var targets = pages ? q.manifestPaths : q.assetNames ?? Array.Empty<string>();
            if (targets.Length > (pages ? 50 : 100) || targets.Distinct().Count() != targets.Length ||
                q.apply && (targets.Length == 0 || string.IsNullOrEmpty(q.version)))
                throw new ArgumentException("Preview an explicit set of cleanup targets first.");
            foreach (string target in targets)
            {
                if (pages ? string.IsNullOrEmpty(target) || !target.StartsWith(root + "/", StringComparison.Ordinal) ||
                    !target.EndsWith("/manifest.json", StringComparison.Ordinal) ||
                    target.Substring(root.Length + 1).Split('/').Length != 3 : !ManagedName(target))
                    throw new ArgumentException("Invalid cleanup target.");
                if (pages) FigmaBridgeBatchImporter.ValidateFolder(target);
            }

            var result = new Result {dryRun = !q.apply};
            // 执行前重建已落盘依赖图，避免使用上次扫描时的缓存。绝不为清理保存场景或项目资源。
            CheckEditor(result);
            if (q.apply && result.blockers.Count == 0)
            {
                AssetDatabase.Refresh(ImportAssetOptions.ForceSynchronousImport);
                CheckEditor(result);
            }
            if (result.blockers.Count == 0)
            {
                var audit = FigmaSharedAudit.Scan(root, true);
                result.scannedAssets = audit.scannedAssets;
                result.blockers.AddRange(audit.unreadable.Select(path => "Incomplete scan: " + path));
                if (!audit.incomplete) BuildPlan(q, result, audit, pages, targets);
            }
            if (q.apply)
            {
                if (result.blockers.Count != 0 || result.candidates.Count != targets.Length ||
                    result.version != q.version || result.protectedItems.Count != 0)
                    throw new InvalidOperationException("Cleanup targets changed or protected. Preview again. " +
                        string.Join(" ", result.blockers.Concat(result.protectedItems).Take(3)));
                Quarantine(result);
            }
            return JsonUtility.ToJson(result);
        }

        private static void BuildPlan(Request q, Result result, FigmaSharedAudit.Result audit, bool pages, string[] targets)
        {
            var hashes = new List<string> { q.projectPath.Replace('\\', '/'), q.outputFolder, pages ? "pages" : "shared" };
            var shared = audit.items.Where(e => ManagedName(Path.GetFileName(e.path))).ToDictionary(e => Path.GetFileName(e.path));
            if (!pages && targets.Length == 0)
            {
                result.referenced = shared.Values.Count(e => e.status == "referenced");
                targets = shared.Where(pair => pair.Value.status != "referenced").Select(pair => pair.Key).ToArray();
            }
            foreach (var target in targets.OrderBy(s => s, StringComparer.Ordinal))
            {
                try
                {
                    if (!pages && !shared.ContainsKey(target)) throw new InvalidDataException("Not found.");
                    var item = pages ? Page(q.outputFolder, target, audit) : Shared(shared[target]);
                    if (result.candidates.Count == 100) { result.remaining++; continue; }
                    hashes.Add(Snapshot(item));
                    result.bytes += item.bytes;
                    result.candidates.Add(item);
                }
                catch (Exception ex) { result.protectedItems.Add(target + " — " + ex.Message); }
            }
            if (result.candidates.Count > 0 && (!q.apply || result.protectedItems.Count == 0))
                result.version = FigmaSharedAssets.Key(string.Join("\n", hashes));
        }

        // 备份保留 Assets 相对路径与原始 GUID。移动失败按相反顺序回滚，绝不覆盖期间新建的文件。
        private static void Quarantine(Result result)
        {
            // 备份目录也必须留在工程内，避免把产物转移到重定向的目录。
            foreach (var dir in new[] { "Library", "Library/Figma2Unity", "Library/Figma2Unity/Cleanup" })
                if (Directory.Exists(dir) && (File.GetAttributes(dir) & FileAttributes.ReparsePoint) != 0)
                    throw new IOException("Linked backup folder: " + dir);
            string backup = "Library/Figma2Unity/Cleanup/" + Guid.NewGuid().ToString("N");
            var moved = new Stack<string>();
            AssetDatabase.StartAssetEditing();
            try
            {
                foreach (var file in result.candidates.SelectMany(item => item.files))
                {
                    string destination = backup + "/" + file;
                    Directory.CreateDirectory(Path.GetDirectoryName(destination));
                    File.Move(file, destination);
                    moved.Push(file);
                }
                result.applied = true;
                result.backupPath = backup;
            }
            catch (Exception failure)
            {
                var errors = new List<string>();
                foreach (var file in moved)
                {
                    try { File.Move(backup + "/" + file, file); }
                    catch (Exception ex) { errors.Add(ex.Message); }
                }
                throw new IOException("Cleanup interrupted. Check " + backup + ". " + failure.Message + " " + string.Join(" ", errors));
            }
            finally
            {
                AssetDatabase.StopAssetEditing();
                AssetDatabase.Refresh(ImportAssetOptions.ForceSynchronousImport);
            }
        }
    }
}
