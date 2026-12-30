using System;
using System.Collections.Generic;
using System.Linq;
using System.IO;
using TMPro;
using UnityEditor;
using UnityEngine;

namespace FigmaUiImporter.Editor
{
    /// <summary>按导入批次检查字体。预检只读源字形，写入时在独立副本中验证实际图集。</summary>
    internal sealed class FigmaVerifiedFonts
    {
        private readonly FigmaFontMappingAsset mapping;
        private readonly string sharedFolder;
        private readonly Dictionary<TMP_FontAsset, (TMP_FontAsset font, string key)> copies =
            new Dictionary<TMP_FontAsset, (TMP_FontAsset, string)>();
        private string[] candidates;

        internal FigmaVerifiedFonts(FigmaFontMappingAsset mapping, string sharedFolder = null)
        {
            this.mapping = mapping;
            this.sharedFolder = sharedFolder;
        }

        private static string Key(string value) =>
            new string((value ?? "").Where(char.IsLetterOrDigit).ToArray()).ToLowerInvariant();

        private IEnumerable<TMP_FontAsset> Find(FigmaTextStyleInfo style, FigmaLayerUi ui)
        {
            if (mapping != null && mapping.Entries != null)
            {
                var mapped = mapping.ResolveFont(style, out _, out bool match);
                if (match && mapped != null) yield return mapped;
            }

            // 只使用同家族同样式的项目字体，排除之前生成的临时图集。
            if (candidates == null)
                candidates = AssetDatabase.FindAssets("t:TMP_FontAsset", new[] { "Assets" })
                    .Select(AssetDatabase.GUIDToAssetPath).Where(p => !p.Contains("/VerifiedFonts/") && !p.Contains("/Shared/Fonts/"))
                    .OrderBy(p => p, StringComparer.Ordinal).ToArray();
            string family = Key(style.FontFamily), face = Key(style.FontStyleName);
            foreach (var path in candidates)
            {
                var font = AssetDatabase.LoadAssetAtPath<TMP_FontAsset>(path);
                if (font == null) continue;
                string actual = Key(font.faceInfo.styleName);
                if (family.Length > 0 && Key(font.faceInfo.familyName) == family && face.Length > 0 &&
                    (face == actual || face.TrimStart("0123456789".ToCharArray()) == actual.TrimStart("0123456789".ToCharArray())
                     && face.Any(char.IsLetter) && (!char.IsDigit(face[0]) || !char.IsDigit(actual[0]))))
                    yield return font;
            }

            // 只有明确授权的候选才允许替代家族或字重，禁止把共享副本当作源字体。
            if (!string.IsNullOrEmpty(ui?.fallbackFontGuid))
            {
                string path = AssetDatabase.GUIDToAssetPath(ui.fallbackFontGuid);
                if (candidates.Contains(path))
                {
                    var fallback = AssetDatabase.LoadAssetAtPath<TMP_FontAsset>(path);
                    if (fallback != null) yield return fallback;
                }
            }
        }

        internal static string CopyPath(string folder, string source, out string key)
        {
            // 同名不同来源和源字体的新版本必须使用独立图集。
            string identity = AssetDatabase.AssetPathToGUID(source) + "_" + FigmaSharedAssets.Digest(source);
            key = FigmaSharedAssets.Key(identity);
            return FigmaSharedAssets.GeneratedPath(folder, "Font", key, identity + ".asset");
        }

        // TMP 图集满时会留下部分字形。先在非持久化字体上试排，避免污染已被其他页面引用的图集。
        private static void CheckCapacity(TMP_FontAsset font, string add)
        {
            var trial = UnityEngine.Object.Instantiate(font);
            var textures = new Texture2D[font.atlasTextures.Length];
            trial.atlasTextures = textures;
            try
            {
                for (int i = 0; i < textures.Length; i++)
                    if (font.atlasTextures[i]) textures[i] = UnityEngine.Object.Instantiate(font.atlasTextures[i]);
                trial.ReadFontAssetDefinition();
                trial.TryAddCharacters(add);
                if (add.Any(c => !trial.characterLookupTable.ContainsKey(c)))
                    throw new InvalidOperationException("atlas incomplete");
            }
            finally
            {
                // 多图集模式可能在试排时扩容，释放实际数组中的所有临时纹理。
                foreach (var texture in trial.atlasTextures)
                    if (texture && !EditorUtility.IsPersistent(texture)) UnityEngine.Object.DestroyImmediate(texture);
                UnityEngine.Object.DestroyImmediate(trial);
            }
        }

