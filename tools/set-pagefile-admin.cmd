@echo off
chcp 65001 >nul
net session >nul 2>&1
if %errorlevel% neq 0 (
  echo 需要管理员权限，正在请求提升……
  powershell -NoProfile -Command "Start-Process -FilePath '%~f0' -Verb RunAs"
  exit /b
)

echo ============================================
echo 1/3 停止并禁用 SQL Server 相关服务（释放内存）
echo ============================================
for %%S in (ReportServer MSSQLServerOLAPService MSSQLSERVER MSSQLFDLauncher) do (
  echo --- %%S
  net stop %%S /y 2>nul
  sc config %%S start= demand >nul 2>&1
)

echo.
echo ============================================
echo 2/3 调整分页文件：C 盘缩小，E 盘新建
echo ============================================
wmic computersystem set AutomaticManagedPagefile=False
wmic pagefileset where "name='C:\\pagefile.sys'" set InitialSize=2048,MaximumSize=4096
wmic pagefileset create name="E:\\pagefile.sys",InitialSize=16384,MaximumSize=24576

echo.
echo ============================================
echo 3/3 当前配置
echo ============================================
wmic pagefileset get Name,InitialSize,MaximumSize
sc query MSSQLSERVER | findstr STATE

echo.
echo 完成。**需要重启一次**，分页文件才会生效。
echo 重启后提交上限应从 ~20.6 GB 升到 ~35 GB。
pause
