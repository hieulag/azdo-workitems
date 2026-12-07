# AzdoWorkItemTool - Tổng quan dự án

> Tài liệu tổng hợp để xem xét lại: ý tưởng, kiến trúc, kỹ thuật, tài liệu liên quan.
> Phiên bản hiện tại: **1.8.0** (xem `Directory.Build.props`). Giấy phép: MIT.

## 1. Ý tưởng ban đầu

**Vấn đề:** Khi làm việc với AI (Copilot, Claude…), dev phải copy tay mô tả task từ Azure DevOps
(description, acceptance criteria, repro steps, comment, ảnh đính kèm, link liên quan) → mất thời gian,
dễ thiếu ngữ cảnh.

**Giải pháp (giai đoạn 1):** công cụ chỉ đọc, lấy work item và xuất thành Markdown sạch + tải ảnh/đính kèm
về local để đưa cho AI.

**Mở rộng (giai đoạn 2):** biến thành quy trình khép kín cho AI agent:

```
get  →  fix  →  verify  →  review  →  post
(lấy)   (sửa)   (test UI)   (gói review)  (đăng lại lên work item)
```

- `get`: xuất work item ra Markdown.
- `fix`: agent AI (Copilot CLI / Claude Code / lệnh tùy chọn) sửa code, build, chạy test, viết `summary.md`.
- `verify`: agent chạy app, test bằng Edge qua Playwright MCP, quay video + chụp ảnh, ghi `test-report.md`
  với dòng đầu `Result: PASS|FAIL|BLOCKED`.
- `review`: gộp giải thích + báo cáo test + evidence + `git diff` thành `review.md`.
- `post`: đăng 1 comment có cấu trúc (ảnh, video, báo cáo) lên work item (cần quyền Work Items Write).
- `run`: chạy trọn flow (`--post` để đăng).

**Nguyên tắc thiết kế**
- Mặc định **read-only** với Azure DevOps; chỉ `post` và `decompose --create` (có duyệt plan + Story cha) mới ghi.
- Credential (PAT / Azure CLI) chỉ gửi tới host của chính organization.
- Agent **không commit/push**.
- Mỗi bước chạy độc lập được; kết quả lưu ở `.workitems/<id>/` (nên `.gitignore`).
- Tiết kiệm token: tự chọn model theo độ khó, ghi nhận usage thật.

## 2. Kiến trúc tổng thể

Một **Core** dùng chung, hai **front end**:

```
        ┌──────────────────────┐   ┌───────────────────────┐
        │ Azdo.WorkItems.Cli   │   │ Azdo.WorkItems.Mcp    │
        │ (azdo-wi, net10.0)   │   │ (azdo-wi-mcp, net9.0) │
        │ get/mine/fix/verify/ │   │ MCP server qua stdio  │
        │ review/post/run/     │   │ cho Copilot/Claude    │
        │ login/usage/structure│   │ gọi tool trực tiếp    │
        │ decompose            │   │                       │
        └──────────┬───────────┘   └───────────┬───────────┘
                   └──────────────┬────────────┘
                                  ▼
                ┌──────────────────────────────────┐
                │ Azdo.WorkItems.Core (net9.0)     │
                │ API Azure DevOps, render MD,     │
                │ Workflow, Agent, Review, Post    │
                └───────┬───────────────┬──────────┘
                        ▼               ▼
             Azure DevOps REST     Agent CLI (copilot/claude)
                                   + Playwright MCP + Edge
```

### Cấu trúc thư mục

| Đường dẫn | Vai trò |
| --- | --- |
| `src/Azdo.WorkItems.Core` | Thư viện lõi |
| `src/Azdo.WorkItems.Cli` | CLI (`FlowCommands`, `DiscoverCommands`, `ProjectCommands`, `UsageCommands`, `Program`) |
| `src/Azdo.WorkItems.Mcp` | MCP server (`WorkItemTools`, `Program`) |
| `tests/Azdo.WorkItems.Tests` | Unit test (Workflow, Exporter, Reference, ReviewPoster, Discovery, ProjectPlanning) |
| `nupkg/` | Các bản đóng gói dotnet tool (1.0.0 → 1.8.0) |
| `Directory.Build.props` | Version chung |

