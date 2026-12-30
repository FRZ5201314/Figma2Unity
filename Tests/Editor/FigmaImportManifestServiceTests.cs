using System.Collections.Generic;
using System.IO;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace FigmaUiImporter.Editor.Tests
{
    public sealed class FigmaImportManifestServiceTests
    {
        private const string TestFolder = "Assets/FigmaUiImporterManifestTests";

        [SetUp]
        public void SetUp()
        {
            Cleanup();
        }

        [TearDown]
        public void TearDown()
        {
            Cleanup();
        }

        [Test]
        public void SaveAndLoadManifestPreservesRootAndLayerData()
        {
            string referencePath = FigmaPathUtility.CombineAssetPath(TestFolder, "reference.png");
            string layerPath = FigmaPathUtility.CombineAssetPath(TestFolder, "layers", "icon.png");
            WritePngAsset(referencePath);
            WritePngAsset(layerPath);

            FigmaNodeInfo root = new FigmaNodeInfo();
            root.Id = "1:2";
            root.Name = "Root";
            root.Type = "FRAME";
            root.ClipsContent = false;
            root.AbsoluteBounds = new Rect(10f, 20f, 300f, 200f);
            root.HasAbsoluteBounds = true;

            ImportedLayerInfo layer = new ImportedLayerInfo();
            layer.NodeId = "3:4";
            layer.NodeName = "Icon";
            layer.NodeType = "RECTANGLE";
            layer.AssetPath = layerPath;
            layer.FigmaBounds = new Rect(30f, 40f, 50f, 60f);
            layer.AnchoredPosition = new Vector2(-95f, 40f);
            layer.SizeDelta = new Vector2(50f, 60f);
            layer.SiblingIndex = 0;
            layer.UnityObjectPath = "Canvas/FigmaImport/Layer";

            ImportedLayerInfo textLayer = new ImportedLayerInfo();
            textLayer.NodeId = "5:6";
            textLayer.NodeName = "Title";
            textLayer.NodeType = "TEXT";
            textLayer.Kind = ImportedLayerKind.Text;
            textLayer.AssetPath = layerPath;
            textLayer.FigmaBounds = new Rect(70f, 80f, 120f, 32f);
            textLayer.AnchoredPosition = new Vector2(20f, 4f);
            textLayer.SizeDelta = new Vector2(120f, 32f);
            textLayer.SiblingIndex = 1;
            textLayer.TextStyle = new FigmaTextStyleInfo();
            textLayer.TextStyle.Characters = "Hello";
            textLayer.TextStyle.FontFamily = "Inter";
            textLayer.TextStyle.FontStyleName = "Regular";
            textLayer.TextStyle.FontPostScriptName = "Inter-Regular";
            textLayer.TextStyle.FontWeight = 400;
            textLayer.TextStyle.FontSize = 18f;
            textLayer.TextStyle.LineHeightPx = 24f;
            textLayer.TextStyle.LetterSpacing = 0.5f;
            textLayer.TextStyle.Color = new Color(0.1f, 0.2f, 0.3f, 0.9f);
            textLayer.TextStyle.HorizontalAlign = "LEFT";
            textLayer.TextStyle.VerticalAlign = "TOP";

            FigmaImportSettings settings = new FigmaImportSettings();
            settings.FileKey = "fileKey";
            settings.ImageScale = 2f;
            settings.OutputFolder = TestFolder;
            settings.TextImportMode = FigmaTextImportMode.Smart;

            FigmaImportManifestService service = new FigmaImportManifestService();
            string manifestPath = service.SaveManifest(
                settings,
                root,
                TestFolder,
                referencePath,
                new List<ImportedLayerInfo> { layer, textLayer });

            FigmaManifestRebuildData data = service.LoadForRebuild(manifestPath);

            Assert.AreEqual("fileKey", data.FileKey);
            Assert.AreEqual(2f, data.ImageScale);
            Assert.AreEqual(root.Id, data.RootNode.Id);
            Assert.IsFalse(data.RootNode.ClipsContent);
            Assert.AreEqual(root.AbsoluteBounds, data.RootNode.AbsoluteBounds);
            Assert.AreEqual(referencePath, data.ReferenceAssetPath);
            Assert.AreEqual(2, data.Layers.Count);
            Assert.AreEqual(layer.AssetPath, data.Layers[0].AssetPath);
            Assert.AreEqual(layer.AnchoredPosition, data.Layers[0].AnchoredPosition);
            Assert.AreEqual(layer.SizeDelta, data.Layers[0].SizeDelta);
            Assert.AreEqual(ImportedLayerKind.Text, data.Layers[1].Kind);
            Assert.AreEqual("Hello", data.Layers[1].TextStyle.Characters);
            Assert.AreEqual("Inter", data.Layers[1].TextStyle.FontFamily);
            Assert.AreEqual("Regular", data.Layers[1].TextStyle.FontStyleName);
            Assert.AreEqual(18f, data.Layers[1].TextStyle.FontSize);
            Assert.AreEqual(0.1f, data.Layers[1].TextStyle.Color.r, 0.001f);
        }

        [Test]
        public void LoadForRebuildDefaultsLegacyManifestToClipping()
        {
            string manifestPath = FigmaPathUtility.CombineAssetPath(TestFolder, "manifest.json");
            WriteTextAsset(
                manifestPath,
                "{"
                + "\"selectedNodeId\":\"1:2\",\"selectedNodeName\":\"Root\",\"selectedNodeType\":\"FRAME\","
                + "\"rootBounds\":{\"x\":0,\"y\":0,\"width\":100,\"height\":80},"
                + "\"layers\":[]"
                + "}");

            FigmaManifestRebuildData data = new FigmaImportManifestService().LoadForRebuild(manifestPath);

            Assert.IsTrue(data.RootNode.ClipsContent);
        }

        [Test]
        public void LoadForRebuildReadsExportBounds()
        {
            string referencePath = FigmaPathUtility.CombineAssetPath(TestFolder, "reference.png");
            string layerPath = FigmaPathUtility.CombineAssetPath(TestFolder, "layers", "3_4.png");
            WritePngAsset(referencePath);
            WritePngAsset(layerPath);

            string manifestPath = FigmaPathUtility.CombineAssetPath(TestFolder, "manifest.json");
            WriteTextAsset(
                manifestPath,
                "{"
                + "\"imageScale\":1,\"selectedNodeId\":\"1:2\",\"selectedNodeName\":\"Root\",\"selectedNodeType\":\"SECTION\","
                + "\"rootBounds\":{\"x\":-3331,\"y\":42,\"width\":1920,\"height\":1080},"
                + "\"rootExportBounds\":{\"x\":-3382,\"y\":2,\"width\":2011,\"height\":1161},"
                + "\"rootExportBoundsExact\":true,"
                + "\"referenceTextureWidth\":2011,\"referenceTextureHeight\":1161,"
                + "\"referenceImage\":\"reference.png\","
                + "\"layers\":[{"
                + "\"nodeId\":\"3:4\",\"nodeName\":\"Frame\",\"type\":\"FRAME\",\"kind\":\"image\","
                + "\"image\":\"layers/3_4.png\","
                + "\"bounds\":{\"x\":-2977,\"y\":179,\"width\":1258,\"height\":798},"
                + "\"exportBounds\":{\"x\":-2977,\"y\":179,\"width\":1258,\"height\":798},"
                + "\"exportBoundsExact\":true,"
                + "\"textureWidth\":1258,\"textureHeight\":798,"
                + "\"unity\":{\"anchoredPosition\":{\"x\":23,\"y\":4},\"sizeDelta\":{\"x\":1258,\"y\":798}},"
                + "\"siblingIndex\":0,\"unityObjectPath\":\"\""
                + "}]"
                + "}");

            FigmaManifestRebuildData data = new FigmaImportManifestService().LoadForRebuild(manifestPath);

            Assert.IsTrue(data.ReferenceGeometry.HasUsableExportBounds);
            Assert.AreEqual(new Rect(-3382f, 2f, 2011f, 1161f), data.ReferenceGeometry.ExportBounds);
            Assert.IsTrue(data.ReferenceGeometry.ExportBoundsExact);
            Assert.AreEqual(new Vector2Int(2011, 1161), data.ReferenceGeometry.TextureSize);
            Assert.AreEqual(1, data.Layers.Count);
            Assert.IsTrue(data.Layers[0].HasUsableExportBounds);
            Assert.AreEqual(new Rect(-2977f, 179f, 1258f, 798f), data.Layers[0].ExportBounds);
            Assert.IsTrue(data.Layers[0].ExportBoundsExact);
            // 解析阶段仍保留 manifest 的布局尺寸/位置，由几何解析器在图片模式下改用 exportBounds。
            Assert.AreEqual(new Vector2(1258f, 798f), data.Layers[0].SizeDelta);
            Assert.AreEqual(new Vector2(23f, 4f), data.Layers[0].AnchoredPosition);
        }

        [Test]
        public void LoadForRebuildReadsBackgroundBlurMetadata()
        {
            string layerPath = FigmaPathUtility.CombineAssetPath(TestFolder, "layers", "234_192.png");
            WritePngAsset(layerPath);

            string manifestPath = FigmaPathUtility.CombineAssetPath(TestFolder, "manifest.json");
            WriteTextAsset(
                manifestPath,
                "{"
                + "\"imageScale\":1,\"selectedNodeId\":\"234:94\",\"selectedNodeName\":\"Root\",\"selectedNodeType\":\"SECTION\","
                + "\"rootBounds\":{\"x\":-3331,\"y\":42,\"width\":1920,\"height\":1080},"
                + "\"layers\":[{"
                + "\"nodeId\":\"234:192\",\"nodeName\":\"Card\",\"type\":\"FRAME\",\"kind\":\"image\","
                + "\"image\":\"layers/234_192.png\","
                + "\"bounds\":{\"x\":-2977,\"y\":179,\"width\":1258,\"height\":798},"
                + "\"layoutBounds\":{\"x\":-2977,\"y\":179,\"width\":1230,\"height\":770},"
                + "\"backgroundBlur\":{\"radius\":24,\"cornerRadius\":{\"topLeft\":12,\"topRight\":12,\"bottomRight\":12,\"bottomLeft\":12},\"backdropNodeId\":\"234:94\"},"
                + "\"unity\":{\"anchoredPosition\":{\"x\":23,\"y\":4},\"sizeDelta\":{\"x\":1258,\"y\":798}},"
                + "\"siblingIndex\":0,\"unityObjectPath\":\"\""
                + "}]"
                + "}");

            FigmaManifestRebuildData data = new FigmaImportManifestService().LoadForRebuild(manifestPath);

            Assert.AreEqual(1, data.Layers.Count);
            Assert.IsTrue(data.Layers[0].HasUsableLayoutBounds);
            Assert.AreEqual(new Rect(-2977f, 179f, 1230f, 770f), data.Layers[0].LayoutBounds);
            Assert.IsNotNull(data.Layers[0].BackgroundBlur);
            Assert.AreEqual(24f, data.Layers[0].BackgroundBlur.Radius);
            Assert.AreEqual(12f, data.Layers[0].BackgroundBlur.CornerRadii.x);
            Assert.AreEqual("234:94", data.Layers[0].BackgroundBlur.BackdropNodeId);
        }

        [Test]
        public void TryLoadTextStyleForLayerDoesNotRequireLayerAssets()
        {
            string manifestPath = FigmaPathUtility.CombineAssetPath(TestFolder, "manifest.json");
            WriteTextAsset(
                manifestPath,
                "{"
                + "\"layers\":["
                + "{\"nodeId\":\"5:6\",\"type\":\"TEXT\",\"image\":\"layers/missing.png\","
                + "\"text\":{\"characters\":\"Hello\",\"fontFamily\":\"Inter\",\"fontStyleName\":\"Regular\","
                + "\"fontPostScriptName\":\"Inter-Regular\",\"fontWeight\":400,\"fontSize\":18,"
                + "\"lineHeightPx\":24,\"letterSpacing\":0.5,"
                + "\"color\":{\"r\":0.1,\"g\":0.2,\"b\":0.3,\"a\":0.9},"
                + "\"horizontalAlign\":\"CENTER\",\"verticalAlign\":\"TOP\"}}"
                + "]}");

            FigmaImportManifestService service = new FigmaImportManifestService();
            FigmaTextStyleInfo style;
            bool found = service.TryLoadTextStyleForLayer(manifestPath, "5:6", out style);

            Assert.IsTrue(found);
            Assert.AreEqual("Hello", style.Characters);
            Assert.AreEqual("Inter", style.FontFamily);
            Assert.AreEqual("Regular", style.FontStyleName);
            Assert.AreEqual(18f, style.FontSize);
            Assert.AreEqual(24f, style.LineHeightPx);
            Assert.AreEqual(0.1f, style.Color.r, 0.001f);
            Assert.AreEqual("CENTER", style.HorizontalAlign);
        }

        [Test]
        public void TryLoadLayerForConversionReadsOneLayerWithoutCheckingAssets()
        {
            string manifestPath = FigmaPathUtility.CombineAssetPath(TestFolder, "manifest.json");
            WriteTextAsset(
                manifestPath,
                "{"
                + "\"imageScale\":2,\"selectedNodeId\":\"1:2\",\"selectedNodeName\":\"Root\",\"selectedNodeType\":\"FRAME\","
                + "\"rootBounds\":{\"x\":10,\"y\":20,\"width\":300,\"height\":200},"
                + "\"referenceImage\":\"missing-reference.png\","
                + "\"layers\":["
                + "{\"nodeId\":\"5:6\",\"nodeName\":\"Title\",\"type\":\"TEXT\",\"kind\":\"text\","
                + "\"image\":\"layers/missing.png\","
                + "\"bounds\":{\"x\":30,\"y\":40,\"width\":120,\"height\":32},"
                + "\"unity\":{\"anchoredPosition\":{\"x\":-80,\"y\":64},\"sizeDelta\":{\"x\":120,\"y\":32}},"
                + "\"text\":{\"characters\":\"Hello\",\"fontFamily\":\"Inter\",\"fontWeight\":400,\"fontSize\":18}}"
                + "]}");

            FigmaImportManifestService service = new FigmaImportManifestService();
            FigmaManifestRebuildData data;
            bool found = service.TryLoadLayerForConversion(manifestPath, "5:6", out data);

            Assert.IsTrue(found);
            Assert.AreEqual(2f, data.ImageScale);
            Assert.AreEqual("1:2", data.RootNode.Id);
            Assert.AreEqual(FigmaPathUtility.CombineAssetPath(TestFolder, "missing-reference.png"), data.ReferenceAssetPath);
            Assert.AreEqual(1, data.Layers.Count);
            Assert.AreEqual(FigmaPathUtility.CombineAssetPath(TestFolder, "layers", "missing.png"), data.Layers[0].AssetPath);
            Assert.AreEqual(new Vector2(-80f, 64f), data.Layers[0].AnchoredPosition);
            Assert.AreEqual(new Vector2(120f, 32f), data.Layers[0].SizeDelta);
            Assert.AreEqual("Hello", data.Layers[0].TextStyle.Characters);
        }

        private static void WritePngAsset(string assetPath)
        {
            string fullPath = FigmaPathUtility.ToFullPath(assetPath);
            string directory = Path.GetDirectoryName(fullPath);
            if (!Directory.Exists(directory))
            {
                Directory.CreateDirectory(directory);
            }

            // 保存 manifest 会触发 AssetDatabase.Refresh，测试资源也要能被识别。
            File.WriteAllBytes(fullPath, System.Convert.FromBase64String(FigmaPluginPackageImporterTests.PngBase64));
        }

        private static void WriteTextAsset(string assetPath, string content)
        {
            string fullPath = FigmaPathUtility.ToFullPath(assetPath);
            string directory = Path.GetDirectoryName(fullPath);
            if (!Directory.Exists(directory))
            {
                Directory.CreateDirectory(directory);
            }

            File.WriteAllText(fullPath, content);
        }

        private static void Cleanup()
        {
            AssetDatabase.DeleteAsset(TestFolder);
            string fullPath = FigmaPathUtility.ToFullPath(TestFolder);
            if (Directory.Exists(fullPath))
            {
                Directory.Delete(fullPath, true);
            }

            AssetDatabase.Refresh();
        }
    }
}
