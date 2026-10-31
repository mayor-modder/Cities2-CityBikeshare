# City Bikes appearance prototype

The mod reuses a native van and sign geometry, applies black vehicle paint through per-entity native mesh colors, and renders the supplied City Bikes PNG on decorative panels. These are runtime visuals created by C# systems, not standalone Asset Editor assets. Decorative signs and logo panels are rebuilt on city load and do not supply collision or simulation behavior. Shared native materials and geometry are not edited.

The embedded logo is the original 568 x 400 transparent PNG supplied from `Assets/Branding/citybikes.png`. SHA256: `32AE1BF1B9178176B32CC6C15C7F591BE6117743BA203A570C19A0E5F2006A6F`. Display scaling preserves the original aspect ratio.

## Controls

`ModsSettings/BikesharePrototype/branding-control.json` is polled every two real seconds, including while paused. `branding-status.txt` reports the shader, selected sign source, and current visual counts. `Logs/Bikeshareprototype.log` records source selection, board dimensions, and van bounds.

| Setting | Purpose |
| --- | --- |
| `enabled` | Enable or remove decorative signs and logo panels. Native black van paint remains applied for that vehicle. |
| `signPrefab` | Exact upright sign prefab override; empty selects a loaded Stand01/Stand02/signboard candidate. A-frame and ADDAD replacement names are excluded. |
| `signHeight` | Total reused sign height, in metres. Default 2.1. |
| `signSideOffset`, `signFrontOffset` | Position the whole sign beside the station's calculated front. |
| `signBoardBottom`, `signBoardTop`, `signBoardWidth` | Fit the new black board inside the native upright frame, as fractions of its total height/width. Defaults 0.18, 0.98, 0.90. |
| `signBoardZ` | Move the board and its attached logos toward/away from the frame's centre plane, in metres. |
| `signLogoX`, `signLogoY`, `signLogoZ` | Small logo adjustments relative to the new board; positive Z moves both logos outward. |
| `sideX`, `sideY`, `sideZ`, `sideWidth` | Van side-panel offset and width. `sideX=0` samples the body mesh at the requested height/length position. |
| `rearY`, `rearZ`, `rearWidth` | Van rear-panel offset and width. `rearZ=0` samples the rear body surface at the requested height. |
| `shaderName` | Optional diagnostic override for the logo material shader. |
| `focusVan` | Opt-in appearance-test camera. Follows only the active empty/collection probe van using the game's native orbit camera. Default false. |

Van source selection accepts a prefab name or current localized name identifying Generic Delivery Van 2 / Delivery Van 2, including space/underscore and leading-zero variants. The next unbranded candidate is the native `NA_DeliveryVan01`, which the running 1.6.2f1 game labels simply `Delivery Van`, just like `EU_DeliveryVan01`. Exact equivalence to the user's named model and logo alignment still require visual confirmation. A postal van is not used as a fallback.

## Visual trial on 23 October 2026

Build `3E787EBF3FD1F1E4B1884451B1A02F02BED86D3DBE13E234A76D5AF2FD881CCB` loaded successfully in the existing Antelope Hills test city. HDRP/Unlit rendered the supplied logo. Sixteen station signs were created. The first automatic sign selection was `AStand01 - ADDAD_AdAdvertiseHere`; a live override to `Stand01 - ADDAD_AdAdvertiseHere` produced the preferred upright shape. The logo floated ahead of the board because its position used bounds that also included the feet.

An empty probe van `77978:3` visibly used black paint and City Bikes side/rear panels. Its source was EU_PostVan01. The side panel was oversized, the original postal marking remained visible, and the rear logo was behind the doors. Runtime bounds were min=(-1.077487,0,-2.048866), max=(1.077487,1.860697,2.114028). This verifies the rendering approach, not finished artwork or an unbranded van. Settings and logs are preserved under `artifacts/playtests/branding-01`.

The revised build restricts selection to upright signs, measures a thin board mesh separately from the feet, adds a black board face, and positions front/back logos a few millimetres from it. Compilation and all 637 repository unit tests pass. Corrected in-game alignment remains pending in the new vanilla test city.

Isolated startup build `19A387D89E87C1C21339A05BC9A527029D4E94391BA95BF27C418A243B417DF8` reached the main menu and loaded only the local bikeshare mod. Its strict numbered-name van lookup found no match: runtime candidates were `EU_DeliveryVan01 = Delivery Van`, `NA_DeliveryVan01 = Delivery Van`, two postal vans, `Van01`, and `PrisonVan01`. No van was registered. The subsequent source correction accepts `NA_DeliveryVan01` explicitly as the next visual candidate; it must be installed on a later restart, after the user finishes creating the new city.

The corrected candidate build is `586296A6C5931639127AFB922008C3AA70E714D11D7739FDBB82767EE4937ED7`. Release/IL/Burst processing completed with zero warnings or errors, and all 637 repository tests passed in 45.982 seconds. This artifact has not been installed; the user's running city-creation session was left untouched.

