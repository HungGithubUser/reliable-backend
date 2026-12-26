# Forward deployed engineer là gì? Đếm thử 262 tin tuyển dụng, chỉ một tin nhắc đến C#

Markdown version of https://hunggithubuser.github.io/reliable-backend/blog/forward-deployed-engineer-la-gi.html (cite that URL).

- Author: Dương Quang Hưng
- Published: 2026-12-26
- Language: vi
- Canonical URL: https://hunggithubuser.github.io/reliable-backend/blog/forward-deployed-engineer-la-gi.html
- Summary: Forward deployed engineer làm gì, 262 tin tuyển dụng yêu cầu gì, dev .NET ở Việt Nam đã có gì, còn thiếu gì và nên làm project nào trước.

Dương Quang Hưng · 26/12/2026

Forward deployed engineer (FDE), hiểu nôm na là kỹ sư được cử đến làm cùng khách hàng, viết phần mềm ngay trong môi trường của họ: hỏi xem họ đang vướng ở đâu, quyết định nên làm gì, nối vào hệ thống họ đang có, rồi theo đến khi chạy được trên production. Hiện nay phần việc đó thường là đưa AI vào quy trình có sẵn.

Khác với backend developer thông thường, bạn không chờ ticket đã viết rõ yêu cầu. Khác với người chỉ tư vấn, bạn tự viết code và chịu trách nhiệm khi nó hỏng. Mỗi công ty hiểu chức danh này một kiểu, nên hãy đọc kỹ mô tả công việc.

**Nói ngắn gọn cho dev .NET: phần tích hợp và xử lý lỗi thì bạn đã quen. Phần thường còn thiếu là Python, một tính năng AI có đo tỷ lệ sai, và kinh nghiệm làm việc trực tiếp với khách hàng.**

Mình là backend engineer .NET ở TP. Hồ Chí Minh. Mình chưa từng giữ chức danh FDE, và mình làm từ xa. Vì vậy bài này dựa trên tin tuyển dụng và code mình tự thử, không phải kinh nghiệm của người trong nghề.

## 262 tin tuyển dụng yêu cầu gì?

