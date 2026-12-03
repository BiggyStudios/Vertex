// The newest release, for the Download page to fall back on when GitHub's API doesn't answer (it limits how often each
// visitor can ask). Update it with each release: the files' names and sizes are on the release's GitHub page.
window.VertexReleases = [
    {
        tag: "v0.3.0-pre-alpha",
        name: "Vertex 0.3.0-pre-alpha",
        url: "https://github.com/BiggyStudios/Vertex/releases/tag/v0.3.0-pre-alpha",
        date: "2026-12-03T00:36:49Z",
        pre: true,
        notes: "",
        assets: [
            { name: "Vertex-0.3.0-pre-alpha-win-x64.zip", size: 12810786 },
            { name: "Vertex-0.3.0-pre-alpha-linux-x64.tar.gz", size: 17868271 },
            { name: "Vertex-0.3.0-pre-alpha-osx-arm64.tar.gz", size: 18158881 },
            { name: "Vertex-Samples-0.3.0-pre-alpha.zip", size: 2859267 },
            { name: "Vertex.Engine.0.3.0-pre-alpha.nupkg", size: 1586353 }
        ].map(a => ({ ...a, url: `https://github.com/BiggyStudios/Vertex/releases/download/v0.3.0-pre-alpha/${a.name}`, downloads: 0 }))
    }
];
