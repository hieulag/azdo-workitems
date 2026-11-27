# Hướng dẫn sử dụng AzdoWorkItemTool

Tool lấy work item (task/bug/story) từ Azure DevOps về dạng file Markdown để đưa cho AI xử lý, khỏi phải copy description thủ công. Tool chỉ đọc, không sửa gì trên DevOps.

Có hai cách dùng:

| Cách | Lệnh | Dùng khi |
| --- | --- | --- |
| CLI | `azdo-wi` | Tự chạy trong terminal, rồi đưa file `.md` cho AI |
| MCP | `azdo-wi-mcp` | Để Copilot tự gọi tool khi bạn dán URL task |

## 1. Cài đặt (đã cài trên máy này)

Kiểm tra:

```powershell
dotnet tool list -g
```

Phải thấy `azdo.workitems.cli` và `azdo.workitems.mcp`. Nếu cần cài lại hoặc cập nhật sau khi sửa code:

```powershell
cd D:\Datatyk\AzdoWorkItemTool
dotnet pack -c Release -o nupkg
dotnet tool update -g Azdo.WorkItems.Cli --add-source .\nupkg
dotnet tool update -g Azdo.WorkItems.Mcp --add-source .\nupkg
```

Gỡ: `dotnet tool uninstall -g Azdo.WorkItems.Cli` (và `Azdo.WorkItems.Mcp`).

## 2. Xác thực

Chọn một trong hai cách. Tool tự thử theo thứ tự này.

1. **Biến môi trường `AZDO_PAT`** (nếu có thì dùng cái này trước).
   - Azure DevOps → User settings → Personal access tokens → New Token.
   - Chỉ chọn scope **Work Items → Read**.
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

## 4. Dùng qua MCP (Copilot tự gọi)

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

Sau đó mở Copilot Chat ở chế độ Agent, bật tool `azdo-workitems` (biểu tượng công cụ), và khởi động server nếu VS Code hỏi.

### Cách nói với Copilot

- "Đọc task https://bitank.visualstudio.com/.../?workitem=3375 và phân tích nguyên nhân lỗi."
- "Liệt kê task đang gán cho tôi."
- "Lấy task 3375 rồi sửa theo mô tả."

Ví dụ cho cả luồng trong Copilot Chat (chế độ **Agent**, mở đúng repo đích):

> Dùng `get_work_item` lấy task `<URL task>`, sửa theo acceptance criteria và chạy build/test. Ghi nguyên nhân và thay đổi vào `.workitems/<id>/summary.md`. Gọi `prepare_review_run` để lấy thư mục lưu bằng chứng và hướng dẫn dựng dữ liệu. Với `AIAdmin`, khởi động app bằng `dotnet run --project .\AI.Web --launch-profile https` và chờ `https://localhost:8009` phản hồi. Nếu có Playwright MCP được phê duyệt, làm theo hướng dẫn dựng dữ liệu của tool trước khi test. Ghi báo cáo, rồi gọi `build_review_package` và `preview_review_post` với đúng Run ID. Cho tôi xem trước, không tự đăng hoặc xóa file.

MCP cung cấp các tool sau; agent trong chat tự điều phối các bước, không có tool `run` riêng:

- `get_work_item(urlOrId, outputDir?)`: lấy task, trả về Markdown và lưu file.
- `list_my_work_items(project?, orgUrl?)`: liệt kê task của bạn. Cần `AZDO_ORG_URL` hoặc truyền `orgUrl`.
- `prepare_review_run(id, repoDir?, allowDevData?)`: tạo thư mục và trả hướng dẫn dựng dữ liệu. Chỉ truyền `allowDevData: true` khi người dùng cho phép chỉnh dữ liệu dev dùng chung trong lượt này.
- `build_review_package(id, repoDir?, runId?)`: tạo review local từ giải thích, báo cáo test, bằng chứng và diff.
- `preview_review_post(urlOrId, runId, repoDir?)`: xem trước comment và danh sách đính kèm.
- `post_review_to_work_item(urlOrId, runId, repoDir?, cleanLocal?)`: chỉ dùng sau khi bạn duyệt; chỉ bật `cleanLocal` nếu bạn muốn dọn file.

