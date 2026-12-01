Vertex samples $(VertexVersion)
==============================

The finished games from Vertex's tutorials, a city to walk round, and a blank game written in code to start from. They
go with the Vertex $(VertexVersion) editor, a separate download: https://biggystudios.github.io/Vertex/download.html


What's here
-----------

  Samples/Duel/        A 1v1 multiplayer shooter made in the editor, with C# scripts and with visual scripts.
  Samples/NeonCity/    A rainy street at night, lit by neon through volumetric fog, with a night market to walk into.
  Samples/CodeOnly/    Coin Grab: a whole game in one C# file.
  Starter/             A blank game written in code, to copy and make your own.
  Packages/            The engine as a NuGet package. The games here are built with it outside the editor.


Trying them
-----------

They need the .NET 10 SDK: https://dotnet.microsoft.com/download/dotnet/10.0

  - In the editor: File > Open Project, and pick Samples/Duel/Duel.vertexproject (or NeonCity's). Press Play.
  - On their own: open a terminal in this folder and run  dotnet run --project Samples/CodeOnly
    (or Samples/Duel, Samples/NeonCity, or Starter).
  - The duel against yourself on one computer: run  dotnet run --project Samples/Duel -- -lan  twice, and press Enter
    in each window. The first hosts and the second joins.


Games written in code, outside this folder
------------------------------------------

The nuget.config here tells the projects in this folder where the engine's package is. To use the engine from a
project anywhere else, tell .NET where the package is, once:

  dotnet nuget add source "<this folder>/Packages" --name Vertex

then add it to your project:

  dotnet add package Vertex.Engine --version $(VertexVersion)
