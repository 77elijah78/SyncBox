; Inno Setup 6.3 or newer script for SyncBox (ArchitecturesAllowed=x64compatible needs 6.3).
;
; 1. Publish the self-contained build, which carries the .NET 8 desktop runtime inside
;    SyncBox.exe:
;
;        powershell -ExecutionPolicy Bypass -File scripts\publish.ps1
;
;    (or: dotnet publish SyncBox\SyncBox.csproj -c Release -p:PublishProfile=SelfContained-win-x64)
;
; 2. Compile this script:
;
;        "C:\Program Files (x86)\Inno Setup 6\ISCC.exe" installer\SyncBox.iss
;
;    or ask the publish script to do both:  scripts\publish.ps1 -Installer
;
; The result is artifacts\SyncBox-<version>-setup.exe. It installs no runtime, needs no
; internet connection and has no prerequisite page: the payload in
; ..\publish\win-x64-self-contained already contains everything .NET 8 needs.

#define AppName "SyncBox"
; Keep in step with <Version> in SyncBox.csproj: publish.ps1 refuses to compile the
; installer when the two disagree.
#define AppVersion "1.2.0"
#define AppPublisher "SyncBox"
#define AppExeName "SyncBox.exe"
; Folder produced by the SelfContained-win-x64 publish profile, relative to this file.
#define PayloadDir "..\publish\win-x64-self-contained"

[Setup]
; Keep this AppId: it is the identity Windows uses for the entry in Programs and Features,
; so changing it would install a second copy next to the old one instead of upgrading.
AppId={{B2A5E0F1-6C4B-4A6E-9C1B-3A7D2E5F8C40}
AppName={#AppName}
AppVersion={#AppVersion}
AppVerName={#AppName} {#AppVersion}
AppPublisher={#AppPublisher}
VersionInfoVersion={#AppVersion}
DefaultDirName={autopf}\{#AppName}
DefaultGroupName={#AppName}
DisableProgramGroupPage=yes
UninstallDisplayName={#AppName}
UninstallDisplayIcon={app}\{#AppExeName}
OutputDir=..\artifacts
OutputBaseFilename=SyncBox-{#AppVersion}-setup
SetupIconFile=..\SyncBox\Assets\SyncBox.ico
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
; The build is win-x64 and .NET 8 does not run on anything older than Windows 10 1607.
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.14393
; Program Files needs elevation, but the user may pick a per-user folder instead, which
; then installs without a UAC prompt.
PrivilegesRequired=admin
PrivilegesRequiredOverridesAllowed=dialog

[Languages]
; Inno ships no Persian translation. To localise the setup, download Farsi.isl from
; https://jrsoftware.org/files/istrans/ into this folder and add
;     Name: "farsi"; MessagesFile: "Farsi.isl"
; above the English line (English stays as the fallback).
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked

[Files]
; SyncBox.exe plus the Fonts folder (and anything else the publish put there).
Source: "{#PayloadDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{autoprograms}\{#AppName}"; Filename: "{app}\{#AppExeName}"
Name: "{autodesktop}\{#AppName}"; Filename: "{app}\{#AppExeName}"; Tasks: desktopicon

[Run]
Filename: "{app}\{#AppExeName}"; Description: "{cm:LaunchProgram,{#AppName}}"; Flags: nowait postinstall skipifsilent

; Settings and the optional fallback font live in %LOCALAPPDATA%\SyncBox and are left
; alone on uninstall, so reinstalling or upgrading keeps the controller port, language
; and Wi-Fi password. Delete that folder by hand to start from scratch.