### Các thành phần chính trong Core

| Nhóm | File | Chức năng |
| --- | --- | --- |
| Truy cập Azure DevOps | `AzdoClient`, `AzdoClientFactory`, `AzdoAuthProvider`, `WorkItemReference` | Gọi REST, xác thực (PAT / `az login`), phân tích URL/ID/org |
| Xuất nội dung | `WorkItemExporter`, `WorkItemContent`, `WorkItemMarkdownRenderer` | HTML → Markdown, tải ảnh/đính kèm, link cha/con/liên quan |
| Điều phối flow | `Workflow`, `Discovery`, `ProjectStructureWorkflow`, `WorkItemDecompositionWorkflow`, `WorkspacePaths` | Luồng get/fix/verify/review/post, Discover/Spec/Build, tạo tài liệu cấu trúc và phân rã work item |
| Chạy agent | `AgentRunner`, `BrowserSession` | Gọi agent; các lệnh cấu trúc/phân rã giới hạn công cụ đọc và ghi trong thư mục output, không cấp shell |
| Review & đăng | `ReviewBuilder`, `ReviewPoster`, `VideoCompressor` | Gói `review.md`, preview/đăng comment + attachments, nén video bằng ffmpeg (<60 MB) |
| Chọn model & usage | `ModelCatalog`, `ModelRouter`, `CopilotUsage` | Định tuyến model economy/standard, đo usage |

### Bố cục thư mục làm việc

```
<repo>/.workitems/
  <id>.md                  # work item dạng Markdown
  <id>/                    # ảnh, đính kèm
  <id>/prompts/            # fix.md, verify.md, mcp.json, playwright.config.json
  <id>/runs/<run-id>/      # evidence (video, screenshot), test-report.md, review.md
  <id>/decomposition/      # task plan, source review, creation receipt
  <id>/usage/              # số liệu token/model
  structure/prompt.md     # prompt tạo project structure (local)
```

`docs/project-structure/` là bộ tài liệu cấu trúc được review và commit cùng repo ứng dụng.

## 3. Kỹ thuật sử dụng

| Hạng mục | Chi tiết |
| --- | --- |
| Ngôn ngữ / runtime | C#, .NET (Core + MCP: net9.0; CLI: net10.0), nullable + implicit usings |
| Đóng gói | `dotnet tool` (`PackAsTool`): `azdo-wi`, `azdo-wi-mcp`; phát hành nội bộ qua thư mục `nupkg` |
| Phân tích HTML / Markdown | `AngleSharp` 1.5.2, `ReverseMarkdown` 6.3.0 |
| MCP | `ModelContextProtocol` 2.4.0 + `Microsoft.Extensions.Hosting`, transport stdio |
| Copilot | `Microsoft.Copilot.SDK` 2.0.2 (CLI) để liệt kê model/giá của tài khoản |
| Xác thực | `AZDO_PAT` (Work Items Read; thêm Read & Write nếu `post` hoặc `decompose --create`) hoặc Azure CLI token |
| Gọi agent | Tiến trình con (`cmd.exe /c` trên Windows); prompt dài ghi ra file. `structure`/`decompose` chỉ cấp công cụ đọc/ghi vào output, không cấp shell |
| Test trình duyệt | Playwright MCP (`npx @playwright/mcp`), Edge, profile ở `%LOCALAPPDATA%\AzdoTool\browser-profile`; `login` để đăng nhập MFA một lần |
| Video | Quay 1920×1080; nén VP9 qua `ffmpeg` (720p→540p→360p) nếu >59 MB (giới hạn Azure DevOps 60 MB) |
| Định tuyến model | `ModelRouter`: heuristic cục bộ (độ dài scope, có AC/repro hay không, từ khóa rủi ro như quota/billing/security/migration, từ khóa giao diện) → tier economy/standard; tùy chọn 1 lần "assess" bằng model rẻ (timeout 45s, lỗi thì fallback local); override bằng `--model`, `AZDO_MODEL_ECONOMY/STANDARD` |
| Đo usage | `--usage-output-file` của Copilot CLI → `azdo-wi usage <id> [--json]`; thiếu số liệu không tính là 0 |
| An toàn dữ liệu | `--allow-dev-data` mới cho sửa dữ liệu dev dùng chung (ghi giá trị gốc + kiểm tra dọn dẹp); verify trả exit code ≠ 0 khi FAIL/BLOCKED; `post --preview`; `--clean-local` chỉ xóa file đã đăng |

