# Roadmap

Where Vertex is heading: roughly Unity's features, long term. Vertex already matches most of Unity's runtime. The gaps
are everyday conveniences, tools for making content, and editor scripting. Work goes through the stages in order, and
items are ticked off as they ship.

Already at roughly Unity's level:

- **Rendering:** physically based lighting, cascaded and point/spot shadows, baked lightmaps and probes, reflection
  probes, decals, volumetric fog, surface shaders and shader graphs, post effects, LODs, occlusion culling, terrain,
  render textures
- **Systems:** Jolt physics with joints and 2D physics, animator with state machines, IK and root motion, navmesh and
  behaviour trees, VFX and audio graphs, visual scripting
- **Scripting:** prefabs, data assets, background scene loading, coroutines, Invoke, lifecycle hooks, input axes, force
  modes, Unity's axes and names (`Vector3.Forward`, `Quaternion.Euler`, `Mathf`)
- **Shipping:** builds for Windows, Linux and Mac, tester keys, Steam and LAN multiplayer

## Stage 1: Quick wins

Small, self-contained pieces that Unity users reach for in their first week. Gamepads and input actions are in.

- [x] **Gamepad input:** controllers on Windows, Linux and Mac, with sticks and triggers in the input axes, rumble, and
  which pad is which.
- [x] **Input actions and rebinding:** named actions (Jump, Fire) bound to keys, mouse and pads, saved per player, with a
  helper for a rebinding screen, as in Unity's Input System.
- [x] **Rumble everywhere:** Xbox pads on Windows through XInput, PlayStation (USB) and Switch pads on Windows through HID,
  pads on Linux through evdev and on Mac through the GameController framework. PlayStation pads over Bluetooth on Windows
  don't yet: that needs reading them over HID too, as their rumble report changes what they send.
- [x] **Gizmos and debug drawing:** `OnDrawGizmos` and `OnDrawGizmosSelected` with wire spheres, boxes, lines and rays in
  the scene view; `Debug.DrawLine` and `DrawRay` while playing and in debug builds.
- [ ] **Line and trail renderers:** lasers, bullet tracers, ropes and sword trails, with width and colour along the line.
- [ ] **`[SerializeField]`:** private fields shown in the inspector and saved. `[HideInInspector]`, `[NonSerialized]`,
  `[Range]`, `[Header]` and `[Tooltip]` are already there.
- [ ] **Animation events:** call a method on a chosen frame of a clip (footsteps, hit frames), set in the animation panel.

## Stage 2: Workflow

The things that make a bigger project manageable: reusing prefabs with changes, finding what's slow, and smoother
animation.

- [ ] **Prefab overrides:** change a value on one instance, see it marked as overridden, then apply it to the prefab or
  revert it. Editing the prefab updates every instance but keeps their overrides.
- [ ] **Prefab variants:** a prefab based on another (a fast zombie from the zombie) that follows the base's changes.
- [x] **Profiler:** a per-frame timeline in the editor: scripts, physics, animation, rendering and GPU time, with spikes
  to click into. Today there's only `Renderer.Stats` and `r_showstats`.
- [ ] **Blend trees:** blend clips by one or two values (speed, direction) inside an animator state: walk to run,
  strafing.
- [ ] **Blend shapes:** imported morph targets with weights to animate: faces, breathing, damage.

## Stage 3: Editor scripting

Letting game code extend the editor is what makes Unity feel endlessly flexible. Today Vertex's editor is closed to game
code. This is one large piece of work: the editor's immediate-mode UI would need a public, stable face for games to draw
with.

- [ ] **Editor code in game projects:** an Editor folder or attribute for code that runs in the editor only and is left
  out of builds.
- [ ] **Custom inspectors:** replace or add to a component's inspector, as `[CustomEditor]` does.
- [ ] **Property drawers:** draw one field type or attribute your own way everywhere it appears.
- [ ] **Editor windows and menu items:** dockable panels and menu entries of your own, as `EditorWindow` and
  `[MenuItem]` do.
- [ ] **Scene handles:** drag your own points and radii in the scene view, with undo.

## Stage 4: Content tools

Tools for building levels, cutscenes, 2D games and menus without writing code for each.

- [ ] **Timeline:** cutscenes and scripted sequences: tracks for animation, audio, activation and camera cuts, scrubbed
  in the editor.
