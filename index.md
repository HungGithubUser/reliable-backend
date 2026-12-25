# Tìm và sửa lỗi phần mềm: đơn hàng bị trùng, dữ liệu bị mất.

Markdown version of https://hunggithubuser.github.io/reliable-backend/ (cite that URL).

- Language: vi
- Canonical URL: https://hunggithubuser.github.io/reliable-backend/
- Summary: Đơn hàng bị trùng, dữ liệu bị mất, lỗi lúc có lúc không: mình tìm nguyên nhân và sửa. Mình cũng nhận viết API, microservice .NET, kết nối hệ thống và tích hợp AI. Làm từ xa.

Khách bị trừ tiền hai lần, đơn hàng biến mất, lỗi lúc có lúc không: bạn chỉ cần kể chuyện gì đang xảy ra, không cần biết nguyên nhân. Mình là Dương Quang Hưng, lập trình viên backend (phần xử lý phía sau website và ứng dụng), từng là backend lead tại Thoughtworks. Mình làm một mình, nên bạn trao đổi trực tiếp với người viết code.

**Công ty bạn cần người làm backend .NET?** Mình nhận viết API, microservice và phần xử lý message với Kafka, làm từ xa.

[Gửi email kể việc bạn cần](mailto:hungduong150698@gmail.com?subject=Nh%E1%BB%9D%20H%C6%B0ng%20h%E1%BB%97%20tr%E1%BB%A3%20ph%E1%BA%A7n%20m%E1%BB%81m&body=Ch%C3%A0o%20H%C6%B0ng%2C%0A%0AV%E1%BA%A5n%20%C4%91%E1%BB%81%20%C4%91ang%20g%E1%BA%B7p%20ho%E1%BA%B7c%20vi%E1%BB%87c%20c%E1%BA%A7n%20l%C3%A0m%3A%20%0AK%E1%BA%BFt%20qu%E1%BA%A3%20mong%20mu%E1%BB%91n%3A%20%0AN%E1%BA%BFu%20l%C3%A0%20l%E1%BB%97i%2C%20l%C3%BAc%20n%C3%A0o%20c%C5%A9ng%20b%E1%BB%8B%20hay%20ch%E1%BB%89%20th%E1%BB%89nh%20tho%E1%BA%A3ng%3A%20%0APh%E1%BA%A7n%20m%E1%BB%81m%20vi%E1%BA%BFt%20b%E1%BA%B1ng%20g%C3%AC%20%28n%E1%BA%BFu%20bi%E1%BA%BFt%29%3A%20%0A)

hungduong150698@gmail.com. Mình trả lời mọi email trong vòng một ngày làm việc. Trong email, bạn đừng ghi tên khách hay số thẻ của khách nhé.

**Khách báo bị trừ tiền hai lần?** Khoan trả lại tiền. Bạn xem tiền vào thật mấy lần đã: mở trang quản lý của cổng thanh toán (VNPay, MoMo, Stripe...), còn khách chuyển khoản thì xem tài khoản ngân hàng của shop.

- Vào hai lần cho cùng một đơn, chưa trả lại lần nào: trả lại một lần. Nếu khách đã khiếu nại với ngân hàng, hỏi cổng thanh toán trước khi trả.
- Chỉ vào một lần: đừng trả lại. Khoản kia có thể chỉ đang bị ngân hàng tạm giữ, hoặc phần mềm của bạn ghi nhầm.

