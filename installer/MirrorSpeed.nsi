; MirrorSpeed NSIS 安装脚本（按当前用户安装，无需管理员权限）
; 编译：makensis.exe /INPUTCHARSET UTF8 "<仓库绝对路径>\installer\MirrorSpeed.nsi"
; 输出：dist\MirrorSpeed-Setup-<版本>.exe

Unicode true
!define ROOT "${__FILEDIR__}\.."

!define APP_NAME "MirrorSpeed"
!define APP_VERSION "1.3.1"
!define APP_EXE "MirrorSpeed.exe"
!define APP_REGKEY "Software\Microsoft\Windows\CurrentVersion\Uninstall\MirrorSpeed"

Name "${APP_NAME}"
Caption "${APP_NAME} 安装程序"
BrandingText "${APP_NAME} ${APP_VERSION}"
OutFile "${ROOT}\dist\MirrorSpeed-Setup-${APP_VERSION}.exe"
InstallDir "$LOCALAPPDATA\Programs\${APP_NAME}"
InstallDirRegKey HKCU "${APP_REGKEY}" "InstallLocation"
RequestExecutionLevel user
ShowInstDetails show
ShowUninstDetails show
SetCompressor /SOLID lzma
SetCompressorDictSize 32

VIProductVersion "1.3.1.0"
VIAddVersionKey "ProductName" "${APP_NAME}"
VIAddVersionKey "ProductVersion" "${APP_VERSION}"
VIAddVersionKey "FileDescription" "${APP_NAME} 安装程序"
VIAddVersionKey "FileVersion" "${APP_VERSION}"
VIAddVersionKey "CompanyName" "${APP_NAME}"
VIAddVersionKey "LegalCopyright" "${APP_NAME}"

!define MUI_ICON "${ROOT}\Assets\app.ico"
!define MUI_UNICON "${ROOT}\Assets\app.ico"
!define MUI_WELCOMEFINISHPAGE_BITMAP "${ROOT}\installer\wizard-sidebar.bmp"
!define MUI_ABORTWARNING
!define MUI_ABORTWARNING_TEXT "确定要退出 ${APP_NAME} 安装程序吗？"
!define MUI_ABORTWARNING_CANCEL_DEFAULT

!define MUI_WELCOMEPAGE_TITLE "安装 ${APP_NAME}"
!define MUI_WELCOMEPAGE_TEXT "MirrorSpeed 是一个 GitHub 链接加速下载工具：粘贴链接，自动匹配镜像并实测吞吐，支持 8 段并发下载与 SHA-256 完整性校验。可在后台识别浏览器或剪贴板中的 GitHub 链接并自动复制、填入搜索框，也可用 Hosts 优选 IP 加速访问 GitHub。$\r$\n$\r$\n安装到当前用户目录，无需管理员权限；会自动创建开始菜单与桌面快捷方式。$\r$\n$\r$\n点击“下一步”继续。"

!define MUI_DIRECTORYPAGE_TEXT_TOP "请选择 ${APP_NAME} 的安装位置，点击“浏览”可更改目录。"

!define MUI_FINISHPAGE_TITLE "${APP_NAME} 安装完成"
!define MUI_FINISHPAGE_TEXT "${APP_NAME} ${APP_VERSION} 已安装到你的电脑。$\r$\n$\r$\n点击“完成”退出安装程序。"
!define MUI_FINISHPAGE_RUN "$INSTDIR\${APP_EXE}"
!define MUI_FINISHPAGE_RUN_TEXT "运行 ${APP_NAME}"
!define MUI_FINISHPAGE_NOREBOOTSUPPORT

!include "MUI2.nsh"
!include "FileFunc.nsh"
!include "LogicLib.nsh"

!insertmacro MUI_PAGE_WELCOME
!insertmacro MUI_PAGE_DIRECTORY
!insertmacro MUI_PAGE_INSTFILES
!insertmacro MUI_PAGE_FINISH

!insertmacro MUI_UNPAGE_CONFIRM
!insertmacro MUI_UNPAGE_INSTFILES

!insertmacro MUI_LANGUAGE "SimpChinese"

; 若应用正在运行，先请求它正常关闭；用户取消则中止安装
Function EnsureNotRunning
  FindWindow $0 "" "${APP_NAME}"
  StrCmp $0 0 done
  MessageBox MB_OKCANCEL|MB_ICONEXCLAMATION "检测到 ${APP_NAME} 正在运行。$\r$\n点击“确定”将其关闭并继续安装（未完成的下载会被中止）。" IDOK close
  Abort "安装已取消"
