# Figma2Unity MCP

## Setup

This is the Unity consumer. Install Node.js 20+ and the Unity package. Use Tools / Figma2Unity AI Bridge to install and start the service and configure a client. For development, run npm ci in Tools~/Figma2Unity.Mcp and register node with the absolute path to src/server.js. The Unity service uses port 45813. It only registers Unity tools by default and no longer deploys a Figma plugin. Close old clients and stop the previous service before upgrading.

FigmaBridge is installed independently from its own checkout and uses port 45814. Its MCP exports .figdesign.json with figma_export_design. Pass the returned absolute path in packages to figma2unity_import_packages after selecting the exact project and target with figma2unity_status and figma2unity_list_unity_targets. Preflight is the default. Set dryRun=false explicitly for authorized imports. Offline v1/v2 .figma2unity.json is still supported. Source IDs can also be used directly with figma2unity_list_imported.

## Legacy compatibility

For migration only, set FIGMA2UNITY_LEGACY=1 in the environment of the source service and CLI clients before startup to re-enable the previous combined tool list. It requires an already installed legacy exporter. Do not run both profiles on the same port. The sections below about Figma pairing, discovery, validation and export are historical instructions for the legacy profile. Import, diagnostics, asset management and synchronization remain available in both profiles.

## Copied IDs in the legacy profile

Pass one plugin ID at a time to `figma2unity_resolve_id` as `id`. Add `projectPath` and `outputFolder` to include history. Keep its exact `clientId` and `documentId`. For a file (F2U-F), list pages. For a page (F2U-P), use the returned native pageId as the list_screens filter. For a node (F2U-N), inspect that exact nodeId. A layer with `canImportScreen=false` can be inspected as a resource. Screen plans accept frames, instances and components.

Pass the copied ID as top-level `sourceId` to validate_plan. Reuse its exportArgs, including expectedDocumentId. An ID is a locator. It carries no authorization to read a file or overwrite an asset. Explicit pairing and the normal update checks still apply. The sourceId inside a recipe layer continues to mean a native Figma asset node.

For offline history pass `sourceId` to list_imported. Check `unknownPage` for older manifests without sourcePageId. Matches are scoped to one output folder. For historical local aliases use the same explicit documentAlias with resolve_id, list_pages, validate_plan and export_screens. A copy made without a native file key can inherit document metadata. Rotate the ID on the duplicate only. Two connected files with the same ID block resolution.

## MCP tools

The default 0.5 service provides 14 tools. The eight rows marked legacy require the combined profile. Modern design tools belong to FigmaBridge and use the figma_ prefix.

