# Hợp đồng API quản lý đặt sân theo chi nhánh

Màn hình `/bookings` phục vụ tra cứu lịch đặt sân, trạng thái và doanh thu theo chi nhánh. Phạm vi MVP gồm danh sách, bộ lọc và chi tiết chỉ đọc.

## Quyền truy cập và chọn chi nhánh

| Vai trò | Phạm vi |
| --- | --- |
| `BRANCH_OWNER` | Chi nhánh của bản ghi chủ sở hữu còn hiệu lực |
| `BRANCH_MANAGER` | Chi nhánh có assignment đang hoạt động và chưa bị gỡ |
| `STAFF` | Chi nhánh có assignment đang hoạt động và chưa bị gỡ |

List và detail dùng `booking.view` và lấy ID người dùng từ JWT đã xác thực. Truy vấn PostgreSQL phải kiểm tra quyền của vai trò tương ứng với chính chi nhánh đích, đồng thời kiểm tra trạng thái active và soft delete của người dùng, vai trò, chi nhánh và bản ghi chủ sở hữu khi áp dụng. Vai trò toàn cục riêng lẻ không cấp phạm vi chi nhánh. SQL trong `notification.branch_recipients` là mẫu cho điều kiện sở hữu và assignment. Với màn hình này, quyền của `BRANCH_OWNER` phải đi qua quan hệ sở hữu.

Frontend dùng `useMyBranches` để gọi `GET /api/branches/my-branches`, giữ quyền `branch.view` và envelope hiện có với `data: [{ id, ownerId, name }]`. Backend cần thu hẹp fallback vai trò toàn cục của lookup sau khi rà soát các caller hiện có. Kiểm tra grant `booking.view` và `branch.view` cho cả ba vai trò trước khi thêm seed RBAC.

Giữ `branchId` hợp lệ đã chọn trên URL. Khi URL chưa có chi nhánh, chọn chi nhánh đầu tiên từ danh sách được phép. Hiển thị trạng thái chưa có chi nhánh nếu danh sách rỗng. Với deep link ngoài phạm vi, hiển thị lỗi quyền và cho phép chọn chi nhánh hợp lệ. Mỗi lần đổi chi nhánh hoặc bộ lọc, về trang 1. Query key chứa chi nhánh và toàn bộ tham số danh sách. MVP yêu cầu chọn đúng một chi nhánh.

## Danh sách và chi tiết

| Phương thức | Route | Phản hồi thành công |
| --- | --- | --- |
| GET | `/api/branches/{branchId}/bookings` | `ApiResponse` với `data` là danh sách phân trang và tổng hợp |
| GET | `/api/branches/{branchId}/bookings/{bookingId}` | `ApiResponse` với `data` là dòng booking và toàn bộ slot của booking đó |

| Tham số list | Quy tắc |
| --- | --- |
| `branchId` | UUID khác rỗng, lấy từ path |
| `period` | `day`, `week`, `month`. Mặc định `day` |
| `date` | Ngày tham chiếu `YYYY-MM-DD`. Mặc định là ngày hiện tại ở `Asia/Ho_Chi_Minh` |
| `page`, `pageSize` | Số nguyên, mặc định 1 và 20. `page >= 1`, `pageSize` từ 1 đến 100 |
| `status` | Một mã từ `BookingStatuses`, so khớp sau khi chuẩn hóa. Ví dụ `CONFIRMED`, `PENDING_PAYMENT`, `REFUNDED` |
| `paymentMethod` | `CASH`, `BANK_TRANSFER`, `MOMO` hoặc `SEPAY`. Chuẩn hóa cả giá trị lưu cũ `BankTransfer` khi lọc và trả dữ liệu |
| `search` | Chuỗi đã trim, tối đa 200 ký tự. Tìm chuỗi con theo mã booking, tên hiển thị khách hoặc tên sân trong các slot thuộc kỳ lọc |
| `sort` | `playDateDesc` mặc định hoặc `playDateAsc`. Chọn cột và hướng từ whitelist cố định |

Danh sách lọc theo `booking.booking_details.booking_date` kiểu PostgreSQL `date`. Dùng khoảng `[fromInclusive, toExclusive)`, từ ngày tham chiếu đến ngày kế tiếp, từ thứ Hai đến thứ Hai kế tiếp, hoặc từ ngày đầu tháng đến ngày đầu tháng kế tiếp. Nút trước, kỳ hiện tại và sau di chuyển theo đơn vị của kỳ. Nếu chuyển biên sang timestamp, diễn giải nửa đêm theo `Asia/Ho_Chi_Minh` rồi chuyển sang UTC.

