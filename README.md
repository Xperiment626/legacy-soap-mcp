# legacy-soap-mcp

[![ci](https://github.com/Xperiment626/legacy-soap-mcp/actions/workflows/ci.yml/badge.svg)](https://github.com/Xperiment626/legacy-soap-mcp/actions/workflows/ci.yml)

**Interactive demo (runs in the browser, no API calls):** https://xperiment626.github.io/ai-demos/mcp.html

**Let Claude work with an old SOAP/ASMX system without rewriting it.**

`legacy-soap-mcp` reads a service's WSDL and exposes every operation as a [Model Context Protocol](https://modelcontextprotocol.io) tool, so Claude Desktop, Claude Code or any MCP client can search records, check status and (with confirmation) make changes in a legacy .NET Framework system.

The repo includes a mock ASMX service from a fitness-club management system (members, memberships, classes, bookings, invoices) so everything runs locally with no access to a real system.

```
Claude / MCP client ──stdio, JSON-RPC──▶ legacy-soap-mcp ──SOAP 1.1 over HTTP──▶ GymService.asmx (.NET Framework)
                                          │
                                          ├─ WSDL → tools + JSON Schemas
                                          ├─ argument validation
                                          ├─ confirm gate for writes
                                          └─ audit log (no personal data)
```

## Why

Lots of line-of-business systems still run on ASMX web services, often with no documentation beyond the WSDL. Rewriting them to get "AI features" is slow and risky. A thin MCP bridge gets an assistant working against the real system in days, and keeps the old system as the source of truth.

## What it does

- **WSDL in, tools out.** Parses WSDL 1.1 (document/literal, wrapped, as ASMX emits it) and generates one MCP tool per operation: `GetMembershipStatus` becomes `get_membership_status`, with a JSON Schema built from the XSD types (`int` → integer, `date` → `YYYY-MM-DD` string, optional fields from `minOccurs="0"`).
- **Safe by default for writes.** Operations that change data (`Book…`, `Cancel…`, `Update…`, `Delete…` and similar, or anything you mark in overrides) get a `confirm` flag. Without `confirm: true` the server returns a preview and **never calls the service**. Tools carry MCP `readOnlyHint` / `destructiveHint` annotations so clients can show approvals.
- **Errors the model can act on.** Bad arguments are caught before any SOAP call ("'date': expected a date as YYYY-MM-DD"). SOAP faults ("Class is full.") come back as tool errors instead of crashing the session.
- **SOAP XML → plain JSON.** Results are converted to JSON (arrays, numbers, booleans, nulls) so the model doesn't have to read envelopes.
- **Docs for undocumented APIs.** `--gen-docs` writes a Markdown reference ([docs/API.md](docs/API.md)) with every operation, its parameters, whether it's a read or a write, and a sample request envelope. Useful as step one with a client before writing any code.
- **Controls for production.** `MCP_READ_ONLY=true` hides every write tool. `MCP_ALLOWED_OPERATIONS` is an allow-list. An overrides file adds human-written descriptions, reclassifies operations or hides them.
- **Audit trail without PII.** Every call logs tool, read/write, confirmed, outcome and duration to stderr as JSON. Argument values are never logged.
- **No dependencies.** The MCP protocol (JSON-RPC 2.0 over stdio, revision `2025-06-18`) is implemented directly on `System.Text.Json`, so it's easy to audit and to run next to old systems.

## Run it

Requires the .NET 8 SDK.

```bash
dotnet build -c Release

# 1) start the mock legacy service
dotnet run --project src/GymSoft.MockApi            # http://localhost:5080/GymService.asmx?wsdl

# 2) generate docs from the WSDL
dotnet src/LegacySoapMcp/bin/Release/net8.0/legacy-soap-mcp.dll \
  --wsdl http://localhost:5080/GymService.asmx?wsdl --gen-docs docs/API.md

# 3) connect it to Claude Desktop: see docs/claude-desktop-config.json
```

Then ask Claude things like *"Does Ana Torres have unpaid invoices?"* or *"Book Carla into tomorrow's yoga class"*. For the booking, Claude gets a preview first and has to ask you before it can confirm.

### Configuration

| Option | Env var | What it does |
|---|---|---|
| `--wsdl <url or file>` | `LEGACY_WSDL` | Where to read the WSDL from (required) |
| `--endpoint <url>` | `LEGACY_ENDPOINT` | Override the `soap:address` in the WSDL (e.g. internal hostname) |
| `--overrides <file>` | `MCP_OVERRIDES` | Descriptions / write flags / hidden ops per operation ([example](overrides.example.json)) |
| | `MCP_READ_ONLY=true` | Expose read tools only |
| | `MCP_ALLOWED_OPERATIONS=A,B` | Expose only these operations |
| `--gen-docs <file>` | | Write Markdown docs and exit |

## What a session looks like on the wire

```jsonc
// client → server
{"jsonrpc":"2.0","id":5,"method":"tools/call","params":{"name":"book_class","arguments":{"memberId":101,"classId":903}}}
// server → client: not executed, the model must ask first
{"jsonrpc":"2.0","id":5,"result":{"content":[{"type":"text","text":"Not executed. BookClass would run with {\"memberId\":101,\"classId\":903}. Show this to the user and call again with confirm=true only if they agree."}],"isError":true}}

// after the user says yes
{"jsonrpc":"2.0","id":6,"method":"tools/call","params":{"name":"book_class","arguments":{"memberId":101,"classId":903,"confirm":true}}}
{"jsonrpc":"2.0","id":6,"result":{"content":[{"type":"text","text":"{\"result\":{\"BookingId\":5001,\"MemberId\":101,\"ClassId\":903,\"Status\":\"Confirmed\"}}"}],"structuredContent":{"result":{"BookingId":5001,"MemberId":101,"ClassId":903,"Status":"Confirmed"}},"isError":false}}
```

## Tests

```bash
dotnet test                 # unit tests: WSDL parsing, schema generation, validation, confirm gate, audit log
python3 scripts/smoke.py    # end-to-end: real mock ASMX + real MCP server over stdio, 20 checks
```

CI runs both on every push.

## Layout

```
src/LegacySoapMcp/        MCP server
  Soap/Wsdl.cs            WSDL 1.1 parser (operations, XSD params, SOAPAction, endpoint)
  Soap/SoapClient.cs      envelope building, fault handling, XML → JSON
  Mcp/ToolCatalog.cs      tools, JSON Schemas, read/write classification, validation
  Mcp/McpServer.cs        JSON-RPC handlers: initialize, ping, tools/list, tools/call
  DocsGenerator.cs        --gen-docs
src/GymSoft.MockApi/      mock ASMX service + WSDL (HttpListener, in-memory data)
tests/                    xUnit tests
scripts/smoke.py          end-to-end test
```

## Limits

- SOAP 1.1 document/literal (the ASMX default). RPC/encoded and SOAP 1.2-only services would need small additions.
- Complex input types (objects as parameters) are passed as strings for now; the mock API, like most ASMX CRUD services, uses simple parameters.
- Authentication: pass-through headers (Basic, WS-Security) aren't implemented yet. Run it inside the same network as the service.

## License

MIT