Lưu ý: file `.workitems` sẽ được lưu theo thư mục làm việc của MCP server, thường là thư mục workspace đang mở.

## 4b. Luồng đầy đủ: get → fix → verify → review → post

Chạy các lệnh này trong thư mục gốc của repo cần sửa (hoặc dùng `--repo`). Mọi thứ nằm trong `.workitems\<id>\`.

| Lệnh | Việc làm |
| --- | --- |
| `azdo-wi get <url>` | Lấy task về `.workitems\<id>.md` |
| `azdo-wi fix <url>` | `get` rồi gọi AI agent sửa code, build, chạy test; agent ghi `summary.md` (nguyên nhân, thay đổi, cách test) |
| `azdo-wi verify <url> --app-url https://localhost:5001 [--start "dotnet run"]` | Agent build/chạy app, mở Edge test đúng chức năng, quay video và chụp ảnh vào `evidence\`, ghi `test-report.md` |
| `azdo-wi review <url>` | Tạo `review.md`: giải thích + báo cáo test + evidence + `git diff` |
| `azdo-wi post <url> --preview` | Xem trước comment và danh sách file sẽ đính kèm, không ghi lên Azure DevOps |
| `azdo-wi post <url> [--run-id <id>] [--clean-local]` | Đăng kết quả của một lượt và tùy chọn dọn file đã đính kèm |
| `azdo-wi run <url> --app-url ... [--post]` | Chạy cả 4 bước trên một lệnh, `--post` để đẩy kết quả lên work item |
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

Từ CLI 1.6.0 (cần .NET 10), `fix`, `verify` và `run` mặc định tự lấy danh sách model của tài khoản Copilot CLI đang đăng nhập. Không cần đặt biến môi trường hoặc truyền `--model auto --assess`.

```powershell
azdo-wi run "<url task>" --app-url https://localhost:8009 --start "dotnet run --project .\AI.Web --launch-profile https"
```

CLI ưu tiên mức giá Copilot công bố cho Economy; Standard ưu tiên model có hỗ trợ reasoning hoặc context rộng hơn nếu tìm được ứng viên phù hợp. Đây là cách xếp hạng ước tính, không đảm bảo model rẻ nhất cho mọi lượt chạy. Task ngắn, chưa rõ tiêu chí kiểm thử và không có dấu hiệu rủi ro có thể dùng **một lượt đánh giá AI cho cả lệnh** nếu hai mức khác nhau. Bước đánh giá chỉ gửi các tín hiệu phân loại, không gửi nguyên văn ticket, code hay log. Nếu đánh giá lỗi, CLI dùng quy tắc local; `azdo-wi usage <id>` tính riêng bước `assess` vào tổng.

Dùng `--no-assess` để vẫn tự chọn model nhưng không gọi AI đánh giá, `--model <id>` để chọn một model cho cả hai bước, hoặc `--model default` để dùng mặc định của Copilot và bỏ qua tra cứu. `AZDO_MODEL_ECONOMY` và `AZDO_MODEL_STANDARD` chỉ còn là tùy chọn ghi đè; model ghi đè phải có trong danh sách tài khoản. Nếu không lấy được danh sách hoặc thiếu thông tin giá để so sánh, CLI báo lỗi thay vì tự đoán giá. Lệnh cũ `--model auto --assess` vẫn chạy được.

### Thống kê token theo task

Với agent mặc định `copilot`, CLI lưu thống kê thực tế do Copilot CLI trả về cho mỗi bước `fix` và `verify`. `run` gộp hai bước vào cùng một lượt; chạy lại tạo lượt mới. `get`, `review` và `post` không gọi model.