Mỗi dòng và mỗi đơn vị phân trang là một booking. Booking xuất hiện khi có slot trong kỳ. List trả các slot trong kỳ, detail trả toàn bộ slot. Sort theo ngày và giờ của slot muộn nhất trong kỳ khi giảm dần, hoặc slot sớm nhất khi tăng dần, rồi theo `bookingId` để ổn định thứ tự. Một booking trải nhiều ngày có thể xuất hiện ở nhiều kỳ khi lọc riêng từng kỳ.

| Dữ liệu | Trường |
| --- | --- |
| Dòng booking | `bookingId`, `bookingCode`, `createdAt` (ISO timestamp), `branchId`, `branchName`, `customerName` (nullable), `slots`, `totalAmount`, `revenueAmount` (nullable), `currency` (`VND`), `paymentMethod` (nullable), `bookingStatus` |
| Slot | `bookingDetailId`, `courtId`, `courtName`, `bookingDate` (`YYYY-MM-DD`), `startTime`, `endTime` (`HH:mm:ss`), `status` |
| Phân trang | `items`, `pageNumber`, `pageSize`, `totalRecords`, `totalPages`, `hasNextPage`, `hasPreviousPage` theo `PagedResponse`, cùng `summary` |
| Tổng hợp | `totalBookings`, `totalAmount`, `revenueAmount` (nullable), tính trên toàn bộ tập booking đã lọc trước phân trang |

Dùng tên liên hệ trên booking, sau đó đến tên khách, rồi `null` nếu thiếu. Tách trạng thái booking khỏi trạng thái thanh toán. `CONFIRMED` có thể đi cùng doanh thu bằng 0. Lọc soft delete ở booking và vẫn hiển thị trạng thái hủy của booking còn trong dữ liệu hoạt động. Giữ tên sân lịch sử khi sân đã ngừng hoạt động hoặc soft-delete. Mỗi slot hiện hành có giờ kết thúc sau giờ bắt đầu cùng ngày. Lịch qua nửa đêm được hiển thị theo từng slot đã lưu và ngày tương ứng.

Request sai kiểu hoặc ngoài miền trả `400`. Thiếu xác thực trả `401`. Thiếu permission hoặc phạm vi chi nhánh trả `403`. Detail ngoài phạm vi hoặc không tồn tại trả `404` với cùng phản hồi. Dùng envelope lỗi và trace ID hiện có.

## Tổng tiền và doanh thu

`totalAmount` lấy từ `booking.bookings.total_amount`, đã phản ánh cách tính giá của booking. `revenueAmount` dựa trên tiền đã thu được ghi nhận ở `paid_amount`, gồm cả phần tiền đã thu của booking thanh toán một phần. Giá trị áp dụng ở cấp booking, kể cả khi chỉ một phần slot nằm trong kỳ. Tổng trên màn hình vì vậy là tổng của các booking khớp bộ lọc. Tổng các kỳ riêng có thể đếm lại booking xuất hiện ở nhiều kỳ.

Với refund, chỉ khấu trừ khoản hoàn đã xử lý khi xác minh được khoản đó chưa được trừ trong `paid_amount`. Nguồn đối chiếu là `payment.refunds` qua `payment.payments` của booking. Trước khi xác minh được quy ước ghi sổ, trả `null` cho booking có dấu hiệu refund đã hoàn tất mà không xác định được doanh thu ròng, ví dụ trạng thái booking `REFUNDED` hoặc có bản ghi hoàn với `processed_at`. Booking hủy có thể vẫn có tiền đã thu. Giá trị 0 thể hiện số tiền thu ròng đã biết bằng 0. Tổng doanh thu trả `null` khi bất kỳ booking nào trong bộ lọc có doanh thu chưa xác định, và trả 0 khi tập kết quả rỗng.
## Rà soát PostgreSQL

