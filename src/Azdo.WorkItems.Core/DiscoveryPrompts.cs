namespace Azdo.WorkItems;

public static class DiscoveryPrompts
{
    private const string SignIn =
        "If you are redirected to a sign-in page (for example login.microsoftonline.com), never type credentials yourself. " +
        "Print a clear message that the user must sign in (including the phone MFA prompt), then call browser_wait_for repeatedly " +
        "(up to 10 minutes in total) until the application itself is displayed.";

    public static string Explore(DiscoveryPaths p, string appUrl, string? scope, string language)
    {
        var scopeText = string.IsNullOrWhiteSpace(scope)
            ? "Cover the whole application, module by module, starting from the main navigation."
            : $"Limit the exploration to this scope: {scope}. Keep existing map entries outside the scope untouched.";
        return $"""
            Build (or incrementally update) a "system map" of the web application running at {appUrl}, using the Playwright MCP browser tools
            together with the source code in the repository at {p.RepoDir}. The map is documentation for later feature design, so it must be
            accurate and compact. Write the documents in {language}; keep identifiers, routes and labels exactly as in the app.

            Rules:
            - READ-ONLY exploration. Navigate, open menus, tabs, dialogs and forms, but never submit, save, delete, approve, send or trigger
              anything that changes data or calls external systems. If a dialog or form is opened, cancel/close it. Do not run bulk actions.
            - Do not modify source code. Only write under {p.Relative(p.SystemDir)}. Do not commit, push or create branches.
            - Never record secrets, tokens or personal data. Mask personal identifiers in screenshots notes; prefer screens showing synthetic data.
            - {scopeText}

            Steps:
            1. Make sure {appUrl} responds. Open it in the browser. {SignIn}
            2. If {p.Relative(p.SystemDir)} already exists, read it first and update it instead of starting over.
            3. Crawl the UI: for each reachable screen record the URL/route, title, how to reach it (the exact click path from the main navigation),
               the main regions, controls (buttons, links, filters, tables, forms with fields and validation hints), states you could see
               (empty, loading, error, permission-restricted) and where each control leads. Use browser_snapshot for structure and
               browser_take_screenshot (`fullPage: true`) saved as {p.Relative(p.Screens)}/<screen-id>.png. Use stable kebab-case screen IDs.
            4. Read the code to map each screen to its route, component/view, API endpoints, models and authorization rules.
            5. Derive the real UI conventions: layout and navigation pattern, page header/toolbars, table and filter patterns, form layout and validation
               messages, dialogs, buttons (primary/secondary/destructive wording and placement), colours, spacing, typography, icons, component library,
               terminology and language of labels, responsive behaviour.
            6. Write these files:
               - {p.Relative(p.Flows)}: a table of screens (ID, route, reach path, purpose, code location) and a Mermaid `flowchart` of how the user can
                 navigate between screens by clicking, plus the key end-to-end user journeys as numbered click paths.
               - {p.Relative(p.UiConventions)}: the conventions from step 5 with the screen IDs that demonstrate each one, so a designer can copy them.
               - {p.Relative(p.CodeMap)}: front-end structure, shared components, routing, API layer, back-end modules, data model overview,
                 auth/roles, and where to add a new screen, endpoint or entity.
               Start each file with a line `Explored: <date>; scope: <scope or whole app>` and list under "Gaps" anything you could not reach or verify.
            7. Call browser_close when finished.
            """;
    }

    public static string Spec(DiscoveryPaths p, string idea, string language)
    {
        var existing = File.Exists(p.Spec)
            ? $"A spec already exists at {p.Relative(p.Spec)}. Treat the user's edits and answers inside it as authoritative; resolve the open questions they answered, update the rest, and keep it consistent. Keep or reset the status line as described below."
            : $"Create {p.Relative(p.Spec)}.";
        return $"""
            Turn a raw feature idea into a concrete, reviewable requirement for the existing application in the repository at {p.RepoDir}.
            Write in {language}. Do not modify source code, and do not commit or push.

            Feature idea (from {p.Relative(p.Idea)}):
            ---
            {idea}
            ---

            Context you MUST read first:
            - System map: {p.Relative(p.Flows)}, {p.Relative(p.UiConventions)}, {p.Relative(p.CodeMap)} (and screenshots in {p.Relative(p.Screens)}).
            - The relevant source code, to verify what already exists before proposing anything.

            {existing}
            The first line of the spec must be `{DiscoveryPaths.DraftLine}` (the user changes it to `{DiscoveryPaths.ApprovedLine}` after reviewing; never set Approved yourself).
            Sections:
            1. Summary and goal (who benefits and why).
            2. Scope: in / out, and what already exists in the system that this reuses (cite screen IDs and code paths).
            3. User stories.
            4. Functional requirements as a numbered list (FR-1...), each testable.
            5. Acceptance criteria (Given/When/Then) mapped to the FRs.
            6. User flow: the click path through existing screens, then the new/changed steps.
            7. Roles and permissions; data and API impact (entities, fields, endpoints, migrations); non-functional notes (performance, audit, i18n).
            8. Edge cases and error states.
            9. Risks and impacted areas (screens, modules, tests).
            10. Assumptions and OPEN QUESTIONS for the BA/stakeholders, each with your recommended answer so the user can simply accept or change it.
            11. Optional suggestions: related improvements that are NOT in scope, clearly separated.
            Be specific to this system; do not invent features, screens or APIs that contradict the map. Mark guesses as assumptions.
            """;
    }

