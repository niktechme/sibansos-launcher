; SIBANSOS SBD Launcher — skrip installer Inno Setup
; Build produksi : jalankan ISCC SibansosLauncher.iss (default: PrivilegesRequired=admin, folder C:\SIBANSOS-SBD)
; Build uji lokal: ISCC /DPRIVILEGES=lowest SibansosLauncher.iss

#ifndef PRIVILEGES
#define PRIVILEGES "admin"
#endif

#define MyAppName "SIBANSOS SBD Launcher"
#define MyAppVersion "0.1.0"
#define MyAppExeName "SibansosLauncher.exe"

[Setup]
AppId={{BA2A414D-0DBB-4318-AE10-60BB899AD42C}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
AppPublisher=Dinas Sosial Kabupaten Sumba Barat Daya
DefaultDirName=C:\SIBANSOS-SBD
DisableProgramGroupPage=yes
PrivilegesRequired={#PRIVILEGES}
OutputDir=..\dist\installer
OutputBaseFilename=SIBANSOS-SBD-Launcher-Setup-0.1.0
Compression=lzma2
SolidCompression=yes
WizardStyle=modern
ArchitecturesAllowed=x64compatible
MinVersion=10.0
UninstallDisplayName=SIBANSOS SBD Launcher
UninstallDisplayIcon={app}\{#MyAppExeName}

[Messages]
WelcomeLabel2=Selamat datang di panduan pemasangan SIBANSOS SBD Launcher.%n%nLauncher ini membantu menjalankan aplikasi SIBANSOS SBD di komputer Anda dengan mudah.%n%nAplikasi membutuhkan XAMPP (gratis dari Apache Friends) yang sudah terpasang di komputer ini.
SelectDirLabel3=Pilih folder pemasangan launcher. Folder aplikasi SIBANSOS (bila sudah ada) tidak akan dihapus atau diubah oleh installer ini.
FinishedHeadingLabel=Instalasi selesai
FinishedLabelNoIcons=Pemasangan SIBANSOS SBD Launcher telah selesai.%n%nBuka aplikasi melalui ikon SIBANSOS SBD di Desktop. Bila diminta, nyalakan MySQL melalui XAMPP Control Panel terlebih dahulu.
ClickNext=Lanjut >
ClickFinish=Selesai

[Files]
Source: "..\dist\Fase1\SibansosLauncher.exe"; DestDir: "{app}"; Flags: ignoreversion

[Icons]
Name: "{commondesktop}\SIBANSOS SBD"; Filename: "{app}\{#MyAppExeName}"; WorkingDir: "{app}"; Comment: "Buka SIBANSOS SBD Launcher"
Name: "{autoprograms}\SIBANSOS SBD Launcher"; Filename: "{app}\{#MyAppExeName}"; WorkingDir: "{app}"

[Run]
Filename: "{app}\{#MyAppExeName}"; Description: "Jalankan SIBANSOS SBD Launcher sekarang"; Flags: nowait postinstall skipifsilent
