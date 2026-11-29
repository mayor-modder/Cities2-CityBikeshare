# City Bikes appearance

The mod reuses a native van and sign geometry, applies black vehicle paint through per-entity native mesh colors, and renders the supplied City Bikes PNG on decorative panels. These are runtime visuals created by C# systems, not standalone Asset Editor assets. Decorative signs and logo panels are rebuilt on city load and do not supply collision or simulation behavior. Shared native materials and geometry are not edited.

The embedded logo is the original 568 x 400 transparent PNG supplied from `Assets/Branding/citybikes.png`. SHA256: `32AE1BF1B9178176B32CC6C15C7F591BE6117743BA203A570C19A0E5F2006A6F`. Display scaling preserves the original aspect ratio.

## Controls

`ModsSettings/BikesharePrototype/branding-control.json` is polled every two real seconds, including while paused. `branding-status.txt` reports the shader, selected sign source, and current visual counts. `Logs/CityBikes.log` records source selection, board dimensions, and van bounds.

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

The first trial loaded the supplied logo with HDRP/Unlit and created sixteen station signs. Automatic selection chose the A-frame `AStand01 - ADDAD_AdAdvertiseHere`. The upright `Stand01 - ADDAD_AdAdvertiseHere` was the preferred shape. The logo floated ahead of the board because its position used bounds that included the feet.

An empty probe van used black paint and City Bikes side and rear panels. Its source was `EU_PostVan01`. The side panel was oversized, the original postal marking remained visible, and the rear logo sat behind the doors. Runtime bounds were min=(-1.077487,0,-2.048866), max=(1.077487,1.860697,2.114028).

The revised build restricts selection to upright signs, measures a thin board mesh separately from the feet, adds a black board face, and positions front/back logos a few millimetres from it. Compilation and all 637 repository unit tests pass. Corrected in-game alignment remains pending in the new vanilla test city.

An isolated startup found no strict numbered-name match. Native candidates included `EU_DeliveryVan01` and `NA_DeliveryVan01`, both labeled Delivery Van, along with postal vans, `Van01` and `PrisonVan01`. The follow-up selected `NA_DeliveryVan01` explicitly.

The upright `Stand01` rendered as an empty frame. The original PNG and shader loaded, but the prop supplied no separate thin board mesh. The correction fits a new flat board inside the frame using adjustable dimensions.

In-game checks showed black boards and centred white logos at open racks and covered storage. The board measured approximately 1.083 x 1.680 metres inside a 1.20 x 2.10 metre stand. An empty probe verified the `NA_DeliveryVan01` source. Its native bounds were min=(-1.590017,0,-3.940866), max=(1.590017,2.75446,2.883795).

The user reported that the graphic was still detached and its black rectangle looked unnatural. The original logo material forced opaque `_SurfaceType=0`, despite PNG alpha, and placement used outer vehicle bounds rather than the body surface. The corrected candidate uses the installed HDRP `HDMaterial.SetSurfaceType(..., true)` and `SetRenderingPass(..., Default)` APIs. Native rendering DLL inspection confirmed that these configure blend state, shader keywords, passes, and the transparent queue. The black sign-board material stays opaque; only the logo panels blend their PNG alpha.

Automatic van placement now intersects a ray with readable native LOD0 body triangles at the requested logo location, aligns the panel to the hit normal, and offsets it four millimetres outward. Explicit side/rear offsets remain available; unavailable body sampling is logged and retains the adjustable bounds estimate. These are flat panels, not wrapping decals. The optional `focusVan` camera uses the same native orbit-follow path as the game's `camera.focusEntity` UI action, with no additional local mod. Configuration loading preserves defaults for newly added fields.

## Isolated test setup

Use a disposable city with a few roads and normal City Bikes placements. Check that each station has an upright black board with the logo centred and flush on both faces. An empty van run can verify the source prefab, black paint, side and rear alignment, and logo attachment during movement. Use the game window and local mod logs for verification.

### New sign artwork and MCP-assisted validation

The user supplied `Assets/Branding/sign.png` (SHA256 `B159792C7794C057F387B02F6C653F060FD6B7D0B954443034EFF5ECA6B58AC5`). It is embedded separately as `CityBikes.CityBikesSign.png` and fitted without cropping to 99% of the two-sided upright board. The original transparent logo remains the van artwork.

The signs passed visual checks. The native van-body mesh sample succeeded with side panels at x=+/-1.23 m and the rear at z=-3.56 m. HDRP reported a transparent surface and queue 3000. The van logo initially appeared only on hover, and diagnostics showed zero persistent van logos. Increasing clearance by 3 cm did not help. The follow-up resolves persistent vans by their dedicated prefab through native Car/PrefabRef/Transform, excludes temporary tool entities, and uses InterpolatedTransform when available.

After reload, the dedicated prefab lookup tracked one persistent van logo. Side and rear graphics stayed visible without hovering or selecting the vehicle. Close-up inspection still showed a black rectangle covering the paint.

Both side logos were raised from 1.23 to 1.58 m. Body sampling at this height placed them at x=+/-1.23 m, with the rear at z=-3.56 m and y=1.10 m. Zero values for sideX and rearZ enabled sampled fit.

Final side-height refinement: the user requested more clearance above the side detail rail. Hot-reloaded `sideY=1.78` (another +0.20 m). Runtime samples confirm both sides at y=1.78; screenshot shows the lettering above the rail. Rear stays y=1.10. The runtime control file persists these adjustments across restarts; compiled defaults remain the initial defaults for a fresh settings folder.

Subsequent user refinement raised both side logos another 0.15 m to live `sideY=1.93`. Rear remains unchanged.

Latest requested adjustment: another +0.05 m, live sideY=1.98. Rear unchanged.

### Rear-door alignment

The hot-reloadable rearX offset moved the rear logo onto the left door when viewed from behind. Its initial default was -0.70 m in van-local coordinates. RearX must be finite within +/-1.5 m. The fitted rear position was (-0.70, 1.10, -3.56).

A rear-left view showed the logo fitting within the left rear door, below its window and clear of the center seam. Side logos remained at y=1.98 m.

### Lettering geometry correction

User close-ups in reflective daylight showed an opaque black rectangle on both rear and side logos despite the transparent PNG. The embedded PNG contains 140,433 fully transparent pixels and 81,653 fully opaque pixels. Runtime diagnostics confirmed HDRP transparent blending (SrcBlend=1, DstBlend=10, ZWrite=0) and, separately, alpha testing (_ALPHATEST_ON, cutoff=0.5, queue=2450); both still displayed the rectangular background. The precise shader-variant cause remains unconfirmed.

Van logos now use a shared mesh generated from the PNG alpha mask at threshold 128, merging identical horizontal runs across neighboring rows. Transparent pixels have no geometry; an opaque white material draws only the lettering. This deliberately uses a hard silhouette at the source pixel resolution rather than PNG antialiasing. Station materials and artwork remain unchanged. The mesh is reused by all van logos and destroyed with the branding resources.

The approved positions were sideY=1.98, sideZ=-0.50, rearX=-0.57 and rearY=1.25, with sampled body fitting.

The shared lettering mesh rendered 854 merged rectangles and 1,708 triangles. Close-up photo-mode inspection in reflective daylight showed continuous native body paint around and inside the letters. The user approved the result.
