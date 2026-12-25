---
trigger: glob
globs: "src/Locara.Core/Engines/**, src/Locara.Core/Project/EngineBuildHandlers.cs, src/Locara.Core/Deployment/OutputVerification.Checks.cs"
---

# Locara Binary Engine Invariants

Preserve these binary invariants whenever modifying engine codecs, build handlers, or output read-back checks:

1. **Unity 6 / IL2CPP `data.unity3d`:** Every uncompressed LZ4 block except the final block must be exactly `128 KiB` (`131,072` bytes).
2. **Unity TextMeshPro `'kern'` neutralization:** Keep `m_enableKerning` and `m_GetFontFeaturesAtRuntime` disabled and neutralize active `'kern'` (`nrek`) font features inside `TMP Settings` (`UnityTmpArabicPatcher.TryPatchTmpSettings`) so RTL kerning never shifts visually-reordered Arabic glyphs.
3. **Unreal UE5 IoStore (`.pak` + `.utoc`):** Never rely on a standalone `_P.pak` when a companion `.utoc` exists; stream-patch the base `.pak` via `UnrealPakCodec.PatchExistingPak`.
4. **Unreal `.ufont` & split `UStringTable` (`.uasset` + `.uexp`):** Preserve UE5 `int32(len) + TTF + 4B` vs UE4 raw TTF auto-detection (`ArabicFontCatalog.ResolveForUnreal`). When rewriting split `UStringTable` pairs, update `FObjectExport.SerialSize` in `.uasset` to `uexp.Length - 4` before the `0x9E2A83C1` footer tag, and maintain composite `.uasset+.uexp` fingerprinting and pair delivery.
5. **Godot `PCK v3` & `OptimizedTranslation`:** Preserve `dirBase` at EOF, `PACK_REL_FILEBASE`, bare vs `res://` path conventions, and `hash_table` / `bucket.size` / `bucket.func` / `elem.key` untouched (`comp_size == uncomp_size`).
6. **GameMaker `data.win` / `game.unx` / `game.ios` (`STRG`):** Stream chunk headers (never buffer `TXTR`/`AUDO` blobs in memory), keep unmodified `STRG` offsets intact, patch shorter/equal edits in place, append expanded edits with `128`-byte alignment shifting all downstream `TXTR`/`AUDO` pointers, and fail fast on unknown post-`STRG` chunks. Keep logical UTF-8 default unless `gamemaker_shape_arabic` is enabled.
7. **Source KeyValues 1 & Creation Engine UTF-8 string tables:** Preserve BOM/lexical formatting and Valve tokens for loose `resource/*_<locale>.txt` (`gameinfo.txt`); enforce strict UTF-8, padding, and shared-record preservation for `.strings`/`.dlstrings`/`.ilstrings` (`.esm/.esp/.esl`), and honor saved scan format for ambiguous paths in `OutputVerification.Checks.cs`.
8. **General-purpose rule:** Zero game-specific hacks in new engine code; never include private game titles or local paths in tracked files or tests.
