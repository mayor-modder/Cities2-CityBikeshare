# Bikeshare loading access implementation plan

**Goal:** Prevent collectors stopping on a freeway below a bike parking street, and apply the approved vehicle names without header cargo counts.

**Design:** Resolve each parked bike's actual owning road/building access. Search the connected pedestrian street graph within200m for a non-highway, unrestricted car lane. Route to an explicit native AccessLane point with spatial fallback disabled. Reject loading unless that exact suitable access is still valid. Unreachable bikes keep their finite credit and return for later collection. Preserve cargo recovery, station delivery, owned-entity cleanup and saved-trip compatibility.

- [x] Add failing policy tests for disconnected stacked roads, highway endpoints, bounded walking distance and approved vehicle names.
- [x] Implement bounded connected-street search and explicit loading anchors; validate at path acceptance and physical loading, including saved trips.
- [x] Rename vehicles, remove title counts, keep native cargo bars.
- [x] Run focused tests, clean Release build and required repository gate.
- [x] Save current city, install/restart exact save, inspect affected stacked-road pickups and normal local loading. Verify finite accounting and cleanup; keep normal service settings/follow disabled.

No commits, version bumps, material changes or unrelated mod/playset changes. User explicitly authorized stop/install/restart when ready.
