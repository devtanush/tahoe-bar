#ifndef PackagesRoot
  #define PackagesRoot GetEnv("USERPROFILE") + "\.nuget\packages"
#endif
#ifndef RuntimeVersion
  #define RuntimeVersion "8.0.28"
#endif

[Setup]
AppId={{CE326DF8-F6C1-4AEF-AD2D-2B90F5DC8A5C}
AppName=Tahoe Bar
AppVersion=1.0.0
AppPublisher=devtanush
AppPublisherURL=https://github.com/devtanush/tahoe-bar
AppSupportURL=https://github.com/devtanush/tahoe-bar/issues
AppUpdatesURL=https://github.com/devtanush/tahoe-bar/releases
DefaultDirName={localappdata}\Programs\Tahoe Bar
DisableProgramGroupPage=yes
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
MinVersion=10.0.17763
WizardStyle=modern
OutputDir=..\release
OutputBaseFilename=TahoeBar-Setup-x64
Compression=none
RestartApplications=no
UninstallDisplayIcon={app}\TahoeBar.exe
VersionInfoVersion=1.0.0.0
VersionInfoDescription=Tahoe Bar Setup

[Files]
Source: "..\release\TahoeBar.exe"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\release\Veil.exe"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\release\Assets\Inter-OFL.txt"; DestDir: "{app}\Licenses"; Flags: ignoreversion
Source: "{#PackagesRoot}\microsoft.netcore.app.runtime.win-x64\{#RuntimeVersion}\LICENSE.TXT"; DestDir: "{app}\Licenses"; DestName: "dotnet-runtime-LICENSE.txt"; Flags: ignoreversion
Source: "{#PackagesRoot}\microsoft.netcore.app.runtime.win-x64\{#RuntimeVersion}\THIRD-PARTY-NOTICES.TXT"; DestDir: "{app}\Licenses"; DestName: "dotnet-runtime-THIRD-PARTY-NOTICES.txt"; Flags: ignoreversion
Source: "{#PackagesRoot}\microsoft.windowsdesktop.app.runtime.win-x64\{#RuntimeVersion}\LICENSE"; DestDir: "{app}\Licenses"; DestName: "dotnet-desktop-LICENSE.txt"; Flags: ignoreversion

[Icons]
Name: "{autoprograms}\Tahoe Bar"; Filename: "{app}\TahoeBar.exe"; WorkingDir: "{app}"

[Run]
Filename: "{app}\TahoeBar.exe"; Description: "Launch Tahoe Bar"; Flags: nowait postinstall skipifsilent

[Code]
procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  StartupCommand: String;
  RunKey: String;
begin
  if CurUninstallStep = usUninstall then
  begin
    RunKey := 'Software\Microsoft\Windows\CurrentVersion\Run';
    if RegQueryStringValue(HKCU, RunKey, 'TahoeBar', StartupCommand) then
      if CompareText(StartupCommand, '"' + ExpandConstant('{app}\TahoeBar.exe') + '"') = 0 then
        RegDeleteValue(HKCU, RunKey, 'TahoeBar');
  end;
end;
