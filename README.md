# Z-DPI: Windows Packet-Filter DPI Evasion Client & Service

[![License: MIT](https://img.shields.io/badge/License-MIT-blue.svg)](LICENSE)
[![Platform: Windows](https://img.shields.io/badge/Platform-Windows%2010%20%2F%2011%20(x64)-0078D6.svg?logo=windows)](https://github.com/zdpi/zdpi)
[![.NET: 10.0](https://img.shields.io/badge/.NET-10.0-512BD4.svg?logo=dotnet)](https://dotnet.microsoft.com/)

**Z-DPI** là ứng dụng vượt kiểm duyệt Deep Packet Inspection (DPI) cấp hệ thống (System-Wide) cho Windows, lấy cảm hứng từ giao diện và trải nghiệm 1-Click của **Cloudflare WARP 1.1.1.1**.

Z-DPI hoạt động ở tầng Network Packet Filter (sử dụng WinDivert), can thiệp trực tiếp vào các gói tin TCP/HTTP/TLS ngay trước khi rời khỏi máy tính, giúp bạn truy cập các trang web bị chặn mà **không cần thông qua VPN hay máy chủ Proxy trung gian** — bảo toàn 100% tốc độ đường truyền và ping gốc.

---

## ✨ Tính năng nổi bật

- ⚡ **1-Click Connect**: Nút gạt tròn lớn [ ON / OFF ], tự động thu nhỏ vào Khay hệ thống (System Tray).
- 🛡️ **Không bao giờ bị hỏi UAC khi dùng thường ngày**: Kiến trúc tách biệt giữa **Windows Service** (chạy ngầm với quyền SYSTEM) và **GUI Client** (quyền User thông thường).
- 🌐 **System-Wide Bypass**: Tự động áp dụng cho tất cả trình duyệt và ứng dụng (Chrome, Edge, Firefox, Brave, Discord, Steam, Game client, CLI...).
- 🚀 **Bảo toàn 100% băng thông**: Không có máy chủ trung gian, không mã hóa lại luồng dữ liệu, không tăng độ trễ.
- 🎯 **Nhiều chế độ DPI Evasion linh hoạt**:
  - **Fake Packet / Low TTL**: Gửi gói tin giả mạo với TTL thấp để đánh lừa thiết bị DPI của ISP trước khi gửi gói tin thật.
  - **SNI Split**: Tách trường SNI trong gói `TLS ClientHello` thành 2 mảnh TCP để DPI không nhận diện được tên miền.
  - **HTTP Header Evasion**: Tự động thay đổi tiêu đề HTTP (`hoSt:`) tránh lọc tên miền HTTP truyền thống.
  - **Auto**: Tự động kết hợp các kỹ thuật tối ưu nhất.
  - **Custom**: Tự do tùy biến `SNI Split Offset`, `Fake Packet TTL`, và `HTTP Evasion`.
- 🔒 **Tích hợp DNS Bảo mật (Cloudflare 1.1.1.1)**: Tự động đổi DNS chống DNS Poisoning / Hijacking khi kích hoạt và khôi phục DHCP khi tắt.
- 📋 **Lọc tên miền (Blacklist & Whitelist)**:
  - Cho phép chỉ bypass các trang nằm trong Blacklist (`UseBlacklistOnly`).
  - Hỗ trợ Whitelist để loại trừ các trang nội địa/ngân hàng không cần can thiệp.
- 📦 **Bản dựng độc lập (Self-Contained Single-File)**: Không yêu cầu người dùng phải cài đặt .NET Runtime.

---

## 🏗️ Kiến trúc Hệ thống

```
+-------------------------------------------------------------+
|                        Z-DPI Architecture                   |
+-------------------------------------------------------------+
|  [ ZDPI.App (WPF GUI) ]  <--- IPC (Named Pipe) --->  [ ZDPI.Service ]
|   - System Tray, ViewModel                             - Runs as SYSTEM
|   - Fluent UI / User Mode                              - WinDivert Engine
|   - Domain List & Mode Config                          - DNS Switch (netsh)
|                                                        - GoodbyeDPI Fallback
+-------------------------------------------------------------+
                               |
                        [ WinDivert.dll ]
                        [ WinDivert64.sys (Driver) ]
                               |
                    [ Windows Network Stack ]
```

### 📁 Cấu trúc Thư mục

```
zdpi/
├── src/
│   ├── ZDPI.Common/       # DTOs, Enums, IPC Message Contracts & Models
│   ├── ZDPI.Core/         # DPI Bypass Engine (WinDivert Native, TLS/HTTP Parsers)
│   ├── ZDPI.Service/      # Windows Service (Named Pipe IPC Server, Lifecycle Manager)
│   └── ZDPI.App/          # WPF GUI Client (Fluent Design, System Tray, Live Stats)
├── tests/
│   └── ZDPI.Tests/        # Unit tests (TLS/HTTP Parsing, SNI extraction, IPC)
├── resources/
│   └── driver/            # WinDivert.dll, WinDivert64.sys, goodbyedpi.exe
├── installer/
│   └── zdpi_setup.iss     # Inno Setup Script tạo bộ cài đặt Windows (.exe)
├── publish.ps1            # Script publish bản Self-Contained ra thư mục publish/
├── build_installer.ps1    # Script tự động test, publish và đóng gói Installer
└── ZDPI.slnx              # Solution File (.NET 10)
```

---

## 🚀 Hướng dẫn Cài đặt & Sử dụng

### Dành cho Người dùng (End Users)

1. Tải file cài đặt `ZDPI_v1.0_Setup.exe` từ mục **Releases**.
2. Chạy file cài đặt với quyền Administrator (trình cài đặt sẽ tự động đăng ký và khởi động Windows Service).
3. Mở ứng dụng **Z-DPI** từ Desktop hoặc Start Menu, bấm nút gạt tròn lớn để kích hoạt!

---

### Dành cho Lập trình viên (Developers)

#### Yêu cầu Môi trường:
- Windows 10 / 11 (64-bit)
- [.NET 10 SDK](https://dotnet.microsoft.com/)
- [Inno Setup 6](https://jrsoftware.org/isinfo.php) *(tùy chọn, để đóng gói file Setup .exe)*

#### 1. Clone & Build Solution
```powershell
git clone https://github.com/zdpi/zdpi.git
cd zdpi
dotnet build ZDPI.slnx
```

#### 2. Chạy Unit Tests
```powershell
dotnet test ZDPI.slnx
```

#### 3. Xuất bản bản dựng Self-Contained (Single-File)
```powershell
.\publish.ps1
```
*Kết quả sẽ nằm tại `publish/App/ZDPI.App.exe` và `publish/Service/ZDPI.Service.exe`.*

#### 4. Đóng gói Bộ cài đặt (Installer & Portable Zip)
```powershell
.\build_installer.ps1
```
*Kết quả đóng gói sẽ nằm tại `publish/Installer/ZDPI_v1.0_Setup.exe` và `publish/Installer/ZDPI_Portable_v1.0.zip`.*

---

## 🛠️ Khắc phục sự cố (Troubleshooting)

- **Lỗi không mở được WinDivert Handle:** Đảm bảo phần mềm diệt virus không chặn nạp driver `WinDivert64.sys`. Z-DPI đi kèm fallback tự động sang `goodbyedpi.exe` nếu không thể khởi tạo engine native.
- **Không kết nối được Service:** Mở ZDPI.App, vào phần Cài đặt ⚙️ -> Bấm **"Cài đặt / Cập nhật Service"** để cấp quyền UAC cài lại service.

---

## 📄 Bản quyền & Tham chiếu (Credits)

- **WinDivert**: [basil00/Divert](https://github.com/basil00/Divert) (LGPL v3 / GPL v2).
- **GoodbyeDPI**: [ValdikSS/GoodbyeDPI](https://github.com/ValdikSS/GoodbyeDPI) (Apache 2.0).
- **WPF-UI**: [lepoco/wpfui](https://github.com/lepoco/wpfui) (MIT).
- Z-DPI được phát hành theo giấy phép [MIT License](LICENSE).