    public static string Design(DiscoveryPaths p, string? appUrl, string? figma, string language)
    {
        var live = string.IsNullOrWhiteSpace(appUrl)
            ? "Use the screenshots and conventions in the system map."
            : $"You may open {appUrl} to re-check the real look of the screens you are extending. {SignIn}";
        var figmaText = string.IsNullOrWhiteSpace(figma)
            ? "No Figma design was provided."
            : $"A Figma/Figma Make design was provided: {figma}. Use the Figma MCP tools to read it (frames, components, variables). Then add a section \"Mockup vs real UI\" in design.md listing every place where that mockup differs from the real UI conventions of this system (layout, components, wording, spacing, colours) and, for each, recommend following the real system unless the requirement says otherwise.";
        return $"""
            Propose the UI/UX for an approved feature of the existing web application in the repository at {p.RepoDir}. Write in {language}.
            Do not modify application source code, and do not commit or push. Only write under {p.Relative(p.FeatureDir)}.

            Read first: {p.Relative(p.Spec)} (the requirement), the system map ({p.Relative(p.Flows)}, {p.Relative(p.UiConventions)}, {p.Relative(p.CodeMap)}, screenshots in {p.Relative(p.Screens)}).
            {live}
            {figmaText}

            Produce:
            1. {p.Relative(p.Design)}: which existing screens change and which new screens are added; where each fits in the navigation (click path);
               for every screen the layout, components, field list, actions, validation and messages, and the states (empty, loading, error, no permission,
               success). Reuse the existing components and conventions named in ui-conventions.md; call out any deliberate deviation and why.
               Include UX rationale (task flow length, consistency, accessibility, destructive-action safeguards) and a Mermaid flowchart of the new flow.
               End with open design questions for the user.
            2. {p.Relative(p.Wireframe)}: one self-contained HTML file (inline CSS, no external requests) with a section per screen/state, imitating the real
               look (colours, spacing, typography, component styles) taken from the system map, using realistic Vietnamese/English labels as in the app.
            3. Open the wireframe in the browser (file URL) and save a full-page screenshot to {p.Relative(Path.Combine(p.DesignDir, "wireframe.png"))}; fix visible defects.
            Then call browser_close.
            """;
    }

    public static string Build(DiscoveryPaths p, string language)
    {
        var design = File.Exists(p.Design)
            ? $"Follow the UI design in {p.Relative(p.Design)} and the wireframe {p.Relative(p.Wireframe)}."
            : "No design document exists; follow the UI conventions in the system map.";
        return $"""
            Implement the approved feature in the repository at {p.RepoDir}.

            1. Read the approved requirement {p.Relative(p.Spec)}. {design}
               Use the system map ({p.Relative(p.CodeMap)}, {p.Relative(p.UiConventions)}) to find where code belongs and to follow existing conventions.
               Do not implement anything the spec marks out of scope. If an open question blocks you, choose the recommended answer and note it.
            2. Implement the smallest complete change that satisfies every functional requirement and acceptance criterion, including permissions,
               validation and error states. Add or update tests for the new behaviour.
            3. Build the project and run the relevant tests.
            4. Do NOT commit, push or create branches. Do not edit anything under .system-map or the spec/design files.
            5. When finished, write {p.Relative(p.Summary)} in {language} with sections: What was built (per file and why), Requirement coverage
               (FR/AC -> where implemented), Deviations from spec/design, How to test manually (exact steps), Risks and follow-ups.
            """;
    }
}
