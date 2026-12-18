namespace Azdo.WorkItems;

public static class PromptBuilder
{
    public static string Fix(WorkspacePaths p, string language, string? planFile = null, string? domainContextFile = null) => $"""
        You are fixing Azure DevOps work item #{p.Id} in the repository at: {p.RepoDir}

        1. Read the work item: {p.Relative(p.Markdown)} (images and attachments are in {p.Relative(p.Dir)}).
        {PlanStep(p, planFile)}{DomainStep(domainContextFile)}2. {(planFile is null
            ? "Investigate the codebase, find the root cause and implement the smallest correct change. Follow the existing conventions."
            : "Open the plan's \"Files to change\" first and implement the steps. Read other files only when a step depends on them; do not re-read the structure docs or explore the repository broadly. Follow the existing conventions.")} For a bug, add or identify a test that reproduces it before fixing, when the project has tests.
        3. Build the project and run only the tests relevant to your change, with quiet output (for example `dotnet build --nologo -v q`). If something fails, read just the failing lines, not whole logs.
        4. Do NOT commit, push or create branches. Do not edit anything under .workitems except the summary below.
        5. When finished, write {p.Relative(p.Summary)} in {language} with these sections (concise, no restating the work item):
           - Root cause
           - What changed (per file, and why)
           - Acceptance check (each criterion{(planFile is null ? "" : " of the plan's checklist")} marked done / not done / not verifiable, with evidence)
           - How to test manually (exact steps, URLs, expected result)
           - Risks and notes{(planFile is null ? "" : Environment.NewLine + "   - Deviations from the approved plan (or \"None\"), with the reason for each, including any file changed that is not in \"Files to change\"")}
        """;

    public static string Repair(WorkspacePaths p, string language, string? planFile = null) => $"""
        You are repairing the fix for Azure DevOps work item #{p.Id} in the repository at: {p.RepoDir}. Browser verification of that fix FAILED.

        1. Read the failed test report {p.Relative(p.TestReport)} (and the screenshots under {p.Relative(p.Evidence)} when useful), the work item {p.Relative(p.Markdown)} and the earlier summary {p.Relative(p.Summary)}.{(planFile is null ? "" : $" The approved implementation plan {p.Relative(planFile)} stays binding; record any deviation.")} Inspect the current change with `git diff`. Read the report's Result/failing steps first; open screenshots only if the text does not explain the failure, and do not explore the repository beyond the files in the diff and the code those steps exercise.
        2. From that evidence, decide the real cause: (a) the implementation is incomplete or wrong, or (b) the code is right and the test scenario, data or environment was at fault. Do not guess; tie the cause to the failing step in the report.
        3. For (a): implement the smallest correct change that makes the whole behaviour work, not only the failed assertion. Check the other paths of the same behaviour and follow the existing conventions. Build the project and run the relevant tests.
        4. For (b): change no code.
        5. Do NOT commit, push or create branches. Do NOT open a browser, start the app or touch shared data. Do not edit anything under .workitems except the two files below.
        6. Append a "Repair" section to {p.Relative(p.Summary)} (what changed and why, in {language}), then write {p.Relative(p.Repair)} in {language}. Its first line must be exactly `Repair: FIXED` or `Repair: NO-CODE-CHANGE`. Then give the failure cause, the change per file, why it should now pass, and what to retest.
        """;

    private static string DomainStep(string? domainContextFile) => domainContextFile is null
        ? ""
        : $"""
          1c. Read {domainContextFile}: the team's declared terms and business flows for this work item. Start from the listed symbols
              and flow steps, and keep the whole flow consistent. Entries marked NOT FOUND or moved may be stale; verify them in the code.
        
        """;

    private static string PlanStep(WorkspacePaths p, string? planFile) => planFile is null
        ? ""
        : $"""
          1b. The human reviewed and APPROVED this implementation plan: {p.Relative(planFile)}. Read it fully and implement it.
              Its Decisions and any answered questions are binding. Do not expand the scope beyond it. If the code contradicts the plan,
              make the smallest deviation needed and record it in the summary instead of silently changing the approach.
        
        """;

