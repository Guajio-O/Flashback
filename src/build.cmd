@echo off
setlocal
pushd "%~dp0"
set "FX=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319"
set "CSC=%FX%\csc.exe"
if not exist "%CSC%" (echo .NET Framework 4.8 is required.& popd & exit /b 1)
"%CSC%" /nologo /codepage:65001 /out:BuildIcon.exe /r:System.Drawing.dll BuildIcon.cs.txt || goto fail
BuildIcon.exe || goto fail
"%CSC%" /nologo /optimize+ /unsafe /platform:x64 /codepage:65001 /target:winexe /out:Flashback.exe /win32icon:Flashback.ico /win32manifest:app.manifest /resource:Main.xaml,Main.xaml /resource:Flashback.ico,Flashback.ico /r:System.Drawing.dll /r:System.Windows.Forms.dll /r:System.Xaml.dll /r:"%FX%\WPF\PresentationCore.dll" /r:"%FX%\WPF\PresentationFramework.dll" /r:"%FX%\WPF\WindowsBase.dll" *.cs || goto fail
echo Built Flashback.exe
popd
exit /b 0
:fail
popd
exit /b 1
