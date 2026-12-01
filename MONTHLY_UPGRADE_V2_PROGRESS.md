# Tiến độ nâng hội viên tháng V2

- [x] 1. Dữ liệu và migration ở môi trường phát triển. Chuỗi V2 đã loại nhóm migration V1 chưa phát hành. PostgreSQL mới đã chạy đầy đủ Identity và Badminton mà không tạo bốn bảng V1. PostgreSQL sandbox cũ đã chạy migration chuyển tiếp và giữ nguyên bảng, dữ liệu và lịch sử migration. Ba migration V2 đã áp dụng thành công trên DB phát triển dùng chung `BadmintonClub` tại `localhost:5432`.
- [x] 2. Cấu hình và điều kiện. Đã nối API cập nhật ngưỡng và xem tiến độ của mình hoặc của thành viên cùng CLB, tái dùng nguồn điểm danh và uy tín.
- [x] 3. Hai luồng và thông báo. Đã kiểm thử HTTP/PostgreSQL gửi và duyệt đồng thời, nâng trực tiếp, đổi điều kiện sau khi mở lượt, từ chối, thay mã lượt, gia nhập lại, thông báo chống trùng và không tự lập phí. API đổi gói cũ qua chốt V2, duyệt gia nhập giữ gói ngày. Chuyển tiếp hồ sơ V1 thuộc bước 4.
- [x] 4. Dọn mã V1/Wave 2. Đã gỡ phụ thuộc runtime vào bảng V1, dọn API, worker hết hạn, entity, mapping, DTO và kiểm thử dành riêng cho V1. Dữ liệu tài chính vẫn đi qua luồng sổ quỹ hiện có.
- [x] 5. Flutter. Đã nối sửa ngưỡng, tự xem và gửi yêu cầu, hàng chờ và xét duyệt, nâng trực tiếp, điều hướng thông báo trong ứng dụng và từ FCM. Hai bài widget V2 đạt. Flutter analyze sạch trên các file đã kiểm tra.
- [ ] 6. Kiểm thử đầu cuối và nghiệm thu.

Xác minh sau triển khai: build solution đạt 0 lỗi. Nhóm hội viên HTTP/PostgreSQL, worker thông báo và hồi quy Ledger PostgreSQL/Redis đạt 30/30. Bài HTTP chạy lại sau khi bổ sung từ chối, gửi lại, từ chối truy cập mã cũ, duyệt mã cũ bị chặn và nâng trực tiếp hoàn tất lượt mới đạt 1/1.

Migration chuyển tiếp trên sandbox cũ sao chép 162 lượt vào cột V2. Gồm 77 PendingReview và 5 Approved chưa lập phí chuyển thành chờ duyệt lại, cùng 34 PendingPayment và 46 BenefitsActive ghi nhận đã nâng. Các lượt chưa đồng ý hoặc cần xác nhận lại giá giữ ở bảng gốc. Thành viên giữ nguyên loại gói, hạn và nghĩa vụ. Các số liệu trước và sau giữ nguyên 218 hồ sơ V1, 104 khoản phải thu, 70 bút toán, tổng 21.000.000 đồng. Không đụng dữ liệu ngoài sandbox.

API đổi gói hiện có đã đi qua cùng chốt điều kiện V2 khi chọn gói tháng. Duyệt gia nhập chỉ tạo hội viên gói ngày. Migration `20261201021053_KeepDistinctClubMembershipTenures` sửa chỉ mục `group_member` để cho phép thành viên đã rời gia nhập lại bằng bản ghi mới và giữ bản ghi cũ. Chạy kiểm tra SQL cho cả hai migration V2 đã xác nhận chỉ sửa `club_group`, `group_member` và chỉ mục, không có `CREATE TABLE`.

Flutter toàn dự án đạt 119 bài, còn 3 bài lỗi ở xoay tua và chi tiết buổi. Cả ba lỗi cũng xuất hiện khi chạy cùng bài kiểm thử trên bản HEAD trước thay đổi V2. Kiểm thử đầu cuối Flutter với backend và chuyển tiếp dữ liệu V1 vẫn chưa nghiệm thu.

Flutter analyze toàn dự án báo 5 vấn đề trong các file xoay tua và chi tiết buổi ngoài phần đã sửa. Analyze 11 file liên quan V2 sạch và 2 bài widget V2 đạt.

Nhóm hội viên tháng, Ledger PostgreSQL/Redis, duyệt gia nhập và phân quyền đạt 44/44 sau khi áp dụng chỉ mục mới và sửa truy vấn khóa để chỉ chọn bản ghi thành viên chưa xóa. Kết quả bao gồm ca mã lượt cũ bị từ chối khi đã có lần gia nhập mới.

Build backend cuối đạt 0 lỗi. Test toàn solution cuối với sandbox hội viên tháng, UC16 và UC19 đạt 930 bài, 129 lượt bỏ qua, 0 thất bại. Kết quả gồm Unit 425/425, Architecture 37/37, Infrastructure 103 đạt và 1 bỏ qua, Application 365 đạt và 128 bỏ qua. Các lượt bỏ qua phụ thuộc sandbox UC17/UC18/UC20, Redis UC18 hoặc Postman.

Sau khi dọn V1, bộ backend đạt 908 bài, 129 bỏ qua, 0 thất bại. Số bài giảm vì đã bỏ các kiểm thử nghiệp vụ V1 không còn trong V2. Đã kiểm tra kỳ phí đầu tiên, hạ gói khi còn nợ, VIP trước/sau thu và thu lặp chỉ tạo một biên nhận. Bài PostgreSQL xác nhận khi chưa thu vẫn dùng giá theo buổi và không được miễn cọc.

Bài Flutter gọi API thật trên localhost với PostgreSQL mới đạt cả hai luồng. Có thể chạy lại bằng cách đặt `MONTHLY_V2_FLUTTER_HANDOFF` trỏ tới cùng một tệp tạm cho hai lệnh test. Chạy `MonthlyMembershipPostgresHttpTests` với kết nối sandbox `wave1test_v2`, chờ fixture tạo tệp rồi chạy `flutter test --no-pub test/monthly_upgrade_live_test.dart`. Bài Flutter tạo tín hiệu `.done` cho fixture backend. Tệp tạm chứa token test nên cần xóa sau khi chạy. Chưa có kiểm thử FCM trên thiết bị.

Đã dùng cấu hình Development hiện có của API/Migrator cho DB `BadmintonClub`. EF chỉ chạy ba migration V2, không chạy seeder. Sau cập nhật xác nhận có 9 cột V2, hai chỉ mục liên quan và không có bảng V1. Đã bỏ nhánh Flutter `LegacyUpgradePending` và hai bản tiến độ V1/Wave 2 đã hết hiệu lực. Hai widget test V2 chạy lại đều đạt. Production chưa được đụng tới.