    public static string Verify(
        WorkspacePaths p, string appUrl, string? startCommand, EvidenceMode mode, string language,
        bool allowDevData = false, string? planFile = null)
    {
        var start = string.IsNullOrWhiteSpace(startCommand)
            ? "Work out how to build and run the app from the repository (README, launchSettings, package.json)."
            : $"Run this exact start command from the repository root; do not change its arguments or working directory: {startCommand}";
        var screenshot = $"Take a full-page screenshot after every key step with browser_take_screenshot (`fullPage: true`), using filenames like {p.Relative(p.Evidence)}/step-1-<short-description>.png. If a table has its own scroll area, scroll it and capture additional screenshots as needed.";
        var evidence = mode switch
        {
            EvidenceMode.Video => $"A video is recorded automatically to {p.Relative(p.Videos)}. Do not rename it.",
            EvidenceMode.Screenshot => screenshot,
            _ => $"A video is recorded automatically to {p.Relative(p.Videos)}. {screenshot}",
        };

        return $"""
            Verify the change made for Azure DevOps work item #{p.Id} in a real browser using the Playwright MCP browser tools.
            Context: {p.Relative(p.Markdown)} (the task) and {p.Relative(p.Summary)} (what was changed, if present).{(planFile is null ? "" : $" The approved implementation plan {p.Relative(planFile)} has a test plan with browser verification scenarios; use them as the scenarios to exercise.")}

            1. {start} First free the port of {appUrl}: look up the process listening on it (for example `Get-NetTCPConnection -LocalPort <port> -State Listen`). If one exists and its executable or command line is inside this repository (a stale instance of this app or its `dotnet run` parent), stop exactly those PIDs with `Stop-Process -Id <pid>` (never by name), wait until the port is free, and note it in the report. If the listener is unrelated to this repository, do not kill it; report BLOCKED naming the process. Then run the app in the background, redirecting its output to a log file. Cold builds of large solutions or front ends can take several minutes, so first build separately when the stack allows it (for example `dotnet build`, then run with `--no-build`; run the same launch profile or environment that serves {appUrl}) and give that build its own generous timeout. Then, before calling any browser tool or starting recording, poll {appUrl} until it returns HTTP 2xx, a redirect, or 401/403: probe this exact URL without following redirects, one short request every 5-10 seconds, for up to 10 minutes in total. On each poll also check that the app process is still alive and read the log tail. A listening port, build output, or an unfinished probe is not enough. Do not give up while the process is alive and the log still shows build or startup progress. Report BLOCKED only if the process exits, the log shows a startup error, or the 10 minutes pass; include the startup error or last log lines in the test report, stop the process you started if still running, and do not open the browser. HTTPS development certificate errors are ignored by the browser.
            2. Open {appUrl} in the browser. If you are redirected to a Microsoft sign-in page (login.microsoftonline.com), never type credentials yourself. Print a clear message that the user must sign in (including the phone MFA prompt), then call browser_wait_for repeatedly (up to 10 minutes in total) until the application itself is displayed.
            3. Follow the precondition and test-data procedure below before running the repro.
            4. After confirming the baseline, exercise exactly the behaviour that was fixed. Check at most one directly related regression using the same scoped data. A failed assertion after a confirmed baseline is FAIL, not BLOCKED; do not switch scenarios to get a pass. For each action expected to call an API, record the current request-list position with browser_network_requests, perform the action once, then inspect the network immediately with browser_network_requests and browser_network_request before waiting for the UI to settle. Compare the HTTP status and relevant response-body fields with the expected API contract and verify the UI reflects that response; do not treat a successful HTTP status alone as a passing assertion. Never wait indefinitely for a spinner or navigation: wait no more than 30 seconds for the matching request/response. If no request appears, say so; if a request appears without a response by the deadline, report it as timed out/no response. Do not repeat an action that could write data just to retry the request. A missing expected request, timed-out response, unexpected status, invalid/unexpected body, or UI/response mismatch is FAIL. If the scenario is not expected to call an API, state that and verify the UI behavior instead. Never include credentials, cookies, tokens, personal data, or unrelated/full response bodies in the report; include only a sanitized route, method, status, and safe fields needed to explain the result.
            5. Evidence: {evidence} When taking screenshots, make the first key screenshot the confirmed before-state and capture the outcome before cleanup. In video mode, show the relevant baseline values in the app immediately before the action.
            6. Clean up as described below even if the test fails or is blocked. Then call browser_close (the video file is finalized then) and stop the app process you started.
            7. Write {p.Relative(p.TestReport)} in {language}. Start with four plain-text lines using these exact keys: `Result: PASS` (or FAIL or BLOCKED), `Summary: <one sentence>`, `Not tested: <scope or none>`, `Test data: <changes and whether restored or none>`. Then list the original preconditions, the confirmed actual values, any equivalent scenario and why, the expected/actual result for each action, and the cleanup outcome. Add a `Network/API responses` section for each relevant action with request observed (yes/no), response received (yes/no), method and sanitized route, HTTP status or `pending/timeout`, and expected versus actual safe response fields; state `not applicable` when the action has no API call. Name screenshots `step-1-<description>.png`, `step-2-<description>.png`, and so on. Do not include secrets or private identifiers in screenshots, video, or the report. Report failures honestly. Do NOT modify source code in this step.

            {VerifyDataSetup(p, allowDevData)}
            """;
    }

