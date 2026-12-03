# UPSM 开发与发布工作流（AGENTS.md）

本文档记录 `UPSM`（Windows 原生 WinUI 3 版）的版本更新、自包含打包与 GitHub Release 发布标准流程。

---

## 1. 更新机制说明

- **更新清单**：仓库根目录 [`update.json`](update.json)
  - 默认线上地址：`https://raw.githubusercontent.com/Ryorin1337/UPSM/main/update.json`（见 [`src/UPSM.Core/Cloud/AppUpdateService.cs`](src/UPSM.Core/Cloud/AppUpdateService.cs) 中的 `AppUpdateService.DefaultManifestUrl`）。
  - 字段约定：
    - `version`：三段语义版本号，如 `"2.0.1"`
    - `tag`：GitHub Release 标签名，如 `"v2.0.1"`
    - `publishedAt`：UTC ISO-8601 时间，如 `"2026-12-03T06:55:00Z"`
    - `releaseUrl`：Release 页面链接
    - `downloadUrl`：对应版本便携 zip 下载链接（如 `https://github.com/Ryorin1337/UPSM/releases/download/v<ver>/UPSM-v<ver>-win-x64.zip`）
    - `sha256`：zip 压缩包的小写 SHA256 校验值（必须在上传前填入准确值，应用下载后会自动校验）
    - `notes`：展示在更新弹窗中的中文更新说明
- **客户端版本读取**：[`src/UPSM.App/Services/AppSession.cs`](src/UPSM.App/Services/AppSession.cs) 读取入口程序集版本（来源为 [`src/UPSM.App/UPSM.App.csproj`](src/UPSM.App/UPSM.App.csproj) 中的 `<Version>`）。
- **自动更新 / 手动更新入口**：
  - 启动自动检查：[`src/UPSM.App/MainWindow.xaml.cs`](src/UPSM.App/MainWindow.xaml.cs)（`CheckForUpdatesOnStartupAsync`，受个人中心开关与导入/登录遮罩状态控制）。
  - 手动检查与开关：个人中心「应用更新」卡片（[`src/UPSM.App/Views/Controls/AccountFlyoutControl.xaml`](src/UPSM.App/Views/Controls/AccountFlyoutControl.xaml)），弹窗实现位于 [`src/UPSM.App/Views/Dialogs/UpdateDialog.xaml.cs`](src/UPSM.App/Views/Dialogs/UpdateDialog.xaml.cs)。
- **本地覆盖测试**：设置环境变量 `UPSM_UPDATE_URL` 指向本地测试 `update.json` 文件路径，可在不推送远端的情况下完整测试“检测新版 → 下载 → SHA256 校验 → 解压替换 → 自动重启”。

---

## 2. 发版步骤（标准顺序）

### Step 1：递增版本号

修改 [`src/UPSM.App/UPSM.App.csproj`](src/UPSM.App/UPSM.App.csproj) 中的版本属性：

```xml
<Version>2.0.x</Version>
<AssemblyVersion>2.0.x.0</AssemblyVersion>
<FileVersion>2.0.x.0</FileVersion>
```

### Step 2：运行单元测试

```powershell
dotnet test tests\UPSM.Core.Tests\UPSM.Core.Tests.csproj --no-restore -p:UseSharedCompilation=false -m:1
```

确认全部通过（`Failed: 0`）。

### Step 3：自包含发布构建（`Release | win-x64`）

> 务必将发布输出放在仓库目录之外（如临时目录），避免污染工作区；且**禁止开启 `PublishSingleFile=true`**（会破坏 WinUI 3 的 `resources.pri` / XBF 与原生依赖）。

