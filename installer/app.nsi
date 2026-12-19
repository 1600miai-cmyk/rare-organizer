Unicode true
!include "MUI2.nsh"
!include "LogicLib.nsh"
!include "FileFunc.nsh"

!define PRODUCT "Rare Organizer"
!define EXE "RareOrganizer.exe"
!define UNINSTALL_KEY "Software\Microsoft\Windows\CurrentVersion\Uninstall\RareOrganizer"
!define RUN_KEY "Software\Microsoft\Windows\CurrentVersion\Run"

Name "${PRODUCT}"
OutFile "${OUTPUT}"
InstallDir "$LOCALAPPDATA\Programs\Rare Organizer"
InstallDirRegKey HKCU "${UNINSTALL_KEY}" "InstallLocation"
RequestExecutionLevel user
VIProductVersion "${VERSION}.0"
VIAddVersionKey "ProductName" "${PRODUCT}"
VIAddVersionKey "FileDescription" "${PRODUCT} Setup"
VIAddVersionKey "FileVersion" "${VERSION}"
VIAddVersionKey "ProductVersion" "${VERSION}"
VIAddVersionKey "LegalCopyright" "Rare Organizer"

Var Reopen

!define MUI_ICON "..\design\RareOrganizer.ico"
!define MUI_UNICON "..\design\RareOrganizer.ico"
!insertmacro MUI_PAGE_WELCOME
!insertmacro MUI_PAGE_DIRECTORY
!insertmacro MUI_PAGE_INSTFILES
!insertmacro MUI_PAGE_FINISH
!insertmacro MUI_UNPAGE_CONFIRM
!insertmacro MUI_UNPAGE_INSTFILES
!insertmacro MUI_LANGUAGE "English"

!macro RequireClosed
    System::Call 'kernel32::OpenMutexW(i 0x100000, i 0, w "Local\RareOrganizer.Window.v1") p .r0'
    ${If} $0 P<> 0
        System::Call 'kernel32::CloseHandle(p r0)'
        SetErrorLevel 1
        IfSilent +2
        MessageBox MB_ICONEXCLAMATION|MB_OK "Quit Rare Organizer from the system tray and try again."
        Abort
    ${EndIf}
!macroend

Function .onInit
    StrCpy $Reopen "0"
    ${GetParameters} $1
    ClearErrors
    ${GetOptions} $1 "/UPDATEPID=" $1
    IfErrors ready
    StrCpy $Reopen "1"
    System::Call 'kernel32::OpenProcess(i 0x100000, i 0, i r1) p .r2'
    ${If} $2 P<> 0
        System::Call 'kernel32::WaitForSingleObject(p r2, i 15000) i .r3'
        System::Call 'kernel32::CloseHandle(p r2)'
        ${If} $3 != 0
            SetErrorLevel 1
            Abort
        ${EndIf}
    ${EndIf}
ready:
    !insertmacro RequireClosed
FunctionEnd

Function un.onInit
    !insertmacro RequireClosed
FunctionEnd

Section
    !insertmacro RequireClosed
    SetShellVarContext current
    SetOutPath "$INSTDIR"
    File "${PAYLOAD}"
    WriteUninstaller "$INSTDIR\Uninstall.exe"
    CreateShortcut "$SMPROGRAMS\Rare Organizer.lnk" "$INSTDIR\${EXE}"
    WriteRegStr HKCU "${UNINSTALL_KEY}" "DisplayName" "${PRODUCT}"
    WriteRegStr HKCU "${UNINSTALL_KEY}" "DisplayVersion" "${VERSION}"
    WriteRegStr HKCU "${UNINSTALL_KEY}" "InstallLocation" "$INSTDIR"
    WriteRegStr HKCU "${UNINSTALL_KEY}" "DisplayIcon" "$INSTDIR\${EXE}"
    WriteRegStr HKCU "${UNINSTALL_KEY}" "UninstallString" '$\"$INSTDIR\Uninstall.exe$\"'
    WriteRegStr HKCU "${UNINSTALL_KEY}" "QuietUninstallString" '$\"$INSTDIR\Uninstall.exe$\" /S'
    WriteRegDWORD HKCU "${UNINSTALL_KEY}" "NoModify" 1
    WriteRegDWORD HKCU "${UNINSTALL_KEY}" "NoRepair" 1
SectionEnd

Function .onInstSuccess
    ${If} $Reopen == "1"
        Exec '"$INSTDIR\${EXE}"'
    ${EndIf}
FunctionEnd

Section "Uninstall"
    !insertmacro RequireClosed
    SetShellVarContext current
    ReadRegStr $0 HKCU "${RUN_KEY}" "${PRODUCT}"
    ${If} $0 == '$\"$INSTDIR\${EXE}$\" --background'
        DeleteRegValue HKCU "${RUN_KEY}" "${PRODUCT}"
    ${EndIf}
    Delete "$SMPROGRAMS\Rare Organizer.lnk"
    Delete "$INSTDIR\${EXE}"
    Delete "$INSTDIR\Uninstall.exe"
    DeleteRegKey HKCU "${UNINSTALL_KEY}"
    RMDir "$INSTDIR"
SectionEnd