### Biến môi trường

`AZDO_PAT`, `AZDO_ORG_URL`, `AZDO_AGENT`, `AZDO_MODEL_ECONOMY`, `AZDO_MODEL_STANDARD`,
`AZDO_BROWSER_PROFILE`, `AZDO_FFMPEG`.

### MCP tools

`get_work_item`, `list_my_work_items`, `prepare_review_run`, `build_review_package`,
`preview_review_post`, `post_review_to_work_item`.

### Yêu cầu môi trường

.NET SDK, agent CLI (Copilot CLI hoặc Claude Code), Node.js, Microsoft Edge,
`npx -y @playwright/mcp@latest install-browser ffmpeg`, ffmpeg (tùy chọn, để nén video).

## 4. Tài liệu liên quan

| Tài liệu | Nội dung |
| --- | --- |
| [README.md](../README.md) | Giới thiệu, xác thực, cài đặt, CLI, MCP, token usage (tiếng Anh) |
| [HUONG-DAN.md](../HUONG-DAN.md) | Hướng dẫn chi tiết tiếng Việt, kèm prompt mẫu cho VS Code Agent Chat |
| [Directory.Build.props](../Directory.Build.props) | Version chung khi pack |
| [tests/](../tests/Azdo.WorkItems.Tests) | `WorkflowTests`, `WorkItemExporterTests`, `WorkItemReferenceTests`, `ReviewPosterTests` |

Phát triển: `dotnet build`, `dotnet test`. Phát hành: tăng `Version` → `dotnet pack -c Release -o nupkg`
→ `dotnet tool update -g <id> --add-source .\nupkg`.

## 5. Điểm cần xem xét / gợi ý

1. **Lệch target framework:** CLI net10.0, Core/MCP net9.0; cân nhắc thống nhất.
2. **Phát hành:** `nupkg/` đã nằm trong `.gitignore` (không bị track) nhưng vẫn tích lũy mọi bản cũ (1.0.0–1.8.0) ở local; nên dọn bản cũ và đẩy bản phát hành lên feed nội bộ (Azure Artifacts) thay vì chia sẻ thư mục.
3. **Mã hóa ký tự:** README/HUONG-DAN là UTF-8 và nội dung đúng; lỗi hiển thị (`脳`, `鈫?`) chỉ xuất hiện khi terminal/công cụ đọc sai code page. Khuyến nghị thêm `.editorconfig` (`charset = utf-8`) để tránh bị lưu sai.
4. **Bảo mật:** profile trình duyệt chứa cookie đăng nhập; `--allow-all-tools` cấp quyền rộng cho agent → chỉ chạy trong repo tin cậy.
5. **Phụ thuộc agent ngoài:** chất lượng `fix`/`verify` phụ thuộc prompt (`PromptBuilder`) và phiên bản Copilot CLI.
6. **Hướng mở rộng** (hiện chưa có CI: không có thư mục `.github`/pipeline):
   - **CI/CD:** pipeline build + test + pack, tự tăng version, publish lên feed nội bộ.
   - **Hỗ trợ thêm agent:** ngoài Copilot CLI/Claude Code (ví dụ Codex, Gemini CLI) qua lệnh tùy chọn có sẵn.
   - **Test:** thêm test cho `ModelRouter`, `PromptBuilder`, `AgentRunner` (hiện chỉ có Workflow/Exporter/Reference/ReviewPoster).
   - **Prompt tùy biến theo team:** cho phép override template trong repo (ví dụ `.workitems/templates/`).
   - **Thống nhất target framework** (CLI net10.0 vs Core/MCP/Tests net9.0).
   - **Tính năng mới – Discover → Spec → Build** (xem mục 6, đã triển khai).
   - **Tài liệu cấu trúc repo + phân rã work item thành child Tasks** (xem mục 7, đã triển khai).

