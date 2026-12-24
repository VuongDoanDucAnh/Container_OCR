# AoDA – Hệ sinh thái quản lý đội xe và kiểm soát chuyến container thông minh

Đồ án chuyên ngành – Công nghệ thông tin, HUTECH.

AoDA hỗ trợ doanh nghiệp vận tải quản lý đơn hàng, điều phối tài xế,
theo dõi chuyến container và kiểm soát chi phí vận hành.

Hệ thống gồm web dành cho quản lý, điều phối và kế toán; ứng dụng
Android dành cho tài xế; backend API và các dịch vụ nhận diện ảnh.

## Công nghệ sử dụng

| Thành phần | Công nghệ |
| --- | --- |
| Backend | ASP.NET Core 10, C# |
| Web quản lý | ASP.NET Core MVC, Razor, HTML, CSS, JavaScript |
| Mobile | .NET MAUI, .NET 10, XAML |
| Database | SQL Server, Entity Framework Core 10 |
| Lưu trữ ngoại tuyến | SQLite, sqlite-net-pcl |
| Kiến trúc backend | Repository Pattern |
| Xác thực | JWT, Cookie Authentication, BCrypt, Google OAuth |
| API Documentation | Swagger / OpenAPI |
| OCR mặc định | Gemini API |
| OCR cục bộ | YOLO11s, OpenCV, PaddleOCR |
| Dịch vụ OCR | Python, FastAPI |
| Lưu trữ ảnh | Cloudinary |
| Tích hợp dữ liệu | Google Sheets API, ClosedXML |
| Huấn luyện model | Google Colab, Ultralytics, Roboflow |
| Môi trường phát triển | Visual Studio 2026, Android Emulator |
| Quản lý mã nguồn | Git, GitHub |

## Chức năng

### Web quản lý

- Theo dõi tiến độ vận chuyển trong ngày.
- Quản lý đơn hàng và tuyến đường.
- Tạo đơn thủ công hoặc nhập từ Excel.
- Phân công và quản lý tài xế.
- Trao đổi thông tin, tiếp nhận báo cáo sự cố.
- Kiểm soát ODO và quãng đường vận chuyển.
- Quản lý chi phí xăng dầu, giá cước và bảng lương.
- Tổng hợp báo cáo theo kỳ.

### App tài xế

- Đăng nhập bằng tài khoản hoặc Google.
- Nhận và thực hiện chuyến được phân công.
- Chụp ảnh và nhận diện mã container.
- Ghi nhận chỉ số ODO.
- Báo chi phí xăng dầu.
- Xác nhận giao hàng và chữ ký điện tử.
- Tra cứu lịch sử quét.
- Trao đổi với điều phối viên.
- Lưu ảnh vào hàng đợi khi mất kết nối.

## Kiến trúc hệ thống

```mermaid
flowchart TD
    WEB["Web quản lý và kế toán<br/>ASP.NET Core MVC"]
    APP["App tài xế<br/>.NET MAUI"]
    API["Backend<br/>ASP.NET Core 10"]
    DB[("SQL Server")]
    LOCAL[("SQLite")]
    GEMINI["Gemini API"]
    CLOUD["Cloudinary"]
    SHEETS["Google Sheets"]
    OCR["Dịch vụ OCR cục bộ<br/>FastAPI"]
    YOLO["YOLO11s + OpenCV"]
    PADDLE["PaddleOCR"]

    WEB --> API
    APP --> API
    APP <--> LOCAL
    API <--> DB
    API --> GEMINI
    API --> CLOUD
    API --> SHEETS
    API -. Shadow, OcrFirst hoặc OcrOnly .-> OCR
    OCR --> YOLO
    OCR --> PADDLE
```

Web và ứng dụng tài xế sử dụng chung backend để xử lý nghiệp vụ
và quản lý dữ liệu. SQLite lưu hàng đợi ảnh trên thiết bị,
hỗ trợ đồng bộ khi kết nối được khôi phục.

## Chạy cục bộ

