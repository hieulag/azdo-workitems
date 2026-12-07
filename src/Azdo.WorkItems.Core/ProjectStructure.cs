using System.Text;
using System.Text.Json;

namespace Azdo.WorkItems;

public sealed record ProjectFile(string Path, string Category, long Bytes);

public sealed record ProjectInventory(
    string Root,
    IReadOnlyList<ProjectFile> Files,
    IReadOnlyList<string> Skipped);

public static class ProjectStructure
{
    private static readonly HashSet<string> IgnoredDirectories = new(StringComparer.OrdinalIgnoreCase)
    {
        ".git", ".vs", ".idea", ".vscode", "bin", "obj", "node_modules", "packages",
        "coverage", "TestResults", "dist", "build", "out", ".next", ".nuxt", ".angular",
        ".workitems", ".system-map", ".features", ".project-structure",
    };

    private static readonly HashSet<string> IncludedExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".cs", ".fs", ".vb", ".razor", ".cshtml", ".fshtml", ".vbhtml", ".aspx", ".ascx", ".master", ".asax", ".xaml",
        ".py", ".pyi", ".java", ".kt", ".kts", ".scala", ".go", ".rs", ".php", ".rb",
        ".swift", ".c", ".h", ".cc", ".cpp", ".cxx", ".hpp", ".hxx", ".ex", ".exs",
        ".erl", ".hrl", ".clj", ".cljs", ".hs", ".dart", ".pl", ".r", ".prisma",
        ".ts", ".tsx", ".js", ".jsx", ".mjs", ".cjs", ".vue", ".svelte",
        ".html", ".htm", ".css", ".scss", ".sass", ".less", ".astro", ".ejs", ".pug", ".hbs", ".handlebars", ".twig",
        ".sql", ".graphql", ".gql", ".proto",
        ".json", ".jsonc", ".xml", ".yaml", ".yml", ".toml", ".ini", ".config",
        ".props", ".targets", ".csproj", ".fsproj", ".vbproj", ".sln", ".slnx",
        ".properties", ".gradle", ".cfg", ".conf",
        ".sh", ".ps1", ".bat", ".cmd", ".dockerfile", ".tf", ".bicep",
        ".md", ".mdx",
    };

    private static readonly string[] SensitiveNames =
    [
        ".env", "secrets.json", "secrets.yaml", "secrets.yml", "credentials.json",
        "id_rsa", "id_ed25519", "appsettings.json",
    ];

    private static readonly string[] KnownFileNames =
    [
        "Dockerfile", "Makefile", "Gemfile", "Gemfile.lock", "Pipfile", "Pipfile.lock",
        "requirements.txt", "go.mod", "go.sum", "Cargo.lock", "yarn.lock", "pnpm-workspace.yaml",
    ];

    public static ProjectInventory Scan(string root, long maxFileBytes = 1_000_000, string? excludedDirectory = null)
    {
        var fullRoot = Path.GetFullPath(root);
        if (!Directory.Exists(fullRoot))
            throw new DirectoryNotFoundException($"Project directory not found: {fullRoot}");

        var files = new List<ProjectFile>();
        var skipped = new List<string>();
        var excluded = excludedDirectory?.Replace('\\', '/').TrimEnd('/');
        var pending = new Stack<string>();
        pending.Push(fullRoot);

        while (pending.TryPop(out var directory))
        {
            foreach (var child in Directory.EnumerateDirectories(directory).Order(StringComparer.OrdinalIgnoreCase))
            {
                var name = Path.GetFileName(child);
                if (IgnoredDirectories.Contains(name) || IsReparsePoint(child))
                    continue;
                pending.Push(child);
            }

            foreach (var file in Directory.EnumerateFiles(directory).Order(StringComparer.OrdinalIgnoreCase))
            {
                var relative = Path.GetRelativePath(fullRoot, file).Replace('\\', '/');
                if (relative.StartsWith("docs/project-structure/", StringComparison.OrdinalIgnoreCase) ||
                    (excluded is not null &&
                     (relative.Equals(excluded, StringComparison.OrdinalIgnoreCase) ||
                      relative.StartsWith(excluded + "/", StringComparison.OrdinalIgnoreCase))))
                    continue;
                var name = Path.GetFileName(file);
                if (IsReparsePoint(file))
                {
                    skipped.Add($"{relative} (symbolic link)");
                    continue;
                }
                if (IsSensitiveName(name) || IsGenerated(file))
                {
                    skipped.Add($"{relative} (sensitive/generated)");
                    continue;
                }

                if (!IncludedExtensions.Contains(Path.GetExtension(file)) && !IsKnownSourceFile(name))
                    continue;

                var info = new FileInfo(file);
                if (info.Length > maxFileBytes)
                {
                    skipped.Add($"{relative} (over {maxFileBytes} bytes)");
                    continue;
                }

                files.Add(new ProjectFile(relative, Category(relative), info.Length));
            }
        }

        files.Sort((a, b) => StringComparer.OrdinalIgnoreCase.Compare(a.Path, b.Path));
        skipped.Sort(StringComparer.OrdinalIgnoreCase);
        return new ProjectInventory(fullRoot, files, skipped);
    }

    public static string RenderInventory(ProjectInventory inventory)
    {
        var builder = new StringBuilder("# Source file inventory\n\n");
        builder.AppendLine($"> Generated by `azdo-wi structure` on {DateTimeOffset.UtcNow:yyyy-MM-dd HH:mm} UTC.");
        builder.AppendLine($"> Included {inventory.Files.Count} files. This is a path inventory, not a claim that every file was semantically understood.");
        builder.AppendLine();
        foreach (var group in inventory.Files.GroupBy(f => f.Category).OrderBy(g => g.Key, StringComparer.Ordinal))
        {
            builder.AppendLine($"## {group.Key} ({group.Count()})");
            builder.AppendLine();
            foreach (var file in group)
                builder.AppendLine($"- `{file.Path}` ({file.Bytes:N0} bytes)");
            builder.AppendLine();
        }

        if (inventory.Skipped.Count > 0)
        {
            builder.AppendLine("## Excluded files");
            builder.AppendLine();
            builder.AppendLine("These were excluded from semantic analysis; inspect them manually if relevant.");
            builder.AppendLine();
            foreach (var item in inventory.Skipped)
                builder.AppendLine($"- `{item}`");
        }

        return builder.ToString();
    }

    public static string RenderManifest(ProjectInventory inventory) =>
        JsonSerializer.Serialize(new { files = inventory.Files, excluded = inventory.Skipped },
            new JsonSerializerOptions { WriteIndented = true });

    private static string Category(string path)
    {
        var normalized = path.Replace('\\', '/');
        var ext = Path.GetExtension(normalized);
        var name = Path.GetFileName(normalized);
        if (normalized.Contains("/infra/", StringComparison.OrdinalIgnoreCase) ||
            normalized.Contains("/deploy/", StringComparison.OrdinalIgnoreCase) ||
            ext is ".tf" or ".bicep" or ".dockerfile" || name.StartsWith("Dockerfile", StringComparison.OrdinalIgnoreCase))
            return "Infrastructure and deployment";
        if (ext is ".ts" or ".tsx" or ".js" or ".jsx" or ".mjs" or ".cjs" or ".vue" or ".svelte" or ".html" or ".htm" or
            ".css" or ".scss" or ".sass" or ".less" or ".razor" or ".cshtml" or ".fshtml" or ".vbhtml" or ".aspx" or
            ".ascx" or ".master" or ".astro" or ".ejs" or ".pug" or ".hbs" or ".handlebars" or ".twig")
            return "Frontend";
        if (ext is ".cs" or ".fs" or ".vb" or ".sql" or ".graphql" or ".gql" or ".proto" or
            ".py" or ".pyi" or ".java" or ".kt" or ".kts" or ".scala" or ".go" or ".rs" or ".php" or ".rb" or ".swift" or
            ".c" or ".h" or ".cc" or ".cpp" or ".cxx" or ".hpp" or ".hxx" or ".ex" or ".exs" or ".erl" or ".hrl" or
            ".clj" or ".cljs" or ".hs" or ".dart" or ".pl" or ".r" or ".prisma")
            return "Backend and data";
        if (ext is ".json" or ".jsonc" or ".xml" or ".yaml" or ".yml" or ".toml" or ".ini" or ".config" or ".props" or ".targets" or ".csproj" or ".fsproj" or ".vbproj" or ".sln" or ".slnx")
            return "Configuration and build";
        if (ext is ".md" or ".mdx")
            return "Documentation";
        return "Scripts and other";
    }

    private static bool IsSensitiveName(string name) =>
        SensitiveNames.Contains(name, StringComparer.OrdinalIgnoreCase) ||
        name.StartsWith(".env.", StringComparison.OrdinalIgnoreCase) ||
        name.StartsWith("appsettings.", StringComparison.OrdinalIgnoreCase) ||
        name.Equals("local.settings.json", StringComparison.OrdinalIgnoreCase) ||
        name.Equals("nuget.config", StringComparison.OrdinalIgnoreCase) ||
        name.Equals(".npmrc", StringComparison.OrdinalIgnoreCase) ||
        name.EndsWith(".user", StringComparison.OrdinalIgnoreCase) ||
        Path.GetExtension(name) is ".pfx" or ".p12" or ".pem" or ".key" or ".publishsettings";

    private static bool IsKnownSourceFile(string name) =>
        KnownFileNames.Contains(name, StringComparer.OrdinalIgnoreCase) ||
        name.StartsWith("Dockerfile.", StringComparison.OrdinalIgnoreCase) ||
        (name.StartsWith("requirements", StringComparison.OrdinalIgnoreCase) &&
         name.EndsWith(".txt", StringComparison.OrdinalIgnoreCase));

    private static bool IsGenerated(string path)
    {
        var name = Path.GetFileName(path);
        return name.EndsWith(".g.cs", StringComparison.OrdinalIgnoreCase) ||
            name.EndsWith(".generated.cs", StringComparison.OrdinalIgnoreCase) ||
            name.EndsWith(".designer.cs", StringComparison.OrdinalIgnoreCase) ||
            name.EndsWith(".min.js", StringComparison.OrdinalIgnoreCase) ||
            name.EndsWith(".min.css", StringComparison.OrdinalIgnoreCase) ||
            name.EndsWith(".generated.ts", StringComparison.OrdinalIgnoreCase) ||
            name.EndsWith(".g.ts", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsReparsePoint(string path) =>
        (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0;
}

public static class ProjectStructureTemplates
{
    public const string Index = """
        # Project structure

        > Generated by `azdo-wi structure`. Review and commit these docs with the application repository.

        ## System summary
        <!-- Describe the system's purpose, users, runtime, and major capabilities. Cite source paths. -->

        ## Architecture
        <!-- Explain runtime boundaries and request/data flows; link to architecture.md. -->

        ## Backend
        <!-- Link to backend/overview.md and backend/modules/README.md. -->

        ## Frontend
        <!-- Link to frontend/overview.md, routes, shared components, and state/data flow. -->

        ## Data, APIs, and integrations
        <!-- Link to data-model.md and api-contracts.md. -->

        ## Cross-cutting concerns
        <!-- Authentication, authorization, validation, error handling, logging, configuration. -->

        ## Tests, build, and deployment
        <!-- Link to tests.md, dependencies.md, and config-deployment.md. -->

        ## Coverage and gaps
        <!-- Summarize inventory coverage, excluded files, unverified behavior, and confidence. -->
        """;

    public const string Architecture = """
        # Architecture and runtime flows

        ## System context
        ## Runtime components and boundaries
        ## Request lifecycle
        ## Data flows and external integrations
        ## Authentication and authorization boundaries
        ## Background jobs and messaging
        ## Failure handling and observability
        ## Architectural decisions evidenced in code
        ## Gaps and confidence

        For every factual statement, cite repository-relative file paths and relevant symbols.
        Distinguish observed implementation from inference.
        """;

    public const string Backend = """
        # Backend structure

        ## Framework and entry points
        ## Project/module dependency map
        ## Routes, controllers, handlers, and services
        ## Domain rules and validation
        ## Persistence and data access
        ## Authentication and authorization
        ## Error handling, logging, and background processing
        ## How to add a backend capability
        ## Gaps and confidence

        Cite repository-relative paths and symbols. Link to per-module documents.
        """;

    public const string Frontend = """
        # Frontend structure

        ## Framework and entry points
        ## Application shell and navigation
        ## Routes and screens
        ## Shared components and design conventions
        ## State management and data-fetching flow
        ## Forms, validation, accessibility, and error states
        ## How to add a screen or user flow
        ## Gaps and confidence

        Cite repository-relative paths and symbols. Link to routes.md, components.md, and state-data.md when present.
        """;

    public const string FrontendRoutes = """
        # Frontend routes and screens

        | Route | Screen | Guard/role | Owning component | Data/API calls | Source |
        | --- | --- | --- | --- | --- | --- |

        ## User journeys
        Describe exact navigation paths and state transitions.

        ## Not found / unauthorized / error routes
        ## Coverage and gaps
        """;

    public const string FrontendComponents = """
        # Frontend component catalog

        | Component | Responsibility | Inputs/events | Used by | Source |
        | --- | --- | --- | --- | --- |

        ## Application shell and shared components
        ## Feature-specific components
        ## Forms, tables, dialogs, loading and error patterns
        ## Accessibility and responsive behavior
        ## Coverage and gaps
        """;

    public const string FrontendStateData = """
        # Frontend state and data flow

        ## State ownership and stores
        ## API clients and request lifecycle
        ## Caching, invalidation and optimistic updates
        ## Form state and validation
        ## Error, loading, empty and unauthorized states
        ## Coverage and gaps
        """;

    public const string ModuleIndex = """
        # Backend modules

        List each discovered backend module/project, its responsibility, key entry points, dependencies, and link to a detailed module page.
        Include a coverage table and explicitly mark modules or files not analyzed.
        """;

    public const string ApiContracts = """
        # API contracts

        ## Endpoint inventory
        For each endpoint document method, route, handler, request/response shape, validation, authentication/authorization, side effects, and source paths.
        ## External APIs and integrations
        ## Error/status conventions
        ## Gaps and confidence
        Do not invent contracts not supported by source or OpenAPI definitions.
        """;

    public const string DataModel = """
        # Data model and persistence

        ## Storage technologies
        ## Entities, fields, and relationships
        ## Migrations and schema ownership
        ## Transactions, concurrency, and retention
        ## Sensitive data and access boundaries
        ## Gaps and confidence
        Cite entity/model definitions, mappings, migrations, and repositories.
        """;

    public const string ConfigDeployment = """
        # Configuration, build, and deployment

        ## Environments and configuration sources
        ## Secret handling (describe mechanisms and names only; never reproduce values)
        ## Build and launch commands
        ## Deployment topology and infrastructure
        ## Feature flags and operational settings
        ## Gaps and confidence
        """;

    public const string Tests = """
        # Tests and quality checks

        ## Test projects and frameworks
        ## Unit, integration, and end-to-end coverage by module
        ## Test data and external dependencies
        ## Build, test, lint, and format commands
        ## Important coverage gaps
        Cite test files and project configuration.
        """;

    public const string Dependencies = """
        # Dependencies and package boundaries

        ## Runtime and SDK versions
        ## Direct dependencies by project
        ## Internal project references
        ## Build/test tooling
        ## Notable upgrade or support constraints evidenced by files
        Cite project and lock/manifest files; do not make unsupported security claims.
        """;

    public const string ModuleTemplate = """
        # <Module or project name>

        ## Responsibility and boundaries
        ## Entry points and key symbols
        ## Dependencies and callers
        ## Main execution/data flow
        ## Persistence and external integrations
        ## Authorization and validation
        ## Tests
        ## How to extend safely
        ## Coverage, gaps, and confidence

        Cite repository-relative paths and symbols for each factual statement.
        """;

    public const string EndpointTemplate = """
        # <HTTP method> <route>

        - Handler/controller:
        - Authentication and authorization:
        - Request:
        - Response:
        - Validation:
        - Side effects:
        - Errors:
        - Tests:
        - Source paths and symbols:
        """;

    public const string ScreenTemplate = """
        # <Screen name>

        - Route and navigation path:
        - Roles/guards:
        - Owning page/component:
        - Data loaded and API calls:
        - User actions:
        - Validation and error states:
        - Tests:
        - Source paths and symbols:
        """;

    public const string EntityTemplate = """
        # <Entity or aggregate>

        - Purpose and ownership:
        - Fields and constraints:
        - Relationships:
        - Persistence mapping and migrations:
        - Access/tenant boundaries:
        - Lifecycle and concurrency:
        - Source paths and symbols:
        """;
}
