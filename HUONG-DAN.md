# Hướng dẫn sử dụng AzdoWorkItemTool

Tool lấy work item (task/bug/story) từ Azure DevOps về dạng file Markdown để đưa cho AI xử lý, khỏi phải copy description thủ công. Các lệnh đọc không ghi lên DevOps; chỉ `post` hoặc `decompose --create` với plan đã duyệt mới tạo nội dung trên DevOps.

Có hai cách dùng:

| Cách | Lệnh | Dùng khi |
| --- | --- | --- |
| CLI | `azdo-wi` | Tự chạy trong terminal, rồi đưa file `.md` cho AI |
| MCP | `azdo-wi-mcp` | Để Kiro, Copilot hoặc agent MCP khác gọi tool trong workspace |

## Mục lục

1. [Cài đặt và cập nhật](#1-cài-đặt-và-cập-nhật)
2. [Xác thực Azure DevOps](#2-xác-thực-azure-devops)
3. [Dùng CLI](#3-dùng-cli)
4. [Dùng MCP trong VS Code hoặc Kiro](#4-dùng-mcp-trong-vs-code-hoặc-kiro)
5. [Prompt cookbook: Kiro qua MCP](#5-prompt-cookbook-kiro-via-mcp)
6. [Flow đầy đủ bằng CLI](#6-flow-đầy-đủ-bằng-cli-get-implement-verify-review-post)
7. [Checklist và xử lý sự cố](#7-checklist-và-xử-lý-sự-cố)
8. [Giới hạn hiện tại](#8-giới-hạn-hiện-tại)

## 1. Cài đặt và cập nhật

Các lệnh sau chạy từ thư mục gốc của repository AzdoWorkItemTool. Máy mới cần .NET SDK phù hợp
với target framework của project; dùng agent CLI (Copilot/Claude) chỉ khi chạy các luồng CLI cần agent.

Kiểm tra:

```powershell
dotnet tool list -g
```

Phải thấy `azdo.workitems.cli` và `azdo.workitems.mcp`. Cài lần đầu hoặc cập nhật:

```powershell
cd D:\Datatyk\AzdoWorkItemTool
dotnet pack -c Release -o nupkg

# Cài lần đầu
dotnet tool install -g Azdo.WorkItems.Cli --add-source .\nupkg --prerelease
dotnet tool install -g Azdo.WorkItems.Mcp --add-source .\nupkg --prerelease

# Cập nhật khi đã cài (bản preview cần --prerelease)
dotnet tool update -g Azdo.WorkItems.Cli --add-source .\nupkg --prerelease
dotnet tool update -g Azdo.WorkItems.Mcp --add-source .\nupkg --prerelease

azdo-wi          # in hướng dẫn nếu cài thành công
azdo-wi-mcp      # khởi động MCP server; Ctrl+C để dừng kiểm tra
```

Nếu `azdo-wi` không nhận ra, mở terminal mới để nhận `%USERPROFILE%\.dotnet\tools` trong PATH. Muốn cài đúng một bản, thêm `--version <số-phiên-bản>` (số phiên bản lấy trong `Directory.Build.props`). Nếu `dotnet pack` bị lỗi vì đã có file cũ, tăng `<Version>` trong `Directory.Build.props` rồi pack lại. Chỉ cài được bản đã được pack ra `nupkg`.

Gỡ tool khi không còn dùng:

```powershell
dotnet tool uninstall -g Azdo.WorkItems.Cli
dotnet tool uninstall -g Azdo.WorkItems.Mcp
```

## 2. Xác thực

Chọn một trong hai cách. Tool tự thử theo thứ tự này.

1. **Biến môi trường `AZDO_PAT`** (nếu có thì dùng cái này trước).
   - Azure DevOps → User settings → Personal access tokens → New Token.
   - Chọn scope **Work Items → Read**. Chỉ cấp thêm **Write** nếu bạn cần `post` hoặc tạo Task bằng `decompose --create`.
   - Đặt biến cho user của bạn, không ghi vào file trong repo:

     ```powershell
     setx AZDO_PAT "<token>"
     ```

     Mở lại terminal (và VS Code) để biến có hiệu lực.
2. **Azure CLI**: chạy `az login` bằng tài khoản công ty. Không cần PAT. Hiện máy bạn đang dùng cách này và đã chạy được.

Nếu gặp lỗi 401 hoặc "credential is invalid or expired": PAT hết hạn hoặc `az login` đã hết phiên, hãy đăng nhập lại.

Tùy chọn: đặt `AZDO_ORG_URL` (ví dụ `https://bitank.visualstudio.com`) nếu muốn dùng `azdo-wi get <số id>` hoặc `azdo-wi mine` mà không phải gõ `--org` mỗi lần.

```powershell
setx AZDO_ORG_URL "https://bitank.visualstudio.com"
```

## 3. Dùng CLI

### Lấy một task

Dán URL bất kỳ chứa task (taskboard, board, trang `_workitems/edit/...`):

```powershell
azdo-wi get "https://bitank.visualstudio.com/HYPER%20AI/_sprints/taskboard/HYPER%20AI/HYPER%20AI/2026W47?workitem=3375"
```

Hoặc dùng số id (cần `AZDO_ORG_URL` hoặc `--org`):

```powershell
azdo-wi get 3375 --org https://bitank.visualstudio.com
```

Kết quả:

- File `.workitems\3375.md` trong thư mục đang đứng.
- Ảnh và file đính kèm nằm ở `.workitems\3375\`. Markdown đã trỏ tới các file ảnh này.
- Nội dung Markdown cũng được in ra màn hình.

Tùy chọn:

| Tùy chọn | Ý nghĩa |
| --- | --- |
| `--out <thư mục>` | Nơi lưu (mặc định `.workitems`) |
| `--org <url>` | Organization, khi dùng số id |
| `--quiet` | Chỉ lưu file, không in nội dung |

Mẹo: chạy lệnh trong thư mục gốc của repo bạn đang làm, rồi nhờ AI đọc `.workitems\<id>.md`. Thư mục `.workitems` nên được thêm vào `.gitignore` của repo đó.

Lưu ý: trong PowerShell, dòng `Saved: ...` có thể hiện kèm chữ `NativeCommandError`. Đó chỉ là cách PowerShell hiển thị stderr, không phải lỗi.

### Xem task đang gán cho mình

```powershell
azdo-wi mine --org https://bitank.visualstudio.com --project "HYPER AI"
```

Danh sách gồm id, loại, trạng thái, tiêu đề và iteration của các task chưa Closed/Done/Removed, rồi bạn lấy id để chạy `azdo-wi get`.

### Tạo tài liệu cấu trúc source code

Chạy lệnh trong repo của ứng dụng cần phân tích. Agent sẽ đọc source, test, file cấu hình và inventory để tạo tài liệu Markdown liên kết lẫn nhau:

```powershell
azdo-wi structure
```

Mặc định tài liệu ở `docs\project-structure\`:

- `README.md`: trang mục lục và tóm tắt hệ thống.
- `architecture.md`: thành phần, ranh giới module và luồng dữ liệu/request.
- `backend\overview.md`, `backend\modules\`: backend và từng module/project.
- `frontend\overview.md`, `frontend\routes.md`, `frontend\components.md`, `frontend\state-data.md`.
- `api-contracts.md`, `data-model.md`, `config-deployment.md`, `tests.md`, `dependencies.md`.
- `file-inventory.md`, `inventory.json`: danh sách file được đưa vào phân tích và file bị loại.
- `templates\`: mẫu tái sử dụng cho module backend, endpoint, màn hình và entity dữ liệu.

Ví dụ chọn repo/output khác:

```powershell
azdo-wi structure --repo D:\src\MyApp --out docs\project-structure
```

Nếu output đã có tài liệu, lệnh dừng để tránh ghi đè. Chỉ thêm `--force` khi muốn tạo lại các trang mẫu chuẩn; các trang module bổ sung vẫn được giữ lại. Với output tùy chỉnh, truyền cùng đường dẫn khi phân rã task bằng `--structure-dir`.

Inventory bỏ qua thư mục build/dependency, file có tên thường chứa secret như `.env`, `appsettings.json`, `appsettings.Development.json`, `local.settings.json`, file generated và file lớn hơn 1 MB. Agent được hướng dẫn không đưa giá trị secret vào tài liệu, nhưng vẫn có thể đọc source/config còn lại; hãy xác nhận chính sách công ty cho phép gửi ngữ cảnh dự án tới agent bạn chọn.

Hai lệnh `structure` và `decompose` chỉ hỗ trợ Copilot CLI hoặc Claude Code. Tool giới hạn agent ở thao tác đọc file và ghi trong thư mục output riêng, không cấp shell/network; không hỗ trợ custom agent cho hai lệnh này vì không thể giới hạn quyền tương đương.

### Tách work item thành các Task con

Trước tiên cần chạy `azdo-wi structure` trong repo đích. Sau đó đưa URL work item tổng quát vào lệnh:

```powershell
azdo-wi decompose "https://dev.azure.com/myorg/MyProject/_workitems/edit/1234"
```

Lượt này chỉ đọc Azure DevOps, tải description/acceptance criteria/repro/comment/attachment về local, đọc tài liệu cấu trúc, rồi đề xuất task. **Chưa tạo work item mới.** Kiểm tra:

- `.workitems\1234\decomposition\tasks.md`: bản xem trước.
- `.workitems\1234\decomposition\source-review.md`: phần nào của requirement, attachment và structure docs đã đọc; ghi rõ file không đọc được hoặc ngữ cảnh còn thiếu.
- `.workitems\1234\decomposition\tasks.json`: dữ liệu chuẩn được dùng khi tạo task. Chỉnh title, description, acceptance criteria, dependencies hoặc affected files ở đây; sau khi xem kỹ đổi `"status": "Draft"` thành `"status": "Approved"`.

Khi đã duyệt, truyền ID Story cha và `--create` để ghi lên Azure DevOps:

```powershell
azdo-wi decompose "https://dev.azure.com/myorg/MyProject/_workitems/edit/1234" --parent 5678 --create
```

Tool tạo Azure DevOps **Task** dưới Story cha (`User Story`, `Product Backlog Item`, `Requirement` hoặc `Story`) và link về work item nguồn để truy vết. Task kế thừa Area/Iteration của Story; dependency trong plan được tạo thành predecessor link thật giữa các Task. Story cha và work item nguồn phải cùng project. Lệnh tạo cần credential có scope **Work Items (Read & Write)**; nếu dùng số ID thay URL thì cần `--org` hoặc `AZDO_ORG_URL`.

Tạo mới chỉ diễn ra khi có đủ cả ba điều kiện: `tasks.json` đã được đổi sang `Approved`, có `--parent <story-id>` hợp lệ, và có cờ `--create`. 

Nếu project bắt buộc thêm field trên Task (lỗi `TF401320: Rule Error for field DEV ... Required`), truyền giá trị bằng `--ba`, `--dev`, `--qc` (email hoặc tên hiển thị) hoặc `--field <FieldReferenceName>=<giá trị>` cho field khác, ví dụ: `azdo-wi decompose 1234 --parent 1234 --create --ba a@x.com --dev b@x.com --qc c@x.com`. Cùng giá trị được áp dụng cho mọi Task tạo ra. Task được gán (`Assigned To`) cho người `--dev` (hoặc người khác bằng `--assign <user>`); nếu không gán, Task sẽ không hiện trên taskboard đang lọc theo người (`System.AssignedTo=...` trong URL sprint). Lệnh tạo không gọi agent sinh lại plan, nên task bạn đã chỉnh vẫn được giữ nguyên. Biên nhận trong `creation-receipt.json` giúp lần chạy lại bỏ qua task Azure DevOps đã xác nhận tạo xong. Nếu mạng ngắt đúng lúc server đã tạo task nhưng CLI chưa nhận được phản hồi, hãy kiểm tra Story trước khi thử lại để tránh trùng.

Agent được phép đọc nội dung work item và attachment theo yêu cầu phân tích. Nếu ảnh/PDF/Office không đọc được, agent phải nêu rõ trong `source-review.md`; đừng coi attachment đó là đã được phân tích. Không gửi dữ liệu dự án/khách hàng tới agent nếu chính sách công ty chưa cho phép.

### Đề xuất hướng fix cho task/bug

```powershell
azdo-wi suggest-fix "https://dev.azure.com/myorg/MyProject/_workitems/edit/1234"
```

Chạy trong repo ứng dụng (nên chạy `azdo-wi structure` trước). Lệnh lấy work item + attachment, đọc các file md structure và code liên quan, rồi ghi **đề xuất chỉ-đọc** vào `.workitems/<id>/suggest-fix/suggestion.md`: hiểu yêu cầu, nguyên nhân gốc (kèm `path:line`), các bước fix, phương án khác, rủi ro, kế hoạch test và câu hỏi mở. Agent chỉ ghi được đúng file đó và không sửa source của bạn. Dùng `--force` để sinh lại, `--structure-dir`, `--repo`, `--lang`, `--agent`, `--model` nếu cần. Muốn tự động implement thì dùng `azdo-wi implement`.

### Dùng Copilot Fusion để tiết kiệm chi phí

```powershell
azdo-wi walkthrough 1234                                   # mặc định đã là Fusion Standard
azdo-wi implement 1234 --fusion-tier high                  # standard | high | max
azdo-wi implement 1234 --model gpt-5                       # muốn model cụ thể thì truyền --model
```

Copilot Fusion là **mặc định** cho `--agent copilot`; truyền `--model <id>` để ghi đè. Tool truyền thẳng `--model fusion --fusion-tier <tier>` cho Copilot CLI, nên cần bản CLI có hỗ trợ Fusion. Khi đã đặt model (kể cả Fusion), tool bỏ qua cơ chế tự route economy/standard; muốn dùng lại thì thêm `--model auto`. Theo tài liệu GitHub, Fusion tự chọn model và cách chạy cho từng prompt (một model, cascade hoặc critique), và đến hết 31/12/2026 gói Copilot trả phí được giảm 30% chi phí model.

### Thuật ngữ nghiệp vụ (terms) và luồng nghiệp vụ (flows)

`azdo-wi structure` còn yêu cầu agent tạo `docs/project-structure/terms.json` (cụm từ trong ticket -> symbol trong code) và
`docs/project-structure/flows/<id>.json` (mỗi file một hành vi nghiệp vụ: entry, logic, event, UI, config, test). Hãy review rồi commit.
Ý tưởng tham khảo từ [rem-graph](https://github.com/HungNguyenThac/rem-graph).

- `implement`, `suggest-fix`, `suggest-implement`/`suggest-revise`, `decompose` tự so khớp nội dung work item với terms/flows
  (không phân biệt hoa thường/dấu, khớp nguyên từ) và đưa cho agent file `domain-context.md` ngắn gọn thay vì để agent tự tìm cả repo.
- `azdo-wi terms list|check` và `azdo-wi flows list|show <id>|check` kiểm tra symbol/file còn tồn tại
  (`missing` trả exit code khác 0; `moved`/`ambiguous` chỉ cảnh báo). Có thể chạy trong CI để phát hiện lệch.
- `azdo-wi flows touched [--base <ref>]` liệt kê các flow bị diff của bạn chạm tới; `review` cũng có mục "Business flows touched".

### Giải thích toàn bộ thay đổi để review: walkthrough

```powershell
azdo-wi walkthrough 1234              # thay đổi so với HEAD, lấy work item #1234 làm ngữ cảnh
azdo-wi walkthrough --base main       # mọi thứ khác main, không cần work item
```

Chạy trong repo sau khi AI đã sửa code. Lệnh gom diff (file đã track + file mới, trừ `.workitems`) rồi để agent ghi `.workitems/<id|local>/walkthrough/walkthrough.md`: bức tranh tổng thể (kèm sơ đồ Mermaid), bảng các file thay đổi, từng nhóm thay đổi với mục đích **trước vs sau** kèm ví dụ cụ thể, class/caller bị ảnh hưởng (trực tiếp và gián tiếp), rủi ro/thay đổi ngoài phạm vi, test coverage, thứ tự nên đọc file và câu hỏi mở. Agent chỉ ghi được trong thư mục đó, không sửa source. Chạy `azdo-wi get 1234` trước nếu muốn so với yêu cầu. Tuỳ chọn: `--base <git-ref>`, `--structure-dir`, `--repo`, `--lang`, `--agent`, `--model`.

### Lên kế hoạch trước, rồi mới run: suggest-implement / suggest-revise

```powershell
azdo-wi suggest-implement 1234     # ghi .workitems/1234/plan/implementation-plan.md (Status: Draft)
# sửa plan, trả lời từng dòng "Answer:" trong Open questions
azdo-wi suggest-revise 1234 --note "Dùng đúng mẫu Tools, bỏ Campaigns"   # tuỳ chọn, chạy lại nhiều lần được
# khi ưng ý, đổi dòng đầu của plan thành: Status: Approved
azdo-wi run 1234 --app-url https://localhost:5001
```

- `suggest-implement` lấy work item một lần, rồi viết plan để bạn duyệt: các bước theo file, ảnh hưởng UI/API, kịch bản test + kiểm tra trên trình duyệt, rủi ro, câu hỏi mở kèm khuyến nghị.
- `suggest-revise` đọc lại phần bạn sửa/trả lời và `--note`, chuyển câu đã trả lời sang Decisions, ghi Changelog, giữ bản cũ ở `plan/history/`. Nó luôn đặt lại dòng đầu thành `Status: Draft`; chỉ bạn mới được duyệt.
- Khi plan là `Status: Approved`, `implement`/`verify`/`run` sẽ làm theo plan, dùng kịch bản test của plan, **bỏ qua bước get** (thêm `--refresh` để lấy lại) và ghi mọi chỗ lệch plan vào summary. Plan còn Draft thì `implement`/`run` bị chặn trừ khi thêm `--no-plan`. Không có plan thì hành vi như cũ.

## 4. Dùng MCP trong VS Code hoặc Kiro

MCP server có thể dùng trong VS Code, Kiro IDE và MCP client tương thích khác. Hai IDE dùng cấu trúc
JSON khác nhau: VS Code dùng `servers`, còn Kiro dùng `mcpServers`.

### Model trong MCP

MCP dùng chính model đang được chọn cho cuộc chat trong IDE. Không cần và không nên truyền model cho
MCP tool. Muốn dùng Auto, model cụ thể hoặc tiết kiệm credit thì chọn ngay trong Kiro/VS Code/Codex
chat UI trước khi gọi tool. Copilot CLI vẫn giữ riêng mặc định Fusion/`--model` của nó.

### Cấu hình VS Code

Tạo `.vscode\mcp.json` trong repo (hoặc dùng lệnh **MCP: Open User Configuration** để dùng cho mọi repo):

```json
{
  "servers": {
    "azdo-workitems": {
      "type": "stdio",
      "command": "azdo-wi-mcp"
    }
  }
}
```

Sau đó mở Copilot Chat ở chế độ Agent, bật server/tool `azdo-workitems`, và khởi động server nếu VS Code hỏi.

### Cấu hình Kiro IDE

Trước tiên cài MCP tool global trên cùng máy với Kiro. Tại thư mục AzdoWorkItemTool:

```powershell
dotnet pack .\src\Azdo.WorkItems.Mcp\Azdo.WorkItems.Mcp.csproj -c Release -o .\nupkg
dotnet tool install -g Azdo.WorkItems.Mcp --add-source .\nupkg --prerelease
```

Nếu đã cài thì dùng `dotnet tool update -g Azdo.WorkItems.Mcp --add-source .\nupkg --prerelease`.
Mở Kiro Command Palette (`Ctrl+Shift+P`), chọn **Kiro: Open workspace MCP config (JSON)** rồi thêm:

```json
{
  "mcpServers": {
    "azdo-workitems": {
      "command": "azdo-wi-mcp",
      "args": [],
      "env": {
        "AZDO_ORG_URL": "https://bitank.visualstudio.com"
      },
      "disabled": false,
      "autoApprove": [],
      "disabledTools": ["post_review_to_work_item", "create_decomposition_tasks"]
    }
  }
}
```

`disabledTools` cố ý khóa tool đăng comment và tạo Task thật lúc bắt đầu. Khi đã preview/duyệt, chỉ
bỏ đúng tool cần dùng khỏi danh sách này rồi kết nối lại MCP. Để ghi cần Azure DevOps
**Work Items Read & Write**; không bật `autoApprove` cho các tool.

Xác thực bằng `az login` hoặc biến môi trường user `AZDO_PAT`. Nếu vừa đặt biến, đóng và mở lại Kiro
để tiến trình MCP nhận biến mới. Không ghi PAT vào JSON, prompt, source control hoặc file trong repo.

Mọi thiết lập khác đặt trong `env` của server, không cần `setx` (VS Code cũng dùng khóa `env`).
Sửa xong thì reconnect server:

| Biến | Ý nghĩa |
| --- | --- |
| `AZDO_ORG_URL` | Organization mặc định, cần khi dùng id trần hoặc `list_my_work_items` |
| `AZDO_MCP_LOG_DIR` | Thư mục log của MCP |
| `AZDO_BROWSER_PROFILE` | Profile trình duyệt dùng khi verify. Chỉ áp dụng lúc file Playwright config được sinh ra |

`env` trong `mcp.json` chỉ áp dụng cho MCP. CLI `azdo-wi` vẫn đọc biến môi trường của máy.

Kiểm tra server trong MCP panel của Kiro. Nếu không khởi động, chạy `azdo-wi-mcp` từ terminal mới để
xác nhận tool có trong PATH, xem MCP Logs và khởi động lại Kiro. Cấu hình MCP local dạng stdio này
dùng cho Kiro IDE/CLI có thể chạy process trên máy đó. Với Kiro Web/Mobile, kiểm tra MCP server
được chạy ở môi trường nào; không mặc định process local trên desktop sẽ khả dụng trong phiên cloud.

Để test giao diện, gọi `get_browser_setup` **một lần cho mỗi repo** với `repoDir` và `ide: kiro`.
Tool trả `mcpServers.azdo-playwright` trỏ vào config cố định:
`<repo>\.workitems\browser\playwright.config.json`. Đường dẫn này không đổi theo task hoặc Run ID.
Merge entry vào MCP workspace config và reconnect một lần; các lần verify sau không sửa JSON. VS Code
dùng `ide: vscode`; IDE khác dùng `ide: generic`. Server không tự sửa config của IDE để tránh ghi đè server sẵn có.

Tool dùng vùng staging ổn định cho video rồi chuyển video của run hiện tại vào đúng thư mục Evidence
khi `complete_step`/`next_step` hoàn tất verify. Với Figma thêm `includeFigma: true` khi cần. Prompt
`verify`, `explore`, `design` nhúng block setup một lần nhưng sẽ không yêu cầu reconnect nếu path đã
được cấu hình.

### Dùng MCP trong Agent Chat

- "Đọc task https://bitank.visualstudio.com/.../?workitem=3375 và phân tích nguyên nhân lỗi."
- "Liệt kê task đang gán cho tôi."
- "Lấy task 3375 rồi sửa theo mô tả."

Trong VS Code hoặc Kiro, mở đúng repo ứng dụng và yêu cầu Agent Chat làm việc. Ví dụ:

> Dùng `get_work_item` lấy task `<URL task>`, sửa theo acceptance criteria và chạy build/test trong repo đang mở. Ghi nguyên nhân và thay đổi vào `.workitems/<id>/summary.md`. Nếu cần browser test, gọi `prepare_review_run` với `repoDir` là đường dẫn tuyệt đối của repo, làm theo hướng dẫn dựng dữ liệu và lưu evidence vào đúng thư mục trả về. Gọi `build_review_package`, sau đó `preview_review_post` với đúng Run ID. Dừng để tôi duyệt; không tự đăng hoặc xóa file.

MCP cung cấp các tool sau; agent trong chat thực hiện từng prompt, còn `next_step` điều phối state:

- `get_work_item(urlOrId, outputDir?)`: lấy task, trả về Markdown và lưu file.
- `list_my_work_items(project?, orgUrl?)`: liệt kê task của bạn. Cần `AZDO_ORG_URL` hoặc truyền `orgUrl`.
- `prepare_step(step, urlOrId, repoDir, ...)`: chuẩn bị bước `suggest-implement`, `suggest-revise`,
  `implement`, `verify` hoặc `repair` và trả đúng prompt của CLI cho agent làm.
- `complete_step(step, id, repoDir)`: kiểm tra kết quả của bước đã chuẩn bị.
- `next_step(urlOrId, repoDir, ...)`: điều phối `implement → verify → repair tối đa một lần →
  reverify → review`; giữ cài đặt từ lần gọi đầu và không đăng comment.
- `get_browser_setup(repoDir, ide, ..., includeFigma?)`: trả entry Playwright MCP dùng config cố định
  theo repo. Các tham số run/discovery cũ được giữ tương thích nhưng không đổi config path.
- `check_project(kind, repoDir, structureDir?, baseRef?)`: chạy check xác định cho structure drift,
  terms, flows hoặc flow bị ảnh hưởng; không gọi AI.
- `prepare_review_run(id, repoDir?, allowDevData?)`: tạo thư mục và trả hướng dẫn dựng dữ liệu. Chỉ truyền `allowDevData: true` khi người dùng cho phép chỉnh dữ liệu dev dùng chung trong lượt này.
- `build_review_package(id, repoDir?, runId?)`: tạo review local từ giải thích, báo cáo test, bằng chứng và diff.
- `preview_review_post(urlOrId, runId, repoDir?)`: xem trước comment và danh sách đính kèm.
- `post_review_to_work_item(urlOrId, runId, repoDir?, cleanLocal?)`: chỉ dùng sau khi bạn duyệt; chỉ bật `cleanLocal` nếu bạn muốn dọn file.
- `create_decomposition_tasks(urlOrId, parentId, repoDir, ...)`: chỉ dùng sau khi người dùng đổi
  decomposition plan thành `Approved`; hỗ trợ `ba`, `dev`, `qc`, `assignee` và receipt retry.

Lưu ý: tool mặc định lưu theo thư mục làm việc của MCP server. Hãy truyền `outputDir`/`repoDir` với
đường dẫn tuyệt đối của repo ứng dụng nếu không chắc MCP server đang chạy từ thư mục nào.

## 5. Prompt cookbook: Kiro via MCP

Các MCP tool dưới đây thay thế một phần thao tác của CLI. Dùng prompt riêng cho tác vụ nhỏ, hoặc
[prompt run đầy đủ](#prompt-run-đầy-đủ-cho-kiro) với `next_step` để Core điều phối chuỗi
`implement → verify → repair (nếu FAIL) → review → preview`.

### `get` — lấy một work item

> Gọi `get_work_item` với URL `<URL work item>` và `outputDir` là `<repo tuyệt đối>\.workitems`.
> Đọc nội dung đã lấy, tóm tắt yêu cầu, acceptance criteria, repro steps, comments và attachment.
> Không sửa code cho đến khi tôi yêu cầu.

### `mine` — liệt kê work item đang assign cho tôi

> Gọi `list_my_work_items` với `project` là `<tên project>` và `orgUrl` là `<organization URL>`.
> Liệt kê id, loại, trạng thái, tiêu đề và iteration. Nếu tôi không chỉ định project, hỏi trước khi
> gọi hoặc dùng organization đã cấu hình; không tự đoán organization.

### `prepare_review_run` — chuẩn bị lượt verify

> Gọi `prepare_review_run` cho work item `<id>`, đặt `repoDir` là `<repo tuyệt đối>`,
> `allowDevData: false`. Trả lại Run ID, report path, Evidence path và toàn bộ hướng dẫn dựng dữ
> liệu. Chưa thực hiện thao tác nào trên dữ liệu dùng chung.

Sau khi cấu hình `azdo-playwright` lần đầu, không gọi lại hay chỉnh Run ID cho từng verify. Khi dùng
`prepare_step verify` hoặc `next_step`, prompt nhắc kiểm tra config cố định; `get_browser_setup` chỉ
cần khi thiết lập repo mới, mất config hoặc đổi IDE.

### `build_review_package` — tạo review local

> Với work item `<id>`, repo `<repo tuyệt đối>` và Run ID `<run-id>`, kiểm tra `summary.md`,
> `test-report.md`, Evidence và git diff. Gọi `build_review_package` với đúng `repoDir` và `runId`.
> Đọc review được tạo, báo rõ các file ngoài plan và vấn đề chưa xác minh. Không đăng.

### `preview_review_post` — xem trước comment

> Gọi `preview_review_post` cho `<URL work item>`, Run ID `<run-id>` và repo `<repo tuyệt đối>`.
> Hiển thị nội dung comment cùng attachment dự định đăng; không upload, không xóa file.

### `structure` — tài liệu cấu trúc repo

Gọi cùng phần chuẩn bị của CLI:

> Gọi `prepare_step` với `step: structure` và `repoDir` là `<repo tuyệt đối>`; không cần `urlOrId`.
> Có thể truyền `outputDir` để đổi thư mục mặc định. Làm đúng prompt trả về rồi gọi `complete_step`
> với `id: 0`.

### `decompose` — đề xuất Task con từ work item

> Gọi `prepare_step` với `step: decompose`, `urlOrId` là URL work item và `repoDir` là
> `<repo tuyệt đối>`. Làm đúng prompt trả về rồi gọi `complete_step`.

`complete_step` kiểm tra `tasks.json`, `source-review.md`, dependencies và trạng thái `Draft`, rồi tạo
`tasks.md`. Sau khi người dùng đổi plan thành `Approved`, mở
`create_decomposition_tasks` và gọi riêng tool này với parent ID; tool kiểm tra plan, project/parent,
ghi receipt để retry an toàn và hỗ trợ `ba`, `dev`, `qc`, `assignee`.

### `suggest-fix` — đề xuất hướng sửa

> Gọi `prepare_step` với `step: suggest-fix`, `urlOrId` là `<URL work item>` và `repoDir` là
> `<repo tuyệt đối>`. Làm đúng prompt chỉ-đọc rồi gọi `complete_step`.

Tool dùng đúng structure-doc selection, attachment index và domain terms/flows của CLI. Agent chỉ được
ghi vào `suggest-fix`; IDE không khóa quyền cứng, nên `complete_step` sẽ cảnh báo file khác bị sửa.

### `suggest-implement` / `suggest-revise` — lập và chỉnh plan

Tool `prepare_step` làm cùng phần chuẩn bị như CLI (tải ticket, chọn structure docs và terms/flows, lập
danh sách attachment, backup plan cũ) và trả về đúng prompt mà CLI dùng. Agent viết plan, rồi
`complete_step` ép plan về `Draft` và cảnh báo nếu có file ngoài plan bị sửa.

> Gọi `prepare_step` với `step` là `suggest-implement`, `urlOrId` là `<URL work item>` và `repoDir` là
> `<repo tuyệt đối>`. Làm đúng hướng dẫn trả về, xong gọi `complete_step` và báo cho tôi mọi cảnh báo.

Để revise plan (sau khi bạn đã trả lời câu hỏi hoặc sửa plan):

> Gọi `prepare_step` với `step` là `suggest-revise`, `urlOrId` là `<URL work item>`, `repoDir` là
> `<repo tuyệt đối>`, `note` là `<ghi chú của tôi>`. Làm đúng hướng dẫn trả về rồi gọi `complete_step`.

Tham số tùy chọn giống CLI: `language`, `force` (ghi đè plan cũ), `refresh` (tải lại ticket khi revise),
`structureDir`, `allDocs`. Plan luôn ở trạng thái `Draft`; chỉ bạn đổi thành `Status: Approved`.

### `implement` — sửa code và kiểm thử tự động

> Gọi `prepare_step` với `step` là `implement`, `urlOrId` là `<URL work item>` và `repoDir` là
> `<repo tuyệt đối>`. Làm đúng hướng dẫn trả về, xong gọi `complete_step` và báo cho tôi mọi cảnh báo.

Như CLI: plan `Approved` được dùng làm hợp đồng, plan `Draft` sẽ chặn (chỉ truyền `noPlan: true` khi bạn
muốn bỏ qua plan). `complete_step` yêu cầu `summary.md` đã được viết và cảnh báo file sửa ngoài
"Files to change".

### `verify` — xác minh bằng browser

> Gọi `prepare_step` với `step: verify`, `urlOrId`, `repoDir`, `appUrl` và `startCommand` nếu có.
> Làm đúng prompt trả về bằng browser MCP đã cấu hình. Xong gọi `complete_step`; báo lại Run ID và
> kết quả `PASS`, `FAIL` hoặc `BLOCKED`.

`prepare_step` tạo Run ID, Playwright config, test-report path và dùng đúng prompt của CLI. Agent
IDE vẫn dùng browser MCP đã kết nối riêng trong IDE. Chỉ đặt `allowDevData: true` khi được phép rõ
ràng trong lượt này.

Report bắt đầu bằng đúng bốn dòng `Result: PASS|FAIL|BLOCKED`, `Summary: ...`, `Not tested: ...`,
`Test data: ...`; nêu rõ kỳ vọng/thực tế, phản hồi API liên quan đã được làm sạch và kết quả cleanup.
Nếu browser test không chạy được, không tự điền PASS.

### `repair` — sửa sau khi verify FAIL

> Chỉ với run có `Result: FAIL`, gọi `prepare_step` với `step: repair`, `urlOrId`, `repoDir` và đúng
> `runId`. Làm đúng prompt trả về, ghi `Repair: FIXED` hoặc `Repair: NO-CODE-CHANGE`, rồi gọi
> `complete_step`.

Tool từ chối `PASS`, `BLOCKED` hoặc report thiếu kết quả. `next_step` chỉ gọi repair tối đa một lần.

### `walkthrough` — giải thích thay đổi code

> Gọi `prepare_step` với `step: walkthrough`, `repoDir`, tùy chọn `urlOrId` và `baseRef` (mặc định
> `HEAD`). Làm đúng prompt trả về rồi gọi `complete_step`.

Không truyền `urlOrId` khi giải thích diff không gắn work item: dùng `id: 0` khi complete và artifact
nằm trong `.workitems/local/walkthrough/`.

### `terms`, `flows`, `usage` và `login`

`terms check`, `flows check/touched` và `structure --check` có thể gọi qua `check_project`, cùng
validator xác định của Core. `usage` vẫn đọc số liệu Copilot CLI, không đo credits Kiro; `login` mở
Edge profile của CLI, không đăng nhập browser MCP của Kiro. Kiro đăng nhập riêng trong browser do
Playwright MCP điều khiển.

### `explore` → `spec` → `design` → `build`

Bốn lệnh discovery giờ dùng cùng `prepare_step` + `complete_step` như CLI. State theo feature nằm dưới
`.features/<feature>/host-steps/`, nên nhiều feature có thể chạy độc lập.

> **Explore:** gọi `prepare_step` với `step: explore`, `repoDir` và `discoveryAppUrl`. Duyệt app
> chỉ-đọc bằng browser MCP, ghi system map rồi gọi `complete_step` với `id: 0`.

> **Spec:** gọi `prepare_step` với `step: spec`, `repoDir`, `idea` và tùy chọn `name`. Sau khi hoàn
> tất requirement, gọi `complete_step` với `id: 0` và `feature` được prompt trả về. Tool ép spec về
> `Status: Draft`.

> **Design:** gọi `prepare_step` với `step: design`, `repoDir`, `feature`; có thể thêm
> `discoveryAppUrl` và `figma`. Tạo `design.md` cùng `wireframe.html` rồi gọi `complete_step` với đúng
> `feature`. Spec phải `Approved` trừ khi chủ repo cho phép `force`.

> **Build:** gọi `prepare_step` với `step: build`, `repoDir`, `feature`. Implement đúng spec đã
> duyệt, chạy test, tạo `summary.md` rồi gọi `complete_step` với đúng `feature`.

Agent IDE vẫn chịu trách nhiệm browser/Figma; Kiro cần kết nối Playwright và Figma MCP riêng nếu dùng.

### `post` — chỉ đăng sau khi người dùng duyệt

Tool `post_review_to_work_item` được khóa mặc định trong cấu hình Kiro ở trên. Sau khi preview và
người dùng đồng ý rõ ràng, mở tool rồi dùng prompt:

> Tôi duyệt đăng preview vừa xem. Gọi `post_review_to_work_item` cho đúng work item, Run ID và repo
> đã preview. Đặt `cleanLocal: false`; không dọn file local trừ khi tôi yêu cầu riêng.

### Prompt `run` đầy đủ cho Kiro

Mở Kiro tại repo ứng dụng, điền các giá trị và dùng đúng prompt này:

> Thực hiện đầy đủ flow cho Azure DevOps work item `<URL>` trong `<repo tuyệt đối>`. Gọi `next_step`
> lần đầu với work item đó, `repoDir`, `appUrl: <URL app>`, `startCommand: <lệnh chạy app>`.
> Làm đúng prompt của mỗi bước rồi gọi lại `next_step` với cùng work item và `repoDir`. Server giữ
> `appUrl`, `startCommand` và các cài đặt từ lần gọi đầu. Không commit/push.
>
> Dừng nếu plan là `Draft` hoặc tool yêu cầu tôi quyết định. Nếu một bước bị `BLOCKED`, không repair
> bằng cách đoán và báo rõ nguyên nhân. Khi flow báo hoàn tất, gọi `preview_review_post` bằng đúng
> Run ID, trình bày review/evidence và dừng để tôi duyệt. Không đăng comment hoặc xóa file.

Task backend-only đã được duyệt cho bỏ browser test: thêm `skipVerify: true` ở lần gọi đầu. Muốn dừng
thay vì repair sau `FAIL`: thêm `noRepair: true`.

`next_step` quyết định state transition bằng code của Core, nhưng agent IDE vẫn thực hiện
code/shell/browser. Với Kiro cần cấu hình browser MCP riêng. Tool không đăng comment.

### Các lệnh CLI chưa có MCP tương đương trực tiếp

| CLI | Qua MCP |
| --- | --- |
| `get`, `mine` | Có tool tương ứng: `get_work_item`, `list_my_work_items`. |
| `suggest-implement`, `suggest-revise`, `implement` | `prepare_step` + `complete_step`: cùng phần chuẩn bị, prompt và bước kiểm tra với CLI. Khác ở chỗ agent của IDE thực hiện nên không bị khóa quyền như CLI. |
| `verify`, `repair` | `prepare_step` + `complete_step` dùng prompt và kiểm tra kết quả của CLI. |
| `run`, `review` | `next_step` giữ state và dùng cùng policy implement/verify/repair/review với CLI. |
| `post` | Có `post_review_to_work_item`; vẫn phải preview và được bạn duyệt trước. |
| `structure`, `decompose`, `suggest-fix`, `walkthrough` | Có qua `prepare_step` + `complete_step`; tạo Task thật dùng `create_decomposition_tasks` sau duyệt. |
| `structure --check`, `terms check`, `flows check/touched` | Có qua `check_project`. |
| `explore`, `spec`, `design`, `build` | Có qua `prepare_step` + `complete_step`, dùng `feature` và state riêng dưới `.features`. |
| `usage`, `login` | MCP dùng credit/model của host IDE và browser login của host; không có số liệu Copilot CLI tương đương. |

### Những khác biệt không thể xóa hoàn toàn

- IDE kiểm soát model, credit và usage. MCP dùng model của cuộc chat hiện tại và
  không thể biết model thực tế hoặc số credit riêng của
  Kiro/Codex/VS Code như Copilot CLI cung cấp qua `--usage-output-file`.
- CLI chạy agent với whitelist tool và thư mục ghi. MCP không khóa được permission model của IDE;
  `complete_step` chỉ kiểm tra output và báo file ngoài scope sau khi agent đã sửa.
- MCP không tự reconnect Playwright/Figma trong IDE. `get_browser_setup` tạo snippet một lần cho repo;
  sau đó không cần reconnect từng Run. Vòng đời MCP server vẫn thuộc host IDE.
- `login` của CLI là Edge profile riêng; trong Kiro dùng đăng nhập MFA của chính browser MCP.

## 6. Flow đầy đủ bằng CLI: get → implement → verify → review → post

Chạy các lệnh này trong thư mục gốc của repo cần sửa (hoặc dùng `--repo`). Mọi thứ nằm trong `.workitems\<id>\`.

| Lệnh | Việc làm |
| --- | --- |
| `azdo-wi get <url>` | Lấy task về `.workitems\<id>.md` |
| `azdo-wi implement <url>` (bí danh cũ: `fix`) | `get` rồi gọi AI agent triển khai/sửa code, build, chạy test; agent ghi `summary.md` (nguyên nhân, thay đổi, cách test) |
| `azdo-wi verify <url> --app-url https://localhost:5001 [--start "dotnet run"]` | Agent build/chạy app, mở Edge test đúng chức năng, kiểm tra response API liên quan (HTTP status và các trường body an toàn, chờ tối đa 30 giây), quay video/chụp ảnh vào `evidence\`, ghi `test-report.md` |
| `azdo-wi review <url>` | Tạo `review.md`: giải thích + báo cáo test + evidence + `git diff` |
| `azdo-wi post <url> --preview` | Xem trước comment và danh sách file sẽ đính kèm, không ghi lên Azure DevOps |
| `azdo-wi post <url> [--run-id <id>] [--clean-local]` | Đăng kết quả của một lượt và tùy chọn dọn file đã đính kèm |
| `azdo-wi repair <url> [--run-id <id>]` | Phân tích vì sao lần verify **FAIL** rồi sửa code (ghi `repair.md`, bổ sung `summary.md`). Từ chối run `BLOCKED`/`PASS`. Sau đó chạy lại `verify` |
| `azdo-wi run <url> --app-url ... [--post] [--skip-verify] [--no-repair]` | Chạy cả 4 bước trên một lệnh, `--post` để đẩy kết quả lên work item. Nếu verify **FAIL** thì tự `repair` rồi verify lại đúng 1 lần (không làm với `BLOCKED` để tiết kiệm credit; `--no-repair` để tắt). `--skip-verify` bỏ bước verify (không cần `--app-url`) cho task chỉ đổi backend, không có giao diện để quay |
| `azdo-wi login --url <url app>` | Đăng nhập một lần (MFA) vào profile Edge dùng cho `verify` |

Tùy chọn: `--agent copilot|claude|"<lệnh khác>"` (mặc định `copilot`, hoặc biến `AZDO_AGENT`), `--model`, `--mode video|screenshot|both`, `--lang` (mặc định Vietnamese), `--headless`, `--repo`.

Yêu cầu: cài agent CLI (GitHub Copilot CLI `copilot` hoặc `claude`), Node.js (cho `npx @playwright/mcp`), Microsoft Edge. Lần đầu chạy `npx -y @playwright/mcp@latest install-browser ffmpeg` để quay được video.

Quy trình khuyến nghị lần đầu với một khách hàng:

1. Nếu dùng agent mặc định, mở `copilot` trong terminal và nhập `/login`. Đăng nhập tài khoản GitHub có quyền dùng Copilot CLI, rồi thoát CLI. Đây là phiên riêng, không phải phiên `az login` hay phiên Edge.
2. `azdo-wi login --url https://app-cua-khach` rồi tự đăng nhập, duyệt MFA trên điện thoại và đóng cửa sổ Edge. Không gửi mật khẩu hoặc mã MFA qua chat.
3. `azdo-wi run "<url task>" --app-url https://localhost:5001 --start "dotnet run"`.
4. Mở `.workitems\<id>\runs\<run-id>\review.md` để kiểm tra diff, rồi chạy `azdo-wi post "<url task>" --preview`. Sau khi duyệt, dùng đúng Run ID được in ra để đăng và dọn file:

   ```powershell
   azdo-wi post "<url task>" --run-id "<run-id>" --clean-local
   ```

   Một comment chứa kết quả `PASS`/`FAIL`/`BLOCKED`, các ảnh `step-N-*` theo thứ tự số (tối đa 6), một video và `test-report.md`. Video từ 59 MB trở lên được nén lại bằng `ffmpeg` (cần có trong `PATH` hoặc đặt biến `AZDO_FFMPEG`) để đính kèm được lên Azure DevOps (giới hạn 60 MB). Bản nén nằm cạnh video gốc; comment ghi chú đã nén, và `--clean-local` xóa cả hai. Nếu không có `ffmpeg` hoặc nén thất bại, video bị bỏ qua, comment ghi rõ điều này và file gốc vẫn nằm lại local. Không đăng `review.md`, diff, log, trace hoặc thống kê token. Trước khi xóa bản local, tool xác nhận từng file theo ID đính kèm trong cùng tổ chức Azure DevOps, cả trên work item lẫn trong comment. Nếu không xác minh được, tool giữ nguyên file local. Chạy lại cùng Run ID dùng biên nhận để tiếp tục hoặc dọn file mà không đăng lại. Không tự nhập ảnh/video từ thư mục cũ của bản trước.

Ghi chú:

- `verify` quay vùng hiển thị của Edge ở 1920×1080 (16:9). Để xem hết nội dung ngoài khung, chọn `--mode both`: ảnh chụp toàn trang, còn bảng có vùng cuộn riêng có thể cần chụp thêm khi cuộn.
- `--start` chạy từ thư mục gốc repo. Nếu app có nhiều launch profile, ghi rõ profile và dùng `--app-url` khớp với nó, ví dụ `--start "dotnet run --project .\AI.Web --launch-profile https"`. Agent kiểm tra URL phản hồi trước khi mở Edge; nếu app không lên, xem lý do `BLOCKED` trong báo cáo.

- Profile đăng nhập lưu ở `%LOCALAPPDATA%\AzdoTool\browser-profile` (đổi bằng biến `AZDO_BROWSER_PROFILE`, nên dùng profile riêng cho từng khách). Không chia sẻ thư mục này.
- Nếu phiên hết hạn giữa chừng, agent sẽ báo cần đăng nhập và chờ tối đa 10 phút: bạn đăng nhập ngay trong cửa sổ Edge đang mở và duyệt MFA.
- `post` ghi lên work item, cần quyền Work Items (Read & Write). `az login` bằng tài khoản công ty là đủ; PAT thì phải cấp thêm quyền Write.
- `run` vẫn tạo `review.md` ngay cả khi bước `verify` thất bại, để bạn xem được lý do.
- Với thao tác có gọi API, `test-report.md` ghi rõ request có được gửi không, response đã về chưa, method/route đã lược bỏ thông tin nhạy cảm, HTTP status và các trường response mong đợi/thực tế. Nếu request không xuất hiện, response chờ quá 30 giây, status/body sai hoặc UI không khớp response, kết quả là `FAIL`; agent không lặp lại thao tác có thể ghi dữ liệu chỉ để thử lại.
- Agent không commit hay push; bạn tự xem diff rồi commit.
- Giữ `.workitems/` trong `.gitignore` của repo đích. `run --post` là lựa chọn đăng ngay, không tự xóa file; dùng luồng xem trước ở trên nếu cần duyệt ảnh/video.

### Dựng dữ liệu trước khi verify

`verify` và `run` ưu tiên **dựng lại đúng trạng thái ban đầu trong ticket**, rồi đọc lại giá trị đã lưu trên UI trước khi thực hiện bước chính. Nếu không dựng được bản gốc, agent thử tối đa một kịch bản tương đương giữ nguyên điều kiện của lỗi. Nếu vẫn không xác nhận được dữ liệu, báo `BLOCKED` thay vì test chức năng khác.

Mặc định không sửa bản ghi dùng chung. Với môi trường dev dùng chung mà bạn cho phép chỉnh rồi hoàn nguyên, chạy:

```powershell
azdo-wi verify "<url task>" --app-url https://localhost:8009 --start "dotnet run --project .\AI.Web --launch-profile https" --allow-dev-data
```

`run` nhận cùng cờ. Agent chỉ thao tác qua UI, ghi giá trị ban đầu và cách phục hồi vào `data-rollback.json` trong thư mục lượt chạy, quay/chụp trạng thái trước và sau, rồi kiểm tra lại việc hoàn nguyên. Nếu phát hiện người khác đã thay đổi cùng dữ liệu hoặc không thể phục hồi an toàn, agent không ghi đè và phải báo dữ liệu còn lại. File phục hồi chỉ lưu local, không đính kèm lên Azure DevOps. CLI trả mã lỗi nếu báo cáo là `FAIL` hoặc `BLOCKED`; `run` vẫn tạo review.

### Chọn model theo độ khó

**Mặc định là Copilot Fusion.** Với `--agent copilot`, mọi lệnh chạy agent đều dùng `--model fusion --fusion-tier standard` trừ khi bạn truyền `--model <id>` (chọn model cụ thể), `--model default` (mặc định của Copilot) hoặc `--model auto` (bộ route economy/standard riêng của tool, mô tả bên dưới). Dùng `--fusion-tier high|max` để tăng mức nỗ lực.

Từ CLI 1.6.0 (cần .NET 10), `implement`, `verify` và `run` khi truyền `--model auto` sẽ tự lấy danh sách model của tài khoản Copilot CLI đang đăng nhập. Không cần đặt biến môi trường hoặc truyền `--assess`.

```powershell
azdo-wi run "<url task>" --app-url https://localhost:8009 --start "dotnet run --project .\AI.Web --launch-profile https"
```

CLI ưu tiên mức giá Copilot công bố cho Economy; Standard ưu tiên model có hỗ trợ reasoning hoặc context rộng hơn nếu tìm được ứng viên phù hợp. Đây là cách xếp hạng ước tính, không đảm bảo model rẻ nhất cho mọi lượt chạy. Task ngắn, chưa rõ tiêu chí kiểm thử và không có dấu hiệu rủi ro có thể dùng **một lượt đánh giá AI cho cả lệnh** nếu hai mức khác nhau. Bước đánh giá chỉ gửi các tín hiệu phân loại, không gửi nguyên văn ticket, code hay log. Nếu đánh giá lỗi, CLI dùng quy tắc local; `azdo-wi usage <id>` tính riêng bước `assess` vào tổng.

Dùng `--no-assess` để vẫn tự chọn model nhưng không gọi AI đánh giá, `--model <id>` để chọn một model cho cả hai bước, hoặc `--model default` để dùng mặc định của Copilot và bỏ qua tra cứu. `AZDO_MODEL_ECONOMY` và `AZDO_MODEL_STANDARD` chỉ còn là tùy chọn ghi đè; model ghi đè phải có trong danh sách tài khoản. Nếu không lấy được danh sách hoặc thiếu thông tin giá để so sánh, CLI báo lỗi thay vì tự đoán giá. Lệnh cũ `--model auto --assess` vẫn chạy được.

### Thống kê token theo task

Với agent mặc định `copilot`, CLI lưu thống kê thực tế do Copilot CLI trả về cho mỗi bước `implement` và `verify`. `run` gộp hai bước vào cùng một lượt; chạy lại tạo lượt mới. `get`, `review` và `post` không gọi model.

```powershell
azdo-wi usage 3375
azdo-wi usage 3375 --json
```

Kết quả gồm từng bước, từng lượt và tổng phần đã đo của task trong repo hiện tại. Từng bước ghi model được yêu cầu, lý do chọn và model thực tế do Copilot CLI báo cáo. Tổng token = input + output; cache read/write và reasoning được hiển thị riêng, không cộng lại. AI credits là số riêng. File gốc ở `.workitems\<id>\usage\`. Bước không có số liệu được báo là thiếu, không tính thành 0. Có thể thêm `--repo` khi chạy từ thư mục khác.

Cần Copilot CLI có `--usage-output-file`. Với bản cũ, cập nhật Copilot CLI hoặc dùng `--no-usage` cho `implement`, `verify` và `run`. Không tự nhập số liệu lịch sử, phiên Copilot Chat qua MCP, Claude hoặc agent tùy chỉnh.

## 7. Checklist và xử lý sự cố

Chạy lần lượt:

1. `azdo-wi get "<URL task của bạn>"` → thấy `Saved:` và Markdown có Description/Repro Steps.
2. Mở `.workitems\<id>.md` → kiểm tra ảnh hiển thị (trong VS Code bấm `Ctrl+Shift+V` để xem preview).
3. Thử task có comment, có task cha/con → mục `Comments` và `Related work items` xuất hiện.
4. `azdo-wi mine --org ... --project ...` → ra danh sách.
5. Thử MCP: hỏi Copilot "đọc task <URL>" và xem nó có gọi `get_work_item` không.
6. Thử lỗi: đặt `AZDO_PAT` sai (`$env:AZDO_PAT="x"`) → phải ra thông báo credential invalid, không bị treo.

| Triệu chứng | Cách xử lý |
| --- | --- |
| `non-JSON response` / `401` | PAT sai/hết hạn hoặc phiên `az login` hết; đăng nhập lại |
| `403` | PAT thiếu quyền Work Items (Read) |
| `404` | Sai id hoặc tài khoản không có quyền vào project |
| `Organization unknown` | Dán URL đầy đủ, hoặc thêm `--org`, hoặc đặt `AZDO_ORG_URL` |
| `az` không tìm thấy | Cài Azure CLI, hoặc dùng `AZDO_PAT` |
| `No authentication information found` ngay sau `== verify ==` hoặc `== fix ==` | Copilot CLI chưa xác thực GitHub. Mở `copilot`, nhập `/login`, rồi chạy lại lệnh `azdo-wi` từ repo đích. Không cần chạy lại `azdo-wi login` để sửa lỗi này. |
| `could not be converted to System.DateTimeOffset. Path: $.timestamp` ngay sau `== fix ==` hoặc `== verify ==` | Có thể bản GitHub Copilot CLI đang chạy không tương thích với SDK dùng để lấy danh sách model. Trong CMD, chạy `where copilot` và `copilot --version`; bản 1.0.115 đã được kiểm tra với `azdo-wi` 1.7.0. Cập nhật GitHub Copilot CLI, mở terminal mới và kiểm tra lại phiên bản. Có thể dùng `--model default` để bỏ qua bước lấy danh sách model; cờ này cũng tắt đánh giá AI. |
| Kiro/VS Code không thấy tool MCP | Kiểm tra `azdo-wi-mcp` chạy được trong terminal mới, kiểm tra đúng khóa `mcpServers` (Kiro) hoặc `servers` (VS Code), xem MCP Logs và khởi động lại IDE |
| Tool MCP báo lỗi | Đọc message trả về, chi tiết nằm ở `%LOCALAPPDATA%\AzdoTool\logs\mcp-<yyyyMMdd>.log` (tham số, thời gian, stack trace; giữ 14 ngày; đổi thư mục bằng `AZDO_MCP_LOG_DIR`) |
| Ảnh không hiện | Mở file `.md` đúng vị trí, ảnh nằm trong thư mục cùng tên id cạnh file `.md` |

## 8. Giới hạn hiện tại

- Chỉ hỗ trợ Azure DevOps Services (`dev.azure.com`, `*.visualstudio.com`), chưa hỗ trợ Azure DevOps Server on-prem.
- Chưa lấy branch/PR liên kết.
- `mine` đang liệt kê tất cả task đang mở của bạn, chưa lọc theo sprint hiện tại.