In the new vanilla city, Lincolnia, `Stand01` rendered as an empty upright frame. Runtime logs repeatedly reported `No planar board mesh found on Stand01`; the original PNG and shader had loaded successfully. The assumption that this prop supplied a separate thin board mesh prevented the code from creating either a backing or a logo. Build `5978F581836E2482668F39D7DEE99DD8812DB9D2DA65FA22EFEA92E12E982AC2` removes that requirement and fits a new flat board inside the frame using adjustable dimensions. It also includes the native delivery-van name correction. The build passed Release/IL/Burst processing without warnings or errors and all 637 tests in 46.185 seconds. It was installed with the game closed after the user confirmed closing it; the previous installed build was preserved under `artifacts/backups/cc8c09d6a4134dcb9bb9c0add51ea778`.

This installed build visibly rendered black boards and centred white logos at open racks and covered storage in Lincolnia. The user subsequently confirmed the signs looked good on all placed building variants. The board is approximately 1.083 x 1.680 metres, within a 1.20 x 2.10 metre stand. Runtime registered `NA_DeliveryVan01` as the van source. Empty appearance run `lincolnia-van-appearance-01`, session `939b2e36c72e498d90fa8020274b3f06`, spawned van `50811:43`; the user found and inspected it. It completed without collection mode or cargo. Its native bounds were min=(-1.590017,0,-3.940866), max=(1.590017,2.75446,2.883795). A paused trace snapshot is under `artifacts/playtests/branding-van-lincolnia`.

The user reported that the graphic was still detached and its black rectangle looked unnatural. The original logo material forced opaque `_SurfaceType=0`, despite PNG alpha, and placement used outer vehicle bounds rather than the body surface. The corrected candidate uses the installed HDRP `HDMaterial.SetSurfaceType(..., true)` and `SetRenderingPass(..., Default)` APIs. Native rendering DLL inspection confirmed that these configure blend state, shader keywords, passes, and the transparent queue. The black sign-board material stays opaque; only the logo panels blend their PNG alpha.

Automatic van placement now intersects a ray with readable native LOD0 body triangles at the requested logo location, aligns the panel to the hit normal, and offsets it four millimetres outward. Explicit side/rear offsets remain available; unavailable body sampling is logged and retains the adjustable bounds estimate. These are flat panels, not wrapping decals. The optional `focusVan` camera uses the same native orbit-follow path as the game's `camera.focusEntity` UI action, with no additional local mod. Configuration loading preserves defaults for newly added fields.

Candidate build `CCB6AF8EEDBD155EEA4AAA363BC5175D87B167A20EE54102807991E475CFEA27` passed Release/IL/Burst processing with zero warnings/errors and all 637 tests in 47.622 seconds. Transparency, body fitting, and the new camera control remain unverified in game; the candidate has not been installed while the user captures reference images.

## Isolated test setup

At the user's request, the active Skyve playset is the empty `Vanilla` playset, and the local `Mods` directory contains only `bikeshareprototype`. Seven other local folders, including CS2MCP, were moved intact to `artifacts/backups/local-mod-isolation-0b33c160a3c74962b7522b077aa912de`. Its `restore-manifest.json` records each original and backup path. Restore only with the game closed and after checking that a newer destination folder would not be overwritten.

Create a small disposable city with a few roads and normal Bikeshare building placements. Check that each station has an upright black board, with the logo centred and flush on both faces. A later empty van run should verify the logged generic source, black paint, side/rear alignment, and attachment during movement. Keep the camera on the current subject. CS2MCP is absent from this isolated setup, so use the game window and local mod logs for verification. Rental/collection controls remain disabled until intentionally armed. Continue appearance failures through `cities2-mod-debugging`; this is a local playtest build, not a release package.

### New sign artwork and MCP-assisted validation

The user supplied `Assets/Branding/sign.png` (SHA256 `B159792C7794C057F387B02F6C653F060FD6B7D0B954443034EFF5ECA6B58AC5`). It is embedded separately as `Bikeshareprototype.CityBikesSign.png` and fitted without cropping to 99% of the two-sided upright board. The original transparent logo remains the van artwork.

The updated build passed Release/IL/Burst compilation with zero warnings/errors and all 637 repository unit tests. Installed DLL SHA256: `EA62A5649A3E9D2903818750137EF3AF3BB904970D043C0CC918B5FBBF164059`. The prior installed build is preserved in `artifacts/backups/42f774df782f4cc898015d16472ba824`. A local Lincolnia checkpoint was saved through the native UI at 21:52 on 2026-10-23 before stopping the game.

The user explicitly authorized restoring CS2MCP for direct control. Only `bikeshareprototype` and `CS2MCP` are now in the live local Mods folder; other isolated mods remain in their backup. The restored bridge DLL SHA256 is `EA249689E8D2BF2B1EC98DD85B707FBA6D25FF713A4FC2018BBEAC770C3A8820`. New runtime appearance validation is pending.

