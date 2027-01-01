; Installs for the current user only, so there is no admin prompt and the downloader can update itself.
[Setup]
AppId={{1AD342DC-9729-418C-A4DE-7F3FD2A0B38E}
AppName=YTdwn
AppVersion=1.1.0
AppVerName=YTdwn
DefaultDirName={localappdata}\Programs\YTdwn
DisableProgramGroupPage=yes
DisableDirPage=yes
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0
SetupIconFile=src\app.ico
UninstallDisplayIcon={app}\YTdwn.exe
UninstallDisplayName=YTdwn
OutputDir=dist
OutputBaseFilename=YTdwn-Setup
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
CloseApplications=yes

[Tasks]
Name: desktopicon; Description: "Put a shortcut on the desktop"

[Files]
Source: "YTdwn.exe"; DestDir: "{app}"; Flags: ignoreversion
Source: "licenses\*"; DestDir: "{app}\licenses"; Flags: ignoreversion
Source: "tools\*.exe"; DestDir: "{app}\tools"; Flags: ignoreversion

[Icons]
Name: "{userprograms}\YTdwn"; Filename: "{app}\YTdwn.exe"
Name: "{userdesktop}\YTdwn"; Filename: "{app}\YTdwn.exe"; Tasks: desktopicon

[Run]
Filename: "{app}\YTdwn.exe"; Description: "Open YTdwn"; Flags: nowait postinstall skipifsilent

[UninstallDelete]
; The downloader replaces its own file when it updates, so clear whatever it left.
Type: files; Name: "{app}\tools\yt-dlp.exe*"
Type: files; Name: "{localappdata}\YTdwn\settings.txt"
Type: dirifempty; Name: "{localappdata}\YTdwn"
