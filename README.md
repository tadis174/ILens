![Tadis](tadis.svg)

# ILens

MCP server for inspecting compiled .NET assemblies.

## Purpose and limits

ILens lets an AI agent, such as Claude Code, look inside a compiled .NET assembly. The agent can list types, read one method as C#, find out who calls it, search the decompiled code, compare two builds, or list what a Harmony mod patches.

Without such a server, an agent usually runs `ildasm` or `ilspycmd` in a shell. Both write out a whole file as text. That text stays in the agent's context, and the client sends it again with every later turn. ILens answers only the question asked:

| Task | `ilspycmd` cost | ILens tool | ILens cost |
|------|----------------:|------------|-----------:|
| List the public types in a namespace | 1,249,164 tokens | `find_types` | 987 tokens |
| See the API surface of one mid-sized class | 1,249,164 tokens | `list_members` | 692 tokens |
| Find which types expose a given method | 1,249,164 tokens | `find_methods` | 668 tokens |

*Measured against `ICSharpCode.Decompiler.dll` 11.3.0.10298 on 2026-12-25. Token figures are character counts divided by 4, not a real tokenizer.*

ILens only reads. You can ask only about assemblies in the folders you allow. To understand them, ILens also reads the libraries they refer to, such as those of the installed .NET. It makes no network calls, and it stores nothing on your disk.

ILens is built for assemblies written in C#, and the code it shows is always C#. It also reads assemblies written in F#, Visual Basic or C++/CLI. Their decompiled code can be inexact where the source language has something that C# lacks.

## Built on ILSpy

ILens would be nothing without [ILSpy](https://github.com/icsharpcode/ILSpy). The decompiler, the analyzers and the type system that lets ILens speak about an assembly in C# terms are the work of the ILSpy team, not of ILens. ILens is a thin layer on top that makes them usable for AI agents.

ILSpy is free to use under the MIT License. That is the only reason ILens can exist. If ILens is useful to you, please consider giving [ILSpy](https://github.com/icsharpcode/ILSpy) a star. They earned it.

Please report problems with ILens on [ILens's own issue tracker](https://github.com/tadis174/ILens/issues), not on ILSpy's. The ILSpy team has enough work of its own.

## Installation

ILens needs Windows 10 or 11 on an x64 processor. You do not have to install .NET.

Close the Claude app completely, run this command in a terminal, and open the app again:

```powershell
winget install Tadis.ILens
```

The command needs no administrator rights. Windows gives a program its `PATH` only when the program starts, so an app that was already open does not find `ilens`.

`ILens.exe` is not signed. If Smart App Control is on in Windows 11, Windows can refuse to start it. The guide [explains the block and the options](https://tadis174.github.io/ILens/guide.html#smart-app-control).

On Linux and macOS, .NET developers can [build ILens from the source](https://tadis174.github.io/ILens/guide.html#build-from-source).

## First steps

1. Add ILens to the file `.mcp.json` in the root folder of your project. Replace the path with the folder that holds your assemblies:

   ```json
   {
     "mcpServers": {
       "ilens": {
         "command": "ilens",
         "args": [
           "--allow-root", "C:\\path\\to\\dlls"
         ]
       }
     }
   }
   ```

2. Start a **new** Claude Code session in the project. A resumed session does not find ILens.
3. Ask a question about one of your assemblies, such as "Which public types are in `MyApp.dll`, and who calls `OrderService.Cancel`?"

For another client, such as the chat of Claude Desktop, see [the guide](https://tadis174.github.io/ILens/guide.html#appendix-desktop).

## Documentation

- The [user guide](https://tadis174.github.io/ILens/guide.html) covers installation, setup, typical tasks, security, updating and troubleshooting.
- The [tool reference](https://tadis174.github.io/ILens/reference.html) describes each tool in detail and explains the error messages.

Both also come with each release, as `guide.html` and `reference.html`.

## Building from source

You need the .NET 10 SDK.

```bash
dotnet build Core/Core.csproj -c Release
```

On Windows, `dotnet publish Core/Core.csproj -c Release` makes a complete release in `Build/dist/`. It needs PowerShell 7 and a clean working tree, and it raises the version number with a commit.

## License

ILens is released under the [MIT License](LICENSE). The file `third-party-licenses/INDEX.md` names every library that ILens contains, and its license.