```powershell
$ver = "2.0.x"
$stageRoot = Join-Path $env:TEMP "upsm_release_$ver"
$payloadDir = Join-Path $stageRoot "UPSM-v$ver-win-x64"
if (Test-Path $stageRoot) { Remove-Item $stageRoot -Recurse -Force }

dotnet publish src\UPSM.App\UPSM.App.csproj `
  -c Release -r win-x64 -p:Platform=x64 `
  --self-contained true -p:PublishSingleFile=false `
  -p:Version=$ver -p:DebugType=none -p:DebugSymbols=false `
  -o $payloadDir

Copy-Item .\LICENSE (Join-Path $payloadDir "LICENSE") -Force
Get-ChildItem $payloadDir -Recurse -Filter *.pdb | Remove-Item -Force
```

确认关键运行时文件存在：`UPSM.exe`、`UPSM.dll`、`UPSM.Core.dll`、`resources.pri`、`e_sqlite3.dll`、`libSkiaSharp.dll`、`Microsoft.WindowsAppRuntime.dll`、`LICENSE`。

### Step 4：启动冒烟验证

在打包 zip 前先启动 `$payloadDir\UPSM.exe`，确认能正常弹出可见主窗口 `"UPSM"` 且无闪退，随后干净关闭进程。

### Step 5：打包便携 Zip 并计算 SHA256

```powershell
Add-Type -AssemblyName System.IO.Compression.FileSystem
$zipPath = Join-Path $stageRoot "UPSM-v$ver-win-x64.zip"
[System.IO.Compression.ZipFile]::CreateFromDirectory(
  $payloadDir, $zipPath, [System.IO.Compression.CompressionLevel]::Optimal, $false)

$sha256 = (Get-FileHash $zipPath -Algorithm SHA256).Hash.ToLowerInvariant()
"$sha256  UPSM-v$ver-win-x64.zip" | Set-Content (Join-Path $stageRoot "SHA256SUMS.txt") -Encoding ASCII
```

> 说明：`AppUpdateService` 解压时同时兼容“扁平根目录含 `UPSM.exe`”与“单层外包目录内含 `UPSM.exe`”两种结构。

### Step 6：回填 [`update.json`](update.json)（必须在 Commit 之前）

先算出 zip 的精确 `sha256`，再更新根目录 [`update.json`](update.json) 中的 `version`、`tag`、`publishedAt`、`releaseUrl`、`downloadUrl`、`sha256`、`notes`，确保推送到 `main` 后客户端拉取到的校验值与 Release 附件完全一致。

### Step 7：提交、打 Tag、推送并发布 GitHub Release

```powershell
git add .
git commit -m "v2.0.x: <变更摘要>" -m "Co-authored-by: Antigravity <antigravity@google.com>"
git tag -a "v2.0.x" -m "UPSM v2.0.x"
git push origin main "v2.0.x"

gh release create "v2.0.x" `
  $zipPath `
  (Join-Path $stageRoot "SHA256SUMS.txt") `
  --repo Ryorin1337/UPSM `
  --title "UPSM v2.0.x" `
  --notes-file <release_notes.md>

gh release view "v2.0.x" --repo Ryorin1337/UPSM
```

---

## 3. 注意事项与常见坑

- **禁止开启单文件发布**：WinUI 3 Unpackaged 应用依赖 `resources.pri` 与独立原生 DLL，必须保持 `--self-contained true -p:PublishSingleFile=false`。
- **`update.json` 与资产 SHA256 顺序**：必须先完成最终 release zip 构建并计算 SHA256，再写入 `update.json` 并提交；不要在计算 SHA256 后重新覆盖 zip。
- **进程占用**：构建或发布前确认旧版 `UPSM.exe` 已退出，否则会导致文件被锁失败（`MSB3026`/`MSB3027`）。
- **测试分支清理**：若使用临时本地分支回溯测试更新，测试结束后切回 `main`、删除临时分支且勿将其推送到远端。
- **非必要勿改动参考文件**：[`src/UPSM.Core/Assets/typetree.json`](src/UPSM.Core/Assets/typetree.json) 必须保持被 Git 追踪；用户本地数据库 `%LocalAppData%\UPSM\upsm.db` 及任何 `.apk` / `.save` / 凭据严禁提交进仓库。
