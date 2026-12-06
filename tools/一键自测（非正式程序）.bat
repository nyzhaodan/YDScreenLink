@echo off
chcp 936 >nul
title ScreenLink 一键自测
set EXE=%~dp0src\ScreenLink.App\bin\Release\net8.0-windows\ScreenLink.App.exe

if not exist "%EXE%" (
    echo [错误] 没找到程序文件：
    echo   %EXE%
    echo.
    echo 请先在项目目录执行一次编译：dotnet build -c Release
    pause
    exit /b 1
)

echo ================================================
echo   ScreenLink 自测启动器
echo ================================================
echo.
echo   1. 先开一个接收端窗口（端口 47920）
echo   2. 再开一个发送端窗口（连到 127.0.0.1:47920）
echo   3. 接收端窗口里应该出现你的桌面画面
echo.
echo   关闭这两个程序窗口即可停止。
echo ================================================
echo.

echo 正在启动接收端...
start "" "%EXE%" --recv 47920
timeout /t 4 /nobreak >nul

echo 正在启动发送端...
start "" "%EXE%" --send 127.0.0.1 47920

echo.
echo 两个窗口已启动，本窗口 5 秒后关闭。
timeout /t 5 /nobreak >nul
exit