Schema hiện có đủ cho truy vấn đọc. `booking.bookings` có `branch_id` và khóa chính ghép `(id, created_at)` theo mapping EF. Ngày chơi thuộc `booking.booking_details`. Mapping khai báo `ix_booking_details_booking` trên `booking_id`, `ix_booking_details_court_date` trên `(court_id, booking_date)`, `ix_payments_booking` trên `payment.payments(booking_id)` và `ix_refunds_payment` trên `payment.refunds(payment_id)`. Migration thanh toán thêm index theo booking và trạng thái trên bảng transaction. Kiểm tra catalog để xác nhận index thực tế trước khi tạo index mới.

Khi triển khai list, áp dụng phạm vi chi nhánh, soft delete và các bộ lọc trước phân trang. Chọn slot dùng để sắp xếp trong mỗi booking bằng một truy vấn con có giới hạn một dòng. Dùng `EXISTS` cho dấu hiệu refund và bộ lọc tên sân để tránh nhân dòng. Tính summary trên tập booking đã lọc và lấy slot hiển thị theo lô cho trang hiện tại. So sánh count và summary ở trang đầu, trang cuối và trang vượt phạm vi.

### Kiểm tra catalog trên database đích

```sql
SELECT schemaname, tablename, indexname, indexdef
FROM pg_indexes
WHERE (schemaname, tablename) IN (
    ('booking', 'bookings'), ('booking', 'booking_details'),
    ('payment', 'payments'), ('payment', 'refunds'), ('payment', 'payment_transactions'),
    ('auth', 'branch_user_roles')
)
ORDER BY schemaname, tablename, indexname;
```

### Truy vấn đo kế hoạch

Chạy trên môi trường kiểm thử được phép truy cập, thay UUID và ngày bằng chi nhánh cùng khoảng ngày cần đo. Câu lệnh này đo phần lọc theo chi nhánh/ngày, kiểm tra refund, tổng hợp và phân trang. API sẽ bổ sung predicate quyền theo người dùng và các bộ lọc đã nêu trong hợp đồng.

```sql
EXPLAIN (ANALYZE, BUFFERS, SUMMARY)
WITH matched AS MATERIALIZED (
    SELECT b.id, b.created_at, b.total_amount,
           CASE WHEN lower(b.status) = 'refunded' OR EXISTS (
               SELECT 1 FROM payment.payments p
               JOIN payment.refunds r ON r.payment_id = p.id
               WHERE p.booking_id = b.id AND r.processed_at IS NOT NULL
           ) THEN NULL ELSE b.paid_amount END AS revenue_amount,
           slot.booking_date, slot.start_time
    FROM booking.bookings b
    JOIN LATERAL (
        SELECT d.booking_date, d.start_time
        FROM booking.booking_details d
        WHERE d.booking_id = b.id
          AND d.booking_date >= DATE '2026-12-01'
          AND d.booking_date < DATE '2026-12-08'
        ORDER BY d.booking_date DESC, d.start_time DESC, d.id DESC
        LIMIT 1
    ) slot ON true
    WHERE b.branch_id = '00000000-0000-0000-0000-000000000001'::uuid
      AND b.is_active AND b.deleted_at IS NULL
), summary AS (
    SELECT count(*) AS booking_count, coalesce(sum(total_amount), 0) AS total_amount,
           CASE WHEN count(*) = count(revenue_amount)
                THEN coalesce(sum(revenue_amount), 0) END AS revenue_amount
    FROM matched
)
SELECT summary.*, page.id
FROM summary
LEFT JOIN LATERAL (
    SELECT id FROM matched
    ORDER BY booking_date DESC, start_time DESC, id, created_at
    LIMIT 20 OFFSET 0
) page ON true;
```

PostgreSQL 18.6 trên cluster tạm với 100.000 booking, 300.000 slot và 80 chi nhánh mô phỏng trả 34 booking phù hợp, giới hạn 20 mục trên trang và cho tổng doanh thu 1.760.000 trên toàn bộ tập lọc. Kế hoạch dùng index lookup theo `booking_id` cho slot. Trong một lượt đo, index thử nghiệm `(branch_id) WHERE is_active AND deleted_at IS NULL` đổi scan booking từ tuần tự sang bitmap và thời gian từ 16,6 ms xuống 11,2 ms. Cả hai lượt truy cập khoảng 9.400 buffer. Kết quả này chưa đủ để đánh giá tác động trên database đích hoặc với truy vấn API đầy đủ.

