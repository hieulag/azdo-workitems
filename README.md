# AzdoWorkItemTool

Fetch Azure DevOps work items as clean Markdown (description, acceptance criteria, repro steps,
comments, parent/child/related links, attachments and images) so you can hand them to an AI
assistant without copy-pasting. Beyond that, one command can let an AI agent fix the task, test the
result in a real browser (video and screenshots) and produce a review package. Read commands never
write to Azure DevOps; only `post` or the explicit, approved `decompose --create` step does.

Two front ends share one core:

- `azdo-wi` - CLI
- `azdo-wi-mcp` - MCP server (stdio) so Kiro, VS Code Copilot, Claude and other MCP clients can call the tools

## Start here

- [Install and authenticate](#authentication)
- [CLI workflows](#cli)
- [Connect VS Code or Kiro through MCP](#mcp-integration-vs-code-and-kiro)
- [Vietnamese setup guide and prompt cookbook](./HUONG-DAN.md)
- [Changelog](./CHANGELOG.md) - add a section for every version bump

## Authentication

Pick one:

1. **PAT (simplest)**: Azure DevOps -> User settings -> Personal access tokens -> New token,
   scope **Work Items (Read)** only (add **Write** if you use `post` or `decompose --create`). Then set it for your user
   (not in any repo file):

   ```powershell
   setx AZDO_PAT "<your-token>"
   ```

2. **Azure CLI**: run `az login`. Used automatically when `AZDO_PAT` is not set.

The credential is only ever sent to your own organization's host.

Optional: `AZDO_ORG_URL` (for example `https://dev.azure.com/myorg` or `https://myorg.visualstudio.com`)
is needed only for `mine` or when you pass a bare id. A full work item URL carries the org itself.

## Install

```powershell
dotnet pack -c Release -o nupkg
dotnet tool install -g Azdo.WorkItems.Cli --add-source .\nupkg --prerelease
dotnet tool install -g Azdo.WorkItems.Mcp --add-source .\nupkg --prerelease
```

To update after changing code, bump `Version` in `Directory.Build.props`, pack again and use
`dotnet tool update -g ... --add-source .\nupkg --prerelease` while the latest version is a preview.

## CLI

```powershell
azdo-wi get "https://myorg.visualstudio.com/Proj/_sprints/taskboard/Team/Proj/Sprint1?workitem=3375"
azdo-wi get 3375 --org https://dev.azure.com/myorg --out .workitems --quiet
azdo-wi mine --project Proj
```

`get` writes `<out>/<id>.md` (default `.workitems/`) and images/attachments to `<out>/<id>/`,
and prints the Markdown. `mine` lists open items assigned to you.

### Generate project structure docs

Run this in the application repository. The command inventories source/config/test files and asks
the selected agent to fill a linked Markdown guide for architecture, backend modules, frontend
routes/components/state, APIs, data, configuration, tests and dependencies:

```powershell
azdo-wi structure
azdo-wi structure --repo D:\src\MyApp --out docs\project-structure
```

The default output is `docs/project-structure/`, intended to be reviewed and committed with the
application. It includes a deterministic source inventory, reusable document templates, and pages
expanded with repository paths/symbols and coverage gaps. Generated/dependency folders, common
secret/config files and files over 1 MB are excluded from semantic reading and listed when relevant.
Reusable starting points are kept under `docs/project-structure/templates/` (module, endpoint, screen
and data entity).
Use `--force` to regenerate an existing guide; it replaces the standard starter pages but leaves
additional module pages in place. If you choose a custom output directory, pass it to the next
command as `--structure-dir`. These two commands support Copilot CLI and Claude Code only; they
intentionally reject custom agents because their tool permissions cannot be limited by this CLI.
The agents receive file-read access and write access scoped to the structure output directory only;
they are not granted shell or network tools by these commands.

### Decompose a work item into child Tasks

This command uses the exported work item (including comments and downloaded attachments) plus every
Markdown page in the project structure guide to propose a reviewable task plan. The first run is
local-only and does **not** create Azure DevOps work items:

```powershell
azdo-wi decompose "https://dev.azure.com/myorg/MyProject/_workitems/edit/1234"
```

Review `.workitems/1234/decomposition/tasks.md`, `source-review.md` and `tasks.json`. Edit the JSON
plan as needed and change its `"status"` from `"Draft"` to `"Approved"`. To create the approved items,
specify the parent Story and the explicit write flag:

```powershell
azdo-wi decompose "https://dev.azure.com/myorg/MyProject/_workitems/edit/1234" --parent 5678 --create
```

If your process makes extra Task fields mandatory (error `TF401320 ... Required`), supply them with
`--ba`, `--dev`, `--qc <user>` (Custom.BA/DEV/QC) or `--field <ReferenceName>=<value>`; the same values
are applied to every created Task. Tasks are assigned to the `--dev` user (or `--assign <user>`);
unassigned Tasks are hidden by taskboards filtered by person.

This creates Azure DevOps **Task** work items beneath the parent Story (User Story, Product Backlog
Item, Requirement or Story), and links them to the source item for traceability. The parent and
source must be in the same project. Tasks inherit the Story's area and iteration paths, and declared
task dependencies become Azure DevOps predecessor links. Creating requires an Azure DevOps credential with **Work Items
(Read & Write)**; the generation-only step needs read access. A local receipt records completed
creations so a retry can skip tasks already confirmed by Azure DevOps. Inspect the plan before
approving it; an interrupted network request whose server-side result is unknown may require checking
the Story before retrying.

### Suggest a fix for a task or bug

```powershell
azdo-wi suggest-fix "https://dev.azure.com/myorg/MyProject/_workitems/edit/1234"
```

Run it in the application repository (ideally after `azdo-wi structure`). It exports the work item and
its attachments, reads the structure docs and the relevant code, and writes a **read-only** proposal to
`.workitems/<id>/suggest-fix/suggestion.md`: understanding, root cause with `path:line` evidence,
step-by-step fix, alternatives, risks, test plan and open questions. The agent can only write that one
file and never edits your source. Use `--structure-dir`, `--repo`, `--lang`, `--agent`, `--model`, and
`--force` to regenerate. To then implement, use `azdo-wi implement`.

### Copilot Fusion

`--model fusion [--fusion-tier standard|high|max]` passes Copilot Fusion (automatic model/pattern
selection) to Copilot CLI; per GitHub's docs paid plans get 30% off model costs until 2026-12-31.
Copilot agent only; it is the default and `--model <id>` overrides it.

### Domain terms and business flows (lean, accurate agent context)

`azdo-wi structure` also asks the agent to write `docs/project-structure/terms.json` (phrases people write in
tickets -> code symbols) and `docs/project-structure/flows/<id>.json` (one file per business behaviour: entry,
logic, events, UI, config, tests). Review and commit them. Idea adapted from
[rem-graph](https://github.com/HungNguyenThac/rem-graph) Terms and Business Flows.

- `implement`, `suggest-fix`, `suggest-implement`/`suggest-revise` and `decompose` match the work item text against the
  terms/flows (case- and diacritic-insensitive, whole words) and give the agent a small `domain-context.md`
  with the matching symbols and flow steps, instead of making it search the whole repository.
- `azdo-wi terms list|check` and `azdo-wi flows list|show <id>|check` verify every symbol/file still exists
  (`missing` exits non-zero; `moved`/`ambiguous` are warnings). Use them in CI to catch drift.
- `azdo-wi flows touched [--base <ref>]` lists the flows whose files your diff changed; `review` includes the same
  "Business flows touched" section.
- With more than 12 structure docs, `suggest-fix`/`suggest-implement`/`suggest-revise` only list the overview docs plus
  the docs most relevant to the work item (fewer tokens); pass `--all-docs` to list everything. `decompose` always lists all.
- `azdo-wi structure --check` reports repository paths quoted in the structure docs that no longer exist (exit 1).

### Plan as a contract (fewer tokens, less drift)

`suggest-implement` plans now include a machine-readable **Files to change** list and an **Acceptance checklist**.
When you `implement`/`run` with the approved plan, the agent opens those files first instead of exploring the repo,
runs builds/tests with quiet output, reproduces a bug with a test before fixing it, and ticks each acceptance criterion
in `summary.md`. Afterwards the tool warns about changed files that are not in the plan, and `review` lists them under
"Files outside the approved plan". Plans written before this change (no list) are not scope-checked.

### Explain all code changes for review: walkthrough

```powershell
azdo-wi walkthrough 1234              # changes vs HEAD, with work item #1234 as context
azdo-wi walkthrough --base main       # everything that differs from main, no work item
```

Run it in the repository after the AI changed the code. It collects the diff (tracked + untracked files,
excluding `.workitems`) and has the agent write `.workitems/<id|local>/walkthrough/walkthrough.md`:
big picture (with Mermaid diagram), a change map of every file, themes with purpose **before vs after**
and a concrete example, directly/indirectly affected classes and callers, risks and scope creep,
test coverage, suggested review order and open questions. The agent is read-only except for that
folder. Run `azdo-wi get 1234` first if you want it to compare against the requirement. Options:
`--base <git-ref>`, `--structure-dir`, `--repo`, `--lang`, `--agent`, `--model`.

### Plan first, then run: suggest-implement / suggest-revise

```powershell
azdo-wi suggest-implement 1234          # writes .workitems/1234/plan/implementation-plan.md (Status: Draft)
# edit the plan, answer each "Answer:" under Open questions
azdo-wi suggest-revise 1234 --note "Use the existing Tools pattern; skip Campaigns"   # optional, repeatable
# when satisfied, change the plan's first line to: Status: Approved
azdo-wi run 1234 --app-url https://localhost:5001
```

`suggest-implement` fetches the work item once and writes a reviewable plan (steps per file, UI/API
impact, test and browser-verification scenarios, risks, open questions with recommendations). `suggest-revise`
re-reads your edits, answers and optional `--note`, moves answered questions into Decisions, adds a
Changelog entry and keeps the previous version in `plan/history/`. It always resets the first line to
`Status: Draft`; only you approve. Once `Status: Approved`, `implement`/`verify`/`run` follow the plan, use its test
scenarios, skip `get` (pass `--refresh` to re-fetch) and report deviations in the summary. A Draft plan
blocks `implement`/`run` unless you pass `--no-plan`. Without a plan, nothing changes.

The selected AI agent receives the work item, attachments and repository documentation/code as
context. Confirm your organization permits that data to be processed by that agent. Binary files the
agent cannot inspect are called out in `source-review.md`; do not assume an unreadable attachment
was considered.

### Fix, test in the browser, review

Run these inside the repository you want to change (or pass `--repo`). Everything is written to
`.workitems/<id>/`; add `.workitems/` to that repo's `.gitignore`.

| Command | What it does |
| --- | --- |
| `azdo-wi implement <url>` (alias `fix`) | `get`, then an AI agent implements the fix, builds and runs relevant tests, and writes `summary.md` |
| `azdo-wi verify <url> --app-url <url> [--start "<cmd>"]` | The agent builds/runs the app, tests the fix in Edge via Playwright MCP, checks relevant API responses (status and safe body fields) with a bounded wait, records video/screenshots, and writes `test-report.md` |
| `azdo-wi review <url>` | Builds `review.md`: explanation, test report, evidence and `git diff` |
| `azdo-wi post <url> --preview` | Previews a single verification run's structured comment and selected attachments without changing Azure DevOps |
| `azdo-wi post <url> [--run-id <id>] [--clean-local]` | Publishes one comment with ordered screenshots, one video and the test report (needs Work Items Write) |
| `azdo-wi run <url> --app-url <url> [--post] [--skip-verify]` | Full flow: get, implement, verify, review (and post with `--post`); `--skip-verify` skips the browser test for backend-only tasks, no `--app-url` needed |
| `azdo-wi login --url <app url>` | Sign in once (including MFA) in the browser profile used by `verify` |

Options: `--agent copilot|claude|"<command>"` (default `copilot`, or env `AZDO_AGENT`), `--model`,
`--mode video|screenshot|both`, `--lang` (summary language, default Vietnamese), `--headless`, `--repo`.

Video captures the 1920×1080 browser viewport. Use `--mode both` for full-page screenshots as well.
Pass the exact startup command from the repo root, including the HTTPS launch profile if needed.
The agent checks that `--app-url` responds before opening the browser. For actions that call an API,
the test report distinguishes a missing request, a request with no response, and an unexpected HTTP
status or response body; it waits at most 30 seconds and does not retry potentially mutating actions.

Verification output is isolated in `.workitems/<id>/runs/<run-id>/`. Preview before publishing and
pass the same `--run-id` when posting. With `--clean-local`, only published files are deleted after
verifying the comment and its linked attachments. Local review/diff, other runs and usage data are kept.

Azure DevOps rejects attachments of 60 MB or more. A video above 59 MB is compressed with `ffmpeg`
(VP9, 720p → 540p → 360p until it fits) into `<name>.compressed.webm` next to the original, and that
copy is uploaded; the comment notes the compression. `--clean-local` deletes both files. ffmpeg is taken
from `AZDO_FFMPEG` or `PATH`; if it is missing or fails, the video is skipped and the comment says so.

Before exercising the fix, `verify` checks and recreates the ticket's starting data through the UI.
If the original state is unavailable it tries at most one equivalent scenario, otherwise reports
`BLOCKED`. `verify` and `run` accept `--allow-dev-data` for explicitly authorized, reversible edits
to shared development records. The agent records original values locally, captures evidence, and
checks cleanup. `FAIL` and `BLOCKED` return a nonzero verification exit code.

### Token usage

**Default model: Copilot Fusion.** With `--agent copilot`, every command that runs an agent now uses
`--model fusion --fusion-tier standard` unless you pass `--model <id>` (pin a model), `--model default`
(Copilot's own default) or `--model auto` (this tool's economy/standard router, described next).
`--fusion-tier high|max` raises Fusion's effort.

Starting with CLI 1.6.0 (.NET 10), `implement`, `verify`, and `run` with `--model auto` discover available models from the signed-in Copilot
account and choose economy/standard tiers by catalog pricing and capabilities. The default
router can assess eligible ambiguous tasks once per command using only locally derived signals,
not ticket text. Assessment failure falls back to local routing; its usage is reported separately.
Use `--no-assess` to skip the extra model call, `--model <id>` to pin a model, or `--model default`
to delegate to Copilot without discovery. `AZDO_MODEL_ECONOMY` and `AZDO_MODEL_STANDARD`
are optional overrides validated against the account's catalog.

`implement`, `verify`, and `run` record actual usage when using a version of Copilot CLI that supports
`--usage-output-file`. Run `azdo-wi usage 3375` to see model selection, actual models, each step, each run, and the work item's
measured total; add `--json` to export the report. Files are stored in `.workitems/<id>/usage/`.
Missing stats are not counted as zero. This does not include VS Code Chat sessions or other agents.
Use `--no-usage` to run without tracking, including with older versions of Copilot CLI.

Requirements: an agent CLI (GitHub Copilot CLI or Claude Code), Node.js, Microsoft Edge, and once
`npx -y @playwright/mcp@latest install-browser ffmpeg` for video. The browser profile is stored in
`%LOCALAPPDATA%\AzdoTool\browser-profile` (override with `AZDO_BROWSER_PROFILE`); it holds your login
cookies, so keep it private. If the session expires during `verify`, the agent asks you to sign in
in the open Edge window and waits. The agent never commits or pushes. See `HUONG-DAN.md` for details.

## MCP integration: VS Code and Kiro

The MCP server exposes Azure DevOps and local engineering operations. `next_step` coordinates the
same implement/verify/repair/review policy as the CLI; the IDE agent still performs the workspace,
build, test and browser work.

### VS Code

Add this to `.vscode/mcp.json` or the VS Code user MCP configuration:

```json
{
  "servers": {
    "azdo-workitems": { "type": "stdio", "command": "azdo-wi-mcp" }
  }
}
```

### Kiro IDE

Install the MCP tool globally from this repository's package source:

```powershell
dotnet pack .\src\Azdo.WorkItems.Mcp\Azdo.WorkItems.Mcp.csproj -c Release -o .\nupkg
dotnet tool install -g Azdo.WorkItems.Mcp --add-source .\nupkg --prerelease
```

Use `dotnet tool update -g Azdo.WorkItems.Mcp --add-source .\nupkg --prerelease` for updates.
In Kiro, open the Command Palette and choose **Kiro: Open workspace MCP config (JSON)**, then add:

```json
{
  "mcpServers": {
    "azdo-workitems": {
      "command": "azdo-wi-mcp",
      "args": [],
      "env": {
        "AZDO_ORG_URL": "https://dev.azure.com/myorg"
      },
      "disabled": false,
      "autoApprove": [],
      "disabledTools": ["post_review_to_work_item", "create_decomposition_tasks"]
    }
  }
}
```

Authenticate with Azure CLI (`az login`) or set `AZDO_PAT` as a user environment variable; do not put
the PAT in the MCP JSON or commit it. Restart Kiro after changing environment variables. Keep
the Azure DevOps write tools disabled until you are ready; then remove only the reviewed tool from
`disabledTools` and reconnect the server. `autoApprove` is intentionally empty.

Put the other settings in the server's `env` block (Kiro and VS Code) instead of machine variables,
then reconnect: `AZDO_ORG_URL` (needed for bare work item ids), `AZDO_MCP_LOG_DIR`, and
`AZDO_BROWSER_PROFILE` (applied only when the Playwright config file is first generated). The `env`
block affects the MCP server only; the CLI still reads machine environment variables.

Browser verification uses one stable repository config:
`<repo>\.workitems\browser\playwright.config.json`. Configure `azdo-playwright` once with
`get_browser_setup(repoDir, ide)` and reconnect it. The path does not change between work items or
verification runs, so normal reruns require no JSON edits. The server stages new videos under
`.workitems\browser\artifacts\videos` and moves only the current run's video files into that run's
evidence directory when the host calls `complete_step`/`next_step`. The tool never silently replaces
the host IDE's configuration. Reconnect only after first setup or a browser/profile/headless option
change.

### MCP tools and full-flow prompt

MCP host-agent steps run with the model selected for the current IDE chat. There is no MCP-side model
parameter or automatic router: choose a specific model or the IDE's Auto mode in the chat UI before
calling the tool.

Available tools: `get_work_item(urlOrId, outputDir?)`, `list_my_work_items(project?, orgUrl?)`,
`prepare_step(step, urlOrId, repoDir, ...)`, `complete_step(step, id, repoDir)`,
`next_step(urlOrId, repoDir, ...)`, `get_browser_setup(repoDir, ide, id, runId?)`,
`check_project(kind, repoDir, structureDir?, baseRef?)`,
`prepare_review_run(id, repoDir?, allowDevData?)`, `build_review_package(id, repoDir?, runId?)`,
`preview_review_post(urlOrId, runId, repoDir?)`, and
`post_review_to_work_item(urlOrId, runId, repoDir?, cleanLocal?)`, plus the approval-gated
`create_decomposition_tasks(urlOrId, parentId, repoDir, ...)`.

Every tool call is logged to `%LOCALAPPDATA%\AzdoTool\logs\mcp-<yyyyMMdd>.log` (arguments, duration,
stack trace; kept 14 days; override the folder with `AZDO_MCP_LOG_DIR`). A failed call returns the
real error message to the IDE.

`prepare_step` and `complete_step` cover `suggest-implement`, `suggest-revise`, `implement`, `verify`,
`repair`, `structure`, `decompose`, `suggest-fix`, `walkthrough`, `explore`, `spec`, `design` and
`build`: the server does the same preparation and result checks as the CLI, returns the same
prompt, and the IDE's agent does the
work. `create_decomposition_tasks` provides the approved `decompose --create` write after the plan is
Approved. `next_step` keeps the run options and decides
`implement -> verify -> at most one repair -> reverify -> local review`; it never posts. Unlike the
CLI, the server cannot restrict what that agent may edit; it only validates results and reports
out-of-scope files afterwards.

For a complete Kiro-led workflow, open the application repository in Kiro and ask its Agent to:

> Process work item `<URL>` in this repository. First call `next_step` with this repository as
> `repoDir`, plus the app URL and start command. Follow the returned instructions, then call
> `next_step` again with the same work item and `repoDir`; the server retains the first call's options.
> Do not repair `BLOCKED`. When the flow completes, call `preview_review_post` for the returned Run
> ID, then stop for my approval. Do not post or delete files unless I explicitly ask.

For a new feature without a work item, call `prepare_step` in sequence with `explore`, `spec`,
`design` and `build`. Pass a repository path plus `discoveryAppUrl` for explore/design, `idea` and
optional `name` for spec, then the returned feature folder for design/build. Each step completes via
`complete_step`; specs are forced back to `Draft`, and design/build validate their required artifacts.

This prompt and individual prompts for every MCP tool are in the
[Vietnamese Kiro/MCP guide](./HUONG-DAN.md#5-prompt-cookbook-kiro-via-mcp). MCP calls use Kiro's agent
credits for reasoning, but they do not make `azdo-wi run` invoke Kiro as a CLI agent. The MCP server
does not call an AI model itself.

### CLI-only or host-dependent behavior

- Model selection, Copilot model discovery and Copilot token/credit usage are owned by the IDE for MCP
  runs. The tool uses the current chat model and cannot select or measure Kiro/Codex/VS Code's private
  session model.
- Restricted output permissions are enforced by the CLI's Copilot/Claude adapters. An IDE agent may
  have broader workspace permissions; MCP validates artifacts and reports out-of-scope changes after
  the step, but cannot technically prevent them.
- Browser login and MCP lifecycle belong to the host IDE. `get_browser_setup` generates the exact
  config, but the user/IDE must reconnect the server.
- Structure, term and flow validation is available through `check_project`, including flow changes
  relative to a git base ref.
- `create_decomposition_tasks`, `post_review_to_work_item`, and other explicit Azure DevOps writes remain
  approval-gated. Copilot CLI `usage` remains a CLI-only diagnostic because host IDE token usage is
  not exposed through MCP.

## Develop

```powershell
dotnet build
dotnet test
```
