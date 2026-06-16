# EZCode

EZCode is a .NET 8 host with a pluggable extension model for MCP tooling, code analysis, editor operations, Git integration, GitHub integration, and terminal execution.

## Structure

- `src/EZCode.Host`: host process, MCP server, extension loading, market client
- `src/EZCode.Plugins.Abstractions`: shared extension contracts and manifest models
- `src/Extensions/*`: built-in extensions shipped with the repository

## Running

The host supports two modes:

- `--interactive`: local interactive console mode
- `--mcp`: stdio MCP server mode

Examples:

```bash
dotnet run --project src/EZCode.Host/EZCode.Host.csproj -- --interactive
dotnet run --project src/EZCode.Host/EZCode.Host.csproj -- --mcp
```

Without arguments, the host automatically selects interactive mode when running in a terminal and MCP mode when stdin/stdout are redirected.

## Extension Discovery

The host scans extensions from:

- the installed extensions directory under the local EZCode data folder
- the repository development directory `src/Extensions`

Each extension must provide an `ezcode.json` manifest and an entry assembly matching the manifest declaration.

## Notes

- MCP mode does not print interactive banners or console prompts, so stdio stays protocol-safe.
- Built-in extension manifests are copied to the output directory during build for easier packaging and local development.
