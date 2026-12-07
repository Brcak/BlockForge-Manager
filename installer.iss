#ifndef AppVersion
#define AppVersion "0.1.0"
#endif
[Setup]
AppId=BlockForgeManager.Brcak
AppName=BlockForge Manager
AppVersion={#AppVersion}
DefaultDirName={localappdata}\Programs\BlockForge Manager
DefaultGroupName=BlockForge Manager
PrivilegesRequired=lowest
OutputDir=dist
OutputBaseFilename=Setup
Compression=lzma2
SolidCompression=yes
WizardStyle=modern
UninstallDisplayIcon={app}\BlockForge.exe
ArchitecturesAllowed=x64compatible
[Tasks]
Name: desktopicon; Description: "Create a desktop shortcut"; Flags: unchecked
[Files]
Source: "publish\BlockForge.exe"; DestDir: "{app}"; Flags: ignoreversion
[Icons]
Name: "{group}\BlockForge Manager"; Filename: "{app}\BlockForge.exe"
Name: "{autodesktop}\BlockForge Manager"; Filename: "{app}\BlockForge.exe"; Tasks: desktopicon
[Run]
Filename: "{app}\BlockForge.exe"; Description: "Launch BlockForge Manager"; Flags: nowait postinstall skipifsilent
[UninstallDelete]
Type: files; Name: "{app}\BlockForge.exe.previous"