close:
  SendMessage $0 ${WM_CLOSE} 0 0
  Sleep 1000
  FindWindow $0 "" "${APP_NAME}"
  StrCmp $0 0 done
  nsExec::Exec '"$SYSDIR\taskkill.exe" /IM ${APP_EXE} /F'
  Pop $1
  Sleep 500
done:
FunctionEnd

Function .onInit
  SetShellVarContext current
FunctionEnd

Section "程序文件" SecMain
  SectionIn RO
  Call EnsureNotRunning

  SetOutPath "$INSTDIR"
  SetOverwrite on
  File "${ROOT}\dist\${APP_EXE}"
  File "${ROOT}\README.md"
  WriteUninstaller "$INSTDIR\uninstall.exe"

  ; 快捷方式（当前用户）
  CreateDirectory "$SMPROGRAMS\${APP_NAME}"
  CreateShortcut "$SMPROGRAMS\${APP_NAME}\${APP_NAME}.lnk" "$INSTDIR\${APP_EXE}" "" "$INSTDIR\${APP_EXE}" 0
  CreateShortcut "$SMPROGRAMS\${APP_NAME}\卸载 ${APP_NAME}.lnk" "$INSTDIR\uninstall.exe" "" "$INSTDIR\uninstall.exe" 0
  CreateShortcut "$DESKTOP\${APP_NAME}.lnk" "$INSTDIR\${APP_EXE}" "" "$INSTDIR\${APP_EXE}" 0

  ; 卸载信息（控制面板 / 设置 → 应用）
  ${GetSize} "$INSTDIR" "/S=0K" $0 $1 $2
  WriteRegStr HKCU "${APP_REGKEY}" "DisplayName" "${APP_NAME}"
  WriteRegStr HKCU "${APP_REGKEY}" "DisplayVersion" "${APP_VERSION}"
  WriteRegStr HKCU "${APP_REGKEY}" "Publisher" "${APP_NAME}"
  WriteRegStr HKCU "${APP_REGKEY}" "DisplayIcon" "$INSTDIR\${APP_EXE},0"
  WriteRegStr HKCU "${APP_REGKEY}" "InstallLocation" "$INSTDIR"
  WriteRegStr HKCU "${APP_REGKEY}" "UninstallString" '"$INSTDIR\uninstall.exe"'
  WriteRegStr HKCU "${APP_REGKEY}" "QuietUninstallString" '"$INSTDIR\uninstall.exe" /S'
  WriteRegDWORD HKCU "${APP_REGKEY}" "EstimatedSize" $0
  WriteRegDWORD HKCU "${APP_REGKEY}" "NoModify" 1
  WriteRegDWORD HKCU "${APP_REGKEY}" "NoRepair" 1
SectionEnd

Section "Uninstall"
  SetShellVarContext current

  ; 关闭正在运行的应用
  FindWindow $0 "" "${APP_NAME}"
  StrCmp $0 0 un_closed
  SendMessage $0 ${WM_CLOSE} 0 0
  Sleep 1200
  FindWindow $0 "" "${APP_NAME}"
  StrCmp $0 0 un_closed
  nsExec::Exec '"$SYSDIR\taskkill.exe" /IM ${APP_EXE} /F'
  Pop $1
  Sleep 400
un_closed:

  Delete "$DESKTOP\${APP_NAME}.lnk"
  Delete "$SMPROGRAMS\${APP_NAME}\${APP_NAME}.lnk"
  Delete "$SMPROGRAMS\${APP_NAME}\卸载 ${APP_NAME}.lnk"
  RMDir "$SMPROGRAMS\${APP_NAME}"

  Delete "$INSTDIR\${APP_EXE}"
  Delete "$INSTDIR\README.md"
  Delete "$INSTDIR\uninstall.exe"
  RMDir "$INSTDIR"

  DeleteRegKey HKCU "${APP_REGKEY}"

  ; 询问是否同时删除配置与历史记录（静默卸载时保留）
  IfSilent keep_data
  MessageBox MB_YESNO|MB_ICONQUESTION "是否同时删除配置与历史记录？$\r$\n（位置：$APPDATA\${APP_NAME}；已下载的文件不会被删除）" IDNO keep_data
    RMDir /r "$APPDATA\${APP_NAME}"
keep_data:
SectionEnd