        // 首次生成失败只移除本次创建的副本。已有字体保存失败时重载落盘版本。
        private static void Recover(string created, string changed, byte[] original, string stamp)
        {
            if (created != null)
            {
                if (!AssetDatabase.DeleteAsset(created))
                {
                    File.Delete(created);
                    File.Delete(created + ".meta");
                }
                foreach (var suffix in new[] { ".sha256~", ".meta.sha256~" })
                    if (File.Exists(created + suffix)) File.Delete(created + suffix);
                return;
            }
            if (changed == null) return;
            if (original != null && (!File.Exists(changed) || FigmaSharedAssets.Digest(changed) != FigmaSharedAssets.Hash(original)))
                File.WriteAllBytes(changed, original);
            string file = changed + ".sha256~";
            if (!File.Exists(file) || File.ReadAllText(file) != stamp) File.WriteAllText(file, stamp);
            AssetDatabase.ImportAsset(changed, ImportAssetOptions.ForceSynchronousImport | ImportAssetOptions.ForceUpdate);
            // Unity 重导入只恢复序列化字段，TMP 的非序列化查询表仍可能包含本次失败的字形。
            var restored = AssetDatabase.LoadAssetAtPath<TMP_FontAsset>(changed);
            if (!restored) throw new IOException("Cannot reload font: " + changed);
            restored.ReadFontAssetDefinition();
            FigmaSharedAssets.VerifyStamp(changed);
        }

