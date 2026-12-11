# SIBANSOS SBD Launcher

Launcher Windows (C# + WPF/.NET 8) untuk aplikasi Laravel **SIBANSOS SBD** — dibuat untuk pengguna awam: cukup klik **START APLIKASI**, launcher memeriksa XAMPP/PHP/MySQL/database, menjalankan `php artisan serve` dengan PHP dari XAMPP, lalu membuka browser. Tanpa terminal, Composer, Node.js, atau Git di komputer pengguna.

## Status

- **Fase 1 (selesai):** UI dashboard, deteksi XAMPP (berlapis + pilihan folder manual), pemeriksaan PHP (versi + ekstensi wajib), status Apache (tidak wajib) dan MySQL, pemeriksaan database `sibansos_db`, START/STOP server Laravel via Windows Job Object (seluruh pohon proses mati bersama), health-check HTTP, buka browser otomatis, single-instance, dialog konfirmasi tutup saat server berjalan.
- **Fase 2 (selesai):** penyiapan pertama kali satu kali klik — buat database + user aplikasi MySQL, tulis `.env`, `APP_KEY`, migrasi awal, seed peran/pengaturan (tanpa data demo), junction storage, akun administrator pertama.
- **Fase 3 (selesai):** backup & pulihkan — dump MySQL (mysqldump XAMPP) + zip `.env`/dokumen + manifest SHA-256 terverifikasi; restore dengan konfirmasi dan backup pengaman otomatis sebelumnya.
- **Fase 4 (selesai):** updater GitHub — cek rilis terbaru, dialog versi/ukuran, backup, verifikasi SHA-256, pasang tanpa menimpa `.env`/`storage`/database, migrasi, health-check, rollback otomatis bila gagal. Rilis aplikasi dibangun oleh GitHub Actions (lihat `.github/workflows/release.yml` di repo aplikasi): tag `v*` → test suite sebagai gate → zip aplikasi + `manifest.json` + SHA-256.
- **Fase 5 (selesai):** installer Windows Inno Setup (`installer/SibansosLauncher.iss`) — memasang `SibansosLauncher.exe` ke `C:\SIBANSOS-SBD` dengan shortcut Desktop; folder aplikasi (`app\`), data, dan backup tidak dihapus saat uninstall.

Mode uji internal (tanpa UI): `--selftest`, `--selftest-setup`, `--selftest-backup`, `--selftest-update` (hasil JSON via `--selftest-out=<path>`).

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

### Installer Windows (Inno Setup)

```powershell
# Setelah publish single-file ke dist\Fase1:
& "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe" installer\SibansosLauncher.iss
# Hasil: dist\installer\SIBANSOS-SBD-Launcher-Setup-0.1.0.exe
```