```powershell
azdo-wi usage 3375
azdo-wi usage 3375 --json
```

Kết quả gồm từng bước, từng lượt và tổng phần đã đo của task trong repo hiện tại. Từng bước ghi model được yêu cầu, lý do chọn và model thực tế do Copilot CLI báo cáo. Tổng token = input + output; cache read/write và reasoning được hiển thị riêng, không cộng lại. AI credits là số riêng. File gốc ở `.workitems\<id>\usage\`. Bước không có số liệu được báo là thiếu, không tính thành 0. Có thể thêm `--repo` khi chạy từ thư mục khác.

Cần Copilot CLI có `--usage-output-file`. Với bản cũ, cập nhật Copilot CLI hoặc dùng `--no-usage` cho `fix`, `verify` và `run`. Không tự nhập số liệu lịch sử, phiên Copilot Chat qua MCP, Claude hoặc agent tùy chỉnh.

## 5. Checklist test thử

Chạy lần lượt:

1. `azdo-wi get "<URL task của bạn>"` → thấy `Saved:` và Markdown có Description/Repro Steps.
2. Mở `.workitems\<id>.md` → kiểm tra ảnh hiển thị (trong VS Code bấm `Ctrl+Shift+V` để xem preview).
3. Thử task có comment, có task cha/con → mục `Comments` và `Related work items` xuất hiện.
4. `azdo-wi mine --org ... --project ...` → ra danh sách.
5. Thử MCP: hỏi Copilot "đọc task <URL>" và xem nó có gọi `get_work_item` không.
6. Thử lỗi: đặt `AZDO_PAT` sai (`$env:AZDO_PAT="x"`) → phải ra thông báo credential invalid, không bị treo.

## 6. Xử lý sự cố

| Triệu chứng | Cách xử lý |
| --- | --- |
| `non-JSON response` / `401` | PAT sai/hết hạn hoặc phiên `az login` hết; đăng nhập lại |
| `403` | PAT thiếu quyền Work Items (Read) |
| `404` | Sai id hoặc tài khoản không có quyền vào project |
| `Organization unknown` | Dán URL đầy đủ, hoặc thêm `--org`, hoặc đặt `AZDO_ORG_URL` |
| `az` không tìm thấy | Cài Azure CLI, hoặc dùng `AZDO_PAT` |
| `No authentication information found` ngay sau `== verify ==` hoặc `== fix ==` | Copilot CLI chưa xác thực GitHub. Mở `copilot`, nhập `/login`, rồi chạy lại lệnh `azdo-wi` từ repo đích. Không cần chạy lại `azdo-wi login` để sửa lỗi này. |
| `could not be converted to System.DateTimeOffset. Path: $.timestamp` ngay sau `== fix ==` hoặc `== verify ==` | Có thể bản GitHub Copilot CLI đang chạy không tương thích với SDK dùng để lấy danh sách model. Trong CMD, chạy `where copilot` và `copilot --version`; bản 1.0.115 đã được kiểm tra với `azdo-wi` 1.7.0. Cập nhật GitHub Copilot CLI, mở terminal mới và kiểm tra lại phiên bản. Có thể dùng `--model default` để bỏ qua bước lấy danh sách model; cờ này cũng tắt đánh giá AI. |
| Copilot không thấy tool MCP | Kiểm tra `azdo-wi-mcp` chạy được trong terminal mới, rồi khởi động lại server MCP trong VS Code |
| Ảnh không hiện | Mở file `.md` đúng vị trí, ảnh nằm trong thư mục cùng tên id cạnh file `.md` |

## 7. Giới hạn hiện tại

- Chỉ hỗ trợ Azure DevOps Services (`dev.azure.com`, `*.visualstudio.com`), chưa hỗ trợ Azure DevOps Server on-prem.
- Chưa lấy branch/PR liên kết.
- `mine` đang liệt kê tất cả task đang mở của bạn, chưa lọc theo sprint hiện tại.
