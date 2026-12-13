; Installateur Windows d'Icon Studio pour Discord (Inno Setup 6).
; Installation par utilisateur : aucun droit administrateur demandé.
; Construction : iscc /DAppVersion=1.0.0 installer\IconStudio.iss  (après « dotnet publish … -o publish »)

#ifndef AppVersion
  #define AppVersion "1.0.0"
#endif

#define AppName "Icon Studio pour Discord"
#define AppExe "IconStudio.exe"

[Setup]
AppId={{6B0E3C55-2F1D-4D8B-9E3A-7C1B5A9D2E41}
AppName={#AppName}
AppVersion={#AppVersion}
AppVerName={#AppName} {#AppVersion}
AppPublisher=Icon Studio
DefaultDirName={localappdata}\Programs\IconStudio
DefaultGroupName={#AppName}
DisableProgramGroupPage=yes
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.17763
OutputDir=..\dist
OutputBaseFilename=IconStudio-{#AppVersion}-installation
SetupIconFile=..\assets\app.ico
UninstallDisplayIcon={app}\{#AppExe}
Compression=lzma2/ultra64
SolidCompression=yes
WizardStyle=modern
CloseApplications=yes
RestartApplications=no

[Languages]
Name: "french"; MessagesFile: "compiler:Languages\French.isl"

[Tasks]
Name: "desktopicon"; Description: "Créer un raccourci sur le Bureau"; GroupDescription: "Raccourcis :"; Flags: unchecked

[Files]
; Une mise à jour remplace les fichiers du programme ; les réglages (dans %LOCALAPPDATA%\IconStudio) sont conservés.
Source: "..\publish\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{autoprograms}\{#AppName}"; Filename: "{app}\{#AppExe}"
Name: "{autodesktop}\{#AppName}"; Filename: "{app}\{#AppExe}"; Tasks: desktopicon

[Run]
Filename: "{app}\{#AppExe}"; Description: "Lancer {#AppName}"; Flags: nowait postinstall skipifsilent

[UninstallDelete]
; Désinstallation propre : réglages et journal de l'application.
Type: filesandordirs; Name: "{localappdata}\IconStudio"