Yêu cầu:

- Visual Studio 2026.
- .NET SDK 10.
- Workload .NET MAUI Android, Android SDK 36 và JDK 21 để build Android.
- SQL Server Express LocalDB hoặc SQL Server dành cho môi trường phát triển.
- Điện thoại Android hoặc Android Emulator để chạy ứng dụng.
- Git.
- Python 3.12 nếu chạy FastAPI hoặc bộ hồi quy OCR.

### 1. Lấy mã nguồn

```bash
git clone https://github.com/VuongDoanDucAnh/Container_OCR.git
cd Container_OCR
```

Nhánh phát triển hiện tại

```bash
git switch BoSungTinhNangSanPham
```

Mở solution `DoAnOlympics.slnx` bằng Visual Studio.

### 2. Cấu hình backend

Dùng .NET User Secrets của dự án `api/DoAnOlympics.Api.csproj` trong môi trường phát triển hoặc biến môi trường có dấu gạch dưới kép cho khóa phân cấp.

| Khóa biến môi trường | Mục đích |
| --- | --- |
| `ConnectionStrings__DefaultConnection` | Kết nối database phát triển hoặc thử nghiệm |
| `Jwt__SigningKey` | Khóa ký JWT riêng của môi trường, bắt buộc khi khởi động |
| `QuanLy__TenDangNhap`, `QuanLy__MatKhauMau` | Khởi tạo tài khoản quản lý mẫu trong môi trường phát triển khi được cấu hình |
| `Gemini__ApiKey`, `Gemini__VisionModel`, `Gemini__TextModel` | Nhận diện ảnh và trợ lý kế toán |
| `GoogleSheets__ServiceAccountJsonPath`, `GoogleSheets__SpreadsheetId`, `GoogleSheets__SheetName` | Tài khoản dịch vụ và bảng tính thử |
| `Google__ClientId`, `Google__ClientSecret` | Đăng nhập Google. Cấu hình redirect URI phù hợp với môi trường đang chạy |
| `Cloudinary__CloudName`, `Cloudinary__ApiKey`, `Cloudinary__ApiSecret` | Lưu và đọc ảnh bằng chứng qua backend |

Giữ thông tin xác thực và tệp tài khoản dịch vụ ngoài Git. Với máy mới, tạo database phát triển riêng và dùng EF Core CLI 10 áp dụng các migration có sẵn vào đúng database đó trước khi chạy nghiệp vụ.

```powershell
dotnet ef database update --project api/DoAnOlympics.Api.csproj
```

### 3. Khởi động backend

Chọn project `DoAnOlympics.Api` làm Startup Project trong Visual Studio hoặc chạy lệnh sau từ thư mục gốc.

```powershell
dotnet run --project api/DoAnOlympics.Api.csproj
```

| Địa chỉ | Chức năng |
| --- | --- |
| http://localhost:5232/swagger | Kiểm tra API |
| http://localhost:5232/quanly | Web quản lý và kế toán |
| http://localhost:5232/trang-thai/hoat-dong | Kiểm tra tiến trình backend |
| http://localhost:5232/trang-thai/san-sang | Kiểm tra backend sẵn sàng kết nối SQL Server |

Kiểm tra SQL Server LocalDB và cấu hình kết nối nếu backend
không thể truy cập cơ sở dữ liệu.

### 4. Khởi động app tài xế

Khởi động Android Emulator, sau đó kiểm tra thiết bị:

```bash
adb devices
```

Thiết lập kết nối từ emulator đến backend:

```bash
adb reverse tcp:5232 tcp:5232
```

Chọn project `App_OCR`, chọn thiết bị Android và chạy ứng dụng bằng Visual Studio. Debug dùng API cục bộ qua `adb reverse`. Bản Release hiện để trống địa chỉ API trong `App_OCR/ApiCauHinh.cs`. Khi triển khai, đặt hostname HTTPS chính thức theo kiểm tra cấu hình của app.

Backend phải hoạt động trước khi đăng nhập hoặc đồng bộ ảnh.

