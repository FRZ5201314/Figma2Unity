using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace FigmaUiImporter.Editor
{
    /// <summary>共享资源只允许按内容键解析。清单不能指定任意外部路径。</summary>
    internal static class FigmaSharedAssets
    {
        internal const string Prefix = "@shared/";
        internal const string CommonPrefix = Prefix + "common/";
        private static readonly Regex SpriteKey = new Regex(@"^(?:(None|Normal)_([a-f0-9]{64})|(u|c)_([a-f0-9]{16}))\.png\z");
        private static readonly Regex CompactAsset = new Regex(@"^(Button|Image|Font|Composite)_([a-f0-9]{16})\.(prefab|asset)\z");

        internal static string Hash(byte[] bytes)
        {
            using (var sha = SHA256.Create())
                return BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-", "").ToLowerInvariant();
        }

        internal static string Key(string value) => Hash(Encoding.UTF8.GetBytes(value));
        internal static string Digest(string asset)
        {
            // 动态字库可达数十 MB，流式校验避免为每个页面分配完整文件缓冲区。
            using (var stream = File.OpenRead(FigmaPathUtility.ToFullPath(asset)))
            using (var sha = SHA256.Create())
                return BitConverter.ToString(sha.ComputeHash(stream)).Replace("-", "").ToLowerInvariant();
        }

        // Unity 忽略以 ~ 结尾的校验文件，版本管理时应与资源一并保留。
        internal static void Stamp(string path, string sourceKey = null)
        {
            string digest = Digest(path);
            // 字体补字会改变文件摘要。将稳定来源键和当前文件一起校验，旧版印记格式保持不变。
            if (CompactAsset.IsMatch(Path.GetFileName(path)))
            {
                if (string.IsNullOrEmpty(sourceKey)) throw new InvalidDataException("Missing source key: " + path);
                digest = Key(sourceKey + "|" + digest) + "|" + sourceKey;
            }
            File.WriteAllText(path + ".sha256~", digest);
        }

        internal static string VerifyStamp(string path) => VerifyStamp(path, out _);

        internal static string VerifyStamp(string path, out string digest)
        {
            digest = Digest(path);
            string stamp = path + ".sha256~";
            string saved = File.Exists(stamp) ? File.ReadAllText(stamp) : "";
            var match = CompactAsset.Match(Path.GetFileName(path));
            if (match.Success)
            {
                string[] parts = saved.Split('|');
                int length = match.Groups[1].Value == "Button" || match.Groups[1].Value == "Image" ? 32 : 64;
                if (parts.Length == 2 && parts[1].Length == length && parts[1].StartsWith(match.Groups[2].Value, StringComparison.Ordinal)
                    && parts[0] == Key(parts[1] + "|" + digest)) return parts[1];
            }
            else if (saved == digest) return null;
            throw new InvalidDataException("Modified or untracked shared asset: " + path);
        }

        /// <summary>优先复用已有 GUID。短名冲突时保留已有资源，使用完整的旧格式键。</summary>
        internal static string GeneratedPath(string folder, string kind, string key, string legacyName)
        {
            string legacy = folder + "/" + legacyName;
            string compact = folder + "/" + kind + "_" + key.Substring(0, 16) + Path.GetExtension(legacyName);
            foreach (var path in new[] { legacy, compact })
            {
                if (File.Exists(path))
                {
                    string identity = VerifyStamp(path);
                    if (File.Exists(path + ".meta.sha256~") || path == compact && kind != "Composite")
                        VerifyStamp(path + ".meta");
                    return path == legacy || identity == key ? path : legacy;
                }
                if (File.Exists(path + ".meta") || File.Exists(path + ".sha256~") || File.Exists(path + ".meta.sha256~"))
                    throw new InvalidDataException("Missing shared asset: " + path);
            }
            return compact;
        }

        /// <summary>仅 FigmaImports 的直接子模块共用上一级库。其他业务目录继续隔离。</summary>
        internal static string CommonFolder(string root)
        {
            int split = root.LastIndexOf('/');
            if (split <= 0) return null;
            string parent = root.Substring(0, split);
            return parent.EndsWith("/FigmaImports", StringComparison.Ordinal) && root.Substring(split + 1) != "Shared"
                ? parent + "/Shared" : null;
        }

        internal static string Folder(string page, bool common = false)
        {
            string[] parts = page.Replace('\\', '/').Split('/');
            if (parts.Length < 3 || parts[0] != "Assets" ||
                Array.Exists(parts, p => p.Length == 0 || p == "." || p == ".." || p.Contains(":")))
                throw new InvalidDataException("Invalid shared asset root: " + page);
            var root = string.Join("/", parts, 0, parts.Length - 2);
            if (!common) return root + "/Shared";
            return CommonFolder(root) ?? throw new InvalidDataException("Page outside a FigmaImports module: " + page);
        }

        // 旧页面的基线不含 commonLibrary，原地更新继续使用原库。只对新建页面启用跨模块共享。
        internal static string ImportFolder(string root, string fileKey, string nodeId)
        {
            var common = CommonFolder(root);
            if (common != null)
            {
                var page = FigmaPathUtility.BuildImportFolder(root, fileKey, nodeId);
                FigmaBridgeBatchImporter.ValidateFolder(page);
                if (FigmaPrefabSync.Read(page)?.commonLibrary ?? !File.Exists(page + "/manifest.json")) return common;
            }
            return root + "/Shared";
        }

        /// <summary>旧资源原地复用。短名只用于定位，完整摘要不同且原图校验通过时退回长名。</summary>
        internal static string SpriteName(string folder, TextureImporterCompressionMode mode, string hash,
            Dictionary<string, string> reservedNames = null)
        {
            var root = folder + "/Sprites/";
            var legacy = mode + "_" + hash + ".png";
            var shortName = (mode == TextureImporterCompressionMode.None ? "u_" : "c_") + hash.Substring(0, 16) + ".png";
            foreach (var name in new[] { legacy, shortName })
            {
                string path = root + name;
                if (File.Exists(path))
                {
                    var actual = VerifySprite(path);
                    return actual == hash ? name : legacy;
                }
                // 缺图时不可借用残留的 GUID 或覆盖旧的校验信息。
                if (File.Exists(path + ".meta") || File.Exists(path + ".sha256~") || File.Exists(path + ".meta.sha256~"))
                    throw new InvalidDataException("Missing shared sprite: " + path);
            }
            return reservedNames != null && reservedNames.TryGetValue(folder + "/" + shortName, out var other) && other != hash
                ? legacy : shortName;
        }

        internal static string VerifySprite(string path) => VerifySprite(path, out _);

        internal static string VerifySprite(string path, out string actual)
        {
            var match = SpriteKey.Match(Path.GetFileName(path));
            if (!match.Success) throw new InvalidDataException("Invalid shared sprite key.");
            actual = Digest(path);
            if (match.Groups[3].Success)
            {
                if (actual.StartsWith(match.Groups[4].Value, StringComparison.Ordinal) &&
                    File.Exists(path + ".sha256~") && File.ReadAllText(path + ".sha256~") == actual) return actual;
            }
            else if (actual == match.Groups[2].Value) return actual;
            throw new InvalidDataException("Modified shared sprite: " + path);
        }

        internal static string Store(string folder, TextureImporterCompressionMode mode, byte[] bytes, bool common = false)
        {
            string hash = Hash(bytes);
            string key = SpriteName(folder, mode, hash);
            string path = folder + "/Sprites/" + key;
            string full = FigmaPathUtility.ToFullPath(path);
            if (!File.Exists(full))
            {
                using (var file = new FileStream(full, FileMode.CreateNew, FileAccess.Write))
                    file.Write(bytes, 0, bytes.Length);
                if (SpriteKey.Match(key).Groups[3].Success) File.WriteAllText(full + ".sha256~", hash);
            }
            else if (VerifySprite(path) != hash) throw new IOException("Modified shared sprite: " + path);
            return (common ? CommonPrefix : Prefix) + key;
        }

        internal static string SpritePath(string page, string token)
        {
            if (token == null || !token.StartsWith(Prefix, StringComparison.Ordinal))
                throw new InvalidDataException("Invalid shared sprite token.");
            bool common = token.StartsWith(CommonPrefix, StringComparison.Ordinal);
            string key = token.Substring(common ? CommonPrefix.Length : Prefix.Length);
            if (!IsSpriteName(key)) throw new InvalidDataException("Invalid shared sprite key.");
            return Folder(page, common) + "/Sprites/" + key;
        }

        internal static string Resolve(string page, string token)
        {
            string path = SpritePath(page, token);
            VerifySprite(path);
            return path;
        }

        internal static bool IsSpriteName(string key) => !string.IsNullOrEmpty(key) && SpriteKey.IsMatch(key);

        // 离线重建保留共享资源原始压缩参数，避免改动其他页面。
        internal static bool IsSprite(string path) =>
            !string.IsNullOrEmpty(path) && path.Contains("/Shared/Sprites/") && IsSpriteName(Path.GetFileName(path));

        internal static TextureImporterCompressionMode Compression(string path, TextureImporterCompressionMode fallback)
        {
            if (!path.Contains("/Shared/Sprites/")) return fallback;
            var match = SpriteKey.Match(Path.GetFileName(path));
            if (match.Groups[3].Success)
                return match.Groups[3].Value == "u" ? TextureImporterCompressionMode.None : TextureImporterCompressionMode.Normal;
            return match.Success ? (TextureImporterCompressionMode)Enum.Parse(typeof(TextureImporterCompressionMode), match.Groups[1].Value) : fallback;
        }
    }
}