The new signs were visually checked in Lincolnia and the user confirmed they look terrific. The native van-body mesh sample succeeded: side panels at x=+/-1.23 m, rear z=-3.56 m, HDRP transparent surface=1, queue=3000. However, the user observed the van logo appearing only on hover. During that symptom the branding status reported zero tracked van logos, with transient entities appearing in the log. A 3 cm clearance experiment did not solve it. The next build identifies persistent vans by the exact dedicated prefab through native Car/PrefabRef/Transform, excludes temporary tool entities, and uses InterpolatedTransform only when available, falling back to the regular Transform. Runtime confirmation of that lookup change is pending.

The persistent-van lookup fix passed Release/IL/Burst with zero warnings/errors and all 637 tests, and was installed as DLL SHA256 `C6046D0D5027C4256EE01EA8F8687AE8640FB90FD0245132F094F517327297B7`; previous build preserved at `artifacts/backups/fbce5ede8df744f9829b179bb7f120c2`. MCP confirmed the manual save `Lincolnia+City+Bikes+Branding+2026-10-23+2202` before restart. After reload the persistent van `53680:1` was found by its dedicated prefab, with branding status `vanLogos=1` rather than zero when not hovered. A native screenshot confirmed both side/rear graphics remain visible with the cursor on the roadway and no selection outline. That distant screenshot was insufficient to judge transparency: later user close-ups showed a black rectangle covering the native paint. This supports the entity lookup diagnosis rather than depth clearance as the cause of the hover-only symptom.

At the user's request both side logos were raised 0.35 m: live `sideY=1.58`, up from 1.23. `sideX=0` and `rearZ=0` restore the sampled-body fit; rear height remains 1.10 m. Runtime samples at the new height are x=+/-1.23 m, rear z=-3.56 m. Game left paused for visual inspection. Station design remains unchanged after user confirmation. The probe's native follow-camera path has not yet been exercised; final framing used the restored CS2MCP camera control.

Final side-height refinement: the user requested more clearance above the side detail rail. Hot-reloaded `sideY=1.78` (another +0.20 m). Runtime samples confirm both sides at y=1.78; screenshot shows the lettering above the rail. Rear stays y=1.10. The runtime control file persists these adjustments across restarts; compiled defaults remain the initial defaults for a fresh settings folder.

Subsequent user refinement raised both side logos another 0.15 m to live `sideY=1.93`. Rear remains unchanged.

Latest requested adjustment: another +0.05 m, live sideY=1.98. Rear unchanged.

### Rear-door alignment

Added hot-reloadable rearX, default -0.70 m in van-local coordinates, to move the rear logo onto the left door when viewed from behind. The surface fit now samples the body at this horizontal offset. The accepted sideY=1.98 m is also the compiled default. RearX is validated as finite within +/-1.5 m. Release/IL/Burst compilation passed with no warnings/errors; all 637 tests passed. Installed DLL SHA256: CD19524C29B39D1931D862ED0639C1336C580B91DD240FB97BAF547AF2333D1B; prior build preserved at artifacts/backups/ddaa6f4d8190467691d7af7420358956. CS2 had already closed (OnDispose at 22:07:44) before the attempted new save, so startup resumes the newest existing save. Live rear-door placement verification pending.

Live verification after reload found persistent van 72926:1 and sampled the rear panel at (-0.70, 1.10, -3.56). Native camera screenshot from the rear-left confirms the whole logo sits within the left rear door, below its window and clear of the center seam. Side logos remain at y=1.98. Game left paused with this rear view framed. The rearX control allows subsequent horizontal refinements without restarting.

### Lettering geometry correction

User close-ups in reflective daylight showed an opaque black rectangle on both rear and side logos despite the transparent PNG. The embedded PNG contains 140,433 fully transparent pixels and 81,653 fully opaque pixels. Runtime diagnostics confirmed HDRP transparent blending (SrcBlend=1, DstBlend=10, ZWrite=0) and, separately, alpha testing (_ALPHATEST_ON, cutoff=0.5, queue=2450); both still displayed the rectangular background. The precise shader-variant cause remains unconfirmed.

Van logos now use a shared mesh generated from the PNG alpha mask at threshold 128, merging identical horizontal runs across neighboring rows. Transparent pixels have no geometry; an opaque white material draws only the lettering. This deliberately uses a hard silhouette at the source pixel resolution rather than PNG antialiasing. Station materials and artwork remain unchanged. The mesh is reused by all van logos and destroyed with the branding resources.

Approved live positions remain sideY=1.98, sideZ=-0.50, rearX=-0.57, rearY=1.25, with sampled body fitting. Release/IL/Burst build passed with zero warnings/errors and all 637 repository tests passed. Saved Lincolnia+City+Bikes+Lettering+2026-10-23 through MCP before restarting. Prior diagnostic build preserved at artifacts/backups/eff6ab761927414aa5574a8f24a11b34. Runtime visual verification of the lettering geometry is pending.

Runtime verification: 854 merged rectangles / 1,708 triangles in the shared lettering mesh. A close-up photo-mode screenshot in reflective daylight shows continuous native body paint around and inside the letters with no rectangular background. The user confirmed: looking good. Both source and installed DLL SHA256 are F613F98990E75FA261AAD930BB9551990123BFEFCA441666EC40C4549C555097. Current persistent van 58805:1; approved side/rear placement retained. Game left paused for inspection.