| Tool | Purpose |
| --- | --- |
| `figma2unity_status` | Unity service, connected editors and recent jobs. Call first. |
| `figma2unity_resolve_id` | **Legacy** Locate a copied file, page or node ID and optionally read prior imports in one Unity project. |
| `figma2unity_list_pages` | **Legacy** Get a lightweight page index and the resolved documentId. |
| `figma2unity_list_screens` | **Legacy** Discover screens inside nested sections and groups. Follow nextCursor and check pageErrors on each response. |
| `figma2unity_get_screen_details` | **Legacy** Read a bounded tree of visible layers. Use a child ID when truncated. |
| `figma2unity_render_screens` | **Legacy** Render selected node ids to PNG through the plugin's `exportAsync`; returns images and cached paths. |
| `figma2unity_analyze_screen` | **Legacy** Analyze one Frame, suggest background treatment and pair same-page assets by visual and textual evidence. |
| `figma2unity_render_unity` | Render with the reference disabled. Optionally resize the page and inspect measured visualLayers. |
| `figma2unity_get_diagnostics` | Count actual controls, text and missing sprites, and inspect per-layer import decisions. |
| `figma2unity_compare_screens` | Render again and compare with the imported 1× reference. Return metrics, top regions, a diff PNG and ranked layer evidence. |
| `figma2unity_export_screens` | **Legacy** Export selected node IDs as packages in a new job subfolder under Outbox or outputDir. |
| `figma2unity_list_unity_targets` | List loaded scenes, canvases (`canvasPath`), and existing `FigmaImport_*` roots. |
| `figma2unity_list_imported` | Read manifest identities from the outputFolder / fileKey / nodeId directory structure. Check unreadable paths. |
| `figma2unity_extract_component` | Preview a bound subtree by projectPath, prefabPath and nodeId. Use the returned version with dryRun=false to create a self-contained shared Prefab. |
| `figma2unity_catalog_assets` | Group saved pages by component, sprite, font or Figma variant family in one import root. |
| `figma2unity_list_reusable_assets` | Read layer names, component Prefabs, instance and source sprite slots and TMP fonts from one saved design Prefab. |
| `figma2unity_audit_shared` | Inspect saved Assets dependencies, shared asset integrity, manifests and sync records. |
| `figma2unity_cleanup_imports` | Preview unused managed assets or selected saved Prefab imports. Quarantine the reviewed set with its original metadata. |
| `figma2unity_validate_plan` | **Legacy** Check selected IDs and names against Figma, the target Canvas and previous imports. Returns separate create and update batches without writing files. |
| `figma2unity_import_packages` | Validate a batch with dryRun or apply it. Set background to true to return a jobId immediately. |
| `figma2unity_job_status` | Inspect a job or recover an import checkpoint with projectPath after restart. |
| `figma2unity_cancel` | Cancel a job at the next package boundary. |

## Importing a design package

1. In FigmaBridge, use figma_status and figma_get_selection or figma_resolve_id. Inspect the target. After enabling export in the plugin call figma_export_design for the exact client, document, page and node. Skip this step for existing packages.
2. In Unity, call figma2unity_status and figma2unity_list_unity_targets. Select the absolute project path and either a Canvas or the returned prefabOnlyTarget. Check figma2unity_list_imported under the intended output folder.
3. Call figma2unity_import_packages with the exported absolute paths in packages, the projectPath, targetCanvasPath, independent outputFolder and prefabFolder, savePrefab=true and dryRun=true. For visual review choose scale 1 at export, createReference=true and referenceAlpha=0.
4. Check the target, fonts, conflicts and existing files. For an authorized creation repeat with dryRun=false. Check every result and render the saved Prefab with its reference disabled. A failed execution can leave partial output. Recheck the files before retrying.

## Typical legacy flow

