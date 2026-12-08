# What's new

Each version of Vertex, newest first: what was added, then what was fixed. The docs site's What's New page and each
GitHub release's notes are made from this file, so add to the top version as things change (one line each, saying what
changed for whoever makes games with Vertex).

## Pre-alpha 0.4

Not released yet.

### Added

- **Who sent a network event:** `NetworkEvent.Sender` is the machine it came from as the transport knows it (on Steam, the sender's Steam ID, which Steam vouches for), so a host can let one player do what others can't; unlike `From`, a name, the sender can't make it up. `SteamTransport.LocalUser` is the Steam ID of whoever's logged in to Steam on this computer, with or without a room.
- **Rooms say what's going on in them:** a host sets `Network.RoomDetails` ("On the island", "Zone 3 of 8") and room searches show it with each room as `RoomInfo.Details`, on Steam and on the local network. `NetworkManager.FriendsOnly` changed while hosting on Steam opens the room to everyone (listed in searches) or closes it to friends there and then, and a Steam room with no `RoomName` is named after its host.
- **Microphones and streamed sound:** `Microphone` lists the microphones there are and records from the one picked (mono 16-bit samples, read each frame), and `AudioStream` plays sound that arrives bit by bit (a voice over the network, sound made by code), everywhere alike or from a point in the world, starting again smoothly after it runs dry. Together they make voice chat.
- **Indoors looks indoors: sky occlusion.** `Lighting.SkyOcclusion` keeps the sky's soft light (and its reflections and the fog's glow) off whatever is under a roof, a bridge, a canopy or an overhang, so a building's inside is lit by its lamps, its windows and the sunlight through its doors instead of as evenly as out in the open. It's worked out each frame from above, round the camera, from static things that cast shadows, so it needs no baking and works for levels made as the game runs; `SkyOcclusionSoftness` sets how softly it fades in under eaves and through doorways. `SkyOcclusionReach` sets how far round the camera it reaches (80 by default): raise it for big buildings, or a long hall's far end is lit as if out in the open. Past the sun's shadow distance, what's under a roof stays out of the sun too, instead of lighting up as the shadows end. Costs about one more shadow cascade.
- **Sun shafts:** `Lighting.SunShafts` streams god rays from the sun past whatever stands in front of it (clouds, leaves, rooftops), strongest looking towards it.
- **Flickering lights:** `Light.Flicker` makes a light waver like a flame, each in its own time, for torches, candles, lanterns and fires, with no script.
- **VSync off really is uncapped:** with `Screen.VSync` off, Vulkan now shows each frame as soon as it's drawn (Immediate, which can tear, as in other games), falling back to Mailbox only where there's no Immediate. Mailbox was still held to the screen's refresh on laptops with two GPUs: a game that drew at 500 fps showed 144.
- **Many prefabs ready at once:** `Prefab.LoadFiles(prefabs)` loads every file a set of prefabs uses (models, textures, materials, sounds, and what prefabs inside them use) on all the computer's cores, for a game about to put out lots of different ones; different model files now load at the same time instead of one after another; and where saved objects' files are is remembered across all prefabs until a file changes. A first Play of a big scene in the editor (or a game's first map) no longer hangs while every model is read in turn.
- **Faster in busy games.** A prefab's copies no longer take its file apart and look on the disk for every file it uses each time one's made, so a crowd made at once costs a tenth of what it did (35 enemies: 44 ms down to 4); particles are put in order for drawing in half the time; and an event sent about no object in particular only goes to the components that listen for events, not every component in the scene.

## Pre-alpha 0.3

Released 2026-12-03.

### Added

- The log says each time Steam's overlay opens, and whether the player opened it (Shift+Tab) or the game did.
- **Steam invites without the overlay, and the overlay in games Steam didn't start:** `NetworkManager.Friends` lists the player's Steam friends (those playing first) and `InviteFriend(id)` invites one, sent as a Steam chat message with a button to join, so a game can show its own invite list. A game's window connects to Steam before it opens when its start scene's network manager uses Steam, and lets Steam's overlay in, so the overlay draws in built games and in games run from a terminal or an IDE: Steam only switches its Vulkan overlay on for games it starts, and only draws in games that connected before making their graphics (`NetworkManager.StartSteamEarly(appId)` does the same for a game that connects some other way). Steam stays connected until the game closes, or the editor stops playing. `InviteFriends()` now returns false when the overlay isn't working (`SteamOverlayWorks`), instead of opening nothing.
- **Rooms for friends, and Steam invites:** `NetworkManager.FriendsOnly` hosts a Steam room only the host's friends can join (from the friends list or an invite), and `InviteFriends()` opens Steam's invite overlay. Accepting an invite while the game runs raises `NetworkManager.JoinRequested`, so a game can get ready (open a scene, say) before joining; with nothing listening it joins straight away, as before.
- **Building from source works offline:** every NuGet package Vertex is built with is in the repository (`ThirdParty/NuGet`), so a clone or a downloaded zip of the source builds and runs its tests without internet, given the .NET 10 SDK.
- **A tidier download.** The editor's download has just the editor at the top: open `Vertex.exe` on Windows, `Vertex.app` on a Mac (a proper app now, opened from the Finder) or `./Vertex` on Linux, with the editor's own files kept in `Data`. The samples are a download of their own on the Download page, for every system, with the blank game written in code and the engine's package (in `Packages`) beside them. The editor has Vertex's icon.
- **Unity's names for vectors, rotations and maths:** `Vector3.Forward`, `Up`, `Right`..., `v.Normalized` and `v.Magnitude`, `Vector3.Angle`, `SignedAngle`, `MoveTowards`, `ClampMagnitude`, `Project` and `SmoothDamp`; `Quaternion.Euler`, `LookRotation`, `AngleAxis`, `FromToRotation`, `RotateTowards`, `rotation.EulerAngles` and `rotation * vector`; and a `Mathf` class (`Clamp01`, `Lerp`, `InverseLerp`, `DeltaAngle`, `MoveTowards`, `SmoothDamp`, `RoundToInt`, `PerlinNoise`...), so scripts written for Unity need fewer changes.
- **+Z is forward, as in Unity.** Vertex's axes are Unity's now: +X right, +Y up and +Z forward. `Transform.Forward`, cameras, lights, `LookAt` and spring arms face +Z, a positive yaw turns right and a positive pitch tips down, and models from glTF, FBX and OBJ files come in mirrored left to right as Unity has them, so one made facing +Z faces forward. The built-in shapes, the editor and the samples have been turned round to match. Scenes and code made before need their Z turned round (positions' Z, and turns about X and Y), as the samples' were.
- **Lists in the inspector:** a component's lists and arrays (of numbers, vectors, objects, prefabs, settings of its own...) show as lists: type how many there are, add one with + (a copy of the last), take one away with its ×, and change each in place, each change one undo.
- **Input axes:** `InputSystem.GetAxis("Horizontal")` eases from -1 to 1 as the keys are held, `GetAxisRaw` jumps, `GetAxis("Mouse X")` is how far the mouse moved, and `GetButton`, `GetButtonDown` and `GetButtonUp("Jump")` read buttons by name. Horizontal, Vertical, Mouse X, Mouse Y, Mouse ScrollWheel, Fire1 to 3, Jump, Submit and Cancel are there to start with, as in Unity; `InputAxes.Define` adds more and their keys can be changed. Visual scripts have a Named Axis node.
- **Force modes:** `Rigidbody.AddForce` and `AddTorque` take a `ForceMode`: Force, Acceleration (the same whatever it weighs), Impulse or VelocityChange (a jump or dash that's the same whatever it weighs). `AddRelativeForce` and `AddRelativeTorque` push along the body's own axes.
- **Awake, OnEnable and OnDisable.** A component gets Awake once as it comes into a running game (before any Start, even if it's disabled; a prefab's copy wakes as it's made, where it was put), OnEnable whenever it starts running and OnDisable whenever it stops (disabled, its object switched off, or destroyed, before OnDestroy). `Invoke(nameof(Explode), 2f)` calls a method after a delay and `InvokeRepeating` calls it again and again, with `CancelInvoke` and `IsInvoking`.
- **Terrains.** Create › 3D Object › Terrain makes ground to sculpt and paint in the scene view, with a .terrain file of its own. Select it and pick a tool on its card: Raise or Lower (Shift lowers), Flatten (Shift-click takes the height under the mouse), Smooth, Paint (up to 8 layers, each a picture repeated across the ground with its own normal map, tint, roughness and metalness) and Holes (for caves and tunnels). The brush has a size (`[` and `]`), strength and softness, and each stroke is one undo. It's drawn in pieces with less detail further away, casts and takes shadows, gets decals, and a Terrain Collider makes it solid; navmeshes are built over it. Game code can ask its height and slope (`Terrain.HeightAt`, `NormalAt`, `Raycast`) and reshape it as it runs with `TerrainBrush` (craters, worn paths).

### Fixed

- With three or more players on Steam, someone joining sometimes never saw one of the others (or wasn't seen by them) till they left and came back: what an earlier player sent the newcomer could arrive before the host's word that the newcomer was in, and was thrown away. It's now kept and handed over once they're in.
- Accepting a Steam invite while the game was running crashed it: the game left its room for the friend's from inside Steam's own callback, which shut Steam down under it. The invite is now passed on (`NetworkManager.JoinRequested`) once Steam's callbacks are done.
- The way a navigation agent takes round a corner is pulled tight whichever side the corner is on (before, a corner lined up with the next stretch could send it the long way round).

## Pre-alpha 0.2

Released 2026-12-01.

### Added

- **Decals.** A Decal paints a picture onto whatever is inside its box (bullet holes, blood, dirt, puddles, signs), wrapping over the shapes there and leaving surfaces that face away alone. Its Color tints it, Roughness makes what it paints shiny or matt, Layers keeps it off the player or anything else, and Sorting Order puts one over another. Nothing is added to the scene's meshes, so decals cost little to add and move; the nearest 64 in view are drawn.
- **Reflection probes.** A Reflection Probe takes a picture all the way round of the static meshes in its box and the sky, and shiny surfaces inside the box reflect that instead of the sky, so indoor floors and metal reflect their room. Box Projection lines reflections up with the room's walls, the smaller box wins where they overlap, and a probe takes its picture again by itself when what's in it, the lights or the sky change (nothing to bake). Realtime probes take theirs every frame, moving things included. `r_showstats` shows how many were redrawn.
- **HDRI skies.** Lighting's Sky can be a Texture: a panorama picture, best an HDR file, drawn behind everything, reflected in shiny surfaces (blurred in rough ones) and lighting the scene, baked light included. Sky Rotation turns it to line its sun up with yours, and Sky Intensity brightens or darkens it. Textures load `.hdr` files with their full brightness (`Texture.HdrPixels`).
- **Shadows with holes.** Alpha Cutoff leaves holes in shadows too (leaves, fences), see-through materials cast as much shadow as their alpha (a faint one for clear glass), and Double Sided surfaces cast shadows from either face.
- **Occlusion culling.** A camera's Occlusion Culling skips drawing what's wholly hidden behind big static meshes (walls, buildings, hills), worked out each frame with nothing to bake. It's off to start with: turn it on for indoor levels and dense cities. `r_showstats` shows what it hid and what it cost, and `r_occlusion` switches it for every camera.
- **LOD groups.** A LOD Group shows simpler versions of a model further away (its children are the levels, up to four), and nothing once it's too small to see. Models whose parts are named `_LOD0`, `_LOD1`... get one when they're added, and `LodGroup.Bias` trades detail for speed everywhere at once.
- **Loading in the background and stacking scenes.** `Scene.LoadInBackground` reads a scene and everything it uses on another thread while the game carries on, then switches to it at the start of a frame. It gives a `Progress` for loading screens, can hold at 90% until the game says go (`SwitchWhenReady`), and can be waited for in a coroutine. `Scene.Active.AddInBackground` stacks another scene's objects on the open one (keeping its lighting), and `Remove()` takes them off again. `GameObject.KeepOnLoad` keeps an object (a player, a game manager) and everything under it when the scene changes.
- **Data assets.** Write a class from `DataAsset` with the values it holds (a weapon's damage, an enemy's health, a loot table), then make files of it with Create › Data Asset and fill them in the inspector. A component's field of that type gets a slot that only offers files of it. Everything given the same file shares it, changes are saved to the file as they're made, and code loads one with `Assets.LoadData<T>`.
- **Texture settings.** Select a texture to set its Wrap (Repeat, Clamp, Mirror), Filter (Point, Bilinear, Trilinear), Anisotropy, Mipmaps, Max Size and Compression: Normal (BC1/BC3, a quarter to an eighth of the graphics memory) or High Quality (BC7), with normal maps compressed as BC5. They're kept in a file beside the picture and used in the editor and the built game. Compressing happens in the background the first time and is kept, and Build Game compresses ahead, so games never wait. The same settings are on `Texture` for textures made in code.
- **See-through materials.** A material's Transparency makes it Fade (all of it fades by its alpha), Glass (highlights and reflections stay however clear it is) or Additive (adds light, casts no shadow). Alpha Cutoff cuts clean holes for leaves and fences, Double Sided draws both faces, and see-through surfaces are drawn furthest first, with a Sorting Order to put one over another. Surface shaders work with all of them.
- **Tags and layers.** Every object has a tag (`GameObject.FindWithTag`, `FindAllWithTag`, `CompareTag`) and is on one of 32 layers, named in the new File › Tags and Layers window and picked at the top of the inspector. Layers decide which cameras draw an object (`Camera.CullingMask`), which raycasts hit it (`LayerMask` on `Raycast` and `SphereCast`; Ignore Raycast is skipped unless asked for), and which colliders collide with which (`Layers.SetCollide`, or the window's Collisions).
- **Coroutines:** `StartCoroutine` runs a method that pauses at each `yield return` and carries on later: `WaitForSeconds`, `WaitForSecondsRealtime`, `WaitUntil`, `WaitWhile`, `WaitForFixedUpdate`, `WaitForEndOfFrame`, another coroutine, or a `Task`. `StopCoroutine` and `StopAllCoroutines` stop them, and they stop by themselves when their object is destroyed or made inactive.
- **Vulkan everywhere.** Macs render with Vulkan too, through MoltenVK, which comes with the engine (nothing to install). The OpenGL renderer is gone, and a computer without Vulkan 1.3 says so in a message box instead of failing quietly.
- **Tester builds.** Build Game can make a build for one tester: who it's for and the last day it works are signed into the program, and past that day it says so instead of starting. File › Tester Builds lists the builds made.
- **Packed assets.** Built games pack their assets into one scrambled file by default, so players can't easily copy them out. Build Game's Assets: As a Folder keeps them loose, for mods.
- **Safe saves.** `SaveFile` keeps a game's saves scrambled and signed, so one changed by hand is refused, with the last three saves kept as backups to fall back on.
- Mac builds come with an Open script beside the app that signs it on the player's Mac and opens it, and a note saying how to run it.
- **Lighting:** Haze (a thin fog that starts right at the camera, softens the distance and hides the sky low down), Stars (a twinkling star field in the gradient sky), Sun Size (a bigger sun, or a moon), Cloud Color, and Outline Width (thick cartoon outlines as well as fine ones).
- Surface shaders can move their mesh's corners with a vertex function of their own: grass and leaves in the wind, water's waves.
- `Time.Scale` slows down or speeds up the game's time and physics, for slow motion and hit-stops. `Time.UnscaledDeltaTime` and `Time.UnscaledTotalTime` keep real time.
- `Scene.LoadSoon`: a scene asked for in an Update opens at the start of the next frame.
- Raycasts can be told which colliders to see through, as if they weren't there (a game's shots past its own hit boxes and flying pieces).
- **Fullscreen on Play:** a button beside the play controls makes playing fill the whole screen with the game. F11 switches back to the editor while playing, and Ctrl+P stops even while the game has the keys.
- **Room lists:** `NetworkManager` lists the rooms on Steam or the local network and joins the one picked. A friend of anyone in a Steam room can join from the Steam friends list, not just the host's friends.
- Network transforms glide steadily between updates, carrying on at the speed the last ones showed, and jump straight to where something teleported.
- **Navigation for crowds:** a goal that can't be walked to is gone to from beside it, a search stops at a limit and goes as near as it got, agents pushed off their way find a new one at most twice a second, and keeping apart only looks at agents nearby.
- Navmeshes are made of fewer, squarer pieces (a third fewer on hilly ground), and ways skip corners they can walk straight past.
- **Faster:** every copy of a mesh with one material is a single instanced draw (scene and shadows); big scenes run far faster (finding components, objects with no code, transforms keeping their world matrix, physics); navmeshes build several times faster, on every core; logging no longer stalls the game; and the engine is optimised in Debug builds too, as games are usually run that way.
- `Screen.VSync` can turn vsync off, for frame rates past the screen's.

### Fixed

- A texture's picture in the inspector and the Assets panel follows its settings as they're changed: set to Point it shows square pixels, and a smaller Max Size shows it smaller. UI images of a texture set to Point keep square pixels too.
- GPU particles follow a camera's Culling Mask, as everything else does.
- A coroutine that loads another scene (or destroys its own object) no longer throws an error as it stops.
- Tester builds' folders drop characters Windows can't have in a name (a colon in "Sam: QA") on every system, so one made on a Mac or Linux can be copied to Windows.
- Characters stand still on slopes they can walk on, and walk up them at nearly full speed: the ground only stops a fall, it no longer eats the speed along it.
- Navmesh agents only turn to face where they walk: shoved by others while standing, they keep facing as they were.
- Objects an `OnDestroy` destroys go too: they were left in the scene.
- Network events reach other machines with all their values, not just the first eight.
- A navmesh's rectangles no longer stagger thin strips across the whole map along a diagonal edge.

## Pre-alpha 0.1

Released 2026-11-19.

### Added

- The first release: the engine, the editor, the samples and the tutorials, for Windows, Linux and macOS.
