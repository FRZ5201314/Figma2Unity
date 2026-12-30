#if UNITY_2021_2_OR_NEWER
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using UnityEditor;
using UnityEngine;

namespace FigmaUiImporter.Editor
{
    /// <summary>预检时复用已确认没有直接依赖的资源。只在 Library 记录指纹，不保存资源路径或对象。</summary>
    internal sealed class FigmaDependencyHints
    {
        private const string Folder = "Library/Figma2Unity";
        private const string FileName = Folder + "/empty-dependencies-v1.cache";
        private const int MaxBytes = 32 * 1024 * 1024;
        private readonly string scope;
        private readonly HashSet<string> previous = new HashSet<string>(StringComparer.Ordinal);
        private readonly List<string> current = new List<string>();

        internal FigmaDependencyHints(string[] paths, string data)
        {
            // 新增或恢复了曾经断开的 Prefab 时，不能只依赖引用方的导入哈希。
            var prefabs = Array.FindAll(paths, p => p.EndsWith(".prefab", StringComparison.OrdinalIgnoreCase));
            Array.Sort(prefabs, StringComparer.Ordinal);
            var catalogue = new StringBuilder(Application.unityVersion).Append('/').Append(EditorUserBuildSettings.activeBuildTarget);
            foreach (var path in prefabs)
                catalogue.Append('\n').Append(AssetDatabase.AssetPathToGUID(path)).Append(path);
            scope = FigmaSharedAssets.Key(catalogue.ToString());
            if (string.IsNullOrEmpty(data) || data.Length < 65 || data[64] != '\n') return;
            var body = data.Substring(65);
            if (FigmaSharedAssets.Key(scope + body) != data.Substring(0, 64)) return;
            foreach (var token in body.Split('\n'))
                if (token.Length == 32) previous.Add(token);
        }

        internal static FigmaDependencyHints Read(string[] paths)
        {
            string data = null;
            try
            {
                var file = new FileInfo(FileName);
                if (file.Exists && file.Length <= MaxBytes && SafePath()) data = File.ReadAllText(FileName);
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                // 缓存不可读时仍查询资源库。
            }
            return new FigmaDependencyHints(paths, data);
        }

        private static bool SafePath()
        {
            bool Link(string path) => (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0;
            return !Link("Library") && (!Directory.Exists(Folder) || !Link(Folder)) && (!File.Exists(FileName) || !Link(FileName));
        }

        // Prefab 本体始终查库。资源移动、重新导入、切换 GUID 或无有效哈希时都要重新验证。
        internal bool TryReuse(string path, out string token)
        {
            token = null;
            if (path.EndsWith(".prefab", StringComparison.OrdinalIgnoreCase)) return false;
            string guid = AssetDatabase.AssetPathToGUID(path);
            if (string.IsNullOrEmpty(guid)) return false;
            var hash = AssetDatabase.GetAssetDependencyHash(path);
            if (!hash.isValid) return false;
            token = Hash128.Compute(path + "\n" + guid + hash).ToString();
            if (!previous.Contains(token)) return false;
            Record(token);
            return true;
        }

        internal void Record(string token)
        {
            if (token != null && current.Count < (MaxBytes - 65) / 33) current.Add(token);
        }

        internal string Encode()
        {
            // 校验覆盖整个文件和 Prefab 清单。中断或损坏的内容下次直接忽略。
            string body = string.Join("\n", current);
            return FigmaSharedAssets.Key(scope + body) + "\n" + body;
        }

        internal void Publish()
        {
            if (previous.SetEquals(current)) return;
            try
            {
                if (!SafePath()) return;
                Directory.CreateDirectory(Folder);
                File.WriteAllText(FileName, Encode());
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                // 只读工程可以继续使用内存索引。
            }
        }
    }
}
#endif
