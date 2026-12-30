# Changelog

Mỗi phiên bản (`Version` trong [Directory.Build.props](Directory.Build.props)) có một mục ở đây, mới nhất ở trên cùng.

**Quy ước khi thay đổi code:**

- Luôn nâng `Version` trước khi `dotnet pack`. Không dùng lại số đã đóng gói, vì `dotnet tool update` sẽ giữ nguyên bản cũ.
- Thêm mục `## <version> - <yyyy-MM-dd>` trong cùng commit với thay đổi.
- Ghi theo nhóm **Thêm mới / Thay đổi / Sửa lỗi**, kèm **Cần lưu ý** nếu người dùng phải làm gì đó sau khi cập nhật.
- Viết theo góc nhìn người dùng: lệnh hay tool nào khác đi, không liệt kê từng file.

## 1.9.0-preview.25 - 2026-12-29

MCP có log và trả về lỗi thật thay vì `An error occurred invoking '<tool>'`.

**Cần lưu ý:**

- Tắt server `azdo-workitems` trong IDE trước khi chạy `dotnet tool update`, rồi bật lại.
- Khi gọi tool bằng số id mà chưa đặt `AZDO_ORG_URL`, hãy dùng URL đầy đủ của work item.

**Thêm mới:**

- Log mọi lần gọi tool MCP (tham số, thời gian, stack trace) tại `%LOCALAPPDATA%\AzdoTool\logs\mcp-<yyyyMMdd>.log`, giữ 14 ngày. Đổi thư mục bằng `AZDO_MCP_LOG_DIR`.

**Sửa lỗi:**

- `preview_review_post` và các tool khác không còn lỗi mà không kèm chi tiết.

## 1.9.0-preview.24 - 2026-12-29

Kiro và các IDE khác chỉ cần cấu hình Playwright MCP một lần cho mỗi repo.

**Cần lưu ý:**

- Tắt server `azdo-workitems` trong IDE trước khi chạy `dotnet tool update`, rồi bật lại.
- Trỏ `--config` của `azdo-playwright` tới `<repo>\.workitems\browser\playwright.config.json`. Với repo mới, gọi `get_browser_setup` trước để sinh file, nếu không server sẽ báo `Connection Failed`.
- File config đã có sẽ không bị ghi đè. Muốn đổi `headless` thì xóa file rồi gọi lại tool.
- `1.9.0-preview.23` bị trùng số giữa hai lần build, đừng dùng bản này.

**Thay đổi:**

- Verify và discovery qua MCP dùng chung một file config Playwright cố định cho mỗi repo. CLI vẫn tạo config riêng cho từng run như trước.
- `get_browser_setup` luôn trả về đường dẫn cố định, không còn bắt buộc `id`.
- Khi hoàn tất verify qua MCP, video được chuyển vào `evidence\videos` của run.

**Thêm mới:**

- CLI `verify` in bảng thời gian từng giai đoạn và lưu `timings.json` trong thư mục run.

## 1.9.0-preview.22 - 2026-12-28

**Thêm mới:**

- Tool MCP `get_browser_setup`: trả về cấu hình Playwright MCP cho Kiro, VS Code hoặc IDE khác.
- Tool MCP `check_project`: kiểm tra `structure`, `terms`, `flows`, `touched` mà không cần AI.
- Tool MCP `create_decomposition_tasks`: tạo Task trên Azure DevOps từ plan đã `Approved`. Tool này ghi lên Azure DevOps.
- Cảnh báo khi một bước qua MCP sửa file ngoài phạm vi cho phép.

## 1.9.0-preview.21 - 2026-12-28

Flow qua MCP phủ gần hết các lệnh AI của CLI. Agent của IDE làm phần AI, còn tool chuẩn bị prompt và kiểm tra kết quả như CLI.

**Thêm mới:**

- `prepare_step` / `complete_step` hỗ trợ thêm `verify`, `repair`, `structure`, `suggest-fix`, `decompose`, `walkthrough`, `explore`, `spec`, `design`, `build`.
- Tool MCP `next_step`: điều phối flow nhiều bước, tương tự `azdo-wi run`.

## 1.9.0-preview.18 - 2026-12-24

**Thêm mới:**

- Tool MCP `prepare_step` / `complete_step` cho `suggest-implement`, `suggest-revise`, `implement`, để dùng được trong Kiro và VS Code.

## 1.9.0-preview.17 - 2026-12-18

**Thay đổi:**

- Implementation plan đóng vai trò "hợp đồng": có danh sách file sẽ sửa và checklist nghiệm thu, cảnh báo khi code sửa ngoài plan.
- Prompt `fix` và `repair` gọn hơn.

## 1.9.0-preview.16 - 2026-12-18

**Thêm mới:**

- `structure --check`: báo các đường dẫn trong tài liệu cấu trúc không còn tồn tại.
- Tùy chọn `--all-docs`.

**Thay đổi:**

- Mặc định chỉ nạp các tài liệu cấu trúc liên quan tới work item.

## 1.9.0-preview.15 - 2026-12-18

**Thêm mới:**

- Thuật ngữ nghiệp vụ và business flow: `terms list|check`, `flows list|show|check|touched`.

## 1.9.0-preview.14 - 2026-12-18

**Thêm mới:**

- `walkthrough`: giải thích toàn bộ thay đổi code để review.
- Copilot Fusion (`--model fusion`, `--fusion-tier`), là mặc định khi dùng agent Copilot.

**Thay đổi:**

- Lệnh `fix` đổi tên thành `implement` (`fix` vẫn dùng được như alias).

## 1.9.0-preview.6 - 2026-12-07

**Thêm mới:**

- `structure`, `decompose` (kèm `--create --parent`), `suggest-fix`.
- `suggest-implement`, `suggest-revise`: plan phải được người dùng đổi sang `Status: Approved`.
- Flow cho ý tưởng chưa có requirement: `explore`, `spec`, `design`, `build`.

## 1.8.0 - 2026-11-27

**Thêm mới:**

- Nén video bằng chứng khi đăng review lên work item.

## 1.7.0 - 2026-11-25

Bản đầu tiên trong repo.

- CLI `azdo-wi`: `get`, `mine`, `fix`, `verify`, `review`, `post`, `run`, `usage`, `login`.
- MCP server `azdo-wi-mcp`: đọc work item, tạo review package, xem trước và đăng review.