### 5. Dịch vụ OCR cục bộ

Các dịch vụ OCR được phát triển trong thư mục `ocr-service`.

| Dịch vụ | Cổng | Endpoint |
| --- | --- | --- |
| Container OCR | 8001 | POST /doc-container |
| ODO OCR | 8002 | POST /doc-odo |
| Hóa đơn xăng | 8002 | POST /doc-hoa-don |
| Kiểm tra Container | 8001 | GET /trang-thai |
| Kiểm tra Paddle | 8002 | GET /trang-thai?loai=odo, GET /trang-thai?loai=xang |

Từ thư mục `ocr-service`, dùng hai cửa sổ PowerShell để tạo và chạy hai môi trường riêng cho YOLO và PaddleOCR.

```powershell
python -m venv .venv-container
.\.venv-container\Scripts\python.exe -m pip install -r requirements-container.txt
$env:OCR_CONTAINER_MODE = "real"
.\.venv-container\Scripts\python.exe -m uvicorn container_service:app --host 127.0.0.1 --port 8001
```

Dùng checkpoint YOLO11s đã xác minh của nhóm tại `ocr-service/models/best.pt` hoặc đặt `OCR_CONTAINER_MODEL_PATH` trỏ tới tệp đã kiểm tra. Để kiểm tra hợp đồng bằng mô phỏng, đặt `OCR_CONTAINER_MODE=mock`.

```powershell
python -m venv .venv-paddle
.\.venv-paddle\Scripts\python.exe -m pip install -r requirements-paddle.txt
.\.venv-paddle\Scripts\python.exe -m uvicorn paddle_service:app --host 127.0.0.1 --port 8002
```

Paddle dùng các model PP-OCRv5 được khai báo trong `paddle_service.py`. Khi dùng bản model cục bộ, đặt các khóa thư mục được dịch vụ hỗ trợ gồm `OCR_ODO_DET_MODEL_DIR`, `OCR_ODO_REC_MODEL_DIR`, `OCR_XANG_DET_MODEL_DIR` và `OCR_XANG_REC_MODEL_DIR`. Kiểm tra trạng thái sẵn sàng của từng nghiệp vụ trước khi chuyển chế độ ở backend.

### Chế độ OCR của backend

| Chế độ | Hành vi |
| --- | --- |
| `Gemini` | Dùng Gemini cho kết quả nghiệp vụ. Đây là chế độ chuẩn khi nghiệm thu bằng luồng hiện hành. |
| `Shadow` | Luồng nghiệp vụ dùng Gemini. Backend có thể gửi bản đối chiếu sang FastAPI khi cấu hình Shadow được bật. |
| `OcrFirst` | Thử FastAPI trước và áp dụng điều kiện fallback sang Gemini theo từng nghiệp vụ và ngân sách thời gian. |
| `OcrOnly` | Chỉ dùng FastAPI cho nghiệp vụ đã chọn trong QA. Khi dịch vụ lỗi, tài xế có thể thử lại, chụp lại hoặc nhập tay theo nghiệp vụ. Không gọi Gemini dự phòng. |

Cấu hình từng luồng bằng `OcrContainer__CheDo`, `OcrOdo__CheDo` và `OcrNhienLieu__CheDo`. Khi thử `OcrFirst` hoặc `OcrOnly`, các khóa `OcrContainer__Url`, `OcrOdo__Url` và `OcrNhienLieu__Url` trỏ đến đúng endpoint POST của dịch vụ. Khi demo, đặt cả `DOTNET_ENVIRONMENT` và `ASPNETCORE_ENVIRONMENT` thành `QA` hoặc cùng là `DemoOcrOnly`. Chạy Backend với `--no-launch-profile` để tránh dùng nhầm cấu hình Development.