    public static string VerifyDataSetup(WorkspacePaths p, bool allowDevData)
    {
        var permission = allowDevData
            ? "The caller explicitly permits scoped writes to existing records in a confirmed shared development environment for this reproduction only. Prefer labeled test records. If the environment cannot be confirmed as dev or the full impact cannot be scoped and reversed, do not write."
            : "Existing shared records are read-only. You may create or edit uniquely labeled synthetic records through the app UI only when you can establish that they will not affect other data or trigger external side effects and can be removed afterwards.";
        return $"""
            Test-data preconditions and cleanup:
            - From the work item, identify the exact starting values, relationships, action, and expected result for the target case. Inspect only the relevant screen and settings; do not explore unrelated areas. If the starting state already matches, skip setup writes.
            - If it differs, reproduce the original inputs through the supported app UI first. For both setup and the test action: {permission} Never write to production, use direct database writes, bypass permissions, change global settings, send notifications, or trigger external integrations. Do not run a bulk action unless every affected row is identifiable, authorized, and reversible.
            - Before a setup or test write, save only the minimum needed recovery details in the local run directory at {p.Relative(Path.Combine(p.RunDir, "data-rollback.json"))}: intended changes, original reversible field values, stable record references, and intended cleanup. If creating data, label it with the run ID where supported and record the new reference after creation. Keep this file local; never attach or quote it in the report. Re-read the saved UI state before proceeding; form inputs alone are not proof.
            - If the exact setup is not possible, try at most one minimal equivalent with the same decision conditions and expected behaviour. Set and re-read its starting values too. Record the substitutions and why they still cover the case. Keep baseline inspection and setup to at most five minutes after sign-in (cleanup is separate). If neither baseline is confirmed, report BLOCKED with the missing value, state, or permission; do not substitute an unrelated test.
            - After capturing the main result, remove only synthetic records created by this run and restore only fields changed by this run (including side effects). Re-read current values before restoring; if they no longer match the state last verified after your own writes, do not overwrite a possible concurrent change. Verify cleanup through the UI. If changes cannot be safely restored or verified, report BLOCKED if assertions passed or were not run; retain FAIL if an assertion failed. In either case state what remains and the manual recovery needed without exposing the private recovery file.
            """;
    }
}
