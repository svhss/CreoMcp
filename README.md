# CreoMcp

An [MCP](https://modelcontextprotocol.io) server that lets an AI assistant (Claude Desktop, Claude Code or another MCP
client) work in your running **Creo Parametric** session: open parts, explain their features, change dimensions, make
drawings, and export STEP, PDF, DXF and PNG. The results are native Creo models and drawings.

> **Status: work in progress.** Developed and tested on Creo Parametric 12.4.0.0 only. It uses the Creo VB API, which
> cannot create sketches or features such as extrudes freely. New geometry comes from templates and UDFs for now.

**You do not need any models of your own.** This repository contains none, and Creo's VB API comes with sample parts
that you can start with: see [No models? Start with PTC's samples](#no-models-start-with-ptcs-samples).

## What it can do

| Area | Tools |
|---|---|
| Session | `creo_status`, `creo_reconnect` |
| Models | `open_model`, `activate_model`, `close_model`, `save_model`, `list_open_models`, `model_info`, `new_part_from_template`, `new_assembly_from_template`, `new_drawing_from_template` |
| Read the structure | `list_features`, `list_references`, `list_dimensions`, `get_parameters` |
| Change | `set_dimension`, `set_parameter`, `suppress_feature`, `resume_feature`, `delete_feature`, `regenerate` |
| UDFs and assemblies | `list_udfs`, `place_udf`, `assemble_component`, `interference_check`, `run_mapkey` |
| Drawing views | `list_drawing_views`, `add_projected_view`, `set_view_display`, `delete_drawing_views`, `center_drawing_views` |
| Drawing dimensions | `show_model_dimensions`, `dimension_from_base`, `dimension_chamfers`, `add_hole_position_dimensions`, `arrange_drawing_dimensions`, `cleanup_drawing_dimensions`, `move_drawing_dimension`, `move_drawing_dimensions`, `hide_drawing_dimensions` |
| Drawing notes and axes | `list_drawing_annotations`, `add_drawing_note`, `move_drawing_note`, `remove_drawing_note`, `show_hole_notes`, `show_model_axes`, `add_center_lines`, `remove_center_lines` |
| Export | `export_step`, `export_drawing` (PDF, DXF), `export_image` (PNG) |
| Drawing library (optional) | `find_similar_drawings`, `get_drawing_example` |
| Your preferences | `get_user_profile`, `add_user_preference`, `remove_user_preference` |
| VB API access | `vbapi_describe`, `vbapi_get`, `vbapi_call` (changes only in test mode) |

## Requirements

### Needed

| What | Notes |
|---|---|
| Windows 10 or 11, x64 | The server and Creo run on the same PC. |
| Creo Parametric 12.4 with a valid license | Its **VB API** must be installed: check that `Parametric\bin\vb_api_register.bat` exists in the Creo folder. Other versions are not tested. |
| [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) | Builds and runs the server. |
| An MCP client | For example Claude Desktop or Claude Code. |
| `TlbImp.exe` | Comes with the .NET Framework 4.8 Developer Pack or the Windows SDK. Used once, to make the interop DLL. |
| Git | To download the source. |

`dotnet` downloads the NuGet packages by itself during the build: `ModelContextProtocol`, `Microsoft.Extensions.Hosting`,
`Serilog`, `Microsoft.Data.Sqlite` and `System.Drawing.Common`.

`lib/Interop.pfcls.dll` connects .NET to the VB API. It is made from PTC's files, so it is not in this repository: you
make it from your own Creo installation with one command (step 2). This also means that you can read the code without
Creo, but not build it.

### Optional

| What | What it is for |
|---|---|
| [Drawing library](#optional-drawing-library) | The AI looks at your own finished drawings as examples. All other tools work without it. |
| Your own models | Not needed to try the server: use PTC's sample parts. |
| Your own templates | Your part templates and drawing formats. Without them the server uses PTC's. |
| UDFs (`.gph`) | For `place_udf`. Put them in `C:\CreoMcpWork\udf`. One example from PTC is copied there for you. |
| Mapkeys | For `run_mapkey`. Only mapkeys in `C:\CreoMcpWork\mapkeys.pro` can run. |

## Setup

### 1. Prepare Creo (once)

Register the VB API. Open PowerShell **as administrator**:

```powershell
& "C:\Program Files\PTC\Creo 12.4.0.0\Parametric\bin\vb_api_register.bat"
```

Set the environment variable that the VB API needs, in the same window:

```powershell
[Environment]::SetEnvironmentVariable('PRO_COMM_MSG_EXE', 'C:\Program Files\PTC\Creo 12.4.0.0\Common Files\x86e_win64\obj\pro_comm_msg.exe', 'Machine')
```

Change the paths if Creo is installed somewhere else. Then restart Creo and your MCP client, so that they see the
variable.

### 2. Build and install the server

In a normal PowerShell window:

```powershell
git clone https://github.com/svhss/CreoMcp.git
```

```powershell
cd CreoMcp
```

Make the interop DLL from your Creo installation:

```powershell
powershell -ExecutionPolicy Bypass -File tools\gen-interop.ps1
```

Build and install the server:

```powershell
powershell -ExecutionPolicy Bypass -File tools\publish.ps1
```

If Creo is not in `C:\Program Files\PTC\Creo 12.4.0.0`, add `-CreoRoot "<your Creo folder>"` to both commands.

The script creates:

| Path | Content |
|---|---|
| `C:\CreoMcpServer` | The server builds and the logs |
| `C:\mcp\creo.bat` | The launcher that your MCP client starts |
| `C:\CreoMcpWork` | The **work folder**, with templates, UDFs and mapkeys |

You can change these paths with `-Root`, `-Launcher` and `-WorkDir`. To use your own templates, add
`-TemplateDirs "<your folder>;C:\Program Files\PTC\Creo 12.4.0.0\Common Files\templates"`, and
`-DrawingTemplate <name>` for your default drawing template. To update later, run `git pull` and the script
again, then restart your MCP client.

### 3. Connect your MCP client

**Claude Desktop:** open *Settings > Developer > Edit Config* and add the server to `claude_desktop_config.json`:

```json
{
  "mcpServers": {
    "creo": {
      "command": "C:\\mcp\\creo.bat"
    }
  }
}
```

If the file already has an `mcpServers` section, add only the `creo` part. Then quit Claude Desktop completely and start
it again.

**Claude Code:**

```powershell
claude mcp add --scope user creo -- C:\mcp\creo.bat
```

**Other clients:** use the stdio transport with the command `C:\mcp\creo.bat`.

### 4. Check the connection

Start Creo and wait until it has loaded completely. The server does not connect in the first 60 seconds. Then ask the AI:
*"Check the Creo status."* It should answer with the Creo version and the work folder.

## No models? Start with PTC's samples

Creo's VB API comes with sample parts. Copy a few into the work folder:

```powershell
Copy-Item "C:\Program Files\PTC\Creo 12.4.0.0\Common Files\vbapi\vbapi_examples\models\*" C:\CreoMcpWork -Include PISTON.prt, plate.prt, holes.prt, bolt.prt
```

Then try these, one after another:

1. *"Open PISTON.prt and explain how it is built."*
2. *"Show me a picture of it, and list its dimensions."*
3. *"Change one dimension, regenerate, and tell me what happened to the mass."*
4. *"Make a drawing of it with the main dimensions, and export it as PDF."*
5. *"Export the part as STEP."*

You can also start empty: *"Create a new part called bracket_01."* This uses PTC's template `solid_part_mmks_abs`, with
datum planes and a coordinate system but no solid. Create the solid features yourself in Creo, and then let the AI work
with them.

To use your own models later, copy them into `C:\CreoMcpWork`.

## How it protects your files

- The server opens models only from the work folder, and it writes files only there. Put **copies** in it, not originals.
  Template folders are only read.
- Only `save_model` saves a model. Existing files are not overwritten unless the call says so.
- Changes are regenerated at once, and a failed regeneration is reported.
- Every Creo call has a timeout.

The server works in the Creo session you have open, so save your own work first. It is best not to click in Creo while the
AI is working.

## Settings

Add these to the launcher as `--Name=value`, or set them as environment variables with the prefix `CREOMCP_`. The publish
script writes the launcher again on every update, so environment variables last longer.

| Setting | Default | Meaning |
|---|---|---|
| `WorkDir` | `C:\CreoMcpWork` | Work folder |
| `TemplateDirs` | PTC's templates folder | Template folders, separated by `;` |
| `DefaultTemplate` | `solid_part_mmks_abs` | Part template |
| `DefaultAssemblyTemplate` | `mmks_asm_design_abs` | Assembly template |
| `DefaultDrawingTemplate` | `a4_drawing` | Drawing template |
| `CallTimeoutSeconds` | `60` | Timeout for one Creo call |
| `CreoStartupGraceSeconds` | `60` | No connection while Creo is younger than this |
| `Library` | `library\drawings.db` in the work folder | Database of the drawing library |
| `LogDir` | `logs` next to the program | Log folder |
| `TestMode` | `false` | Lets `vbapi_call` change models in the `test` folder of the work folder |

Standing preferences, such as "hidden lines only in the main view", go in `user-profile.md` in the work folder. You can
edit the file, or ask the AI to remember a preference.

## Optional: drawing library

The library is a local SQLite database with facts about your finished drawings: sheet, scale, views, and where dimensions
and notes are. When the AI makes a new drawing, it can look up how you drew similar parts. SQLite comes with the build;
you do not install anything.

The library is made from **your own** drawings, so skip this part if you have none. No library is included here, and all
other tools work without it.

1. Copy `library-config.example.json` to `library-config.json` and fill in your drawing folders. Git ignores this file.

2. List the drawings that will be read. This does not need Creo:

   ```powershell
   dotnet run --project src\CreoMcp.Indexer -c Release -- scan --config library-config.json
   ```

3. Start Creo with no model open and close your MCP client. Then read a few drawings first:

   ```powershell
   dotnet run --project src\CreoMcp.Indexer -c Release -- run --config library-config.json --limit 10
   ```

4. Run it again without `--limit` to read the rest. Drawings that are done and not changed are skipped.

5. See what is in the library:

   ```powershell
   dotnet run --project src\CreoMcp.Indexer -c Release -- report --config library-config.json
   ```

The program reads copies and never saves, so your original drawings stay as they are. Only drawings of single parts are
read, not assembly drawings. The database stays on your PC, but the examples that the AI asks for are sent to your AI
provider like any other tool result.

## Troubleshooting

| Problem | What to do |
|---|---|
| `creo_status` says it is not connected | Check that Creo is running and fully loaded, then ask the AI to call `creo_reconnect`. Check step 1 again if it never worked. |
| You want to test without the MCP server | Run `tools\test-connect.ps1` with Creo open. It only connects and disconnects. |
| Creo refuses every connection (`XToolkitCantModify`) | Save your work and restart Creo. Wait until it has loaded before you use the AI. |
| A call ends with `TIMEOUT` | Look for an open dialog in Creo and close it. |
| A drawing template is not found | Check the template folders in `C:\mcp\creo.bat`. |
| The build says that `lib\Interop.pfcls.dll` is missing | Run `tools\gen-interop.ps1` (step 2). |
| You have another Creo build | Run `tools\gen-interop.ps1 -CreoRoot "<your Creo folder>"`, then publish again. |
| Anything else | Read the log in `C:\CreoMcpServer\logs`. |

## Development

```powershell
dotnet build CreoMcp.slnx -c Release
```

```powershell
dotnet test CreoMcp.slnx -c Release
```

Both need the interop DLL from step 2. The unit tests use made-up data and do not need Creo to run. The integration tests
run only when `CREOMCP_IT=1` is set and Creo is open; they use PTC's sample parts. With `--backend=fake` the server
starts without a Creo session and uses a made-up plate, which is useful for testing an MCP client.

Please do not add Creo models, drawings or templates to this repository. `.gitignore` leaves them out.

| Folder | Content |
|---|---|
| `src/CreoMcp.Host` | MCP server and tool definitions (C#) |
| `src/CreoMcp.Core` | Interfaces, rules and error model (C#) |
| `src/CreoMcp.VbApi` | All calls to Creo (VB.NET) |
| `src/CreoMcp.Library` | Drawing library: database and search (C#) |
| `src/CreoMcp.Indexer` | Program that fills the drawing library (C#) |
| `creo` | Description of PTC's example UDF, and the mapkeys |
| `tools` | Scripts to build, install and test the connection |

## Legal

This is an independent project. It is not made or supported by PTC. Creo and Creo Parametric are trademarks of PTC Inc.
You need your own Creo license.

The code in this repository is free to use under the [MIT license](LICENSE). The license does not cover PTC's software,
templates or sample parts.