Đặt cả ba khóa chế độ thành `OcrOnly` trước khi chạy. Trong hai môi trường này, Backend dừng nếu thiếu hoặc sai chế độ và ghi tên khóa cần sửa. Khi hợp lệ, Backend giữ ba chế độ đến khi khởi động lại. Chỉ nghiệm thu khi thấy log “Đã xác minh OcrOnly cho Container, ODO và nhiên liệu.” và hai đường dẫn trạng thái Backend cùng trả 200. Kiểm tra `/trang-thai` của Container và từng loại `odo`, `xang` của Paddle. Xác minh `mo_phong=false`, `san_sang_model=true` rồi gửi ảnh thử tới từng endpoint nhận dạng. Kiểm tra số lần gọi Gemini riêng cho OCR. Trợ lý kế toán giữ cấu hình riêng. Kết thúc thử nghiệm bằng cách khôi phục các giá trị QA trước đó và khởi động lại tiến trình.

## Các lệnh thường dùng

| Lệnh | Mô tả |
| --- | --- |
| `dotnet --list-sdks` | Kiểm tra SDK đã cài |
| `dotnet restore` | Khôi phục NuGet packages |
| `dotnet build api/DoAnOlympics.Api.csproj` | Build backend |
| `dotnet build App_OCR/App_OCR.csproj -f net10.0-android -p:TargetFrameworks=net10.0-android -r android-arm64 -p:AndroidPackageFormats=apk -p:EmbedAssembliesIntoApk=true` | Build APK Android ARM64 Debug có đủ assembly để cài trực tiếp |
| `sqllocaldb info` | Kiểm tra SQL Server LocalDB |
| `adb devices` | Kiểm tra thiết bị Android |
| `adb reverse tcp:5232 tcp:5232` | Kết nối app với backend |
| `adb reverse --list` | Kiểm tra chuyển tiếp cổng |
| `adb logcat` | Xem nhật ký Android |
| `git status --short` | Kiểm tra thay đổi mã nguồn |
| `git diff` | Xem nội dung thay đổi |

## Nhận diện OCR

Hệ thống xử lý ba nhóm dữ liệu hình ảnh:

| Dữ liệu | Phương pháp đang phát triển |
| --- | --- |
| Mã container | YOLO11s, OpenCV, kiểm tra ISO 6346 |
| Chỉ số ODO | PaddleOCR, quy tắc nhận diện số công-tơ-mét |
| Hóa đơn xăng | PaddleOCR, đối chiếu số lít, đơn giá và thành tiền |

### Nhận diện mã container

```mermaid
flowchart LR
    A["Ảnh container"]
    B["Tiền xử lý OpenCV"]
    C["Phát hiện ký tự YOLO11s"]
    D["Sắp xếp và ghép ký tự"]
    E["Kiểm tra ISO 6346"]
    F["Kết quả nhận diện"]

    A --> B --> C --> D --> E --> F
```

YOLO11s phát hiện từng ký tự. OpenCV hỗ trợ tiền xử lý, thử bốn góc xoay và cắt vùng quanh nhóm ký tự khi có đủ bằng chứng. Hệ thống ghép ứng viên và kiểm tra cấu trúc cùng chữ số kiểm tra ISO 6346.

FastAPI trả `DOC_DUOC`, `CAN_XAC_NHAN`, `MAU_THUAN` hoặc `KHONG_DOC_DUOC`. Các chế độ đều trả kết quả gợi ý. Tài xế đối chiếu ảnh gốc, sửa mã nếu cần rồi xác nhận. Phiếu Container có hạn 30 phút, gắn với tài xế, ảnh và `maYeuCau`. App giữ ảnh khi cần cấp lại phiếu. Backend yêu cầu phiên bản app hỗ trợ xác nhận và trả HTTP 426 cho yêu cầu quét mới từ client cũ.

### Nhận diện ODO và nhiên liệu

- ODO tìm vùng hiển thị, phân biệt ODO tổng với TRIP và chỉ gắn đơn vị km khi có bằng chứng phù hợp. Ảnh ODO thuộc đúng tài xế, chuyến và mốc đầu hoặc cuối. Tài xế kiểm tra số trước khi ghi nghiệp vụ.
- Nhiên liệu đối chiếu số lít, đơn giá và thành tiền. Hệ thống tách chỉ số cộng dồn của đồng hồ cơ khỏi giao dịch đang ghi nhận. Tài xế xác nhận dữ liệu trước khi gửi chi phí.

