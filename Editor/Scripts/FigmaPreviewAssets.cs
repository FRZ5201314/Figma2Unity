using System;
using System.Collections.Generic;
using System.IO;
using TMPro;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace FigmaUiImporter.Editor
{
    /// <summary>用已经过包校验的图片构建临时界面，不导入资产、不创建字体副本或共享控件。</summary>
    internal sealed class FigmaPreviewAssets : IDisposable
    {
        private readonly FigmaPluginPackageInfo info;
        private readonly FigmaImportSettings settings;
        private readonly Dictionary<string, Sprite> sprites = new Dictionary<string, Sprite>();
        private readonly Dictionary<Object, string> paths = new Dictionary<Object, string>();
        private Scene scene;

        internal FigmaPreviewAssets(FigmaPluginPackageInfo info, FigmaImportSettings settings)
        {
            this.info = info;
            this.settings = settings.PreviewSettings(this);
        }

        internal string Resolve(string token)
        {
            if (!token.StartsWith(FigmaSharedAssets.Prefix, StringComparison.Ordinal))
                throw new InvalidDataException("Invalid preview image.");
            var path = settings.SharedFolder + "/Sprites/" + token.Substring(FigmaSharedAssets.Prefix.Length);
            if (!info.PreviewImages.ContainsKey(path)) throw new InvalidDataException("Missing preview image.");
            return path;
        }

        internal byte[] Bytes(string path) => info.PreviewImages[path];
        internal bool IsShared(string nodeId) => info.SharedLayers.Contains(nodeId);

        internal Sprite SpriteFor(string path)
        {
            if (sprites.TryGetValue(path, out var sprite)) return sprite;
            var texture = new Texture2D(2, 2, TextureFormat.RGBA32, false);
            paths.Add(texture, path);
            if (!texture.LoadImage(Bytes(path))) throw new InvalidDataException("Cannot decode " + path);
            sprite = Sprite.Create(texture, new Rect(0, 0, texture.width, texture.height), Vector2.one * .5f,
                100f, 0, SpriteMeshType.FullRect);
            paths.Add(sprite, path);
            sprites.Add(path, sprite);
            return sprite;
        }

        internal string PathOf(Object asset)
        {
            if (paths.TryGetValue(asset, out var path)) return path;
            path = AssetDatabase.GetAssetPath(asset);
            // 预检使用源字体做只读判定，比较时换算成正式导入会使用的副本路径。
            if (settings.TextImportMode == FigmaTextImportMode.Verified && asset is TMP_FontAsset font &&
                font.atlasPopulationMode == AtlasPopulationMode.Dynamic)
                return FigmaVerifiedFonts.CopyPath(settings.SharedFolder + "/Fonts", path, out _);
            return path;
        }

        internal GameObject Build(string manifestPath)
        {
            var data = new FigmaImportManifestService().ParseManifest(manifestPath, info.PreviewManifest, this);
            scene = EditorSceneManager.NewPreviewScene();
            var holder = new GameObject("Canvas", typeof(RectTransform), typeof(Canvas));
            SceneManager.MoveGameObjectToScene(holder, scene);
            settings.TargetCanvas = holder.GetComponent<Canvas>();
            settings.OutputFolder = data.OutputFolder;
            settings.ImageScale = data.ImageScale;
            settings.FileKey = data.FileKey;
            settings.FontMapping = AssetDatabase.LoadAssetAtPath<FigmaFontMappingAsset>(FigmaFontMappingService.GlobalMappingAssetPath);
            return new FigmaSceneBuilder().BuildSceneObjects(settings, data.RootNode,
                settings.CreateReference ? data.ReferenceAssetPath : "", data.Layers, data.ReferenceGeometry);
        }

        public void Dispose()
        {
            if (scene.IsValid()) EditorSceneManager.ClosePreviewScene(scene);
            foreach (var sprite in sprites.Values) Object.DestroyImmediate(sprite);
            foreach (var asset in paths.Keys)
                if (asset is Texture2D) Object.DestroyImmediate(asset);
        }
    }
}