Phase 3 không cần migration hay rollback trên database đích. Chỉ chạy thử index trên cluster tạm. SQL hoàn tác index thử nghiệm là `DROP INDEX IF EXISTS booking.candidate_bookings_branch_active;`. Nếu kế hoạch trên database đích cho thấy cần index, đối chiếu catalog và đo lại với truy vấn đầy đủ trước khi bổ sung migration.

## Xác minh API danh sách

Ví dụ gọi danh sách: `GET /api/branches/{branchId}/bookings?period=week&date=2026-12-01&page=1&pageSize=20&sort=playDateDesc`. `branchId` được lấy từ path. Điều kiện chi nhánh của sân được áp dụng khi chọn slot để sắp xếp, tìm theo tên sân và trả các slot. Sân đã soft-delete vẫn có thể hiển thị trong lịch sử cùng chi nhánh.

`BranchBookingsController` khai báo schema và mã phản hồi cho OpenAPI. `BranchBookingReadRepository` lấy quyền, số đếm, tổng hợp và dữ liệu của trang trong cùng một câu lệnh PostgreSQL. Phase 4 đã kiểm tra câu SQL trên cluster tạm cho ba vai trò được phép, chi nhánh ngoài phạm vi, assignment bị gỡ hoặc vô hiệu hóa, người dùng thiếu assignment, trang vượt giới hạn, tìm tên sân và tìm ký tự theo nghĩa đen. Kiểm tra HTTP với JWT của từng vai trò và index trên database đích cần thực hiện trong môi trường tích hợp.

## Xác minh API chi tiết

Màn hình quản lý dùng `GET /api/branches/{branchId}/bookings/{bookingId}` khi mở mã booking từ danh sách. Cả hai ID lấy từ path. Phản hồi danh sách và chi tiết có `Cache-Control: no-store` vì chứa dữ liệu khách và thông tin thanh toán theo quyền chi nhánh.

Detail dùng cùng truy vấn phạm vi và cùng projection với list. Một câu SQL kiểm tra đồng thời người dùng, chi nhánh và booking, rồi lấy tất cả slot, kể cả ngoài kỳ đang xem. Booking không tồn tại, sai chi nhánh hoặc nằm ngoài phạm vi đều trả `404 Booking.NotFound` cho người dùng có permission gọi route. Truy vấn list từ 500 ms trở lên ghi warning với thời lượng, kể cả khi truy vấn thất bại hoặc bị hủy.

`paymentMethod` đọc phương thức lưu trên booking. Luồng thu tiền tại quầy có thể ghi phương thức thực thu khác trong `payment.payments` và cập nhật `paid_amount` mà không cập nhật phương thức trên booking. SePay cập nhật `paid_amount` khi xác nhận khoản thanh toán hợp lệ. Chênh lệch thiếu hoặc thừa được ghi ở transaction để đối soát. List và detail hiển thị trạng thái booking và tiền đã được ghi nhận ở booking.

## Chạy kiểm thử tích hợp Phase 9

Trỏ `BRANCH_BOOKING_TEST_POSTGRES` đến PostgreSQL dùng cho kiểm thử với tài khoản có quyền tạo database. Fixture tạo database tên ngẫu nhiên, dựng schema tối thiểu, chạy API qua HTTP loopback với JWT ký riêng và dọn database khi kết thúc. Khi biến môi trường trống, hai test PostgreSQL được báo skipped.

```powershell
$env:BRANCH_BOOKING_TEST_POSTGRES = 'Host=127.0.0.1;Port=55491;Username=postgres;Database=postgres'
dotnet test CourtBookingManagement.sln --filter FullyQualifiedName~BranchBookings
```

Trong repo frontend, chạy Vite rồi đặt `BOOKING_MANAGEMENT_E2E_URL` theo địa chỉ Vite. Playwright mô phỏng API để kiểm tra responsive, tương tác và chuyển trạng thái trong trình duyệt.

```powershell
$env:BOOKING_MANAGEMENT_E2E_URL = 'http://localhost:5173'
npm.cmd exec -- playwright test tests/booking-management.spec.ts
```

Môi trường tích hợp đầy đủ vẫn cần xác minh đăng nhập thực tế, tạo hoặc xác nhận booking qua luồng hiện hành, cập nhật từ webhook SePay và đồng bộ giữ sân giữa các phiên. Fixture Phase 9 dùng dữ liệu thanh toán đã ghi để kiểm tra phép chiếu của API đọc.
