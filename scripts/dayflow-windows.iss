; Instalador do Dayflow para Windows (Inno Setup 6). Chamado por scripts/build-windows.ps1.
; Instala por usuário (sem admin) em %LOCALAPPDATA%\Programs\Dayflow. Dados ficam em %LOCALAPPDATA% e sobrevivem à desinstalação.
#ifndef Versao
  #define Versao "0.0.0"
#endif
#ifndef Origem
  #error Defina /DOrigem=<pasta do publish>
#endif

[Setup]
AppId={{6B8F3C2E-5D1A-4E7B-9C0F-DA7F10E0A170}
AppName=Dayflow
AppVersion={#Versao}
AppPublisher=Dayflow
DefaultDirName={localappdata}\Programs\Dayflow
DefaultGroupName=Dayflow
DisableProgramGroupPage=yes
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
OutputBaseFilename=dayflow-{#Versao}-windows-x64-setup
Compression=lzma2/ultra64
SolidCompression=yes
WizardStyle=modern
UninstallDisplayIcon={app}\Dayflow.App.exe
MinVersion=10.0.17763

[Languages]
Name: "ptbr"; MessagesFile: "compiler:Languages\BrazilianPortuguese.isl"

[Tasks]
Name: "desktopicon"; Description: "Criar atalho na área de trabalho"; Flags: unchecked

[Files]
Source: "{#Origem}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{autoprograms}\Dayflow"; Filename: "{app}\Dayflow.App.exe"
Name: "{autodesktop}\Dayflow"; Filename: "{app}\Dayflow.App.exe"; Tasks: desktopicon

[Run]
Filename: "{app}\Dayflow.App.exe"; Description: "Abrir o Dayflow"; Flags: nowait postinstall skipifsilent
