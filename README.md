# AzdoWorkItemTool

Fetch Azure DevOps work items as clean Markdown (description, acceptance criteria, repro steps,
comments, parent/child/related links, attachments and images) so you can hand them to an AI
assistant without copy-pasting. Beyond that, one command can let an AI agent fix the task, test the
result in a real browser (video and screenshots) and produce a review package. Reading is read-only;
only the optional `post` step writes to Azure DevOps.

Two front ends share one core:

- `azdo-wi` - CLI
- `azdo-wi-mcp` - MCP server (stdio) so Copilot/Claude can call the tools directly

## Authentication

Pick one:

1. **PAT (simplest)**: Azure DevOps -> User settings -> Personal access tokens -> New token,
   scope **Work Items (Read)** only (add **Write** only if you use `post`). Then set it for your user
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
dotnet tool install -g Azdo.WorkItems.Cli --add-source .\nupkg
dotnet tool install -g Azdo.WorkItems.Mcp --add-source .\nupkg
```

To update after changing code, bump `Version` in `Directory.Build.props`, pack again and use
`dotnet tool update -g ... --add-source .\nupkg`.

## CLI

```powershell
azdo-wi get "https://myorg.visualstudio.com/Proj/_sprints/taskboard/Team/Proj/Sprint1?workitem=3375"
azdo-wi get 3375 --org https://dev.azure.com/myorg --out .workitems --quiet
azdo-wi mine --project Proj
```

`get` writes `<out>/<id>.md` (default `.workitems/`) and images/attachments to `<out>/<id>/`,
and prints the Markdown. `mine` lists open items assigned to you.

### Fix, test in the browser, review

Run these inside the repository you want to change (or pass `--repo`). Everything is written to
`.workitems/<id>/`; add `.workitems/` to that repo's `.gitignore`.

| Command | What it does |
| --- | --- |
| `azdo-wi fix <url>` | `get`, then an AI agent implements the fix, builds and runs relevant tests, and writes `summary.md` |
| `azdo-wi verify <url> --app-url <url> [--start "<cmd>"]` | The agent builds/runs the app, tests the fix in Edge via Playwright MCP, records video and screenshots to `evidence/`, writes `test-report.md` |
| `azdo-wi review <url>` | Builds `review.md`: explanation, test report, evidence and `git diff` |
| `azdo-wi post <url> --preview` | Previews a single verification run's structured comment and selected attachments without changing Azure DevOps |
| `azdo-wi post <url> [--run-id <id>] [--clean-local]` | Publishes one comment with ordered screenshots, one video and the test report (needs Work Items Write) |
| `azdo-wi run <url> --app-url <url> [--post]` | Full flow: get, fix, verify, review (and post with `--post`) |
| `azdo-wi login --url <app url>` | Sign in once (including MFA) in the browser profile used by `verify` |

Options: `--agent copilot|claude|"<command>"` (default `copilot`, or env `AZDO_AGENT`), `--model`,
`--mode video|screenshot|both`, `--lang` (summary language, default Vietnamese), `--headless`, `--repo`.

Video captures the 1920×1080 browser viewport. Use `--mode both` for full-page screenshots as well.
Pass the exact startup command from the repo root, including the HTTPS launch profile if needed.
The agent checks that `--app-url` responds before opening the browser.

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

Starting with CLI 1.6.0 (.NET 10), `fix`, `verify`, and `run` discover available models from the signed-in Copilot
account and choose economy/standard tiers by catalog pricing and capabilities. The default
router can assess eligible ambiguous tasks once per command using only locally derived signals,
not ticket text. Assessment failure falls back to local routing; its usage is reported separately.
Use `--no-assess` to skip the extra model call, `--model <id>` to pin a model, or `--model default`
to delegate to Copilot without discovery. `AZDO_MODEL_ECONOMY` and `AZDO_MODEL_STANDARD`
are optional overrides validated against the account's catalog.

`fix`, `verify`, and `run` record actual usage when using a version of Copilot CLI that supports
`--usage-output-file`. Run `azdo-wi usage 3375` to see model selection, actual models, each step, each run, and the work item's
measured total; add `--json` to export the report. Files are stored in `.workitems/<id>/usage/`.
Missing stats are not counted as zero. This does not include VS Code Chat sessions or other agents.
Use `--no-usage` to run without tracking, including with older versions of Copilot CLI.

Requirements: an agent CLI (GitHub Copilot CLI or Claude Code), Node.js, Microsoft Edge, and once
`npx -y @playwright/mcp@latest install-browser ffmpeg` for video. The browser profile is stored in
`%LOCALAPPDATA%\AzdoTool\browser-profile` (override with `AZDO_BROWSER_PROFILE`); it holds your login
cookies, so keep it private. If the session expires during `verify`, the agent asks you to sign in
in the open Edge window and waits. The agent never commits or pushes. See `HUONG-DAN.md` for details.

## MCP

VS Code (`.vscode/mcp.json` or user settings):

```json
{
  "servers": {
    "azdo-workitems": { "type": "stdio", "command": "azdo-wi-mcp" }
  }
}
```

Tools: `get_work_item(urlOrId, outputDir?)`, `list_my_work_items(project?, orgUrl?)`,
`prepare_review_run(id, repoDir?, allowDevData?)`, `build_review_package(id, repoDir?, runId?)`,
`preview_review_post(urlOrId, runId, repoDir?)`, `post_review_to_work_item(urlOrId, runId, repoDir?, cleanLocal?)`.
In VS Code Agent Chat, ask the agent to fetch the item, implement and test it, and call
`build_review_package`. Browser evidence requires an approved browser tool such as Playwright MCP.
See [the Vietnamese guide](./HUONG-DAN.md) for a full example prompt.

## Develop

```powershell
dotnet build
dotnet test
```
