# Backend .NET chạy ổn định, không mất dữ liệu.

Markdown version of https://hunggithubuser.github.io/reliable-backend/ (cite that URL).

- Language: vi
- Canonical URL: https://hunggithubuser.github.io/reliable-backend/
- Summary: Studio backend .NET: API, microservice, xử lý message với Kafka, tích hợp hệ thống và AI. Làm việc từ xa, trọn gói theo giai đoạn.

Đơn hàng bị xử lý hai lần, message bị mất, lỗi production không ai tái hiện được. Mình là Dương Quang Hưng, backend engineer, từng làm tại Thoughtworks. Mình xây dựng và sửa các hệ thống .NET cần độ tin cậy cao: thanh toán, hoàn tiền, đặt chỗ, xử lý message. Reliable Backend là studio một người, nên bạn làm việc trực tiếp với mình.

[Gửi email trao đổi dự án](mailto:hungduong150698@gmail.com?subject=D%E1%BB%B1%20%C3%A1n%20backend)

Mình trả lời mọi email trong vòng một ngày làm việc.

## Dịch vụ

**Review và sửa lỗi hệ thống**Dữ liệu bị mất hoặc bị trùng, truy vấn chậm, lỗi production khó tái hiện: mình tìm nguyên nhân, viết báo cáo nêu rõ từng điểm cần sửa, rồi sửa nếu bạn muốn. [Xem báo cáo mẫu](https://hunggithubuser.github.io/reliable-backend/sample-review.html) (tiếng Anh).

400.000–500.000 VND/giờ hoặc trọn gói

**Tích hợp hệ thống và AI**Kết nối API, webhook, hàng đợi message (Kafka), tích hợp OpenAI / Claude vào sản phẩm có sẵn.

Từ 3.000.000 VND cho một tích hợp nhỏ

**Xây dựng API và microservice**ASP.NET Core, PostgreSQL / SQL Server, triển khai trên AWS hoặc Docker. Có test và tài liệu bàn giao.

Trọn gói theo giai đoạn, báo giá sau buổi trao đổi 30 phút

## Kinh nghiệm tiêu biểu

- **Phát hiện gian lận hoàn tiền** (Thoughtworks, công ty điện lực tại Úc): backend lead; microservice .NET nhận sự kiện qua Kafka, tự động hoá phần việc kiểm tra thủ công của khoảng 2 nhân sự toàn thời gian.
- **Đặt và huỷ xe, thanh toán** (Ascenda, nền tảng du lịch/loyalty): mô hình giao dịch event-driven truy vết đầy đủ bằng Ruby on Rails, Kafka và PostgreSQL; ngoài ra giảm tỷ lệ lỗi thanh toán vé máy bay.
- **Từ monolith hướng tới microservices** (Ansarada, SaaS tại Úc): chuyển dần hệ thống .NET Framework theo hướng microservice.
- **Mã nguồn mở:** [reliable-orders](https://github.com/HungGithubUser/reliable-orders), ví dụ về outbox, idempotency và test với PostgreSQL, Kafka thật.

C# · .NET · ASP.NET Core · Kafka · AWS · PostgreSQL · SQL Server · Docker · Kubernetes

## Cách làm việc

- Làm từ xa, buổi tối và cuối tuần; trao đổi qua email hoặc chat, báo cáo tiến độ bằng văn bản.
- Chia dự án thành từng giai đoạn nhỏ, thanh toán theo giai đoạn (đặt cọc 50% cho khách hàng mới).
- Bạn sở hữu toàn bộ mã nguồn và tài khoản từ ngày đầu.

## Bài viết kỹ thuật

- [The outbox relay that silently skips messages](https://hunggithubuser.github.io/reliable-backend/blog/outbox-commit-order-postgresql.html) (tiếng Anh): vì sao relay đọc theo "id lớn hơn id cuối" bỏ sót message trong PostgreSQL, và ba cách sửa có test chứng minh.
- [Per-key parallel Kafka consumers in .NET](https://hunggithubuser.github.io/reliable-backend/blog/kafka-parallel-consumer-dotnet.html) (tiếng Anh): xử lý song song theo key, nhanh hơn 20 lần trên một partition mà vẫn giữ thứ tự và không mất offset.
- [Four ways a .NET RabbitMQ app loses or duplicates messages, shown on Microsoft's eShop](https://hunggithubuser.github.io/reliable-backend/blog/eshop-messaging-reliability-review.html) (tiếng Anh): 4 lỗi mất hoặc trùng message trong ứng dụng mẫu eShop của Microsoft, mỗi lỗi có test chứng minh.
- [The outbox pattern in .NET: complete code, tested by breaking it](https://hunggithubuser.github.io/reliable-backend/blog/outbox-pattern-dotnet.html) (tiếng Anh): cách lưu dữ liệu và gửi message lên Kafka mà không mất message; message có thể đến hai lần, nên consumer phải xử lý được message trùng.
- [PDF miễn phí: checklist độ tin cậy cho hệ thống xử lý message .NET](https://hunggithubuser.github.io/reliable-backend/checklist.html) (40 mục, tiếng Anh)
- [Tất cả bài viết](https://hunggithubuser.github.io/reliable-backend/blog/)