### Dữ liệu huấn luyện

Sử dụng bộ dữ liệu Container-OCR-3 từ Roboflow Universe
kết hợp với ảnh container thực tế do nhóm thu thập.

Dữ liệu được làm sạch, kiểm tra nhãn và phân chia thành
tập huấn luyện, tập xác thực và tập kiểm thử.

### Đánh giá model

Các chỉ số đánh giá gồm:

- Precision, Recall và mAP của model phát hiện ký tự.
- Độ phủ nhận diện trên ảnh thực tế.
- Tỷ lệ nhận diện đúng toàn bộ mã container.
- Thời gian xử lý mỗi ảnh.

Độ phủ và độ chính xác được đánh giá riêng biệt.
Mã vượt qua checksum không đồng nghĩa với mã được đọc đúng.

Tài liệu bàn giao ghi nhận một lần đo lịch sử cho model Container ban đầu. Hệ thống đọc đúng toàn bộ mã trên 60/78 ảnh test có đáp án từ nhãn (76,9%) sau khi thử xoay bốn góc. Lượt nghiệm thu hiện tại chưa đối chiếu checkpoint với lần huấn luyện, chưa xác minh tập test độc lập theo mã Container và chưa đo lại bằng model thật. Bộ nhãn hiện tại hỗ trợ chuẩn bị phép đo, còn kết quả hồi quy mô phỏng chỉ dùng để kiểm tra hành vi phần mềm.

## Kiểm thử hệ thống

| Nhóm kiểm thử | Nội dung |
| --- | --- |
| Backend | Khởi động API, truy vấn dữ liệu, xác thực |
| Web | Tạo đơn, phân công tài xế, nhập Excel |
| Mobile | Đăng nhập, nhận chuyến, điều hướng |
| OCR | Chụp ảnh, nhận diện container, ODO, hóa đơn |
| Đồng bộ | Mất kết nối, lưu ảnh và gửi lại |
| Kiểm soát vận tải | Cảnh báo ODO và quãng đường |
| Kế toán | Chi phí, giá cước, bảng lương, báo cáo |
| Hồi quy | Kiểm tra chức năng cũ sau khi thay đổi |

Chạy hồi quy OCR bằng một môi trường Python 3.12 riêng từ thư mục gốc.

```powershell
python -m venv ocr-service/.venv-ci
.\ocr-service\.venv-ci\Scripts\python.exe -m pip install -r ocr-service/requirements-ci.txt
$env:OCR_CONTAINER_MODE = "mock"
$env:PYTHONDONTWRITEBYTECODE = "1"
.\ocr-service\.venv-ci\Scripts\python.exe -m unittest discover -s ocr-service -p "test_*service.py" -v
```

Backend Release, Web Razor và hai APK Android ARM64 Debug/Release đã build cục bộ cho lượt nghiệm thu. Smoke HTTP đã kiểm tra health, yêu cầu thiếu JWT và form đăng nhập Web. 35 ca OCR chạy đạt với TestClient và dữ liệu giả lập. Trên LocalDB riêng, các migration hiện có được áp dụng và hai yêu cầu Container đồng thời cùng `maYeuCau` chỉ ghi một bản. Kiểm thử dịch vụ ngoài, model thật và nghiệp vụ đầu cuối trên thiết bị vẫn cần hoàn tất.

## CI và triển khai

Workflow `.github/workflows/ci.yml` chuẩn bị các job build và smoke Backend .NET 10, hồi quy OCR, Android Release ARM64 theo điều kiện, và tạo artifact Backend/Web sau khi kiểm thử. Gói Backend/Web loại các tệp cấu hình theo môi trường và giữ artifact CI trong ba ngày. Lượt nghiệm thu đã kiểm tra các bước cục bộ. Chưa có kết quả GitHub Actions được xác minh. Triển khai lên máy chủ được hoãn.