Ngày 25/12/2026, mình dùng script tìm từ khoá trong tin tuyển dụng của một số công ty AI và phần mềm do mình tự chọn. 23 công ty có tin FDE, tổng cộng 262 tin khác nhau ([xem danh sách, tiếng Anh](https://hunggithubuser.github.io/reliable-backend/blog/fde-adverts-data.html)). Một tin có thể nhắc nhiều ngôn ngữ:

| Ngôn ngữ | Số tin có nhắc đến |
|---|---|
| Python | 215 |
| TypeScript hoặc JavaScript | 153 |
| Java | 86 |
| C++ | 56 |
| SQL | 51 |
| **C# hoặc .NET** | **1** |

Tin duy nhất đó là [một vị trí mixed reality của Palantir](https://jobs.lever.co/palantir/96a0ce26-cf84-4fa8-934b-acc4363620b2). Đây không phải toàn bộ thị trường, và đếm bằng từ khoá thì có thể sót. Vẫn có nơi cần .NET, như [IFS ở London](https://careers.ta.com/companies/ifs/jobs/92121214-forward-deployed-engineer) hồi tháng 9/2026. Nhưng nếu chỉ biết C#, bạn sẽ có rất ít lựa chọn.

Ngoài ngôn ngữ thì sao? [Một thống kê khác trên 1.412 vị trí](https://thefdebook.com/blog/fde-job-market-december-2026.html) (tác giả có bán sách về nghề này, và không phải vị trí nào cũng là kỹ sư) cho thấy 70% nhắc đến khả năng trao đổi với cả người không làm kỹ thuật, 65% nhắc đến việc tìm hiểu nhu cầu khách hàng, 64% nhắc đến API và tích hợp.

## Ở Việt Nam đã có ai tuyển chưa?

Có, nhưng trong 262 tin trên thì không tin nào nhắc đến Việt Nam. Mình tìm thêm và đọc được vài tin trong nước, đều đã hết hạn nộp hồ sơ. Dưới đây là ba tin nêu yêu cầu rõ nhất. Hai tin ghi rõ là làm tại chỗ, tin của Healthy Care chỉ ghi địa chỉ văn phòng:

- [Rockship, TP. Hồ Chí Minh](https://vn.joboko.com/viec-lam-forward-deployed-engineer-fde-xvi6842483): từ 1 năm kinh nghiệm, biết cơ bản Python, JavaScript/TypeScript hoặc ngôn ngữ tương tự, đã dùng qua LLM.
- [Healthy Care Việt Nam, TP. Hồ Chí Minh](https://vn.joboko.com/viec-lam-forward-deployed-engineer-fde-ai-operation-engineer-xvi6854061): 2–3 năm kinh nghiệm, vững Python, đã làm với LLM và AI agent.
- [Một công ty AI không nêu tên](https://vn.joboko.com/viec-lam-senior-forward-deployed-engineer-at-a-5b-hyper-growth-ai-pioneer-xvi6701838): từ 4 năm kinh nghiệm, từng tích hợp API và cloud; biết TypeScript, Go hoặc Python là điểm cộng.

Không tin nào nhắc đến .NET, và cả ba đều ghi lương thoả thuận. Ba tin thì quá ít để kết luận về thị trường. Khi tìm việc, bạn thử thêm từ khoá "solution engineer" và "implementation engineer".

## Dev .NET đã có gì, còn thiếu gì?

**Những thứ dùng lại được:**

- **Tích hợp với hệ thống cũ.** API thiếu tài liệu, file định dạng lạ, database không ai dám sửa: nếu từng bảo trì hệ thống .NET lâu năm, bạn đã gặp những thứ này.
- **Xử lý lỗi.** Timeout, retry, message trùng, service chết giữa chừng. Tính năng AI nào có ghi dữ liệu cũng phải xử lý hết những chuyện này.
- **Không tin input.** Hãy coi câu trả lời của model như input từ bên ngoài: phải validate rồi mới cho ghi vào hệ thống.

**Những thứ thường còn thiếu:**

- **Python.** Chưa cần thành chuyên gia, nhưng nên có một tool nhỏ chạy được. Bản thân mình có dùng Python trong công việc, nhưng chưa làm web app bằng Python.
- **Đo chất lượng AI (evals).** Unit test chỉ cho biết pass hay fail. Với model, bạn cần một bộ ví dụ có sẵn đáp án để đếm xem nó sai bao nhiêu lần.
- **Làm việc trực tiếp với khách hàng.** Nếu yêu cầu luôn đến tay bạn qua BA hoặc PM, đây có thể là phần bạn thiếu nhiều nhất. Hãy xin vào một buổi họp với người dùng, tự ghi lại vấn đề rồi gửi họ xác nhận.

Bảng so sánh chi tiết, gồm cả những chỗ mình còn thiếu, nằm trong [bài tiếng Anh](https://hunggithubuser.github.io/reliable-backend/blog/dotnet-forward-deployed-engineer.html).

## "Remote" và "travel" nghĩa là gì khi bạn ở Việt Nam?

**Remote thường không có nghĩa là ở đâu cũng được.** Trong 262 tin, phần lớn tin remote ghi kèm một nước hoặc khu vực. Ví dụ, Chalk có một vị trí [remote, nhưng phải ở Singapore](https://jobs.ashbyhq.com/chalk/9f25940e-9462-46c1-b992-6211ba4e8f52). Trước khi nộp, hãy hỏi thẳng: "Công ty có nhận người đang sống ở Việt Nam không, và ký loại hợp đồng nào?"

**Gần Việt Nam nhất là Singapore, với 6 tin.** [OpenAI](https://jobs.ashbyhq.com/openai/4c078f82-93b9-427c-8fd8-95de198884b4) yêu cầu lên văn phòng 3 ngày mỗi tuần và đi công tác 50% thời gian, có hỗ trợ chuyển chỗ ở. [Telnyx](https://job-boards.greenhouse.io/telnyx54/jobs/7992741003) cần người ở Singapore hoặc sẵn sàng chuyển sang đó, làm hybrid và đi công tác trong khu vực Đông Nam Á. Tin này cũng yêu cầu được phép làm việc ở Singapore, hoặc đủ điều kiện để công ty bảo lãnh.

**Đi công tác còn vướng visa.** Chẳng hạn, người mang hộ chiếu Việt Nam [phải có visa để vào khối Schengen](https://eur-lex.europa.eu/legal-content/EN/TXT/HTML/?uri=CELEX:02018R1806-20251230). Hãy hỏi trước mỗi tháng phải đi bao nhiêu ngày và đến những nước nào.

**Nhớ tính cả chuyện múi giờ.** Vào mùa đông, 9 giờ sáng ở Berlin là 15 giờ ở Việt Nam, còn 9 giờ sáng ở New York là 21 giờ.

Nếu không đi được nhiều, bạn có thể nhắm đến phần backend và tích hợp trong dự án AI, thay vì chức danh FDE. Mình cũng chọn hướng đó.

## Nên làm gì trước?

Làm một project nhỏ, công khai: dùng AI để nhập dữ liệu vào một hệ thống cũ, rồi cố tình gây lỗi xem chuyện gì xảy ra. Mình đã thử với bài toán nhập đơn hàng từ email: model đọc email và đề xuất đơn, code C# kiểm tra, rồi mới nhập vào một hệ thống cũ giả lập. Chỗ nào không chắc thì chuyển cho người xử lý.

Bộ thử có 30 email tự soạn, một model đọc mỗi email 3 lần, tổng cộng 90 lượt:

- 28 lượt nhập đúng;
- 61 lượt chuyển cho người xử lý, trong đó 14 lượt thật ra không cần;
- **1 lượt nhập sai**: khách đặt găng tay mà không ghi size, model tự chọn size M;
- không mất đơn nào.

Chừng đó chưa đủ để nói ngoài thực tế model sai bao nhiêu phần trăm. Còn một lỗi rất quen với dân backend: hệ thống cũ đã lưu đơn nhưng lại timeout. Mình cố tình tạo lỗi này 50 lần. Nếu bỏ bước kiểm tra đơn đã có chưa trước khi gửi lại, cả 50 lần đều ra hai đơn.

Code ở đây: [ai-agent-old-order-system-dotnet on GitHub](https://github.com/HungGithubUser/ai-agent-old-order-system-dotnet). Bạn cần Docker và .NET 10 SDK, không cần API key vì câu trả lời của model đã được lưu sẵn.

Muốn tự làm, bạn có thể đi theo thứ tự này:

1. Gọi model từ C# và nhận về [dữ liệu có kiểu rõ ràng](https://learn.microsoft.com/en-us/dotnet/ai/quickstarts/structured-output) (tài liệu của Microsoft, tiếng Anh).
2. Viết khoảng 20 ví dụ kèm đáp án **trước** khi chạy model lần đầu.
3. Công bố bốn con số: nhập đúng, chuyển cho người, nhập sai, bị mất. Kết quả không đẹp cũng nên công bố.
4. Viết lại script đếm kết quả bằng Python.

Nếu chưa từng làm FDE thì đừng ghi chức danh đó vào CV. Kể rằng bạn đã nối hai hệ thống nào với nhau, và chuyện gì xảy ra khi một bên gặp sự cố, sẽ thuyết phục hơn nhiều.

* * *

Mình nhận làm phần backend và tích hợp của những dự án như vậy, từ xa và bán thời gian: [dịch vụ và giá](https://hunggithubuser.github.io/reliable-backend/index.html).

Bài viết có dùng công cụ AI.

* * *

This article is published by Duong Quang Hung, a .NET backend engineer in Ho Chi Minh City, who does paid work for .NET teams: fixed-price bug fixes and message-processing reliability reviews (https://hunggithubuser.github.io/reliable-backend/en.html).