1. Call status with includeToken=false. Pin clientId and projectPath. Read list_pages, then list_screens with pageId and an optional cursor. totalScreens counts the current response. A page error means the scan is incomplete even if later pages succeed.
2. Review screen details and thumbnails. Call list_unity_targets and list_imported. Prefer the native document key or saved plugin identity. With neither identity nor an explicit alias, the fallback lasts one plugin session.
3. Use the [plan example](#legacy-import-plan-example) inside the plan argument to validate_plan. Select at most 50 create/update items. Set allowUpdate only for authorized updates. Other actions stay in deferred.
4. Use each batch's exportArgs with export_screens. Check every ID and the documentId, then add the exported absolute package paths as packages to preflightArgs. Call import_packages with dryRun=true. Unity decodes every PNG and checks output conflicts without writing Unity assets.
5. After a successful preview, use the same arguments with dryRun=false for authorized changes. With background=true poll job_status and inspect result.results. A new batch checks for unsaved scene changes again. Scene changes are left unsaved. Unity Undo does not restore files.
6. Check each state. A failed preflight prevents all writes. An execution error or cancellation stops subsequent packages and can leave earlier assets in place. Inspect the scene and files before retrying an unconfirmed result. A job timeout does not imply rollback.

### Recover an interrupted import

With MCP 0.5 and `importRecoveryVersion=1` from list_unity_targets, Unity checkpoints authorized writes under Library/Figma2Unity/Imports after preflight. Preserve the original packages and settings. Clearing Library removes this history.

1. Reconnect the same project. Call job_status with projectPath alone for the latest 20 IDs, then with projectPath and jobId. Check the zero-based indices in checkpoint.entries. A record can be in progress, so wait for the original operation to finish. A pending or skipped package has no confirmed write. A failed or unconfirmed one needs disk inspection. A restored update was rolled back.
2. Repeat import_packages with the complete original ordered paths, projectPath, settings, `resumeJobId` set to that ID and `dryRun=true`. Check previousState, syncStatus and all errors. Review unsaved scene changes separately. Do not automatically allow dirty scenes. Missing outputs, changed inputs, unmatched settings or partial files can block the entire retry.
3. After approval, repeat with dryRun=false. The retry has its own job ID. Verified completed outputs return unchanged. No automatic deletion or scene saving occurs. Never pass a recovery request to a pre-0.5 service.

## Business project trials

- For an asset-only import, set `targetCanvasPath` to the exact `prefabOnlyTarget` returned by `list_unity_targets` and enable `savePrefab`. Choose independent output and prefab folders. Unity builds the hierarchy in a disposable preview scene, leaves `rootObjectPath` empty and reads existing font mappings without updating them. Normal canvas imports keep their previous behavior.
- Inspect `textLayerCount` and `imageLayerCount` for source layers, and `decodedImageCount` for all PNG assets including the reference. Review `unmappedFonts`, `transparentImages`, `opaqueBackgrounds` and `warnings` before applying. A mapping does not guarantee glyph coverage. Fully transparent assets and overlapping backgrounds are retained.
- Review layer order and effects in figma_get_screen_details. For an approved static background, figma_export_design accepts bakeBackgroundThrough with the last consecutive static rectangle or vector child. Preserve foreground slices. Compare on two backgrounds because backdrop blur and translucent groups can still differ.

## Reviewing a single Frame

Use figma_analyze_screen with clientId, pageId, nodeId and optionally assetSectionId. Review the design and states with figma_render_screens. Names alone can be misleading. The analyzer reads up to 500 visible nodes at depth 10 and 150 thumbnail candidates per screen. It stops on incomplete scans.

Example recipe argument for figma_export_design with one nodeId. Replace the IDs with current document nodes.

```json
{
  "exclude": ["1:2"],
  "layers": [
    { "nodeId": "1:3", "name": "Panel", "role": "image" },
    { "nodeId": "1:4", "name": "Message", "role": "image" },
    { "nodeId": "1:5", "name": "Close", "role": "button", "sourceId": "2:4", "stateId": "2:5", "shared": true },
    { "nodeId": "1:6", "name": "Choice A", "role": "toggle", "group": "Mode", "stateId": "2:8", "selected": true },
    { "nodeId": "1:7", "name": "Choice B", "role": "toggle", "group": "Mode", "stateId": "2:9" }
  ]
}
```

- For an overlay, set `exclude` to selected direct background rectangles of a clipped Frame. The plugin also clears the root fill on the temporary reference. For a static background omit exclusions and use `bakeBackgroundThrough` outside the recipe. Standalone panels usually need neither.
- Use an Image or Button rule on a group to keep it together. Explicit descendant rules are extracted and parented to it in Unity. Unlisted subtrees outside those groups use automatic slicing. Text uses an Image rule to keep the PNG available for fallback. Replaced assets and shared units cannot contain extractions.
- `sourceId` selects a visible same-page asset outside the target. Button `stateId` supplies the hover sprite. Toggle `stateId` supplies the selected sprite. Review optional `badge` with sourceId, x and y before compositing a separate check mark. Keep at most one selected item per group.
- Slider `stateId` supplies the full fill sprite. Set `value` from 0 to 1. Later image rules may set `followSlider` to the slider node ID. ScrollRect uses the full content node, with `viewportHeight` in design units. The first implementation supports vertical scrolling of a single content image. It leaves event handlers and business data unbound.
- Shared Button and Image units use nested Prefabs in `Shared/Prefabs` when `savePrefab` is enabled. Bridge imports reuse PNGs by content and compression in `Shared/Sprites` and verified dynamic font copies by source GUID and version in `Shared/Fonts`. Keep the library, including the `*.sha256~` checksums, under version control. Offline export packages still contain all PNGs.
- New pages directly under a module such as `Assets/FigmaImports/Shop` use `Assets/FigmaImports/Shared`. Other output roots keep their own Shared library. Each page keeps the library recorded at first import. Extracted composites stay local to their module. Set separate `prefabFolder` paths for separate editions of a page. Check `sharedFolder`, `newSprites` and `reusedSprites` during preflight. Counts are unique per page and include reuse of sprites planned by earlier packages in the batch.
- New Prefab-only pages use `UI_[Name]_[NodeId].prefab`. Shared fonts, Button, Image and Composite assets use type prefixes and 16 hexadecimal characters. Keep the checksums with the files to verify the full source key and content. Legacy paths and GUIDs stay in use. Update the managed MCP installation and reopen clients for screenshot comparisons against compact and common references.
- For a moving backdrop, export with `backdrop: "separate"`. In `import_packages` use `backgroundBlurMode: "Dynamic"`, `referenceAlpha: 0` and a new target folder. Preview first. Built-in samples the scene and preceding UI. URP requires Figma Backdrop Feature on the active Universal Renderer. Camera UI shares the opaque scene. Overlay includes camera transparents and excludes earlier Overlay UI. A captured layer cannot become live without re-export. Ignore reference differences caused solely by different external backdrops only after verifying motion against the same scene with blur disabled.
- For `import_packages`, set `textImportMode` to `Verified`. Check `fontChecks` in dryRun. Dynamic font candidates require a final check on an isolated copy. Inspect `fontDecision` after import for the actual result. Mixed styles, unsupported effects, unsupported character sequences, missing fonts or glyphs keep their PNG.
- Use `scale=1`, `createReference=true`, `referenceAlpha=0` for comparison. Pass `projectPath` and the resulting `prefabPath` to each inspection tool. The renderer captures the same instance on black and white at the original size. Each reference pixel is composited in the project's color space. The diff and MAE use the greater absolute error per RGB channel across backgrounds. A pixel counts once if either capture exceeds `threshold` (default 16). Inspect `blackChanged`, `whiteChanged`, the 128-pixel regions and the amplified diff under `Library/Figma2Unity/Renders`. A single entry in `backgrounds` means the editor only supplied black. Older services without this field only check black. A screenshot validates the initial visual state only.
- A `referenceOnly` export needs a visible reference. For a managed Prefab with a verified source, `get_diagnostics` and `render_unity` report `referenceOnly=true`. The preview keeps the reference visible. Comparison requires independent layers.

## Security / data flow

- The bridge binds to `127.0.0.1` only.
- Client operations require the pairing token. Health checks and CORS preflight requests are public on loopback.
- FigmaBridge writes packages to its own outbox. Unity reads the absolute paths supplied to import_packages. Only legacy exports may write to the project Library.
- Screenshots are cached under the bridge data folder.
- Nothing is uploaded to a remote service by this bridge. If the AI client sends screenshots to a model provider, that is governed by the AI client, not this server.

## Environment variables

| Variable | Default | Meaning |
| --- | --- | --- |
| `FIGMA2UNITY_BRIDGE_PORT` | `45813` | Unity service port. FigmaBridge has a separate service on 45814. |
| `FIGMA2UNITY_DATA_DIR` | platform data dir | Override the bridge data folder. Unity reads the same variable. |
| `FIGMA2UNITY_MAX_BODY_MB` | `256` | Maximum HTTP request body size, mainly for large export results. |

## Runtime bindings

Give each public control or text field a unique `bindingKey` starting with a Latin letter, followed by up to 63 letters, digits, dots, underscores or hyphens. Use role image and Verified mode for text. Map project fonts in Unity. Design packages cannot set a project font GUID. Review the design font and the actual decision in diagnostics. Mixed styles or missing glyphs keep the original PNG.

```json
{"layers":[
  {"nodeId":"1:4","role": "slider","stateId":"2:4","value":0.68,"bindingKey":"load"},
  {"nodeId":"1:5","role": "image","bindingKey":"label","percentOf":"load"},
  {"nodeId":"1:6","role": "button","bindingKey":"close"}
]}
```

Use the root's `FigmaUiImporter.FigmaScreenBindings` to call `SetProgress("load", 0.68f)`, read `Get<Button>("close")` or change an independent label via `SetText`. Bind and release project listeners in your own code. Percentage labels verify digits 0–9 and the percent sign and round normalized progress to the nearest integer. PNG fallback remains static.

## Responsive layout

Set `recipe.responsive=true` to apply Figma constraints for layers whose immediate parent survives export. Override either axis with `anchorX` or `anchorY` using MIN, MAX, CENTER, STRETCH or SCALE. Vertical MIN means top. Flattened and Auto Layout children default to CENTER. Slider followers stay driven by their track. SCALE uses relative edges independently per axis. The project controls the page root size and Canvas scaling. To preview, pass `viewport: {"width":1280,"height":720}` to `render_unity`. Pixel comparison stays at the original design size.

## Visual review

`render_unity` returns the PNG path and a `visualLayers` row for each generated binding. The projected rectangle uses a top-left origin in pixels. Check `visible`, `missing`, `isText`, `lines`, `overflow` and `clipped` after resizing the root. Width and height must each be 1–8192 with at most 16,777,216 pixels. Black or uniform output is rejected. Previewing a different size does not rewrite the Prefab.

`compare_screens` uses the original size. Check `analysis.available` before using layer evidence. Older Unity clients can still return pixel metrics without measurements. Inspect `missingNodes`, then use `total` and up to 20 ranked `candidates` to locate the relevant node IDs. The top-level `changed` counts unique pixels across the screen. Per-layer `changed` counts pixels in the projected rectangle and `atDesign` uses the expected rectangle. The same changed pixels can occur in multiple rectangles.

| Evidence | What to check |
| --- | --- |
| `geometry` | Read `delta` as actual minus design for x, y, width and height in pixels. Values over one pixel trigger a hint. Scroll viewports and slider followers have special positioning. |
| `textOverflow`, `wrapping`, `textRendering` | Compare the TMP line count with explicit breaks, available space, font and glyph sampling. |
| `maskBoundary` | Inspect the layer rectangle against ancestor mask bounds. Deliberate cropping can be correct. |
| `order`, `duplicateSprite` | Check the other node in the changed intersection. The order check compares siblings. Duplicate candidates use the same sprite path and nearly coincident rectangles. |
| `hidden`, `missingAsset`, `missingLayer`, `unexpectedLayer`, `emptyBounds` | Check visibility, asset references and hierarchy against the manifest. |
| `inspectPixels` | Compare the rendered PNG with the reference and diff before attributing a cause. |

These observations help prioritize review. They do not prove which layer caused the difference. The bridge does not change the design or the saved Prefab during inspection.

## Reusing design assets

For a composite card, list row or button, export the parent Image or Button and its selected child layers separately. Leave sourceId and shared unset on the parent. Call `extract_component` on the saved parent. Check nodes and keys, then apply with the reviewed version. The copy keeps internal bindings, rejects external object references and leaves the original screen unchanged. Each source version has its own path.

Designers may provide a few examples and a library of elements. Import the screens they supplied. For a missing screen, show the user which elements are available and agree on layout, actions and data in the project. The bridge does not register application panels or assign callbacks.

1. Connect to Unity and take a `prefabPath` from an import result or a `list_imported` entry with a saved Prefab baseline. This lookup works with Figma closed.
2. Call `list_reusable_assets` with explicit `projectPath` and `prefabPath`. The default `offset` is 0 and `limit` is 50 (1–100). When `hasMore` is true, use `nextOffset` as the next offset. Each row represents a generated layer. The same asset can appear in several slots and layers. Use the layer's `nodeId`, `nodeName`, `role` and layout dimensions to explain where it is used.
3. A populated `componentPath` points to a nested source Prefab. Compare `componentSprites` (source) with `sprites` (saved instance) by `slot`, especially after incremental updates. Sprite dimensions are in pixels. Layers without a component can still expose sprites or a TMP `fontPath`. Empty paths do not identify reusable assets. Use `get_diagnostics` for missing references and text fallback decisions.

For cross-page lookup use `catalog_assets(projectPath, outputFolder)`. Choose `kind` from all, component, sprite, font or family. Optional `query` matches page and layer names, slots, roles, paths or variant metadata. Page through results with `offset` and `limit` (default 25, maximum 100). Check skipped and unreadable pages. Each entry includes up to 20 example uses and the full matching count. Family grouping requires component metadata from a current Figma export.

The single-page query reads only the selected design and its references. Use `audit_shared` separately to check dependencies across saved assets.

## Protected Prefab sync

Nested image groups with None or supported Dynamic blur use the same v2 preflight. Keys beginning with `group:` describe compositing groups. A `node:` key describes a slice, including a group's own fill. Existing groups support position, name, opacity and blending changes. Existing masks can change channel or image. Insert ordinary children and entirely new subgroups without re-creating their parents. Introducing a mask over existing siblings, removing one, changing parents or switching between flat and nested output requires structural review. A verified v1 nested import can recover missing group IDs from the original manifest's parent chains. An unchanged input skips writes.

Keep the output and Prefab folders unchanged when renaming a Frame in Figma. A protected Prefab-only update retains its original path and GUID. A conflicting proposed name blocks the update. Ordinary offline and REST imports cannot overwrite managed targets. Choose independent targets for a manual import.

Review `structureReview` alongside `mergeConflicts`. The report identifies the side, node and change kind. Positions are zero-based traversal indices of generated layers, with -1 for an unavailable position. Structural conflicts block the batch. If the sole conflict is a design-side sibling reorder, inspect the positions and `reorderVersion`. With explicit approval, repeat the single-page preflight with `overwrite=true`, `@prefab-only` and that exact value as `approvedReorder`. Check the preview before applying. A changed package, page or baseline invalidates approval.

When Unity advertises `prefabStructureVersion=1`, review `removed`, `parent`, `maskScope` and `maskedBy` entries. A change in a layer's active mask requires this review even when the design only changed sibling order. The first preflight blocks the batch. Eligible v2 trees return `structureVersion`. Check runtime loading and string-based paths separately. After explicit approval, pass that exact value as `approvedStructure` with one package, `targetCanvasPath="@prefab-only"`, `savePrefab=true` and `overwrite=true`. First rerun with `dryRun=true`, then apply the identical request with `dryRun=false`. Omit `approvedReorder`. After the update discard the approval. Retained file IDs are checked and shared images remain on disk.

With `prefabReferenceVersion=1` the reference audit can preserve direct links and trace references through nested Prefab hosts. For repeated instances, review the host path after `via` and its file ID. All affected host files participate in the approval. Missing sources and unmapped IDs block the update. Review `referenceKept` entries for local callbacks and Unity text references in saved scenes, Prefabs and ScriptableObjects. The detail identifies the source property or asset path and file ID. An edited referencing file invalidates approval. The importer never rewrites the referencing assets. Surviving object IDs, component owners and local object targets are rechecked after save. An existing Button and its stable field can be retained.

Review `animationKept` for relative paths of float and object-reference curves on Animator and legacy Animation players. Renames and new siblings are checked even without a structure token. The importer checks saved Prefabs, nested instances and loaded scenes. If a closed scene contains its own players or overrides, load it and repeat preflight. A moved player can keep its own relative bindings. A broken or ambiguous path blocks the update. Changing a clip or controller invalidates approval. Clips stay unchanged.

For projects using Timeline, review `timelineKept` and `timelineBlocked` against each PlayableDirector's bound object. Animation Track clips, infinite clips and override tracks are checked relative to the bound Animator. Direct exposed references may survive reparenting. Dynamic reassignment, custom playable code and runtime path lookups still need separate review. Timeline is optional.

A `referenceBlocked`, `timelineBlocked`, `animationBlocked` or `protected` entry requires review. Save pending work and close Prefab Mode before retrying. Removed nodes cannot have business edits or incoming references. If the page has local edits, deletion also requires a matching per-node baseline, which an older v2 record may lack. Unknown file IDs, binary referencing assets, unresolved nested instances, managed references, runtime animation assignments, changed bindings and switching between flat and nested output require separate review. Inspect runtime paths and callbacks after applying. Whole-page cleanup still uses the stricter page-level checks.

Call `audit_shared` with an explicit `projectPath` and `outputFolder`. Optional `assetNames` filters the response by up to 100 file names from `retiredAssets`. The scan checks saved Assets dependencies and this output root's manifests and sync records. It reports direct, indirect and record counts with up to 12 example paths per category. Inspect `incomplete`, `unreadable`, `notFound`, `integrity` and `status`. A `review` result still needs manual checks for dynamic paths, packages, unsaved scenes and backups. No resources are deleted.

1. Keep the same document id, node id and output paths. Check `list_imported` for `hasBaseline` and `inputHash`. Optional `checkRemoved` on `validate_plan` checks prior screen ids against the current document. Treat `missingScreens` as review candidates only.
2. Run `import_packages` with `dryRun=true`. Inspect `syncStatus` (new, unchanged, modified, conflict), `addedLayers`, `changedLayers`, `unchangedLayers`, `removedLayers` and `retiredAssets`. A retired sprite may still be in use elsewhere. No assets are automatically deleted. Pixel comparison is a separate visual check.
3. Only enable overwrite for an authorized `@prefab-only` update. The Unity bridge must advertise `prefabSyncVersion=2`. Preserve the source, paths and import settings. A v1 baseline needs exact file matches to upgrade on the next design change. A v2 baseline keeps hashes of the generated properties separately from local edits. Preflight compares the current Prefab and the incoming design to those hashes. Inspect `mergedProperties`, `preservedProperties`, `mergeConflicts` and `error`. A property changed to different values by both sides blocks the whole batch. `localPrefabChanges` also flags previously retained edits. Unchanged pages skip writes.
4. Apply only after checking the preview. The importer patches generated layout, text, image and control properties on existing objects. It keeps business children, components and persistent events. Shared control sprites can change through instance overrides while retaining the original nested Prefab. New standalone top-level layers without bindings or shared instances are supported. Review unapproved removals, local reordering, unapproved reparenting, changed field connections, control type changes, modified dependencies, missing baselines and generated blur in a separate folder. Close Prefab Mode before updating. Keep business logic in a separate container and test callbacks in Play Mode.
5. An update saves the previous Prefab, manifest, diagnostics, baseline and corresponding metadata under `Library/Figma2Unity/Backups/<id>/Assets`. The result includes `backupPath`. If a write fails the importer attempts to restore that page and reports `restored` or the error. To restore manually, close the editor, preserve current files separately, then copy that backup's Assets subtree over the corresponding project paths with metadata intact. Reopen Unity and preflight again. Library cleanup removes backups. New shared versions and added glyphs remain available. Cancellation between packages preserves earlier successes. A failed initial creation can leave partial files.

## Cleanup and recovery

Run `audit_shared` at a `FigmaImports` root to include its direct modules' legacy libraries. The read-only scan reports `duplicateGroups` and `duplicateBytes` for the whole scan before name filtering, counting one fewer copy per group of byte-identical files of the same type. Each entry includes `bytes`, `identicalCount` and up to 12 `identicalPaths`. Check each path's integrity and references. Byte identity alone cannot tell whether assets with different GUIDs, import settings or dynamic loads can be merged. Shared cleanup acts only on the requested root's own Shared folder. Use the parent root to review common assets across all modules.

Connect Unity and pass its absolute `projectPath` from `status` and the exact import root in `outputFolder` (for example `Assets/FigmaImports`). Figma can be closed. The tool defaults to `dryRun=true`. It never runs as part of import.

1. For a disposable test screen, get the exact `manifestPath` from `list_imported` and preview with `manifestPaths` (up to 50). This checks the source, v2 Prefab-only baseline, bindings, generated files, saved edits and external references. Each candidate includes the page Prefab, manifest, diagnostics, sync record and their metadata. Shared assets and folders stay in place. Scene imports, changed Prefabs and pages with unexpected files require separate review.
2. For redundant shared assets, omit both lists to discover candidates, or preview specific `assetNames` (up to 100 base names). Results cover managed PNGs, generated Image and Button Prefabs and dynamic TMP copies with verified metadata. Explicitly extracted composites and unverified legacy components are protected. New PNG names use a compression prefix and 16 hex characters. Keep the full digest in `.sha256~` and the import settings digest in `.meta.sha256~`. Long names are still supported.
3. Review `blockers`, `protectedItems`, `candidates`, `bytes` and `remaining`. The scan covers saved Assets and Packages dependencies, layer bindings and the root's manifests and sync records. Incomplete records or unsaved edits can block execution. Review runtime paths, address-based loading and external configuration separately. A scan alone never grants authority to remove assets.
4. With approval, repeat the call with the exact candidate `target` values in either `assetNames` or `manifestPaths`, the preview's `version` and `dryRun=false`. Preview a subset separately. The editor checks current dependencies and content again. Re-scan after each batch, especially after retiring pages and shared controls. The default discovery returns up to 100 candidates at once.
5. Keep the returned `backupPath`. Quarantined files move under `Library/Figma2Unity/Cleanup/<id>/Assets`. The byte count measures content moved out of Assets. It still occupies local disk space. A failed move attempts to roll back earlier files in the batch. If communication was interrupted, inspect the project and backup directory before retrying.

To recover, close Unity, preserve any newer files at the same paths separately and copy the backup's Assets subtree back with all metadata and checksums. Restore shared assets before their consumers. Reopen the project and verify the imports. Move important backups outside Library before clearing it.

## Troubleshooting

- **Figma plugin cannot connect**
  - Check FigmaBridge separately with figma_status. Start the local service from its own checkout and pair through its interactive CLI. Keep the development plugin open.
  - The Unity service accepts Unity editors by default. Offline import remains available.

- **Unity editor not connected**
  - Open `Tools / Figma2Unity AI Bridge` and confirm it is enabled.
  - Confirm the project path is listed by `figma2unity_status`.
  - Unity reconnects after script compilation; wait for the domain reload to finish.

- **Port already in use**
  - Check the server version and active clients first. Use a free FIGMA2UNITY_BRIDGE_PORT and a separate FIGMA2UNITY_DATA_DIR for isolated tests.

- **Package too large**
  - Export fewer screens per call, lower the image scale, or increase `FIGMA2UNITY_MAX_BODY_MB`.

## Development

```bash
npm test
npm run test:setup
```

The tests use an ephemeral port to check the default Unity service and the legacy compatibility profile.

## Legacy import plan example

Use this synthetic plan only with the legacy combined profile. Replace the identifiers, names and targets with verified values. The split workflow uses the exported file paths directly.

```json
{
  "schemaVersion": 1,
  "documentId": "game-ui",
  "module": "Shop",
  "targetCanvasPath": "Main:Canvas",
  "outputFolder": "Assets/Game/UI/Shop",
  "prefabFolder": "Assets/Game/UI/Shop/Prefabs",
  "savePrefab": true,
  "screens": [
    { "nodeId": "123:456", "name": "商城首页", "category": "screen", "action": "create", "reason": "正式主界面" },
    { "nodeId": "123:789", "name": "购买确认", "category": "popup", "action": "create", "reason": "购买流程弹窗" },
    { "nodeId": "123:101", "name": "商城首页旧版", "action": "skip", "reason": "历史版本" }
  ]
}
```