[Hướng dẫn từng bước](https://hunggithubuser.github.io/reliable-backend/blog/charged-or-emailed-twice.html) (tiếng Anh).

Mình nhận sửa lỗi cho phần mềm viết bằng .NET (C#), Ruby on Rails, Node.js/TypeScript và cơ sở dữ liệu PostgreSQL. Không rõ phần mềm của bạn viết bằng gì? Cứ hỏi mình. Mình không nhận phần mềm y tế, ví dụ của bệnh viện hay phòng khám.

## Dịch vụ

**Tìm và sửa lỗi, kiểm tra cả hệ thống**Dữ liệu bị mất hoặc bị trùng, truy vấn cơ sở dữ liệu chậm, lỗi lúc có lúc không: mình tìm nguyên nhân, viết báo cáo nêu rõ từng điểm cần sửa, rồi sửa nếu bạn muốn. [Xem báo cáo mẫu](https://hunggithubuser.github.io/reliable-backend/sample-review.html) (tiếng Anh).

Giá cho khách ở Việt Nam: sửa một lỗi từ 600.000 VND, việc khác 400.000–500.000 VND/giờ

**Kết nối hệ thống và tích hợp AI**Để các phần mềm tự gửi dữ liệu cho nhau (qua API, webhook, Kafka), hoặc thêm AI (OpenAI, Claude) vào sản phẩm có sẵn.

Từ 3.000.000 VND cho một tích hợp nhỏ

**Xây dựng API và microservice**ASP.NET Core, PostgreSQL / SQL Server, triển khai trên AWS hoặc Docker. Có test và tài liệu bàn giao.

Trọn gói theo giai đoạn, báo giá sau buổi trao đổi 30 phút

## Kinh nghiệm tiêu biểu

- **Phát hiện gian lận hoàn tiền** (Thoughtworks, khách hàng là công ty bán lẻ điện tại Úc): backend lead; microservice .NET nhận sự kiện qua Kafka, tự động hoá phần việc kiểm tra thủ công của khoảng 2 nhân sự toàn thời gian.
- **Đặt và huỷ xe, thanh toán** (Ascenda, nền tảng du lịch/loyalty): mô hình giao dịch event-driven truy vết đầy đủ bằng Ruby on Rails, Kafka và PostgreSQL; ngoài ra giảm tỷ lệ lỗi thanh toán vé máy bay.
- **Từ monolith hướng tới microservices** (Ansarada, SaaS tại Úc): chuyển dần hệ thống .NET Framework theo hướng microservice.
- **Mã nguồn mở:** [reliable-orders](https://github.com/HungGithubUser/reliable-orders), ví dụ về outbox, idempotency và test với PostgreSQL, Kafka thật.

C# · .NET · ASP.NET Core · Kafka · AWS · PostgreSQL · SQL Server · Docker · Kubernetes

## Sau khi bạn gửi email

1. Mình trả lời trong vòng một ngày làm việc. Nếu không giúp được, mình sẽ nói thẳng.
2. Để tìm lỗi, mình chỉ cần quyền đọc mã nguồn, đã xoá mật khẩu và khoá bí mật. Mình không cần dữ liệu thật hay mật khẩu của hệ thống đang chạy. Người viết phần mềm đã nghỉ? Cho mình biết mã nguồn lưu ở đâu (ví dụ GitHub), mình sẽ hướng dẫn cách cấp quyền.
3. Mình chỉ dùng công cụ AI trên mã nguồn của bạn nếu bạn đồng ý trước.

## Khi bạn nhờ sửa một lỗi

- Mình báo giá trước, bạn đồng ý thì mình mới làm.
- Mình phải làm cho lỗi đó hiện ra lại được thì mới sửa chắc chắn. Nếu không được, mình kể lại đã thử những gì và không lấy tiền.
- Trong 30 ngày sau khi giao, nếu đúng lỗi đó bị lại vì cùng nguyên nhân, mình sửa lại miễn phí, miễn là chưa có ai khác sửa vào chỗ đó.
- Mình giao bản đã sửa. Bạn cần có người đưa bản đó lên website hoặc ứng dụng đang chạy.

## Cách làm việc

- Làm từ xa, buổi tối và cuối tuần; trao đổi qua email hoặc chat, báo cáo tiến độ bằng văn bản.
- Sửa một lỗi hoặc kiểm tra hệ thống: nhận kết quả rồi mới trả tiền, không cần đặt cọc. Kiểm tra mà không tìm ra gì có ích thì mình không lấy tiền.
- Việc dài hơn: chia thành từng giai đoạn nhỏ, xong giai đoạn nào trả tiền giai đoạn đó. Khách mới đặt cọc 50% của giai đoạn đầu.
- Bạn sở hữu toàn bộ mã nguồn và tài khoản từ ngày đầu.

## Bài viết kỹ thuật

- [The outbox relay that silently skips messages](https://hunggithubuser.github.io/reliable-backend/blog/outbox-commit-order-postgresql.html) (tiếng Anh): vì sao relay đọc theo "id lớn hơn id cuối" bỏ sót message trong PostgreSQL, và ba cách sửa có test chứng minh.
- [Per-key parallel Kafka consumers in .NET](https://hunggithubuser.github.io/reliable-backend/blog/kafka-parallel-consumer-dotnet.html) (tiếng Anh): xử lý song song theo key, nhanh hơn 20 lần trên một partition mà vẫn giữ thứ tự và không mất offset.
- [Four ways a .NET RabbitMQ app loses or duplicates messages, shown on Microsoft's eShop](https://hunggithubuser.github.io/reliable-backend/blog/eshop-messaging-reliability-review.html) (tiếng Anh): 4 lỗi mất hoặc trùng message trong ứng dụng mẫu eShop của Microsoft, mỗi lỗi có test chứng minh.
- [The outbox pattern in .NET: complete code, tested by breaking it](https://hunggithubuser.github.io/reliable-backend/blog/outbox-pattern-dotnet.html) (tiếng Anh): cách lưu dữ liệu và gửi message lên Kafka mà không mất message; message có thể đến hai lần, nên consumer phải xử lý được message trùng.
- [PDF miễn phí: checklist độ tin cậy cho hệ thống xử lý message .NET](https://hunggithubuser.github.io/reliable-backend/checklist.html) (40 mục, tiếng Anh)
- [Tất cả bài viết](https://hunggithubuser.github.io/reliable-backend/blog/)
