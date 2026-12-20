# Hướng dẫn nhận Webhook SePay ở máy local qua HTTPS Tunnel

Endpoint webhook trong ứng dụng: `POST /api/webhook/sepay` (yêu cầu header `Authorization: Apikey <WebhookApiKey>` khớp với cấu hình `SePay:WebhookApiKey`).

## 1. Cấu hình bí mật local
Đảm bảo `.local/secrets.json` (bị `.gitignore` bỏ qua) có đầy đủ thông tin:

```json
{
  "SePay": {
    "BankCode": "MBBank",
    "BankName": "MB Bank",
    "AccountNumber": "<SO_TAI_KHOAN>",
    "AccountName": "<TEN_CHU_TK>",
    "WebhookApiKey": "<API_KEY_CUA_BAN>"
  }
}
```

## 2. Chạy ứng dụng local
```powershell
dotnet run --project QuanLySanBai/QuanLySanBai.csproj --urls "http://localhost:5080"
```

## 3. Mở public HTTPS tunnel (chọn 1 công cụ)

### Cách A: Cloudflare Quick Tunnel (`cloudflared`)
```powershell
cloudflared tunnel --url http://localhost:5080
```
Lấy URL `https://<random>.trycloudflare.com` in ra ở terminal.

### Cách B: ngrok
```powershell
ngrok http 5080
```
Lấy URL `https://<random>.ngrok-free.app`.

## 4. Khai báo URL trên SePay Dashboard
- Webhook URL: `https://<tunnel-domain>/api/webhook/sepay`
- Kiểu xác thực: `API Key` trùng với `SePay:WebhookApiKey` trong `.local/secrets.json`.
- Nên thử trước bằng chức năng **Gửi thử webhook** hoặc chuyển khoản test nhỏ; kiểm tra log tại trang quản trị webhook / database `Nhat_Ky_Webhook`.

> Lưu ý: Tunnel chỉ dùng khi dev/test; môi trường production cần domain HTTPS thật.
