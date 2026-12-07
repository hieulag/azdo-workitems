namespace Azdo.WorkItems;

public static class PromptBuilder
{
    public static string Fix(WorkspacePaths p, string language, string? planFile = null) => $"""
        You are fixing Azure DevOps work item #{p.Id} in the repository at: {p.RepoDir}

        1. Read the work item: {p.Relative(p.Markdown)} (images and attachments are in {p.Relative(p.Dir)}).
        {PlanStep(p, planFile)}2. Investigate the codebase, find the root cause and implement the smallest correct change. Follow the existing conventions.
        3. Build the project and run the tests that are relevant to your change.
        4. Do NOT commit, push or create branches. Do not edit anything under .workitems except the summary below.
        5. When finished, write {p.Relative(p.Summary)} in {language} with these sections:
           - Root cause
           - What changed (per file, and why)
           - How to test manually (exact steps, URLs, expected result)
           - Risks and notes{(planFile is null ? "" : Environment.NewLine + "   - Deviations from the approved plan (or \"None\"), with the reason for each")}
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

            1. {start} Run the app in the background. Before calling any browser tool or starting recording, confirm that {appUrl} returns HTTP 2xx, a redirect, or 401/403. Probe this exact URL without following redirects; use short requests and a bounded wait. A listening port, build output, or an unfinished probe is not enough. If the process exits, the URL keeps refusing connections, or the readiness wait times out, report BLOCKED with the startup error in the test report, stop the process you started if still running, and do not open the browser. HTTPS development certificate errors are ignored by the browser.
            2. Open {appUrl} in the browser. If you are redirected to a Microsoft sign-in page (login.microsoftonline.com), never type credentials yourself. Print a clear message that the user must sign in (including the phone MFA prompt), then call browser_wait_for repeatedly (up to 10 minutes in total) until the application itself is displayed.
            3. Follow the precondition and test-data procedure below before running the repro.
            4. After confirming the baseline, exercise exactly the behaviour that was fixed. Check at most one directly related regression using the same scoped data. A failed assertion after a confirmed baseline is FAIL, not BLOCKED; do not switch scenarios to get a pass.
            5. Evidence: {evidence} When taking screenshots, make the first key screenshot the confirmed before-state and capture the outcome before cleanup. In video mode, show the relevant baseline values in the app immediately before the action.
            6. Clean up as described below even if the test fails or is blocked. Then call browser_close (the video file is finalized then) and stop the app process you started.
            7. Write {p.Relative(p.TestReport)} in {language}. Start with four plain-text lines using these exact keys: `Result: PASS` (or FAIL or BLOCKED), `Summary: <one sentence>`, `Not tested: <scope or none>`, `Test data: <changes and whether restored or none>`. Then list the original preconditions, the confirmed actual values, any equivalent scenario and why, the expected/actual result for each action, and the cleanup outcome. Name screenshots `step-1-<description>.png`, `step-2-<description>.png`, and so on. Do not include secrets or private identifiers in screenshots, video, or the report. Report failures honestly. Do NOT modify source code in this step.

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
