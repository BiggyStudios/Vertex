# Third-party packages

`NuGet/` has every NuGet package Vertex is built with: the engine's (Silk.NET with GLFW, Vulkan and OpenAL Soft,
Jolt, Assimp, shaderc, MoltenVK, Steamworks.NET, BCnEncoder, StbImageSharp, FontStashSharp...), the tests' (xUnit and
.NET's test packages), and the packages those use in turn. The `nuget.config` at the top of the repository makes it a
package source, so a copy of the repository (cloned, or downloaded as a zip) builds and runs its tests without
internet:

```sh
dotnet build Vertex.slnx
dotnet test Vertex.Tests
```

You still need the .NET 10 SDK installed. nuget.org stays a source as well, for anything new: with no internet, a
restore waits a little for it, then carries on with what's here.

Each package keeps its own licence inside it (the `.nupkg` files are zips). They're the packages exactly as nuget.org
has them.

## Adding or updating a package

Change the `PackageReference` as usual, then run:

```sh
pwsh -File ThirdParty/Update.ps1
```

It adds the packages now used and takes out ones that aren't. Commit what it changes with the project change. The
tests on GitHub restore from this folder alone, and fail if a package is missing from it.

Not here: what only the release downloads need (`Tools/Release`), which GitHub's machines fetch when making a release.
Those packs follow the .NET SDK's version, so they can't be kept here for everyone.