## Hạn chế và hướng phát triển

- Tiếp tục đo độ phủ, độ đúng và độ trễ trên tập ảnh có đáp án độc lập trước khi cân nhắc bật `OcrFirst` mặc định.
- Hoàn tất ca đồng thời, mất phản hồi và phân quyền ảnh trên SQL Server thử nghiệm, dịch vụ thử và Galaxy A35.
- Xác minh nguồn checkpoint, giấy phép và quyền chia sẻ ảnh trước khi phát hành các tài nguyên OCR.

## Quy trình làm việc nhóm

- Phát triển chức năng trên nhánh riêng.
- Kiểm tra thay đổi trước khi commit.
- Build và kiểm thử trước khi tích hợp.
- Đưa các thay đổi lên nhánh làm việc. Chỉ tích hợp vào main sau khi kiểm thử và được duyệt.
- Không đưa thông tin bí mật lên repository.
- Sử dụng thông điệp commit tiếng Việt không dấu,
  mô tả rõ nội dung thay đổi.

## Cấu trúc mã nguồn

```text
Container_OCR/
├── api/                   Backend API và web quản lý
│   ├── Controllers/       Xử lý request và nghiệp vụ
│   ├── Services/          Các dịch vụ backend
│   └── Views/             Giao diện Razor
│
├── App_OCR/               Ứng dụng Android cho tài xế
│   ├── Views/             Các màn hình XAML
│   └── Resources/         Style, màu sắc, icon và logo
│
├── ocr-service/           Dịch vụ nhận diện FastAPI
│   ├── container_service.py
│   ├── paddle_service.py
│   └── doc_ma_container.py
│
├── scripts/               Smoke test và đóng gói Backend/Web
├── DoAnOlympics.slnx      Visual Studio Solution
├── .gitignore
└── README.md
```

Dữ liệu ảnh, checkpoint, môi trường Python và khóa dịch vụ được quản lý riêng. Nhóm cung cấp quyền truy cập tài nguyên đã duyệt khi cần kiểm thử model thật.

## Tài liệu tham khảo

- [ASP.NET Core](https://learn.microsoft.com/aspnet/core/)
- [.NET MAUI](https://learn.microsoft.com/dotnet/maui/)
- [Entity Framework Core](https://learn.microsoft.com/ef/core/)
- [Ultralytics YOLO](https://docs.ultralytics.com/)
- [OpenCV](https://docs.opencv.org/)
- [PaddleOCR](https://github.com/PaddlePaddle/PaddleOCR)
- [FastAPI](https://fastapi.tiangolo.com/)

## Giấy phép và dữ liệu

Các thư viện và bộ dữ liệu bên thứ ba được sử dụng
theo giấy phép tương ứng.

- Bản Roboflow cần được ghi nguồn, ghi rõ phiên bản và mô tả phần đã sửa khi dùng nội dung theo CC BY 4.0. Đối chiếu thông tin ghi công của gói Container-OCR-3 với bản xuất gốc trước khi phân phối. [CC BY 4.0](https://creativecommons.org/licenses/by/4.0/) · [Odometering của Kien Vu](https://universe.roboflow.com/kien-vu/odometering)
- Đối chiếu nghĩa vụ AGPL-3.0 cho mã và checkpoint YOLO đã huấn luyện trước khi công bố hoặc phân phối. [Giấy phép Ultralytics](https://www.ultralytics.com/license)
- PaddleOCR và OpenCV phiên bản hiện dùng công bố điều khoản Apache 2.0. FastAPI dùng MIT. Xác minh giấy phép của từng bộ trọng số được tải riêng và giữ các thông báo bản quyền khi phân phối. [PaddleOCR](https://github.com/PaddlePaddle/PaddleOCR/blob/main/LICENSE) · [OpenCV](https://opencv.org/license/) · [FastAPI](https://github.com/fastapi/fastapi/blob/master/LICENSE)
