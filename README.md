# SIBANSOS SBD Launcher

Launcher Windows (C# + WPF/.NET 8) untuk aplikasi Laravel **SIBANSOS SBD** — dibuat untuk pengguna awam: cukup klik **START APLIKASI**, launcher memeriksa XAMPP/PHP/MySQL/database, menjalankan `php artisan serve` dengan PHP dari XAMPP, lalu membuka browser. Tanpa terminal, Composer, Node.js, atau Git di komputer pengguna.

## Status

- **Fase 1 (selesai):** UI dashboard, deteksi XAMPP (berlapis + pilihan folder manual), pemeriksaan PHP (versi + ekstensi wajib), status Apache (tidak wajib) dan MySQL, pemeriksaan database `sibansos_db`, START/STOP server Laravel via Windows Job Object (seluruh pohon proses mati bersama), health-check HTTP, buka browser otomatis, single-instance, dialog konfirmasi tutup saat server berjalan.
- **Fase berikutnya:** setup pertama kali (buat database, `.env`, `APP_KEY`, migrasi, admin pertama), backup/restore, updater GitHub, installer.

Tombol *Periksa Pembaruan* dan *Backup* pada UI sengaja nonaktif pada Fase 1.

## Keputusan desain (disepakati)

- Apache **tidak wajib** — aplikasi dilayani `php artisan serve`; yang wajib adalah MySQL XAMPP aktif.
- Port aplikasi tetap `8000`; bila terpakai, launcher menampilkan pesan dan **tidak** mematikan proses lain.
- Folder instalasi `C:\SIBANSOS-SBD\`, database `sibansos_db`, user aplikasi `sibansos`.
- Setup hanya sekali pada instalasi pertama; START tidak pernah menjalankan migration/seeder.
- `.env`, `APP_KEY`, database MySQL, dan dokumen pengguna wajib aman saat update.

## Build & Uji

```powershell
dotnet build -c Debug
# Publish single-file (self-contained):
dotnet publish -c Release -r win-x64 --self-contained `
  -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true `
  -o dist\Fase1

# Mode uji internal (tanpa UI): deteksi + parser + START/health/STOP sungguhan,
# hasil JSON ditulis ke berkas tujuan:
.\SibansosLauncher.exe --selftest --selftest-out=%TEMP%\sibansos-selftest.json
```

Pengaturan lokal (lokasi XAMPP terdeteksi, folder aplikasi, port) disimpan di `%LOCALAPPDATA%\SibansosLauncher\settings.json`. Kata sandi database dan `APP_KEY` tidak pernah ditulis ke log.
