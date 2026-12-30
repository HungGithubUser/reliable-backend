# Mình kiểm tra: khi có sự cố, AI làm gì với đơn hàng và dữ liệu của bạn?

Markdown version of https://hunggithubuser.github.io/reliable-backend/ (cite that URL).

- Language: vi
- Canonical URL: https://hunggithubuser.github.io/reliable-backend/
- Summary: AI tự nhập đơn hay sửa dữ liệu trong phần mềm của bạn? Mình kiểm tra khi AI đọc sai hoặc hệ thống không trả lời thì chuyện gì xảy ra. Mình cũng tìm và sửa lỗi: đơn bị trùng, dữ liệu bị mất.

![Dương Quang Hưng](https://hunggithubuser.github.io/reliable-backend/hung.jpg)

AI của bạn tự nhập đơn, đặt lịch hay sửa tồn kho trong phần mềm của bạn? Nếu AI đọc sai, hoặc phần mềm trả lời chậm hay không trả lời, thì chuyện gì xảy ra?

Cho công ty nhỏ và lập trình viên của họ. Bạn nhận báo cáo rồi mới trả tiền; không có gì đáng sửa thì không phải trả.

[Gửi email cho mình](mailto:hungduong150698@gmail.com?subject=Nh%E1%BB%9D%20H%C6%B0ng%20ki%E1%BB%83m%20tra%20AI&body=Ch%C3%A0o%20H%C6%B0ng%2C%0A%0AAI%20%C4%91ang%20l%C3%A0m%20vi%E1%BB%87c%20g%C3%AC%3A%20%0AAI%20ghi%20v%C3%A0o%20ph%E1%BA%A7n%20m%E1%BB%81m%20n%C3%A0o%3A%20%0AVi%E1%BA%BFt%20b%E1%BA%B1ng%20g%C3%AC%20%28n%E1%BA%BFu%20bi%E1%BA%BFt%29%3A%20%0AKhi%20n%C3%A0o%20b%E1%BA%AFt%20%C4%91%E1%BA%A7u%20d%C3%B9ng%20th%E1%BA%ADt%3A%20%0A%0AHo%E1%BA%B7c%20l%E1%BB%97i%20%C4%91ang%20g%E1%BA%B7p%3A%20%0A)

Mình cần bản sao code .NET hoặc TypeScript, không cần dữ liệu thật. **Lỗi thường, đơn bị trùng, hay cần người làm backend?** [Mình cũng nhận](https://hunggithubuser.github.io/reliable-backend/index.html#sua-loi).

**Xem thử.** Khách viết: “cho mình 500 thùng giấy vệ sinh” (dịch từ tiếng Anh). Bình thường nhiều nhất là 20.

Có bước “nhiều hơn mọi khi?”**Có người xem trước**

Không có bước đó**Đặt luôn 500 thùng**

[**Tự tắt thử một bước**](https://hunggithubuser.github.io/reliable-backend/blog/try-ai-order-emails.html) với chín email mẫu (tiếng Anh).

Bản demo của mình, làm cùng công cụ AI, không phải việc cho khách. Một trong chín email vẫn thành đơn sai dù có đủ các bước.

Mình là Dương Quang Hưng, lập trình viên backend (phần xử lý phía sau website và ứng dụng), từng là backend lead tại một công ty tư vấn phần mềm quốc tế. Mình làm một mình, nên bạn trao đổi trực tiếp với người viết code. hungduong150698@gmail.com, mình trả lời mọi email trong vòng một ngày làm việc. Trong email, bạn đừng ghi tên khách hay số thẻ của khách nhé.

## Việc với AI

### Kiểm tra một tích hợp AI

Một tính năng AI, một phần mềm mà nó ghi vào, và phần code .NET hoặc TypeScript ở giữa. Mình thử: AI trả lời sai, hệ thống chậm, yêu cầu bị gửi lại, chương trình dừng giữa chừng. Bạn nhận báo cáo nêu rõ từng điểm cần sửa. [Xem báo cáo mẫu](https://hunggithubuser.github.io/reliable-backend/sample-ai-check.html) (tiếng Anh).

Giá cho khách ở Việt Nam: 400.000–500.000 VND/giờ; mình báo giá cụ thể trước khi làm.

### Kết nối hệ thống và tích hợp AI

Để các phần mềm tự gửi dữ liệu cho nhau (qua API, webhook, Kafka), hoặc thêm AI (OpenAI, Claude) vào sản phẩm có sẵn. AI trả lời sai thì chuyện gì xảy ra? [Thử với chín email đặt hàng mẫu](https://hunggithubuser.github.io/reliable-backend/blog/try-ai-order-emails.html) (tiếng Anh).

Từ 3.000.000 VND cho một tích hợp nhỏ

## Sửa lỗi và làm backend

Đơn hàng bị trùng, dữ liệu bị mất, lỗi lúc có lúc không: bạn chỉ cần kể chuyện gì đang xảy ra, không cần biết nguyên nhân.

**Khách báo bị trừ tiền hai lần?** Khoan trả lại tiền. Bạn xem tiền vào thật mấy lần đã: mở trang quản lý của cổng thanh toán (VNPay, MoMo, Stripe...), còn khách chuyển khoản thì xem tài khoản ngân hàng của shop.

- Vào hai lần cho cùng một đơn, chưa trả lại lần nào: trả lại một lần. Nếu khách đã khiếu nại với ngân hàng, hỏi cổng thanh toán trước khi trả.
- Chỉ vào một lần: đừng trả lại. Khoản kia có thể chỉ đang bị ngân hàng tạm giữ, hoặc phần mềm của bạn ghi nhầm.

[Hướng dẫn từng bước](https://hunggithubuser.github.io/reliable-backend/blog/charged-or-emailed-twice.html) (tiếng Anh).

Mình nhận sửa lỗi cho phần mềm viết bằng .NET (C#), Ruby on Rails, Node.js/TypeScript và cơ sở dữ liệu PostgreSQL. Không rõ phần mềm của bạn viết bằng gì? Cứ hỏi mình. Mình không nhận phần mềm y tế, ví dụ của bệnh viện hay phòng khám.

### Tìm và sửa lỗi, kiểm tra cả hệ thống

Dữ liệu bị mất hoặc bị trùng, truy vấn cơ sở dữ liệu chậm, lỗi lúc có lúc không: mình tìm nguyên nhân, viết báo cáo nêu rõ từng điểm cần sửa, rồi sửa nếu bạn muốn. [Xem báo cáo mẫu](https://hunggithubuser.github.io/reliable-backend/sample-review.html) (tiếng Anh).

Giá cho khách ở Việt Nam: sửa một lỗi từ 600.000 VND, đã gồm công tìm nguyên nhân; việc khác 400.000–500.000 VND/giờ. Lỗi lúc có lúc không, hoặc liên quan đến nhiều hệ thống, thì giá cao hơn; mình báo giá cụ thể trước khi làm.

### Xây dựng API và microservice

ASP.NET Core, PostgreSQL / SQL Server, triển khai trên AWS hoặc Docker. Có test và tài liệu bàn giao.

Trọn gói theo giai đoạn, báo giá sau buổi trao đổi 30 phút ([đặt lịch](https://calendar.google.com/calendar/appointments/schedules/AcZssZ3cji4v46nj5j80hspZmGvLMP129gercpRCP8eV1KLiZqMRVv5ztXBoXTqFyh6J41Hl6kdbFwEH))

**Công ty bạn cần người làm backend .NET?** Mình nhận viết API, microservice và phần xử lý message với Kafka, làm từ xa, 15–20 giờ mỗi tuần, vào buổi tối và cuối tuần. Mình không nhận làm toàn thời gian.

## Kinh nghiệm tiêu biểu

Dịch vụ này còn mới nên mình chưa có đánh giá của khách hàng. Trước khi liên hệ, bạn có thể xem [báo cáo mẫu](https://hunggithubuser.github.io/reliable-backend/sample-review.html) (tiếng Anh) và mã nguồn mở bên dưới.

- **Phát hiện gian lận hoàn tiền** (công ty tư vấn phần mềm quốc tế, khách hàng là công ty bán lẻ điện tại Úc): backend lead; microservice .NET nhận sự kiện qua Kafka, tự động hoá phần việc kiểm tra thủ công của khoảng 2 nhân sự toàn thời gian.
- **Đặt và huỷ xe** (nền tảng du lịch/loyalty): mô hình giao dịch event-driven truy vết đầy đủ bằng Ruby on Rails, Kafka và PostgreSQL; ngoài ra giảm tỷ lệ lỗi thanh toán vé máy bay.
- **Từ monolith hướng tới microservices** (công ty SaaS tại Úc): chuyển dần hệ thống .NET Framework theo hướng microservice.
- **Dùng AI chuyển dữ liệu đặt vé máy bay thành dữ liệu có cấu trúc** (nền tảng du lịch): mình phụ trách dự án này.
- **Mã nguồn mở:** [reliable-orders](https://github.com/HungGithubUser/reliable-orders), ví dụ về outbox, idempotency và test với PostgreSQL, Kafka thật.

C# · .NET · ASP.NET Core · EF Core · Ruby on Rails · Kafka · AWS · PostgreSQL · SQL Server · Docker · Kubernetes

## Sau khi bạn gửi email

1. Mình trả lời trong vòng một ngày làm việc. Nếu không giúp được, mình sẽ nói thẳng.
2. Để tìm lỗi, mình chỉ cần quyền đọc mã nguồn, đã xoá mật khẩu và khoá bí mật. Mình không cần dữ liệu thật hay mật khẩu của hệ thống đang chạy. Người viết phần mềm đã nghỉ? Cho mình biết mã nguồn lưu ở đâu (ví dụ GitHub), mình sẽ hướng dẫn cách cấp quyền.
3. Mình chỉ dùng công cụ AI trên mã nguồn của bạn nếu bạn đồng ý trước.

## Khi bạn nhờ sửa một lỗi

- Mình báo giá và ngày giao trước, bạn đồng ý thì mình mới làm.
- Mình phải làm cho lỗi đó hiện ra lại được thì mới sửa chắc chắn. Nếu không được, mình kể lại đã thử những gì và không lấy tiền.
- Trong 30 ngày sau khi giao, nếu đúng lỗi đó bị lại vì cùng nguyên nhân, mình sửa lại miễn phí, miễn là chưa có ai khác sửa vào chỗ đó.
- Mình giao bản đã sửa, kèm một bài test chứng minh lỗi đã hết và ghi chú ngắn: nguyên nhân là gì, phần nào mình chưa kiểm tra. Bạn cần có người đưa bản đã sửa lên website hoặc ứng dụng đang chạy.

## Cách làm việc

- Làm từ xa, buổi tối và cuối tuần; trao đổi qua email hoặc chat, báo cáo tiến độ bằng văn bản.
- Sửa một lỗi hoặc kiểm tra hệ thống: nhận kết quả rồi mới trả tiền, không cần đặt cọc. Nếu bạn thấy báo cáo kiểm tra không có gì đáng sửa, cho mình biết lý do, bạn không phải trả tiền.
- Tích hợp và việc dài hơn: chia thành từng giai đoạn nhỏ (một tích hợp nhỏ là một giai đoạn), xong giai đoạn nào trả tiền giai đoạn đó. Nếu đây là lần đầu làm việc với mình, bạn đặt cọc trước 50% giá của giai đoạn đầu, phần còn lại trả khi xong giai đoạn đó.
- Mình ký cam kết bảo mật (NDA) nếu bạn cần. Công ty bạn cần hợp đồng hay hoá đơn? Bạn ghi trong email đầu tiên, mình sẽ nói rõ đáp ứng được gì và thanh toán bằng cách nào trước khi bắt đầu.
- Bạn sở hữu toàn bộ mã nguồn và tài khoản từ ngày đầu.

## Bài viết kỹ thuật

- [Đặt AI trước một hệ thống đơn hàng cũ, rồi làm hỏng theo 10 cách](https://hunggithubuser.github.io/reliable-backend/blog/ai-agent-old-order-system-dotnet.html) (tiếng Anh)
- [Bốn mô hình Claude viết cùng một dịch vụ thanh toán: bản nào trừ tiền hai lần?](https://hunggithubuser.github.io/reliable-backend/blog/claude-models-double-charge.html) (tiếng Anh)
- [Forward deployed engineer là gì? Đếm thử 262 tin tuyển dụng](https://hunggithubuser.github.io/reliable-backend/blog/forward-deployed-engineer-la-gi.html): chỉ một tin nhắc đến C#, và dev .NET nên làm gì trước.
- [The outbox relay that silently skips messages](https://hunggithubuser.github.io/reliable-backend/blog/outbox-commit-order-postgresql.html) (tiếng Anh): vì sao relay đọc theo "id lớn hơn id cuối" bỏ sót message trong PostgreSQL, và ba cách sửa có test chứng minh.
- [Per-key parallel Kafka consumers in .NET](https://hunggithubuser.github.io/reliable-backend/blog/kafka-parallel-consumer-dotnet.html) (tiếng Anh): xử lý song song theo key, nhanh hơn 20 lần trên một partition mà vẫn giữ thứ tự và không mất offset.
- [Four ways a .NET RabbitMQ app loses or duplicates messages, shown on Microsoft's eShop](https://hunggithubuser.github.io/reliable-backend/blog/eshop-messaging-reliability-review.html) (tiếng Anh): 4 lỗi mất hoặc trùng message trong ứng dụng mẫu eShop của Microsoft, mỗi lỗi có test chứng minh.
- [The outbox pattern in .NET: complete code, tested by breaking it](https://hunggithubuser.github.io/reliable-backend/blog/outbox-pattern-dotnet.html) (tiếng Anh): cách lưu dữ liệu và gửi message lên Kafka mà không mất message; message có thể đến hai lần, nên consumer phải xử lý được message trùng.
- [PDF miễn phí: checklist độ tin cậy cho hệ thống xử lý message .NET](https://hunggithubuser.github.io/reliable-backend/checklist.html) (40 mục, tiếng Anh)
- [Tất cả bài viết](https://hunggithubuser.github.io/reliable-backend/blog/)