        internal TMP_FontAsset Resolve(FigmaTextStyleInfo style, string output, out string decision, FigmaLayerUi ui = null)
        {
            decision = "PNG: mixed or unsupported text";
            if (style == null || !style.IsSmartImportSafe) return null;
            string required = style.Characters + (string.IsNullOrEmpty(ui?.percentOf) ? "" : "0123456789%");
            string chars = new string(required.Where(c => !char.IsControl(c)).Distinct().ToArray());
            if (chars.Length == 0 || chars.Any(char.IsSurrogate))
            {
                decision = "PNG: unsupported character sequence";
                return null;
            }
            decision = "PNG: no matching font " + style.FontFamily + " " + style.FontStyleName;
            foreach (var font in Find(style, ui).Distinct())
            {
                bool dynamicFont = font.atlasPopulationMode == AtlasPopulationMode.Dynamic;
                char missing = chars.FirstOrDefault(c => !font.characterLookupTable.ContainsKey(c) &&
                    (!dynamicFont || font.sourceFontFile == null || !font.sourceFontFile.HasCharacter(c)));
                if (missing != 0)
                {
                    decision = "PNG: " + font.name + " missing U+" + ((int)missing).ToString("X4");
                    continue;
                }
                var verified = font;
                if (dynamicFont && !string.IsNullOrEmpty(output))
                {
                    string created = null, changed = null, stamp = null;
                    byte[] original = null;
                    try
                    {
                        if (!copies.TryGetValue(font, out var cached))
                        {
                            string folder = string.IsNullOrEmpty(sharedFolder) ? output + "/VerifiedFonts" : sharedFolder + "/Fonts";
                            FigmaPathUtility.EnsureAssetFolder(folder);
                            string source = AssetDatabase.GetAssetPath(font);

                            // 只复制已落盘的字体文件，避免 CopyAsset 触发工程内其他脏资源保存。
                            if (!source.StartsWith("Assets/", StringComparison.Ordinal) || !source.EndsWith(".asset", StringComparison.OrdinalIgnoreCase))
                                throw new InvalidOperationException("expected a local font asset");
                            // 用源文件版本和源字体标识隔离副本。跨页面只补缺字，不清空已有图集。
                            string path = CopyPath(folder, source, out var key);
                            if (!File.Exists(FigmaPathUtility.ToFullPath(path)))
                            {
                                File.Copy(FigmaPathUtility.ToFullPath(source), FigmaPathUtility.ToFullPath(path), false);
                                created = path;
                                AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceSynchronousImport);
                                FigmaSharedAssets.Stamp(path + ".meta");
                            }
                            verified = AssetDatabase.LoadAssetAtPath<TMP_FontAsset>(path);
                            if (verified == null || EditorUtility.IsDirty(verified) || verified.sourceFontFile != font.sourceFontFile || verified.atlasTextures == null ||
                                verified.atlasTextures.Any(t => t != null && AssetDatabase.GetAssetPath(t) != path) ||
                                AssetDatabase.GetAssetPath(verified.atlasTexture) != path ||
                                AssetDatabase.GetAssetPath(verified.material) != path)
                                throw new InvalidOperationException("shared atlas or material");
                            copies.Add(font, cached = (verified, key));
                        }
                        verified = cached.font;
                        string copy = AssetDatabase.GetAssetPath(verified);
                        // TMP 3.0.6 在无需补字时也会返回 false，最终以实际字形表为准。
                        string add = new string(chars.Where(c => !verified.characterLookupTable.ContainsKey(c)).ToArray());
                        if (add.Length > 0)
                        {
#if UNITY_2021_2_OR_NEWER
                            if (created == null)
                            {
                                // 不能用导入器的重载覆盖尚未保存的图集或材质。
                                if (AssetDatabase.LoadAllAssetsAtPath(copy).Any(o => o && EditorUtility.IsDirty(o)))
                                    throw new InvalidOperationException("unsaved font asset");
                                FigmaSharedAssets.VerifyStamp(copy);
                                CheckCapacity(verified, add);
                                stamp = File.ReadAllText(copy + ".sha256~");
                                changed = copy;
                            }
                            verified.TryAddCharacters(add);
                            if (chars.Any(c => !verified.characterLookupTable.ContainsKey(c)))
                                throw new InvalidOperationException("atlas incomplete");
                            // 仅在即将落盘的短暂窗口内保留原字节，写印记失败时一并还原。
                            if (changed != null) original = File.ReadAllBytes(copy);
                            EditorUtility.SetDirty(verified);
                            foreach (var atlas in verified.atlasTextures)
                                if (atlas != null) EditorUtility.SetDirty(atlas);
                            AssetDatabase.SaveAssetIfDirty(verified);
                            if (EditorUtility.IsDirty(verified)) throw new IOException("font save failed");
#else
                            // 旧编辑器不修改已有图集，直接回退到图片。
                            throw new InvalidOperationException("saving dynamic glyphs requires Unity 2021.2+");
#endif
                        }
                        if (add.Length > 0 || !File.Exists(copy + ".sha256~"))
                            FigmaSharedAssets.Stamp(copy, cached.key);
                    }
                    catch (Exception ex)
                    {
                        copies.Remove(font);
                        // 恢复本身失败时中止导入，不能把共享库异常静默降级成 PNG。
                        Recover(created, changed, original, stamp);
                        decision = "PNG: " + font.name + " " + ex.Message;
                        continue;
                    }
                }
                decision = (dynamicFont && string.IsNullOrEmpty(output) ? "TMP candidate: " : "TMP: ") + AssetDatabase.GetAssetPath(verified);
                if (!string.IsNullOrEmpty(ui?.fallbackFontGuid) && AssetDatabase.AssetPathToGUID(AssetDatabase.GetAssetPath(font)) == ui.fallbackFontGuid)
                    decision += " (approved fallback: " + font.name + " for " + style.FontFamily + " " + style.FontStyleName + ")";
                return verified;
            }
            return null;
        }
    }
}
