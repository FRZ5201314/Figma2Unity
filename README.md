# Figma2Unity

**English** · [简体中文](README.zh-CN.md) · [Changelog](CHANGELOG.md) · [Installation and rollback](docs/install-recovery.md)

Turn a Figma frame into a Unity UGUI hierarchy or Prefab with separate images, text and controls. A designer exports one `.figdesign.json` file with FigmaBridge. A developer can then import it offline without a token, Node.js or an AI client.

## Install from Git

Install Git and restart Unity Hub. In **Window → Package Manager → + → Add package from git URL**, paste the Gitee URL and click **Add**.

```text
https://gitee.com/furanzhang/figma2unity.git#v0.8.1
```

For an existing project, replace only the `com.frz.figma2unity` value under `dependencies` in `Packages/manifest.json`. Check that Unity resolves **0.8.1**. Unity 2019.4 users should use this patch or a later compatible version.

**[Offline tarball 0.8.1](https://github.com/FRZ5201314/Figma2Unity/releases/download/v0.8.1/com.frz.figma2unity-0.8.1.tgz)** · [Figma plugin 0.1.0](https://github.com/FRZ5201314/FigmaBridge/releases/download/v0.1.0/FigmaBridge-Plugin-v0.1.0.zip) · [Download the sample](https://raw.githubusercontent.com/FRZ5201314/Figma2Unity/v0.8.1/Tools~/Contracts/progress.figdesign.json)

![Check the frame in FigmaBridge, import the package in Unity and drive the progress bar and percentage together](docs/images/demo.webp)

This walkthrough uses the [public download panel](Tools~/Contracts/progress.figdesign.json). The released plugin UI displays a simulated selection. The importer and the 25% to 100% progress sequence were captured in Unity 2022.3.

## Your first import

1. **Prepare text resources.** After the Git install, use **Window → TextMeshPro → Import TMP Essential Resources** for editable text. For offline installation, use **Add package from tarball** in Package Manager with `com.frz.figma2unity-0.8.1.tgz`.
2. **Get a design file.** Use the sample above or extract the [FigmaBridge plugin](https://github.com/FRZ5201314/FigmaBridge/releases/download/v0.1.0/FigmaBridge-Plugin-v0.1.0.zip) to a permanent folder. In Figma Desktop, choose **Plugins → Development → Import plugin from manifest** and select `manifest.json`. Select a frame, check missing fonts and large slices, then choose **Export design package**.
3. **Set the destination.** Create or choose a Canvas. Open **Tools → Figma2Unity**, select **Design package**, set the Canvas and a new output folder, then enable **Save as Prefab**. Leave overwrite off.
4. **Check the result.** Choose **Verified fonts and glyphs**, drop one JSON file into the window and review the settings before confirming. With TMP Essentials installed, the sample produces one slider, one button and three TMP labels. Its version label intentionally uses an unavailable font and stays a PNG.

![The 0.8 importer with package actions on the left and Canvas, text and Prefab options on the right](docs/images/editor-view-en.webp)

Already have a package? After installation, skip to step 3. Legacy `.figma2unity.json` v1 and v2 files still work. For a `.figdelta.json` file, first [restore the full package](https://github.com/FRZ5201314/FigmaBridge/blob/v0.1.0/README.md#compare-and-transfer-revisions) using its exact baseline.

## Choose how to import

| Goal | Settings and checks |
| --- | --- |
| Keep the original appearance | Choose **Capture in context** in FigmaBridge, then **Apply static settings** in Unity. Text remains in PNGs and reference alpha is zero. |
| Edit copy | Map your TMP assets under **Fonts**. Verify glyphs and inspect `diagnostics.json` for fallback reasons. |
| Connect application code | For a package with a control recipe, access components by key through `FigmaScreenBindings`. Attach your own button handlers. |
| Update safely | **History** rebuilds a screen from its manifest. Preflight managed Prefab updates and check manual edits, references and conflicts before writing. |

<details>
<summary>See font mapping and the sample progress binding</summary>

![Map a font family, style and weight to a TMP asset](docs/images/editor-view-2-en.webp)

Get the bindings on the instantiated sample root. The percentage label follows the slider automatically.

```csharp
// root is the instantiated sample object.
var bindings = root.GetComponent<FigmaUiImporter.FigmaScreenBindings>();
bindings.SetProgress("progress", 0.75f);
```

</details>

## Source installation and optional AI tools

For a local checkout, select the root `package.json` with **Add package from disk**. To install the same tag from GitHub, use the following Git URL.

```text
https://github.com/FRZ5201314/Figma2Unity.git#v0.8.1
```

For batch imports or visual comparison, install Node.js 20+ and start [Unity MCP 0.5.0](Tools~/Figma2Unity.Mcp/README.md) under **Tools → Figma2Unity AI Bridge**. FigmaBridge uses port 45814, Unity uses 45813. Leave editing off for read-only checks. Enable AI export only for an approved export and switch it off afterwards.

1. Confirm the project with `figma2unity_status` and `figma2unity_list_unity_targets`. For assets only, use the returned `prefabOnlyTarget` with `savePrefab` enabled.
2. Pass the complete file paths to `figma2unity_import_packages`. Review destinations and conflicts with `dryRun=true` before applying.
3. Check missing assets with `figma2unity_get_diagnostics`. For a black and white background comparison, include a 1× frame reference at export and run `figma2unity_compare_screens` after import. The progress sample omits the reference.

<details>
<summary>Rendering and layout, including backdrops, URP, nested groups and output files</summary>

For static artwork, choose **Capture in context** in FigmaBridge, then **Apply static settings** in Unity before importing. The preset keeps text as PNGs, uses uncompressed textures, disables image raycasts and extra blur, and sets reference alpha to zero. The output, Prefab and overwrite options stay unchanged. Eligible flat image stacks use group opacity. Controls, editable text and nested layouts retain normal UGUI blending.

For a live backdrop, choose **Separate for runtime** in FigmaBridge and **Dynamic (scene and preceding UI)** in Unity. Hide the reference or set its alpha to zero. The static preset resets blur. Captured slices must be exported again in separate mode. In the Built-in pipeline each live panel reads the frame at its own draw order, including preceding UI. No root slice or tagged camera is required. Use FigmaLayerBinding to switch a layer, or FigmaLayerEffect.Configure to animate parameters.

The importer handles [13 node blend modes](docs/protocol.md) and keeps effect-bearing text as PNG. Eligible flat image groups with a bottom glass layer composite their foreground before applying group opacity. Unsupported layouts use sequential UI drawing with approximate group opacity. Budget for a framebuffer copy per independent live effect in Built-in.

**URP setup and quality.** In the camera's Universal Renderer Data, choose Add Renderer Feature and add **Figma Backdrop Feature**. Select **Dynamic (URP shared backdrop)** during import. The feature requests opaque color for camera and world-space canvases. Screen Space Overlay uses a shared copy after camera transparents, at half resolution by default. A shared capture excludes earlier Overlay UI. Global Opaque Texture can stay off. Without the feature, the original artwork remains visible. Tested on URP 12 and 14 with the Universal Renderer. HDRP retains the camera fallback. XR and 2D Renderer are untested.

Use FigmaLayerEffect.Quality to select Balanced (default, 24 samples), High (original 48 samples) or Fast (12 samples). Check fine lines and wide blur radii before using Fast.

For mobile, set `group.Resolution = FigmaCompositeResolution.HalfOnMobile` and/or `effect.Quality = FigmaBlurQuality.FastOnMobile`. Other platforms keep Full and Balanced. Half scales both axes of the whole composite subtree once, including icons and raster text. Blur radius stays in design units. Use Half and Fast for a desktop preview. `group.CachedBytes` estimates the current group's persistent color, transmission and mask storage. It excludes child groups, driver alignment and temporary buffers. Inspect text and thin strokes on the intended device.

**Independent nested groups**. Select **Independent nested groups** in FigmaBridge or request `containerStrategy: "independent"`. Use separate glass and Dynamic for live blur. Groups retain editable Image children including rasterized text. Adjust CanvasGroup alpha and FigmaOpacityGroup.BlendMode on each nested group. Changes invalidate that branch and its ancestors. Up to four eligible glass layers can combine the live camera and previous slices. A Normal isolated group made of ordinary source-over layers can forward glass behind a translucent fill. Groups with internal blend operators keep their isolation. Each sample follows a path from the uppermost glass back to the camera. One unmasked layer can use the compact transmission cache. Check `CameraGlassCount`, `UsesJointSampling` and `CachedBytes` on the root. The multi-layer path uses one extra ARGB32 map per participating layer and the highest active sample count. Range masks and partially transparent pass-through groups can fade different spans independently. Pass-through groups follow the drawing order. Internal blend operators in isolated groups run against a transparent base. The parent then blends the resulting group image.

   The root supports 13 non-Normal modes. Check `UsesLiveBlend` and `LiveBlendLayerCount`. There are four slots each for camera panes and live color operations. Intervening images and isolated groups use color slots. Separate spans also count trailing foreground layers. For example, two blended panes separated by an ordinary image have a `CameraGlassCount` of 2 and a `LiveBlendLayerCount` of 3. Excess operations can fall back to local blending while the top run remains live when possible. Camera and color paths each support four distinct spans. Identical spans share a channel. An excess span switches the whole group to local compositing.

   Only non-Normal operations need backing atlas cells. Transmission and mask weights use R8, RG16 or ARGB32 according to the span count and device support. The two-channel option starts with Unity 2021.2. Earlier panes or opaque blends may need a second sampling path in partially masked regions. The layers share a camera sample and apply color changes in sequence. Fine color detail, narrow gaps and broad radii can show approximation errors. Eligible flat URP image stacks use the same local backdrop. Pass-through groups can blend against earlier parent slices. Alpha, luminance and vector masks cover subsequent siblings until the next mask or end of the group. External content behind partially transparent slices remains approximate.

Each group permits 4,194,304 pixels and each tree permits 16,777,216 pixels of cached output plus temporary buffers. Unsupported transforms, masks or overflow can revert to ordinary UI rendering. Check IsCompositing and Revision. Prefab-only imports with None or supported Dynamic blur allow incremental updates by stable group and layer IDs. Preflight before applying changes. New child images and complete new subgroups can be inserted. Review deletion, reparenting and changes in mask scope with the [protected Prefab workflow](Tools~/Figma2Unity.Mcp/README.md#protected-prefab-sync). Recipes, baked glass and responsive layouts remain separate workflows. See the [nested contract](Tools~/Contracts/nested.figdesign.json).

The REST API tab has its own scale and slicing settings. History rebuilds previous imports and Fonts manages project mappings. The header opens AI Bridge. Narrow windows switch to a scrollable column.

See `manifest.json`, `diagnostics.json` and the optional reference image under the output folder. New packages can reuse slices in `Shared`. Keep the manifest, sync records and .meta files together. Use the paths in the manifest.

In Unity 2021.1 and later, new imports can use `FigmaFrameImage` (an `Image` subclass) for a plain background that exactly fills a clipped frame. This avoids fading its edges twice. Moving past a viewport, using soft edges or adding a shadow restores normal UGUI clipping. Incremental updates keep existing components. To compare the result, import a fresh export into a separate folder. When rolling back to a package without this script, restore the matching Prefabs and scenes as well.

</details>

<details>
<summary>AI setup, shared assets, incremental updates and the REST API</summary>

### AI Bridge (optional)

Set up FigmaBridge separately on port 45814. In its local terminal use `node src/cli.js pair` to pair the plugin. In Unity choose Tools / Figma2Unity AI Bridge, install and start the Unity service (Node.js 20+, port 45813) and configure the MCP client. Stop the old service after finishing jobs and closing old clients before upgrading.

Use figma_list_pages or figma_resolve_id, then figma_export_design. Select a project using figma2unity_status and figma2unity_list_unity_targets. Pass the exported path to figma2unity_import_packages with dryRun=true. Review conflicts before an authorized apply. Uppercase roles and old combined tools apply only to legacy clients. See the [MCP guide](Tools~/Figma2Unity.Mcp/README.md).

New Bridge pages in direct child modules such as `Assets/FigmaImports/Shop` and `Assets/FigmaImports/Home` share sprites, dynamic font copies and reusable controls in `Assets/FigmaImports/Shared`. Existing pages keep their original library. Other roots use `outputFolder/Shared`. Check `sharedFolder`, `newSprites` and `reusedSprites` in preflight. Keep the library and all `*.sha256~` and `.meta` files with the page records.

Assign unique `bindingKey` values to expose controls via `FigmaScreenBindings.Get<T>`, `SetText` and `SetProgress`. Set `percentOf` to a Slider key for a synchronized label. Use Verified mode and review any explicit TMP font substitution.

New shared PNGs normally use 22-character names such as `u_d5a51b6aed15684e.png`. The prefixes `u_` and `c_` distinguish uncompressed and compressed imports. Generated fonts and components use type prefixes and 16 hexadecimal characters with full identity and content checks. New Prefab-only pages use `UI_[Name]_[NodeId].prefab`. Existing long names keep their paths and GUIDs.

Run `figma2unity_audit_shared` on `Assets/FigmaImports` to see byte-identical files across the common library and direct modules. Review `duplicateGroups`, `duplicateBytes`, `identicalPaths`, references and integrity. Files with identical bytes may have distinct GUIDs and import settings. Cleanup stays scoped to the selected root's own library.

Use [figma2unity_cleanup_imports](Tools~/Figma2Unity.Mcp/README.md#cleanup-and-recovery) to preview unused shared assets or retire selected, unchanged Prefab imports. Review dynamic references, the exact file list and the backup location before applying.

Design handoffs can cover only part of an application. Use `figma2unity_list_imported` to locate saved design Prefabs, then [inspect reusable assets](Tools~/Figma2Unity.Mcp/README.md#reusing-design-assets) with `figma2unity_list_reusable_assets`. Compare the nested component's default sprites with page overrides. The user and AI decide how to assemble any additional screens, connect data and handle events in the project. No project registration is required.

Use `figma2unity_catalog_assets` to find shared components, sprites, fonts and Figma variant families across saved pages. For a self-contained button, card or list item, review `figma2unity_extract_component` and pass its `version` with `dryRun=false` to create an independent Prefab. The source page keeps its original hierarchy and references.

Enable `recipe.responsive` to map constraints to anchors. Preview a different page size with the `viewport` option of `render_unity` and check its `visualLayers`. At the original size, compare with the 1× reference and inspect [layer evidence](Tools~/Figma2Unity.Mcp/README.md#visual-review) under `analysis.candidates`.

For updates inspect `structureReview` and run `figma2unity_audit_shared` before reviewing retired assets. When the only conflict is a design-side sibling reorder, an approved single-page update can pass the exact `reorderVersion` as `approvedReorder`. Repeat preflight before applying.

The v2 structure review can return `structureVersion` for deletion, reparenting and mask scope changes. With `prefabReferenceVersion=1`, references to surviving objects from saved scenes, nested Prefab hosts, ScriptableObjects and local persistent events may be kept. Each instance is matched by file ID and source identity, including repeated instances. Inspect `referenceKept`, `referenceBlocked` and `protected`. References to removed objects and changes on the removed branch block the update. Renames, additions, reorder and structure changes also check relative Animator and legacy Animation paths. Review `animationKept` and `animationBlocked`. For Timeline, check `timelineKept` and `timelineBlocked` on Director bindings, exposed scene references, Animation Track clips, infinite clips and override tracks. Load scenes containing Director overrides before retrying. Clips and timelines are never rewritten. Check runtime paths separately. After explicit approval pass that value as `approvedStructure` on one `@prefab-only` update with `overwrite=true`. Run the approved dry run first. Existing nodes retain their local IDs. Shared textures remain on disk. A protected tree or a change in input requires a new review. On Unity 2021.2 and later, repeated checks reuse the in-memory reverse Prefab index while both asset database versions remain unchanged. After a restart or an asset change, preflight can verify fingerprints in `Library/Figma2Unity` for assets previously found to have no direct dependencies. Building the first cache takes extra time. A different platform, editor version or Prefab catalogue invalidates it. Prefabs and previously linked files are still queried. Applying a path or structure update bypasses both caches and rescans each asset.

Check `syncStatus`, `mergedProperties`, `preservedProperties` and `mergeConflicts` in preflight. Unchanged Prefabs skip writes. Authorized `@prefab-only` updates with `prefabSyncVersion=2` compare the last generated values, local edits and incoming design by node and property. Business components, children and persistent listeners stay on existing objects. A conflict blocks the batch. Keep shared assets, `*.sha256~`, `sync.json` and Unity metadata together. See [supported changes and recovery](Tools~/Figma2Unity.Mcp/README.md#protected-prefab-sync).

See the [MCP guide](Tools~/Figma2Unity.Mcp/README.md) for tools and troubleshooting. The [desktop fixture](Tools~/DesktopFixture/README.md) generates four sample frames in a new empty draft. If Figma Web blocks localhost requests, use the Figma desktop app.

### REST API (optional)

`Tools/Figma2Unity` → `REST API` → enter a token and File Key/URL → `加载 Figma 文件` ("Load Figma File") → select a target → `导入选中项` ("Import Selected").

Local cache is used by default; click `强制重新加载` ("Force Reload") for the latest design. When rate-limited, rebuild from a local manifest in the **Imported Projects** list.

> ⚠️ The REST image endpoint cannot hide exported descendants, so parent and child slices may overdraw. Use the offline package when this matters.

### Key Options

| Option | Default | Alternatives |
| --- | --- | --- |
| Slice mode | ExportSettings + auto fill | Marked nodes only / auto-visible / reference only |
| Container strategy | Auto | Strict ExportSettings / force expand |
| Text mode | Smart | Verified fonts and glyphs / TextMeshPro / Image |
| Prefab | Off | Scene imports use the `FigmaImport_` prefix. New Prefab-only imports use `UI_` unless a legacy path exists. |
| Overwrite scene root / Prefab | Off | When off, imports stop if the output folder already has content |

- **Font mapping**: `Assets/FigmaImports/FigmaFontMapping.asset`. Matching order: PostScript name → family + style → family + weight range → family.
- **Mapping actions**: update entries in the window (scans `Assets/FigmaImports` and the current output folder) or apply to open scenes. Unmatched fonts use `DefaultFont`; the importer does not rewrite `TMP Settings`.
- **Text conversion**: select a TEXT node with `FigmaLayerBinding` to switch between TMP and its fallback PNG in the Inspector.
- **Diagnostics**: every import writes `diagnostics.json`; REST overdraw risks are recorded in `warnings`.
- **Reference image**: recommended for slice size and position calibration; without it, PNG sizes are used as-is.

</details>

## Known Limitations

- REST parent/child slices may overdraw; prefer the Figma plugin offline package.
- Rotation, masks, group opacity and blending depend on the export strategy and rendering pipeline. Check results on the target device.
- Mixed-style text may remain a PNG. Buttons, toggles, sliders and scroll views require a matching control recipe. Connect business events in the project.
- Figma Auto Layout is not converted to Unity LayoutGroup, and nine-slice sprites are not generated automatically.
- Pages can be large; prefer importing a specific Frame.

## Notes

- Tokens are stored in `EditorPrefs`; on 429, wait for quota or use the offline package.
- For certificate errors, check your system clock, certificate chain and proxy settings or use an offline package.
- File cache lives in `Library/FigmaUiImporterCache` and is not version-controlled.
- Overwrite keeps older PNGs. Preview shared cleanup separately and review any manual exports independently.
- Re-importing the same folder requires overwrite enabled or a different output folder.
- `maxTextureSize` is capped at `8192`; for very large frames, export only the reference image or marked nodes first.

## Development

EditMode tests live in `Tests/Editor` and run from `Window / General / Test Runner`.

Coverage includes paths/manifests, slicing strategies, `clipsContent`, diagnostics, offline package validation, re-import protection, font mapping, TMP line/character spacing, and TMP ↔ PNG conversion.

Tested with the built-in pipeline on Windows in Unity 2021.3.40f1 and 2022.3.62f1. Unity 2019.4.40f1 passed package resolution and compilation checks. Full functional regression on that editor remains pending.

## Documentation

- [Installation and rollback](docs/install-recovery.md) · [Design package v1](docs/protocol.md) (Chinese)
- [Unity MCP](Tools~/Figma2Unity.Mcp/README.md) · [Changelog](CHANGELOG.md)

## License

MIT License © 2026 FRZ
