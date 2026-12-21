# Model Context Protocol C# SDK attribution

The vendored `model-context-protocol-LICENSE` is the comprehensive licensing document from
`modelcontextprotocol/csharp-sdk`. It includes the full Apache-2.0 license
text, the full MIT license text, and a pointer to CC-BY-4.0 for documentation.

The MCP project is undergoing a transition from MIT to Apache-2.0; older
contributions remain under MIT until each contributor consents to relicense.
The single bundled LICENSE file covers all three regimes — Apache §4(d) is
satisfied because the MIT and CC-BY-4.0 attributions are included alongside
the Apache license terms in the same document.

## Provenance

- Source URL: https://raw.githubusercontent.com/modelcontextprotocol/csharp-sdk/v2.4.1/LICENSE
- Source URL: https://raw.githubusercontent.com/modelcontextprotocol/csharp-sdk/v2.4.1/THIRD-PARTY-NOTICES.txt
- Vendored from: `modelcontextprotocol/csharp-sdk`, tag `v2.4.1`

## Third-party notices

The vendored `model-context-protocol-THIRD-PARTY-NOTICES.txt` is upstream's
`THIRD-PARTY-NOTICES.txt`, whole. It is owed for its first notice: the SDK's
code grew from mcpdotnet, and mcpdotnet's MIT license asks that its copyright
notice go with all copies or substantial portions. The `LICENSE` file does not
carry that notice. The NuGet packages carry neither file, so both are taken
from the repository. Of the two other notices, Polyfills' is word for word
`dotnet-foundation-LICENSE`, and URI Template Tests covers test data that the
packages do not hold; they ship because the file is vendored whole, which keeps
the upstream-drift check a byte comparison.

## NOTICE file

Checked at v2.4.1: upstream has no `NOTICE` file at the repo root. The
license-transition explanation at the top of the `LICENSE` file (the
paragraphs before the Apache license body) is what serves as the equivalent
attribution notice. Apache §4(d) requires NOTICE redistribution **if the
work includes one** — the MCP SDK does not, so this requirement is satisfied
vacuously. The third-party notices above are a separate obligation, under the
MIT licenses they quote.

## Refresh procedure

When the MCP SDK packages bump:

```powershell
Invoke-WebRequest `
  -Uri https://raw.githubusercontent.com/modelcontextprotocol/csharp-sdk/v<version>/LICENSE `
  -OutFile model-context-protocol-LICENSE
Invoke-WebRequest `
  -Uri https://raw.githubusercontent.com/modelcontextprotocol/csharp-sdk/v<version>/THIRD-PARTY-NOTICES.txt `
  -OutFile model-context-protocol-THIRD-PARTY-NOTICES.txt
```

Update both `Source URL:` lines above, and read the notices for one that the
bundled packages no longer need or a new one that changes what is owed. If a
`NOTICE` file appears upstream in a future version, vendor it as
`model-context-protocol-NOTICE` next to
`model-context-protocol-LICENSE` and remove the Apache §4(d) note from this README.