## 6. Tính năng mới: Discover → Spec → Build (đã triển khai)

**Mục tiêu:** khi có ý tưởng/feature mới mà chưa có requirement hay UI, tool tự hiểu hệ thống hiện tại
(luồng người dùng + source code), đề xuất requirement và hướng UI/UX phù hợp UI hiện có để người dùng duyệt,
sau đó mới implement. Giải quyết tình trạng UI do BA vẽ không khớp UI/format thật của hệ thống.

### Quy trình và lệnh (chạy trong repo của app đích)

```
explore  →  spec  →  (bạn duyệt: Status: Approved)  →  design  →  build  →  verify/review
```

| Lệnh | Việc làm | Kết quả |
| --- | --- | --- |
| `azdo-wi login --url <app>` | Đăng nhập MFA một lần (dùng chung profile Edge với `verify`) | session lưu ở profile |
| `azdo-wi explore --app-url <url> [--scope <module>]` | Agent duyệt app bằng Playwright (chỉ đọc, không submit/xóa) + đọc code | `.system-map/flows.md` (bảng màn hình + Mermaid + click path), `ui-conventions.md`, `code-map.md`, `screens/*.png` |
| `azdo-wi spec "<ý tưởng\|file>" [--name <slug>]` | Từ ý tưởng thô + system map → requirement | `.features/<slug>/spec.md` (`Status: Draft`): FR, AC, luồng, quyền, rủi ro, câu hỏi mở kèm đề xuất trả lời |
| `azdo-wi design <slug> [--app-url] [--figma <url>]` | UI/UX bám UI thật; nếu có Figma thì đọc qua Figma MCP và liệt kê chỗ lệch | `design.md`, `design/wireframe.html`, `wireframe.png` |
| `azdo-wi build <slug> [--force]` | Implement theo spec/design; chỉ chạy khi dòng đầu spec là `Status: Approved` | code + test + `summary.md` |

Chạy lại `spec` sau khi bạn sửa/trả lời câu hỏi trong `spec.md` để agent chốt lại; `explore` chạy lại sẽ cập nhật gia tăng.
`.system-map/` nên commit cùng repo app; `.features/` tùy bạn (nên commit spec/design, bỏ `prompts/`).

### Dùng chung phiên đăng nhập `azdo-wi login`
Có. `explore` và `design` dùng đúng profile Edge như `verify` (`%LOCALAPPDATA%\AzdoTool\browser-profile`), nên chỉ cần
`azdo-wi login --url <url app>` một lần với tài khoản full quyền. Lưu ý: đóng cửa sổ Edge của `login` trước khi chạy
(profile bị khóa nếu đang mở). Vì tài khoản full quyền, `explore` bị ràng buộc **chỉ đọc**: không submit/lưu/xóa/gửi;
form và dialog chỉ mở rồi hủy.

