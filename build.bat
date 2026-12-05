@echo off
chcp 65001 >nul
setlocal
cd /d "%~dp0"

set "FW=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319"
if not exist "%FW%\csc.exe" set "FW=%WINDIR%\Microsoft.NET\Framework\v4.0.30319"
if not exist "%FW%\csc.exe" goto nocsc

if defined NO_AUDIO goto compile
if not exist Audio\kursk_serpuhov.packed goto noaudio
if not exist Audio\kaluga1.packed goto noaudio
if not exist Audio\aeroport2.packed goto noaudio
if not exist Audio\malo_savpe.packed goto noaudio
if not exist Audio\malo_upu.packed goto noaudio
if not exist Audio\suhinichi.packed goto noaudio
if not exist Audio\express.packed goto noaudio
if not exist Audio\novoper.packed goto noaudio
if not exist Audio\info.packed goto noaudio
:compile
if not exist dist mkdir dist
if not exist dist\Audio mkdir dist\Audio
if not exist dist\Ads mkdir dist\Ads

"%FW%\csc.exe" /nologo /codepage:65001 /target:winexe /platform:anycpu /optimize+ ^
 /out:dist\RailInformator.exe /win32icon:assets\app.ico /win32manifest:src\app.manifest ^
 /lib:"%FW%\WPF" ^
 /r:System.dll /r:System.Core.dll /r:System.Xml.dll /r:System.Xaml.dll ^
 /r:WindowsBase.dll /r:PresentationCore.dll /r:PresentationFramework.dll /r:System.IO.Compression.dll /r:System.IO.Compression.FileSystem.dll ^
 /resource:src\Theme.xaml,Theme.xaml /resource:src\Main.xaml,Main.xaml ^
 /resource:src\Splash.xaml,Splash.xaml /resource:src\Catalog.xaml,Catalog.xaml ^
 /resource:assets\splash.jpg,splash.jpg /resource:src\Ads.xaml,Ads.xaml /resource:src\Edit.xaml,Edit.xaml /resource:src\Keys.xaml,Keys.xaml ^
 src\App.cs src\Core.cs src\Intro.cs src\Ads.cs src\Updater.cs src\Version.cs
if errorlevel 1 goto failed

rem existing audio and settings in dist are never overwritten
"%FW%\csc.exe" /nologo /codepage:65001 /out:dist\unpack.exe tools\Unpack.cs
if errorlevel 1 goto failed
if not defined NO_AUDIO dist\unpack.exe Audio dist\Audio
if errorlevel 1 goto failed
del dist\unpack.exe
for %%f in (library*.xml) do if not exist "dist\%%~nxf" copy "%%f" dist\ >nul

echo.
echo Готово: dist\RailInformator.exe
if not defined CI pause
exit /b 0

:noaudio
echo Нет записей в папке Audio. Распакуйте архив целиком.
if not defined CI pause
exit /b 1

:nocsc
echo Не найден компилятор .NET Framework 4. Нужна Windows 10 или 11.
if not defined CI pause
exit /b 1

:failed
echo.
echo Сборка не удалась. Скопируйте текст ошибок выше. Если программа запущена, закройте её.
if not defined CI pause
exit /b 1
