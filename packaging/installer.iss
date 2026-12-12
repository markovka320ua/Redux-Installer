; Inno Setup 6 script for Redux Installer.
; Built by .github/workflows/release.yml:  ISCC.exe /DAppVersion=4.1.0 packaging\installer.iss
; Local build: publish the app first (dotnet publish ReduxInstaller -c Release -p:PublishProfile=win-x64).

#ifndef AppVersion
  #define AppVersion "4.2.0"
#endif
#ifndef SourceExe
  #define SourceExe "..\ReduxInstaller\bin\Release\net8.0-windows\win-x64\publish\ReduxInstaller.exe"
#endif

[Setup]
; Never change AppId: it is how an update finds the previous installation.
AppId={{8C5E0B5E-6F0B-4B7A-9A53-6D1E3B0A52F1}
AppName=Redux Installer
AppVersion={#AppVersion}
AppVerName=Redux Installer {#AppVersion}
AppPublisher=markovka320
AppPublisherURL=https://github.com/markovka320ua/Redux-Installer
AppSupportURL=https://github.com/markovka320ua/Redux-Installer/issues
AppUpdatesURL=https://github.com/markovka320ua/Redux-Installer/releases
VersionInfoVersion={#AppVersion}.0

; Per-user install: no administrator prompt, and the app can update itself in place.
PrivilegesRequired=lowest
DefaultDirName={localappdata}\Programs\Redux Installer
DisableProgramGroupPage=yes
DisableDirPage=auto
UsePreviousAppDir=yes

OutputDir=..\dist
OutputBaseFilename=ReduxInstaller-v{#AppVersion}-Setup
SetupIconFile=..\ReduxInstaller\Resources\Icons\app.ico
UninstallDisplayIcon={app}\ReduxInstaller.exe
UninstallDisplayName=Redux Installer

; The exe is already a compressed single-file bundle: heavier compression only makes setup slower.
Compression=lzma2/fast
SolidCompression=yes
WizardStyle=modern
; "x64compatible" (x64 and ARM64 with emulation) exists since Inno Setup 6.3.
#if Ver >= EncodeVer(6,3,0)
ArchitecturesAllowed=x64compatible
#else
ArchitecturesAllowed=x64
#endif
CloseApplications=yes
RestartApplications=no

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"
Name: "ukrainian"; MessagesFile: "compiler:Languages\Ukrainian.isl"
Name: "russian"; MessagesFile: "compiler:Languages\Russian.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"

[Files]
Source: "{#SourceExe}"; DestDir: "{app}"; Flags: ignoreversion

[Icons]
Name: "{autoprograms}\Redux Installer"; Filename: "{app}\ReduxInstaller.exe"
Name: "{autodesktop}\Redux Installer"; Filename: "{app}\ReduxInstaller.exe"; Tasks: desktopicon

[Run]
Filename: "{app}\ReduxInstaller.exe"; Description: "{cm:LaunchProgram,Redux Installer}"; Flags: nowait postinstall skipifsilent

[UninstallDelete]
; Left behind by the app's own updater.
Type: files; Name: "{app}\ReduxInstaller.exe.old"