### Design: nên dùng gì? (có nghiên cứu)
| Phương án | Đánh giá |
| --- | --- |
| **Wireframe HTML dựng từ UI thật** (mặc định) | Khớp UI hiện tại nhất vì lấy từ `ui-conventions.md` + screenshot; agent tự tạo và chụp ảnh; không cần license; dễ diff và commit. |
| **Figma / Figma Make làm đầu vào** (`--figma <url>`) | Có thể. Figma có MCP server (remote `https://mcp.figma.com/mcp`) cho agent đọc frame, component, variable, và cả file Make. Tool thêm server này vào cấu hình MCP, agent đọc mockup của BA rồi ghi mục "Mockup vs real UI" nêu mọi chỗ lệch so với UI thật. Cần đăng nhập OAuth Figma một lần trong agent CLI. |
| **Đẩy design lên Figma** (chưa tự động) | Figma MCP hỗ trợ ghi lên canvas và tạo design từ UI web đang chạy, nhưng cần Full seat và đang là beta (sẽ tính phí theo usage). Có thể làm sau nếu công ty cần designer chỉnh tiếp trong Figma. |

Khuyến nghị: **HTML wireframe làm mặc định, Figma Make/Figma làm nguồn đối chiếu**. Kiểm tra lại quyền/seat Figma của công ty trước khi dùng.

### Hạn chế cần lưu ý
- App lớn: nên chạy `explore` theo `--scope` từng module.
- Requirement/UI do AI đề xuất luôn cần người duyệt; `build` bị chặn nếu chưa `Approved` (trừ `--force`).
- Chất lượng phụ thuộc agent; chưa đo usage/chọn model tự động cho các bước này (dùng `--model` nếu cần).

### Ý tưởng nâng cấp khác
- **Impact analysis:** từ spec chỉ ra file, màn hình, test bị ảnh hưởng.
- **Sinh test E2E Playwright** (script giữ lại được) từ System Map và acceptance criteria để chạy regression.
- **Drift check định kỳ:** so sánh mockup của BA/Figma với screenshot UI thật, và cập nhật System Map khi code đổi.
- **Đăng spec lên Azure DevOps** thành User Story, rồi dùng `fix/verify/review/post` hiện có cho phần triển khai.
- **Tài liệu tự động:** hướng dẫn sử dụng/release notes từ System Map + `git diff`.
- **Dashboard usage/chi phí** cho các bước mới.

## 7. Tài liệu cấu trúc repo và phân rã work item (đã triển khai)

Hai lệnh CLI chạy trong repo ứng dụng:

1. `azdo-wi structure`: tạo `docs/project-structure/` với inventory file và tài liệu Markdown về kiến trúc, backend modules, frontend routes/components/state, API, dữ liệu, cấu hình, test, dependencies cùng các template tái sử dụng. Agent cần dẫn nguồn theo path/symbol và ghi rõ coverage/gaps.
2. `azdo-wi decompose <url|id>`: xuất work item và attachment, đọc toàn bộ Markdown trong project structure rồi tạo bản nháp `tasks.json`, `tasks.md`, `source-review.md` trong `.workitems/<id>/decomposition/`.
3. Sau khi người dùng duyệt và đổi `"status"` thành `"Approved"`, chạy `azdo-wi decompose <url|id> --parent <story-id> --create` để tạo Azure DevOps Tasks dưới Story, kế thừa Area/Iteration, tạo dependency links và link về work item nguồn. Đây là thao tác ghi duy nhất của luồng mới; yêu cầu Work Items Read & Write, cùng project, và parent phải là Story/PBI/Requirement.

Lệnh `structure` loại bỏ build/dependency folders, file config nhạy cảm theo tên và file trên 1 MB khỏi semantic scan; inventory ghi rõ file bỏ qua. Các bước này không chạy code/script, và agent chỉ được cấp công cụ đọc/ghi vào output phù hợp (không có shell); vẫn cần tuân thủ chính sách công ty khi gửi code, nội dung work item và attachment tới agent bên ngoài. Attachment agent không đọc được phải được báo rõ, không được xem như đã phân tích.