- [ ] **Camera rigs:** follow and orbit cameras, blends between cameras and camera shake, as Cinemachine does. The spring
  arm is a start.
- [x] **Splines:** curves to edit in the scene view, for paths, roads, rails and moving platforms.
- [ ] **Terrain trees, grass and wind:** painted foliage drawn in bulk, bending in the wind.
- [x] **2D toolkit:** tilemaps, a sprite atlas, 9-slice sprites, sprite animation, 2D lights, one-way platforms.
- [ ] **UI extras:** dropdowns, rich text, and sharp text at any size (SDF fonts, as TextMeshPro has). (Scroll views are in.)
- [x] **Localization:** string tables per language, swapped at runtime, with fonts that cover them.
- [x] **Audio mixer:** groups and buses with volume and effects, snapshots to blend between, reverb zones.
- [ ] **Video player:** play a video onto the screen, a material or the UI.

## Stage 5: Engine depth

Deeper features that bigger or more realistic games need.

- [ ] **Humanoid retargeting:** one set of animations shared across differently built characters, as Unity uses Mixamo
  and Asset Store animations.
- [ ] **Ragdolls:** a ragdoll set up from a skinned character's bones in one step, and blending from animation into it.
- [ ] **Wheel colliders and vehicles:** suspension, grip and engine torque on Jolt's vehicle support.
- [ ] **Cloth:** capes, flags and curtains that move with wind and bodies.
- [ ] **GPU skinning:** bend skinned meshes on the GPU for crowds.
- [x] **More post effects:** depth of field, motion blur and screen-space reflections, beside the bloom, ambient
  occlusion and FXAA already there. (Temporal anti-aliasing was tried and taken out again: it smears and softens
  things that move.)
- [ ] **Particle extras:** collisions with the world, sub-emitters (sparks on impact) and particle trails.
- [x] **Networking extras:** RPCs, synced variables, client prediction and lag compensation. Today it's synced
  transforms plus hand-written messages.

## Platforms and pipeline

Where games can ship and how they're built and extended. These run alongside the stages rather than after them.

- [ ] **Test on a real Mac:** Mac builds go through MoltenVK but have never run on a real Mac.
- [ ] **Steam Deck:** check the Linux build and controls on a Deck once gamepads are in.
- [ ] **Hot reload during play:** change a script while playing and keep going, without stopping play mode.
- [ ] **Asset bundles and mods:** load extra packs after release, for DLC and user-made content.
- [ ] **Android and iOS:** touch input, a lighter rendering path and mobile builds.
- [ ] **WebGL:** a full port: Jolt, OpenAL Soft, Assimp and GLFW have no browser builds.
- [ ] **Consoles:** needs publisher access to each console's tools, so it's the very long term.

## Steam tooling (optional package)

First-class Steam support in an optional Vertex.Steam package, so games that don't ship on Steam carry none of it.
Today Steam is only used for multiplayer (lobbies, invites, joining through friends), and Steamworks is built into the
core engine.

- [ ] **Split Steam into its own package:** Steamworks.NET and the Steam transport move out of the core engine into
  Vertex.Steam. Builds without it ship no steam_api library.
- [ ] **Steam starts on its own:** the app ID goes in project settings, and Steam starts with the game, not only with the
  `NetworkManager`. Play mode and builds get the right `steam_appid.txt`.
- [ ] **Achievements and stats:** defined in the editor, unlocked from code or visual scripts, and testable offline.
  They're checked against what's set up on Steam.
- [ ] **Leaderboards:** upload scores and read the top, friends' and around-me entries.
- [ ] **Steam Cloud saves:** `SaveFile` writes go to Steam Cloud when the package is in, with conflicts handled.
- [ ] **Rich presence:** the game's own status text ("Level 3, wave 12") beside the join info already set for lobbies.
- [ ] **Overlay and Steam Input:** pause when the overlay opens, and Steam Input as a source for the gamepad actions in
  Stage 1.
- [ ] **DLC and ownership:** check owned DLC and app ownership, alongside the tester keys.
- [ ] **Workshop:** upload, subscribe to and load user content, tied to the mods item above.
- [ ] **Upload builds from the editor:** Build Game pushes a build to a Steam branch through SteamPipe, with depots per
  system.
- [ ] **Visual-script nodes:** nodes for achievements, stats, leaderboards and presence.
